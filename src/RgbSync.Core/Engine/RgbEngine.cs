using System.Diagnostics;
using RgbSync.Core.Effects;
using RgbSync.Core.Hardware;
using RgbSync.Core.Inputs;
using RgbSync.Core.Model;

namespace RgbSync.Core.Engine;

/// <summary>A highlighted LED range used by the fan identify step: these LEDs are lit, everything else is off.</summary>
public sealed record IdentifyTarget(int Device, int Start, int Count, Rgb Color);

/// <summary>A rendered frame for the on-screen preview.</summary>
public sealed record PreviewFrame(IReadOnlyList<LedPoint> Points, Rgb[] Colors);

/// <summary>
/// Renders the active effect over the case map and sends the colours to the hardware on a background thread.
/// Reconnects to OpenRGB on its own if the connection drops.
/// </summary>
public sealed class RgbEngine : IDisposable
{
    private readonly IRgbBackend _backend;
    private readonly object _lock = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private Thread? _thread;
    private volatile bool _running;

    private LayoutConfig _layout;

    /// <summary>The main effect plus any per-part effects of one profile.</summary>
    private sealed class EffectSet(IEffect main, Dictionary<PartKind, IEffect> parts, bool screen)
    {
        public IEffect Main { get; } = main;
        public Dictionary<PartKind, IEffect> Parts { get; } = parts;
        /// <summary>Screen sync shows true screen colours, so the evening warmth leaves it alone.</summary>
        public bool Screen { get; } = screen;

        public void BeginFrame(double t)
        {
            if (Main is IFrameEffect m) m.BeginFrame(t);
            foreach (var e in Parts.Values) if (e is IFrameEffect f) f.BeginFrame(t);
        }

        public Rgb Evaluate(in LedPoint p, PartKind part, double t) =>
            Parts.TryGetValue(part, out var e) ? e.Evaluate(p, t) : Main.Evaluate(p, t);
    }

    private EffectSet _effect;
    /// <summary>The previous profile while it crossfades into <see cref="_effect"/>.</summary>
    private EffectSet? _fadeFrom;
    private double _fadeStart = double.NaN, _fadeSeconds;
    private readonly Dictionary<int, PartKind> _partOf = new();
    private IdentifyTarget? _identify;
    /// <summary>Points that aren't LEDs on a device (Hue lamps): they get effect colours in the preview frame only.</summary>
    private IReadOnlyList<(double X, double Y, string Name)> _extra = Array.Empty<(double, double, string)>();

    /// <summary>Device index used for <see cref="SetExtraPoints"/> points in <see cref="LastFrame"/>.</summary>
    public const int ExtraDevice = -1;
    private bool _paused;
    private bool _blanked;
    private bool _needsRebuild = true;
    /// <summary>Devices already switched to direct control. Emptied when something else may have changed their mode.</summary>
    private readonly HashSet<int> _prepared = new();
    /// <summary>After connecting, sleep or a pause the hardware may not be in the state OpenRGB remembers.</summary>
    private bool _afresh = true;

    private IReadOnlyList<RgbDevice> _devices = Array.Empty<RgbDevice>();
    private List<LedPoint> _points = new();
    private readonly Dictionary<int, double> _deviceBrightness = new();
    private readonly HashSet<int> _calm = new();
    private readonly Dictionary<int, Rgb[]> _frame = new();
    private readonly Dictionary<int, Rgb[]> _lastSent = new();
    private readonly Dictionary<int, long> _lastSentAt = new();

    private readonly Dictionary<int, Rgb[]> _output = new();
    private double _lastRenderT = double.NaN;
    private (Rgb Color, int Pulses, double Start)? _flash;

