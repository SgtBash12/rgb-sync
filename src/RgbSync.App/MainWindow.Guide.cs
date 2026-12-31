using System;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace RgbSync.App;

/// <summary>First-start guide and the About card.</summary>
public partial class MainWindow
{
    private void InitGuide()
    {
        AboutText.Text = $"Control Center {App.Version}";
        ShortcutButton.Content = Startup.StartMenuShortcutExists ? "Update Start menu shortcut" : "Add to Start menu";
        BackupBox.ItemsSource = _app.Store.ListBackups().Select(System.IO.Path.GetFileName).ToList();
        BackupBox.SelectedIndex = 0;
        if (!_app.Settings.SetupDone)
        {
            NavStart.Visibility = Visibility.Visible;
            NavStart.IsChecked = true;
        }
        UpdateGuide(checkWindows: true);
        Activated += (_, _) => UpdateGuide(checkWindows: true);
    }

    private bool _openRgbTask, _autostart;

    /// <param name="checkWindows">Also look at the Windows task and shortcut, which starts a program and is slow.</param>
    private void UpdateGuide(bool checkWindows = false)
    {
        if (NavStart.Visibility != Visibility.Visible) return;
        bool connected = _app.Engine.IsConnected;
        Step1Text.Text = connected
            ? $"Connected. OpenRGB sees {_app.Engine.Devices.Count} devices."
            : "Control Center controls the lights through OpenRGB. Start it here, or pick OpenRGB.exe if Control Center can't find it.";
        Tick(Step1Title, connected);
        if (checkWindows) _ = CheckWindows();
        Tick(Step2Title, _openRgbTask);
        Tick(Step3Title, _autostart);
        bool fans = _app.Engine.ReadLayout(l => l.Devices.SelectMany(d => d.Groups).Any(g => g.Shape == Core.Model.GroupShape.Ring));
        Tick(Step4Title, fans);
    }

    private bool _checkingWindows;

    private async System.Threading.Tasks.Task CheckWindows()
    {
        _autostart = Startup.IsEnabled && Startup.StartMenuShortcutExists;
        if (_checkingWindows) return;
        _checkingWindows = true;
        // Asking Windows for the task takes a moment, so the window doesn't wait for it.
        _openRgbTask = await System.Threading.Tasks.Task.Run(() => Startup.OpenRgbTaskExists);
        _checkingWindows = false;
        UpdateGuide();
    }

    private void Tick(System.Windows.Controls.TextBlock title, bool done)
    {
        var text = title.Text.TrimStart('✓', ' ');
        title.Text = done ? "✓ " + text : text;
        title.Foreground = (Brush)FindResource(done ? "Good" : "Fg");
    }

    private void SetupAutostart_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Startup.SetEnabled(true);
            AutostartBox.IsChecked = true;
            Startup.CreateStartMenuShortcut();
        }
        catch (Exception ex)
        {
            Log.Error("Autostart or shortcut setup failed", ex);
            MessageBox.Show(this, ex.Message, "Control Center");
        }
        UpdateGuide(checkWindows: true);
    }

    private void SetupFans_Click(object sender, RoutedEventArgs e)
    {
        NavCase.IsChecked = true;
        StartFinder_Click(sender, e);
    }

    private void SetupEffects_Click(object sender, RoutedEventArgs e) => NavEffects.IsChecked = true;

    private void SetupDone_Click(object sender, RoutedEventArgs e)
    {
        _app.SetupFinished();
        NavOverview.IsChecked = true;
        NavStart.Visibility = Visibility.Collapsed;
    }

    private void ShowGuide_Click(object sender, RoutedEventArgs e)
    {
        NavStart.Visibility = Visibility.Visible;
        NavStart.IsChecked = true;
        UpdateGuide();
    }

    // ---------- About ----------

    private void ReleaseNotes_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("https://github.com/SgtBash12/rgb-sync/releases") { UseShellExecute = true });

    private void CopyDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(Diagnostics.Build(_app));
            AboutStatus.Text = "Diagnostics copied. Paste them into a chat with Ctrl+V.";
        }
        catch (Exception ex)
        {
            AboutStatus.Text = "Couldn't use the clipboard: " + ex.Message;
        }
    }

    private void OpenLog_Click(object sender, RoutedEventArgs e)
    {
        if (!System.IO.File.Exists(Log.FilePath)) Log.Info("Log opened");
        Process.Start(new ProcessStartInfo(System.IO.Path.Combine(Environment.SystemDirectory, "notepad.exe"), $"\"{Log.FilePath}\"") { UseShellExecute = true });
    }

    private void Shortcut_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Startup.CreateStartMenuShortcut();
            ShortcutButton.Content = "Update Start menu shortcut";
            AboutStatus.Text = "Control Center is in the Start menu. Type Control Center to find it.";
        }
        catch (Exception ex)
        {
            Log.Error("Start menu shortcut failed", ex);
            AboutStatus.Text = "Couldn't add the shortcut: " + ex.Message;
        }
    }

    private void RestoreBackup_Click(object sender, RoutedEventArgs e)
    {
        if (BackupBox.SelectedItem is not string name)
        {
            MessageBox.Show(this, "There are no backups yet. One is made the first time a new version starts.", "Control Center");
            return;
        }
        if (MessageBox.Show(this,
                $"Replace your current settings and profiles with the backup \"{name}\"?\n\nControl Center restarts afterwards. Your current settings are backed up first.",
                "Control Center", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        try
        {
            _app.SaveNow();
            var folder = _app.Store.ListBackups().First(b => System.IO.Path.GetFileName(b) == name);
            _app.Store.Backup(App.Version + " before restore", keep: int.MaxValue);
            _app.RestoreBackup(folder);
        }
        catch (Exception ex)
        {
            Log.Error("Restore failed", ex);
            MessageBox.Show(this, "The backup couldn't be restored: " + ex.Message, "Control Center");
        }
    }
}
