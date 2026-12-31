using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using RgbSync.App.Controls;
using RgbSync.Core.Monitoring;

namespace RgbSync.App.Pages;

/// <summary>Every fan with its speed, and all temperatures. Reading only: this version never changes a fan.</summary>
public sealed class CoolingPage : ScrollViewer
{
    private sealed class Row
    {
        public required Border Box;
        public required TextBlock Rpm, Percent, State;
        public required Sparkline Line;
        public required Button Gone;
    }

    private readonly App _app = App.Current;
    private readonly SensorCard _setup = new() { Margin = new Thickness(0, 0, 0, 14) };
    private readonly StackPanel _list = new(), _temps = new();
    private readonly Dictionary<string, Row> _rows = new();
    private readonly CheckBox _showEmpty = new() { Content = "Show headers without a fan", Margin = new Thickness(0, 10, 0, 0) };
    private readonly TextBlock _none = Ui.Note("No fan speeds yet.");

    public CoolingPage()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        Padding = new Thickness(24, 20, 16, 20);
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(290) });
        var head = Ui.Stack(Ui.Title("Cooling"), Ui.Note("Your fans and temperatures. The BIOS runs the fans, Control Center only reads them.").Margin(0, 2, 0, 16));
        _showEmpty.Click += (_, _) => { _list.Children.Clear(); _rows.Clear(); Refresh(); };
        var left = Ui.Stack(_setup, _none, _list, _showEmpty);
        var tips = Ui.Card(Ui.Stack(Ui.Text("Name your fans", 15, bold: true),
            Ui.Note("Pick a name for each header. Radiator, front, shroud and rear fans then show their speed in the picture on Overview.").Margin(0, 6),
            Ui.Note("Not sure which is which? Leave it for now. The next version can speed up one fan at a time so you can hear it.").Margin(0, 8)));
        var right = Ui.Stack(Ui.Card(Ui.Stack(Ui.Text("Temperatures", 15, bold: true).Margin(0, 0, 0, 6), _temps)), tips.Margin(0, 14)).Margin(16);
        var body = Ui.Stack(head, grid);
        grid.Children.Add(left);
        grid.Children.Add(right.At(column: 1));
        Content = body;
        Refresh();
    }

    private string? _tempsShown;

    public void Refresh()
    {
        _setup.Refresh();
        var r = _app.Monitor.Now;
        var fans = r?.Fans ?? Array.Empty<FanReading>();
        var known = _app.Monitor.Locked(() => _app.Settings.Health.KnownFans.ToHashSet());
        var recent = _app.Monitor.Recent.TakeLast(180).ToList();
        int shown = 0;
        foreach (var f in fans)
        {
            bool visible = f.Rpm >= 1 || known.Contains(f.Header) || _showEmpty.IsChecked == true;
            if (!visible) continue;
            shown++;
            if (!_rows.TryGetValue(f.Header, out var row))
            {
                _rows[f.Header] = row = Add(f.Header);
                _list.Children.Add(row.Box);
            }
            bool stopped = known.Contains(f.Header) && f.Rpm < 60;
            row.Rpm.Text = $"{f.Rpm:#,0} rpm";
            row.Percent.Text = f.Percent is { } p ? $"{p:0}%" : "";
            row.State.Text = stopped ? (f.Percent <= 5 ? "Standing still, as the BIOS asked" : "Has stopped") : f.Rpm < 1 ? "No fan" : "";
            row.State.Foreground = Ui.Brush(stopped && !(f.Percent <= 5) ? "Warn" : "Muted");
            row.Gone.Visibility = stopped ? Visibility.Visible : Visibility.Collapsed;
            row.Line.Show(recent.Select(x => (double?)x.Fans.FirstOrDefault(y => y.Header == f.Header)?.Rpm).ToList());
        }
        _none.Visibility = shown == 0 ? Visibility.Visible : Visibility.Collapsed;
        _showEmpty.Visibility = fans.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        var temps = new List<(string Name, string Value)>();
        void Temp(string name, double? v) { if (v is { } t) temps.Add((name, $"{t:0} °C")); }
        Temp("CPU", r?.CpuTemp);
        Temp("Graphics card", r?.GpuTemp);
        Temp("Graphics card, hottest spot", r?.GpuHotspot);
        Temp("Air in the case", r?.CaseTemp);
        Temp("Motherboard power stage", r?.VrmTemp);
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
        var health = _app.Settings.Health;
        var name = new ComboBox { IsEditable = true, Width = 170, MinHeight = 32, ItemsSource = OverviewPage.PlaceNames.ToList(), VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(name, "Name for " + header);
        name.Text = _app.Monitor.Locked(() => health.NameOf(header));
        void Save()
        {
            var text = name.Text.Trim();
            bool changed = _app.Monitor.Locked(() =>
            {
                if (text == health.NameOf(header)) return false;
                if (text.Length == 0 || text == header) health.FanNames.Remove(header);
                else health.FanNames[header] = text.Length > 30 ? text[..30] : text;
                return true;
            });
            if (text.Length == 0) name.Text = header;
            if (changed) _app.SaveSettings();
        }
        name.LostKeyboardFocus += (_, _) => Save();
        name.SelectionChanged += (_, _) => Dispatcher.BeginInvoke(Save);
        name.KeyDown += (_, e) => { if (e.Key == Key.Enter) Save(); };

        var rpm = Ui.Text("", 16, bold: true);
        var percent = Ui.Text("", 12, "Muted");
        rpm.TextAlignment = percent.TextAlignment = TextAlignment.Right;
        var state = Ui.Text("", 12, "Muted").Margin(14);
        var line = new Sparkline { Color = Ui.Brush("Ice"), Width = 110, Height = 34, MinimumRange = 300 };
        var gone = Ui.Button("I took it out", () =>
        {
            _app.Monitor.Locked(() => { _app.Monitor.Health.ForgetFan(header); return 0; });
            _app.SaveSettings();
            _list.Children.Clear();
            _rows.Clear();
            Refresh();
        }).Margin(12);
        gone.ToolTip = "Stop watching this header";
        gone.Visibility = Visibility.Collapsed;
        var numbers = Ui.Stack(rpm, percent);
        numbers.Width = 90;
        numbers.VerticalAlignment = VerticalAlignment.Center;
        var left = Ui.Row(Ui.Stack(name, Ui.Text(header, 12, "Muted").Margin(2, 4)), state, gone);
        var box = Ui.Card(Ui.Split(left, Ui.Row(line, numbers)), 14).Margin(0, 0, 0, 10);
        return new Row { Box = box, Rpm = rpm, Percent = percent, State = state, Line = line, Gone = gone };
    }
}
