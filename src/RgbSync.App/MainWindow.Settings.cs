using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using RgbSync.Core.Model;
using RgbSync.Core.Storage;

namespace RgbSync.App;

public partial class MainWindow
{
    private readonly ObservableCollection<AutoProfileRule> _autoRules = new();

    private void InitSettings()
    {
        AutoGrid.ItemsSource = _autoRules;
        _autoRules.CollectionChanged += (_, _) =>
        {
            if (!_loading) Dispatcher.BeginInvoke(SaveAutoRules, DispatcherPriority.Background);
        };
        FpsBox.ItemsSource = new[] { 15, 20, 30, 45, 60 };
        TransitionSlider.Describe = v => v <= 0 ? "(instant)" : "";
        TransitionSlider.ValueChanged += (_, _) =>
        {
            _app.ApplyTransition(Math.Round(TransitionSlider.Value, 2));
            _app.SaveSettings();
        };
        IdleMinutesSlider.ValueChanged += (_, _) =>
        {
            _app.Settings.IdleMinutes = (int)Math.Round(IdleMinutesSlider.Value);
            _app.SaveSettings();
        };
        IdleLevelSlider.ValueChanged += (_, _) =>
        {
            _app.Settings.IdleBrightness = Math.Round(IdleLevelSlider.Value, 2);
            _app.UpdateBrightnessFactor();
            _app.SaveSettings();
        };
        NightLevelSlider.ValueChanged += (_, _) =>
        {
            _app.Settings.NightBrightness = Math.Round(NightLevelSlider.Value, 2);
            _app.UpdateBrightnessFactor();
            _app.SaveSettings();
        };

        _loading = true;
        OverlayBox.IsChecked = _app.Settings.OverlayEnabled;
        LockBox.ItemsSource = new[] { "Turn the lights off", "Keep them on, dim when I'm away", "Keep them on at full brightness" }; // LockedLights
        OverlayCornerBox.ItemsSource = new[] { "Top right", "Top left", "Bottom right", "Bottom left" };
        OverlayCornerBox.SelectedIndex = (int)_app.Settings.OverlayCorner;
        BrightnessSlider.Value = _app.Engine.Brightness;
        BrightnessText.Text = $"{_app.Engine.Brightness * 100:0}%";
        AutostartBox.IsChecked = Startup.IsEnabled;
        MinimizedBox.IsChecked = _app.Settings.StartMinimized;
        FpsBox.SelectedItem = _app.Engine.Fps;
        OpenRgbPathBox.Text = _app.Settings.OpenRgbPath;
        TransitionSlider.Value = _app.Settings.TransitionSeconds;
        NightBox.IsChecked = _app.Settings.NightEnabled;
        NightStartBox.Text = _app.Settings.NightStart;
        NightEndBox.Text = _app.Settings.NightEnd;
        NightLevelSlider.Value = _app.Settings.NightBrightness;
        LockBox.SelectedIndex = (int)_app.Settings.WhenLocked;
        IdleBox.IsChecked = _app.Settings.IdleEnabled;
        IdleMinutesSlider.Value = _app.Settings.IdleMinutes;
        IdleLevelSlider.Value = _app.Settings.IdleBrightness;
        AutoOpenRgbBox.IsChecked = _app.Settings.AutoStartOpenRgb;
        ShowFocusColor();
        _autoRules.Clear();
        foreach (var r in _app.Settings.AutoProfiles)
            _autoRules.Add(new AutoProfileRule { Program = r.Program, Profile = r.Profile, Enabled = r.Enabled });
        AlertsBox.IsChecked = _app.Settings.AlertsEnabled;
        HotkeysBox.IsChecked = _app.Settings.HotkeysEnabled;
        HotkeyStatusText.Text = _app.HotkeyStatus;
        ShowFallback();
        _loading = false;
    }

    // ---------- readings ----------

    private void Overlay_Changed(object sender, RoutedEventArgs e) => _app.SetOverlay(OverlayBox.IsChecked == true);

