using RgbSync.Core.Engine;
using RgbSync.Core.Model;

namespace RgbSync.Core.Hue;

/// <summary>
/// Sends the case effect to Hue lamps. The lamps are extra points on the case map, so they get the same colours the
/// effect gives that spot. Each lamp fades over the update interval, so the room changes softly and continuously.
/// The bridge takes about 10 commands a second, so commands are spaced and unchanged lamps are skipped.
/// </summary>
public sealed class HueSync : IDisposable
{
    private readonly RgbEngine _engine;
    private readonly Func<HueSettings> _settings;
    private readonly HueClient _client;
    private readonly Dictionary<string, (Rgb Color, int Bri)> _last = new();
    private CancellationTokenSource? _cts;
    private Task? _loop;

    public string Status { get; private set; } = "Off";

    public HueSync(RgbEngine engine, HueClient client, Func<HueSettings> settings)
    {
        _engine = engine;
        _client = client;
        _settings = settings;
    }

    /// <summary>Puts the enabled lamps on the case map as extra points.</summary>
    public void UpdatePoints()
    {
        var lamps = _settings().Enabled ? _settings().Lamps.Where(l => l.Enabled).ToList() : new List<HueLamp>();
        _engine.SetExtraPoints(lamps.Select(l => (l.X, l.Y, "Hue: " + l.Name)).ToList());
    }

    public void Start()
    {
        Stop();
        UpdatePoints();
        _last.Clear();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _loop = Task.Run(() => Loop(ct), ct);
    }

    public void Stop()
    {
        _cts?.Cancel();
        try { _loop?.Wait(2000); } catch { /* cancelled */ }
        _cts?.Dispose();
        _cts = null;
        _loop = null;
        _engine.SetExtraPoints(Array.Empty<(double, double, string)>());
        Status = "Off";
    }

    private async Task Loop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var s = _settings();
            double interval = Math.Clamp(s.UpdateSeconds, 0.5, 10);
            var started = DateTime.UtcNow;
            try
            {
                await SendOnce(s, interval, ct);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                Status = "Can't reach the Hue Bridge (" + ex.Message + "). Retrying…";
                OnError?.Invoke(ex);
                await Delay(TimeSpan.FromSeconds(10), ct);
                continue;
            }
            var wait = TimeSpan.FromSeconds(interval) - (DateTime.UtcNow - started);
            if (wait > TimeSpan.Zero) await Delay(wait, ct);
        }
    }

    public event Action<Exception>? OnError;

    private static async Task Delay(TimeSpan t, CancellationToken ct)
    {
        try { await Task.Delay(t, ct); } catch (OperationCanceledException) { }
    }

    /// <summary>One round: every lamp whose colour changed gets one command. Exposed for tests.</summary>
    internal async Task SendOnce(HueSettings s, double fadeSeconds, CancellationToken ct)
    {
        if (_engine.Paused || _engine.Identifying)
        {
            Status = _engine.Paused ? "Paused" : "Waiting while fans are being found";
            return;
        }
        var colors = _engine.ExtraColors();
        var lamps = s.Lamps.Where(l => l.Enabled).ToList();
        int sent = 0;
        for (int i = 0; i < lamps.Count && i < colors.Count; i++)
        {
            var c = colors[i];
            int bri = HueColor.Brightness(c, s.Brightness);
            if (_last.TryGetValue(lamps[i].Id, out var prev) && prev.Bri == bri && Close(prev.Color, c)) continue;
            if (sent > 0) await Task.Delay(110, ct); // stay under the bridge's ~10 commands a second
            await _client.SetLightAsync(lamps[i].Id, HueColor.ToXy(c), bri, fadeSeconds, ct);
            _last[lamps[i].Id] = (c, bri);
            sent++;
        }
        Status = $"Running: {lamps.Count} lamps";
    }

    private static bool Close(Rgb a, Rgb b) =>
        Math.Abs(a.R - b.R) < 4 && Math.Abs(a.G - b.G) < 4 && Math.Abs(a.B - b.B) < 4;

    public void Dispose() => Stop();
}
