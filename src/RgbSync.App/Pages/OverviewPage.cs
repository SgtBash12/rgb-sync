using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using RgbSync.App.Controls;
using RgbSync.Core.Effects;
using RgbSync.Core.Monitoring;

namespace RgbSync.App.Pages;

/// <summary>The PC at a glance: the picture with its readings, the lighting bar and what is going on right now.</summary>
public sealed class OverviewPage : Grid
{
    // Still images with the same camera, one for each of these effects and one for everything else. Places are in their own pixels.
    private const double PicW = 1800, PicH = 1515, PcCenter = 975, PcWidth = 1300;

    /// <summary>Names a fan header can have to show up in the picture, and where.</summary>
    private static readonly (string Name, Point At)[] FanPlaces =
    {
        ("Radiator fans", new Point(854, 347)), ("Front fans", new Point(1408, 758)), ("Shroud fans", new Point(628, 1094)), ("Rear fan", new Point(500, 664)),
        ("Pump and radiator", new Point(854, 347)), ("Pump", new Point(1020, 690)), ("Cooler", new Point(854, 347)),
    };

    private sealed class Chip
    {
        public required Border Box;
        public required TextBlock Name, Value;
        public Point At;
    }

    private readonly App _app = App.Current;
    private readonly Canvas _picture = new() { ClipToBounds = true };
    private readonly Grid _image;
    private readonly (EffectType Effect, string File, Image Image)[] _pictures =
    {
        (EffectType.Rainbow, "pc-rainbow.jpg", Picture()), (EffectType.RainbowFans, "pc-rainbow-fans.jpg", Picture()),
        (EffectType.Christmas, "pc-christmas.jpg", Picture()), (EffectType.Fireworks, "pc-fireworks.jpg", Picture()),
        (EffectType.Static, "pc-solid.jpg", Picture()), (EffectType.Gradient, "pc-gradient.jpg", Picture()),
        (EffectType.Wave, "pc-wave.jpg", Picture()), (EffectType.Breathing, "pc-breathing.jpg", Picture()),
        (EffectType.ColorCycle, "pc-colour-cycle.jpg", Picture()), (EffectType.Spin, "pc-spinning-fans.jpg", Picture()),
        (EffectType.Keyframes, "pc-custom-pattern.jpg", Picture()), (EffectType.Screen, "pc-screen-sync.jpg", Picture()),
        (EffectType.Monitor, "pc-temperature.jpg", Picture()),
        (EffectType.Gold, "pc-gold.jpg", Picture()),
    };
    private EffectType? _shown;
    private readonly Chip _cpu, _gpu;
    private readonly List<Chip> _fanChips = new();
    private readonly ContentControl _statusMark = new() { Focusable = false };
    private readonly TextBlock _status = Ui.Text("", 15, bold: true), _statusDetail = Ui.Note("");
    private readonly WrapPanel _profiles = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Slider _brightness = new() { Minimum = 0, Maximum = 1, Width = 100, SmallChange = 0.05, LargeChange = 0.1, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _brightnessText = Ui.Text();
    private readonly ToggleButton _focus = new() { Content = "Focus", MinWidth = 0, ToolTip = "Calm, still white everywhere (Ctrl+Alt+F)" };
    private readonly ToggleButton _pause = new() { Content = "Pause", MinWidth = 0, Margin = new Thickness(0), ToolTip = "Stop sending colours so other software can control the lights (Ctrl+Alt+P)" };
    private readonly SensorCard _setup = new() { Margin = new Thickness(0, 0, 0, 16) };
    private readonly (TextBlock Value, TextBlock Unit, Sparkline Line) _cpuNow, _gpuNow, _powerNow;
    private readonly StackPanel _fans = new(), _drives = new();
    private readonly FrameworkElement _fansHead, _drivesHead;
    private readonly ContentControl _checkMark = new() { Focusable = false };
    private readonly TextBlock _check = Ui.Text("", color: "Muted");
    private bool _refreshing;
    private string _profilesShown = "";
    private string? _fansShown, _drivesShown;
    private readonly List<(ProgressBar Bar, TextBlock Rpm, Chip? Chip)> _fanRows = new();

    public OverviewPage()
    {
        ColumnDefinitions.Add(new ColumnDefinition());
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });

        // ---------- picture ----------
        var normal = Picture();
        normal.Source = Load("pc.jpg");
        _image = new Grid
        {
            Children = { normal },
            OpacityMask = new LinearGradientBrush(new GradientStopCollection
            {
                new(Colors.Transparent, 0), new(Colors.Black, 0.1), new(Colors.Black, 0.92), new(Colors.Transparent, 1),
            }, new Point(0, 0.5), new Point(1, 0.5)),
        };
        foreach (var p in _pictures) { p.Image.Opacity = 0; _image.Children.Add(p.Image); }
        System.Windows.Automation.AutomationProperties.SetName(normal, "Picture of your PC");
        _picture.Children.Add(_image);
        _cpu = AddChip("CPU", new Point(740, 672), 20); // below the pump, so the pump stays visible
        _gpu = AddChip("Graphics card", new Point(1092, 1024), 20);
        _picture.SizeChanged += (_, _) => Arrange();
        var left = new Grid { Background = new SolidColorBrush(Color.FromRgb(0x1A, 0x1B, 0x1E)) };
        left.Children.Add(_picture);

