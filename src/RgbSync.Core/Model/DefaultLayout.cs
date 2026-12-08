namespace RgbSync.Core.Model;

/// <summary>A named spot on the case map where a fan or pump can sit. Used by the fan identify step.</summary>
public sealed record FanSlot(string Name, double X, double Y, double RadiusX, double RadiusY);

/// <summary>
/// Starting layout for Christian's build: Corsair FRAME 4000D, seen through the side window
/// (X = 0 rear, X = 1 front, Y = 0 top). Every position can be edited later in the Setup tab.
/// </summary>
public static class DefaultLayout
{
    /// <summary>Bump when the starting positions change, so saved layouts built from older defaults are replaced.</summary>
    public const int Version = 3;

    public const int LedsPerFan = 12;

    // Positions measured from a photo of the build through the side window.
    // Fans facing the front, top, rear or bottom are seen edge-on, so their ring is squashed on one axis.
    public static readonly IReadOnlyList<FanSlot> Slots = new[]
    {
        new FanSlot("Radiator fan 1 (rear)", 0.20, 0.07, 0.12, 0.02),
        new FanSlot("Radiator fan 2 (middle)", 0.46, 0.07, 0.12, 0.02),
        new FanSlot("Radiator fan 3 (front)", 0.72, 0.07, 0.12, 0.02),
        new FanSlot("Pump head", 0.36, 0.22, 0.065, 0.065),
        new FanSlot("Rear fan (140 mm)", 0.11, 0.24, 0.03, 0.13),
        new FanSlot("Shroud fan 1 (rear)", 0.22, 0.63, 0.11, 0.025),
        new FanSlot("Shroud fan 2 (middle)", 0.45, 0.64, 0.11, 0.025),
        new FanSlot("Bottom fan (front, below shroud)", 0.73, 0.84, 0.11, 0.025),
        new FanSlot("Front fan 1 (top)", 0.97, 0.22, 0.02, 0.11),
        new FanSlot("Front fan 2 (middle)", 0.97, 0.46, 0.02, 0.11),
        new FanSlot("Front fan 3 (bottom)", 0.97, 0.70, 0.02, 0.11),
    };

    public static FanSlot? FindSlot(string name, IReadOnlyList<FanSlot>? slots = null) =>
        (slots ?? Slots).FirstOrDefault(s => s.Name == name);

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
                dl.Groups.Add(Line($"RAM stick {ramIndex + 1}", 0, dev.LedCount, 0.51 + 0.03 * ramIndex, 0.12, 0.51 + 0.03 * ramIndex, 0.36));
                break;
            case RgbDeviceKind.Gpu:
                // The AERO card only lights its logo, at the rear end of the card.
                dl.Groups.Add(Line("Graphics card logo", 0, dev.LedCount, 0.16, 0.52, 0.24, 0.52));
                break;
            case RgbDeviceKind.Motherboard:
                foreach (var z in dev.Zones.Where(z => z.LedCount > 0))
                    dl.Groups.Add(MotherboardZone(z));
                break;
            case RgbDeviceKind.Keyboard:
                // Desk devices sit in front of the case, drawn below it on the map, so case effects carry on across the desk.
                foreach (var z in dev.Zones.Where(z => z.LedCount > 0))
                    dl.Groups.Add(z.Matrix != null
                        ? new LedGroup { Name = dev.Zones.Count > 1 ? $"Keyboard {z.Name}" : "Keyboard", Start = z.Start, Count = z.LedCount, Shape = GroupShape.Matrix, X = 0.06, Y = 1.05, X2 = 0.72, Y2 = 1.14 }
                        : Line(dev.Zones.Count > 1 ? $"Keyboard {z.Name}" : "Keyboard", z.Start, z.LedCount, 0.06, 1.10, 0.72, 1.10));
                break;
            case RgbDeviceKind.Mouse:
                dl.Groups.Add(Line("Mouse", 0, dev.LedCount, 0.86, 1.12, 0.86, 1.07));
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
            return Line(z.Name, z.Start, z.LedCount, 0.24, 0.13, 0.24, 0.29);
        // ARGB header chains get a rough placement until the fan identify step splits them into fans.
        if (n.EndsWith('1'))
            return Line(z.Name, z.Start, z.LedCount, 0.10, 0.07, 0.84, 0.07);
        if (n.EndsWith('2'))
            return Line(z.Name, z.Start, z.LedCount, 0.97, 0.12, 0.97, 0.80);
        if (n.EndsWith('3'))
            return Line(z.Name, z.Start, z.LedCount, 0.12, 0.64, 0.84, 0.84);
        return Line(z.Name, z.Start, z.LedCount, 0.28, 0.40, 0.40, 0.40);
    }

    public static LedGroup Line(string name, int start, int count, double x, double y, double x2, double y2) => new()
    {
        Name = name, Start = start, Count = count, Shape = GroupShape.Line, X = x, Y = y, X2 = x2, Y2 = y2,
    };
}
