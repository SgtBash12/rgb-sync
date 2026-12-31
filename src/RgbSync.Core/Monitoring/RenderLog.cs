using System.Text.Json;
using RgbSync.Core.Storage;

namespace RgbSync.Core.Monitoring;

public sealed class RenderEntry
{
    public string Name { get; set; } = "";
    public DateTime StartUtc { get; set; }
    public DateTime EndUtc { get; set; }
    public bool Cancelled { get; set; }
    public double? GpuPeak { get; set; }
    public double? GpuAverage { get; set; }
    public double? CpuPeak { get; set; }
    public double? PowerAverage { get; set; }
    public double? FanTop { get; set; }
}

/// <summary>Finished Blender renders with their temperatures and power, newest first.</summary>
public sealed class RenderLog
{
    private readonly string _path;
    private readonly List<RenderEntry> _entries;
    private RenderEntry? _running;
    private double _gpuSum, _powerSum;
    private int _gpuCount, _powerCount;

    public RenderLog(string path)
    {
        _path = path;
        try { _entries = File.Exists(path) ? JsonSerializer.Deserialize<List<RenderEntry>>(File.ReadAllText(path)) ?? new() : new(); }
        catch (Exception ex) when (ex is JsonException or IOException) { _entries = new(); }
    }

    public int Keep { get; init; } = 200;
    public IReadOnlyList<RenderEntry> Entries => _entries;
    public RenderEntry? Running => _running;

    public void Started(string name, DateTime nowUtc)
    {
        _running = new RenderEntry { Name = string.IsNullOrWhiteSpace(name) ? "Untitled" : name.Trim(), StartUtc = nowUtc };
        _gpuSum = _powerSum = 0;
        _gpuCount = _powerCount = 0;
    }

    public void Add(Readings r)
    {
        if (_running is not { } e) return;
        if (r.GpuTemp is { } g) { e.GpuPeak = Math.Max(e.GpuPeak ?? g, g); _gpuSum += g; _gpuCount++; }
        if (r.CpuTemp is { } c) e.CpuPeak = Math.Max(e.CpuPeak ?? c, c);
        if (r.TotalPower is { } p) { _powerSum += p; _powerCount++; }
        foreach (var f in r.Fans) e.FanTop = Math.Max(e.FanTop ?? 0, f.Rpm);
    }

    /// <summary>Ends the running render. Returns null when none was running (an older Blender add-on sends no start).</summary>
    public RenderEntry? Finished(bool cancelled, DateTime nowUtc)
    {
        if (_running is not { } e) return null;
        _running = null;
        e.EndUtc = nowUtc;
        e.Cancelled = cancelled;
        if (_gpuCount > 0) e.GpuAverage = _gpuSum / _gpuCount;
        if (_powerCount > 0) e.PowerAverage = _powerSum / _powerCount;
        _entries.Insert(0, e);
        if (_entries.Count > Keep) _entries.RemoveRange(Keep, _entries.Count - Keep);
        SettingsStore.WriteAtomic(_path, JsonSerializer.Serialize(_entries));
        return e;
    }

    /// <summary>Blender closed without finishing: forget the running render.</summary>
    public void Abandon() => _running = null;
}
