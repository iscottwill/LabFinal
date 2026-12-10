using System;
using SunriseGui.Models;

namespace SunriseGui.Services;

public static class TransportFactory
{
    public static ITransport Create(TransportKind kind)
    {
        return kind switch
        {
            TransportKind.Bluetooth => new BluetoothTransport(),
            TransportKind.Simulator => new SimulatorTransport(),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown transport kind."),
        };
    }
}
