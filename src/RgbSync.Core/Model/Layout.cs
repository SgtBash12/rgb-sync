namespace RgbSync.Core.Model;

public enum GroupShape
{
    /// <summary>LEDs in a circle (fan or pump head).</summary>
    Ring,
    /// <summary>LEDs on a straight line from (X,Y) to (X2,Y2).</summary>
    Line,
    /// <summary>Keyboard keys at their real grid positions (from OpenRGB's key matrix) inside the box (X,Y)–(X2,Y2).</summary>
    Matrix,
}

/// <summary>A run of consecutive LEDs on a device that forms one physical part.</summary>
public sealed class LedGroup
{
    public string Name { get; set; } = "";
    /// <summary>First LED index within the device (across all zones).</summary>
    public int Start { get; set; }
    public int Count { get; set; }
    public GroupShape Shape { get; set; } = GroupShape.Line;
    public double X { get; set; }
    public double Y { get; set; }
    public double X2 { get; set; }
    public double Y2 { get; set; }
    /// <summary>Ring radius in case-map units, horizontally and vertically. Fans seen edge-on
    /// (front, top, rear, shroud) get a small radius on one axis so the map matches what you see.</summary>
    public double RadiusX { get; set; } = 0.11;
    public double RadiusY { get; set; } = 0.11;
    /// <summary>Angle (0..1, 0 = right, clockwise) of the first LED on a ring.</summary>
    public double StartAngle { get; set; }
    /// <summary>Whether ring LEDs run clockwise when seen through the side window.</summary>
    public bool Clockwise { get; set; } = true;
}

/// <summary>How one OpenRGB device is placed on the case map.</summary>
public sealed class DeviceLayout
{
    /// <summary>Device name as reported by OpenRGB.</summary>
    public string Name { get; set; } = "";
    /// <summary>OpenRGB location string; used to tell identical devices (like two RAM sticks) apart.</summary>
    public string Location { get; set; } = "";
    public bool Enabled { get; set; } = true;
    /// <summary>Brightness of this device relative to the others (0..1), for parts that look brighter than the rest.</summary>
    public double Brightness { get; set; } = 1.0;
    /// <summary>Send this device a new colour only about once a second, for parts that blink when updated often.</summary>
    public bool CalmUpdates { get; set; }
    public List<LedGroup> Groups { get; set; } = new();
}

public sealed class LayoutConfig
{
    public List<DeviceLayout> Devices { get; set; } = new();

    public DeviceLayout? Find(string name, string location) =>
        Devices.FirstOrDefault(d => d.Name == name && d.Location == location)
        ?? Devices.FirstOrDefault(d => d.Name == name && string.IsNullOrEmpty(d.Location));
}
