namespace SunriseGui.Models;

// Enum listing the supported transport implementations.
// Using an enum makes the choice type-safe (no magic strings) and easy to switch on.
public enum TransportKind
{
    Bluetooth,
    Simulator,
}

// Simple immutable data model (record) describing a selectable transport option for the UI.
// 'record' gives value-based equality and a concise syntax; it holds no behavior, just data.
public sealed record TransportOption(TransportKind Kind, string DisplayName)
{
    // Override ToString so ComboBox/UI can display a friendly name automatically.
    public override string ToString() => DisplayName;
}
