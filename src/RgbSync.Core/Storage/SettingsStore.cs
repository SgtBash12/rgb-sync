using System.Text.Json;
using System.Text.Json.Serialization;
using RgbSync.Core.Effects;
using RgbSync.Core.Model;
using RgbSync.Core.Hue;

namespace RgbSync.Core.Storage;

public enum OverlayCorner { TopRight, TopLeft, BottomRight, BottomLeft }

public sealed class AppSettings
{
    public string OpenRgbHost { get; set; } = "127.0.0.1";
    public int OpenRgbPort { get; set; } = 6742;
    /// <summary>Full path to OpenRGB.exe, used for the "start OpenRGB at sign-in" task.</summary>
    public string OpenRgbPath { get; set; } = "";
    public double Brightness { get; set; } = 1.0;
    public int Fps { get; set; } = 30;
    public string FallbackColor { get; set; } = "#FFFFFF";
    public string ActiveProfile { get; set; } = "Ocean wave";
    public bool StartMinimized { get; set; } = true;
    public LayoutConfig Layout { get; set; } = new();
    /// <summary>
    /// Shortest time (seconds) a light takes to go fully from off to on. 0 = instant.
    /// Small values keep fast effects crisp; larger values make everything softer.
    /// </summary>
    public double TransitionSeconds { get; set; } = 0.4;

    /// <summary>How long one profile takes to blend into the next when switching (seconds). 0 = at once.</summary>
    public double ProfileFadeSeconds { get; set; } = 4;

    /// <summary>Colours turn warmer and a little dimmer in the evening, and back to normal by morning.</summary>
    public bool WarmthEnabled { get; set; }
    public string WarmthStart { get; set; } = "20:00";
    public string WarmthEnd { get; set; } = "07:00";
    /// <summary>How warm it gets at the warmest, 0..1.</summary>
    public double WarmthStrength { get; set; } = 0.7;

    /// <summary>Profiles pinned to the top of the profile list, the tray menu and the tray panel.</summary>
    public List<string> Favorites { get; set; } = new();

    /// <summary>1.0.2: the calmer defaults (longer transitions) were applied once to older settings.</summary>
    public bool SmoothDefaultsApplied { get; set; }

    public bool NightEnabled { get; set; }
    /// <summary>Night dimming start and end, as HH:mm in local time.</summary>
    public string NightStart { get; set; } = "23:00";
    public string NightEnd { get; set; } = "07:00";
    public double NightBrightness { get; set; } = 0.15;
    /// <summary>Lights fade out while Windows is locked (Win+L) and come back on unlock.</summary>
    public bool OffWhenLocked { get; set; } = true;
    /// <summary>When the lights stay on while locked: don't dim them for being away either.</summary>
    public bool FullWhenLocked { get; set; }

    /// <summary>The choice on the Automation page. Stored as the two values above, so settings from 2.2.0 and older keep their meaning.</summary>
    [JsonIgnore]
    public LockedLights WhenLocked
    {
        get => OffWhenLocked ? LockedLights.Off : FullWhenLocked ? LockedLights.Full : LockedLights.DimWhenAway;
        set => (OffWhenLocked, FullWhenLocked) = (value == LockedLights.Off, value == LockedLights.Full);
    }

    /// <summary>Switch profile automatically while a program is in front.</summary>
    public List<AutoProfileRule> AutoProfiles { get; set; } = new()
    {
        new() { Program = "SLDWORKS", Profile = "Arctic white", Enabled = false },
        new() { Program = "blender", Profile = "Ocean wave", Enabled = false },
    };

    /// <summary>React to signals such as the Blender add-on's "render done".</summary>
    public bool AlertsEnabled { get; set; } = true;
    public bool HotkeysEnabled { get; set; } = true;

    /// <summary>Start OpenRGB (through its sign-in task, no prompt) whenever Control Center can't reach it.</summary>
    public bool AutoStartOpenRgb { get; set; } = true;

    /// <summary>Fan places on the case map. Null means the built-in places for this PC's case.</summary>
    public List<FanSlot>? Slots { get; set; }
    public string CasePreset { get; set; } = CasePresets.Default;

    /// <summary>Philips Hue lamps that follow the case effects.</summary>
    public HueSettings Hue { get; set; } = new();

