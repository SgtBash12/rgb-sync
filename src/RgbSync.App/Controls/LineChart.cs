using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace RgbSync.App.Controls;

public sealed record ChartSeries(string Name, Brush Color, IReadOnlyList<(DateTime Time, double Value)> Points);

/// <summary>
/// A line chart over time: thin lines, names at the line ends, shaded periods, gaps where nothing was measured, and the
/// exact values under the mouse. Charts that share a <see cref="Link"/> show the same moment.
/// </summary>
public sealed class LineChart : FrameworkElement
{
    private const double LeftPad = 44, TopPad = 8, BottomPad = 22;
    private static readonly Typeface Face = new("Segoe UI"), Bold = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    /// <summary>The moment under the mouse, shared by the charts of one page.</summary>
    public sealed class Link
    {
        private DateTime? _at;
        public DateTime? At
        {
            get => _at;
            set { if (_at == value) return; _at = value; Changed?.Invoke(); }
        }
        public event Action? Changed;
    }

    private IReadOnlyList<ChartSeries> _series = Array.Empty<ChartSeries>();
    private IReadOnlyList<(DateTime From, DateTime To)> _shades = Array.Empty<(DateTime, DateTime)>();
    private DateTime _from, _to;
    private readonly Link _link;

    public LineChart(Link? link = null)
    {
        _link = link ?? new Link();
        _link.Changed += InvalidateVisual;
        ClipToBounds = true;
    }

    public string Unit { get; init; } = "";
    /// <summary>Space on the right for the names of the lines.</summary>
    public double RightPad { get; init; } = 116;
    public bool ShowTimes { get; init; } = true;
    /// <summary>The axis starts at 0. Off for temperatures, where the interesting part is far above 0.</summary>
    public bool FromZero { get; init; } = true;
    public double MinimumRange { get; init; } = 10;
    /// <summary>A gap longer than this breaks the line: the PC was off.</summary>
    public TimeSpan Gap { get; set; } = TimeSpan.FromMinutes(1);
    public (double Value, string Name)? Limit { get; set; }
    public bool Markers { get; init; }

    public void Show(IReadOnlyList<ChartSeries> series, DateTime from, DateTime to, IReadOnlyList<(DateTime, DateTime)>? shades = null)
    {
        _series = series;
        _from = from;
        _to = to;
        _shades = shades ?? Array.Empty<(DateTime, DateTime)>();
        InvalidateVisual();
    }

