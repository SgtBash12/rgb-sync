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

    /// <summary>For "Find bridge", which asks Philips' website. The bridge itself is reached through <see cref="HueHttp"/>.</summary>
    public static readonly System.Net.Http.HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(5) };
    private System.Net.Http.HttpClient? _hueHttp;
    /// <summary>Encrypted, and only for the paired bridge. A pairing from before 2.0 learns the bridge's id at the first contact.</summary>
    public System.Net.Http.HttpClient HueHttp => _hueHttp ??= RgbSync.Core.Hue.HueConnection.Create(() => Settings.Hue.BridgeId, id =>
        Dispatcher.BeginInvoke(() =>
        {
            if (Settings.Hue.BridgeId.Length > 0) return;
            Settings.Hue.BridgeId = id;
            SaveSettings();
        }));
    public RgbSync.Core.Hue.HueSync? Hue { get; private set; }
    private DateTime _lastHueErrorLog;

    /// <summary>The fan places for this case: the user's own, or the FRAME 4000D set.</summary>
    public IReadOnlyList<RgbSync.Core.Model.FanSlot> Slots => Settings.Slots ?? RgbSync.Core.Model.DefaultLayout.Slots;
    public AppSettings Settings { get; private set; } = new();
    public RgbEngine Engine { get; private set; } = null!;
    public EffectSettings CurrentEffect { get; private set; } = new();
    public ScreenCapture Screen { get; } = new();

    /// <summary>Profile edits that aren't saved yet, by profile name. They survive switching profiles and restarts.</summary>
    private Dictionary<string, EffectSettings> _drafts = new();
    private readonly ProfilePicker _picker = new();
    private DispatcherTimer? _saveTimer;
    private string _lastLoggedStatus = "";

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
            // Restarted by Control Center itself (after restoring a backup): wait for the old copy to finish closing.
            try { first = _singleInstance.WaitOne(TimeSpan.FromSeconds(15)); }
            catch (AbandonedMutexException) { first = true; }
        }
        if (!first)
        {
            MessageBox.Show("Control Center, or its older version RgbSync, is already running. Look for its icon next to the clock. To start this version, exit the other one there first.", "Control Center");
            Shutdown();
            return;
        }

        Log.Folder = Store.Folder;
        DispatcherUnhandledException += (_, args) =>
        {
            Log.Error("Unhandled error in the window", args.Exception);
            MessageBox.Show(args.Exception.Message + "\n\nSettings → About → Copy diagnostics puts the details on the clipboard.",
                "Control Center error", MessageBoxButton.OK, MessageBoxImage.Warning);
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            Log.Error("Control Center crashed", args.ExceptionObject as Exception);
            // Leave the case on a calm, known colour instead of a frozen frame.
            try { Engine?.Stop(applyFallback: true); } catch { }
            try { SaveNow(); } catch { }
        };
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            // The OpenRGB client leaves its failed connection attempts behind; those are already in the log as "no OpenRGB".
            if (!args.Exception.Flatten().InnerExceptions.All(e => e is System.Net.Sockets.SocketException))
                Log.Error("Background task failed", args.Exception);
            args.SetObserved();
        };

        Settings = Store.LoadSettings();
        BackupOnVersionChange();
        Log.Info($"Control Center {Version} started");
        if (!Store.ListProfiles().Contains(Settings.ActiveProfile))
            Settings.ActiveProfile = Store.ListProfiles().First();
        if (Store.RecoveredFrom is { } recovered) Log.Warn("The settings file was damaged. Used " + recovered);
        _drafts = Store.LoadDrafts();
        foreach (var name in _drafts.Keys.Where(n => !Store.ProfileExists(n)).ToList()) _drafts.Remove(name);
        CurrentEffect = EffectFor(Settings.ActiveProfile);
        InitMonitoring();

        var inputs = new EffectInputs { Screen = Screen, Metrics = Monitor };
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
            // While OpenRGB is closed the same two lines would come back every few seconds.
            if (!s.StartsWith("Running", StringComparison.Ordinal) && !s.StartsWith("Connecting", StringComparison.Ordinal) && s != _lastLoggedStatus)
                Log.Info("Status: " + (_lastLoggedStatus = s));
            else if (s.StartsWith("Running", StringComparison.Ordinal)) _lastLoggedStatus = "";
            if (_tray != null) _tray.Text = Truncate("Control Center: " + s, 63);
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
            if (args.Mode == PowerModes.Suspend) { Engine.Blank(); MonitorSleeping(true); }
            else if (args.Mode == PowerModes.Resume)
            {
                Engine.Unblank();
                MonitorSleeping(false);
                // Right after waking up the board's lighting chip may still miss what it's told, and then it plays its own effect.
                _ = System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(10)).ContinueWith(_ => Engine.SetUpAgain(), System.Threading.Tasks.TaskScheduler.Default);
            }
        };
        SystemEvents.SessionSwitch += (_, args) => Dispatcher.BeginInvoke(() =>
        {
            if (args.Reason == SessionSwitchReason.SessionLock) _locked = true;
            else if (args.Reason == SessionSwitchReason.SessionUnlock) _locked = false;
            if (Hue != null) Hue.Suspended = _locked;
            UpdateBrightnessFactor();
            UpdateInputs();
        });

        _scheduleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _scheduleTimer.Tick += (_, _) =>
        {
            UpdateBrightnessFactor();
            UpdateWarmth();
        };
        _scheduleTimer.Start();
        UpdateBrightnessFactor();
        UpdateWarmth(); // the first frame takes it straight away, later changes ease in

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

        global::RgbSync.App.Startup.RefreshPaths();
        bool minimized = e.Args.Contains("--minimized") && Settings.StartMinimized && Settings.SetupDone;
        if (!minimized) ShowWindow();
        StartMonitoring();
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

    /// <summary>Puts a backup back and restarts Control Center so everything reloads from it.</summary>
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

    /// <param name="fade">True for a profile switch: blend over the crossfade time. False for live editing: at once.</param>
    public void ApplyEffect(EffectSettings effect, bool fade = false)
    {
        if (_focus) SetFocusMode(false);
        if (_autoProfile != null)
        {
            // Changing a look by hand wins over the automatic profile, or the lights wouldn't show the change.
            _picker.PickedByHand(DateTime.UtcNow);
            _autoProfile = null;
        }
        CurrentEffect = effect;
        Engine.SetEffect(effect, fade ? Settings.ProfileFadeSeconds : 0);
        UpdateInputs();
    }

    private bool Uses(EffectType type) =>
        CurrentEffect.Type == type || (CurrentEffect.Parts?.Values.Any(p => p.Type == type) ?? false);

    /// <summary>Screen capture only runs while an effect needs it and the lights show it.</summary>
    private void UpdateInputs()
    {
        if (Uses(EffectType.Screen) && !Engine.Paused && !_locked) Screen.Start(); else Screen.Stop();
    }

    /// <summary>A profile as it should look now: with the edits that weren't saved yet, if there are any.</summary>
    public EffectSettings EffectFor(string profile) => _drafts.TryGetValue(profile, out var d) ? d.Clone() : Store.LoadProfile(profile);

    public EffectSettings? DraftOf(string profile) => _drafts.TryGetValue(profile, out var d) ? d.Clone() : null;

    /// <summary>Remembers unsaved edits of a profile, or forgets them with null.</summary>
    public void SetDraft(string profile, EffectSettings? effect)
    {
        if (effect != null) _drafts[profile] = effect.Clone();
        else if (!_drafts.Remove(profile)) return;
        SaveSettings();
    }

    public void LoadProfile(string name)
    {
        if (_focus) SetFocusMode(false);
        _picker.PickedByHand(DateTime.UtcNow);
        _autoProfile = null;
        Settings.ActiveProfile = name;
        ApplyEffect(EffectFor(name), fade: true);
        SaveSettings();
        _window?.OnProfileLoadedElsewhere();
        _panel?.Refresh();
    }

    public void StepProfile(int direction)
    {
        var all = Store.ListProfiles().ToList();
        if (all.Count == 0) return;
        int i = all.IndexOf(Settings.ActiveProfile);
        LoadProfile(all[((i + direction) % all.Count + all.Count) % all.Count]);
        _tray?.ShowBalloonTip(1500, "Control Center", Settings.ActiveProfile, Forms.ToolTipIcon.None);
    }

    /// <summary>Saves half a second after the last change, so dragging a slider writes the file once.</summary>
    public void SaveSettings()
    {
        if (_saveTimer is null)
        {
            _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(0.5) };
            _saveTimer.Tick += (_, _) =>
            {
                try { SaveNow(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("Settings couldn't be saved", ex); }
            };
        }
        _saveTimer.Stop();
        if (!_exiting) _saveTimer.Start();
    }

    public void SaveNow()
    {
        _saveTimer?.Stop();
        Settings.Brightness = Engine.Brightness;
        Settings.Fps = Engine.Fps;
        Settings.FallbackColor = Engine.FallbackColor.ToHex();
        // The readings thread learns fans while it runs, so its lock is needed as well.
        // The disk comes after the locks, because the lights and the fans need them as well.
        var text = Monitor.Locked(() => Fans.Locked(_ => Engine.ReadLayout(_ => SettingsStore.ToText(Settings))));
        Store.WriteSettings(text);
        Store.SaveDrafts(_drafts);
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
        // While locked the lock screen is in front, which would end the automatic profile of the program behind it.
        if (Engine.Paused || _focus || _locked) return;
        var program = ForegroundApp.Current();
        if (program is null || program.Equals("ControlCenter", StringComparison.OrdinalIgnoreCase) || program.Equals("RgbSync", StringComparison.OrdinalIgnoreCase)) return;
        var wanted = _picker.Pick(Settings.AutoProfiles, program, Store.ProfileExists, DateTime.UtcNow);
        if (wanted == _autoProfile) return;

        _autoProfile = wanted;
        // Switch without changing the saved active profile, so leaving the program brings it back.
        var effect = EffectFor(wanted ?? Settings.ActiveProfile);
        CurrentEffect = effect;
        Engine.SetEffect(effect, Settings.ProfileFadeSeconds);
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

    // ---------- evening warmth ----------

    /// <summary>How warm the colours should be right now (0 = normal), from the settings and the clock.</summary>
    public double WarmthNow => Settings.WarmthEnabled
        ? Schedule.WarmthAt(TimeOnly.FromDateTime(DateTime.Now), Settings.WarmthStart, Settings.WarmthEnd) * Math.Clamp(Settings.WarmthStrength, 0, 1)
        : 0;

    /// <summary>Sets the target warmth; the engine eases towards it over a minute, so steps are never visible.</summary>
    public void UpdateWarmth() => Engine.Warmth = WarmthNow;

    // ---------- favourites ----------

    public void ToggleFavorite(string profile)
    {
        if (!Settings.Favorites.Remove(profile)) Settings.Favorites.Add(profile);
        SaveSettings();
        RefreshProfilesMenu();
        _panel?.Refresh();
    }

    public IReadOnlyList<string> FavoriteProfiles()
    {
        var all = Store.ListProfiles();
        return Settings.Favorites.Where(all.Contains).ToList();
    }

    // ---------- idle dimming ----------

    private void CheckIdle()
    {
        // Screen sync is for watching things, which means no input for a long time: never dim it.
        bool idle = Settings.IdleEnabled
                    && CurrentEffect.Type != EffectType.Screen
                    && IdleTime.Current >= TimeSpan.FromMinutes(Math.Max(1, Settings.IdleMinutes));
        // "Keep running while locked" would be pointless if the lights dimmed after a few minutes. Lights that were already dim stay dim.
        if (idle && _locked && !Settings.OffWhenLocked) return;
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
        // Windows can take seconds to answer, and the window shouldn't freeze for it.
        System.Threading.Tasks.Task.Run(() => { if (!global::RgbSync.App.Startup.OpenRgbRunning) global::RgbSync.App.Startup.RunOpenRgbTask(); });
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
            effect = EffectFor(Settings.ActiveProfile);
        }
        CurrentEffect = effect;
        Engine.SetEffect(effect, Settings.ProfileFadeSeconds);
        UpdateInputs();
        if (_focusItem != null) _focusItem.Checked = on;
        _panel?.Refresh();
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
        if (name is "render-started" or "render-done" or "render-failed") FollowRender(name, path);
        TryDelete(path);
        if (name == "render-started" || !Settings.AlertsEnabled || (DateTime.Now - _lastSignal).TotalSeconds < 2) return;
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
        _panel?.Refresh();
    }

    // ---------- window and tray ----------

    public void RefreshProfilesMenu()
    {
        if (_profilesMenu is null) return;
        _profilesMenu.DropDownItems.Clear();
        var favorites = FavoriteProfiles();
        var ordered = Schedule.FavoritesFirst(Store.ListProfiles(), favorites);
        for (int i = 0; i < ordered.Count; i++)
        {
            var name = ordered[i];
            if (i == favorites.Count && i > 0) _profilesMenu.DropDownItems.Add(new Forms.ToolStripSeparator());
            var item = new Forms.ToolStripMenuItem(favorites.Contains(name) ? "★ " + name : name) { Checked = name == Settings.ActiveProfile };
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
        menu.Items.Add("Open Control Center", null, (_, _) => ShowWindow());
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
            Icon = new System.Drawing.Icon(iconStream, Forms.SystemInformation.SmallIconSize),
            Text = "Control Center",
            ContextMenuStrip = menu,
            Visible = true,
        };
        // One click: the small tray panel. Double-click: the full window.
        _tray.MouseClick += (_, ev) =>
        {
            if (ev.Button == Forms.MouseButtons.Left) Dispatcher.BeginInvoke(ShowTrayPanel);
        };
        _tray.DoubleClick += (_, _) =>
        {
            _panel?.Close();
            ShowWindow();
        };
        RefreshProfilesMenu();
    }

    private TrayPanel? _panel;
    private DateTime _panelClosedAt;

    public void ShowTrayPanel()
    {
        if (_panel != null)
        {
            _panel.Close();
            return;
        }
        // Clicking the tray icon while the panel is open first closes it (it lost focus): don't open it again.
        if (DateTime.UtcNow - _panelClosedAt < TimeSpan.FromMilliseconds(400)) return;
        _panel = new TrayPanel(this);
        _panel.Closed += (_, _) =>
        {
            _panel = null;
            _panelClosedAt = DateTime.UtcNow;
        };
        _panel.ShowNearTray();
    }


    public void SetPaused(bool paused)
    {
        Engine.Paused = paused;
        if (_pauseItem != null) _pauseItem.Checked = paused;
        UpdateInputs();
        _window?.OnPausedChanged();
        _panel?.Refresh();
    }

    /// <summary>Starts or stops the Hue lamps following the case, from the current settings.</summary>
    public void RestartHue()
    {
        Hue?.Dispose();
        Hue = null;
        var h = Settings.Hue;
        if (!h.Enabled || h.BridgeIp.Length == 0 || h.Username.Length == 0 || !h.Lamps.Any(l => l.Enabled)) return;
        Hue = new RgbSync.Core.Hue.HueSync(Engine, new RgbSync.Core.Hue.HueClient(HueHttp, h.BridgeIp, h.Username), () => Settings.Hue);
        Hue.OnError += ex =>
        {
            // The loop retries every 10 s; log at most once a minute.
            if (DateTime.UtcNow - _lastHueErrorLog < TimeSpan.FromMinutes(1)) return;
            _lastHueErrorLog = DateTime.UtcNow;
            Log.Error("Hue Bridge", ex);
        };
        Hue.Suspended = _locked;
        Hue.Start();
        Log.Info($"Hue: {h.Lamps.Count(l => l.Enabled)} lamps follow the case");
    }

    /// <param name="lightsOff">True when Windows is shutting down, restarting or signing out: leave the lights off
    /// instead of on the fallback colour.</param>
    public void ExitApp(bool lightsOff = false, bool save = true)
    {
        if (_exiting) return;
        _exiting = true;
        Log.Info(lightsOff ? "Windows is shutting down: lights off" : "Exit");
        if (save)
        {
            try { SaveNow(); } catch { /* never block exit */ }
        }
        _saveTimer?.Stop();
        // The window goes first: it puts the header sizes back if the fan finder was running, which needs the connection.
        try { _window?.Close(); } catch (Exception ex) { Log.Error("Closing the window", ex); }
        _scheduleTimer?.Stop();
        _focusTimer?.Stop();
        _signals?.Dispose();
        _hotkeys?.Dispose();
        _panel?.Close();
        try { StopMonitoring(); } catch (Exception ex) { Log.Error("Stopping the readings", ex); } // the lights still have to be set
        Screen.Dispose();
        // Full brightness for the fallback colour, even if the PC was locked or in night mode.
        Engine.BrightnessFactor = 1;
        Engine.Stop(applyFallback: true, lightsOff ? Rgb.Black : null);
        // The Hue lamps are room lights: they go back to how they were before Control Center took them over. This waits for the
        // bridge, so it comes after the case: Windows gives a closing program only a few seconds.
        Hue?.Dispose();
        Engine.Dispose();
        if (_tray != null)
        {
            _tray.Visible = false;
            _tray.Dispose();
        }
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _singleInstance?.Dispose();
        base.OnExit(e);
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";
}
