namespace RgbSync.Core.Effects;

public enum EffectType
{
    Static,
    Gradient,
    Wave,
    Rainbow,
    Breathing,
    ColorCycle,
    Spin,
    Keyframes,
    /// <summary>Follows the colours on the screen.</summary>
    Screen,
    /// <summary>Colour follows GPU temperature, GPU load or CPU load.</summary>
    Monitor,
    /// <summary>A small rainbow turns around the hub of every fan and pulses.</summary>
    RainbowFans,
    /// <summary>Red, warm white and green, slowly turning, with twinkling fairy lights.</summary>
    Christmas,
    /// <summary>Rockets rise from the bottom and open into coloured bursts over a night sky.</summary>
    Fireworks,
    /// <summary>Rich gold that flows slowly across the case, with soft glints.</summary>
    Gold,
}

/// <summary>Groups of parts that can each have their own effect.</summary>
public enum PartKind
{
    /// <summary>Fans, pump, board and strips (and Hue lamps): always the profile's main effect.</summary>
    Case,
    Ram,
    Gpu,
    /// <summary>Keyboard and mouse.</summary>
    Desk,
}

public enum ScreenMode
{
    /// <summary>The whole case shows the screen's average colour.</summary>
    Average,
    /// <summary>Each LED shows the part of the screen at the same spot (rear = left edge, front = right edge).</summary>
    Map,
}

/// <summary>One step of a keyframe pattern: at <see cref="Time"/> seconds, the case shows <see cref="Colors"/> as a gradient.</summary>
public sealed class Keyframe
{
    public double Time { get; set; }
    public List<string> Colors { get; set; } = new();
}

/// <summary>Serializable settings for one effect. Every effect reads the fields it needs and ignores the rest.</summary>
public sealed class EffectSettings
{
    public EffectType Type { get; set; } = EffectType.Wave;
    /// <summary>Palette as #RRGGBB strings.</summary>
    public List<string> Colors { get; set; } = new() { "#00A0FF", "#8000FF", "#FF0080" };
    /// <summary>Cycles per second (or rotations per second for Spin).</summary>
    public double Speed { get; set; } = 0.25;
    /// <summary>How many times the palette repeats across the case.</summary>
    public double Scale { get; set; } = 1.0;
    /// <summary>Direction of movement in degrees: 0 = towards the front, 90 = downwards, 180 = towards the rear, 270 = upwards.</summary>
    public double Direction { get; set; } = 180;
    /// <summary>Spin: length of the lit tail as a fraction of the ring.</summary>
    public double TailLength { get; set; } = 0.5;
    /// <summary>RainbowFans and Gold: how far the light dims in each pulse. Christmas: how strongly the lights twinkle. 0 = steady.</summary>
    public double Pulse { get; set; } = 0.5;
    /// <summary>Gold: how strongly single lights glint. 0 = not at all.</summary>
    public double Glints { get; set; } = 0.6;
    /// <summary>Keyframes for the Keyframes effect; looped. The last frame blends back into the first over <see cref="LoopBlend"/> seconds.</summary>
    public List<Keyframe> Keyframes { get; set; } = new();
    public double LoopBlend { get; set; } = 1.0;

    public ScreenMode ScreenMode { get; set; } = ScreenMode.Map;
    /// <summary>0 = follow the screen instantly, 0.95 = very slow and calm.</summary>
    public double Smoothing { get; set; } = 0.7;
    /// <summary>1 = true colours, 2 = much more vivid.</summary>
    public double Saturation { get; set; } = 1.3;

    public RgbSync.Core.Inputs.MetricKind Metric { get; set; } = RgbSync.Core.Inputs.MetricKind.GpuTemperature;
    /// <summary>Value that shows the first colour (°C or %).</summary>
    public double MetricMin { get; set; } = 35;
    /// <summary>Value that shows the last colour (°C or %).</summary>
    public double MetricMax { get; set; } = 80;

    /// <summary>
    /// Effects for single parts, for example a soft static colour on the RAM while the fans breathe.
    /// Parts not listed show the main effect. Null or empty = everything shows the main effect.
    /// </summary>
    public Dictionary<PartKind, EffectSettings>? Parts { get; set; }

    public static PartKind PartOf(RgbSync.Core.Model.RgbDeviceKind kind) => kind switch
    {
        RgbSync.Core.Model.RgbDeviceKind.Ram => PartKind.Ram,
        RgbSync.Core.Model.RgbDeviceKind.Gpu => PartKind.Gpu,
        RgbSync.Core.Model.RgbDeviceKind.Keyboard or RgbSync.Core.Model.RgbDeviceKind.Mouse => PartKind.Desk,
        _ => PartKind.Case,
    };

    public EffectSettings Clone() => new()
    {
        Parts = Parts?.ToDictionary(kv => kv.Key, kv => kv.Value.Clone()),
        Type = Type,
        Colors = new List<string>(Colors),
        Speed = Speed,
        Scale = Scale,
        Direction = Direction,
        TailLength = TailLength,
        Pulse = Pulse,
        Glints = Glints,
        LoopBlend = LoopBlend,
        ScreenMode = ScreenMode,
        Smoothing = Smoothing,
        Saturation = Saturation,
        Metric = Metric,
        MetricMin = MetricMin,
        MetricMax = MetricMax,
        Keyframes = Keyframes.Select(k => new Keyframe { Time = k.Time, Colors = new List<string>(k.Colors) }).ToList(),
    };
}