    /// <summary>
    /// How often the connection is checked when no colour had to be sent. Without this a still effect never notices
    /// that OpenRGB was restarted, because it has nothing to send.
    /// </summary>
    internal int AliveCheckMs { get; set; } = 3000;
    /// <summary>Wait this long after a device list change before reading it, because OpenRGB sends several in a row.</summary>
    internal int RescanSettleMs { get; set; } = 1000;
    private long _lastContact;
    private long _devicesChangedAt = -1;

    public RgbEngine(IRgbBackend backend, LayoutConfig layout, EffectSettings effect, EffectInputs? inputs = null)
    {
        _backend = backend;
        _layout = layout;
        Inputs = inputs ?? EffectInputs.None;
        _effect = BuildSet(effect);
        _backend.DevicesChanged += (_, _) => Interlocked.Exchange(ref _devicesChangedAt, _clock.ElapsedMilliseconds);
    }

    private EffectSet BuildSet(EffectSettings s) => new(
        EffectFactory.Create(s, Inputs),
        (s.Parts ?? new()).Where(kv => kv.Key != PartKind.Case).ToDictionary(kv => kv.Key, kv => EffectFactory.Create(kv.Value, Inputs)),
        s.Type == EffectType.Screen);

    /// <summary>
    /// Evening warmth, 0..1: colours lean towards a warm, slightly dimmer white. Changes fade in over
    /// <see cref="WarmthFadeSeconds"/>. Screen sync is left alone.
    /// </summary>
    public double Warmth { get; set; }
    public double WarmthFadeSeconds { get; set; } = 60;
    private double _shownWarmth = double.NaN;

    /// <summary>Shifts a colour towards warm light: blue drops most, green a little, and it gets a bit dimmer.</summary>
    public static Rgb Warm(Rgb c, double w)
    {
        if (w <= 0) return c;
        w = Math.Min(w, 1);
        double dim = 1 - 0.25 * w;
        return new Rgb(
            (byte)Math.Round(c.R * dim),
            (byte)Math.Round(c.G * (1 - 0.22 * w) * dim),
            (byte)Math.Round(c.B * (1 - 0.65 * w) * dim));
    }

    /// <summary>Live inputs (screen, temperatures) for effects that use them.</summary>
    public EffectInputs Inputs { get; }

    /// <summary>
    /// Extra brightness factor (0..1) set by the night schedule or when the PC is locked.
    /// Multiplied with <see cref="Brightness"/>.
    /// </summary>
    public double BrightnessFactor { get; set; } = 1.0;

    /// <summary>How long a change of <see cref="BrightnessFactor"/> takes to fade in, in seconds. 0 = at once.</summary>
    public double FactorFadeSeconds { get; set; }
    private double _shownFactor = double.NaN;
    private double _lastFactorT = double.NaN;

    /// <summary>
    /// Photosensitivity safety: when on, no LED can change by more than <see cref="MaxChangePerSecond"/> per second,
    /// so a full off-to-on swing takes at least about 0.3 s and flashing stays under 2 per second.
    /// </summary>
    public bool SafeTransitions { get; set; } = true;
    public double MaxChangePerSecond { get; set; } = 850;

    /// <summary>Pulses the whole case in <paramref name="color"/> a few times (for alerts such as "render done").</summary>
    public void Flash(Rgb color, int pulses = 3)
    {
        lock (_lock) _flash = (color, Math.Clamp(pulses, 1, 10), _clock.Elapsed.TotalSeconds);
    }

    /// <summary>Length of one alert pulse in seconds.</summary>
    public const double FlashPulseSeconds = 2.0;

    /// <summary>Master brightness, 0..1.</summary>
    public double Brightness { get; set; } = 1.0;
    public int Fps { get; set; } = 30;
    // Update rates per kind of part. Fans, the board, keyboard and mouse are on USB and take every frame.
    // RAM (SMBus) and the GPU logo (the card's I2C chip) are slow buses whose chips briefly re-apply each
    // colour, so they get fewer, larger steps; small steps they would blink on are skipped.

