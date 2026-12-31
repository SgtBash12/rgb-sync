using System.Text.Json;
using RgbSync.Core.Storage;

namespace RgbSync.Core.Monitoring;

public sealed class CoolingResult
{
    public DateTime TimeUtc { get; set; }
    /// <summary>CPU temperature minus the air in the case, averaged over the end of the load.</summary>
    public double Rise { get; set; }
    public double CpuTemp { get; set; }
    public double CaseTemp { get; set; }
    public double? CpuPower { get; set; }
}

/// <summary>Results of earlier cooling checks and what they mean.</summary>
public sealed class CoolingHistory
{
    /// <summary>This much warmer than when new means dust or a cooler problem.</summary>
    public const double CleanAt = 5;
    public static readonly TimeSpan Interval = TimeSpan.FromDays(30);

    private readonly string _path;
    private readonly List<CoolingResult> _results;

    public CoolingHistory(string path)
    {
        _path = path;
        try { _results = File.Exists(path) ? JsonSerializer.Deserialize<List<CoolingResult>>(File.ReadAllText(path)) ?? new() : new(); }
        catch (Exception ex) when (ex is JsonException or IOException) { _results = new(); }
    }

    public IReadOnlyList<CoolingResult> Results => _results;

    public void Add(CoolingResult r)
    {
        _results.Add(r);
        SettingsStore.WriteAtomic(_path, JsonSerializer.Serialize(_results));
    }

    /// <summary>
    /// The rise as it would be at the power of the first check. The rise follows the power, so without this a CPU that
    /// used less power one month would look better cooled.
    /// </summary>
    public double Comparable(CoolingResult r) =>
        _results.Count > 0 && _results[0].CpuPower is > 20 && r.CpuPower is > 20 ? r.Rise * _results[0].CpuPower!.Value / r.CpuPower.Value : r.Rise;

    public double? CleanLine => _results.Count > 0 ? _results[0].Rise + CleanAt : null;

    /// <summary>How much warmer the newest check is than the first, or null with fewer than two.</summary>
    public double? WarmerThanNew => _results.Count > 1 ? Comparable(_results[^1]) - _results[0].Rise : null;
    public bool NeedsCleaning => WarmerThanNew >= CleanAt;

    /// <summary>Time for the monthly check. The first one is due straight away, so there is something to compare with.</summary>
    public bool IsDue(DateTime nowUtc) => _results.Count == 0 || nowUtc - _results[^1].TimeUtc >= Interval;
}

public enum CoolingPhase { Settling, Loading, Measuring, Done, Failed }

/// <summary>
/// One cooling check: two minutes without load, then eight minutes with every CPU thread busy; the last two are measured.
/// Feed it readings; it says when the load should run. It stops by itself if anything looks wrong.
/// </summary>
public sealed class CoolingCheckRun(DateTime startUtc)
{
    public static readonly TimeSpan Settle = TimeSpan.FromMinutes(2), Load = TimeSpan.FromMinutes(8), Measure = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan Total = Settle + Load;
    private const double StopAt = 98;

    private readonly List<(double Cpu, double Case, double? Power)> _samples = new();
    private readonly DateTime _start = startUtc;
    private DateTime _lastGood = startUtc;
    private int _hot, _busy;

    public CoolingPhase Phase { get; private set; } = CoolingPhase.Settling;
    public string? Problem { get; private set; }
    public CoolingResult? Result { get; private set; }
    public bool Running => Phase is CoolingPhase.Settling or CoolingPhase.Loading or CoolingPhase.Measuring;
    public bool LoadWanted => Phase is CoolingPhase.Loading or CoolingPhase.Measuring;
    public double Progress(DateTime nowUtc) => Math.Clamp((nowUtc - _start) / Total, 0, 1);
    public TimeSpan Left(DateTime nowUtc) => _start + Total - nowUtc is var t && t > TimeSpan.Zero ? t : TimeSpan.Zero;

    public void Feed(Readings r)
    {
        if (!Running) return;
        var elapsed = r.TimeUtc - _start;
        if (r.CpuTemp is not { } cpu || r.CaseTemp is not { } air)
        {
            if ((r.TimeUtc - _lastGood).TotalSeconds > 10) Fail("The temperature readings stopped, so the check was stopped too.");
            return;
        }
        if ((r.TimeUtc - _lastGood).TotalSeconds > 30) { Fail("The PC slept during the check."); return; }
        _lastGood = r.TimeUtc;

        _hot = cpu >= StopAt ? _hot + 1 : 0;
        if (_hot >= 3) { Fail($"The CPU reached {cpu:0} °C, so the check was stopped. Check the pump and the radiator fans."); return; }

        // Other work would change the result. Short bursts are fine.
        bool busy = r.GpuLoad > 40 || (Phase == CoolingPhase.Settling && elapsed.TotalSeconds > 10 && r.CpuLoad > 30);
        _busy = busy ? _busy + 1 : Math.Max(0, _busy - 1);
        if (_busy >= 20) { Fail("Another program is using the PC. Close it and start the check again."); return; }

        if (elapsed >= Total) { Finish(r.TimeUtc); return; }
        Phase = elapsed < Settle ? CoolingPhase.Settling : elapsed < Total - Measure ? CoolingPhase.Loading : CoolingPhase.Measuring;
        if (Phase == CoolingPhase.Measuring) _samples.Add((cpu, air, r.CpuPower));
    }

    private void Finish(DateTime now)
    {
        if (_samples.Count < 30) { Fail("There were too few readings to compare."); return; }
        var power = _samples.Where(s => s.Power is not null).Select(s => s.Power!.Value).ToList();
        double cpu = _samples.Average(s => s.Cpu), air = _samples.Average(s => s.Case);
        Result = new CoolingResult { TimeUtc = now, CpuTemp = cpu, CaseTemp = air, Rise = cpu - air, CpuPower = power.Count > 0 ? power.Average() : null };
        Phase = CoolingPhase.Done;
    }

    public void Cancel() => Fail("Stopped.");

    private void Fail(string why)
    {
        Problem = why;
        Phase = CoolingPhase.Failed;
    }
}

/// <summary>Keeps every CPU thread busy with the same arithmetic each time, below normal priority so the PC stays usable.</summary>
public sealed class CpuLoadGenerator : IDisposable
{
    private readonly List<Thread> _threads = new();
    private volatile bool _run;

    public bool Running => _run;

    public void Start(int? threads = null)
    {
        if (_run) return;
        _run = true;
        for (int i = 0; i < (threads ?? Environment.ProcessorCount); i++)
        {
            var t = new Thread(Work) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Control Center cooling check" };
            _threads.Add(t);
            t.Start();
        }
    }

    private void Work()
    {
        var a = new System.Numerics.Vector<double>(1.000001);
        var b = new System.Numerics.Vector<double>(0.999999);
        var x = System.Numerics.Vector<double>.One;
        var y = System.Numerics.Vector<double>.One;
        while (_run)
        {
            for (int i = 0; i < 100_000; i++)
            {
                x = x * a + b;
                y = y * b + a;
                x *= b;
                y *= b;
            }
            x = System.Numerics.Vector.Min(x, new System.Numerics.Vector<double>(1e6));
            y = System.Numerics.Vector.Min(y, new System.Numerics.Vector<double>(1e6));
        }
        GC.KeepAlive(x[0] + y[0]);
    }

    public void Stop()
    {
        _run = false;
        foreach (var t in _threads) t.Join(1000);
        _threads.Clear();
    }

    public void Dispose() => Stop();
}
