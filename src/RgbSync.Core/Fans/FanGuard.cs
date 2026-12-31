namespace RgbSync.Core.Fans;

/// <summary>The fan chip on the motherboard. Writes can fail silently, so everything is checked by reading it back.</summary>
public interface IFanChip
{
    IReadOnlyList<string> Headers { get; }
    /// <summary>The percentage a program set, or null while the BIOS runs this header.</summary>
    double? Percent(string header);
    void Set(string header, double percent);
    /// <summary>Puts back the mode the BIOS had set.</summary>
    void Release(string header);
}

/// <summary>What the helper reports about the fans, next to the readings.</summary>
public sealed record FanStatus
{
    /// <summary>Headers that run at a speed Control Center asked for.</summary>
    public List<string> Controlled { get; init; } = new();
    /// <summary>Headers the BIOS can't take back before the next restart, because an earlier helper was killed. They get a safe speed.</summary>
    public List<string> Held { get; init; } = new();
    /// <summary>Everything runs at full speed because something is too hot.</summary>
    public bool TooHot { get; init; }
    public string? Problem { get; init; }
}

/// <summary>
/// The last word on fan speeds, inside the helper. It follows the commands from Control Center only while they keep
/// coming, the CPU temperature is known and nothing is too hot. In every other case the fans go to the BIOS or to full speed.
/// </summary>
public sealed class FanGuard
{
    public const double CoolerMinimum = 30;
    public const double SafeSpeed = 70;
    public const double CpuFull = 97, CpuFine = 90, GpuFull = 90, GpuFine = 83;
    public static readonly TimeSpan CommandLife = TimeSpan.FromSeconds(5), BlindAfter = TimeSpan.FromSeconds(5), SleptAfter = TimeSpan.FromSeconds(20);
    /// <summary>A hot part that stops reporting still counts as hot for this long.</summary>
    private static readonly TimeSpan LostHeat = TimeSpan.FromSeconds(30);
    private const int MaxTries = 5;

    private sealed class Header
    {
        public bool Owned, Held, Releasing, GaveUp, ManualBefore;
        public double Target;
        public int Tries;
    }

    private readonly IFanChip _chip;
    private readonly Dictionary<string, Header> _headers = new();
    private readonly Action<IReadOnlyCollection<string>> _remember;
    private string _remembered;
    private DateTime? _last, _cpuSeen, _cpuWarm, _gpuWarm;
    private int _hotSteps;
    private bool _hot;
    private string? _problem;

    /// <param name="leftBehind">Headers an earlier helper still controlled when it was killed.</param>
    /// <param name="remember">Saves the headers under control, before the first change and after the last one.</param>
    public FanGuard(IFanChip chip, IReadOnlyCollection<string> leftBehind, Action<IReadOnlyCollection<string>> remember)
    {
        _chip = chip;
        _remember = remember;
        _remembered = string.Join("|", leftBehind.Order());
        foreach (var h in chip.Headers)
        {
            bool manual = chip.Percent(h) is not null;
            // After a restart the BIOS has the fans again and an old note means nothing.
            _headers[h] = new Header { ManualBefore = manual, Held = manual && leftBehind.Contains(h) };
        }
    }

    /// <summary>The CPU header and pump headers can carry the CPU cooler, so they never go slower than this.</summary>
    public static double MinimumFor(string header) => IsCooler(header) ? CoolerMinimum : 0;

    public static bool IsCooler(string header) =>
        header.StartsWith("CPU", StringComparison.OrdinalIgnoreCase) || header.Contains("Pump", StringComparison.OrdinalIgnoreCase);

    public bool AnyHeld => _headers.Values.Any(h => h.Held);

    /// <summary>One step a second, right after the chip was read.</summary>
    /// <param name="command">The last command, or null when there is none or it is too old.</param>
    public FanStatus Step(DateTime now, FanCommand? command, double? cpuTemp, double? gpuTemp)
    {
        if (_last is { } last && (now - last > SleptAfter || now < last))
        {
            // The PC slept. The BIOS may have set up the chip again, so start over from a clean state.
            foreach (var (name, h) in _headers) if (h.Owned) StartRelease(name, h);
            _cpuSeen = null;
            _last = now;
            return Status();
        }
        _last = now;
        if (cpuTemp is > 0 and < 130) _cpuSeen = now;
        bool blind = _cpuSeen is not { } seen || now - seen > BlindAfter;

        _hotSteps = cpuTemp >= CpuFull || gpuTemp >= GpuFull ? _hotSteps + 1 : 0;
        if (_hotSteps >= 2) _hot = true;
        // A reading that went missing says nothing about the temperature, so it doesn't end the full speed.
        _cpuWarm = Warm(_cpuWarm, cpuTemp, CpuFine, now);
        _gpuWarm = Warm(_gpuWarm, gpuTemp, GpuFine, now);
        if (_cpuWarm is null && _gpuWarm is null) _hot = false;

        if (command is null || command.Fans.Count == 0)
        {
            // Turning fan control off and on again is a fresh try.
            foreach (var h in _headers.Values) h.GaveUp = false;
            _problem = null;
        }

        var want = new Dictionary<string, double>();
        if (command != null && !blind)
            foreach (var (name, percent) in command.Fans)
                if (_headers.TryGetValue(name, out var h) && !h.GaveUp && double.IsFinite(percent))
                    want[name] = _hot ? 100 : Math.Round(Math.Clamp(percent, MinimumFor(name), 100));
        foreach (var (name, h) in _headers) if (h.Held && !want.ContainsKey(name)) want[name] = _hot ? 100 : SafeSpeed;

        // The note goes to the disk before the chip is touched.
        Remember(want.Keys);

        foreach (var (name, h) in _headers)
        {
            if (want.TryGetValue(name, out var target)) Hold(name, h, target);
            else if (h.Owned) StartRelease(name, h);
            else if (h.Releasing) CheckRelease(name, h);
        }
        Remember(Array.Empty<string>());
        return Status();
    }