    /// <summary>RAM is updated over SMBus, which is slow; it gets its own lower frame rate.</summary>
    public int RamFps { get; set; } = 10;
    public int RamMinChange { get; set; } = 2;
    /// <summary>
    /// Graphics cards are updated over the card's own I2C chip, which takes only a few writes a second, and the
    /// AERO logo blinks briefly on each write. Fewer writes means fewer blinks.
    /// </summary>
    public int GpuFps { get; set; } = 4;
    /// <summary>A GPU frame is only sent when some channel moved at least this much, to save the slow bus for visible changes.</summary>
    public int GpuMinChange { get; set; } = 4;
    /// <summary>
    /// Limit for the board and its ARGB headers. One picture takes the board a dozen or more USB messages, so 60 a second
    /// is more than it can keep up with.
    /// </summary>
    public int BoardFps { get; set; } = 30;
    /// <summary>Devices set to "Calm updates" get a new colour about once a second, and only for a clear change.</summary>
    public int CalmFps { get; set; } = 1;
    public int CalmMinChange { get; set; } = 6;
    /// <summary>Colour shown on all devices when the app closes.</summary>
    public Rgb FallbackColor { get; set; } = new(255, 255, 255);

    public bool IsConnected => _backend.IsConnected;
    public string Status { get; private set; } = "Starting";
    public IReadOnlyList<RgbDevice> Devices => _devices;
    public PreviewFrame? LastFrame { get; private set; }

    public event EventHandler<string>? StatusChanged;
    /// <summary>Raised on the engine thread after (re)connecting, with the device list. Starting layouts have already been filled in.</summary>
    public event EventHandler<IReadOnlyList<RgbDevice>>? Connected;

    public LayoutConfig Layout
    {
        get { lock (_lock) return _layout; }
        set { lock (_lock) { _layout = value; _needsRebuild = true; } }
    }

    /// <summary>
    /// Switches the effect. With <paramref name="fadeSeconds"/> above 0 the old effect blends into the new one
    /// over that time (for profile switches); 0 switches at once (for live editing).
    /// </summary>
    public void SetEffect(EffectSettings settings, double fadeSeconds = 0)
    {
        var effect = BuildSet(settings);
        lock (_lock)
        {
            if (fadeSeconds > 0)
            {
                // A switch during a crossfade starts from the old effect; the half-faded mix is short enough not to matter.
                _fadeFrom = _effect;
                _fadeStart = double.NaN; // starts at the next frame
                _fadeSeconds = fadeSeconds;
            }
            else
            {
                _fadeFrom = null;
            }
            _effect = effect;
        }
    }

    /// <summary>True while one profile is still blending into the next.</summary>
    public bool Crossfading
    {
        get { lock (_lock) return _fadeFrom is not null; }
    }

    /// <summary>Edits the layout safely while the engine is running; the LED map is rebuilt afterwards.</summary>
    public void EditLayout(Action<LayoutConfig> edit)
    {
        lock (_lock)
        {
            edit(_layout);
            _needsRebuild = true;
            _lastSent.Clear();
        }
    }

    /// <summary>Reads the layout safely while the engine is running (for example to save it).</summary>
    public T ReadLayout<T>(Func<LayoutConfig, T> read)
    {
        lock (_lock) return read(_layout);
    }

    public void SetExtraPoints(IReadOnlyList<(double X, double Y, string Name)> points)
    {
        lock (_lock) { _extra = points.ToList(); _needsRebuild = true; }
    }

    /// <summary>Colours of the extra points in the last frame, in the order they were set.</summary>
    public IReadOnlyList<Rgb> ExtraColors()
    {
        var f = LastFrame;
        if (f is null) return Array.Empty<Rgb>();
        var result = new List<Rgb>();
        for (int i = 0; i < f.Points.Count && i < f.Colors.Length; i++)
            if (f.Points[i].Device == ExtraDevice) result.Add(f.Colors[i]);
        return result;
    }

