using RgbSync.Core.Monitoring;

namespace RgbSync.Core.Fans;

/// <summary>
/// Measures the fans one after the other: full speed, then slower in steps until the fan stops, then up again until it starts.
/// The CPU header never goes below its minimum. It ends by itself when something gets warm or the readings stop.
/// </summary>
public sealed class CalibrationRun
{
    public const double StopAtTemp = 80, StartBelowTemp = 65;
    private const double StoppedRpm = 100, RunningRpm = 200;
    private const int FullSeconds = 9, StepSeconds = 6, StartSeconds = 4;
    private static readonly double[] Steps = { 100, 80, 60, 50, 40, 35, 30, 25, 20, 15, 10, 5, 0 };

    private readonly List<string> _headers;
    private int _header, _step;
    private bool _starting;
    private double _startPercent;
    private DateTime? _since, _last;
    private DateTime _lastGood;
    private int _wrong;
    private readonly List<double> _rpms = new();
    private FanCalibration _now = new();

    public CalibrationRun(IEnumerable<string> headers, DateTime now)
    {
        _headers = headers.ToList();
        _lastGood = now;
        if (_headers.Count == 0) Problem = "There is no fan to measure.";
    }

    public string? Problem { get; private set; }
    public bool Running => Problem is null && _header < _headers.Count;
    public bool Finished => Problem is null && _header >= _headers.Count;
    public string? Header => Running ? _headers[_header] : null;
    public double Percent => _starting ? _startPercent : Steps[_step];
    public Dictionary<string, FanCalibration> Results { get; } = new();
    public double Progress => _headers.Count == 0 ? 1 : Math.Min(1, (_header + Math.Min(1, (_step + (_starting ? 1 : 0)) / (double)Steps.Length)) / _headers.Count);

    public void Cancel() { if (Running) Problem = "Stopped."; }

    /// <summary>Why it can't start now, or null.</summary>
    public static string? CannotStart(Readings? r) =>
        r?.CpuTemp is null || r.Fans.Count == 0 ? "The temperature readings are missing."
        : r.CpuTemp >= StartBelowTemp || r.GpuTemp >= StartBelowTemp ? $"The PC is busy. Wait until the CPU and the graphics card are below {StartBelowTemp:0} °C."
        : null;

    /// <param name="r">The newest readings, or null when there are none.</param>
    /// <param name="controlled">The helper confirms that this header runs at our speed.</param>
    public void Feed(DateTime now, Readings? r, bool controlled, string? helperProblem)
    {
        if (!Running) return;
        if (_last is { } l && (now - l).TotalSeconds is > 15 or < 0) { Problem = "The PC slept, so the measurement stopped."; return; }
        _last = now;
        var fan = r?.Fans.FirstOrDefault(f => f.Header == Header);
        if (r?.CpuTemp is null || fan is null)
        {
            if ((now - _lastGood).TotalSeconds > 5) Problem = "The readings stopped, so the measurement stopped too.";
            return;
        }
        _lastGood = now;
        if (r.CpuTemp >= StopAtTemp || r.GpuTemp >= StopAtTemp) { Problem = "It got too warm, so the measurement stopped. Try again when the PC has little to do."; return; }
        _wrong = controlled && helperProblem is null ? 0 : _wrong + 1;
        if (_wrong > 8) { Problem = helperProblem ?? "The sensor helper didn't take over the fan."; return; }
        if (!controlled) return;

        _since ??= now;
        double seconds = (now - _since.Value).TotalSeconds;
        double wait = _starting ? StartSeconds : _step == 0 ? FullSeconds : StepSeconds;
        if (seconds > wait - 2.5) _rpms.Add(fan.Rpm);
        if (seconds < wait) return;
        double rpm = _rpms.Average();
        _rpms.Clear();
        _since = null;

        if (_starting)
        {
            if (rpm >= RunningRpm) { Done(now, _startPercent); return; }
            _startPercent += 5;
            if (_startPercent > 60) { _now.Responds = false; Done(now, 60); }
            return;
        }
        if (_step == 0)
        {
            if (rpm < RunningRpm) { Problem = $"{Header} shows no speed at 100%, so it can't be measured."; return; }
            _now = new FanCalibration { TopRpm = Math.Round(rpm) };
        }
        _now.Points.Add(new CalibrationPoint(Percent, Math.Round(rpm)));
        if (rpm < StoppedRpm)
        {
            _now.Stopped = true;
            _starting = true;
            _startPercent = Percent + 5;
            return;
        }
        if (_step + 1 >= Steps.Length || Steps[_step + 1] < FanGuard.MinimumFor(Header!)) Done(now, Percent);
        else _step++;
    }

    private void Done(DateTime now, double lowest)
    {
        _now.TimeUtc = now;
        _now.LowestStable = lowest;
        // A fan that hardly slows down doesn't listen to the percentage.
        if (!_now.Stopped && _now.Points[^1].Rpm > _now.TopRpm * 0.9) _now.Responds = false;
        Results[Header!] = _now;
        _header++;
        _step = 0;
        _starting = false;
    }
}
