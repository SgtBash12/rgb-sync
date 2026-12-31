using OpenRGB.NET;
using RgbSync.Core.Model;
using OrgbColor = OpenRGB.NET.Color;

namespace RgbSync.Core.Hardware;

/// <summary>Talks to OpenRGB's SDK server (OpenRGB must run with the SDK server enabled, default port 6742).</summary>
public sealed class OpenRgbBackend(string host = "127.0.0.1", int port = 6742) : IRgbBackend
{
    private volatile OpenRgbClient? _client;
    private IReadOnlyList<RgbDevice> _devices = Array.Empty<RgbDevice>();
    private Device[] _raw = Array.Empty<Device>();
    private OrgbColor[] _buffer = Array.Empty<OrgbColor>();

    public bool IsConnected => _client?.Connected == true;

    /// <summary>Raised when OpenRGB reports that devices were added or removed (for example after a rescan).</summary>
    public event EventHandler? DevicesChanged;

    public void Connect()
    {
        Disconnect();
        var client = new OpenRgbClient(host, port, "Control Center", autoConnect: true, timeoutMs: 2000);
        _client = client;
        Refresh();
    }

    internal int NoAnswerMs { get; init; } = 15000;
    private Task? _check;
    private long _checkStarted;

    public void CheckAlive()
    {
        var client = _client ?? throw new InvalidOperationException("Not connected to OpenRGB.");
        if (_check is { IsCompleted: false })
        {
            if (Environment.TickCount64 - _checkStarted > NoAnswerMs) throw new TimeoutException("OpenRGB doesn't answer.");
            return;
        }
        if (_check is { IsFaulted: true } failed)
        {
            _check = null;
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failed.Exception!.InnerException!);
        }
        // The answer can take a while when OpenRGB is busy with the lights, and the library waits for it without a limit.
        // Waiting here would freeze the lights each time, so the next check looks at the answer instead.
        _checkStarted = Environment.TickCount64;
        _check = Task.Run(() =>
        {
            int count = client.GetControllerCount();
            // The library never raises its own event for a changed device list, so the count tells.
            if (ReferenceEquals(client, _client) && count != _raw.Length) DevicesChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    public void Refresh()
    {
        var client = _client ?? throw new InvalidOperationException("Not connected to OpenRGB.");
        lock (_ask) _raw = client.GetAllControllerData();
        _devices = _raw.Select(Map).ToList();
    }

    public void Disconnect()
    {
        var old = _client;
        _client = null;
        _check = null;
        try { old?.Dispose(); } catch { /* already gone */ }
    }

    public IReadOnlyList<RgbDevice> GetDevices() => _devices;

    /// <summary>OpenRGB only carries out the newest mode, so the first one needs time to reach the board.</summary>
    internal int ModeSettleMs { get; init; } = 700;
    private readonly object _ask = new();

    public void PrepareDirect(int device, bool afresh)
    {
        var client = _client ?? throw new InvalidOperationException("Not connected to OpenRGB.");
        var dev = _raw[device];
        if (afresh && dev.Type == DeviceType.Motherboard && ResetToDirect(client, dev)) return;
        var direct = dev.Modes.FirstOrDefault(m => string.Equals(m.Name, "Direct", StringComparison.OrdinalIgnoreCase));
        if (direct is not null)
        {
            if (dev.ActiveModeIndex != direct.Index)
                lock (_ask) client.UpdateMode(device, direct.Index);
        }
        else
        {
            client.SetCustomMode(device);
        }
    }

    /// <summary>
    /// A board's ARGB headers show either live colours or an effect the board plays by itself. OpenRGB turns that effect
    /// off once and remembers it. When the board forgets it, for example after sleep, both take turns and the fans flicker.
    /// Going through another mode makes OpenRGB turn it off again. Colours sent in between are kept and shown after it.
    /// </summary>
    private bool ResetToDirect(OpenRgbClient client, Device dev)
    {
        var direct = dev.Modes.FirstOrDefault(m => m.Name.Equals("Direct", StringComparison.OrdinalIgnoreCase));
        var plain = dev.Modes.FirstOrDefault(m => m.Name.Equals("Static", StringComparison.OrdinalIgnoreCase));
        if (direct is null || plain is null) return false;
        lock (_ask) client.UpdateMode(dev.Index, plain.Index, colors: plain.Colors.Length > 0 ? new OrgbColor[plain.Colors.Length] : null);
        _ = Task.Delay(ModeSettleMs).ContinueWith(_ =>
        {
            try { lock (_ask) if (ReferenceEquals(client, _client)) client.UpdateMode(dev.Index, direct.Index); }
            catch { /* the connection ended; it starts over with the next one */ }
        }, TaskScheduler.Default);
        return true;
    }

    public void SetLeds(int device, ReadOnlySpan<Rgb> colors)
    {
        var client = _client ?? throw new InvalidOperationException("Not connected to OpenRGB.");
        if (_buffer.Length < colors.Length) _buffer = new OrgbColor[colors.Length];
        for (int i = 0; i < colors.Length; i++)
            _buffer[i] = new OrgbColor(colors[i].R, colors[i].G, colors[i].B);
        client.UpdateLeds(device, _buffer.AsSpan(0, colors.Length));
    }

    public void ResizeZone(int device, int zone, int ledCount)
    {
        var client = _client ?? throw new InvalidOperationException("Not connected to OpenRGB.");
        client.ResizeZone(device, zone, ledCount);
        Refresh();
    }

    public void Dispose() => Disconnect();

    private static RgbDevice Map(Device d)
    {
        var zones = new List<RgbZone>();
        int start = 0;
        foreach (var z in d.Zones)
        {
            zones.Add(new RgbZone(z.Index, z.Name, start, (int)z.LedCount, (int)z.LedsMin, (int)z.LedsMax, MapMatrix(z.MatrixMap)));
            start += (int)z.LedCount;
        }
        return new RgbDevice(d.Index, d.Name, d.Location, MapKind(d.Type), d.Leds.Length, zones);
    }

    private static int[,]? MapMatrix(MatrixMap? map)
    {
        if (map?.Matrix is not { } m || map.Height == 0 || map.Width == 0) return null;
        int h = m.GetLength(0), w = m.GetLength(1);
        var result = new int[h, w];
        for (int r = 0; r < h; r++)
            for (int c = 0; c < w; c++)
                result[r, c] = m[r, c] == uint.MaxValue ? -1 : (int)m[r, c];
        return result;
    }

    private static RgbDeviceKind MapKind(DeviceType t) => t switch
    {
        DeviceType.Motherboard => RgbDeviceKind.Motherboard,
        DeviceType.Dram => RgbDeviceKind.Ram,
        DeviceType.Gpu => RgbDeviceKind.Gpu,
        DeviceType.Cooler => RgbDeviceKind.Cooler,
        DeviceType.Ledstrip => RgbDeviceKind.LedStrip,
        DeviceType.Keyboard => RgbDeviceKind.Keyboard,
        DeviceType.Mouse => RgbDeviceKind.Mouse,
        _ => RgbDeviceKind.Other,
    };
}
