using System.Globalization;
using System.Runtime.InteropServices;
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
        double bucket = Math.Max(RowSeconds, (toUtc - fromUtc).TotalSeconds / Math.Max(1, maxPoints)) * TimeSpan.TicksPerSecond;
        var result = new List<HistoryPoint>();
        var sum = new double[Fixed.Length];
        var count = new int[Fixed.Length];
        // Thirty days are a quarter of a million rows, so the rows of a point are added up instead of kept.
        var fans = new Dictionary<string, (double Sum, int Count)>(StringComparer.Ordinal);
        long current = -1, rows = 0;
        double ticks = 0;
        void Close()
        {
            if (rows == 0) return;
            double? M(int i) => count[i] == 0 ? null : sum[i] / count[i];
            result.Add(Point(new DateTime((long)(ticks / rows) + fromUtc.Ticks, DateTimeKind.Utc), M, fans.Where(f => f.Value.Count > 0).ToDictionary(f => f.Key, f => f.Value.Sum / f.Value.Count)));
            Array.Clear(sum);
            Array.Clear(count);
            fans.Clear();
            (ticks, rows) = (0, 0);
        }
        Scan(fromUtc, toUtc, (time, values, names) =>
        {
            long b = (long)((time - fromUtc).Ticks / bucket);
            if (b != current) Close();
            current = b;
            rows++;
            ticks += (time - fromUtc).Ticks;
            for (int i = 0; i < Fixed.Length; i++)
                if (!double.IsNaN(values[i])) { sum[i] += values[i]; count[i]++; }
            for (int i = 0; i < names.Length; i++)
            {
                double v = values[Fixed.Length + i];
                if (double.IsNaN(v)) continue;
                ref var f = ref CollectionsMarshal.GetValueRefOrAddDefault(fans, names[i], out _);
                f = (f.Sum + v, f.Count + 1);
            }
        });
        Close();
        return result;
    }

    private static HistoryPoint Point(DateTime time, Func<int, double?> v, IReadOnlyDictionary<string, double> fans) => new()
    {
        TimeUtc = time, CpuTemp = v(0), GpuTemp = v(1), CaseTemp = v(2), CpuLoad = v(3), GpuLoad = v(4), CpuPower = v(5), GpuPower = v(6), Fans = fans,
    };

    /// <summary>Gives every row of a period: its time, its values in column order (NaN = empty; the array is reused) and the fan names.</summary>
    private void Scan(DateTime fromUtc, DateTime toUtc, Action<DateTime, double[], string[]> row)
    {
        byte[] buffer = Array.Empty<byte>();
        for (var day = fromUtc.Date; day <= toUtc.Date; day = day.AddDays(1))
        {
            int length;
            lock (_lock)
            {
                try
                {
                    var path = FileFor(day);
                    if (!File.Exists(path)) continue;
                    using var file = File.OpenRead(path);
                    if (file.Length > MaxDayBytes) continue; // not one of ours
                    if (buffer.Length < file.Length) buffer = new byte[Math.Max(file.Length, 2 << 20)];
                    length = file.ReadAtLeast(buffer, (int)file.Length, throwOnEndOfStream: false);
                }
                catch (IOException) { continue; }
            }
            string[] fans = Array.Empty<string>();
            var values = new double[Fixed.Length];
            ReadOnlySpan<byte> rest = buffer.AsSpan(0, length);
            while (rest.Length > 0)
            {
                int end = rest.IndexOf((byte)'\n');
                var line = (end < 0 ? rest : rest[..end]).TrimEnd((byte)'\r');
                rest = end < 0 ? default : rest[(end + 1)..];
                int comma = line.IndexOf((byte)',');
                if (comma < 0) continue;
                if (line[..comma].SequenceEqual("time"u8))
                {
                    fans = Encoding.UTF8.GetString(line).Split(',').Skip(1 + Fixed.Length)
                        .Select(h => h.StartsWith("fan:", StringComparison.Ordinal) ? h[4..] : h).ToArray();
                    values = new double[Fixed.Length + fans.Length];
                    continue;
                }
                if (!Time(line[..comma], out var time) || time < fromUtc || time > toUtc) continue;
                line = line[(comma + 1)..];
                // A row can be cut short by a power cut.
                if (line.Count((byte)',') != values.Length - 1) continue;
                for (int i = 0; i < values.Length; i++)
                {
                    comma = line.IndexOf((byte)',');
                    var cell = comma < 0 ? line : line[..comma];
                    values[i] = double.TryParse(cell, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d) ? d : double.NaN;
                    if (comma >= 0) line = line[(comma + 1)..];
                }
                row(time, values, fans);
            }
        }
    }

    private const long MaxDayBytes = 64 << 20;

    /// <summary>Times are always written as 2026-12-30T12:00:00Z.</summary>
    private static bool Time(ReadOnlySpan<byte> s, out DateTime time)
    {
        time = default;
        if (s.Length != 20 || s[19] != 'Z') return false;
        if (!System.Buffers.Text.Utf8Parser.TryParse(s[..4], out int y, out int n) || n != 4) return false;
        Span<int> p = stackalloc int[5];
        for (int i = 0; i < 5; i++)
        {
            int a = s[5 + i * 3] - '0', b = s[6 + i * 3] - '0';
            if (a is < 0 or > 9 || b is < 0 or > 9) return false;
            p[i] = a * 10 + b;
        }
        if (y is < 1 or > 9999 || p[0] is < 1 or > 12 || p[1] < 1 || p[1] > DateTime.DaysInMonth(y, p[0]) || p[2] > 23 || p[3] > 59 || p[4] > 59) return false;
        time = new DateTime(y, p[0], p[1], p[2], p[3], p[4], DateTimeKind.Utc);
        return true;
    }

    /// <summary>All rows of a period.</summary>
    public List<HistoryPoint> Rows(DateTime fromUtc, DateTime toUtc)
    {
        var rows = new List<HistoryPoint>();
        Scan(fromUtc, toUtc, (time, values, names) =>
        {
            var rpm = new Dictionary<string, double>(names.Length);
            for (int i = 0; i < names.Length; i++) if (!double.IsNaN(values[Fixed.Length + i])) rpm[names[i]] = values[Fixed.Length + i];
            rows.Add(Point(time, i => double.IsNaN(values[i]) ? null : values[i], rpm));
        });
        return rows;
    }

    /// <summary>Writes a period to one CSV file with local times and one header, ready for a spreadsheet.</summary>
    public void Export(string path, DateTime fromUtc, DateTime toUtc)
    {
        var rows = Rows(fromUtc, toUtc);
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