    private FormattedText Label(string text, Brush brush, double size = 11, Typeface? face = null) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face ?? Face, size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    /// <summary>A step of 1, 2, 2.5 or 5 times a power of ten that gives at most <paramref name="count"/> lines.</summary>
    private static double Step(double range, int count)
    {
        double raw = range / count, p = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        foreach (var m in new[] { 1, 2, 2.5, 5, 10 }) if (m * p >= raw) return m * p;
        return 10 * p;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        // Without this only the lines would react to the mouse.
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
        double right = w - RightPad, bottom = h - (ShowTimes ? BottomPad : 6);
        if (right - LeftPad < 40 || bottom - TopPad < 30 || _to <= _from) return;
        Brush muted = Ui.Brush("Muted"), fg = Ui.Brush("Fg");

        var values = _series.SelectMany(s => s.Points).Select(p => p.Value).ToList();
        if (Limit is { } l0) values.Add(l0.Value);
        if (values.Count == 0)
        {
            var none = Label("No readings in this period yet", muted, 13);
            dc.DrawText(none, new Point(LeftPad, (h - none.Height) / 2));
            return;
        }
        double lo = FromZero ? 0 : values.Min(), hi = Math.Max(values.Max(), lo + 1);
        if (hi - lo < MinimumRange) { double mid = (hi + lo) / 2; if (FromZero) hi = MinimumRange; else { lo = mid - MinimumRange / 2; hi = mid + MinimumRange / 2; } }
        double step = Step(hi - lo, Math.Max(2, (int)((bottom - TopPad) / 34)));
        lo = Math.Floor(lo / step) * step;
        hi = Math.Ceiling(hi / step) * step;

        double X(DateTime t) => LeftPad + (right - LeftPad) * ((t - _from).TotalSeconds / (_to - _from).TotalSeconds);
        double Y(double v) => bottom - (bottom - TopPad) * ((v - lo) / (hi - lo));

        var shade = new SolidColorBrush(Color.FromArgb(40, 0x9C, 0xC8, 0xFF));
        foreach (var (a, b) in _shades)
        {
            double x1 = Math.Max(LeftPad, X(a)), x2 = Math.Min(right, X(b));
            if (x2 > x1) dc.DrawRectangle(shade, null, new Rect(x1, TopPad, Math.Max(1, x2 - x1), bottom - TopPad));
        }

        var grid = new Pen(Ui.Brush("Grid"), 1);
        for (double v = lo; v <= hi + step / 100; v += step)
        {
            double y = Math.Round(Y(v)) + 0.5;
            dc.DrawLine(grid, new Point(LeftPad, y), new Point(right, y));
            var t = Label(v.ToString("#,0.##", CultureInfo.InvariantCulture), muted);
            dc.DrawText(t, new Point(LeftPad - 8 - t.Width, y - t.Height / 2));
        }
        if (ShowTimes) DrawTimes(dc, X, bottom, right, muted);

        if (Limit is { } limit)
        {
            double y = Y(limit.Value);
            dc.DrawLine(new Pen(fg, 1) { DashStyle = new DashStyle(new double[] { 4, 3 }, 0) }, new Point(LeftPad, y), new Point(right, y));
            dc.DrawText(Label(limit.Name, muted), new Point(LeftPad + 4, y - 17));
        }

        var ends = new List<(double Y, string Name, Brush Color, double X)>();
        foreach (var s in _series)
        {
            if (s.Points.Count == 0) continue;
            var line = new StreamGeometry();
            using (var g = line.Open())
            {
                DateTime? last = null;
                foreach (var (t, v) in s.Points)
                {
                    var p = new Point(X(t), Y(v));
                    if (last is null || t - last > Gap) g.BeginFigure(p, false, false);
                    else g.LineTo(p, true, true);
                    last = t;
                }
            }
            line.Freeze();
            dc.PushClip(new RectangleGeometry(new Rect(LeftPad, 0, right - LeftPad + 6, h)));
            dc.DrawGeometry(null, new Pen(s.Color, 2) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, line);
            dc.Pop();
            var end = s.Points[^1];
            foreach (var p in Markers ? s.Points : new[] { end })
                dc.DrawEllipse(s.Color, new Pen(Ui.Brush("Panel"), 1.5), new Point(X(p.Time), Y(p.Value)), 4, 4);
            if (s.Name.Length > 0) ends.Add((Y(end.Value), s.Name, s.Color, X(end.Time)));
        }

        // Names at the line ends, pushed apart where lines end close together.
        double min = 0;
        double room = h - ends.Count * 15;
        foreach (var e in ends.OrderBy(e => e.Y))
        {
            double y = Math.Max(min, Math.Min(e.Y - 8, room));
            dc.DrawEllipse(e.Color, null, new Point(right + 12, y + 8), 3.5, 3.5);
            var t = Label(e.Name, fg, 12);
            t.MaxTextWidth = Math.Max(10, RightPad - 22);
            t.MaxLineCount = 1;
            t.Trimming = TextTrimming.CharacterEllipsis;
            dc.DrawText(t, new Point(right + 20, y));
            min = y + 15;
            room += 15;
        }

        if (_link.At is { } at && at >= _from && at <= _to) DrawHover(dc, at, X, Y, right, bottom, fg, muted);
    }

    private void DrawTimes(DrawingContext dc, Func<DateTime, double> x, double bottom, double right, Brush muted)
    {
        double hours = (_to - _from).TotalHours;
        int room = Math.Max(2, (int)((right - LeftPad) / 70));
        double[] steps = { 1 / 12.0, 1 / 6.0, 0.25, 0.5, 1, 2, 3, 4, 6, 12, 24, 48, 24 * 7, 24 * 14, 24 * 30, 24 * 61, 24 * 183 };
        double step = steps.FirstOrDefault(s => hours / s <= room, steps[^1]);
        var local = _from.ToLocalTime();
        var t = step >= 24 ? local.Date : local.Date.AddHours(Math.Floor(local.TimeOfDay.TotalHours / step) * step);
        for (; t <= _to.ToLocalTime(); t = t.AddHours(step))
        {
            double px = x(t.ToUniversalTime());
            if (px < LeftPad - 1) continue;
            var text = Label(t.ToString(step >= 24 ? "d MMM" : "HH:mm", CultureInfo.InvariantCulture), muted);
            dc.DrawText(text, new Point(Math.Min(px - text.Width / 2, right - text.Width / 2), bottom + 5));
        }
    }

