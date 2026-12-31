using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RgbSync.Core.Model;

namespace RgbSync.App;

/// <summary>
/// Main window. Split over several files:
/// MainWindow.Effects.cs (effect editor and profiles), MainWindow.CaseMap.cs (fan finder, preview, layout),
/// MainWindow.Settings.cs (automation and settings pages).
/// </summary>
public partial class MainWindow : Window
{
    private readonly App _app = App.Current;
    private readonly DispatcherTimer _timer;
    private int _tick;
    private bool _loading;

    public MainWindow()
    {
        InitializeComponent();
        VersionText.Text = $"Control Center {typeof(App).Assembly.GetName().Version?.ToString(3)}";
        Ui.DarkTitleBar(this);

        InitParts();
        InitEffects();
        InitSettings();
        InitV15Settings();
        InitCaseMap();
        InitCaseEditor();
        InitHue();

        _app.Engine.Connected += Engine_Connected;

        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
        _timer.Tick += (_, _) =>
        {
            bool visible = IsVisible && WindowState != WindowState.Minimized;
            if (visible && PreviewColumn.IsVisible) DrawPreview();
            if (++_tick % 30 == 0 && visible) RefreshPage();
            if (_tick % 15 == 0)
            {
                UpdateStatusBar();
                if (HuePageActive) UpdateHueStatus();
                if (_tick % 90 == 0) UpdateGuide();
                UpdateMetricNow();
            }
        };
        _timer.Start();
        UpdateStatusBar();
        InitGuide();
        ShowSelectedPage();

        PreviewKeyDown += Window_PreviewKeyDown;
        Closing += MainWindow_Closing;
    }

    // ---------- window lifetime ----------

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (IsDirty && !_app.IsExiting)
        {
            var r = MessageBox.Show(this, $"Save your changes to \"{_app.Settings.ActiveProfile}\"?", "Control Center",
                MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (r == MessageBoxResult.Cancel) { e.Cancel = true; return; }
            if (r == MessageBoxResult.Yes) SaveCurrentProfile(_app.Settings.ActiveProfile);
            else
            {
                _app.SetDraft(_app.Settings.ActiveProfile, null);
                _app.LoadProfile(_app.Settings.ActiveProfile);
            }
        }
        CancelFinder();
        _timer.Stop();
        _app.Engine.Connected -= Engine_Connected;
        // Closing the window keeps Control Center running in the tray.
    }

    private void Engine_Connected(object? sender, IReadOnlyList<RgbDevice> devices) =>
        Dispatcher.BeginInvoke(() =>
        {
            RefreshDevices();
            UpdateStatusBar();
        });

    public void OnPausedChanged()
    {
        UpdateStatusBar();
        RefreshPage();
    }

    public void OnBrightnessChangedElsewhere()
    {
        _loading = true;
        BrightnessSlider.Value = _app.Engine.Brightness;
        _loading = false;
        BrightnessText.Text = $"{_app.Engine.Brightness * 100:0}%";
    }

