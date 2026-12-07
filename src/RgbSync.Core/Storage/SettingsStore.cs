using System.Text.Json;
using System.Text.Json.Serialization;
using RgbSync.Core.Effects;
using RgbSync.Core.Model;

namespace RgbSync.Core.Storage;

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
    /// <summary>The <see cref="DefaultLayout.Version"/> the saved layout was built from.</summary>
    public int LayoutVersion { get; set; }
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
        try
        {
            if (File.Exists(SettingsPath))
                return Upgrade(JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath), Json) ?? new AppSettings());
        }
        catch (JsonException)
        {
            // Keep a copy of the broken file and start fresh rather than crash.
            File.Copy(SettingsPath, SettingsPath + ".broken", overwrite: true);
        }
        return new AppSettings { LayoutVersion = DefaultLayout.Version };
    }

    /// <summary>Replaces a layout built from older starting positions; it is rebuilt from the new defaults on connect.</summary>
    private static AppSettings Upgrade(AppSettings s)
    {
        if (s.LayoutVersion < DefaultLayout.Version)
        {
            s.Layout = new LayoutConfig();
            s.LayoutVersion = DefaultLayout.Version;
        }
        return s;
    }

    public void SaveSettings(AppSettings settings) => WriteAtomic(SettingsPath, JsonSerializer.Serialize(settings, Json));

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
        try
        {
            return JsonSerializer.Deserialize<EffectSettings>(File.ReadAllText(path), Json) ?? new EffectSettings();
        }
        catch (JsonException)
        {
            return new EffectSettings();
        }
    }

    public void SaveProfile(string name, EffectSettings effect) => WriteAtomic(ProfilePath(name), JsonSerializer.Serialize(effect, Json));

    public void DeleteProfile(string name)
    {
        var path = ProfilePath(name);
        if (File.Exists(path)) File.Delete(path);
    }

    public static bool IsValidProfileName(string name) =>
        !string.IsNullOrWhiteSpace(name) && name.IndexOfAny(InvalidNameChars) < 0 && name.Trim() == name;

    private string ProfilePath(string name)
    {
        if (!IsValidProfileName(name)) throw new ArgumentException($"Invalid profile name: '{name}'.");
        return Path.Combine(ProfilesFolder, name + ".json");
    }

    private void EnsureBuiltInProfiles()
    {
        if (Directory.EnumerateFiles(ProfilesFolder, "*.json").Any()) return;
        foreach (var (name, effect) in BuiltInProfiles.All) SaveProfile(name, effect);
    }

    private static void WriteAtomic(string path, string content)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, content);
        File.Move(tmp, path, overwrite: true);
    }
}

public static class BuiltInProfiles
{
    public static readonly IReadOnlyDictionary<string, EffectSettings> All = new Dictionary<string, EffectSettings>
    {
        ["Ocean wave"] = new() { Type = EffectType.Wave, Colors = new() { "#0050FF", "#00E0FF", "#0020A0" }, Speed = 0.2, Scale = 1, Direction = 180 },
        ["Rainbow sweep"] = new() { Type = EffectType.Rainbow, Speed = 0.15, Scale = 1, Direction = 180 },
        ["Arctic white"] = new() { Type = EffectType.Static, Colors = new() { "#FFFFFF" } },
        ["Calm breathing"] = new() { Type = EffectType.Breathing, Colors = new() { "#00A0FF", "#FFFFFF" }, Speed = 0.12 },
        ["Fan spin"] = new() { Type = EffectType.Spin, Colors = new() { "#00E0FF", "#8000FF" }, Speed = 0.8, TailLength = 0.6 },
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
