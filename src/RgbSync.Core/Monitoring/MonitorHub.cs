using RgbSync.Core.Inputs;

namespace RgbSync.Core.Monitoring;

/// <summary>
/// Takes one reading a second and hands it to everything that needs it: history, health alerts, the crash log,
/// the running render and the cooling check. Readings come in on a background thread, because the crash log waits for
/// the disk; everything the window reads goes through the same lock. Events are raised on the thread that caused them.
/// </summary>
public sealed class MonitorHub : IMetricSource, IDisposable
{
    private const int RecentCount = 300;
    private readonly object _lock = new();
    private readonly Queue<Readings> _recent = new();
    private volatile Readings? _now;
    private readonly CpuLoadGenerator _load = new();

    public MonitorHub(string folder, HealthSettings settings)
    {
        Settings = settings;
        History = new HistoryStore(Path.Combine(folder, "history"));
        Renders = new RenderLog(Path.Combine(folder, "renders.json"));
        Cooling = new CoolingHistory(Path.Combine(folder, "cooling-checks.json"));
        Crashes = new CrashLog(Path.Combine(folder, "crashlog"));
        Health = new HealthMonitor(settings);
    }

    public HealthSettings Settings { get; }
    public HistoryStore History { get; }
    public RenderLog Renders { get; }
    public CoolingHistory Cooling { get; }
    public CrashLog Crashes { get; }
    public HealthMonitor Health { get; }
    public CoolingCheckRun? Check { get; private set; }

    /// <summary>The newest readings, or null when nothing has been read in the last few seconds.</summary>
    public Readings? Now => _now is { } r && (DateTime.UtcNow - r.TimeUtc).TotalSeconds < 6 ? r : null;
    /// <summary>The last five minutes, oldest first.</summary>
    public IReadOnlyList<Readings> Recent { get { lock (_lock) return _recent.ToArray(); } }
    /// <summary>Problems going on right now.</summary>
    public IReadOnlyList<HealthAlert> ActiveAlerts { get { lock (_lock) return Health.Active.ToArray(); } }
    /// <summary>Reads or changes the logs safely while readings come in.</summary>
    public T Locked<T>(Func<T> read) { lock (_lock) return read(); }

    public event Action<HealthAlert>? Alert;
    /// <summary>A cooling check ended, well or not.</summary>
    public event Action<CoolingCheckRun>? CheckEnded;

    public double? Read(MetricKind kind) => Now is not { } r ? null : kind switch
    {
        MetricKind.GpuTemperature => r.GpuTemp,
        MetricKind.GpuLoad => r.GpuLoad,
        MetricKind.CpuLoad => r.CpuLoad,
        MetricKind.CpuTemperature => r.CpuTemp,
        _ => null,
    };

    public void Add(Readings r)
    {
        lock (_lock) AddLocked(r);
    }

    private void AddLocked(Readings r)
    {
        _now = r;
        _recent.Enqueue(r);
        while (_recent.Count > RecentCount) _recent.Dequeue();

        // The crash log comes first: it has to be on the disk if the PC stops a moment later. When the disk is full or
        // busy, the alerts and the running check still need this reading: the check is what stops the CPU load when it gets hot.
        Exception? disk = null;
        Write(() => Crashes.Add(r), ref disk);
        Write(() => Renders.Add(r), ref disk);
        Write(() => History.Add(r), ref disk);
        foreach (var a in Health.Check(r)) Alert?.Invoke(a);

        if (Check is { Running: true } check)
        {
            check.Feed(r);
            FollowCheck(check);
        }
        if (disk != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(disk);
    }

    private static void Write(Action save, ref Exception? problem)
    {
        try { save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { problem ??= ex; }
    }

    public CoolingCheckRun StartCoolingCheck(DateTime nowUtc)
    {
        lock (_lock) return Check is { Running: true } c ? c : Check = new CoolingCheckRun(nowUtc);
    }

    public void CancelCoolingCheck()
    {
        lock (_lock)
        {
            if (Check is not { Running: true } check) return;
            check.Cancel();
            FollowCheck(check);
        }
    }

    /// <summary>
    /// Call when no reading came in. A running check must not keep the CPU busy without anyone watching the temperature.
    /// </summary>
    public void NoReading(DateTime nowUtc)
    {
        lock (_lock)
        {
            if (Check is not { Running: true } check) return;
            check.Feed(new Readings { TimeUtc = nowUtc });
            FollowCheck(check);
        }
    }

    private void FollowCheck(CoolingCheckRun check)
    {
        if (check.LoadWanted) _load.Start(); else _load.Stop();
        if (check.Running) return;
        Exception? disk = null;
        if (check.Result is { } result)
        {
            // The result counts even when the disk is full. Whoever waits for the end of the check has to hear about it.
            Write(() => Cooling.Add(result), ref disk);
            if (Settings.CoolingAlerts && Cooling.NeedsCleaning)
                Alert?.Invoke(new HealthAlert("cooling", AlertKind.Cooling, $"Cooling is {Cooling.WarmerThanNew:0.0} °C warmer than when new, time to clean",
                    "Dust is the usual cause. Clean the filters, then run the check again.", result.TimeUtc));
        }
        CheckEnded?.Invoke(check);
        if (disk != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(disk);
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _load.Dispose();
            // Nothing can be done about a full or protected disk here, and closing has to go on.
            Exception? disk = null;
            Write(History.Flush, ref disk);
            Write(Crashes.EndClean, ref disk);
        }
    }
}