    // ---------- navigation ----------

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized) return;
        // A tab in Lighting also opens Lighting: buttons elsewhere just pick the tab they mean.
        if (sender is RadioButton { GroupName: "LightingTab" } && NavLighting.IsChecked != true) { NavLighting.IsChecked = true; return; }
        ShowSelectedPage();
    }

    private Pages.OverviewPage? _overview;
    private Pages.CoolingPage? _cooling;
    private Pages.HistoryPage? _history;
    private Pages.HealthPage? _health;

    private void ShowSelectedPage()
    {
        PageHost.Content = NavOverview.IsChecked == true ? _overview ??= new Pages.OverviewPage()
            : NavCooling.IsChecked == true ? _cooling ??= new Pages.CoolingPage()
            : NavHistory.IsChecked == true ? _history ??= new Pages.HistoryPage()
            : NavHealth.IsChecked == true ? _health ??= new Pages.HealthPage()
            : null;
        bool lighting = NavLighting.IsChecked == true;
        EditorHost.Visibility = Show(PageHost.Content is null);
        EditorTitle.Text = lighting ? "Lighting" : NavAuto.IsChecked == true ? "Automation" : NavSettings.IsChecked == true ? "Settings" : "Get started";
        LightingTabs.Visibility = LightingControls.Visibility = Show(lighting);
        // The preview belongs to Lighting; the other pages use the whole width.
        PreviewColumn.Visibility = Show(lighting);
        EditorColumn.Width = lighting ? new GridLength(462) : new GridLength(1000, GridUnitType.Star);

        StartPage.Visibility = Show(NavStart.IsChecked == true);
        EffectsPage.Visibility = Show(lighting && NavEffects.IsChecked == true);
        CasePage.Visibility = Show(CasePageActive);
        AutoPage.Visibility = Show(NavAuto.IsChecked == true);
        SettingsPage.Visibility = Show(NavSettings.IsChecked == true);
        HuePage.Visibility = Show(HuePageActive);
        RefreshPage();
        if (!CasePageActive && _editingPlaces) StopEditingPlaces();
        if (HuePageActive) OnHuePageShown();
        UpdatePreviewTitle();
        ApplySelectionVisual();
    }

    private bool CasePageActive => NavLighting.IsChecked == true && NavCase.IsChecked == true;
    private bool HuePageActive => NavLighting.IsChecked == true && NavHue.IsChecked == true;
    private bool EffectsPageActive => NavLighting.IsChecked == true && NavEffects.IsChecked == true;

    /// <summary>Brings the open page up to date. Called once a second and when something happened.</summary>
    public void RefreshPage()
    {
        switch (PageHost.Content)
        {
            case Pages.OverviewPage p: p.Refresh(); break;
            case Pages.CoolingPage p: p.Refresh(); break;
            case Pages.HistoryPage p: p.Refresh(); break;
            case Pages.HealthPage p: p.Refresh(); break;
        }
        if (NavSettings.IsChecked == true) UpdateSensorText();
    }

    public void Open(AppPage page) => (page switch
    {
        AppPage.Lighting => NavLighting,
        AppPage.Cooling => NavCooling,
        AppPage.History => NavHistory,
        AppPage.Health => NavHealth,
        AppPage.Automation => NavAuto,
        AppPage.Settings => NavSettings,
        _ => NavOverview,
    }).IsChecked = true;

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;

        if (mods == ModifierKeys.Alt && key is >= Key.D1 and <= Key.D7)
        {
            Open((AppPage)(key - Key.D1));
            e.Handled = true;
        }
        else if (mods == ModifierKeys.Control && key == Key.S && EffectsPageActive)
        {
            SaveCurrentProfile(_app.Settings.ActiveProfile);
            e.Handled = true;
        }
        else if (mods == ModifierKeys.Control && key == Key.Z && Keyboard.FocusedElement is not TextBox)
        {
            if (_finder != null) FinderUndo();
            else if (_editingPlaces) PlacesUndo();
            else if (CasePageActive || HuePageActive) MapUndo();
            else if (EffectsPageActive) UndoEffect();
            e.Handled = true;
        }
        else if (key == Key.Escape && _finder != null)
        {
            CancelFinder();
            e.Handled = true;
        }
        else if (key == Key.Escape && _editingPlaces && Keyboard.FocusedElement is not TextBox)
        {
            StopEditingPlaces();
            e.Handled = true;
        }
    }

    // ---------- status bar ----------

    private void UpdateStatusBar()
    {
        var engine = _app.Engine;
        bool connected = engine.IsConnected;
        StatusText.Text = _finder != null ? "Finding fans" : engine.Paused ? "Lights paused" : connected ? "Lights connected" : engine.Status.StartsWith("Connecting", StringComparison.Ordinal) ? "Connecting" : "No OpenRGB";
        StatusText.ToolTip = connected ? $"Connected to OpenRGB, {engine.Devices.Count} devices" : engine.Status;
        StatusDot.Fill = (Brush)FindResource(connected ? (engine.Paused ? "Warn" : "Good") : engine.Status.StartsWith("Connecting", StringComparison.Ordinal) ? "Warn" : "Bad");
        FixButton.Visibility = Show(!connected);
        FixButton.Content = File.Exists(_app.Settings.OpenRgbPath) ? "Start OpenRGB" : "Find OpenRGB…";
        Step1Button.Content = FixButton.Content;
        Step1Button.Visibility = Show(!connected);
        PauseToggle.IsChecked = engine.Paused;
        FocusToggle.IsChecked = _app.FocusMode;

        var parts = new List<string>();
        if (_finder != null) parts.Add("Finding fans: one fan is lit white");
        else if (_app.FocusMode) parts.Add("Focus mode: calm white, effects off");
        else if (_app.AutoProfile != null) parts.Add($"Profile: {_app.AutoProfile} (automatic, its program is in front)");
        else parts.Add($"Profile: {_app.Settings.ActiveProfile}");
        if (engine.Paused) parts.Add("paused, other software has control");
        else if (engine.BrightnessFactor <= 0) parts.Add("off while the PC is locked");
        else if (_app.Idle) parts.Add($"dimmed to {engine.BrightnessFactor * 100:0}% while you're away");
        else if (engine.BrightnessFactor < 1) parts.Add($"night dimming to {engine.BrightnessFactor * 100:0}%");
        StatusDot.ToolTip = string.Join(", ", parts);
        ModeText.Text = string.Join(", ", parts);
    }

    private void Fix_Click(object sender, RoutedEventArgs e)
    {
        if (!File.Exists(_app.Settings.OpenRgbPath))
        {
            NavSettings.IsChecked = true;
            BrowseOpenRgb_Click(sender, e);
            return;
        }
        try
        {
            Startup.StartOpenRgb(_app.Settings.OpenRgbPath);
            StatusText.Text = "Starting OpenRGB…";
        }
        catch (System.ComponentModel.Win32Exception)
        {
            MessageBox.Show(this, "The administrator prompt was cancelled, so OpenRGB was not started.", "Control Center");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Control Center");
        }
    }

    private void Brightness_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || !IsInitialized) return;
        _app.Engine.Brightness = Math.Round(BrightnessSlider.Value, 2);
        BrightnessText.Text = $"{BrightnessSlider.Value * 100:0}%";
        _app.SaveSettings();
    }

    private void PauseToggle_Click(object sender, RoutedEventArgs e) => _app.SetPaused(PauseToggle.IsChecked == true);

    // Focus mode replaces the effect on the lights; unsaved edits stay in the editor and come back when it ends.
    private void FocusToggle_Click(object sender, RoutedEventArgs e) => _app.SetFocusMode(FocusToggle.IsChecked == true);

    public void OnFocusModeChanged()
    {
        UpdateStatusBar();
        RefreshPage();
    }

    // ---------- shared helpers ----------

    private void Help_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { ToolTip: string text })
            MessageBox.Show(this, text, "Control Center help", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private static Visibility Show(bool b) => b ? Visibility.Visible : Visibility.Collapsed;

    private static SolidColorBrush BrushOf(Rgb c) => new(Color.FromRgb(c.R, c.G, c.B));

    /// <summary>Windows colour picker. Returns null when cancelled.</summary>
    private static Rgb? PickColor(Rgb initial)
    {
        using var dlg = new System.Windows.Forms.ColorDialog
        {
            FullOpen = true,
            Color = System.Drawing.Color.FromArgb(initial.R, initial.G, initial.B),
        };
        return dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK ? new Rgb(dlg.Color.R, dlg.Color.G, dlg.Color.B) : null;
    }
}
