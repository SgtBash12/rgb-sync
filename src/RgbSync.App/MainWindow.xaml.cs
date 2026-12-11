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
        VersionText.Text = $"RgbSync {typeof(App).Assembly.GetName().Version?.ToString(3)}";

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
            DrawPreview();
            if (++_tick % 15 == 0)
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

        PreviewKeyDown += Window_PreviewKeyDown;
        Closing += MainWindow_Closing;
    }

    // ---------- window lifetime ----------

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (IsDirty && !_app.IsExiting)
        {
            var r = MessageBox.Show(this, $"Save your changes to \"{_app.Settings.ActiveProfile}\"?", "RgbSync",
                MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (r == MessageBoxResult.Cancel) { e.Cancel = true; return; }
            if (r == MessageBoxResult.Yes) SaveCurrentProfile(_app.Settings.ActiveProfile);
            else _app.LoadProfile(_app.Settings.ActiveProfile);
        }
        CancelFinder();
        _timer.Stop();
        _app.Engine.Connected -= Engine_Connected;
        // Closing the window keeps RgbSync running in the tray.
    }

    private void Engine_Connected(object? sender, IReadOnlyList<RgbDevice> devices) =>
        Dispatcher.BeginInvoke(() =>
        {
            RefreshDevices();
            UpdateStatusBar();
        });

    public void OnPausedChanged() => UpdateStatusBar();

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
        StartPage.Visibility = Show(NavStart.IsChecked == true);
        EffectsPage.Visibility = Show(NavEffects.IsChecked == true);
        CasePage.Visibility = Show(NavCase.IsChecked == true);
        AutoPage.Visibility = Show(NavAuto.IsChecked == true);
        SettingsPage.Visibility = Show(NavSettings.IsChecked == true);
        HuePage.Visibility = Show(HuePageActive);
        if (!CasePageActive && _editingPlaces) StopEditingPlaces();
        if (HuePageActive) OnHuePageShown();
        UpdatePreviewTitle();
        ApplySelectionVisual();
    }

    private bool CasePageActive => NavCase.IsChecked == true;
    private bool HuePageActive => NavHue.IsChecked == true;

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;

        if (mods == ModifierKeys.Alt && key is Key.D1 or Key.D2 or Key.D3 or Key.D4 or Key.D5)
        {
            (key switch { Key.D1 => NavEffects, Key.D2 => NavCase, Key.D3 => NavAuto, Key.D4 => NavHue, _ => NavSettings }).IsChecked = true;
            e.Handled = true;
        }
        else if (mods == ModifierKeys.Control && key == Key.S && NavEffects.IsChecked == true)
        {
            SaveCurrentProfile(_app.Settings.ActiveProfile);
            e.Handled = true;
        }
        else if (mods == ModifierKeys.Control && key == Key.Z && Keyboard.FocusedElement is not TextBox)
        {
            if (_finder != null) FinderUndo();
            else if (_editingPlaces) PlacesUndo();
            else if (CasePageActive || HuePageActive) MapUndo();
            else if (NavEffects.IsChecked == true) UndoEffect();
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
        StatusText.Text = connected ? $"Connected to OpenRGB · {engine.Devices.Count} devices" : engine.Status;
        StatusDot.Fill = (Brush)FindResource(connected ? "Good" : engine.Status.StartsWith("Connecting", StringComparison.Ordinal) ? "Warn" : "Bad");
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
        ModeText.Text = string.Join(" · ", parts);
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
            StatusText.Text = "Starting OpenRGB… RgbSync connects by itself in a few seconds.";
        }
        catch (System.ComponentModel.Win32Exception)
        {
            MessageBox.Show(this, "The administrator prompt was cancelled, so OpenRGB was not started.", "RgbSync");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "RgbSync");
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
        if (!_app.FocusMode && IsDirty) _app.Engine.SetEffect(_current);
    }

    // ---------- shared helpers ----------

    private void Help_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { ToolTip: string text })
            MessageBox.Show(this, text, "RgbSync help", MessageBoxButton.OK, MessageBoxImage.Information);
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