    /// <summary>The first-start guide was finished or skipped.</summary>
    public bool SetupDone { get; set; }

    /// <summary>Control Center version that last saved these settings; a different version triggers a backup first.</summary>
    public string LastVersion { get; set; } = "";

    /// <summary>Dim the lights after a while without keyboard or mouse input.</summary>
    public bool IdleEnabled { get; set; } = true;
    public int IdleMinutes { get; set; } = 10;
    public double IdleBrightness { get; set; } = 0.1;

    /// <summary>Focus mode: one calm, still colour everywhere, no effects, no automatic profiles.</summary>
    public string FocusColor { get; set; } = "#FFF1E0";

    /// <summary>Which health alerts are on, their limits, and the names of the fans.</summary>
    public Monitoring.HealthSettings Health { get; set; } = new();
    /// <summary>Fan curves and what calibration measured.</summary>
    public Fans.CoolingSettings Cooling { get; set; } = new();
    /// <summary>Remind once a month that the cooling check is due. It never starts by itself.</summary>
    public bool CoolingReminder { get; set; } = true;
    public DateTime LastCoolingReminderUtc { get; set; }

    /// <summary>The small readout of temperatures and load on the desktop.</summary>
    public bool OverlayEnabled { get; set; }
    public OverlayCorner OverlayCorner { get; set; } = OverlayCorner.TopRight;

    /// <summary>The <see cref="DefaultLayout.Version"/> the saved layout was built from.</summary>
    public int LayoutVersion { get; set; }
}

public sealed class AutoProfileRule
{
    /// <summary>Program name without ".exe", for example SLDWORKS or blender.</summary>
    public string Program { get; set; } = "";
    public string Profile { get; set; } = "";
    public bool Enabled { get; set; } = true;
}

public static class Schedule
{
    /// <summary>True when <paramref name="now"/> is inside the night window (which may cross midnight).</summary>
    public static bool IsNight(TimeOnly now, string start, string end)
    {
        if (!TimeOnly.TryParse(start, System.Globalization.CultureInfo.InvariantCulture, out var s)
            || !TimeOnly.TryParse(end, System.Globalization.CultureInfo.InvariantCulture, out var e))
            return false;
        if (s == e) return false;
        return s < e ? now >= s && now < e : now >= s || now < e;
    }

    /// <summary>
    /// Evening warmth for a time of day, 0..1: rises over <paramref name="rampMinutes"/> after
    /// <paramref name="start"/> and falls back to 0 over the same time before <paramref name="end"/>.
    /// </summary>
    public static double WarmthAt(TimeOnly now, string start, string end, double rampMinutes = 90)
    {
        if (!IsNight(now, start, end)) return 0;
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        TimeOnly.TryParse(start, inv, out var s);
        TimeOnly.TryParse(end, inv, out var e);
        double sinceStart = (now - s).TotalMinutes; // TimeOnly subtraction wraps past midnight
        double untilEnd = (e - now).TotalMinutes;
        double ramp = Math.Max(rampMinutes, 1);
        return Math.Clamp(Math.Min(sinceStart, untilEnd) / ramp, 0, 1);
    }

    /// <summary>Profiles with the favourites first (in the order they were pinned), then the rest in their usual order.</summary>
    public static List<string> FavoritesFirst(IEnumerable<string> profiles, IEnumerable<string> favorites)
    {
        var all = profiles.ToList();
        var fav = favorites.Where(all.Contains).Distinct().ToList();
        return fav.Concat(all.Where(p => !fav.Contains(p))).ToList();
    }

    /// <summary>Finds the profile for a program name (case-insensitive, ".exe" optional).</summary>
    public static string? ProfileFor(IEnumerable<AutoProfileRule> rules, string? program)
    {
        if (string.IsNullOrWhiteSpace(program)) return null;
        static string Norm(string n) => n.Trim().EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? n.Trim()[..^4] : n.Trim();
        var p = Norm(program);
        return rules.FirstOrDefault(r => r.Enabled && !string.IsNullOrWhiteSpace(r.Program)
            && string.Equals(Norm(r.Program), p, StringComparison.OrdinalIgnoreCase))?.Profile;
    }
}