        var status = Glass(Ui.Stack(Ui.Row(_statusMark, _status.Margin(10)), _statusDetail.Margin(0, 3)));
        status.HorizontalAlignment = HorizontalAlignment.Left;
        status.VerticalAlignment = VerticalAlignment.Top;
        status.MaxWidth = 420;
        left.Children.Add(status.Margin(20, 18, 20));

        // ---------- lighting bar ----------
        _focus.Style = _pause.Style = Ui.Style("BaseButton");
        _focus.Margin = new Thickness(12, 0, 8, 0);
        _focus.Click += (_, _) => _app.ToggleFocusMode();
        _pause.Click += (_, _) => _app.SetPaused(!_app.Engine.Paused);
        System.Windows.Automation.AutomationProperties.SetName(_brightness, "Brightness");
        _brightness.ValueChanged += (_, e) =>
        {
            _brightnessText.Text = $"{e.NewValue * 100:0}%";
            if (!_refreshing) _app.SetBrightness(e.NewValue);
        };
        _brightnessText.Width = 38;
        _brightnessText.TextAlignment = TextAlignment.Right;
        foreach (var b in new[] { _focus, _pause }) b.VerticalAlignment = VerticalAlignment.Center;
        var right = Ui.Row(Ui.Text("Brightness", color: "Muted").Margin(12, 0, 8), _brightness, _brightnessText, _focus, _pause);
        var bar = Glass(Ui.Split(_profiles, right));
        bar.VerticalAlignment = VerticalAlignment.Bottom;
        left.Children.Add(bar.Margin(20, 0, 20, 18));
        Children.Add(left);