    private void DrawHover(DrawingContext dc, DateTime at, Func<DateTime, double> x, Func<double, double> y, double right, double bottom, Brush fg, Brush muted)
    {
        var rows = new List<(string Name, string Value, Brush Color)>();
        DateTime shown = at;
        var limit = TimeSpan.FromTicks(Math.Max(Gap.Ticks, (_to - _from).Ticks / 60));
        foreach (var s in _series)
        {
            if (s.Points.Count == 0) continue;
            var p = s.Points.MinBy(p => Math.Abs((p.Time - at).Ticks));
            if ((p.Time - at).Duration() > limit) continue;
            shown = p.Time;
            rows.Add((s.Name, $"{p.Value.ToString(p.Value < 100 && Unit != "rpm" ? "0.0" : "#,0", CultureInfo.InvariantCulture)} {Unit}", s.Color));
            dc.DrawEllipse(s.Color, new Pen(fg, 1.5), new Point(x(p.Time), y(p.Value)), 4, 4);
        }
        double px = x(shown);
        dc.DrawLine(new Pen(muted, 1), new Point(px, TopPad), new Point(px, bottom));
        if (rows.Count == 0) return;

        var head = Label(Ui.When(shown), muted);
        var names = rows.Select(r => Label(r.Name, fg, 12)).ToList();
        var vals = rows.Select(r => Label(r.Value, fg, 12, Bold)).ToList();
        double nameWidth = names.Max(n => n.Width), width = Math.Max(head.Width, nameWidth + vals.Max(v => v.Width) + 32) + 20;
        double height = 14 + head.Height + rows.Count * 17;
        double left = px + 12 + width < right ? px + 12 : px - 12 - width;
        double top = Math.Clamp(TopPad + 2, 0, Math.Max(0, ActualHeight - height));
        dc.DrawRoundedRectangle(Ui.Brush("Input"), new Pen(Ui.Brush("Border"), 1), new Rect(left, top, width, height), 6, 6);
        dc.DrawText(head, new Point(left + 10, top + 6));
        for (int i = 0; i < rows.Count; i++)
        {
            double ry = top + 8 + head.Height + i * 17;
            dc.DrawEllipse(rows[i].Color, null, new Point(left + 14, ry + 8), 3.5, 3.5);
            dc.DrawText(names[i], new Point(left + 22, ry));
            dc.DrawText(vals[i], new Point(left + width - 10 - vals[i].Width, ry));
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        double x = e.GetPosition(this).X, right = ActualWidth - RightPad;
        if (x < LeftPad || x > right || right <= LeftPad) { _link.At = null; return; }
        _link.At = _from + (_to - _from) * ((x - LeftPad) / (right - LeftPad));
    }

    protected override void OnMouseLeave(MouseEventArgs e) => _link.At = null;
}

/// <summary>A tiny line without axes that shows where a value is heading.</summary>
public sealed class Sparkline : FrameworkElement
{
    private IReadOnlyList<double?> _values = Array.Empty<double?>();
    public Brush Color { get; init; } = Brushes.White;
    /// <summary>Smaller changes than this stay flat instead of looking dramatic.</summary>
    public double MinimumRange { get; init; } = 10;

    public void Show(IReadOnlyList<double?> values)
    {
        _values = values;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var v = _values.OfType<double>().ToList();
        if (v.Count < 2 || ActualWidth < 20) return;
        double lo = v.Min(), hi = v.Max(), w = ActualWidth - 10, h = ActualHeight - 10;
        if (hi - lo < MinimumRange) { double mid = (hi + lo) / 2; lo = mid - MinimumRange / 2; hi = mid + MinimumRange / 2; }
        Point At(int i, double value) => new(5 + w * i / (_values.Count - 1), 5 + h - h * (value - lo) / (hi - lo));
        var line = new StreamGeometry();
        Point end = default;
        using (var g = line.Open())
        {
            bool open = false;
            for (int i = 0; i < _values.Count; i++)
            {
                if (_values[i] is not { } value) { open = false; continue; }
                end = At(i, value);
                if (open) g.LineTo(end, true, true); else g.BeginFigure(end, false, false);
                open = true;
            }
        }
        line.Freeze();
        dc.DrawGeometry(null, new Pen(Color, 2) { LineJoin = PenLineJoin.Round }, line);
        dc.DrawEllipse(Color, null, end, 3.5, 3.5);
    }
}
