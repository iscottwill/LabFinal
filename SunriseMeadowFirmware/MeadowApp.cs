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

public class MeadowApp : App<F7FeatherV2>
{
    private const ushort ServiceId = ProtocolConstants.ServiceId;
    private const string DeviceName = ProtocolConstants.DeviceName;
    private const string CharacteristicUuid = ProtocolConstants.CharacteristicUuid;
    private const int CharacteristicMaxLength = ProtocolConstants.CharacteristicMaxLength;
    private const int PwmFrequencyHz = 1000;

    private static readonly TimeSpan ControlInterval = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan TelemetryInterval = TimeSpan.FromMilliseconds(250);

    private readonly ConfigFramer _configFramer = new ConfigFramer();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly object _stateLock = new object();

    private IPwmPort[] _pwm = null!;
    private CharacteristicString _dataCharacteristic = null!;
    private Definition _definition = null!;

    private SunriseSchedule _schedule = SunriseSchedule.Default;
    private TimeSpan _timeBase = TimeSpan.Zero;
    private TimeSpan _timeBaseAt = TimeSpan.Zero;

    private int _commandValidTotal;
    private int _commandInvalidTotal;
    private int _notifyErrorCount;

    public override Task Initialize()
    {
        _pwm = new IPwmPort[]
        {
            Device.CreatePwmPort(Device.Pins.D12, new Frequency(PwmFrequencyHz, Frequency.UnitType.Hertz)),
            Device.CreatePwmPort(Device.Pins.D11, new Frequency(PwmFrequencyHz, Frequency.UnitType.Hertz)),
            Device.CreatePwmPort(Device.Pins.D10, new Frequency(PwmFrequencyHz, Frequency.UnitType.Hertz)),
        };

        foreach (var port in _pwm)
        {
            port.DutyCycle = 0f;
            port.Start();
        }

        _timeBase = DateTime.Now.TimeOfDay;
        _timeBaseAt = _clock.Elapsed;

        _dataCharacteristic = new CharacteristicString(
            "SunriseData",
            CharacteristicUuid,
            CharacteristicPermission.Read | CharacteristicPermission.Write,
            CharacteristicProperty.Read
                | CharacteristicProperty.Write
                | CharacteristicProperty.WriteNoResponse
                | CharacteristicProperty.Notify,
            CharacteristicMaxLength);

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

    public override Task Run()
    {
        Resolver.Log.Info("Run...");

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

    private async Task ControlLoop()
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

                var output = schedule.Evaluate(CurrentTimeOfDay);
                ApplyDuty(output.Duty);
            }
            catch (Exception ex)
            {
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

    private void ApplyDuty(LedColor duty)
    {
        _pwm[0].DutyCycle = duty.Red / 255f;
        _pwm[1].DutyCycle = duty.Green / 255f;
        _pwm[2].DutyCycle = duty.Blue / 255f;
    }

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