    public bool Identifying
    {
        get { lock (_lock) return _identify is not null; }
    }

    public void SetIdentify(IdentifyTarget? target)
    {
        lock (_lock) _identify = target;
    }

    /// <summary>While paused the engine stops sending colours, so other software can control the lights.</summary>
    public bool Paused
    {
        get { lock (_lock) return _paused; }
        set { lock (_lock) { _paused = value; _lastSent.Clear(); _prepared.Clear(); _needsRebuild = _afresh = true; } }
    }

    /// <summary>Resizes an ARGB header zone in OpenRGB (the number of LEDs on that chain).</summary>
    public void ResizeZone(int device, int zone, int ledCount)
    {
        lock (_lock)
        {
            _backend.ResizeZone(device, zone, ledCount);
            _devices = _backend.GetDevices();
            _prepared.Clear();
            _needsRebuild = true;
            _lastSent.Clear();
        }
    }

    public void Start()
    {
        if (_running) return;
        _running = true;
        _thread = new Thread(Loop) { IsBackground = true, Name = "Control Center engine" };
        _thread.Start();
    }

    /// <summary>
    /// Turns every enabled device off right now and stops sending until <see cref="Unblank"/>.
    /// Used before sleep, so the board doesn't keep showing the last frame while the PC sleeps.
    /// </summary>
    public void Blank()
    {
        lock (_lock)
        {
            _blanked = true;
            if (!_backend.IsConnected) return;
            try { WriteSolid(Rgb.Black); } catch { /* OpenRGB may already be going down */ }
            _lastSent.Clear();
        }
    }

    public void Unblank()
    {
        lock (_lock)
        {
            _blanked = false;
            _lastSent.Clear();
            _prepared.Clear();
            _needsRebuild = _afresh = true;
        }
    }

    /// <summary>Sets the hardware up again, in case it wasn't ready yet the last time.</summary>
    public void SetUpAgain()
    {
        lock (_lock)
        {
            _lastSent.Clear();
            _prepared.Clear();
            _needsRebuild = _afresh = true;
        }
    }

    public bool Blanked
    {
        get { lock (_lock) return _blanked; }
    }

    private void WriteSolid(Rgb color)
    {
        foreach (var dev in EnabledDevices())
        {
            var buf = new Rgb[dev.LedCount];
            Array.Fill(buf, color);
            _backend.SetLeds(dev.Index, buf);
        }
    }

    /// <summary>
    /// Stops the loop. When <paramref name="applyFallback"/> is set, every enabled device is left on
    /// <paramref name="color"/>, or <see cref="FallbackColor"/> when no colour is given.
    /// </summary>
    public void Stop(bool applyFallback, Rgb? color = null)
    {
        _running = false;
        _thread?.Join(TimeSpan.FromSeconds(3));
        _thread = null;
        if (applyFallback && _backend.IsConnected)
        {
            try
            {
                lock (_lock) WriteSolid(color ?? FallbackColor);
            }
            catch { /* best effort on shutdown */ }
        }
    }

    public void Dispose()
    {
        Stop(applyFallback: false);
        _backend.Dispose();
    }

    private void SetStatus(string s)
    {
        if (s == Status) return;
        Status = s;
        StatusChanged?.Invoke(this, s);
    }

    private IEnumerable<RgbDevice> EnabledDevices() =>
        _devices.Where(d => _layout.Find(d.Name, d.Location) is { Enabled: true });

    private void Loop()
    {
        while (_running)
        {
            long frameStart = _clock.ElapsedMilliseconds;
            try
            {
                if (!_backend.IsConnected)
                {
                    ConnectOnce();
                }
                else
                {
                    ReloadDevicesIfChanged();
                    RenderAndSend();
                }
            }
            catch (Exception ex)
            {
                SetStatus($"Lost connection to OpenRGB ({ex.Message}). Retrying…");
                try { _backend.Disconnect(); } catch { }
                Sleep(3000);
                continue;
            }

            int frameMs = 1000 / Math.Clamp(Fps, 1, 60);
            int wait = frameMs - (int)(_clock.ElapsedMilliseconds - frameStart);
            if (wait > 0) Thread.Sleep(wait);
        }
    }

