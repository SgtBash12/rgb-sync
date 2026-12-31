using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace RgbSync.App;

/// <summary>
/// The small panel that opens with one click on the tray icon: brightness, favourites, focus and pause,
/// without the full window. It closes when you click anywhere else.
/// </summary>
public sealed class TrayPanel : Window
{
    private readonly App _app;
    private readonly Slider _brightness;
    private readonly TextBlock _brightnessText;
    private readonly WrapPanel _favorites;
    private readonly ToggleButton _focus;
    private readonly ToggleButton _pause;
    private readonly TextBlock _status;
    private readonly TextBlock _cpu, _gpu, _power;
    private readonly CheckBox _overlay;
    private bool _refreshing;

    public TrayPanel(App app)
    {
        _app = app;
        Title = "Control Center";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Width = 320;
        SizeToContent = SizeToContent.Height;
        Background = (Brush)FindResource("Panel");
        BorderBrush = (Brush)FindResource("Border");
        BorderThickness = new Thickness(1);
        Foreground = (Brush)FindResource("Fg");
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 14;

        var root = new StackPanel { Margin = new Thickness(14) };

        var header = new DockPanel();
        var open = new Button { Content = "Open Control Center", MinWidth = 0, Margin = new Thickness(0) };
        open.Click += (_, _) => { Close(); _app.ShowWindow(); };
        DockPanel.SetDock(open, Dock.Right);
        header.Children.Add(open);
        header.Children.Add(new TextBlock { Text = "Control Center", FontWeight = FontWeights.SemiBold, FontSize = 16, VerticalAlignment = VerticalAlignment.Center });
        root.Children.Add(header);

        _status = new TextBlock { Foreground = (Brush)FindResource("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        root.Children.Add(_status);

        var tiles = new UniformGrid { Rows = 1, Margin = new Thickness(-4, 10, -4, 0) };
        TextBlock Tile(string name)
        {
            var value = Ui.Text("–", 16, bold: true);
            tiles.Children.Add(new Border
            {
                Background = Ui.Brush("Control"), CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 6, 6, 7), Margin = new Thickness(4, 0, 4, 0),
                Child = Ui.Stack(Ui.Text(name, 12, "Muted"), value),
            });
            return value;
        }
        _cpu = Tile("CPU");
        _gpu = Tile("Graphics");
        _power = Tile("Power");
        root.Children.Add(tiles);

        root.Children.Add(new TextBlock { Text = "Brightness", Style = (Style)FindResource("Label") });
        var bright = new DockPanel();
        _brightnessText = new TextBlock { Width = 44, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(_brightnessText, Dock.Right);
        bright.Children.Add(_brightnessText);
        _brightness = new Slider { Minimum = 0, Maximum = 1, SmallChange = 0.05, LargeChange = 0.1, VerticalAlignment = VerticalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetName(_brightness, "Brightness");
        _brightness.ValueChanged += (_, e) =>
        {
            _brightnessText.Text = $"{e.NewValue * 100:0}%";
            if (_refreshing) return;
            _app.Engine.Brightness = Math.Round(e.NewValue, 2);
        };
        // Save once the slider is let go, not on every step.
        _brightness.PreviewMouseUp += (_, _) => _app.SetBrightness(_brightness.Value);
        _brightness.KeyUp += (_, _) => _app.SetBrightness(_brightness.Value);
        bright.Children.Add(_brightness);
        root.Children.Add(bright);

        root.Children.Add(new TextBlock { Text = "Favourites", Style = (Style)FindResource("Label") });
        _favorites = new WrapPanel();
        root.Children.Add(_favorites);

        _overlay = Ui.Switch("Show readings on the desktop", false, on => _app.SetOverlay(on));
        root.Children.Add(Ui.Split(Ui.Text("Show readings on the desktop", 14), _overlay).Margin(0, 12));

        var toggles = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        _focus = new ToggleButton { Content = "Focus", Style = (Style)FindResource("BaseButton"), ToolTip = "Calm, still white everywhere (Ctrl+Alt+F)" };
        _focus.Click += (_, _) => _app.ToggleFocusMode();
        _pause = new ToggleButton { Content = "Pause", Style = (Style)FindResource("BaseButton"), ToolTip = "Stop sending colours so other software can control the lights (Ctrl+Alt+P)" };
        _pause.Click += (_, _) => _app.SetPaused(!_app.Engine.Paused);
        toggles.Children.Add(_focus);
        toggles.Children.Add(_pause);
        root.Children.Add(toggles);

        Content = root;
        Deactivated += (_, _) => { if (IsVisible) Close(); };
        KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) Close(); };
        Refresh();
    }

    /// <summary>Shows the panel above the tray, in the bottom-right corner of the work area.</summary>
    public void ShowNearTray()
    {
        var area = SystemParameters.WorkArea;
        Show();
        UpdateLayout();
        Left = area.Right - ActualWidth - 12;
        Top = area.Bottom - ActualHeight - 12;
        Activate();
        _brightness.Focus();
    }

    public void UpdateReadings(Core.Monitoring.Readings? r)
    {
        _cpu.Text = r?.CpuTemp is { } c ? $"{c:0} °C" : r?.CpuLoad is { } l ? $"{l:0}%" : "–";
        _gpu.Text = Ui.Or(r?.GpuTemp, "0", " °C");
        _power.Text = Ui.Or(r?.TotalPower, "0", " W");
    }

    public void Refresh()
    {
        UpdateReadings(_app.Monitor.Now);
        _overlay.IsChecked = _app.Settings.OverlayEnabled;
        _refreshing = true;
        _brightness.Value = _app.Engine.Brightness;
        _brightnessText.Text = $"{_app.Engine.Brightness * 100:0}%";
        _refreshing = false;

        _focus.IsChecked = _app.FocusMode;
        _pause.IsChecked = _app.Engine.Paused;
        _status.Text = _app.Engine.Paused ? "Paused" : _app.FocusMode ? "Focus mode" : _app.Settings.ActiveProfile;

        _favorites.Children.Clear();
        var favorites = _app.FavoriteProfiles();
        if (favorites.Count == 0)
        {
            _favorites.Children.Add(new TextBlock
            {
                Text = "Pin profiles with the ☆ next to the profile list in Control Center, and they show up here.",
                Foreground = (Brush)FindResource("Muted"),
                TextWrapping = TextWrapping.Wrap,
                Width = 280,
            });
            return;
        }
        foreach (var name in favorites)
        {
            var b = new Button
            {
                Content = name,
                MinWidth = 0,
                Margin = new Thickness(0, 0, 6, 6),
                FontWeight = name == _app.Settings.ActiveProfile && !_app.FocusMode ? FontWeights.SemiBold : FontWeights.Normal,
                BorderBrush = name == _app.Settings.ActiveProfile && !_app.FocusMode ? (Brush)FindResource("FocusColor") : (Brush)FindResource("Border"),
            };
            b.Click += (_, _) =>
            {
                _app.LoadProfile(name);
                Refresh();
            };
            _favorites.Children.Add(b);
        }
    }
}
