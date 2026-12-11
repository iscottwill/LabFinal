using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SunriseGui.Models;
using SunriseProtocol;

namespace SunriseGui.Services;

// A fake "device" that runs locally. It implements the same ITransport contract as Bluetooth,
// so the UI can drive it identically (polymorphism) without real hardware.
public sealed class SimulatorTransport : TransportBase
{
    // How often the simulator emits telemetry, mimicking the real firmware.
    private static readonly TimeSpan TelemetryInterval = TimeSpan.FromMilliseconds(250);

    // Reuse protocol framers/schedule to behave like the real device.
    private readonly ConfigFramer _configFramer = new ConfigFramer();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly object _stateLock = new object(); // guards shared mutable state

    private CancellationTokenSource? _cancellation; // signals the background loop to stop
    private Task? _loopTask;                        // background telemetry loop
    private SunriseSchedule _schedule = SunriseSchedule.Default;
    private TimeSpan _timeBase = TimeSpan.Zero;    // simulated "current time" reference
    private TimeSpan _timeBaseAt = TimeSpan.Zero;  // stopwatch point matching _timeBase
    private volatile bool _connected;               // volatile for safe cross-thread reads

    // Exposes connection state required by the ITransport/TransportBase contract.
    public override bool IsConnected => _connected;

    // "Connect" validates the endpoint and starts a periodic telemetry loop.
    public override Task ConnectAsync(
        TransportEndpoint endpoint,
        CancellationToken cancellationToken = default)
    {
        if (endpoint.Kind != TransportKind.Simulator)
        {
            throw new ArgumentException("SimulatorTransport requires a simulator endpoint.", nameof(endpoint));
        }

        if (_connected)
        {
            throw new InvalidOperationException("Simulator transport is already connected.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        // Initialize simulated clock/schedule state under lock for thread safety.
        lock (_stateLock)
        {
            _timeBase = DateTime.Now.TimeOfDay;
            _timeBaseAt = _clock.Elapsed;
            _configFramer.Reset();
        }

        _connected = true;
        _cancellation = new CancellationTokenSource();
        _loopTask = Task.Run(() => RunAsync(_cancellation.Token)); // run loop on background thread

        return Task.CompletedTask;
    }

    // Accepts bytes written by the ViewModel, decodes/framed as a config frame (like real device).
    public override Task WriteAsync(
        ReadOnlyMemory<byte> data,
        CancellationToken cancellationToken = default)
    {
        if (!_connected)
        {
            throw new InvalidOperationException("Simulator transport is not connected.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        var text = Encoding.ASCII.GetString(data.Span);
        var errors = new List<string>();
        IReadOnlyList<ConfigPacket> packets;

        // Framer is shared state; guard with the lock.
        lock (_stateLock)
        {
            packets = _configFramer.Append(text, errors);
        }

        // Report parse problems via the Faulted event (observer pattern).
        foreach (var error in errors)
        {
            OnFaulted($"Simulator config error: {error}");
        }

        // Apply each valid config and emit an immediate telemetry update.
        foreach (var packet in packets)
        {
            lock (_stateLock)
            {
                _schedule = packet.Schedule;
                _timeBase = packet.CurrentTime;
                _timeBaseAt = _clock.Elapsed;
            }

            EmitTelemetry();
        }

        return Task.CompletedTask;
    }

    public override async Task DisconnectAsync()
    {
        if (!_connected)
        {
            return;
        }

        _connected = false;

        var cancellation = _cancellation;
        _cancellation = null;

        var loopTask = _loopTask;
        _loopTask = null;

        cancellation?.Cancel();

        if (loopTask is not null)
        {
            try
            {
                await loopTask.ConfigureAwait(false);
            }
            catch
            {
            }
        }

        cancellation?.Dispose();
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

    // Background loop: periodically emit telemetry until cancelled or faulted.
    private async Task RunAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TelemetryInterval);

        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                EmitTelemetry();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Normal shutdown path: cancellation is expected on disconnect.
        }
        catch (Exception ex)
        {
            // Unexpected error: surface it and notify listeners that we're disconnected.
            OnFaulted($"Simulator error: {ex.Message}");
            OnDisconnected();
        }
    }

    // Build a telemetry frame from current simulated time/schedule and raise DataReceived.
    private void EmitTelemetry()
    {
        SunriseSchedule schedule;
        lock (_stateLock)
        {
            schedule = _schedule;
        }

        var now = CurrentTimeOfDay;
        var output = schedule.Evaluate(now);
        var frame = SunriseLampProtocol.BuildTelemetry(now, output);

        OnDataReceived(Encoding.ASCII.GetBytes(frame));
    }
}
