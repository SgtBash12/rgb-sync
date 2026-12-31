using RgbSync.Core.Inputs;
using RgbSync.Core.Model;

namespace RgbSync.Core.Effects;

public interface IEffect
{
    /// <summary>Colour for one LED at time <paramref name="t"/> (seconds since the effect started).</summary>
    Rgb Evaluate(in LedPoint p, double t);
}

/// <summary>Effects that read live input take one snapshot per frame, before any LED is evaluated.</summary>
public interface IFrameEffect : IEffect
{
    void BeginFrame(double t);
}

public static class EffectFactory
{
    public static IEffect Create(EffectSettings s, EffectInputs? inputs = null)
    {
        inputs ??= EffectInputs.None;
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
            EffectType.RainbowFans => new RainbowFansEffect(s.Speed, s.Pulse),
            EffectType.Keyframes => new KeyframeEffect(s.Keyframes, s.Direction, s.Scale, s.LoopBlend),
            EffectType.Screen => new ScreenEffect(inputs.Screen, s.ScreenMode, s.Smoothing, s.Saturation),
            EffectType.Monitor => new MonitorEffect(inputs.Metrics, s.Metric, s.MetricMin, s.MetricMax,
                colors.Count > 0 ? colors : new List<Rgb> { new(0, 80, 255), new(0, 255, 120), new(255, 160, 0), new(255, 0, 0) }),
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

/// <summary>
/// Every fan and the pump carry a whole rainbow that turns around the hub, and the case pulses once per turn. Parts
/// without a ring are one colour each, from a rainbow that drifts across the case slowly enough to stay calm.
/// </summary>
public sealed class RainbowFansEffect(double speed, double pulse) : IEffect
{
    public Rgb Evaluate(in LedPoint p, double t)
    {
        double hue = p.IsRing ? p.Angle - t * speed : EffectFactory.Project(p, 180) - t * speed * 0.25;
        double light = 0.5 + 0.5 * Math.Cos(t * speed * 2 * Math.PI);
        // Squared like Breathing, so it looks even to the eye.
        double level = 1 - Math.Clamp(pulse, 0, 0.95) * (1 - light * light);
        return Rgb.FromHsv(hue, 1, 1).Scale(level);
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

/// <summary>
/// Follows the screen. The captured frame is smoothed over time so fast scenes do not make the case busy.
/// </summary>
public sealed class ScreenEffect(IScreenSource? source, ScreenMode mode, double smoothing, double saturation) : IFrameEffect
{
    private double[]? _smooth;
    private int _w, _h;
    private double _lastT = double.NaN;
    private Rgb _average;

    public void BeginFrame(double t)
    {
        var frame = source?.Latest;
        if (frame is null) return;
        if (_smooth is null || _w != frame.Width || _h != frame.Height)
        {
            _w = frame.Width;
            _h = frame.Height;
            _smooth = new double[_w * _h * 3];
            for (int i = 0; i < frame.Pixels.Length; i++)
            {
                _smooth[i * 3] = frame.Pixels[i].R;
                _smooth[i * 3 + 1] = frame.Pixels[i].G;
                _smooth[i * 3 + 2] = frame.Pixels[i].B;
            }
        }
        else
        {
            // Smoothing is defined per 1/30 s so it feels the same at any frame rate.
            double dt = double.IsNaN(_lastT) ? 1.0 / 30 : Math.Clamp(t - _lastT, 0, 0.5);
            double keep = Math.Pow(Math.Clamp(smoothing, 0, 0.98), dt * 30);
            for (int i = 0; i < frame.Pixels.Length; i++)
            {
                var px = frame.Pixels[i];
                _smooth[i * 3] = _smooth[i * 3] * keep + px.R * (1 - keep);
                _smooth[i * 3 + 1] = _smooth[i * 3 + 1] * keep + px.G * (1 - keep);
                _smooth[i * 3 + 2] = _smooth[i * 3 + 2] * keep + px.B * (1 - keep);
            }
        }
        _lastT = t;

        double r = 0, g = 0, b = 0;
        int n = _w * _h;
        for (int i = 0; i < n; i++) { r += _smooth[i * 3]; g += _smooth[i * 3 + 1]; b += _smooth[i * 3 + 2]; }
        _average = Saturate(r / n, g / n, b / n);
    }

    public Rgb Evaluate(in LedPoint p, double t)
    {
        if (_smooth is null) return Rgb.Black;
        if (mode == ScreenMode.Average) return _average;
        int ix = Math.Clamp((int)(p.X * _w), 0, _w - 1);
        int iy = Math.Clamp((int)(p.Y * _h), 0, _h - 1);
        int i = (iy * _w + ix) * 3;
        return Saturate(_smooth[i], _smooth[i + 1], _smooth[i + 2]);
    }

    private Rgb Saturate(double r, double g, double b)
    {
        double grey = (r + g + b) / 3;
        double s = Math.Clamp(saturation, 0, 3);
        static byte C(double v) => (byte)Math.Clamp(Math.Round(v), 0, 255);
        return new Rgb(C(grey + (r - grey) * s), C(grey + (g - grey) * s), C(grey + (b - grey) * s));
    }
}

/// <summary>The whole case shows a colour for a live value, for example GPU temperature from cool blue to hot red.</summary>
public sealed class MonitorEffect(IMetricSource? source, MetricKind metric, double min, double max, IReadOnlyList<Rgb> colors) : IFrameEffect
{
    private Rgb _color = colors.Count > 0 ? colors[0] : Rgb.White;

    /// <summary>Position in the palette for the latest value, 0..1, or null when the value is unavailable.</summary>
    public double? Level { get; private set; }

    public void BeginFrame(double t)
    {
        var v = source?.Read(metric);
        if (v is null)
        {
            Level = null;
            return;
        }
        double span = Math.Max(1e-6, max - min);
        Level = Math.Clamp((v.Value - min) / span, 0, 1);
        _color = Palette.Sample(colors, Level.Value, wrap: false);
    }

    public Rgb Evaluate(in LedPoint p, double t) => _color;
}