    /// <summary>When this part was last known to be warm, or null once it reported that it's fine.</summary>
    private static DateTime? Warm(DateTime? last, double? temp, double fine, DateTime now) =>
        temp is { } t ? (t >= fine ? now : null) : last is { } l && now - l <= LostHeat ? last : null;

    /// <summary>
    /// For when the readings are stuck and <see cref="Step"/> isn't called. It may run on another thread, so it only writes to
    /// the chip; the next step sees the change and carries on from there. Headers the BIOS can't take back get the safe speed,
    /// because releasing them would bring back whatever speed the killed helper had left.
    /// </summary>
    public void LetGoWhileStuck()
    {
        foreach (var (name, h) in _headers)
            try
            {
                if (h.Held) _chip.Set(name, _hot ? 100 : SafeSpeed);
                else if (h.Owned || h.Releasing) _chip.Release(name);
            }
            catch { /* the other headers still need it, and it is tried again in a few seconds */ }
    }

    /// <summary>Gives everything back at once and checks it. Call when Control Center is gone and before the helper ends.</summary>
    /// <param name="reread">Reads the chip again, so the result can be checked.</param>
    public void ReleaseAll(Action reread)
    {
        // One header that fails must not keep the others from the BIOS.
        Exception? problem = null;
        void Each(Action<string, Header> what)
        {
            foreach (var (name, h) in _headers)
                try { what(name, h); }
                catch (Exception ex) { problem ??= ex; }
        }
        Each((name, h) =>
        {
            if (h.Held) { if (h.Target != SafeSpeed || !h.Owned) { h.Owned = true; h.Target = SafeSpeed; _chip.Set(name, SafeSpeed); } }
            else if (h.Owned) StartRelease(name, h);
        });
        for (int i = 0; i < MaxTries && _headers.Values.Any(h => h.Releasing); i++)
        {
            reread();
            Each((name, h) => { if (h.Releasing) CheckRelease(name, h); });
        }
        Remember(Array.Empty<string>());
        _last = null;
        if (problem != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(problem);
    }

    private void Hold(string name, Header h, double target)
    {
        bool arrived = h.Owned && _chip.Percent(name) is { } p && Math.Abs(p - h.Target) <= 2;
        if (h.Owned && !arrived)
        {
            if (++h.Tries > MaxTries)
            {
                _problem = $"{name} doesn't take a speed from Control Center, so the BIOS keeps running it.";
                h.GaveUp = true;
                StartRelease(name, h);
                return;
            }
            // The library skips a value it already sent, so take one step to the side first.
            _chip.Set(name, target >= 100 ? 99 : target + 1);
        }
        else if (arrived)
        {
            h.Tries = 0;
            if (h.Target == target) return;
        }
        else h.Tries = 0;
        h.Owned = true;
        h.Releasing = false;
        h.Target = target;
        _chip.Set(name, target);
    }

    private void StartRelease(string name, Header h)
    {
        h.Owned = false;
        h.Releasing = true;
        h.Tries = 0;
        _chip.Release(name);
    }

    private void CheckRelease(string name, Header h)
    {
        if (h.ManualBefore || _chip.Percent(name) is null) { h.Releasing = false; return; }
        if (++h.Tries <= MaxTries)
        {
            // Release only does something after a value was set.
            _chip.Set(name, SafeSpeed);
            _chip.Release(name);
            return;
        }
        // It stays at a safe speed, and Hold watches it from now on.
        h.Releasing = false;
        h.Held = true;
        _problem = $"The BIOS didn't take {name} back. It runs at {SafeSpeed:0}% until the PC restarts.";
    }

    private void Remember(IEnumerable<string> coming)
    {
        var names = _headers.Where(h => h.Value.Owned || h.Value.Releasing || h.Value.Held).Select(h => h.Key).Union(coming).Order().ToList();
        var key = string.Join("|", names);
        if (key == _remembered) return;
        _remembered = key;
        _remember(names);
    }

    private FanStatus Status() => new()
    {
        Controlled = _headers.Where(h => h.Value.Owned).Select(h => h.Key).ToList(),
        Held = _headers.Where(h => h.Value.Held).Select(h => h.Key).ToList(),
        TooHot = _hot && _headers.Values.Any(h => h.Owned),
        Problem = _problem,
    };
}