/// <summary>Stores settings and effect profiles as JSON files, by default in %APPDATA%\RgbSync.</summary>
public sealed class SettingsStore
{
    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly char[] InvalidNameChars = Path.GetInvalidFileNameChars();

    public SettingsStore(string? folder = null)
    {
        Folder = folder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RgbSync");
        Directory.CreateDirectory(ProfilesFolder);
    }

    public string Folder { get; }
    public string ProfilesFolder => Path.Combine(Folder, "profiles");
    private string SettingsPath => Path.Combine(Folder, "settings.json");

    public AppSettings LoadSettings()
    {
        RecoveredFrom = null;
        bool damaged = File.Exists(SettingsPath);
        if (damaged && TryRead<AppSettings>(SettingsPath) is { } ok) return Upgrade(ok);
        if (damaged)
        {
            // For example after a power cut. Keep the broken file for a look later, and get it out of the way
            // so the next save doesn't turn it into the "previous" copy.
            File.Move(SettingsPath, SettingsPath + ".broken", overwrite: true);
        }
        // The file is damaged, or missing next to its own previous copy: use the newest good copy instead of starting over.
        var backups = damaged ? ListBackups().Select(b => Path.Combine(b, "settings.json")) : Enumerable.Empty<string>();
        foreach (var candidate in new[] { SettingsPath + PreviousSuffix }.Concat(backups))
        {
            if (TryRead<AppSettings>(candidate) is not { } old) continue;
            RecoveredFrom = candidate;
            return Upgrade(old);
        }
        return new AppSettings { LayoutVersion = DefaultLayout.Version };
    }

    /// <summary>Set when the last <see cref="LoadSettings"/> had to use an older copy because settings.json was damaged.</summary>
    public string? RecoveredFrom { get; private set; }

    private const string PreviousSuffix = ".previous";

