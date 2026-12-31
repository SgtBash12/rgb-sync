using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using RgbSync.App.Controls;
using RgbSync.Core.Monitoring;

namespace RgbSync.App.Pages;

/// <summary>Drives, the cooling check, which alerts are on, and what happened before a crash.</summary>
public sealed class HealthPage : ScrollViewer
{
    private readonly App _app = App.Current;
    private readonly SensorCard _setup = new() { Margin = new Thickness(0, 0, 0, 14) };
    private readonly StackPanel _alerts = new(), _crash = new();
    private readonly WrapPanel _drives = new();
    private readonly LineChart _chart = new() { Unit = "°C", FromZero = false, MinimumRange = 10, Height = 210, Markers = true, RightPad = 24, Gap = TimeSpan.FromDays(3650) };
    private readonly TextBlock _checkText = Ui.Note(""), _checkState = Ui.Text("", color: "Muted");
    private readonly ProgressBar _progress = new() { Maximum = 1, Visibility = Visibility.Collapsed };
    private readonly Button _run, _copy;
    private readonly TextBlock _limits = Ui.Text("", 12, "Muted");
    private string _crashShown = "?", _alertsShown = "?", _checksShown = "?";

    public HealthPage()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        Padding = new Thickness(24, 20, 16, 20);
        var head = Ui.Split(Ui.Title("Health"), Ui.Button("Send a test alert", _app.SendTestAlert)).Margin(0, 0, 0, 14);

        _progress.Style = Ui.Style("ThinBar");
        _run = Ui.Button("", RunCheck);
        var check = Ui.Card(Ui.Stack(
            Ui.Split(Ui.Text("Cooling check", 15, bold: true), Ui.Row(_checkState.Margin(0, 0, 12), _run)),
            Ui.Note("How much warmer the CPU gets than the air in the case, under the same load each time. It takes 10 minutes and never starts by itself.").Margin(0, 6),
            _progress.Margin(0, 10), _checkText.Margin(0, 6, 0, 6), _chart));

        var health = _app.Settings.Health;
        void Save(Action<HealthSettings> change)
        {
            _app.Monitor.Locked(() => { change(health); return 0; });
            _app.SaveSettings();
            ShowLimits();
        }
        FrameworkElement Option(string title, TextBlock detail, bool on, Action<bool> set) =>
            Ui.Split(Ui.Stack(Ui.Text(title), detail), Ui.Switch(title, on, set).Margin(10)).Margin(0, 9, 0, 9);
        TextBlock Small(string text) => Ui.Text(text, 12, "Muted");
        var limits = new Grid { Margin = new Thickness(0, 0, 0, 9) };
        var cpuLimit = Limit("CPU", health.CpuLimit, 70, 105, v => Save(h => h.CpuLimit = v));
        var gpuLimit = Limit("Graphics card", health.GpuLimit, 60, 100, v => Save(h => h.GpuLimit = v));
        limits.Children.Add(Ui.Stack(cpuLimit, gpuLimit));
        var options = Ui.Card(Ui.Stack(Ui.Text("Alerts", 15, bold: true),
            Option("Pump or fan stops", Small("Case pulses red, message on screen"), health.FanAlerts, v => Save(h => h.FanAlerts = v)), Ui.Line(),
            Option("Too hot", _limits, health.HeatAlerts, v => Save(h => h.HeatAlerts = v)), limits, Ui.Line(),
            Option("Drive needs attention", Small("Under 10% life, too hot or almost full"), health.DriveAlerts, v => Save(h => h.DriveAlerts = v)), Ui.Line(),
            Option("Cooling is getting worse", Small("When a check passes the line"), health.CoolingAlerts, v => Save(h => h.CoolingAlerts = v)), Ui.Line(),
            Option("Monthly reminder", Small("Asks if you want to run the check"), _app.Settings.CoolingReminder, v => { _app.Settings.CoolingReminder = v; _app.SaveSettings(); })));

