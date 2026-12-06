using RgbSync.Core.Model;

namespace RgbSync.Core.Effects;

public interface IEffect
{
    /// <summary>Colour for one LED at time <paramref name="t"/> (seconds since the effect started).</summary>
    Rgb Evaluate(in LedPoint p, double t);
}

public static class EffectFactory
{
    public static IEffect Create(EffectSettings s)
    {
        var colors = ParseColors(s.Colors);
        return s.Type switch
        {
            EffectType.Static => new StaticEffect(colors.Count > 0 ? colors[0] : Rgb.White),
            EffectType.Gradient => new GradientEffect(colors, s.Direction, s.Scale),
            EffectType.Wave => new WaveEffect(colors, s.Direction, s.Scale, s.Speed),
            EffectType.Rainbow => new RainbowEffect(s.Direction, s.Scale, s.Speed),
            EffectType.Breathing => new BreathingEffect(colors, s.Speed),
            EffectType.ColorCycle => new ColorCycleEffect(colors, s.Speed),
            EffectType.Spin => new SpinEffect(colors, s.Speed, s.TailLength, s.Direction, s.Scale),
            EffectType.Keyframes => new KeyframeEffect(s.Keyframes, s.Direction, s.Scale, s.LoopBlend),
            _ => new StaticEffect(Rgb.White),
        };
    }

    public static List<Rgb> ParseColors(IEnumerable<string> colors) =>
        colors.Select(c => Rgb.TryParse(c, out var rgb) ? (Rgb?)rgb : null).Where(c => c.HasValue).Select(c => c!.Value).ToList();

    /// <summary>Position of a point along a direction (degrees), roughly in [0,1] across the case.</summary>
    internal static double Project(in LedPoint p, double directionDeg)
    {
        double a = directionDeg * Math.PI / 180;
        return (p.X - 0.5) * Math.Cos(a) + (p.Y - 0.5) * Math.Sin(a) + 0.5;
    }
}

public sealed class StaticEffect(Rgb color) : IEffect
{
    public Rgb Evaluate(in LedPoint p, double t) => color;
}

/// <summary>A still gradient across the case.</summary>
public sealed class GradientEffect(IReadOnlyList<Rgb> colors, double direction, double scale) : IEffect
{
    public Rgb Evaluate(in LedPoint p, double t) =>
        Palette.Sample(colors, EffectFactory.Project(p, direction) * Math.Max(scale, 0.01), wrap: scale > 1);
}

/// <summary>The palette flows across the case in the chosen direction.</summary>
public sealed class WaveEffect(IReadOnlyList<Rgb> colors, double direction, double scale, double speed) : IEffect
{
    public Rgb Evaluate(in LedPoint p, double t) =>
        // Subtracting time makes the pattern move towards the chosen direction.
        Palette.Sample(colors, EffectFactory.Project(p, direction) * scale - t * speed);
}

public sealed class RainbowEffect(double direction, double scale, double speed) : IEffect
{
    public Rgb Evaluate(in LedPoint p, double t) =>
        Rgb.FromHsv(EffectFactory.Project(p, direction) * scale - t * speed, 1, 1);
}

/// <summary>Everything fades in and out together, moving to the next palette colour on each breath.</summary>
public sealed class BreathingEffect(IReadOnlyList<Rgb> colors, double speed) : IEffect
{
    public Rgb Evaluate(in LedPoint p, double t)
    {
        double cycles = t * speed;
        int i = colors.Count == 0 ? 0 : (int)Math.Floor(cycles) % colors.Count;
        double phase = cycles - Math.Floor(cycles);
        double level = 0.5 - 0.5 * Math.Cos(phase * 2 * Math.PI);
        // Square the level so the fade looks even to the eye, and never go fully dark.
        level = 0.05 + 0.95 * level * level;
        var c = colors.Count == 0 ? Rgb.White : colors[i];
        return c.Scale(level);
    }
}

/// <summary>The whole case fades through the palette in sync.</summary>
public sealed class ColorCycleEffect(IReadOnlyList<Rgb> colors, double speed) : IEffect
{
    public Rgb Evaluate(in LedPoint p, double t) => Palette.Sample(colors, t * speed);
}

/// <summary>
/// A comet spins around each fan and pump ring. LEDs that are not on a ring show the palette as a slow wave,
/// so RAM, GPU and board stay in the same colours.
/// </summary>
public sealed class SpinEffect(IReadOnlyList<Rgb> colors, double speed, double tail, double direction, double scale) : IEffect
{
    public Rgb Evaluate(in LedPoint p, double t)
    {
        var baseColor = Palette.Sample(colors, EffectFactory.Project(p, direction) * scale - t * speed * 0.25);
        if (!p.IsRing) return baseColor;
        double head = t * speed;
        double behind = head - p.Angle;
        behind -= Math.Floor(behind);
        double len = Math.Clamp(tail, 0.05, 1);
        double level = behind < len ? 1 - behind / len : 0;
        return baseColor.Scale(0.08 + 0.92 * level);
    }
}

/// <summary>The pattern editor's effect: the case gradient changes between keyframes over time.</summary>
public sealed class KeyframeEffect : IEffect
{
    private readonly (double Time, List<Rgb> Colors)[] _frames;
    private readonly double _duration;
    private readonly double _direction;
    private readonly double _scale;

    public KeyframeEffect(IEnumerable<Keyframe> frames, double direction, double scale, double loopBlend)
    {
        _frames = frames
            .Select(f => (Time: Math.Max(0, f.Time), Colors: EffectFactory.ParseColors(f.Colors)))
            .Where(f => f.Colors.Count > 0)
            .OrderBy(f => f.Time)
            .ToArray();
        _duration = _frames.Length == 0 ? 1 : _frames[^1].Time + Math.Max(0.01, loopBlend);
        _direction = direction;
        _scale = scale;
    }

    public Rgb Evaluate(in LedPoint p, double t)
    {
        if (_frames.Length == 0) return Rgb.Black;
        double pos = EffectFactory.Project(p, _direction) * Math.Max(_scale, 0.01);
        if (_frames.Length == 1) return Palette.Sample(_frames[0].Colors, pos, wrap: _scale > 1);

        double lt = t % _duration;
        if (lt < _frames[0].Time)
            return Palette.Sample(_frames[0].Colors, pos, wrap: _scale > 1);
        for (int i = 0; i < _frames.Length; i++)
        {
            var a = _frames[i];
            var b = i + 1 < _frames.Length ? _frames[i + 1] : _frames[0];
            double end = i + 1 < _frames.Length ? b.Time : _duration;
            if (lt >= a.Time && lt < end)
            {
                double f = end > a.Time ? (lt - a.Time) / (end - a.Time) : 0;
                var ca = Palette.Sample(a.Colors, pos, wrap: _scale > 1);
                var cb = Palette.Sample(b.Colors, pos, wrap: _scale > 1);
                return Rgb.Lerp(ca, cb, f);
            }
        }
        return Palette.Sample(_frames[^1].Colors, pos, wrap: _scale > 1);
    }
}
