namespace RgbSync.Core.Hue;

public sealed class HueSettings
{
    public bool Enabled { get; set; }
    public string BridgeIp { get; set; } = "";
    /// <summary>The key the bridge gave Control Center when its button was pressed. Only valid on this bridge.</summary>
    public string Username { get; set; } = "";
    /// <summary>The bridge's id from its certificate. Only this bridge gets the key.</summary>
    public string BridgeId { get; set; } = "";
    public string GroupId { get; set; } = "";
    public string GroupName { get; set; } = "";
    /// <summary>Brightness of the lamps relative to the effect (0..1), so the room isn't brighter than wanted.</summary>
    public double Brightness { get; set; } = 0.6;
    /// <summary>Seconds between updates; each lamp also fades over this time, so changes are continuous and soft.</summary>
    public double UpdateSeconds { get; set; } = 1.5;
    public List<HueLamp> Lamps { get; set; } = new();
}

/// <summary>A lamp and where it sits relative to the case map (X: rear 0 → front 1, Y: top 0 → bottom 1; outside 0..1 is around the PC).</summary>
public sealed class HueLamp
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public double X { get; set; } = 0.5;
    public double Y { get; set; } = 0.5;
}
