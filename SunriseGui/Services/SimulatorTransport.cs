using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SunriseGui.Models;
using SunriseProtocol;

namespace SunriseGui.Services;

public sealed class SimulatorTransport : TransportBase
{
    private static readonly TimeSpan TelemetryInterval = TimeSpan.FromMilliseconds(250);

    private readonly ConfigFramer _configFramer = new ConfigFramer();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly object _stateLock = new object();

    private CancellationTokenSource? _cancellation;
    private Task? _loopTask;
    private SunriseSchedule _schedule = SunriseSchedule.Default;
    private TimeSpan _timeBase = TimeSpan.Zero;
    private TimeSpan _timeBaseAt = TimeSpan.Zero;
    private volatile bool _connected;

    public override bool IsConnected => _connected;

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

        lock (_stateLock)
        {
            _timeBase = DateTime.Now.TimeOfDay;
            _timeBaseAt = _clock.Elapsed;
            _configFramer.Reset();
        }

        _connected = true;
        _cancellation = new CancellationTokenSource();
        _loopTask = Task.Run(() => RunAsync(_cancellation.Token));

        return Task.CompletedTask;
    }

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

        lock (_stateLock)
        {
            packets = _configFramer.Append(text, errors);
        }

        foreach (var error in errors)
        {
            OnFaulted($"Simulator config error: {error}");
        }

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
        }
        catch (Exception ex)
        {
            OnFaulted($"Simulator error: {ex.Message}");
            OnDisconnected();
        }
    }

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