    private void OverlayCorner_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || OverlayCornerBox.SelectedIndex < 0) return;
        _app.Settings.OverlayCorner = (OverlayCorner)OverlayCornerBox.SelectedIndex;
        _app.SaveSettings();
        _app.ApplyOverlay();
    }

    private void UpdateSensorText()
    {
        OverlayBox.IsChecked = _app.Settings.OverlayEnabled;
        RemoveSensorsButton.IsEnabled = SensorSetup.Installed;
        SensorStateText.Text = _app.Sensors switch
        {
            App.SensorState.Running => $"The sensor helper is running on {_app.SensorFrame?.Board}.",
            App.SensorState.NoDriver => "The sensor helper is running, but the PawnIO driver is missing. Overview has a button for it.",
            App.SensorState.Outdated => "The sensor helper is from another version. Overview has a button to update it.",
            App.SensorState.Starting => "The sensor helper is installed and starting.",
            _ => "The sensor helper isn't installed. Overview has a button for it.",
        };
    }

    private void OpenHistory_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo(_app.Monitor.History.Folder) { UseShellExecute = true });

    private async void RemoveSensors_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Remove the sensor helper? CPU temperature, fan speeds and drive health stop. Your history stays. The PawnIO driver stays too, because OpenRGB uses it.",
                "Control Center", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        try { await SensorSetup.RemoveAsync(); }
        catch (Exception ex)
        {
            Log.Error("Removing the sensor helper", ex);
            MessageBox.Show(this, ex.Message, "Control Center");
        }
        UpdateSensorText();
    }

    // ---------- automation ----------

    private void Lock_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || LockBox.SelectedIndex < 0) return;
        _app.Settings.WhenLocked = (LockedLights)LockBox.SelectedIndex;
        _app.UpdateBrightnessFactor();
        _app.SaveSettings();
        UpdateStatusBar();
    }

    private void Night_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _app.Settings.NightEnabled = NightBox.IsChecked == true;
        if (TimeOnly.TryParse(NightStartBox.Text, CultureInfo.InvariantCulture, out var start))
            _app.Settings.NightStart = start.ToString("HH:mm", CultureInfo.InvariantCulture);
        if (TimeOnly.TryParse(NightEndBox.Text, CultureInfo.InvariantCulture, out var end))
            _app.Settings.NightEnd = end.ToString("HH:mm", CultureInfo.InvariantCulture);
        NightStartBox.Text = _app.Settings.NightStart;
        NightEndBox.Text = _app.Settings.NightEnd;
        _app.UpdateBrightnessFactor();
        _app.SaveSettings();
        UpdateStatusBar();
    }

    private void AutoGrid_CellEditEnding(object? sender, DataGridCellEditEndingEventArgs e) =>
        Dispatcher.BeginInvoke(SaveAutoRules, DispatcherPriority.Background);

    private void AutoGrid_RowEditEnding(object? sender, DataGridRowEditEndingEventArgs e) =>
        Dispatcher.BeginInvoke(SaveAutoRules, DispatcherPriority.Background);

    private void SaveAutoRules()
    {
        _app.Settings.AutoProfiles = _autoRules
            .Where(r => !string.IsNullOrWhiteSpace(r.Program) && !string.IsNullOrWhiteSpace(r.Profile))
            .Select(r => new AutoProfileRule { Program = r.Program.Trim(), Profile = r.Profile, Enabled = r.Enabled })
            .ToList();
        _app.SaveSettings();
        int on = _app.Settings.AutoProfiles.Count(r => r.Enabled);
        AutoSavedText.Text = $"Saved. {on} of {_app.Settings.AutoProfiles.Count} rules are on.";
    }

    private void Idle_Changed(object sender, RoutedEventArgs e)
    {
        _app.Settings.IdleEnabled = IdleBox.IsChecked == true;
        _app.SaveSettings();
    }

    private void ShowFocusColor()
    {
        var c = Rgb.TryParse(_app.Settings.FocusColor, out var fc) ? fc : new Rgb(255, 241, 224);
        FocusChip.Background = BrushOf(c);
        FocusColorText.Text = c.ToHex();
    }

    private void FocusChip_Click(object sender, RoutedEventArgs e)
    {
        var now = Rgb.TryParse(_app.Settings.FocusColor, out var fc) ? fc : Rgb.White;
        if (PickColor(now) is not { } c) return;
        _app.Settings.FocusColor = c.ToHex();
        _app.SaveSettings();
        ShowFocusColor();
        if (_app.FocusMode)
        {
            _app.SetFocusMode(false);
            _app.SetFocusMode(true);
        }
    }

    private void AutoOpenRgb_Click(object sender, RoutedEventArgs e)
    {
        _app.Settings.AutoStartOpenRgb = AutoOpenRgbBox.IsChecked == true;
        _app.SaveSettings();
    }

    private void AlertsBox_Click(object sender, RoutedEventArgs e)
    {
        _app.Settings.AlertsEnabled = AlertsBox.IsChecked == true;
        _app.SaveSettings();
    }

    private void BlenderAddon_Click(object sender, RoutedEventArgs e)
    {
        var path = _app.ExportBlenderAddon();
        Process.Start(new ProcessStartInfo(Explorer, $"/select,\"{path}\"") { UseShellExecute = true });
    }

    private void TestAlert_Click(object sender, RoutedEventArgs e)
    {
        var failed = (sender as FrameworkElement)?.Tag as string == "failed";
        _app.Engine.Flash(failed ? new Rgb(255, 30, 0) : new Rgb(0, 255, 90), 3);
    }

    private void HotkeysBox_Click(object sender, RoutedEventArgs e)
    {
        _app.Settings.HotkeysEnabled = HotkeysBox.IsChecked == true;
        _app.ApplyHotkeys();
        HotkeyStatusText.Text = _app.HotkeyStatus;
        _app.SaveSettings();
    }

    // ---------- settings ----------

    private void AutostartBox_Click(object sender, RoutedEventArgs e) => Startup.SetEnabled(AutostartBox.IsChecked == true);

    private void MinimizedBox_Click(object sender, RoutedEventArgs e)
    {
        _app.Settings.StartMinimized = MinimizedBox.IsChecked == true;
        _app.SaveSettings();
    }

    private void FpsBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || FpsBox.SelectedItem is not int fps) return;
        _app.Engine.Fps = fps;
        _app.SaveSettings();
    }

    private void ShowFallback()
    {
        FallbackChip.Background = BrushOf(_app.Engine.FallbackColor);
        FallbackText.Text = _app.Engine.FallbackColor.ToHex();
    }

    private void FallbackChip_Click(object sender, RoutedEventArgs e)
    {
        if (PickColor(_app.Engine.FallbackColor) is not { } c) return;
        _app.Engine.FallbackColor = c;
        _app.SaveSettings();
        ShowFallback();
    }

    private void OpenRgbPathBox_LostFocus(object sender, RoutedEventArgs e)
    {
        _app.Settings.OpenRgbPath = OpenRgbPathBox.Text.Trim().Trim('"');
        _app.SaveSettings();
        UpdateStatusBar();
    }

    private void BrowseOpenRgb_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "OpenRGB|OpenRGB.exe|Programs|*.exe", Title = "Find OpenRGB.exe" };
        if (dlg.ShowDialog(this) != true) return;
        OpenRgbPathBox.Text = dlg.FileName;
        _app.Settings.OpenRgbPath = dlg.FileName;
        _app.SaveSettings();
        UpdateStatusBar();
    }

    private async void CreateOpenRgbTask_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var exe = _app.Settings.OpenRgbPath;
            if (System.IO.File.Exists(exe) && Startup.AnyoneCanChange(exe) && MessageBox.Show(this,
                    $"OpenRGB is in {System.IO.Path.GetDirectoryName(exe)}, where any program can change it without asking. It will run with administrator rights, so a harmful program could use it to get those rights too.\n\n"
                    + "Safer: choose Cancel, move the OpenRGB folder to C:\\Program Files, pick OpenRGB.exe there with Browse, and try again.\n\nContinue with it where it is now?",
                    "Control Center", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
            bool ok = await Startup.SetUpOpenRgbAsync(exe, _app.Settings.OpenRgbPort);
            MessageBox.Show(this, ok
                    ? "Done. Windows will start OpenRGB at sign-in, and a firewall rule keeps other devices on the network away from OpenRGB."
                    : "The administrator prompt was cancelled, so nothing was changed.",
                "Control Center");
        }
        catch (Exception ex)
        {
            Log.Error("OpenRGB setup", ex);
            MessageBox.Show(this, ex.Message, "Control Center");
        }
        UpdateGuide(checkWindows: true);
    }

    private static string Explorer => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

    private void OpenFolder_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo(Explorer, $"\"{_app.Store.Folder}\"") { UseShellExecute = true });
}
