using System;
using SunriseProtocol;

namespace SunriseGui.Models;

// Immutable value object describing where/how to connect.
// Bundling kind + address (+ optional baud) keeps connection parameters together.
public sealed record TransportEndpoint(
    TransportKind Kind,
    string Address,
    int BaudRate = ProtocolConstants.BaudRate)
{
    // Factory method that returns a sensible default endpoint per transport kind.
    // Centralizes defaults so the rest of the app doesn't hard-code addresses.
    public static TransportEndpoint For(TransportKind kind)
    {
        return kind switch
        {
            TransportKind.Bluetooth => new TransportEndpoint(kind, ProtocolConstants.DeviceName),
            TransportKind.Simulator => new TransportEndpoint(kind, "simulator"),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown transport kind."),
        };
    }
}
