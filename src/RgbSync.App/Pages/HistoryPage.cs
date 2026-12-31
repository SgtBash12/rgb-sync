using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RgbSync.App.Controls;
using RgbSync.Core.Monitoring;

namespace RgbSync.App.Pages;

/// <summary>Temperatures, fan speeds and power over time, with the Blender renders marked.</summary>
public sealed class HistoryPage : Grid
{
    private static readonly (string Name, TimeSpan Length)[] Periods =
    {
        ("1 hour", TimeSpan.FromHours(1)), ("3 hours", TimeSpan.FromHours(3)), ("24 hours", TimeSpan.FromDays(1)), ("7 days", TimeSpan.FromDays(7)), ("30 days", TimeSpan.FromDays(30)),
    };
    // Checked for colour blindness on the dark panel. The first two are the ones CPU and graphics card have, but the
    // fan chart has its own legend and names at the line ends.
    private static readonly string[] FanColors = { "#3987E5", "#D95926", "#199E70", "#C98500", "#D55181", "#9085E9" };

    private readonly App _app = App.Current;
    private readonly LineChart _temp, _fan, _power;
    private readonly StackPanel _renders = new(), _details = new();
    private readonly Border _detailCard;
    private readonly TextBlock _exported = Ui.Note("");
    private TimeSpan _period = TimeSpan.FromHours(3);
    private (DateTime From, DateTime To)? _fixed;
    private RenderEntry? _selected;
    private DateTime _loadedAt = DateTime.MinValue;
    private bool _loading;
    private string _rendersShown = "";
    private readonly List<RadioButton> _tabs = new();

