using System.Globalization;
using System.Text;

namespace RgbSync.Core.Monitoring;

/// <summary>One averaged point of the history.</summary>
public sealed class HistoryPoint
{
    public DateTime TimeUtc { get; init; }
    public double? CpuTemp { get; init; }
    public double? GpuTemp { get; init; }
    public double? CaseTemp { get; init; }
    public double? CpuLoad { get; init; }
    public double? GpuLoad { get; init; }
    public double? CpuPower { get; init; }
    public double? GpuPower { get; init; }
    public double? TotalPower => CpuPower + GpuPower;
    /// <summary>Speed in rpm by header name.</summary>
    public IReadOnlyDictionary<string, double> Fans { get; init; } = new Dictionary<string, double>();
}

/// <summary>
/// Keeps readings on this PC: one row every ten seconds, one CSV file per day (UTC), the last 30 days.
/// Every file starts with a header line, and a new header follows when the set of fans changes.
/// </summary>
public sealed class HistoryStore
{
    private static readonly string[] Fixed = { "cpu_c", "gpu_c", "case_c", "cpu_load", "gpu_load", "cpu_w", "gpu_w" };
    private readonly string _folder;
    private readonly object _lock = new();
    private readonly List<Readings> _pending = new();
    private string? _lastHeader;
    private string? _lastFile;

    public HistoryStore(string folder)
    {
        _folder = folder;
        Directory.CreateDirectory(folder);
    }

    public string Folder => _folder;
    public int KeepDays { get; init; } = 30;
    public const int RowSeconds = 10;

    private static double? Mean(IEnumerable<double?> v)
    {
        double sum = 0;
        int n = 0;
        foreach (var x in v) if (x is { } d) { sum += d; n++; }
        return n == 0 ? null : sum / n;
    }

    private static long Slot(DateTime t) => t.Ticks / (RowSeconds * TimeSpan.TicksPerSecond);

    /// <summary>Adds one reading. A row is written when its ten seconds are over.</summary>
    public void Add(Readings r)
    {
        lock (_lock)
        {
            if (_pending.Count > 0 && Slot(_pending[0].TimeUtc) != Slot(r.TimeUtc)) Flush();
            _pending.Add(r);
        }
    }