    private void Sleep(int ms)
    {
        for (int i = 0; i < ms / 100 && _running; i++) Thread.Sleep(100);
    }

    private void ConnectOnce()
    {
        SetStatus("Connecting to OpenRGB…");
        try
        {
            _backend.Connect();
        }
        catch (Exception ex)
        {
            SetStatus($"OpenRGB not reachable ({ex.Message}). Is it running with the SDK server on? Retrying…");
            Sleep(3000);
            return;
        }

        IReadOnlyList<RgbDevice> devices = _backend.GetDevices();
        lock (_lock)
        {
            _devices = devices;
            DefaultLayout.Fill(_layout, devices);
            _needsRebuild = _afresh = true;
            _prepared.Clear();
            _lastSent.Clear();
            _lastContact = _clock.ElapsedMilliseconds;
        }
        Interlocked.Exchange(ref _devicesChangedAt, -1);
        Connected?.Invoke(this, devices);
        SetStatus($"Connected: {devices.Count} devices");
    }

    /// <summary>After an OpenRGB rescan the device numbers can shift, so the list is read again before more colours go out.</summary>
    private void ReloadDevicesIfChanged()
    {
        long at = Interlocked.Read(ref _devicesChangedAt);
        if (at < 0 || _clock.ElapsedMilliseconds - at < RescanSettleMs) return;
        Interlocked.CompareExchange(ref _devicesChangedAt, -1, at);
        IReadOnlyList<RgbDevice> devices;
        lock (_lock)
        {
            _backend.Refresh();
            devices = _backend.GetDevices();
            _devices = devices;
            DefaultLayout.Fill(_layout, devices);
            _needsRebuild = _afresh = true;
            _prepared.Clear();
            _lastSent.Clear();
            _lastSentAt.Clear();
        }
        Connected?.Invoke(this, devices);
    }

    private void Rebuild()
    {
        _points = LayoutBuilder.Build(_devices, _layout);
        for (int i = 0; i < _extra.Count; i++)
            _points.Add(new LedPoint(ExtraDevice, i, _extra[i].X, _extra[i].Y, 0, _extra[i].Name, false));
        _deviceBrightness.Clear();
        _calm.Clear();
        _partOf.Clear();
        foreach (var dev in _devices) _partOf[dev.Index] = EffectSettings.PartOf(dev.Kind);
        foreach (var dev in _devices)
            if (_layout.Find(dev.Name, dev.Location)?.CalmUpdates == true) _calm.Add(dev.Index);
        foreach (var dev in _devices)
            _deviceBrightness[dev.Index] = Math.Clamp(_layout.Find(dev.Name, dev.Location)?.Brightness ?? 1, 0, 1);
        _frame.Clear();
        _output.Clear();
        foreach (var dev in EnabledDevices())
        {
            _frame[dev.Index] = new Rgb[dev.LedCount];
            // Moving a part on the map or its brightness slider rebuilds many times a second; the mode is only set once.
            if (_prepared.Add(dev.Index)) _backend.PrepareDirect(dev.Index, _afresh);
        }
        _prepared.IntersectWith(_frame.Keys);
        _afresh = false;
        _needsRebuild = false;
    }

