namespace RgbSync.Core.Model;

/// <summary>A named spot on the case map where a fan or pump can sit. Used by the fan identify step.</summary>
public sealed record FanSlot(string Name, double X, double Y, double RadiusX, double RadiusY);

/// <summary>
/// Starting layout for Christian's build: Corsair FRAME 4000D, seen through the side window
/// (X = 0 rear, X = 1 front, Y = 0 top). Every position can be edited later in the Setup tab.
/// </summary>
public static class DefaultLayout
{
    public const int LedsPerFan = 12;

    // Fans facing the front, top, rear or bottom are seen edge-on through the window, so their ring is squashed on one axis.
    public static readonly IReadOnlyList<FanSlot> Slots = new[]
    {
        new FanSlot("Front fan 1 (top)", 0.94, 0.20, 0.02, 0.11),
        new FanSlot("Front fan 2 (middle)", 0.94, 0.46, 0.02, 0.11),
        new FanSlot("Front fan 3 (bottom)", 0.94, 0.72, 0.02, 0.11),
        new FanSlot("Radiator fan 1 (rear)", 0.28, 0.04, 0.11, 0.02),
        new FanSlot("Radiator fan 2 (middle)", 0.52, 0.04, 0.11, 0.02),
        new FanSlot("Radiator fan 3 (front)", 0.76, 0.04, 0.11, 0.02),
        new FanSlot("Pump head", 0.40, 0.30, 0.045, 0.045),
        new FanSlot("Rear fan (140 mm)", 0.04, 0.24, 0.02, 0.13),
        new FanSlot("Shroud fan 1 (rear)", 0.40, 0.92, 0.11, 0.02),
        new FanSlot("Shroud fan 2 (middle)", 0.60, 0.92, 0.11, 0.02),
        new FanSlot("Shroud fan 3 (front)", 0.80, 0.92, 0.11, 0.02),
    };

    public static FanSlot? FindSlot(string name) => Slots.FirstOrDefault(s => s.Name == name);

    public static LedGroup RingFromSlot(FanSlot slot, int start, int count) => new()
    {
        Name = slot.Name,
        Start = start,
        Count = count,
        Shape = GroupShape.Ring,
        X = slot.X,
        Y = slot.Y,
        RadiusX = slot.RadiusX,
        RadiusY = slot.RadiusY,
    };

    /// <summary>Adds a starting layout for every device that does not have one yet. Existing entries are kept.</summary>
    public static void Fill(LayoutConfig layout, IReadOnlyList<RgbDevice> devices)
    {
        int ramIndex = 0;
        foreach (var dev in devices.OrderBy(d => d.Kind).ThenBy(d => d.Location, StringComparer.Ordinal))
        {
            bool isRam = dev.Kind == RgbDeviceKind.Ram;
            int thisRam = isRam ? ramIndex++ : 0;
            if (layout.Find(dev.Name, dev.Location) is not null) continue;
            layout.Devices.Add(Create(dev, thisRam));
        }
    }

    public static DeviceLayout Create(RgbDevice dev, int ramIndex = 0)
    {
        var dl = new DeviceLayout { Name = dev.Name, Location = dev.Location };
        switch (dev.Kind)
        {
            case RgbDeviceKind.Ram:
                // RAM sticks stand upright next to the CPU; LED order assumed top to bottom.
                dl.Groups.Add(Line($"RAM stick {ramIndex + 1}", 0, dev.LedCount, 0.60 + 0.03 * ramIndex, 0.16, 0.60 + 0.03 * ramIndex, 0.34));
                break;
            case RgbDeviceKind.Gpu:
                dl.Groups.Add(Line("Graphics card", 0, dev.LedCount, 0.30, 0.60, 0.70, 0.60));
                break;
            case RgbDeviceKind.Motherboard:
                foreach (var z in dev.Zones.Where(z => z.LedCount > 0))
                    dl.Groups.Add(MotherboardZone(z));
                break;
            case RgbDeviceKind.Keyboard:
            case RgbDeviceKind.Mouse:
                // Desk devices sit "below" the case on the map. Off by default; turn on in Setup.
                dl.Enabled = false;
                dl.Groups.Add(dev.Kind == RgbDeviceKind.Keyboard
                    ? Line("Keyboard", 0, dev.LedCount, 0.0, 1.05, 0.8, 1.05)
                    : Line("Mouse", 0, dev.LedCount, 0.9, 1.05, 0.95, 1.05));
                break;
            default:
                dl.Groups.Add(Line(dev.Name, 0, dev.LedCount, 0.3, 0.5, 0.7, 0.5));
                break;
        }
        return dl;
    }

    private static LedGroup MotherboardZone(RgbZone z)
    {
        string n = z.Name.ToUpperInvariant();
        if (n.Contains("I/O") || n.Contains("IO"))
            return Line(z.Name, z.Start, z.LedCount, 0.20, 0.14, 0.20, 0.36);
        // ARGB header chains get a rough placement until the fan identify step splits them into fans.
        if (n.EndsWith('1'))
            return Line(z.Name, z.Start, z.LedCount, 0.20, 0.04, 0.85, 0.04);
        if (n.EndsWith('2'))
            return Line(z.Name, z.Start, z.LedCount, 0.94, 0.10, 0.94, 0.85);
        if (n.EndsWith('3'))
            return Line(z.Name, z.Start, z.LedCount, 0.30, 0.92, 0.90, 0.92);
        return Line(z.Name, z.Start, z.LedCount, 0.30, 0.40, 0.50, 0.40);
    }

    public static LedGroup Line(string name, int start, int count, double x, double y, double x2, double y2) => new()
    {
        Name = name, Start = start, Count = count, Shape = GroupShape.Line, X = x, Y = y, X2 = x2, Y2 = y2,
    };
}
