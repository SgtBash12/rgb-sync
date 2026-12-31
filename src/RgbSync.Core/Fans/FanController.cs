using RgbSync.Core.Monitoring;

namespace RgbSync.Core.Fans;

/// <summary>
/// Turns readings into fan speeds once a second. Either every fan is controlled or none: a mix of BIOS and program control
/// can confuse Gigabyte's own fan controller.
/// </summary>
public sealed class FanController(CoolingSettings settings)
{
    public static readonly TimeSpan FindTime = TimeSpan.FromSeconds(6);
    private readonly object _lock = new();
    private readonly Dictionary<string, FanFollower> _followers = new();
    private CoolingSettings _settings = settings;
    private (string Header, double Percent, DateTime Until)? _try;
    private Dictionary<string, FanSettings> _drafts = new();

    public CalibrationRun? Calibration { get; private set; }
    /// <summary>Raised on the reading thread when a calibration ended, well or not.</summary>
    public event Action<CalibrationRun>? CalibrationEnded;

    /// <summary>The header that runs a test right now, where a stop is expected.</summary>
    public string? Testing { get { lock (_lock) return Calibration is { Running: true } c ? c.Header : null; } }
    public T Locked<T>(Func<CoolingSettings, T> use) { lock (_lock) return use(_settings); }

    /// <summary>A curve that is being edited applies at once, before it is saved. Null goes back to the saved one.</summary>
    public void Draft(string header, FanSettings? draft)
    {
        lock (_lock) { if (draft is null) _drafts.Remove(header); else _drafts[header] = draft.Clone(); }
    }

    /// <summary>The curves that are in use but not saved, so an editor that opens later can show them.</summary>
    public Dictionary<string, FanSettings> Drafts() { lock (_lock) return _drafts.ToDictionary(d => d.Key, d => d.Value.Clone()); }

    /// <summary>Runs one fan at this speed for a few seconds, to hear which one it is or whether it hums.</summary>
    public void Try(string header, double percent, DateTime now) { lock (_lock) _try = (header, percent, now + FindTime); }

    public string? StartCalibration(Readings? r, IEnumerable<string> headers, DateTime now)
    {
        if (CalibrationRun.CannotStart(r) is { } no) return no;
        lock (_lock) { if (Calibration is not { Running: true }) Calibration = new CalibrationRun(headers, now); }
        return Calibration.Problem;
    }

    public void CancelCalibration()
    {
        CalibrationRun? c;
        lock (_lock) { c = Calibration; if (c is not { Running: true }) return; c.Cancel(); }
        CalibrationEnded?.Invoke(c);
    }

    /// <summary>The speeds to ask for, or null when the BIOS should have the fans.</summary>
    /// <param name="r">The newest readings from the helper, or null when there are none.</param>
    /// <param name="known">Headers with a fan.</param>
    /// <param name="hold">Something else needs the BIOS to run the fans, for example the cooling check.</param>
    public FanCommand? Next(DateTime now, Readings? r, FanStatus? status, IReadOnlyCollection<string> known, bool hold)
    {
        CalibrationRun? ended = null;
        FanCommand? command;
        lock (_lock)
        {
            if (Calibration is { Running: true } run)
            {
                run.Feed(now, r, status?.Controlled.Contains(run.Header!) == true, status?.Problem);
                if (!run.Running)
                {
                    ended = run;
                    foreach (var (h, result) in run.Results)
                    {
                        var f = _settings.For(h);
                        f.Calibration = result;
                        _settings.Fans[h] = f;
                        if (_drafts.TryGetValue(h, out var draft)) draft.Calibration = result;
                    }
                }
            }
            if (_try is { } t && now >= t.Until) _try = null;
            command = Build(now, r, known, hold);
        }
        if (ended != null) CalibrationEnded?.Invoke(ended);
        return command;
    }

    private FanCommand? Build(DateTime now, Readings? r, IReadOnlyCollection<string> known, bool hold)
    {
        var test = Calibration is { Running: true } c ? (c.Header!, c.Percent) : _try is { } t ? (t.Header, t.Percent) : ((string, double)?)null;
        if (r is null || (test is null && (!_settings.FanControl || hold))) { _followers.Clear(); return null; }
        var fans = new Dictionary<string, double>();
        foreach (var header in known)
        {
            if (r.Fans.All(f => f.Header != header)) continue;
            var s = _drafts.TryGetValue(header, out var d) ? d : _settings.For(header);
            // A lost sensor hands this fan to the BIOS.
            if (FanCurve.Demand(s.Source, r) is not { } temp) { _followers.Remove(header); continue; }
            if (!_followers.TryGetValue(header, out var f)) _followers[header] = f = new FanFollower(header);
            fans[header] = Math.Round(f.Next(now, temp, s));
        }
        if (test is { } x) fans[x.Item1] = x.Item2;
        return fans.Count > 0 ? new FanCommand { Fans = fans } : null;
    }
}