        _copy = Ui.Button("Copy report", CopyReport);
        var crash = Ui.Card(Ui.Stack(Ui.Split(Ui.Text("Crash log", 15, bold: true), _copy), _crash.Margin(0, 6))).Margin(0, 14);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(320) });
        grid.Children.Add(Ui.Stack(_drives, check));
        grid.Children.Add(Ui.Stack(options, crash).Margin(14).At(column: 1));
        Content = Ui.Stack(head, _alerts, _setup, grid);
        // Two drives next to each other when there is room.
        _drives.SizeChanged += (_, e) => { if (e.WidthChanged) SizeDrives(); };
        ShowLimits();
        Refresh();
    }

    private static FrameworkElement Limit(string name, double value, double min, double max, Action<double> set)
    {
        var s = new ValueSlider { Label = name + " limit", Minimum = min, Maximum = max, SmallChange = 1, LargeChange = 5, Default = value, Format = "0", Unit = "°C", Value = value };
        s.Margin = new Thickness(0, 0, 0, 2);
        s.ValueChanged += (_, _) => set(Math.Round(s.Value));
        return s;
    }

    private void ShowLimits() => _limits.Text = $"CPU over {_app.Settings.Health.CpuLimit:0} °C, graphics card over {_app.Settings.Health.GpuLimit:0} °C";

    private void SizeDrives()
    {
        double w = _drives.ActualWidth;
        if (w < 50) return;
        int columns = w > 520 && _drives.Children.Count > 1 ? 2 : 1;
        foreach (Border b in _drives.Children) b.Width = Math.Floor(w / columns) - 14.0 * (columns - 1) / columns;
        for (int i = 0; i < _drives.Children.Count; i++) ((Border)_drives.Children[i]).Margin = new Thickness(0, 0, (i + 1) % columns == 0 ? 0 : 14, 14);
    }

    public void Refresh()
    {
        _setup.Refresh();
        ShowAlerts();
        ShowDrives();
        ShowCheck();
        ShowCrash();
    }

    private void ShowAlerts()
    {
        var active = _app.Monitor.ActiveAlerts.Select(a => (a.Title, a.Text)).ToList();
        if (_app.Settings.Health.CoolingAlerts && _app.Monitor.Locked(() => _app.Monitor.Cooling.NeedsCleaning))
            active.Add(($"Cooling is {_app.Monitor.Locked(() => _app.Monitor.Cooling.WarmerThanNew):0.0} °C warmer than when new, time to clean", "Dust is the usual cause. Clean the filters, then run the check again."));
        var key = string.Join("|", active);
        if (key == _alertsShown) return;
        _alertsShown = key;
        _alerts.Children.Clear();
        foreach (var (title, text) in active)
            _alerts.Children.Add(new Border
            {
                Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x3A, 0x2F, 0x17)), CornerRadius = new CornerRadius(12),
                Padding = new Thickness(16, 12, 16, 12), Margin = new Thickness(0, 0, 0, 12),
                Child = Ui.Row(Ui.Mark(false, 18), Ui.Stack(Ui.Text(title, 14, bold: true), Ui.Note(text)).Margin(14)),
            });
    }

    private string? _drivesShown;

    private void ShowDrives()
    {
        var drives = _app.Monitor.Now?.Drives ?? Array.Empty<DriveReading>();
        var active = _app.Monitor.ActiveAlerts.Where(a => a.Kind == AlertKind.Drive).ToList();
        var key = string.Join("|", drives) + "|" + string.Join("|", active.Select(a => a.Key));
        if (key == _drivesShown) return; // drives change twice a minute at most
        _drivesShown = key;
        _drives.Children.Clear();
        foreach (var d in drives)
        {
            var problem = active.FirstOrDefault(a => a.Kind == AlertKind.Drive && a.Key.EndsWith(":" + d.Id, StringComparison.Ordinal));
            var body = Ui.Stack(Ui.Split(Ui.Text(d.Name, 14, bold: true), Ui.Row(Ui.Mark(problem is null), Ui.Text(problem is null ? "Good" : "Look at this").Margin(6)).Margin(8)));
            void Line(string n, string v) => body.Children.Add(Ui.Split(Ui.Text(n, color: "Muted"), Ui.Text(v)).Margin(0, 8));
            if (d is { UsedPercent: { } used, TotalBytes: { } total })
            {
                Line("Space used", $"{Ui.Bytes(total * used / 100)} of {Ui.Bytes(total)}");
                body.Children.Add(new ProgressBar { Style = Ui.Style("ThinBar"), Value = used, Margin = new Thickness(0, 6, 0, 0) });
            }
            if (d.LifeLeft is { } life) Line("Life left", $"{life:0}%");
            if (d.WrittenBytes is { } written) Line("Written so far", Ui.Bytes(written));
            if (d.Temperature is { } t) Line("Temperature", $"{t:0} °C");
            _drives.Children.Add(Ui.Card(body));
        }
        SizeDrives();
    }

    private void RunCheck()
    {
        if (_app.Monitor.Check is { Running: true }) _app.Monitor.CancelCoolingCheck();
        else _app.StartCoolingCheck();
        ShowCheck();
    }

    private void ShowCheck()
    {
        var hub = _app.Monitor;
        var check = hub.Check;
        bool running = check is { Running: true };
        bool possible = hub.Now is { CpuTemp: not null, CaseTemp: not null };
        _run.Content = running ? "Stop" : "Run now, 10 min";
        _run.IsEnabled = running || possible;
        _run.ToolTip = possible || running ? null : "Needs the CPU and case temperature from the sensor helper";
        _progress.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        if (running)
        {
            _progress.Value = check!.Progress(DateTime.UtcNow);
            _checkState.Text = $"{Ui.Length(check.Left(DateTime.UtcNow))} left";
            _checkText.Text = check.Phase == CoolingPhase.Settling ? "Letting the CPU cool down first. Please don't use the PC for heavy work until this is done."
                : "The CPU is fully busy. You can stop at any time.";
            return;
        }
        var results = hub.Locked(() => hub.Cooling.Results.Select(r => (r.TimeUtc, Value: hub.Cooling.Comparable(r))).ToList());
        _checkState.Text = results.Count > 0 ? "Last run " + Ui.When(results[^1].TimeUtc) : "";
        _checkText.Text = check?.Problem is { } problem && problem != "Stopped." ? problem
            : results.Count == 0 ? "No check yet. The first one is what later ones are compared with." : _app.CoolingSummary() + ".";
        _chart.Visibility = results.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var key = results.Count + "|" + results.LastOrDefault().TimeUtc;
        if (key == _checksShown || results.Count == 0) return;
        _checksShown = key;
        var line = hub.Locked(() => hub.Cooling.CleanLine);
        _chart.Limit = line is { } l ? (l, $"Time to clean, {l:0.0} °C") : null;
        var span = results[^1].TimeUtc - results[0].TimeUtc;
        var pad = TimeSpan.FromDays(Math.Max(3, span.TotalDays * 0.04));
        _chart.Show(new[] { new ChartSeries("", Ui.Brush("CpuColor"), results) }, results[0].TimeUtc - pad, results[^1].TimeUtc + pad);
    }

    private void ShowCrash()
    {
        var report = _app.Monitor.Locked(() => _app.Monitor.Crashes.Reports.FirstOrDefault());
        var key = report?.TimeUtc.ToString("O") ?? "";
        if (key == _crashShown) return;
        _crashShown = key;
        _copy.Visibility = report is null ? Visibility.Collapsed : Visibility.Visible;
        _crash.Children.Clear();
        if (report is null)
        {
            _crash.Children.Add(Ui.Note("No unexpected restarts. If the PC ever freezes or restarts by itself, the last readings before it show up here."));
            return;
        }
        _crash.Children.Add(Ui.Text("Unexpected restart, " + Ui.When(report.TimeUtc), bold: true));
        _crash.Children.Add(Ui.Note("The last readings before it:").Margin(0, 4));
        if (report.Last.Count > 0)
        {
            var r = report.Last[^1];
            void Line(string n, string v) => _crash.Children.Add(Ui.Split(Ui.Text(n, color: "Muted"), Ui.Text(v)).Margin(0, 6));
            string Both(double? t, double? w) => t is null && w is null ? "–" : string.Join(", ", new[] { t is null ? null : $"{t:0} °C", w is null ? null : $"{w:0} W" }.OfType<string>());
            Line("CPU", Both(r.CpuTemp, r.CpuPower));
            Line("Graphics card", Both(r.GpuTemp, r.GpuPower));
            var health = _app.Settings.Health;
            var stopped = _app.Monitor.Locked(() => r.Fans.Where(f => health.KnownFans.Contains(f.Header) && f.Rpm < 60).Select(f => health.NameOf(f.Header)).ToList());
            Line("Fans", r.Fans.Count == 0 ? "–" : stopped.Count == 0 ? "All running" : string.Join(", ", stopped) + " stopped");
        }
        _crash.Children.Add(Ui.Note(report.Verdict).Margin(0, 10));
    }

    private void CopyReport()
    {
        var report = _app.Monitor.Locked(() => _app.Monitor.Crashes.Reports.FirstOrDefault());
        if (report is null) return;
        try
        {
            Clipboard.SetText(ReportText(report, _app.Settings.Health));
            _copy.Content = "Copied";
        }
        catch (Exception ex)
        {
            Log.Error("Copying the crash report", ex);
            _copy.Content = "Couldn't copy";
        }
    }

    public static string ReportText(CrashReport report, HealthSettings health)
    {
        var sb = new StringBuilder();
        var inv = CultureInfo.InvariantCulture;
        sb.AppendLine($"Control Center crash report: unexpected restart, last reading {report.TimeUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", inv)}");
        sb.AppendLine(report.Verdict);
        sb.AppendLine();
        string N(double? v, string unit) => v is { } d ? d.ToString("0", inv) + unit : "-";
        foreach (var r in report.Last)
            sb.AppendLine($"{r.TimeUtc.ToLocalTime().ToString("HH:mm:ss", inv)}  CPU {N(r.CpuTemp, " °C")} {N(r.CpuLoad, "%")} {N(r.CpuPower, " W")}  GPU {N(r.GpuTemp, " °C")} {N(r.GpuLoad, "%")} {N(r.GpuPower, " W")}  "
                          + string.Join(", ", r.Fans.Where(f => f.Rpm > 0 || health.KnownFans.Contains(f.Header)).Select(f => $"{health.NameOf(f.Header)} {f.Rpm.ToString("0", inv)}")));
        return sb.ToString();
    }
}
