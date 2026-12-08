using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using RgbSync.Core.Effects;
using RgbSync.Core.Engine;
using RgbSync.Core.Hardware;
using RgbSync.Core.Inputs;
using RgbSync.Core.Model;
using RgbSync.Core.Storage;
using Forms = System.Windows.Forms;

namespace RgbSync.App;

public partial class App : Application
{
    private Mutex? _singleInstance;
    private Forms.NotifyIcon? _tray;
    private Forms.ToolStripMenuItem? _pauseItem;
    private Forms.ToolStripMenuItem? _profilesMenu;
    private MainWindow? _window;
    private bool _exiting;

    private Hotkeys? _hotkeys;
    private DispatcherTimer? _scheduleTimer;
    private DispatcherTimer? _focusTimer;
    private FileSystemWatcher? _signals;
    private DateTime _lastSignal = DateTime.MinValue;
    private bool _locked;
    private bool _idle;
    private bool _focus;
    private DateTime _lastOpenRgbStart = DateTime.MinValue;
    private Forms.ToolStripMenuItem? _focusItem;
    private string? _autoProfile;

    public bool IsExiting => _exiting;

    public SettingsStore Store { get; } = new();

    /// <summary>Shared for the Hue Bridge; short timeout so a missing bridge never holds anything up.</summary>
    public static readonly System.Net.Http.HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(5) };
    public RgbSync.Core.Hue.HueSync? Hue { get; private set; }
    private DateTime _lastHueErrorLog;

    /// <summary>The fan places for this case: the user's own, or the FRAME 4000D set.</summary>
    public IReadOnlyList<RgbSync.Core.Model.FanSlot> Slots => Settings.Slots ?? RgbSync.Core.Model.DefaultLayout.Slots;
    public AppSettings Settings { get; private set; } = new();
    public RgbEngine Engine { get; private set; } = null!;
    public EffectSettings CurrentEffect { get; private set; } = new();
    public ScreenCapture Screen { get; } = new();
    public SystemMetrics Metrics { get; } = new();

    /// <summary>Profile chosen automatically because a program is in front, or null.</summary>
    public string? AutoProfile => _autoProfile;
    /// <summary>Focus mode is on: one still colour, no effects.</summary>
    public bool FocusMode => _focus;
    /// <summary>The lights are dimmed because nobody has used the PC for a while.</summary>
    public bool Idle => _idle;
    public string HotkeyStatus { get; private set; } = "";

    public static new App Current => (App)Application.Current;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstance = new Mutex(true, @"Local\RgbSync.SingleInstance", out bool first);
        if (!first && e.Args.Contains("--restarted"))
        {
            // Restarted by RgbSync itself (after restoring a backup): wait for the old copy to finish closing.
            try { first = _singleInstance.WaitOne(TimeSpan.FromSeconds(15)); }
            catch (AbandonedMutexException) { first = true; }
        }
        if (!first)
        {
            MessageBox.Show("RgbSync is already running. Look for its icon in the system tray.", "RgbSync");
            Shutdown();
            return;
        }

        Log.Folder = Store.Folder;
        DispatcherUnhandledException += (_, args) =>
        {
            Log.Error("Unhandled error in the window", args.Exception);
            MessageBox.Show(args.Exception.Message + "\n\nSettings → About → Copy diagnostics puts the details on the clipboard.",
                "RgbSync error", MessageBoxButton.OK, MessageBoxImage.Warning);
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            Log.Error("RgbSync crashed", args.ExceptionObject as Exception);
            // Leave the case on a calm, known colour instead of a frozen frame.
            try { Engine?.Stop(applyFallback: true); } catch { }
        };
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error("Background task failed", args.Exception);
            args.SetObserved();
        };

        Settings = Store.LoadSettings();
        BackupOnVersionChange();
        Log.Info($"RgbSync {Version} started");
        if (!Store.ListProfiles().Contains(Settings.ActiveProfile))
            Settings.ActiveProfile = Store.ListProfiles().First();
        CurrentEffect = Store.LoadProfile(Settings.ActiveProfile);

        var inputs = new EffectInputs { Screen = Screen, Metrics = Metrics };
        Engine = new RgbEngine(new OpenRgbBackend(Settings.OpenRgbHost, Settings.OpenRgbPort), Settings.Layout, CurrentEffect, inputs)
        {
            Brightness = Settings.Brightness,
            Fps = Settings.Fps,
            FallbackColor = Rgb.TryParse(Settings.FallbackColor, out var fb) ? fb : Rgb.White,
        };
        ApplyTransition(Settings.TransitionSeconds);
        Engine.FactorFadeSeconds = 1.5;
        Engine.Connected += (_, _) => Dispatcher.BeginInvoke(SaveSettings);
        Engine.StatusChanged += (_, s) => Dispatcher.BeginInvoke(() =>
        {
            if (!s.StartsWith("Running", StringComparison.Ordinal)) Log.Info("Status: " + s);
            if (_tray != null) _tray.Text = Truncate("RgbSync: " + s, 63);
        });

        CreateTray();
        UpdateInputs();
        Engine.Start();
        RestartHue();

        // Shut down, restart or sign out: turn the lights off. Many boards keep the ARGB headers powered
        // while the PC is off, so whatever was sent last would otherwise stay lit.
        SystemEvents.SessionEnding += (_, _) => Dispatcher.Invoke(() => ExitApp(lightsOff: true));
        // Sleep and hibernate: lights off now, back on when the PC wakes up.
        SystemEvents.PowerModeChanged += (_, args) =>
        {
            if (args.Mode == PowerModes.Suspend) Engine.Blank();
            else if (args.Mode == PowerModes.Resume) Engine.Unblank();
        };
        SystemEvents.SessionSwitch += (_, args) => Dispatcher.BeginInvoke(() =>
        {
            if (args.Reason == SessionSwitchReason.SessionLock) _locked = true;
            else if (args.Reason == SessionSwitchReason.SessionUnlock) _locked = false;
            UpdateBrightnessFactor();
        });

        _scheduleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _scheduleTimer.Tick += (_, _) => UpdateBrightnessFactor();
        _scheduleTimer.Start();
        UpdateBrightnessFactor();

        _focusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        _focusTimer.Tick += (_, _) =>
        {
            CheckForegroundProgram();
            CheckIdle();
            EnsureOpenRgb();
        };
        _focusTimer.Start();

        StartSignalWatcher();
        ApplyHotkeys();

        global::RgbSync.App.Startup.RefreshStartMenuShortcut();
        bool minimized = e.Args.Contains("--minimized") && Settings.StartMinimized && Settings.SetupDone;
        if (!minimized) ShowWindow();
    }

    public static string Version => typeof(App).Assembly.GetName().Version?.ToString(3) ?? "?";

    /// <summary>Before a new version touches the settings for the first time, keep a copy of them.</summary>
    private void BackupOnVersionChange()
    {
        if (Settings.LastVersion == Version) return;
        try
        {
            var dir = Store.Backup(Settings.LastVersion);
            if (dir != null) Log.Info($"Backed up settings from {(Settings.LastVersion == "" ? "an older version" : Settings.LastVersion)} to {dir}");
        }
        catch (Exception ex)
        {
            Log.Error("Settings backup failed", ex);
        }
        Settings.LastVersion = Version;
        Store.SaveSettings(Settings);
    }

    /// <summary>Puts a backup back and restarts RgbSync so everything reloads from it.</summary>
    public void RestoreBackup(string folder)
    {
        Store.Restore(folder);
        Log.Info("Restored settings from " + folder);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, "--restarted") { UseShellExecute = false });
        ExitApp(save: false);
    }

    public void SetupFinished()
    {
        Settings.SetupDone = true;
        SaveSettings();
    }

    // ---------- effects and profiles ----------

    public void ApplyEffect(EffectSettings effect)
    {
        if (_focus) SetFocusMode(false);
        CurrentEffect = effect;
        Engine.SetEffect(effect);
        UpdateInputs();
    }

    /// <summary>Screen capture and system readings only run while an effect needs them.</summary>
    private void UpdateInputs()
    {
        if (CurrentEffect.Type == EffectType.Screen) Screen.Start(); else Screen.Stop();
        if (CurrentEffect.Type == EffectType.Monitor) Metrics.Start(); else Metrics.Stop();
    }

    public void LoadProfile(string name)
    {
        _autoProfile = null;
        if (_focus) SetFocusMode(false);
        Settings.ActiveProfile = name;
        ApplyEffect(Store.LoadProfile(name));
        SaveSettings();
        _window?.OnProfileLoadedElsewhere();
    }

    public void StepProfile(int direction)
    {
        var all = Store.ListProfiles().ToList();
        if (all.Count == 0) return;
        int i = all.IndexOf(Settings.ActiveProfile);
        LoadProfile(all[((i + direction) % all.Count + all.Count) % all.Count]);
        _tray?.ShowBalloonTip(1500, "RgbSync", Settings.ActiveProfile, Forms.ToolTipIcon.None);
    }

    public void SaveSettings()
    {
        Settings.Brightness = Engine.Brightness;
        Settings.Fps = Engine.Fps;
        Settings.FallbackColor = Engine.FallbackColor.ToHex();
        Engine.ReadLayout(_ => { Store.SaveSettings(Settings); return 0; });
    }

    public void ApplyTransition(double seconds)
    {
        seconds = Math.Clamp(seconds, 0, 2);
        Settings.TransitionSeconds = seconds;
        Engine.SafeTransitions = seconds > 0;
        Engine.MaxChangePerSecond = seconds > 0 ? 255 / seconds : 255;
    }

    // ---------- automatic profiles ----------

    private void CheckForegroundProgram()
    {
        if (Engine.Paused || _focus) return;
        var program = ForegroundApp.Current();
        if (program is null || string.Equals(program, "RgbSync", StringComparison.OrdinalIgnoreCase)) return;
        var wanted = Schedule.ProfileFor(Settings.AutoProfiles, program);
        if (wanted != null && !Store.ListProfiles().Contains(wanted)) wanted = null;
        if (wanted == _autoProfile) return;

        _autoProfile = wanted;
        // Switch without changing the saved active profile, so leaving the program brings it back.
        var effect = wanted != null ? Store.LoadProfile(wanted) : Store.LoadProfile(Settings.ActiveProfile);
        CurrentEffect = effect;
        Engine.SetEffect(effect);
        UpdateInputs();
    }

    // ---------- night schedule and lock ----------

    public void UpdateBrightnessFactor()
    {
        double factor = 1.0;
        if (Settings.NightEnabled && Schedule.IsNight(TimeOnly.FromDateTime(DateTime.Now), Settings.NightStart, Settings.NightEnd))
            factor = Math.Clamp(Settings.NightBrightness, 0, 1);
        if (_idle) factor = Math.Min(factor, Math.Clamp(Settings.IdleBrightness, 0, 1));
        if (_locked && Settings.OffWhenLocked) factor = 0;
        Engine.BrightnessFactor = factor;
    }

    // ---------- idle dimming ----------

    private void CheckIdle()
    {
        // Screen sync is for watching things, which means no input for a long time: never dim it.
        bool idle = Settings.IdleEnabled
                    && CurrentEffect.Type != EffectType.Screen
                    && IdleTime.Current >= TimeSpan.FromMinutes(Math.Max(1, Settings.IdleMinutes));
        if (idle == _idle) return;
        _idle = idle;
        UpdateBrightnessFactor();
    }

    // ---------- OpenRGB auto-start ----------

    /// <summary>When OpenRGB isn't running, start it through its sign-in task (no prompt). At most once a minute.</summary>
    private void EnsureOpenRgb()
    {
        if (!Settings.AutoStartOpenRgb || Engine.IsConnected) return;
        if ((DateTime.Now - _lastOpenRgbStart).TotalSeconds < 60) return;
        _lastOpenRgbStart = DateTime.Now;
        if (global::RgbSync.App.Startup.OpenRgbRunning) return;
        global::RgbSync.App.Startup.RunOpenRgbTask();
    }

    // ---------- focus mode ----------

    public void SetFocusMode(bool on)
    {
        if (on == _focus) return;
        _focus = on;
        EffectSettings effect;
        if (on)
        {
            effect = new EffectSettings { Type = EffectType.Static, Colors = new() { Rgb.TryParse(Settings.FocusColor, out var c) ? c.ToHex() : "#FFF1E0" } };
        }
        else
        {
            _autoProfile = null;
            effect = Store.LoadProfile(Settings.ActiveProfile);
        }
        CurrentEffect = effect;
        Engine.SetEffect(effect);
        UpdateInputs();
        if (_focusItem != null) _focusItem.Checked = on;
        _window?.OnFocusModeChanged();
    }

    public void ToggleFocusMode() => SetFocusMode(!_focus);

    // ---------- alerts ----------

    public string SignalsFolder => Path.Combine(Store.Folder, "signals");

    private void StartSignalWatcher()
    {
        Directory.CreateDirectory(SignalsFolder);
        foreach (var f in Directory.GetFiles(SignalsFolder)) TryDelete(f); // ignore stale signals from before start
        _signals = new FileSystemWatcher(SignalsFolder) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite };
        FileSystemEventHandler handler = (_, ev) => Dispatcher.BeginInvoke(() => OnSignal(ev.FullPath));
        _signals.Created += handler;
        _signals.Changed += handler;
        _signals.EnableRaisingEvents = true;
    }

    private void OnSignal(string path)
    {
        var name = Path.GetFileName(path).ToLowerInvariant();
        TryDelete(path);
        if (!Settings.AlertsEnabled || (DateTime.Now - _lastSignal).TotalSeconds < 2) return;
        _lastSignal = DateTime.Now;
        if (name == "render-done") Engine.Flash(new Rgb(0, 255, 90), 3);
        else if (name == "render-failed") Engine.Flash(new Rgb(255, 30, 0), 3);
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch { /* the writer may still hold it; it is replaced next time */ }
    }

    /// <summary>Copies the Blender add-on next to the settings and returns its path.</summary>
    public string ExportBlenderAddon()
    {
        var folder = Path.Combine(Store.Folder, "blender");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "rgbsync_render_alert.py");
        using var res = GetResourceStream(new Uri("pack://application:,,,/Assets/rgbsync_render_alert.py")).Stream;
        using var file = File.Create(path);
        res.CopyTo(file);
        return path;
    }

    // ---------- hotkeys ----------

    public void ApplyHotkeys()
    {
        _hotkeys ??= new Hotkeys();
        _hotkeys.UnregisterAll();
        if (!Settings.HotkeysEnabled)
        {
            HotkeyStatus = "Shortcuts are off.";
            return;
        }
        const uint mods = Hotkeys.Ctrl | Hotkeys.Alt;
        var failed = new System.Collections.Generic.List<string>();
        void Reg(Key key, string label, Action action)
        {
            if (!_hotkeys!.Register(mods, key, action)) failed.Add(label);
        }
        Reg(Key.Right, "Ctrl+Alt+→", () => StepProfile(1));
        Reg(Key.Left, "Ctrl+Alt+←", () => StepProfile(-1));
        Reg(Key.Up, "Ctrl+Alt+↑", () => SetBrightness(Engine.Brightness + 0.1));
        Reg(Key.Down, "Ctrl+Alt+↓", () => SetBrightness(Engine.Brightness - 0.1));
        Reg(Key.P, "Ctrl+Alt+P", () => SetPaused(!Engine.Paused));
        Reg(Key.F, "Ctrl+Alt+F", ToggleFocusMode);
        HotkeyStatus = failed.Count == 0
            ? "All shortcuts are active."
            : "Used by another program, so not active: " + string.Join(", ", failed);
    }

    public void SetBrightness(double value)
    {
        Engine.Brightness = Math.Round(Math.Clamp(value, 0, 1), 2);
        SaveSettings();
        _window?.OnBrightnessChangedElsewhere();
    }

    // ---------- window and tray ----------

    public void RefreshProfilesMenu()
    {
        if (_profilesMenu is null) return;
        _profilesMenu.DropDownItems.Clear();
        foreach (var name in Store.ListProfiles())
        {
            var item = new Forms.ToolStripMenuItem(name) { Checked = name == Settings.ActiveProfile };
            item.Click += (_, _) => LoadProfile(name);
            _profilesMenu.DropDownItems.Add(item);
        }
    }

    public void ShowWindow()
    {
        if (_window is null)
        {
            _window = new MainWindow();
            _window.Closed += (_, _) => _window = null;
        }
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    private void CreateTray()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Open RgbSync", null, (_, _) => ShowWindow());
        _profilesMenu = new Forms.ToolStripMenuItem("Profiles");
        menu.Items.Add(_profilesMenu);
        var brightness = new Forms.ToolStripMenuItem("Brightness");
        foreach (var pct in new[] { 100, 75, 50, 25, 10 })
        {
            int p = pct;
            brightness.DropDownItems.Add($"{p}%", null, (_, _) => SetBrightness(p / 100.0));
        }
        menu.Items.Add(brightness);
        _focusItem = new Forms.ToolStripMenuItem("Focus mode (calm white)");
        _focusItem.Click += (_, _) => ToggleFocusMode();
        menu.Items.Add(_focusItem);
        _pauseItem = new Forms.ToolStripMenuItem("Pause lighting");
        _pauseItem.Click += (_, _) => SetPaused(!Engine.Paused);
        menu.Items.Add(_pauseItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => ExitApp());
        menu.Opening += (_, _) => RefreshProfilesMenu();

        var iconStream = GetResourceStream(new Uri("pack://application:,,,/Assets/RgbSync.ico")).Stream;
        _tray = new Forms.NotifyIcon
        {
            Icon = new System.Drawing.Icon(iconStream),
            Text = "RgbSync",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _tray.DoubleClick += (_, _) => ShowWindow();
        RefreshProfilesMenu();
    }

    public void SetPaused(bool paused)
    {
        Engine.Paused = paused;
        if (_pauseItem != null) _pauseItem.Checked = paused;
        _window?.OnPausedChanged();
    }

    /// <param name="lightsOff">True when Windows is shutting down, restarting or signing out: leave the lights off
    /// instead of on the fallback colour.</param>
    /// <summary>Starts or stops the Hue lamps following the case, from the current settings.</summary>
    public void RestartHue()
    {
        Hue?.Dispose();
        Hue = null;
        var h = Settings.Hue;
        if (!h.Enabled || h.BridgeIp.Length == 0 || h.Username.Length == 0 || !h.Lamps.Any(l => l.Enabled)) return;
        Hue = new RgbSync.Core.Hue.HueSync(Engine, new RgbSync.Core.Hue.HueClient(Http, h.BridgeIp, h.Username), () => Settings.Hue);
        Hue.OnError += ex =>
        {
            // The loop retries every 10 s; log at most once a minute.
            if (DateTime.UtcNow - _lastHueErrorLog < TimeSpan.FromMinutes(1)) return;
            _lastHueErrorLog = DateTime.UtcNow;
            Log.Error("Hue Bridge", ex);
        };
        Hue.Start();
        Log.Info($"Hue: {h.Lamps.Count(l => l.Enabled)} lamps follow the case");
    }

    public void ExitApp(bool lightsOff = false, bool save = true)
    {
        if (_exiting) return;
        _exiting = true;
        Log.Info(lightsOff ? "Windows is shutting down: lights off" : "Exit");
        if (save)
        {
            try { SaveSettings(); } catch { /* never block exit */ }
        }
        _scheduleTimer?.Stop();
        _focusTimer?.Stop();
        _signals?.Dispose();
        _hotkeys?.Dispose();
        // The Hue lamps are room lights: they keep their last colour instead of going dark with the PC.
        Hue?.Dispose();
        Screen.Dispose();
        Metrics.Dispose();
        // Full brightness for the fallback colour, even if the PC was locked or in night mode.
        Engine.BrightnessFactor = 1;
        Engine.Stop(applyFallback: true, lightsOff ? Rgb.Black : null);
        Engine.Dispose();
        if (_tray != null)
        {
            _tray.Visible = false;
            _tray.Dispose();
        }
        _window?.Close();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _singleInstance?.Dispose();
        base.OnExit(e);
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";
}