        // ---------- right now ----------
        _cpuNow = Now("CPU", "CpuColor");
        _gpuNow = Now("Graphics card", "GpuColor");
        _powerNow = Now("Power, CPU and graphics card", "PowerColor", 60);
        var now = Ui.Stack(_setup, Ui.Text("Right now", 15, bold: true),
            NowRow("CPU", _cpuNow), Ui.Line().Margin(0, 8), NowRow("Graphics card", _gpuNow), Ui.Line().Margin(0, 8), NowRow("CPU and graphics card power", _powerNow));
        _fansHead = Ui.Split(Ui.Text("Fans", 15, bold: true), Ui.Link("Open Cooling", () => _app.ShowPage(AppPage.Cooling))).Margin(0, 24, 0, 6);
        _drivesHead = Ui.Split(Ui.Text("Drives", 15, bold: true), Ui.Link("See health", () => _app.ShowPage(AppPage.Health))).Margin(0, 20, 0, 6);
        foreach (var e in new[] { _fansHead, _fans, _drivesHead, _drives }) now.Children.Add(e);
        var side = new DockPanel { Margin = new Thickness(20, 18, 12, 14) };
        var foot = Ui.Stack(Ui.Line(), Ui.Row(_checkMark, _check.Margin(8)).Margin(0, 12));
        foot.Margin = new Thickness(0, 10, 8, 0);
        DockPanel.SetDock(foot, Dock.Bottom);
        side.Children.Add(foot);
        side.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = now, Padding = new Thickness(0, 0, 8, 0) });
        Children.Add(side.At(column: 1));
        Refresh();
    }

    private static Image Picture()
    {
        var image = new Image { Stretch = Stretch.Fill };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        return image;
    }

    private static BitmapImage Load(string file) => new(new Uri("pack://application:,,,/Assets/" + file));

    /// <summary>The picture follows the lighting: an effect with its own picture shows that one, everything else the normal one.</summary>
    private void ShowPicture()
    {
        EffectType effect = _app.CurrentEffect.Type;
        if (effect == _shown) return;
        _shown = effect;
        // No fade when the page is only just opening.
        var fade = TimeSpan.FromSeconds(IsLoaded ? 0.8 : 0);
        foreach (var p in _pictures)
        {
            bool show = p.Effect == effect;
            if (show) p.Image.Source ??= Load(p.File);
            var change = new DoubleAnimation(show ? 1 : 0, fade);
            // An unpacked picture takes about 10 MB of memory, so only the one in view is kept.
            if (!show) change.Completed += (_, _) => { if (_shown != p.Effect) p.Image.Source = null; };
            p.Image.BeginAnimation(OpacityProperty, change);
        }
    }

    private static Border Glass(UIElement content) => new()
    {
        Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x1B, 0x1C, 0x20)), CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 10, 14, 10), Child = content,
    };

    private static (TextBlock, TextBlock, Sparkline) Now(string name, string color, double range = 10)
    {
        var line = new Sparkline { Color = Ui.Brush(color), Width = 96, Height = 36, MinimumRange = range };
        return (Ui.Text("–", 22, bold: true), Ui.Text("", 14, "Muted"), line);
    }

    private static FrameworkElement NowRow(string name, (TextBlock Value, TextBlock Unit, Sparkline Line) n) =>
        Ui.Stack(Ui.Text(name, color: "Muted"), Ui.Split(Ui.Row(n.Value, n.Unit.Margin(5, 5)), n.Line)).Margin(0, 10);

    private Chip AddChip(string name, Point at, double size = 14)
    {
        var n = Ui.Text(name, 12, "Fg");
        var v = Ui.Text("", size, bold: true);
        n.HorizontalAlignment = v.HorizontalAlignment = HorizontalAlignment.Center;
        var box = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xD8, 0x17, 0x18, 0x1B)), CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 5, 10, 5),
            Child = Ui.Stack(n, v), Visibility = Visibility.Collapsed,
        };
        _picture.Children.Add(box);
        var chip = new Chip { Box = box, Name = n, Value = v, At = at };
        box.SizeChanged += (_, _) => Arrange();
        return chip;
    }

    private void Arrange()
    {
        double w = _picture.ActualWidth, h = _picture.ActualHeight;
        if (w < 10 || h < 10) return;
        double s = Math.Min(h / PicH, w / PcWidth);
        double x0 = w / 2 - PcCenter * s, y0 = (h - PicH * s) / 2;
        _image.Width = PicW * s;
        _image.Height = PicH * s;
        Canvas.SetLeft(_image, x0);
        Canvas.SetTop(_image, y0);
        foreach (var c in _fanChips.Append(_cpu).Append(_gpu))
        {
            Canvas.SetLeft(c.Box, Math.Clamp(x0 + c.At.X * s - c.Box.ActualWidth / 2, 4, Math.Max(4, w - c.Box.ActualWidth - 4)));
            Canvas.SetTop(c.Box, y0 + c.At.Y * s - c.Box.ActualHeight / 2);
        }
    }

    private static void Set(Chip c, string? value)
    {
        c.Value.Text = value ?? "";
        c.Box.Visibility = value is null ? Visibility.Collapsed : Visibility.Visible;
    }

    public void Refresh()
    {
        var hub = _app.Monitor;
        var r = hub.Now;
        _setup.Refresh();
        ShowStatus(hub, r);
        ShowLighting();
        ShowPicture();

        Set(_cpu, r?.CpuTemp is { } c ? $"{c:0} °C" : null);
        Set(_gpu, r?.GpuTemp is { } g ? $"{g:0} °C" : null);
        ShowFans(r);

        var recent = hub.Recent.TakeLast(180).ToList();
        void Show((TextBlock Value, TextBlock Unit, Sparkline Line) n, double? v, string unit, Func<Readings, double?> pick)
        {
            n.Value.Text = v is { } d ? $"{d:0}" : "–";
            n.Unit.Text = v is null ? "" : unit;
            n.Line.Show(recent.Select(pick).ToList());
        }
        // Without the helper there is no CPU temperature; the load is still worth seeing.
        if (r?.CpuTemp is null && r?.CpuLoad != null) Show(_cpuNow, r.CpuLoad, "% load", x => x.CpuLoad);
        else Show(_cpuNow, r?.CpuTemp, "°C", x => x.CpuTemp);
        Show(_gpuNow, r?.GpuTemp, "°C", x => x.GpuTemp);
        Show(_powerNow, r?.TotalPower, "W", x => x.TotalPower);

        var drives = r?.Drives ?? Array.Empty<DriveReading>();
        var drivesKey = string.Join("|", drives);
        if (drivesKey != _drivesShown) _drives.Children.Clear();
        foreach (var d in drivesKey == _drivesShown ? Array.Empty<DriveReading>() : drives)
        {
            var parts = new List<string>();
            if (d.Temperature is { } t) parts.Add($"{t:0} °C");
            if (d.UsedPercent is { } u) parts.Add($"{u:0}% full");
            _drives.Children.Add(Ui.Split(Ui.Text(d.Name), Ui.Text(string.Join(", ", parts)).Margin(8)).Margin(0, 4, 0, 4));
        }
        _drivesShown = drivesKey;
        _drivesHead.Visibility = _drives.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        var (any, clean) = hub.Locked(() => (hub.Cooling.Results.Count > 0, !hub.Cooling.NeedsCleaning));
        _checkMark.Content = any ? Ui.Mark(clean) : null;
        _check.Text = _app.CoolingSummary();
        _check.TextWrapping = TextWrapping.Wrap;
        _check.MaxWidth = 230;
    }

    private void ShowStatus(MonitorHub hub, Readings? r)
    {
        var alerts = hub.ActiveAlerts;
        bool good = alerts.Count == 0 && _app.Engine.IsConnected;
        _statusMark.Content = Ui.Mark(good, 18);
        _status.Text = alerts.Count > 0 ? alerts[0].Title : !_app.Engine.IsConnected ? "The lights aren't connected"
            : _app.Sensors == App.SensorState.Running ? "Everything is running well" : "The lights are connected";
        var render = hub.Locked(() => hub.Renders.Running);
        _statusDetail.Text = alerts.Count > 0 ? alerts[0].Text
            : !_app.Engine.IsConnected ? _app.Engine.Status
            : render != null ? $"Rendering {render.Name} for {Ui.Length(DateTime.UtcNow - render.StartUtc)}"
            : _app.Engine.Paused ? "Lighting is paused" : _app.FocusMode ? "Focus mode is on"
            : _app.AutoProfile is { } auto ? $"{auto}, because its program is in front" : _app.Settings.ActiveProfile;
    }

    private void ShowLighting()
    {
        _refreshing = true;
        if (!_brightness.IsMouseCaptureWithin) _brightness.Value = _app.Engine.Brightness;
        _brightnessText.Text = $"{_app.Engine.Brightness * 100:0}%";
        _refreshing = false;
        _focus.IsChecked = _app.FocusMode;
        _pause.IsChecked = _app.Engine.Paused;

        var active = _app.AutoProfile ?? _app.Settings.ActiveProfile;
        // Favourites, or the profile in use when nothing is pinned. Three fit next to the brightness.
        var names = _app.FavoriteProfiles().Take(3).ToList();
        if (!names.Contains(active)) names = names.Take(2).Prepend(active).ToList();
        var shown = string.Join("|", names) + ">" + active + _app.FocusMode;
        if (shown == _profilesShown) return;
        _profilesShown = shown;
        _profiles.Children.Clear();
        foreach (var name in names)
        {
            var b = Ui.Button(name, () => { _app.LoadProfile(name); Refresh(); }).Margin(0, 2, 8, 2);
            if (name == active && !_app.FocusMode)
            {
                b.Background = Ui.Brush("Selected");
                b.BorderBrush = Ui.Brush("Ice");
            }
            _profiles.Children.Add(b);
        }
    }

    private void ShowFans(Readings? r)
    {
        var health = _app.Settings.Health;
        // Without a fan plugged in, a header is left out.
        var fans = _app.Monitor.Locked(() => (r?.Fans ?? Array.Empty<FanReading>())
            .Where(f => f.Rpm >= 1 || health.KnownFans.Contains(f.Header) || health.FanNames.ContainsKey(f.Header))
            .Select(f => (Name: health.NameOf(f.Header), Reading: f)).ToList());
        var key = string.Join("|", fans.Select(f => f.Name));
        if (key != _fansShown)
        {
            _fansShown = key;
            BuildFans(fans.Select(f => f.Name));
        }
        for (int i = 0; i < fans.Count; i++)
        {
            var f = fans[i].Reading;
            var rpm = $"{f.Rpm:#,0} rpm";
            _fanRows[i].Bar.Value = Math.Clamp(f.Rpm < 1 ? 0 : f.Percent ?? f.Rpm / 20, 0, 100);
            _fanRows[i].Rpm.Text = rpm;
            if (_fanRows[i].Chip is { } chip) Set(chip, rpm);
        }
    }

    private void BuildFans(IEnumerable<string> names)
    {
        foreach (var c in _fanChips) _picture.Children.Remove(c.Box);
        _fanChips.Clear();
        _fanRows.Clear();
        _fans.Children.Clear();
        var used = new HashSet<Point>();
        foreach (var name in names)
        {
            var bar = new ProgressBar { Style = Bar(), Width = 72 };
            var rpm = Ui.Text();
            rpm.Width = 72;
            rpm.TextAlignment = TextAlignment.Right;
            _fans.Children.Add(Ui.Split(Ui.Text(name), Ui.Row(bar, rpm)).Margin(0, 5, 0, 5));
            Chip? chip = null;
            foreach (var (place, at) in FanPlaces)
                if (string.Equals(place, name, StringComparison.OrdinalIgnoreCase) && used.Add(at)) _fanChips.Add(chip = AddChip(name, at));
            _fanRows.Add((bar, rpm, chip));
        }
        _fansHead.Visibility = _fans.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Arrange();
    }

    public static IEnumerable<string> PlaceNames => FanPlaces.Select(p => p.Name);
    private static Style Bar() => Ui.Style("ThinBar");
}
