using System;
using System.Threading;
using System.Threading.Tasks;
using SunriseGui.Models;

namespace SunriseGui.Services;

// Abstract base class that implements shared ITransport behavior.
// Demonstrates inheritance: concrete transports extend this and reuse event/disposing logic.
public abstract class TransportBase : ITransport
{
    // Abstract = derived classes must provide the real connection state.
    public abstract bool IsConnected { get; }

    // Common events declared once; all transports raise the same notifications.
    public event Action<byte[]>? DataReceived;
    public event Action<string>? Faulted;
    public event Action? Disconnected;

    // Abstract operations: each transport connects/writes/disconnects in its own way (polymorphism).
    public abstract Task ConnectAsync(
        TransportEndpoint endpoint,
        CancellationToken cancellationToken = default);

    public abstract Task WriteAsync(
        ReadOnlyMemory<byte> data,
        CancellationToken cancellationToken = default);

    public abstract Task DisconnectAsync();

    // Protected helpers let derived classes raise events without exposing Invoke publicly.
    // '?.Invoke' safely does nothing if no subscriber is attached.
    protected void OnDataReceived(byte[] data)
    {
        DataReceived?.Invoke(data);
    }

    protected void OnFaulted(string message)
    {
        Faulted?.Invoke(message);
    }

    protected void OnDisconnected()
    {
        Disconnected?.Invoke();
    }

    // Default async disposal: ensure we disconnect and suppress finalization.
    // 'virtual' allows a derived class to extend disposal if needed.
    public virtual async ValueTask DisposeAsync()
    {
        await DisconnectAsync().ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }
}
