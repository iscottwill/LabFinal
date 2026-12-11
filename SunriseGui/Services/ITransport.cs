using System;
using System.Threading;
using System.Threading.Tasks;
using SunriseGui.Models;

namespace SunriseGui.Services;

// Abstraction (interface) for a communication channel. This is the key to polymorphism:
// the ViewModel depends on ITransport, not on Bluetooth/Simulator concrete classes.
public interface ITransport : IAsyncDisposable
{
    // Current connection state exposed to callers.
    bool IsConnected { get; }

    // Events let the transport push notifications to whoever listens (observer pattern).
    // DataReceived: raw bytes arrived; Faulted: error message; Disconnected: link lost.
    event Action<byte[]>? DataReceived;
    event Action<string>? Faulted;
    event Action? Disconnected;

    // Async operations for connect/write/disconnect; CancellationToken supports cooperative cancel.
    Task ConnectAsync(TransportEndpoint endpoint, CancellationToken cancellationToken = default);
    Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default);
    Task DisconnectAsync();
}
