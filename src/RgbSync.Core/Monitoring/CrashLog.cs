using System.Text.Json;
using System.Text.Json.Serialization;
using RgbSync.Core.Storage;

namespace RgbSync.Core.Monitoring;

public sealed class CrashReport
{
    public DateTime TimeUtc { get; set; }
    public string Verdict { get; set; } = "";
    /// <summary>The last minute or so of readings, oldest first.</summary>
    public List<Readings> Last { get; set; } = new();
}

/// <summary>
/// The PC's black box. While Control Center runs it writes the readings to disk every two seconds. When Windows starts again
/// without a proper shutdown before it, those last readings become a crash report.
/// </summary>
public sealed class CrashLog
{
    private const int RowsPerFile = 90;
    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private sealed class Session
    {
        public DateTime StartUtc { get; set; }
        /// <summary>running, asleep or clean.</summary>
        public string State { get; set; } = "running";
    }

    private readonly string _folder;
    private readonly List<CrashReport> _reports;
    private FileStream? _file;
    private int _rows;
    private DateTime _lastWrite;

    public CrashLog(string folder)
    {
        _folder = folder;
        Directory.CreateDirectory(folder);
        try { _reports = File.Exists(ReportsPath) ? JsonSerializer.Deserialize<List<CrashReport>>(File.ReadAllText(ReportsPath), Json) ?? new() : new(); }
        catch (Exception ex) when (ex is JsonException or IOException) { _reports = new(); }
    }

    private string SessionPath => Path.Combine(_folder, "session.json");
    private string ReportsPath => Path.Combine(_folder, "crashes.json");
    private string RowsPath(int i) => Path.Combine(_folder, $"last-readings-{i}.jsonl");

    /// <summary>Newest first.</summary>
    public IReadOnlyList<CrashReport> Reports => _reports;

    /// <summary>
    /// Call once at start. Returns a new report when the PC went down without a proper shutdown since the last run.
    /// </summary>
    /// <param name="bootUtc">When Windows started. If it is before the last reading, only Control Center itself stopped, not the PC.</param>
    public CrashReport? Begin(DateTime nowUtc, DateTime bootUtc, HealthSettings limits)
    {
        CrashReport? report = null;
        Session? old = null;
        try { old = File.Exists(SessionPath) ? JsonSerializer.Deserialize<Session>(File.ReadAllText(SessionPath)) : null; }
        catch (Exception ex) when (ex is JsonException or IOException) { }

        if (old is { State: not "clean" })
        {
            var rows = ReadRows();
            if (rows.Count > 0 && rows[^1].TimeUtc < bootUtc)
            {
                var end = rows[^1].TimeUtc;
                var last = rows.Where(r => (end - r.TimeUtc).TotalSeconds <= 90).ToList();
                report = new CrashReport { TimeUtc = end, Last = last, Verdict = old.State == "asleep" ? "The PC lost power or was switched off while it slept." : Judge(last, limits) };
                _reports.Insert(0, report);
                if (_reports.Count > 10) _reports.RemoveRange(10, _reports.Count - 10);
                SettingsStore.WriteAtomic(ReportsPath, JsonSerializer.Serialize(_reports, Json));
            }
        }
        foreach (var i in new[] { 0, 1 }) if (File.Exists(RowsPath(i))) File.Delete(RowsPath(i));
        _start = nowUtc;
        SetState("running");
        return report;
    }

    private DateTime _start;

    private void SetState(string state) =>
        SettingsStore.WriteAtomic(SessionPath, JsonSerializer.Serialize(new Session { StartUtc = _start, State = state }));

    /// <summary>What the last readings say about the cause. Careful wording: readings can rule heat out, not prove a cause.</summary>
    public static string Judge(IReadOnlyList<Readings> last, HealthSettings limits)
    {
        double? cpu = last.Max(r => r.CpuTemp), gpu = last.Max(r => r.GpuTemp);
        var end = last[^1];
        var stopped = end.Fans.Where(f => limits.KnownFans.Contains(f.Header) && f.Rpm < 60 && !(f.Percent <= 5)).Select(f => limits.NameOf(f.Header)).ToList();
        if (cpu >= limits.CpuLimit) return $"The CPU was at {cpu:0} °C, so overheating is a likely cause.";
        if (gpu >= limits.GpuLimit) return $"The graphics card was at {gpu:0} °C, so overheating is a possible cause.";
        if (stopped.Count > 0) return $"{string.Join(" and ", stopped)} stood still. Check that before anything else.";
        if (cpu is null && gpu is null) return "There were no temperature readings.";
        return "Temperatures were normal, so heat is unlikely to be the cause.";
    }

    public void Add(Readings r)
    {
        if ((r.TimeUtc - _lastWrite).TotalSeconds is < 2 and >= 0) return;
        _lastWrite = r.TimeUtc;
        int file = _rows / RowsPerFile % 2;
        if (_file is null || _rows % RowsPerFile == 0)
        {
            _file?.Dispose();
            _file = new FileStream(RowsPath(file), FileMode.Create, FileAccess.Write, FileShare.Read);
        }
        _rows++;
        // Drives barely change and would make every row five times as long.
        _file.Write(JsonSerializer.SerializeToUtf8Bytes(r with { Drives = Array.Empty<DriveReading>() }, Json));
        _file.WriteByte((byte)'\n');
        _file.Flush(flushToDisk: true);
    }

    private List<Readings> ReadRows()
    {
        var rows = new List<Readings>();
        foreach (var i in new[] { 0, 1 })
        {
            if (!File.Exists(RowsPath(i))) continue;
            foreach (var line in File.ReadAllLines(RowsPath(i)))
                try { if (JsonSerializer.Deserialize<Readings>(line, Json) is { } r) rows.Add(r); }
                catch (JsonException) { /* the row being written when the power went */ }
        }
        return rows.OrderBy(r => r.TimeUtc).ToList();
    }

    public void Sleeping() => SetState("asleep");
    public void Awake() => SetState("running");

    /// <summary>Control Center or Windows is closing properly.</summary>
    public void EndClean()
    {
        _file?.Dispose();
        _file = null;
        SetState("clean");
    }
}
