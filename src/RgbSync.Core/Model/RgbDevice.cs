namespace RgbSync.Core.Model;

public enum RgbDeviceKind { Motherboard, Ram, Gpu, Cooler, LedStrip, Keyboard, Mouse, Other }

public sealed record RgbZone(int Index, string Name, int Start, int LedCount, int LedsMin, int LedsMax)
{
    public bool Resizable => LedsMax > LedsMin;
}

public sealed record RgbDevice(int Index, string Name, string Location, RgbDeviceKind Kind, int LedCount, IReadOnlyList<RgbZone> Zones)
{
    public override string ToString() => Name;
}
