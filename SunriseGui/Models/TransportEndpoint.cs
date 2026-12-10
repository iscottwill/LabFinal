using System;
using SunriseProtocol;

namespace SunriseGui.Models;

public sealed record TransportEndpoint(
    TransportKind Kind,
    string Address,
    int BaudRate = ProtocolConstants.BaudRate)
{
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
