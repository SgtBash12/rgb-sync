using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using RgbSync.App.Controls;
using RgbSync.Core.Fans;
using RgbSync.Core.Monitoring;

namespace RgbSync.App.Pages;

/// <summary>Every fan with its speed and its curve, the calibration, and all temperatures.</summary>
public sealed class CoolingPage : ScrollViewer
{
    private sealed class Row
    {
        public required RadioButton Button;
        public required TextBlock Name, Header, Rpm, Percent;
    }

    private readonly App _app = App.Current;
    private readonly SensorCard _setup = new() { Margin = new Thickness(0, 0, 0, 14) };
    private readonly Dictionary<string, Row> _rows = new();
    private readonly StackPanel _list = new(), _temps = new();
    private readonly CheckBox _showEmpty = new() { Content = "Show headers without a fan", Margin = new Thickness(2, 4, 0, 0) };
    private readonly TextBlock _none = Ui.Note("No fan speeds yet."), _subtitle = Ui.Note(""), _message = Ui.Note("");
    private readonly Border _messageBox;
    private readonly CheckBox _switch;

    // The middle: one fan
    private readonly Border _detail;
    private readonly ComboBox _name = new() { IsEditable = true, Width = 190, MinHeight = 32, ItemsSource = OverviewPage.PlaceNames.ToList(), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _state = Ui.Text("", 12, "Warn");
    private readonly Button _gone, _undo, _save;
    private readonly RadioButton[] _sources;
    private readonly CurveEditor _curve = new() { Height = 330 };
    private readonly ValueSlider _up = new() { Label = "Speeds up after", Minimum = 0, Maximum = 15, Default = 3, SmallChange = 1, LargeChange = 1, Format = "0", Unit = "s", Help = "It has to be warmer for this long before the fan speeds up. Short spikes stay quiet." };
    private readonly ValueSlider _down = new() { Label = "Slows down after", Minimum = 0, Maximum = 60, Default = 10, SmallChange = 1, LargeChange = 5, Format = "0", Unit = "s", Help = "It has to be cooler for this long before the fan slows down." };
    private readonly CheckBox _noisy = new() { Content = "Skip a noisy range", Margin = new Thickness(0, 16, 0, 0) };
    private readonly ValueSlider _noisyFrom = new() { Label = "From", Minimum = 10, Maximum = 95, Default = 40, SmallChange = 1, LargeChange = 5, Format = "0", Unit = "%" };
    private readonly ValueSlider _noisyTo = new() { Label = "To", Minimum = 15, Maximum = 100, Default = 50, SmallChange = 1, LargeChange = 5, Format = "0", Unit = "%" };
    private readonly Grid _noisySliders;

    // Calibration and finding a fan
    private readonly TextBlock _calibration = Ui.Note(""), _measuredSpeeds = Ui.Note(""), _limits = Ui.Text("");
    private readonly ProgressBar _progress = new() { Style = Ui.Style("ThinBar"), Maximum = 1, Margin = new Thickness(0, 10, 0, 0) };
    private readonly Button _calibrate, _find;

    private readonly Dictionary<string, FanSettings> _edits;
    private string? _selected, _tempsShown;
    private bool _loading, _measured;

    public CoolingPage()
    {
        // A curve that was changed but not saved still runs the fan after the window was closed, so show that one.
        _edits = _app.Fans.Drafts();
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        Padding = new Thickness(24, 20, 16, 20);

        _switch = Ui.Switch("Control Center controls the fans", false, on => { _app.SetFanControl(on); Refresh(); });
        _switch.Margin = new Thickness(12, 0, 0, 0);
        var head = Ui.Split(Ui.Stack(Ui.Title("Cooling"), _subtitle.Margin(0, 2)), Ui.Row(Ui.Text("Control Center controls the fans", 14), _switch)).Margin(0, 0, 0, 16);
        _messageBox = new Border { BorderBrush = Ui.Brush("Warn"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 10, 14, 10), Child = _message, Visibility = Visibility.Collapsed }.Margin(0, 0, 0, 14);
        _message.Foreground = Ui.Brush("Fg");

        // Left
        _showEmpty.Click += (_, _) => { ClearRows(); Refresh(); };
        _calibrate = Ui.Button("", Calibrate).Margin(0, 12);
        var left = Ui.Stack(_none, _list, _showEmpty,
            Ui.Card(Ui.Stack(Ui.Text("Calibration", 15, bold: true), _calibration.Margin(0, 6), _progress, _calibrate), 14).Margin(0, 14));

        // Middle
        _gone = Ui.Button("I took it out", () =>
        {
            if (_selected is not { } header) return;
            _app.Monitor.Locked(() => { _app.Monitor.Health.ForgetFan(header); return 0; });
            _app.SaveSettings();
            ClearRows();
            Refresh();
        }).Margin(10);
        _gone.ToolTip = "Stop watching this header";
        _undo = Ui.Button("Undo", () => { if (_selected is { } h) { _edits.Remove(h); _app.Fans.Draft(h, null); LoadFan(); } }).Margin(8);
        var reset = Ui.Button("Reset", () => { if (_selected is { } h) Edit(s => { var d = FanSettings.Default(h); (s.Source, s.Curve, s.UpSeconds, s.DownSeconds, s.NoisyFrom, s.NoisyTo) = (d.Source, d.Curve, d.UpSeconds, d.DownSeconds, 0, 0); }, reload: true); }).Margin(8);
        reset.ToolTip = "Back to the curve this fan started with";
        _save = Ui.Button("Save", Save, primary: true).Margin(8);
        var top = Ui.Split(Ui.Row(_name, _state.Margin(12), _gone), Ui.Row(_undo, reset, _save));
        _name.LostKeyboardFocus += (_, _) => SaveName();
        _name.SelectionChanged += (_, _) => { if (!_loading) Dispatcher.BeginInvoke(SaveName); };
        _name.KeyDown += (_, e) => { if (e.Key == Key.Enter) SaveName(); };
        AutomationProperties.SetName(_name, "Name of this fan");

        _sources = new[] { (FanSource.Cpu, "CPU"), (FanSource.Gpu, "Graphics card"), (FanSource.Hotter, "The hotter one") }.Select(x =>
        {
            var b = new RadioButton { Style = Ui.Style("TabButton"), Content = x.Item2, GroupName = "FanSource", Tag = x.Item1 };
            ToolTipService.SetShowOnDisabled(b, true);
            b.Click += (_, _) => Edit(s => s.Source = x.Item1);
            return b;
        }).ToArray();
        var follow = Ui.Row(Ui.Text("Follow").Margin(0, 0, 12), Ui.Row(_sources));
        _curve.Changed += points => Edit(s => s.Curve = points);
        _up.ValueChanged += (_, _) => Edit(s => s.UpSeconds = Math.Round(_up.Value));
        _down.ValueChanged += (_, _) => Edit(s => s.DownSeconds = Math.Round(_down.Value));
        _noisy.ToolTip = "Some fans hum or rattle at certain speeds. The fan jumps over this range.";
        _noisy.Click += (_, _) => Edit(s => (s.NoisyFrom, s.NoisyTo) = _noisy.IsChecked == true ? (_noisyFrom.Value, _noisyTo.Value) : (0, 0));
        _noisyFrom.ValueChanged += (_, _) => Noisy(_noisyFrom.Value, fromMoved: true);
        _noisyTo.ValueChanged += (_, _) => Noisy(_noisyTo.Value, fromMoved: false);
        _noisySliders = Pair(_noisyFrom, _noisyTo);
        _detail = Ui.Card(Ui.Stack(top, follow.Margin(0, 16, 0, 10), _curve,
            Ui.Note("Drag a point to change it. Double-click the line to add one, right-click a point to remove it.").Margin(0, 6),
            Pair(_up, _down).Margin(0, 6), _noisy, _noisySliders, _measuredSpeeds.Margin(0, 14)));

        // Right
        _limits.TextWrapping = TextWrapping.Wrap;
        FrameworkElement Tick(TextBlock t)
        {
            t.TextWrapping = TextWrapping.Wrap;
            var mark = Ui.Mark(true).Margin(0, 1, 8);
            mark.VerticalAlignment = VerticalAlignment.Top;
            DockPanel.SetDock(mark, Dock.Left);
            return new DockPanel { Children = { mark, t }, Margin = new Thickness(0, 9, 0, 0) };
        }
        _find = Ui.Button("", () => { if (_selected is { } h) _app.Fans.Try(h, 100, DateTime.UtcNow); Refresh(); }).Margin(0, 12);
        var right = Ui.Stack(
            Ui.Card(Ui.Stack(Ui.Text("Always on", 15, bold: true), Tick(_limits), Tick(Ui.Text($"Full speed when the CPU or graphics card reaches {FanCurve.FullAt:0} °C")),
                Tick(Ui.Text("A lost sensor hands the fan to the BIOS")), Tick(Ui.Text("Warning if a fan or the pump stops"))), 14),
            Ui.Card(Ui.Stack(Ui.Text("Which fan is this?", 15, bold: true), Ui.Note("Runs the selected fan at full speed for a few seconds, so you can hear it.").Margin(0, 6), _find), 14).Margin(0, 14),
            Ui.Card(Ui.Stack(Ui.Text("Temperatures", 15, bold: true).Margin(0, 0, 0, 4), _temps), 14).Margin(0, 14));

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(222) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(222) });
        grid.Children.Add(left);
        grid.Children.Add(_detail.Margin(14, 0, 14).At(column: 1));
        grid.Children.Add(right.At(column: 2));
        _detail.VerticalAlignment = VerticalAlignment.Top;
        Content = Ui.Stack(head, _setup, _messageBox, grid);
        Refresh();
    }

    private static Grid Pair(UIElement a, UIElement b)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.Children.Add(a);
        g.Children.Add(b.At(column: 2));
        return g;
    }

    private void ClearRows() { _list.Children.Clear(); _rows.Clear(); }

    private string NameOf(string header) => _app.Monitor.Locked(() => _app.Settings.Health.NameOf(header));

    // ---------- the numbers, once a second ----------

    public void Refresh()
    {
        _setup.Refresh();
        var r = _app.Monitor.Now;
        var status = _app.SensorFrame?.Fans;
        var fans = r?.Fans ?? Array.Empty<FanReading>();
        var known = _app.Monitor.Locked(() => _app.Settings.Health.KnownFans.ToHashSet());
        foreach (var f in fans)
        {
            if (f.Rpm < 1 && !known.Contains(f.Header) && _showEmpty.IsChecked != true) continue;
            if (!_rows.TryGetValue(f.Header, out var row))
            {
                _rows[f.Header] = row = Add(f.Header);
                _list.Children.Add(row.Button);
            }
            bool stopped = known.Contains(f.Header) && f.Rpm < 60;
            row.Rpm.Text = f.Rpm < 1 && !stopped ? "No fan" : $"{f.Rpm:#,0} rpm";
            row.Rpm.Foreground = Ui.Brush(stopped && !(f.Percent <= 5) ? "Warn" : "Fg");
            row.Percent.Text = f.Percent is { } p ? $"{p:0}%" : "BIOS";
        }
        _none.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _showEmpty.Visibility = fans.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _detail.Visibility = _rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_rows.Count > 0 && (_selected is null || !_rows.ContainsKey(_selected))) Select(_rows.Keys.First());

        bool can = _app.Sensors == App.SensorState.Running && status != null, on = _app.Fans.Locked(s => s.FanControl);
        _switch.IsChecked = on;
        _switch.IsEnabled = can || on;
        var run = _app.Fans.Calibration;
        bool measuring = run is { Running: true };
        if (_measured && !measuring) Reload();
        _measured = measuring;
        _subtitle.Text = !on ? "The BIOS runs the fans. Turn on the switch to use your own curves."
            : !can ? "The BIOS runs the fans until the sensor helper is ready."
            : _app.Monitor.Check is { Running: true } ? "The BIOS runs the fans during the cooling check, so it compares with earlier ones."
            : "The BIOS takes over the fans whenever Control Center isn't running.";
        var message = status?.Problem
            ?? (status is { Held.Count: > 0 } ? "The sensor helper was stopped while it controlled the fans. The BIOS gets them back when you restart the PC. Until then they never fall back to an old speed, and your curves keep working." : null)
            ?? (status?.TooHot == true ? "It's very hot, so all fans run at full speed." : null);
        _message.Text = message ?? "";
        _messageBox.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;

        if (_selected is { } sel)
        {
            var f = fans.FirstOrDefault(x => x.Header == sel);
            bool stopped = f != null && known.Contains(sel) && f.Rpm < 60 && _app.Fans.Testing != sel;
            _state.Text = stopped ? "Has stopped" : "";
            _gone.Visibility = stopped ? Visibility.Visible : Visibility.Collapsed;
            var s = Current(sel);
            var temp = r is null ? null : FanCurve.Temp(s.Source, r);
            _curve.ShowNow(temp is { } t && f?.Percent is { } percent ? (Math.Round(t), percent) : null);
            _find.Content = "Find " + NameOf(sel);
            _find.IsEnabled = can && !measuring && known.Contains(sel);
        }

        _calibrate.Content = measuring ? "Stop" : _app.Fans.Locked(s => s.Fans.Values.Any(x => x.Calibration != null)) ? "Calibrate again" : "Calibrate";
        _calibrate.IsEnabled = can && (measuring || known.Count > 0);
        _progress.Visibility = measuring ? Visibility.Visible : Visibility.Collapsed;
        _progress.Value = run?.Progress ?? 0;
        _calibration.Text = measuring ? $"Measuring {NameOf(run!.Header!)} at {run.Percent:0}%. The fans get loud and quiet for a few minutes."
            : _problem ?? run?.Problem ?? Calibrated();

        ShowTemperatures(r);
    }

    private string? _problem;

    private string Calibrated()
    {
        var done = _app.Fans.Locked(s => s.Fans.Where(f => f.Value.Calibration != null).Select(f => (f.Key, Value: f.Value.Calibration!)).ToList());
        if (done.Count == 0) return "Measures each fan's lowest stable and top speed. Takes one to two minutes per fan.";
        var odd = done.Where(d => !d.Value.Responds).Select(d => NameOf(d.Key)).ToList();
        return odd.Count > 0 ? $"{string.Join(" and ", odd)} didn't follow the speed. Set that header to PWM in the BIOS, or to DC for a fan with three pins."
            : $"{done.Count} {(done.Count == 1 ? "fan" : "fans")} measured, {Ui.When(done.Max(d => d.Value.TimeUtc))}.";
    }

    private void Calibrate()
    {
        _problem = null;
        if (_app.Fans.Calibration is { Running: true }) _app.Fans.CancelCalibration();
        else
        {
            var known = _app.Monitor.Locked(() => _app.Settings.Health.KnownFans.ToHashSet());
            var now = _app.Monitor.Now;
            _problem = _app.Fans.StartCalibration(now, now?.Fans.Select(f => f.Header).Where(known.Contains) ?? Array.Empty<string>(), DateTime.UtcNow);
        }
        Refresh();
    }

    private void ShowTemperatures(Readings? r)
    {
        var temps = new List<(string Name, string Value)>();
        void Temp(string name, double? v) { if (v is { } t) temps.Add((name, $"{t:0} °C")); }
        Temp("CPU", r?.CpuTemp);
        Temp("Graphics card", r?.GpuTemp);
        Temp("Its hottest spot", r?.GpuHotspot);
        Temp("Air in the case", r?.CaseTemp);
        Temp("Power stage", r?.VrmTemp);
        foreach (var d in r?.Drives ?? Array.Empty<DriveReading>()) Temp(d.Name, d.Temperature);
        var key = string.Join("|", temps);
        if (key == _tempsShown) return;
        _tempsShown = key;
        _temps.Children.Clear();
        foreach (var (name, value) in temps) _temps.Children.Add(Ui.Split(Ui.Text(name, color: "Muted"), Ui.Text(value)).Margin(0, 4, 0, 4));
        if (_temps.Children.Count == 0) _temps.Children.Add(Ui.Note("No readings yet."));
    }

    private Row Add(string header)
    {
        var name = Ui.Text(NameOf(header), 14, bold: true);
        var small = Ui.Text(header, 12, "Muted");
        var rpm = Ui.Text("", 14);
        var percent = Ui.Text("", 12, "Muted");
        rpm.TextAlignment = percent.TextAlignment = TextAlignment.Right;
        var b = new RadioButton
        {
            Style = Ui.Style("FanButton"), GroupName = "Fan", Margin = new Thickness(0, 0, 0, 8), IsChecked = header == _selected,
            Content = Ui.Split(Ui.Stack(name, small.Margin(0, 3)), Ui.Stack(rpm, percent.Margin(0, 3))),
        };
        AutomationProperties.SetName(b, NameOf(header));
        b.Checked += (_, _) => Select(header);
        return new Row { Button = b, Name = name, Header = small, Rpm = rpm, Percent = percent };
    }

    // ---------- one fan ----------

    private void Select(string header)
    {
        if (_selected == header) return;
        SaveName();
        _selected = header;
        if (_rows.TryGetValue(header, out var row)) row.Button.IsChecked = true;
        LoadFan();
        if (IsLoaded) Refresh();
    }

    private FanSettings Saved(string header) => _app.Fans.Locked(s => s.For(header).Clone());
    private FanSettings Current(string header) => _edits.TryGetValue(header, out var e) ? e : Saved(header);

    private void LoadFan()
    {
        if (_selected is not { } header) return;
        _loading = true;
        var s = Current(header);
        _name.Text = NameOf(header);
        foreach (var b in _sources)
        {
            b.IsChecked = (FanSource)b.Tag == s.Source;
            b.IsEnabled = FanSettings.CanFollow(header, (FanSource)b.Tag);
            b.ToolTip = b.IsEnabled ? null : "The pump and radiator cool the CPU, so they can't follow the graphics card alone.";
        }
        _up.Value = s.UpSeconds;
        _down.Value = s.DownSeconds;
        bool noisy = s.NoisyTo > s.NoisyFrom;
        _noisy.IsChecked = noisy;
        _noisyFrom.Value = noisy ? s.NoisyFrom : _noisyFrom.Default;
        _noisyTo.Value = noisy ? s.NoisyTo : _noisyTo.Default;
        _loading = false;
        ShowFan(header, s);
    }

    private void ShowFan(string header, FanSettings s)
    {
        double min = s.Minimum(header);
        _curve.Show(s.Curve, min, s.NoisyFrom, s.NoisyTo);
        _noisySliders.Visibility = s.NoisyTo > s.NoisyFrom ? Visibility.Visible : Visibility.Collapsed;
        bool changed = !s.SameAs(Saved(header));
        _save.IsEnabled = _undo.IsEnabled = changed;
        _measuredSpeeds.Text = s.Calibration is not { } c ? ""
            : $"Measured: {c.TopRpm:#,0} rpm at full speed, " + (c.Stopped ? $"starts by itself from {c.LowestStable:0}%." : $"still turning at {c.LowestStable:0}%, the slowest speed tried.");
        _measuredSpeeds.Visibility = s.Calibration is null ? Visibility.Collapsed : Visibility.Visible;
        _limits.Text = $"{(FanGuard.IsCooler(header) ? "This fan or pump" : "This fan")} never below {min:0}%";
    }

    /// <summary>A change applies to the fan at once and is kept when it is saved.</summary>
    private void Edit(Action<FanSettings> change, bool reload = false)
    {
        if (_loading || _selected is not { } header) return;
        var s = Current(header);
        change(s);
        s.Clean(header);
        if (s.SameAs(Saved(header))) { _edits.Remove(header); _app.Fans.Draft(header, null); }
        else { _edits[header] = s; _app.Fans.Draft(header, s); }
        if (reload) LoadFan(); else ShowFan(header, s);
    }

    private void Noisy(double at, bool fromMoved)
    {
        if (_loading) return;
        _loading = true;
        if (fromMoved && _noisyTo.Value < at + 3) _noisyTo.Value = Math.Min(100, at + 3);
        if (!fromMoved && _noisyFrom.Value > at - 3) _noisyFrom.Value = Math.Max(10, at - 3);
        _loading = false;
        Edit(s => (s.NoisyFrom, s.NoisyTo) = (Math.Round(_noisyFrom.Value), Math.Round(_noisyTo.Value)));
        // Let it be heard at the edge that moved.
        if (_selected is { } h && _switch.IsEnabled) _app.Fans.Try(h, Math.Round(at), DateTime.UtcNow);
    }

    private void Save()
    {
        if (_selected is not { } header || !_edits.Remove(header, out var s)) return;
        _app.Fans.Locked(c => { s.Calibration = c.For(header).Calibration; return c.Fans[header] = s; });
        _app.Fans.Draft(header, null);
        _app.SaveSettings();
        ShowFan(header, s);
    }

    private void SaveName()
    {
        if (_loading || _selected is not { } header) return;
        var health = _app.Settings.Health;
        var text = _name.Text.Trim();
        bool changed = _app.Monitor.Locked(() =>
        {
            if (text == health.NameOf(header)) return false;
            if (text.Length == 0 || text == header) health.FanNames.Remove(header);
            else health.FanNames[header] = text.Length > 30 ? text[..30] : text;
            return true;
        });
        if (text.Length == 0) _name.Text = header;
        if (!changed) return;
        _app.SaveSettings();
        if (_rows.TryGetValue(header, out var row))
        {
            row.Name.Text = NameOf(header);
            AutomationProperties.SetName(row.Button, row.Name.Text);
        }
    }

    /// <summary>After a calibration the minimum of the shown fan can be different.</summary>
    private void Reload()
    {
        foreach (var (h, s) in _edits) s.Calibration = Saved(h).Calibration;
        LoadFan();
    }
}
