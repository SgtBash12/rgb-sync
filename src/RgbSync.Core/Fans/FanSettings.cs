using RgbSync.Core.Monitoring;

namespace RgbSync.Core.Fans;

public enum FanSource { Cpu, Gpu, Hotter }

public sealed record CurvePoint(double Temp, double Percent);

/// <summary>What calibration measured for one header.</summary>
public sealed class FanCalibration
{
    public DateTime TimeUtc { get; set; }
    public double TopRpm { get; set; }
    /// <summary>The slowest percentage where the fan still turns, and starts again by itself after standing still.</summary>
    public double LowestStable { get; set; }
    /// <summary>The fan stopped during the test. False when it turned at the slowest speed that was tried.</summary>
    public bool Stopped { get; set; }
    /// <summary>The speed followed the percentage. False usually means the header is on the wrong mode in the BIOS.</summary>
    public bool Responds { get; set; } = true;
    public List<CalibrationPoint> Points { get; set; } = new();
}

public sealed record CalibrationPoint(double Percent, double Rpm);

public sealed class FanSettings
{
    public FanSource Source { get; set; } = FanSource.Hotter;
    public List<CurvePoint> Curve { get; set; } = new();
    /// <summary>It has to be warmer for this long before the fan speeds up, so short spikes stay quiet.</summary>
    public double UpSeconds { get; set; } = 3;
    public double DownSeconds { get; set; } = 10;
    /// <summary>The fan jumps over this range, because it hums or rattles there. Off when both are equal.</summary>
    public double NoisyFrom { get; set; }
    public double NoisyTo { get; set; }
    public FanCalibration? Calibration { get; set; }

    public FanSettings Clone() => new()
    {
        Source = Source, Curve = Curve.ToList(), UpSeconds = UpSeconds, DownSeconds = DownSeconds,
        NoisyFrom = NoisyFrom, NoisyTo = NoisyTo, Calibration = Calibration,
    };

    public bool SameAs(FanSettings o) => Source == o.Source && Curve.SequenceEqual(o.Curve) && UpSeconds == o.UpSeconds
        && DownSeconds == o.DownSeconds && NoisyFrom == o.NoisyFrom && NoisyTo == o.NoisyTo;

    public static FanSettings Default(string header) => FanGuard.IsCooler(header)
        ? new() { Source = FanSource.Cpu, Curve = { new(45, 35), new(60, 45), new(75, 65), new(85, 85), new(95, 100) } }
        : new() { Source = FanSource.Hotter, Curve = { new(45, 30), new(60, 40), new(75, 55), new(85, 75), new(95, 100) } };

    /// <summary>The pump and radiator cool the CPU, so their header can't follow the graphics card alone.</summary>
    public static bool CanFollow(string header, FanSource source) => source != FanSource.Gpu || !FanGuard.IsCooler(header);

    /// <summary>The slowest speed this header gets: what calibration found plus a margin, or a careful guess before it.</summary>
    public double Minimum(string header)
    {
        double lowest = Calibration is { Responds: true } c ? Math.Max(10, c.LowestStable + (c.Stopped ? 3 : 0)) : 25;
        return Math.Clamp(Math.Max(lowest, FanGuard.MinimumFor(header)), 0, 100);
    }

    /// <summary>The settings file can be edited or damaged. Whatever is in it, the result is a curve that cools.</summary>
    public void Clean(string header)
    {
        const double lowTemp = FanCurve.MinTemp, highTemp = FanCurve.MaxTemp;
        if (!Enum.IsDefined(Source) || !CanFollow(header, Source)) Source = FanSource.Hotter;
        Curve = (Curve ?? new()).Where(p => p is not null && double.IsFinite(p.Temp) && double.IsFinite(p.Percent))
            .Select(p => new CurvePoint(Math.Clamp(p.Temp, lowTemp, highTemp), Math.Clamp(p.Percent, 0, 100)))
            .OrderBy(p => p.Temp).DistinctBy(p => p.Temp).Take(FanCurve.MaxPoints).ToList();
        if (Curve.Count < 2) { var d = Default(header); Curve = d.Curve; }
        // Warmer never means slower.
        double top = 0;
        for (int i = 0; i < Curve.Count; i++) Curve[i] = Curve[i] with { Percent = top = Math.Max(top, Curve[i].Percent) };
        UpSeconds = double.IsFinite(UpSeconds) ? Math.Clamp(UpSeconds, 0, 30) : 3;
        DownSeconds = double.IsFinite(DownSeconds) ? Math.Clamp(DownSeconds, 0, 120) : 10;
        if (!double.IsFinite(NoisyFrom) || !double.IsFinite(NoisyTo) || NoisyFrom >= NoisyTo) NoisyFrom = NoisyTo = 0;
        NoisyFrom = Math.Clamp(NoisyFrom, 0, 100);
        NoisyTo = Math.Clamp(NoisyTo, 0, 100);
        if (Calibration is { } c && (!double.IsFinite(c.LowestStable) || c.LowestStable is < 0 or > 100 || !double.IsFinite(c.TopRpm) || c.Points is null)) Calibration = null;
    }
}