    /// <summary>Renders one frame into the per-device buffers. Exposed for tests.</summary>
    internal void Render(double t)
    {
        if (_needsRebuild) Rebuild();
        foreach (var buf in _frame.Values) Array.Clear(buf);

        var colors = new Rgb[_points.Count];
        if (_identify is { } id)
        {
            if (_frame.TryGetValue(id.Device, out var buf))
                for (int i = id.Start; i < id.Start + id.Count && i < buf.Length; i++)
                    if (i >= 0) buf[i] = id.Color;
            for (int i = 0; i < _points.Count; i++)
            {
                var p = _points[i];
                if (_frame.TryGetValue(p.Device, out var b) && p.Led < b.Length) colors[i] = b[p.Led];
            }
        }
        else
        {
            _effect.BeginFrame(t);
            double fadeW = 1;
            if (_fadeFrom is { } from)
            {
                if (double.IsNaN(_fadeStart)) _fadeStart = t;
                double x = _fadeSeconds <= 0 ? 1 : (t - _fadeStart) / _fadeSeconds;
                if (x >= 1 || x < 0) _fadeFrom = null;
                else
                {
                    from.BeginFrame(t);
                    fadeW = x * x * (3 - 2 * x); // smoothstep: starts and ends gently
                }
            }
            double bright = Math.Clamp(Brightness, 0, 1) * ShownFactor(t);
            double warmth = _effect.Screen ? 0 : ShownWarmth(t);

            // Alert pulses blend over the effect: soft sine pulses, never a hard flash.
            Rgb flashColor = Rgb.Black;
            double flashWeight = 0;
            if (_flash is { } f)
            {
                double ft = t - f.Start;
                if (ft >= f.Pulses * FlashPulseSeconds || ft < 0) _flash = null;
                else
                {
                    double phase = ft % FlashPulseSeconds / FlashPulseSeconds;
                    flashWeight = Math.Pow(Math.Sin(phase * Math.PI), 2);
                    flashColor = f.Color;
                }
            }

            for (int i = 0; i < _points.Count; i++)
            {
                var p = _points[i];
                var part = _partOf.TryGetValue(p.Device, out var pk) ? pk : PartKind.Case;
                var c = _effect.Evaluate(p, part, t);
                if (fadeW < 1 && _fadeFrom is { } old) c = Rgb.Lerp(old.Evaluate(p, part, t), c, fadeW);
                if (warmth > 0) c = Warm(c, warmth);
                if (flashWeight > 0) c = Rgb.Lerp(c, flashColor, flashWeight);
                c = c.Scale(bright * (_deviceBrightness.TryGetValue(p.Device, out var db) ? db : 1));
                colors[i] = c;
                if (_frame.TryGetValue(p.Device, out var buf) && p.Led < buf.Length) buf[p.Led] = c;
            }
        }

        LimitChanges(t);
        // Preview shows what the hardware gets.
        for (int i = 0; i < _points.Count; i++)
        {
            var p = _points[i];
            if (_frame.TryGetValue(p.Device, out var buf) && p.Led < buf.Length) colors[i] = buf[p.Led];
        }
        LastFrame = new PreviewFrame(_points, colors);
    }

    /// <summary>Moves the shown brightness factor towards <see cref="BrightnessFactor"/>, so dimming fades instead of jumping.</summary>
    private double ShownFactor(double t)
    {
        double target = Math.Clamp(BrightnessFactor, 0, 1);
        double dt = double.IsNaN(_lastFactorT) ? 0 : Math.Clamp(t - _lastFactorT, 0, 1);
        _lastFactorT = t;
        if (double.IsNaN(_shownFactor) || FactorFadeSeconds <= 0) return _shownFactor = target;
        double step = dt / FactorFadeSeconds;
        _shownFactor += Math.Clamp(target - _shownFactor, -step, step);
        return _shownFactor;
    }

    private double _lastWarmthT = double.NaN;

    /// <summary>Moves the shown warmth slowly towards <see cref="Warmth"/>.</summary>
    private double ShownWarmth(double t)
    {
        double target = Math.Clamp(Warmth, 0, 1);
        double dt = double.IsNaN(_lastWarmthT) ? 0 : Math.Clamp(t - _lastWarmthT, 0, 1);
        _lastWarmthT = t;
        if (double.IsNaN(_shownWarmth) || WarmthFadeSeconds <= 0) return _shownWarmth = target;
        double step = dt / WarmthFadeSeconds;
        _shownWarmth += Math.Clamp(target - _shownWarmth, -step, step);
        return _shownWarmth;
    }

