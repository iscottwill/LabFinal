namespace SunriseGui.Models;

public enum TransportKind
{
    Bluetooth,
    Simulator,
}

public sealed record TransportOption(TransportKind Kind, string DisplayName)
{
    public override string ToString() => DisplayName;
}