    private static T? TryRead<T>(string path) where T : class
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json) : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Replaces a layout built from older starting positions; it is rebuilt from the new defaults on connect.</summary>
    private static AppSettings Upgrade(AppSettings s)
    {
        if (s.LayoutVersion < 2)
        {
            s.Layout = new LayoutConfig();
        }
        else if (s.LayoutVersion < 3)
        {
            // v0.5: keyboard and mouse join in. Drop only their old (disabled) entries so they are rebuilt;
            // the fan map from the fan finder stays as it is.
            s.Layout.Devices.RemoveAll(d => d.Groups.Any(g => g.Name is "Keyboard" or "Mouse"));
        }
        s.LayoutVersion = DefaultLayout.Version;
        (s.Cooling ??= new()).Clean();
        if (!s.SmoothDefaultsApplied)
        {
            // Smooth and slow: lift the old short default, keep anything the person chose that is already softer.
            if (s.TransitionSeconds < 0.4) s.TransitionSeconds = 0.4;
            s.SmoothDefaultsApplied = true;
        }
        return s;
    }

    public string BackupsFolder => Path.Combine(Folder, "backups");

    /// <summary>
    /// Copies settings.json and the profiles into backups/&lt;date&gt; from &lt;oldVersion&gt;. Keeps the newest <paramref name="keep"/> backups.
    /// Returns the backup folder, or null when there was nothing to back up.
    /// </summary>
    public string? Backup(string fromVersion, int keep = 5)
    {
        if (!File.Exists(SettingsPath)) return null;
        string label = string.IsNullOrWhiteSpace(fromVersion) ? "older" : fromVersion;
        foreach (var c in Path.GetInvalidFileNameChars()) label = label.Replace(c, '_');
        var dir = Path.Combine(BackupsFolder, $"{DateTime.Now:yyyy-MM-dd_HHmmss} from {label}");
        Directory.CreateDirectory(Path.Combine(dir, "profiles"));
        File.Copy(SettingsPath, Path.Combine(dir, "settings.json"), overwrite: true);
        foreach (var f in Directory.GetFiles(ProfilesFolder, "*.json"))
            File.Copy(f, Path.Combine(dir, "profiles", Path.GetFileName(f)), overwrite: true);
        var marker = Path.Combine(Folder, "builtins.txt");
        if (File.Exists(marker)) File.Copy(marker, Path.Combine(dir, "builtins.txt"), overwrite: true);
        if (File.Exists(DraftsPath)) File.Copy(DraftsPath, Path.Combine(dir, "unsaved.json"), overwrite: true);

        foreach (var old in ListBackups().Skip(keep))
        {
            try { Directory.Delete(old, recursive: true); } catch { /* keep it if it's in use */ }
        }
        return dir;
    }

    /// <summary>Backup folders, newest first.</summary>
    public IReadOnlyList<string> ListBackups() =>
        Directory.Exists(BackupsFolder)
            ? Directory.GetDirectories(BackupsFolder).OrderByDescending(d => Path.GetFileName(d), StringComparer.Ordinal).ToList()
            : new List<string>();

    /// <summary>Puts a backup back: settings.json and profiles are replaced by the backup's copies.</summary>
    public void Restore(string backupFolder)
    {
        var settings = Path.Combine(backupFolder, "settings.json");
        if (!File.Exists(settings)) throw new FileNotFoundException("This backup has no settings file.", settings);
        // Read the whole backup first: when it's damaged, the profiles in use have to stay.
        var text = File.ReadAllText(settings);
        var profiles = Directory.GetFiles(Path.Combine(backupFolder, "profiles"), "*.json").Select(f => (Name: Path.GetFileName(f), Text: File.ReadAllText(f))).ToList();
        foreach (var f in Directory.GetFiles(ProfilesFolder, "*.json")) File.Delete(f);
        foreach (var p in profiles) WriteAtomic(Path.Combine(ProfilesFolder, p.Name), p.Text);
        // Today's unsaved changes would hide the restored profiles, so they make way for those in the backup, if it has any.
        var drafts = Path.Combine(backupFolder, "unsaved.json");
        if (File.Exists(drafts)) File.Copy(drafts, DraftsPath, overwrite: true);
        else if (File.Exists(DraftsPath)) File.Delete(DraftsPath);
        var marker = Path.Combine(backupFolder, "builtins.txt");
        if (File.Exists(marker)) File.Copy(marker, Path.Combine(Folder, "builtins.txt"), overwrite: true);
        _written.Clear();
        WriteAtomic(SettingsPath, text);
    }

    public void SaveSettings(AppSettings settings) => WriteSettings(ToText(settings));

    /// <summary>The settings as they go to the disk. Separate from writing, so locks don't have to wait for the disk.</summary>
    public static string ToText(AppSettings settings) => JsonSerializer.Serialize(settings, Json);
    public void WriteSettings(string text) => WriteIfChanged(SettingsPath, text);

    private readonly Dictionary<string, string> _written = new();

    /// <summary>Skips the write when the file already holds this content, which also keeps the "previous" copy useful.</summary>
    private void WriteIfChanged(string path, string content)
    {
        if (_written.TryGetValue(path, out var last) && last == content && File.Exists(path)) return;
        WriteAtomic(path, content);
        _written[path] = content;
    }

    public IReadOnlyList<string> ListProfiles()
    {
        EnsureBuiltInProfiles();
        return Directory.GetFiles(ProfilesFolder, "*.json")
            .Select(Path.GetFileNameWithoutExtension)
            .OfType<string>()
            .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public EffectSettings LoadProfile(string name)
    {
        var path = ProfilePath(name);
        if (!File.Exists(path)) return BuiltInProfiles.All.First().Value.Clone();
        foreach (var candidate in new[] { path, path + PreviousSuffix }.Concat(ListBackups().Select(b => Path.Combine(b, "profiles", name + ".json"))))
            if (TryRead<EffectSettings>(candidate) is { } effect) return effect;
        return BuiltInProfiles.All.TryGetValue(name, out var builtIn) ? builtIn.Clone() : new EffectSettings();
    }

    private string DraftsPath => Path.Combine(Folder, "unsaved.json");

    /// <summary>Profile edits that weren't saved yet, by profile name. They survive switching profiles and restarts.</summary>
    public Dictionary<string, EffectSettings> LoadDrafts() =>
        TryRead<Dictionary<string, EffectSettings>>(DraftsPath) ?? new Dictionary<string, EffectSettings>();

    public void SaveDrafts(Dictionary<string, EffectSettings> drafts)
    {
        if (drafts.Count > 0) WriteIfChanged(DraftsPath, JsonSerializer.Serialize(drafts, Json));
        else if (File.Exists(DraftsPath)) File.Delete(DraftsPath);
    }

    public void SaveProfile(string name, EffectSettings effect) => WriteAtomic(ProfilePath(name), JsonSerializer.Serialize(effect, Json));

    public void DeleteProfile(string name)
    {
        var path = ProfilePath(name);
        if (File.Exists(path)) File.Delete(path);
        if (File.Exists(path + PreviousSuffix)) File.Delete(path + PreviousSuffix);
    }

    public static bool IsValidProfileName(string name) =>
        !string.IsNullOrWhiteSpace(name) && name.IndexOfAny(InvalidNameChars) < 0 && name.Trim() == name;

    public bool ProfileExists(string name) => IsValidProfileName(name) && File.Exists(ProfilePath(name));

    /// <summary>Writes a profile to a file anywhere, for backup or sharing.</summary>
    public void ExportProfile(string name, string path) =>
        File.WriteAllText(path, JsonSerializer.Serialize(LoadProfile(name), Json));

    /// <summary>
    /// Reads a profile file. The name comes from the file name (".rgbprofile" and ".json" removed).
    /// Throws <see cref="InvalidDataException"/> when the file isn't a Control Center profile.
    /// </summary>
    public static (string Name, EffectSettings Effect) ReadProfileFile(string path)
    {
        EffectSettings? effect;
        if (new FileInfo(path).Length > MaxProfileBytes) throw new InvalidDataException("This file is too big to be a Control Center profile.");
        try
        {
            effect = JsonSerializer.Deserialize<EffectSettings>(File.ReadAllText(path), Json);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("This file isn't a Control Center profile.", ex);
        }
        if (effect is null) throw new InvalidDataException("This file isn't a Control Center profile.");
        Clean(effect, inner: false);
        var name = Path.GetFileName(path);
        foreach (var ext in new[] { ".json", ".rgbprofile" })
            if (name.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) name = name[..^ext.Length];
        name = new string(name.Select(ch => InvalidNameChars.Contains(ch) ? '_' : ch).ToArray()).Trim();
        if (name.Length == 0) name = "Imported";
        return (name, effect);
    }

    private const long MaxProfileBytes = 1 << 20;
    private const int MaxColors = 64, MaxKeyframes = 500;

    /// <summary>A profile from somewhere else can hold anything. Broken values would stop the lights, so they are removed.</summary>
    private static void Clean(EffectSettings e, bool inner)
    {
        if (!Enum.IsDefined(e.Type) || !Enum.IsDefined(e.ScreenMode) || !Enum.IsDefined(e.Metric))
            throw new InvalidDataException("This file isn't a Control Center profile.");
        static List<string> Good(List<string>? colors) => (colors ?? new()).Where(c => Model.Rgb.TryParse(c, out _)).Take(MaxColors).ToList();
        static double In(double v, double min, double max) => Math.Clamp(v, min, max);
        e.Colors = Good(e.Colors);
        e.Keyframes = (e.Keyframes ?? new()).Where(k => k is not null).Take(MaxKeyframes)
            .Select(k => new Keyframe { Time = In(k.Time, 0, 86400), Colors = Good(k.Colors) }).ToList();
        e.Speed = In(e.Speed, 0, 20);
        e.Scale = In(e.Scale, 0, 100);
        e.Direction = In(e.Direction, -3600, 3600);
        e.LoopBlend = In(e.LoopBlend, 0, 86400);
        e.MetricMin = In(e.MetricMin, -1000, 10000);
        e.MetricMax = In(e.MetricMax, -1000, 10000);
        // Parts have no parts of their own.
        if (inner) e.Parts = null;
        if (e.Parts is null) return;
        foreach (var (part, effect) in e.Parts.ToList())
            if (effect is null || !Enum.IsDefined(part)) e.Parts.Remove(part);
            else Clean(effect, inner: true);
    }

    private string ProfilePath(string name)
    {
        if (!IsValidProfileName(name)) throw new ArgumentException($"Invalid profile name: '{name}'.");
        return Path.Combine(ProfilesFolder, name + ".json");
    }

    /// <summary>Adds built-in profiles that are missing (for example ones added in a newer version). Never overwrites.</summary>
    private void EnsureBuiltInProfiles()
    {
        var marker = Path.Combine(Folder, "builtins.txt");
        var known = File.Exists(marker) ? File.ReadAllLines(marker).ToHashSet() : new HashSet<string>();
        bool changed = false;
        foreach (var (name, effect) in BuiltInProfiles.All)
        {
            if (known.Contains(name)) continue; // added before; the user may have deleted it on purpose
            if (!File.Exists(ProfilePath(name))) SaveProfile(name, effect);
            known.Add(name);
            changed = true;
        }
        if (changed) File.WriteAllLines(marker, known.OrderBy(n => n));
    }

    /// <summary>
    /// Writes to a temporary file, makes sure it is really on the disk, then swaps it in and keeps the old file as
    /// "previous". A power cut at any point leaves at least one complete copy.
    /// </summary>
    internal static void WriteAtomic(string path, string content)
    {
        var tmp = path + ".tmp";
        using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            f.Write(System.Text.Encoding.UTF8.GetBytes(content));
            f.Flush(flushToDisk: true);
        }
        if (File.Exists(path)) File.Move(path, path + PreviousSuffix, overwrite: true);
        File.Move(tmp, path, overwrite: true);
    }
}