    /// <summary>Applies the photosensitivity limit: each LED moves towards its target by at most a fixed amount per second.</summary>
    private void LimitChanges(double t)
    {
        double dt = double.IsNaN(_lastRenderT) ? 0 : Math.Clamp(t - _lastRenderT, 0, 1);
        _lastRenderT = t;
        foreach (var (index, buf) in _frame)
        {
            if (!_output.TryGetValue(index, out var prev) || prev.Length != buf.Length)
            {
                _output[index] = (Rgb[])buf.Clone();
                continue;
            }
            if (!SafeTransitions)
            {
                Array.Copy(buf, prev, buf.Length);
                continue;
            }
            int step = Math.Max(1, (int)Math.Round(MaxChangePerSecond * dt));
            for (int i = 0; i < buf.Length; i++)
            {
                var a = prev[i];
                var b = buf[i];
                prev[i] = new Rgb(Step(a.R, b.R, step), Step(a.G, b.G, step), Step(a.B, b.B, step));
                buf[i] = prev[i];
            }
        }
    }

    /// <summary>Frames per second (0 = every frame) and the smallest change worth sending, for one device.</summary>
    private (int Fps, int MinChange) RateFor(RgbDevice dev)
    {
        if (_calm.Contains(dev.Index)) return (CalmFps, CalmMinChange);
        return dev.Kind switch
        {
            RgbDeviceKind.Ram => (RamFps, RamMinChange),
            RgbDeviceKind.Gpu => (GpuFps, GpuMinChange),
            RgbDeviceKind.Motherboard => (BoardFps, 1),
            _ => (0, 1),
        };
    }

    private static int MaxDifference(Rgb[] a, Rgb[] b)
    {
        int max = 0;
        for (int i = 0; i < a.Length && i < b.Length; i++)
            max = Math.Max(max, Math.Max(Math.Abs(a[i].R - b[i].R), Math.Max(Math.Abs(a[i].G - b[i].G), Math.Abs(a[i].B - b[i].B))));
        return a.Length == b.Length ? max : 255;
    }

    private static byte Step(byte from, byte to, int max)
    {
        int d = to - from;
        if (d > max) d = max;
        else if (d < -max) d = -max;
        return (byte)(from + d);
    }

    private void RenderAndSend()
    {
        lock (_lock)
        {
            Render(_clock.Elapsed.TotalSeconds);
            if (_clock.ElapsedMilliseconds - _lastContact >= AliveCheckMs)
            {
                _backend.CheckAlive();
                _lastContact = _clock.ElapsedMilliseconds;
            }
            if (_blanked) return;
            if (_paused)
            {
                SetStatus("Paused");
                return;
            }

            long now = _clock.ElapsedMilliseconds;
            foreach (var (index, buf) in _frame)
            {
                var dev = _devices.FirstOrDefault(d => d.Index == index);
                if (dev is null) continue;
                var (slowFps, minChange) = RateFor(dev);
                if (slowFps > 0
                    && _lastSentAt.TryGetValue(index, out var at)
                    && now - at < 1000 / Math.Clamp(slowFps, 1, 60) - 4) // a frame can come a little early
                    continue;
                if (_lastSent.TryGetValue(index, out var prev))
                {
                    if (prev.AsSpan().SequenceEqual(buf)) continue;
                    if (minChange > 1 && MaxDifference(prev, buf) < minChange) continue;
                }
                _backend.SetLeds(index, buf);
                _lastSent[index] = (Rgb[])buf.Clone();
                _lastSentAt[index] = now;
            }
            SetStatus($"Running: {_devices.Count} devices, {_points.Count} LEDs");
        }
    }
}
