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
            EffectType.Christmas => new ChristmasEffect(s.Speed, s.Pulse),
            EffectType.Gold => new GoldEffect(s.Speed, s.Pulse, s.Glints),
            EffectType.Fireworks => new FireworksEffect(s.Speed),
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

/// <summary>
/// Every fan and the pump carry a wreath of red, warm white and green that turns slowly. Other parts are one colour each
/// and take turns, so the two memory sticks are red and green at the same time. Single lights twinkle in warm white.
/// </summary>
public sealed class ChristmasEffect(double speed, double twinkle) : IEffect
{
    private static readonly Rgb Red = new(255, 0, 0), Green = new(0, 185, 30), Warm = new(255, 165, 80);
    // Red and green get the long stretches and warm white the short ones between them.
    private static readonly Rgb[] Wreath = { Red, Red, Red, Warm, Green, Green, Green, Warm };

    public Rgb Evaluate(in LedPoint p, double t)
    {
        var color = Palette.Sample(Wreath, p.IsRing ? p.Angle - t * speed : p.Device * 0.5 + p.X - 0.5 - t * speed * 0.5);
        // Each light has its own rhythm: mostly dark, then a soft glint of about a second.
        double own = Noise.At(p.Device, p.Led), rhythm = Math.Sin(2 * Math.PI * (t / (5 + 5 * own) + own * 7));
        double glint = Math.Clamp(twinkle, 0, 1) * Math.Pow(Math.Max(0, rhythm), 12);
        return Rgb.Lerp(color.Scale(1 - 0.35 * Math.Clamp(twinkle, 0, 1)), Warm, glint);
    }
}

/// <summary>Molten gold: deep amber and bright gold flow slowly across the whole case, all of it breathes together, and single lights glint. No blue, so it never looks pale.</summary>
public sealed class GoldEffect(double speed, double pulse, double glints) : IEffect
{
    private static readonly Rgb Deep = new(175, 70, 0), Gold = new(255, 145, 0), Bright = new(255, 185, 0), Shine = new(255, 200, 25);

    public Rgb Evaluate(in LedPoint p, double t)
    {
        // Two slow waves in different directions, so the pattern doesn't visibly repeat.
        double one = Math.Sin(2 * Math.PI * (0.7 * p.X + 0.5 * p.Y - t * speed)), two = Math.Sin(2 * Math.PI * (0.6 * p.X - 0.9 * p.Y + t * speed * 0.62) + 1);
        double level = 0.5 + 0.3 * one + 0.2 * two;
        var color = level < 0.6 ? Rgb.Lerp(Deep, Gold, level / 0.6) : Rgb.Lerp(Gold, Bright, (level - 0.6) / 0.4);
        // Each light has its own rhythm, like Christmas.
        double own = Noise.At(p.Device, p.Led), rhythm = Math.Sin(2 * Math.PI * (t / (6 + 6 * own) + own * 7));
        color = Rgb.Lerp(color, Shine, Math.Clamp(glints, 0, 1) * Math.Pow(Math.Max(0, rhythm), 12));
        // Two breaths per wave, squared like Breathing, so it looks even to the eye.
        double light = 0.5 + 0.5 * Math.Cos(t * speed * 4 * Math.PI);
        return color.Scale(1 - Math.Clamp(pulse, 0, 0.95) * (1 - light * light));
    }
}

/// <summary>
/// Rockets rise from below and open into rings of light that grow, glow and fade across the case. Everything follows
/// from the time, so it looks the same on every part and never repeats in a noticeable way.
/// </summary>
public sealed class FireworksEffect(double speed) : IEffect
{
    private const double Rise = 1.8, Burst = 4, Ground = 1.12;
    private static readonly Rgb Night = new(1, 5, 40), Rocket = new(255, 110, 0);
    // Fully saturated, one after the other so that every colour gets its turn; red and green come twice.
    private static readonly Rgb Red = new(255, 0, 0), Green = new(0, 255, 20);
    private static readonly Rgb[] Shells =
        { Red, new(0, 50, 255), Green, new(255, 0, 130), new(0, 210, 255), Red, new(140, 0, 255), Green, new(255, 130, 0) };

    public Rgb Evaluate(in LedPoint p, double t)
    {
        double every = 1 / Math.Clamp(speed, 0.02, 3);
        double r = 0, g = 0, b = 0, weights = 0, dark = 1;
        // The strongest light decides the colour, so bursts that overlap stay bold instead of mixing to yellow or white.
        void Add(Rgb c, double light)
        {
            double w = light * light;
            r += c.R * w; g += c.G * w; b += c.B * w; weights += w;
            dark *= 1 - Math.Min(1, light);
        }
        // Start with a rocket already on its way, so the case isn't dark at first.
        for (int i = (int)Math.Floor((t - Rise - Burst) / every) - 1; i * every <= t; i++)
        {
            double age = t - (i + 0.6 * Noise.At(i, 1)) * every;
            if (age < 0 || age > Rise + Burst) continue;
            double x = 0.12 + 0.78 * Noise.At(i, 2), top = 0.12 + 0.4 * Noise.At(i, 3);
            // The rocket's own light, which dies away softly while the burst opens.
            if (age < Rise + 0.6)
            {
                double up = Math.Min(1, age / Rise), y = Ground + (top - Ground) * (1 - Math.Pow(1 - up, 1.3));
                double dx = p.X - x, dy = p.Y - y;
                Add(Rocket, 0.7 * Math.Exp(-(dx * dx + dy * dy) / 0.012) * Math.Min(1, up * 3) * Math.Min(1, (Rise + 0.6 - age) / 0.6));
            }
            if (age < Rise) continue;
            age -= Rise;
            var shell = Shells[(i % Shells.Length + Shells.Length) % Shells.Length];
            double d = Math.Sqrt((p.X - x) * (p.X - x) + (p.Y - top) * (p.Y - top));
            double radius = 0.45 * (1 - Math.Exp(-1.6 * age)), off = (d - radius) / 0.13;
            double open = Smooth(age / 0.7), left = 1 - age / Burst;
            double fade = open * left * left;
            // The ring itself, and the glow it leaves behind inside.
            Add(shell, fade * (Math.Exp(-off * off) + 0.45 * Smooth(Math.Max(0, (radius - d) / 0.2))));
            Add(shell, 0.6 * open * Math.Exp(-age * 2.5) * Math.Exp(-d * d / 0.02));
        }
        static double Smooth(double x) => x >= 1 ? 1 : x * x * (3 - 2 * x);
        if (weights < 1e-12) return Night;
        // Opposite colours, such as green and pink, still pass through grey where they meet: take most of that grey out.
        double grey = 0.8 * Math.Min(r, Math.Min(g, b)), most = Math.Max(r, Math.Max(g, b)), scale = most / (most - grey) / weights;
        byte Mix(double sum, byte night) => (byte)Math.Min(255, (sum - grey) * scale * (1 - dark) + night * dark);
        return new Rgb(Mix(r, Night.R), Mix(g, Night.G), Mix(b, Night.B));
    }
}

/// <summary>Random-looking numbers from 0 to 1 that are the same every time for the same input.</summary>
internal static class Noise
{
    public static double At(int a, int b)
    {
        unchecked
        {
            uint h = (uint)a * 374761393u + (uint)b * 668265263u + 1274126177u;
            h = (h ^ (h >> 13)) * 1274126177u;
            h = (h ^ (h >> 16)) * 2246822519u;
            return (h ^ (h >> 13)) / 4294967296.0;
        }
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