public static class BuiltInProfiles
{
    public static readonly IReadOnlyDictionary<string, EffectSettings> All = new Dictionary<string, EffectSettings>
    {
        ["Ocean wave"] = new() { Type = EffectType.Wave, Colors = new() { "#0050FF", "#00E0FF", "#0020A0" }, Speed = 0.2, Scale = 1, Direction = 180 },
        ["Rainbow sweep"] = new() { Type = EffectType.Rainbow, Speed = 0.15, Scale = 1, Direction = 180 },
        ["Rainbow fans"] = new() { Type = EffectType.RainbowFans, Speed = 0.12, Pulse = 0.5 },
        ["Christmas"] = new() { Type = EffectType.Christmas, Speed = 0.05, Pulse = 0.6 },
        ["Gold"] = new() { Type = EffectType.Gold, Speed = 0.06, Pulse = 0.5 },
        ["Fireworks"] = new() { Type = EffectType.Fireworks, Speed = 0.45 },
        ["Arctic white"] = new() { Type = EffectType.Static, Colors = new() { "#FFFFFF" } },
        ["Ice breathing"] = new() { Type = EffectType.Breathing, Colors = new() { "#0A3DFF", "#1E90FF", "#66CCFF", "#BDE8FF", "#FFFFFF" }, Speed = 0.15 },
        ["Calm breathing"] = new() { Type = EffectType.Breathing, Colors = new() { "#00A0FF", "#FFFFFF" }, Speed = 0.12 },
        ["Fan spin"] = new() { Type = EffectType.Spin, Colors = new() { "#00E0FF", "#8000FF" }, Speed = 0.8, TailLength = 0.6 },
        ["Screen sync"] = new() { Type = EffectType.Screen, ScreenMode = ScreenMode.Map, Smoothing = 0.75, Saturation = 1.4 },
        ["GPU temperature"] = new()
        {
            Type = EffectType.Monitor, Metric = RgbSync.Core.Inputs.MetricKind.GpuTemperature, MetricMin = 35, MetricMax = 80,
            Colors = new() { "#0050FF", "#00FFA0", "#FFA000", "#FF0000" },
        },
        ["Sunset"] = new() { Type = EffectType.Gradient, Colors = new() { "#FF3000", "#FF0070", "#6000FF" }, Direction = 90 },
        ["Day cycle"] = new()
        {
            Type = EffectType.Keyframes, Direction = 90, LoopBlend = 4,
            Keyframes = new()
            {
                new() { Time = 0, Colors = new() { "#FFB060", "#FF5020" } },
                new() { Time = 6, Colors = new() { "#80D0FF", "#FFFFFF" } },
                new() { Time = 12, Colors = new() { "#FF6000", "#A000FF" } },
                new() { Time = 18, Colors = new() { "#000040", "#2000A0" } },
            },
        },
    };
}

/// <summary>What the lights do while Windows is locked.</summary>
public enum LockedLights { Off, DimWhenAway, Full }
