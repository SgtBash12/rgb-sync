using System;
using System.Linq;
using System.Threading;
using System.Windows;
using Microsoft.Win32;
using RgbSync.Core.Effects;
using RgbSync.Core.Engine;
using RgbSync.Core.Hardware;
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

    public bool IsExiting => _exiting;

    public SettingsStore Store { get; } = new();
    public AppSettings Settings { get; private set; } = new();
    public RgbEngine Engine { get; private set; } = null!;
    public EffectSettings CurrentEffect { get; private set; } = new();

    public static new App Current => (App)Application.Current;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstance = new Mutex(true, @"Local\RgbSync.SingleInstance", out bool first);
        if (!first)
        {
            MessageBox.Show("RgbSync is already running. Look for its icon in the system tray.", "RgbSync");
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(args.Exception.Message, "RgbSync error", MessageBoxButton.OK, MessageBoxImage.Warning);
            args.Handled = true;
        };

        Settings = Store.LoadSettings();
        if (!Store.ListProfiles().Contains(Settings.ActiveProfile))
            Settings.ActiveProfile = Store.ListProfiles().First();
        CurrentEffect = Store.LoadProfile(Settings.ActiveProfile);

        Engine = new RgbEngine(new OpenRgbBackend(Settings.OpenRgbHost, Settings.OpenRgbPort), Settings.Layout, CurrentEffect)
        {
            Brightness = Settings.Brightness,
            Fps = Settings.Fps,
            FallbackColor = Rgb.TryParse(Settings.FallbackColor, out var fb) ? fb : Rgb.White,
        };
        Engine.Connected += (_, _) => Dispatcher.BeginInvoke(SaveSettings);
        Engine.StatusChanged += (_, s) => Dispatcher.BeginInvoke(() =>
        {
            if (_tray != null) _tray.Text = Truncate("RgbSync: " + s, 63);
        });

        CreateTray();
        Engine.Start();

        // Leave the lights on the fallback colour when Windows signs out or shuts down.
        SystemEvents.SessionEnding += (_, _) => Dispatcher.Invoke(ExitApp);

        bool minimized = e.Args.Contains("--minimized") && Settings.StartMinimized;
        if (!minimized) ShowWindow();
    }

    public void ApplyEffect(EffectSettings effect)
    {
        CurrentEffect = effect;
        Engine.SetEffect(effect);
    }

    public void LoadProfile(string name)
    {
        Settings.ActiveProfile = name;
        ApplyEffect(Store.LoadProfile(name));
        SaveSettings();
        _window?.OnProfileLoadedElsewhere();
    }

    public void SaveSettings()
    {
        Settings.Brightness = Engine.Brightness;
        Settings.Fps = Engine.Fps;
        Settings.FallbackColor = Engine.FallbackColor.ToHex();
        Engine.ReadLayout(_ => { Store.SaveSettings(Settings); return 0; });
    }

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

    public void ExitApp()
    {
        if (_exiting) return;
        _exiting = true;
        try { SaveSettings(); } catch { /* never block exit */ }
        Engine.Stop(applyFallback: true);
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
