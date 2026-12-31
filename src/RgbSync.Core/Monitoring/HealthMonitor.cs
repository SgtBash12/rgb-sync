namespace RgbSync.Core.Monitoring;

public enum AlertKind { FanStopped, TooHot, Drive, Cooling }

public sealed record HealthAlert(string Key, AlertKind Kind, string Title, string Text, DateTime TimeUtc);

public sealed class HealthSettings
{
    public bool FanAlerts { get; set; } = true;
    public bool HeatAlerts { get; set; } = true;
    public bool DriveAlerts { get; set; } = true;
    public bool CoolingAlerts { get; set; } = true;
    public double CpuLimit { get; set; } = 95;
    public double GpuLimit { get; set; } = 85;
    /// <summary>Headers that have had a running fan, so a fan that never starts after a restart is noticed too.</summary>
    public HashSet<string> KnownFans { get; set; } = new();
    /// <summary>Own names for headers, for example "System Fan #1" → "Front fans".</summary>
    public Dictionary<string, string> FanNames { get; set; } = new();

    public string NameOf(string header) => FanNames.TryGetValue(header, out var n) && !string.IsNullOrWhiteSpace(n) ? n : header;
}

/// <summary>
/// Watches the readings and raises an alert once when something goes wrong, and again only after it was fine in between.
/// Short spikes and gaps (sleep, a helper restart) don't count.
/// </summary>
public sealed class HealthMonitor(HealthSettings settings)
{
    private const double StoppedRpm = 60, RunningRpm = 200;
    private const double StoppedSeconds = 8, HotSeconds = 10, DriveHotSeconds = 60, LearnSeconds = 30;
    /// <summary>After a start or a wake-up, fans get this long to spin up.</summary>
    private const double SpinUpSeconds = 30;
    /// <summary>A header told to run this slow is allowed to stand still.</summary>
    private const double CommandedStopPercent = 5;

    private sealed class Condition
    {
        public DateTime? Since;
        public DateTime? FineSince;
        public bool Raised;
    }

    private readonly Dictionary<string, Condition> _conditions = new();
    private readonly Dictionary<string, HealthAlert> _active = new();
    private readonly Dictionary<string, double> _ran = new();
    private DateTime? _last;
    private DateTime _settledAt = DateTime.MinValue;

    /// <summary>The header a calibration is stopping on purpose.</summary>
    public Func<string?>? Testing { get; set; }

    /// <summary>Problems that are going on right now.</summary>
    public IReadOnlyCollection<HealthAlert> Active => _active.Values;

    /// <summary>A header was seen running for the first time; the settings should be saved.</summary>
    public event Action? FansLearned;

    /// <summary>Feeds one reading and returns the alerts that start with it.</summary>
    public List<HealthAlert> Check(Readings r)
    {
        var now = r.TimeUtc;
        double step = _last is { } l ? (now - l).TotalSeconds : double.NaN;
        if (double.IsNaN(step) || step > 10 || step < 0)
        {
            // First reading, or the PC slept: start counting from here.
            foreach (var c in _conditions.Values) c.Since = c.FineSince = null;
            _settledAt = now.AddSeconds(SpinUpSeconds);
            step = 0;
        }
        _last = now;
        var raised = new List<HealthAlert>();

        void Rule(string key, bool enabled, bool bad, double seconds, AlertKind kind, Func<(string Title, string Text)> message)
        {
            if (!_conditions.TryGetValue(key, out var c)) _conditions[key] = c = new Condition();
            if (!enabled || !bad)
            {
                c.Since = null;
                c.FineSince ??= now;
                // It has to be fine for a while before the same thing can be reported again.
                if (!enabled || (now - c.FineSince.Value).TotalSeconds >= 30)
                {
                    c.Raised = false;
                    _active.Remove(key);
                }
                return;
            }
            c.FineSince = null;
            c.Since ??= now;
            if (c.Raised || (now - c.Since.Value).TotalSeconds < seconds) return;
            c.Raised = true;
            var (title, text) = message();
            var a = new HealthAlert(key, kind, title, text, now);
            _active[key] = a;
            raised.Add(a);
        }

        var testing = Testing?.Invoke();
        foreach (var f in r.Fans)
        {
            bool known = settings.KnownFans.Contains(f.Header);
            if (!known && f.Rpm >= RunningRpm)
            {
                _ran[f.Header] = _ran.GetValueOrDefault(f.Header) + step;
                if (_ran[f.Header] >= LearnSeconds)
                {
                    settings.KnownFans.Add(f.Header);
                    FansLearned?.Invoke();
                }
            }
            bool allowedToStop = f.Percent is { } p && p <= CommandedStopPercent;
            bool stopped = known && f.Rpm < StoppedRpm && !allowedToStop && f.Header != testing && now >= _settledAt;
            Rule("fan:" + f.Header, settings.FanAlerts, stopped, StoppedSeconds, AlertKind.FanStopped, () =>
            {
                var others = r.Fans.Where(o => o.Header != f.Header && settings.KnownFans.Contains(o.Header)).ToList();
                string rest = others.Count == 0 ? "" : others.All(o => o.Rpm >= StoppedRpm) ? "The other fans are running. " : "";
                bool cooler = f.Header.StartsWith("CPU", StringComparison.OrdinalIgnoreCase) || f.Header.Contains("Pump", StringComparison.OrdinalIgnoreCase);
                return ($"{settings.NameOf(f.Header)} has stopped",
                    cooler ? rest + "This header can carry the CPU cooler. Save your work, shut the PC down and check the cable."
                           : rest + "Check for a loose cable.");
            });
        }

        void Hot(string key, double? temp, double limit, double seconds, string what, string advice) =>
            Rule(key, settings.HeatAlerts, temp is { } t && (t >= limit || (_active.ContainsKey(key) && t >= limit - 5)), seconds, AlertKind.TooHot,
                () => ($"{what} is too hot, {temp:0} °C", advice));
        Hot("hot:cpu", r.CpuTemp, settings.CpuLimit, HotSeconds, "The CPU", "Check that the pump and the radiator fans are running.");
        Hot("hot:gpu", r.GpuTemp, settings.GpuLimit, HotSeconds, "The graphics card", "Check that its fans turn and that air can get into the case.");

        foreach (var d in r.Drives)
        {
            Rule("drive-life:" + d.Id, settings.DriveAlerts, d.LifeLeft < 10 || (d.SpareLimit > 0 && d.SpareLeft < d.SpareLimit), 0, AlertKind.Drive,
                () => ($"{d.Name} is wearing out", "Back up its files and plan a replacement."));
            Rule("drive-full:" + d.Id, settings.DriveAlerts, d.UsedPercent > 95, 0, AlertKind.Drive,
                () => ($"{d.Name} is almost full", $"{d.UsedPercent:0}% is used. SSDs get slow when they are full."));
            Rule("drive-hot:" + d.Id, settings.DriveAlerts, d.Temperature >= (d.WarningTemperature ?? 80), DriveHotSeconds, AlertKind.Drive,
                () => ($"{d.Name} is hot, {d.Temperature:0} °C", "It slows itself down to stay safe. More air over the drive helps."));
        }
        return raised;
    }

    /// <summary>The person took this fan out: stop expecting it.</summary>
    public void ForgetFan(string header)
    {
        settings.KnownFans.Remove(header);
        _ran.Remove(header);
        _conditions.Remove("fan:" + header);
        _active.Remove("fan:" + header);
    }
}
