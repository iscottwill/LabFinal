using System;
using SunriseGui.Models;

namespace SunriseGui.Services;

// Simple Factory: creates the right concrete transport for a TransportKind.
// Returns the interface type so callers stay decoupled from concrete classes (polymorphism).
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
