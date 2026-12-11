using SunriseProtocol;
using Meadow;
using Meadow.Devices;
using Meadow.Gateways.Bluetooth;
using Meadow.Hardware;
using Meadow.Units;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace SunriseMeadowFirmware;

// Firmware entry point on the Meadow F7. Inherits Meadow's App<T> base (framework inheritance)
// which provides lifecycle hooks like Initialize() and Run().
public class MeadowApp : App<F7FeatherV2>
{
    private const ushort ServiceId = ProtocolConstants.ServiceId;
    private const string DeviceName = ProtocolConstants.DeviceName;
    private const string CharacteristicUuid = ProtocolConstants.CharacteristicUuid;
    private const int CharacteristicMaxLength = ProtocolConstants.CharacteristicMaxLength;
    private const int PwmFrequencyHz = 1000;

    private static readonly TimeSpan ControlInterval = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan TelemetryInterval = TimeSpan.FromMilliseconds(250);

    // Framer buffers incoming BLE writes and extracts valid config frames.
    private readonly ConfigFramer _configFramer = new ConfigFramer();
    // Stopwatch provides a monotonic clock to advance time between config updates.
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    // Lock protects shared state accessed by BLE callbacks and control/telemetry loops.
    private readonly object _stateLock = new object();

    // Hardware/BT objects initialized in Initialize().
    private IPwmPort[] _pwm = null!;
    private CharacteristicString _dataCharacteristic = null!;
    private Definition _definition = null!;

    // Current schedule and the time reference (set when a config is applied).
    private SunriseSchedule _schedule = SunriseSchedule.Default;
    private TimeSpan _timeBase = TimeSpan.Zero;
    private TimeSpan _timeBaseAt = TimeSpan.Zero;

    private int _commandValidTotal;
    private int _commandInvalidTotal;
    private int _notifyErrorCount;

    // Lifecycle hook: set up hardware (PWM LEDs), BLE service/characteristic, and event handlers.
    public override Task Initialize()
    {
        // Create PWM ports for RGB channels (D12=R, D11=G, D10=B) at a fixed frequency.
        _pwm = new IPwmPort[]
        {
            Device.CreatePwmPort(Device.Pins.D12, new Frequency(PwmFrequencyHz, Frequency.UnitType.Hertz)),
            Device.CreatePwmPort(Device.Pins.D11, new Frequency(PwmFrequencyHz, Frequency.UnitType.Hertz)),
            Device.CreatePwmPort(Device.Pins.D10, new Frequency(PwmFrequencyHz, Frequency.UnitType.Hertz)),
        };

        // Start with LEDs off.
        foreach (var port in _pwm)
        {
            port.DutyCycle = 0f;
            port.Start();
        }

        _timeBase = DateTime.Now.TimeOfDay;
        _timeBaseAt = _clock.Elapsed;

        // Single BLE characteristic used for both receiving config (write) and sending telemetry (notify).
        _dataCharacteristic = new CharacteristicString(
            "SunriseData",
            CharacteristicUuid,
            CharacteristicPermission.Read | CharacteristicPermission.Write,
            CharacteristicProperty.Read
                | CharacteristicProperty.Write
                | CharacteristicProperty.WriteNoResponse
                | CharacteristicProperty.Notify,
            CharacteristicMaxLength);

        // Event: fired when a client writes a value; we parse it as a config frame.
        _dataCharacteristic.ValueSet += OnCharacteristicValueSet;

        var service = new Service("SunriseService", ServiceId, _dataCharacteristic);
        _definition = new Definition(DeviceName, service);

        Device.BluetoothAdapter.ServerStarting += (_, _) => Resolver.Log.Info("BLE server starting.");
        Device.BluetoothAdapter.ServerStarted += (_, _) => Resolver.Log.Info("BLE server started.");
        Device.BluetoothAdapter.ServerStopping += (_, _) => Resolver.Log.Info("BLE server stopping.");
        Device.BluetoothAdapter.ServerStopped += (_, _) => Resolver.Log.Info("BLE server stopped.");
        Device.BluetoothAdapter.ClientConnected += (_, _) =>
        {
            lock (_stateLock)
            {
                _configFramer.Reset();
            }

            Resolver.Log.Info("BLE client connected.");
        };
        Device.BluetoothAdapter.ClientDisconnected += (_, _) => Resolver.Log.Info("BLE client disconnected.");

        var started = Device.BluetoothAdapter.StartBluetoothServer(_definition);
        if (started)
        {
            Resolver.Log.Info(
                $"BLE server started: device='{DeviceName}', service={ServiceId}, characteristic={CharacteristicUuid}.");
        }
        else
        {
            Resolver.Log.Error("BLE server failed to start.");
        }

        Resolver.Log.Info("Sunrise lamp: RGB PWM outputs D12 (red), D11 (green), D10 (blue) at 1000 Hz.");

        return base.Initialize();
    }