public sealed class CoolingSettings
{
    /// <summary>Off until the person turns it on. The BIOS runs the fans until then.</summary>
    public bool FanControl { get; set; }
    public Dictionary<string, FanSettings> Fans { get; set; } = new();

    /// <summary>The settings of one header, or the normal ones when it has none. Changes to those aren't kept.</summary>
    public FanSettings For(string header)
    {
        return Fans.TryGetValue(header, out var f) && f is not null ? f : FanSettings.Default(header);
    }

    public void Clean()
    {
        Fans ??= new();
        foreach (var (h, f) in Fans.ToList())
            if (f is null) Fans.Remove(h);
            else f.Clean(h);
    }
}

public static class FanCurve
{
    public const double MinTemp = 30, MaxTemp = 100, FullAt = 95;
    public const int MaxPoints = 12;

    /// <summary>Speed for a temperature: straight lines between the points, flat outside, and always full speed from 95 °C.</summary>
    public static double At(IReadOnlyList<CurvePoint> curve, double temp)
    {
        if (temp >= FullAt || curve.Count == 0) return 100;
        if (temp <= curve[0].Temp) return curve[0].Percent;
        for (int i = 1; i < curve.Count; i++)
            if (temp <= curve[i].Temp)
            {
                var (a, b) = (curve[i - 1], curve[i]);
                return a.Percent + (b.Percent - a.Percent) * (temp - a.Temp) / Math.Max(b.Temp - a.Temp, 0.001);
            }
        return curve[^1].Percent;
    }

    /// <summary>What a fan reacts to: the part it follows, or any part that is so hot that every fan has to help.</summary>
    public static double? Demand(FanSource source, Readings r) =>
        Temp(source, r) is not { } followed ? null
        : Math.Max(r.CpuTemp ?? 0, r.GpuTemp ?? 0) is var hottest && hottest >= FullAt ? hottest : followed;

    public static double? Temp(FanSource source, Readings r) => source switch
    {
        FanSource.Cpu => r.CpuTemp,
        FanSource.Gpu => r.GpuTemp,
        // One missing sensor must not hide that the other part is hot, but the fan can't follow a part nobody measures.
        _ => r.CpuTemp is { } c && r.GpuTemp is { } g ? Math.Max(c, g) : null,
    };
}

/// <summary>Follows one curve calmly: spikes and dips have to last, and the speed changes in small steps.</summary>
public sealed class FanFollower(string header)
{
    private const double UpPerSecond = 4, HotPerSecond = 20, DownPerSecond = 2;
    private readonly Queue<(DateTime Time, double Temp)> _recent = new();
    private double? _temp, _output;
    private bool _aboveNoise;

    /// <summary>The temperature the fan reacts to right now, and the speed from it.</summary>
    public double? Temp => _temp;

    public double Next(DateTime now, double temp, FanSettings s)
    {
        if (_recent.Count > 0 && (now - _recent.Last().Time).TotalSeconds is > 10 or < 0) { _recent.Clear(); _temp = null; }
        _recent.Enqueue((now, temp));
        double keep = Math.Max(s.UpSeconds, s.DownSeconds);
        while (_recent.Count > 1 && (now - _recent.Peek().Time).TotalSeconds > keep) _recent.Dequeue();
        double held = _temp ?? temp;
        var up = _recent.Where(x => (now - x.Time).TotalSeconds <= s.UpSeconds).Min(x => x.Temp);
        var down = _recent.Where(x => (now - x.Time).TotalSeconds <= s.DownSeconds).Max(x => x.Temp);
        if (up > held) held = up;
        else if (down < held) held = down;
        _temp = held;

        double min = s.Minimum(header);
        double target = Math.Max(min, FanCurve.At(s.Curve, held));
        double last = _output ?? target;
        double step = target >= 100 ? HotPerSecond : UpPerSecond;
        double next = Math.Clamp(target, last - DownPerSecond, last + step);
        _output = next;
        return SkipNoise(next, s, min);
    }

    private double SkipNoise(double v, FanSettings s, double min)
    {
        if (s.NoisyTo <= s.NoisyFrom) return v;
        if (v <= s.NoisyFrom) { _aboveNoise = false; return v; }
        if (v >= s.NoisyTo) { _aboveNoise = true; return v; }
        // Inside: stay on the side it came from until it is well across, so it doesn't hop back and forth.
        double middle = (s.NoisyFrom + s.NoisyTo) / 2, slack = (s.NoisyTo - s.NoisyFrom) / 4;
        if (v > middle + slack) _aboveNoise = true;
        else if (v < middle - slack) _aboveNoise = false;
        // The quieter side may be too slow for this fan.
        return _aboveNoise || s.NoisyFrom < min ? s.NoisyTo : s.NoisyFrom;
    }
}
