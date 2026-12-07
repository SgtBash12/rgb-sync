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
        TransitionSlider.Describe = v => v <= 0 ? "instant" : $"{v * 1000:0} ms";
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
        LockBox.IsChecked = _app.Settings.OffWhenLocked;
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

    // ---------- automation ----------

    private void Night_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _app.Settings.NightEnabled = NightBox.IsChecked == true;
        _app.Settings.OffWhenLocked = LockBox.IsChecked == true;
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
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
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

    private void CreateOpenRgbTask_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            bool ok = Startup.CreateOpenRgbTask(_app.Settings.OpenRgbPath, _app.Settings.OpenRgbPort);
            MessageBox.Show(this, ok
                    ? $"Done. Windows will start OpenRGB at sign-in (task \"{Startup.OpenRgbTaskName}\"), and the firewall rule \"{Startup.FirewallRuleName}\" keeps other devices on the network away from OpenRGB."
                    : "Windows did not finish the setup. Did you accept the administrator prompt?",
                "RgbSync");
        }
        catch (System.ComponentModel.Win32Exception)
        {
            MessageBox.Show(this, "The administrator prompt was cancelled, so nothing was changed.", "RgbSync");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "RgbSync");
        }
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_app.Store.Folder}\"") { UseShellExecute = true });
}