    // Lifecycle hook: start background loops (control/telemetry/summary) and return.
    public override Task Run()
    {
        Resolver.Log.Info("Run...");

        // Fire-and-forget background tasks; each loop runs indefinitely.
        _ = Task.Run(ControlLoop);
        _ = Task.Run(TelemetryLoop);
        _ = Task.Run(SummaryLoop);

        return base.Run();
    }

    private TimeSpan CurrentTimeOfDay
    {
        get
        {
            lock (_stateLock)
            {
                var elapsed = _clock.Elapsed - _timeBaseAt;
                return SunriseSchedule.NormalizeTimeOfDay(_timeBase + elapsed);
            }
        }
    }

    // Periodically evaluate the schedule and apply the resulting PWM duty to the LEDs.
    private async Task ControlLoop()
    {
        while (true)
        {
            try
            {
                SunriseSchedule schedule;
                lock (_stateLock)
                {
                    // Copy reference under lock to read a consistent schedule snapshot.
                    schedule = _schedule;
                }

                var output = schedule.Evaluate(CurrentTimeOfDay);
                ApplyDuty(output.Duty);
            }
            catch (Exception ex)
            {
                // Log but keep running so a transient error doesn't kill the lamp.
                Resolver.Log.Error($"Sunrise control: {ex.Message}");
            }

            await Task.Delay(ControlInterval);
        }
    }

    private async Task TelemetryLoop()
    {
        while (true)
        {
            try
            {
                SunriseSchedule schedule;
                lock (_stateLock)
                {
                    schedule = _schedule;
                }

                var now = CurrentTimeOfDay;
                var output = schedule.Evaluate(now);
                var frame = SunriseLampProtocol.BuildTelemetry(now, output);
                _dataCharacteristic.SetValue(frame);
            }
            catch (Exception ex)
            {
                if (Interlocked.Increment(ref _notifyErrorCount) <= 3)
                {
                    Resolver.Log.Error($"BLE telemetry notify: {ex.Message}");
                }
            }

            await Task.Delay(TelemetryInterval);
        }
    }

    private async Task SummaryLoop()
    {
        while (true)
        {
            await Task.Delay(5000);

            var valid = Volatile.Read(ref _commandValidTotal);
            var invalid = Volatile.Read(ref _commandInvalidTotal);

            Resolver.Log.Info(
                $"BLE config: totals {valid} valid, {invalid} invalid.");
        }
    }

    // Map 0-255 color channels to 0.0-1.0 PWM duty cycles.
    private void ApplyDuty(LedColor duty)
    {
        _pwm[0].DutyCycle = duty.Red / 255f;
        _pwm[1].DutyCycle = duty.Green / 255f;
        _pwm[2].DutyCycle = duty.Blue / 255f;
    }

    // BLE event handler: parse incoming config text and apply valid packets.
    private void OnCharacteristicValueSet(ICharacteristic characteristic, object value)
    {
        if (value is not string text)
        {
            Interlocked.Increment(ref _commandInvalidTotal);
            Resolver.Log.Error($"BLE config RX FAIL: unexpected value type '{value?.GetType().Name ?? "null"}'.");
            return;
        }

        var errors = new List<string>();
        IReadOnlyList<ConfigPacket> packets;

        // Buffer is shared with other BLE callbacks, so protect it with a lock.
        lock (_stateLock)
        {
            packets = _configFramer.Append(text, errors);
        }

        foreach (var error in errors)
        {
            Interlocked.Increment(ref _commandInvalidTotal);
            Resolver.Log.Error($"BLE config RX FAIL: {error}.");
        }

        foreach (var packet in packets)
        {
            ApplyConfig(packet);
        }
    }

    private void ApplyConfig(ConfigPacket packet)
    {
        lock (_stateLock)
        {
            _schedule = packet.Schedule;
            _timeBase = packet.CurrentTime;
            _timeBaseAt = _clock.Elapsed;
        }

        Interlocked.Increment(ref _commandValidTotal);
        Resolver.Log.Info(
            $"BLE config RX PASS: now={packet.CurrentTime:hh\\:mm\\:ss}, wake={packet.Schedule.WakeTime:hh\\:mm}, "
            + $"fadeIn={packet.Schedule.FadeIn.TotalSeconds:0}s, stayOn={packet.Schedule.StayOn.TotalSeconds:0}s, "
            + $"fadeOut={packet.Schedule.FadeOut.TotalSeconds:0}s, "
            + $"colors {packet.Schedule.FadeInColor.Red}/{packet.Schedule.FadeInColor.Green}/{packet.Schedule.FadeInColor.Blue} -> "
            + $"{packet.Schedule.PeakColor.Red}/{packet.Schedule.PeakColor.Green}/{packet.Schedule.PeakColor.Blue} -> "
            + $"{packet.Schedule.FadeOutColor.Red}/{packet.Schedule.FadeOutColor.Green}/{packet.Schedule.FadeOutColor.Blue}, "
            + $"checksum={packet.Checksum:D3}.");
    }
}
