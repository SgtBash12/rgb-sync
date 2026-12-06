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
    /// <summary>Keyframes for the Keyframes effect; looped. The last frame blends back into the first over <see cref="LoopBlend"/> seconds.</summary>
    public List<Keyframe> Keyframes { get; set; } = new();
    public double LoopBlend { get; set; } = 1.0;

    public EffectSettings Clone() => new()
    {
        Type = Type,
        Colors = new List<string>(Colors),
        Speed = Speed,
        Scale = Scale,
        Direction = Direction,
        TailLength = TailLength,
        LoopBlend = LoopBlend,
        Keyframes = Keyframes.Select(k => new Keyframe { Time = k.Time, Colors = new List<string>(k.Colors) }).ToList(),
    };
}