    public void Flush()
    {
        lock (_lock)
        {
            if (_pending.Count == 0) return;
            var time = _pending[0].TimeUtc;
            var fans = _pending.SelectMany(p => p.Fans).GroupBy(f => f.Header).OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => (g.Key, Rpm: g.Average(f => f.Rpm))).ToList();
            var values = new double?[]
            {
                Mean(_pending.Select(p => p.CpuTemp)), Mean(_pending.Select(p => p.GpuTemp)), Mean(_pending.Select(p => p.CaseTemp)),
                Mean(_pending.Select(p => p.CpuLoad)), Mean(_pending.Select(p => p.GpuLoad)),
                Mean(_pending.Select(p => p.CpuPower)), Mean(_pending.Select(p => p.GpuPower)),
            };
            _pending.Clear();
            if (values.All(v => v is null) && fans.Count == 0) return;

            var path = FileFor(time);
            var header = "time," + string.Join(",", Fixed.Concat(fans.Select(f => "fan:" + Clean(f.Key))));
            var sb = new StringBuilder();
            if (path != _lastFile || header != _lastHeader) sb.Append(header).Append('\n');
            sb.Append(time.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture));
            foreach (var v in values) sb.Append(',').Append(Num(v));
            foreach (var f in fans) sb.Append(',').Append(Num(f.Rpm));
            sb.Append('\n');
            bool newDay = path != _lastFile;
            File.AppendAllText(path, sb.ToString());
            _lastFile = path;
            _lastHeader = header;
            if (newDay) Purge(time);
        }
    }

    private static string Clean(string s) => s.Replace(',', ' ').Replace('\n', ' ');
    private static string Num(double? v) => v is { } d ? Math.Round(d, 1).ToString(CultureInfo.InvariantCulture) : "";
    private string FileFor(DateTime utc) => Path.Combine(_folder, utc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".csv");

    private void Purge(DateTime now)
    {
        foreach (var f in Directory.GetFiles(_folder, "????-??-??.csv"))
            if (DateTime.TryParseExact(Path.GetFileNameWithoutExtension(f), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var day)
                && day < now.Date.AddDays(-KeepDays))
                try { File.Delete(f); } catch (IOException) { /* next time */ }
    }

    /// <summary>
    /// Reads a period, averaged down to at most <paramref name="maxPoints"/> points. Periods without readings (PC off)
    /// leave no points, so a chart can show the gap.
    /// </summary>
    public List<HistoryPoint> Load(DateTime fromUtc, DateTime toUtc, int maxPoints = 600)
    {
        double bucket = Math.Max(RowSeconds, (toUtc - fromUtc).TotalSeconds / Math.Max(1, maxPoints));
        var result = new List<HistoryPoint>();
        var group = new List<HistoryPoint>();
        long current = -1;
        void Close()
        {
            if (group.Count == 0) return;
            var fans = group.SelectMany(p => p.Fans).GroupBy(f => f.Key).ToDictionary(g => g.Key, g => g.Average(f => f.Value));
            result.Add(new HistoryPoint
            {
                TimeUtc = new DateTime((long)group.Average(p => (double)(p.TimeUtc.Ticks - fromUtc.Ticks)) + fromUtc.Ticks, DateTimeKind.Utc),
                CpuTemp = Mean(group.Select(p => p.CpuTemp)), GpuTemp = Mean(group.Select(p => p.GpuTemp)), CaseTemp = Mean(group.Select(p => p.CaseTemp)),
                CpuLoad = Mean(group.Select(p => p.CpuLoad)), GpuLoad = Mean(group.Select(p => p.GpuLoad)),
                CpuPower = Mean(group.Select(p => p.CpuPower)), GpuPower = Mean(group.Select(p => p.GpuPower)),
                Fans = fans,
            });
            group.Clear();
        }
        foreach (var p in Rows(fromUtc, toUtc))
        {
            long b = (long)((p.TimeUtc - fromUtc).TotalSeconds / bucket);
            if (b != current) Close();
            current = b;
            group.Add(p);
        }
        Close();
        return result;
    }

    /// <summary>All rows of a period, one by one.</summary>
    public IEnumerable<HistoryPoint> Rows(DateTime fromUtc, DateTime toUtc)
    {
        for (var day = fromUtc.Date; day <= toUtc.Date; day = day.AddDays(1))
        {
            string[] lines;
            lock (_lock)
            {
                var path = FileFor(day);
                if (!File.Exists(path)) continue;
                try { lines = File.ReadAllLines(path); } catch (IOException) { continue; }
            }
            string[] fans = Array.Empty<string>();
            foreach (var line in lines)
            {
                var c = line.Split(',');
                if (c[0] == "time")
                {
                    fans = c.Skip(1 + Fixed.Length).Select(h => h.StartsWith("fan:", StringComparison.Ordinal) ? h[4..] : h).ToArray();
                    continue;
                }
                // A row can be cut short by a power cut.
                if (c.Length != 1 + Fixed.Length + fans.Length) continue;
                if (!DateTime.TryParse(c[0], CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t)
                    || t < fromUtc || t > toUtc) continue;
                double? V(int i) => double.TryParse(c[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;
                var rpm = new Dictionary<string, double>(fans.Length);
                for (int i = 0; i < fans.Length; i++) if (V(1 + Fixed.Length + i) is { } r) rpm[fans[i]] = r;
                yield return new HistoryPoint
                {
                    TimeUtc = t, CpuTemp = V(1), GpuTemp = V(2), CaseTemp = V(3), CpuLoad = V(4), GpuLoad = V(5), CpuPower = V(6), GpuPower = V(7), Fans = rpm,
                };
            }
        }
    }

    /// <summary>Writes a period to one CSV file with local times and one header, ready for a spreadsheet.</summary>
    public void Export(string path, DateTime fromUtc, DateTime toUtc)
    {
        var rows = Rows(fromUtc, toUtc).ToList();
        var fans = rows.SelectMany(r => r.Fans.Keys).Distinct().OrderBy(f => f, StringComparer.Ordinal).ToList();
        using var w = new StreamWriter(path, false, new UTF8Encoding(true));
        w.WriteLine("Time,CPU °C,Graphics card °C,Case °C,CPU load %,Graphics card load %,CPU W,Graphics card W" + string.Concat(fans.Select(f => $",{f} rpm")));
        foreach (var r in rows)
        {
            w.Write(r.TimeUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            foreach (var v in new[] { r.CpuTemp, r.GpuTemp, r.CaseTemp, r.CpuLoad, r.GpuLoad, r.CpuPower, r.GpuPower }) w.Write("," + Num(v));
            foreach (var f in fans) w.Write("," + Num(r.Fans.TryGetValue(f, out var v) ? v : null));
            w.WriteLine();
        }
    }
}