    public HistoryPage()
    {
        Margin = new Thickness(24, 20, 20, 20);
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition());
        ColumnDefinitions.Add(new ColumnDefinition());
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });

        var tabs = Ui.Row();
        foreach (var (name, length) in Periods)
        {
            var b = new RadioButton { Style = Ui.Style("TabButton"), Content = name, GroupName = "HistoryPeriod", IsChecked = length == _period };
            b.Checked += (_, _) =>
            {
                _period = length;
                _fixed = null;
                Load();
            };
            _tabs.Add(b);
            tabs.Children.Add(b);
        }
        var head = Ui.Split(Ui.Title("History"), new Border { Background = Ui.Brush("Panel"), CornerRadius = new CornerRadius(8), Padding = new Thickness(3), Child = tabs });
        Children.Add(head.Margin(0, 0, 0, 14).At(columnSpan: 2));

        var link = new LineChart.Link();
        _temp = new LineChart(link) { Unit = "°C", FromZero = false, ShowTimes = false, MinimumRange = 20 };
        _fan = new LineChart(link) { Unit = "rpm", ShowTimes = false, MinimumRange = 500 };
        _power = new LineChart(link) { Unit = "W", MinimumRange = 100 };
        var charts = new Grid();
        void Chart(int i, string title, string unit, LineChart chart, double weight)
        {
            charts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            charts.RowDefinitions.Add(new RowDefinition { Height = new GridLength(weight, GridUnitType.Star), MinHeight = 90 });
            charts.Children.Add(Ui.Split(Ui.Text(title, 14, bold: true), Ui.Text(unit, 12, "Muted")).Margin(0, i == 0 ? 0 : 6, 0, 4).At(i * 2));
            charts.Children.Add(chart.At(i * 2 + 1));
        }
        Chart(0, "Temperature", "°C", _temp, 1);
        Chart(1, "Fan speed", "rpm", _fan, 1);
        Chart(2, "Power", "W, CPU and graphics card", _power, 1.15);
        charts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        charts.Children.Add(Ui.Text("Shaded areas are Blender renders. Point at a chart to read the values.", 12, "Muted").Margin(0, 6).At(6));
        Children.Add(Ui.Card(charts).Margin(0, 0, 14).At(1));

        _detailCard = Ui.Card(_details).Margin(0, 14);
        var export = Ui.Button("Export as CSV…", Export);
        var side = new DockPanel();
        var foot = Ui.Stack(_exported.Margin(0, 0, 0, 6), export);
        DockPanel.SetDock(foot, Dock.Bottom);
        side.Children.Add(foot);
        side.Children.Add(new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 0, 0, 12),
            Content = Ui.Stack(Ui.Card(Ui.Stack(Ui.Text("Renders", 15, bold: true).Margin(0, 0, 0, 6), _renders)), _detailCard),
        });
        Children.Add(side.At(1, 1));
        ShowRenders();
    }

    /// <summary>Called once a second while the page is open; the charts follow every ten seconds.</summary>
    public void Refresh()
    {
        ShowRenders();
        double every = _period.TotalHours <= 3 ? 10 : 60;
        if (_fixed is null && (DateTime.UtcNow - _loadedAt).TotalSeconds >= every || _loadedAt == DateTime.MinValue) Load();
    }

    private async void Load()
    {
        if (_loading) return;
        _loading = true;
        try
        {
            while (true)
            {
                var period = _period;
                var fixedPeriod = _fixed;
                var to = fixedPeriod?.To ?? DateTime.UtcNow;
                var from = fixedPeriod?.From ?? to - period;
                _loadedAt = DateTime.UtcNow;
                var history = _app.Monitor.History;
                var points = await Task.Run(() => history.Load(from, to, 400));
                if (period != _period || fixedPeriod != _fixed) continue; // another period was picked meanwhile
                Show(points, from, to);
                return;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("Reading the history", ex); }
        finally { _loading = false; }
    }

    private void Show(List<HistoryPoint> points, DateTime from, DateTime to)
    {
        // The PC being off for longer than a few points breaks the line.
        var gap = TimeSpan.FromSeconds(Math.Max(45, (to - from).TotalSeconds / 400 * 3.5));
        foreach (var c in new[] { _temp, _fan, _power }) c.Gap = gap;
        List<(DateTime, double)> Pick(Func<HistoryPoint, double?> f) => points.Where(p => f(p) != null).Select(p => (p.TimeUtc, f(p)!.Value)).ToList();
        var renders = _app.Monitor.Locked(() =>
        {
            var l = _app.Monitor.Renders.Entries.Select(r => (r.StartUtc, r.EndUtc)).ToList();
            if (_app.Monitor.Renders.Running is { } now) l.Add((now.StartUtc, DateTime.UtcNow));
            return l;
        });

        _temp.Show(new ChartSeries[]
        {
            new("CPU", Ui.Brush("CpuColor"), Pick(p => p.CpuTemp)), new("Graphics card", Ui.Brush("GpuColor"), Pick(p => p.GpuTemp)),
        }, from, to, renders);
        var health = _app.Settings.Health;
        var fans = points.SelectMany(p => p.Fans).GroupBy(f => f.Key).Where(g => g.Max(f => f.Value) > 60).Select(g => g.Key).OrderBy(k => k, StringComparer.Ordinal).Take(FanColors.Length).ToList();
        _fan.Show(fans.Select((f, i) => new ChartSeries(_app.Monitor.Locked(() => health.NameOf(f)), new SolidColorBrush((Color)ColorConverter.ConvertFromString(FanColors[i])),
            Pick(p => p.Fans.TryGetValue(f, out var v) ? v : null))).ToList(), from, to, renders);
        _power.Show(new ChartSeries[] { new("Total", Ui.Brush("PowerColor"), Pick(p => p.TotalPower)) }, from, to, renders);
    }

    private void ShowRenders()
    {
        var (all, running) = _app.Monitor.Locked(() => (_app.Monitor.Renders.Entries.Take(30).ToList(), _app.Monitor.Renders.Running));
        var key = $"{all.Count}|{all.FirstOrDefault()?.EndUtc}|{running?.StartUtc}|{_selected?.StartUtc}|{(running is null ? 0 : (int)(DateTime.UtcNow - running.StartUtc).TotalMinutes)}";
        if (key == _rendersShown) return;
        _rendersShown = key;
        _renders.Children.Clear();
        if (running != null)
            _renders.Children.Add(Ui.Split(Ui.Text(running.Name, bold: true), Ui.Text($"running, {Ui.Length(DateTime.UtcNow - running.StartUtc)}", color: "Muted").Margin(8)).Margin(8, 6, 8, 8));
        foreach (var r in all)
        {
            var text = Ui.Stack(Ui.Split(Ui.Text(r.Name, bold: true), Ui.Text(Ui.Or(r.GpuPeak, "0", " °C")).Margin(8)),
                Ui.Split(Ui.Text(Ui.When(r.StartUtc), 12, "Muted"), Ui.Text(r.Cancelled ? "cancelled" : Ui.Length(r.EndUtc - r.StartUtc), 12, "Muted")).Margin(0, 2));
            var b = new Button
            {
                Style = Ui.Style("RowButton"), Content = text, Background = r == _selected ? Ui.Brush("Selected") : Brushes.Transparent,
                ToolTip = "Show this render in the charts",
            };
            b.Click += (_, _) => Select(r);
            _renders.Children.Add(b);
        }
        if (all.Count == 0 && running is null)
            _renders.Children.Add(Ui.Note("No renders yet. They show up here once the Control Center add-on for Blender is updated: Automation, Alerts, Get Blender add-on."));

        _detailCard.Visibility = _selected is null ? Visibility.Collapsed : Visibility.Visible;
        if (_selected is not { } s) return;
        _details.Children.Clear();
        _details.Children.Add(Ui.Text(s.Name, 14, bold: true).Margin(0, 0, 0, 6));
        void Line(string n, string v) => _details.Children.Add(Ui.Split(Ui.Text(n, color: "Muted"), Ui.Text(v)).Margin(0, 4, 0, 4));
        Line("Average graphics card", Ui.Or(s.GpuAverage, "0", " °C"));
        Line("Highest graphics card", Ui.Or(s.GpuPeak, "0", " °C"));
        Line("Highest CPU", Ui.Or(s.CpuPeak, "0", " °C"));
        Line("Average power", Ui.Or(s.PowerAverage, "0", " W"));
        if (s.PowerAverage is { } w) Line("Energy", $"{w * (s.EndUtc - s.StartUtc).TotalHours / 1000:0.00} kWh");
        Line("Fastest fan", s.FanTop is { } f ? $"{f:#,0} rpm" : "–");
    }

    private void Select(RenderEntry r)
    {
        _selected = r;
        // Some time around it, so the warm-up and cool-down are visible.
        var around = TimeSpan.FromTicks(Math.Max((r.EndUtc - r.StartUtc).Ticks / 4, TimeSpan.FromMinutes(5).Ticks));
        _fixed = (r.StartUtc - around, r.EndUtc + around);
        foreach (var t in _tabs) t.IsChecked = false;
        _rendersShown = "";
        ShowRenders();
        Load();
    }

    private async void Export()
    {
        var dlg = new Microsoft.Win32.SaveFileDialog { FileName = $"Control Center history {DateTime.Now:yyyy-MM-dd}.csv", Filter = "CSV for spreadsheets|*.csv" };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        var to = _fixed?.To ?? DateTime.UtcNow;
        var from = _fixed?.From ?? to - _period;
        try
        {
            _exported.Text = "Saving…";
            var history = _app.Monitor.History;
            await Task.Run(() => history.Export(dlg.FileName, from, to));
            _exported.Text = "Saved to " + dlg.FileName;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _exported.Text = "Couldn't save the file: " + ex.Message; }
    }
}
