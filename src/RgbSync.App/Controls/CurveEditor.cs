using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using RgbSync.Core.Fans;

namespace RgbSync.App.Controls;

/// <summary>
/// A fan curve to change by dragging its points. Double-click the line adds a point, right-click removes one.
/// With the keyboard: arrows move the marked point, Page Up and Page Down mark another one, Insert adds, Delete removes.
/// </summary>
public sealed class CurveEditor : FrameworkElement
{
    private const double LeftPad = 48, TopPad = 14, RightPad = 14, BottomPad = 26, Reach = 14;
    private static readonly Typeface Face = new("Segoe UI"), Bold = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    private List<CurvePoint> _points = new();
    private int _marked, _drag = -1;
    private (double Temp, double Percent)? _now;
    private double _minimum, _noisyFrom, _noisyTo;

    public event Action<List<CurvePoint>>? Changed;

    public CurveEditor()
    {
        Focusable = true;
        FocusVisualStyle = null;
        Cursor = Cursors.Arrow;
        ClipToBounds = true;
        AutomationProperties.SetName(this, "Fan curve");
        GotKeyboardFocus += (_, _) => InvalidateVisual();
        LostKeyboardFocus += (_, _) => InvalidateVisual();
    }

    public void Show(IEnumerable<CurvePoint> points, double minimum, double noisyFrom, double noisyTo)
    {
        if (_drag < 0) _points = points.ToList();
        _marked = Math.Clamp(_marked, 0, Math.Max(0, _points.Count - 1));
        (_minimum, _noisyFrom, _noisyTo) = (minimum, noisyFrom, noisyTo);
        Describe();
        InvalidateVisual();
    }

    /// <summary>The temperature the fan reacts to and the speed it has.</summary>
    public void ShowNow((double, double)? now)
    {
        if (_now == now) return;
        _now = now;
        InvalidateVisual();
    }

    private Rect Plot => new(LeftPad, TopPad, Math.Max(1, ActualWidth - LeftPad - RightPad), Math.Max(1, ActualHeight - TopPad - BottomPad));
    private double X(double temp) => Plot.Left + Plot.Width * (temp - FanCurve.MinTemp) / (FanCurve.MaxTemp - FanCurve.MinTemp);
    private double Y(double percent) => Plot.Bottom - Plot.Height * percent / 100;
    private double TempAt(double x) => FanCurve.MinTemp + (x - Plot.Left) / Plot.Width * (FanCurve.MaxTemp - FanCurve.MinTemp);
    private double PercentAt(double y) => (Plot.Bottom - y) / Plot.Height * 100;

    private FormattedText Label(string text, Brush brush, double size = 12, Typeface? face = null) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face ?? Face, size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));
        var plot = Plot;
        if (plot.Width < 60 || plot.Height < 60 || _points.Count == 0) return;
        Brush muted = Ui.Brush("Muted"), fg = Ui.Brush("Fg"), blue = Ui.Brush("CpuColor");
        var grid = new Pen(Ui.Brush("Grid"), 1);
        for (int v = 0; v <= 100; v += 25)
        {
            double y = Math.Round(Y(v)) + 0.5;
            dc.DrawLine(grid, new Point(plot.Left, y), new Point(plot.Right, y));
            var t = Label($"{v}%", muted);
            dc.DrawText(t, new Point(plot.Left - 10 - t.Width, y - t.Height / 2));
        }
        for (double temp = FanCurve.MinTemp; temp < FanCurve.MaxTemp; temp += 10)
        {
            var t = Label($"{temp:0} °C", muted);
            dc.DrawText(t, new Point(X(temp) - t.Width / 2, plot.Bottom + 8));
        }
        if (_noisyTo > _noisyFrom)
        {
            var warn = ((SolidColorBrush)Ui.Brush("Warn")).Color;
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(50, warn.R, warn.G, warn.B)), null, new Rect(plot.Left, Y(_noisyTo), plot.Width, Y(_noisyFrom) - Y(_noisyTo)));
            var t = Label("Noisy, skipped", Ui.Brush("Warn"));
            dc.DrawText(t, new Point(plot.Left + 8, (Y(_noisyFrom) + Y(_noisyTo) - t.Height) / 2));
        }
        if (_minimum > 0)
        {
            double y = Y(_minimum);
            dc.DrawLine(new Pen(muted, 1) { DashStyle = new DashStyle(new double[] { 4, 3 }, 0) }, new Point(plot.Left, y), new Point(plot.Right, y));
            var t = Label($"Never slower than {_minimum:0}%", muted);
            dc.DrawText(t, new Point(plot.Right - t.Width - 4, y + 3));
        }

        // What the fan really gets: never under the minimum, and full speed from 95 °C.
        var line = new StreamGeometry();
        using (var g = line.Open())
        {
            g.BeginFigure(new Point(plot.Left, Y(Math.Max(_minimum, FanCurve.At(_points, FanCurve.MinTemp)))), false, false);
            for (double temp = FanCurve.MinTemp + 0.5; temp <= FanCurve.MaxTemp; temp += 0.5)
                g.LineTo(new Point(X(temp), Y(Math.Max(_minimum, FanCurve.At(_points, temp)))), true, true);
        }
        line.Freeze();
        dc.DrawGeometry(null, new Pen(blue, 2.5) { LineJoin = PenLineJoin.Round }, line);
        for (int i = 0; i < _points.Count; i++)
        {
            var p = new Point(X(_points[i].Temp), Y(_points[i].Percent));
            if (i == _marked && (IsKeyboardFocused || _drag == i)) dc.DrawEllipse(null, new Pen(Ui.Brush("FocusColor"), 2), p, 11, 11);
            dc.DrawEllipse(blue, new Pen(Ui.Brush("Panel"), 2), p, 7, 7);
        }
        if (_drag >= 0)
        {
            var d = _points[_drag];
            Bubble(dc, $"{d.Temp:0} °C, {d.Percent:0}%", X(d.Temp), Y(d.Percent) - 34, fg);
        }
        else if (_now is { } now && now.Temp is >= FanCurve.MinTemp - 15 and <= FanCurve.MaxTemp)
        {
            double x = X(Math.Max(now.Temp, FanCurve.MinTemp));
            dc.DrawLine(new Pen(fg, 1.5), new Point(x, plot.Top), new Point(x, plot.Bottom));
            dc.DrawEllipse(fg, new Pen(Ui.Brush("Panel"), 2), new Point(x, Y(Math.Clamp(now.Percent, 0, 100))), 6, 6);
            var t = Label($"Now {now.Temp:0} °C, {now.Percent:0}%", fg, 12.5, Bold);
            bool left = x + 10 + t.Width > plot.Right;
            dc.DrawText(t, new Point(left ? x - 10 - t.Width : x + 10, plot.Top + 4));
        }
    }

    private void Bubble(DrawingContext dc, string text, double x, double y, Brush fg)
    {
        var t = Label(text, fg, 12.5, Bold);
        double left = Math.Clamp(x - t.Width / 2 - 8, 0, Math.Max(0, ActualWidth - t.Width - 16)), top = Math.Max(0, y);
        dc.DrawRoundedRectangle(Ui.Brush("Input"), new Pen(Ui.Brush("Border"), 1), new Rect(left, top, t.Width + 16, t.Height + 6), 5, 5);
        dc.DrawText(t, new Point(left + 8, top + 3));
    }

    private int Hit(Point at)
    {
        int best = -1;
        double near = Reach;
        for (int i = 0; i < _points.Count; i++)
        {
            double d = (new Point(X(_points[i].Temp), Y(_points[i].Percent)) - at).Length;
            if (d < near) (near, best) = (d, i);
        }
        return best;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        var at = e.GetPosition(this);
        int hit = Hit(at);
        if (hit < 0 && e.ClickCount == 2)
        {
            Add(TempAt(at.X));
            return;
        }
        if (hit < 0) return;
        _marked = _drag = hit;
        CaptureMouse();
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var at = e.GetPosition(this);
        if (_drag < 0) { Cursor = Hit(at) >= 0 ? Cursors.Hand : Cursors.Arrow; return; }
        Move(_drag, TempAt(at.X), PercentAt(at.Y));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) => ReleaseMouseCapture();

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        if (_drag < 0) return;
        _drag = -1;
        InvalidateVisual();
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        int hit = Hit(e.GetPosition(this));
        if (hit >= 0) Remove(hit);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (_points.Count == 0) return;
        var p = _points[_marked];
        double step = Keyboard.Modifiers == ModifierKeys.Shift ? 5 : 1;
        switch (e.Key)
        {
            case Key.Left: Move(_marked, p.Temp - step, p.Percent); break;
            case Key.Right: Move(_marked, p.Temp + step, p.Percent); break;
            case Key.Up: Move(_marked, p.Temp, p.Percent + step); break;
            case Key.Down: Move(_marked, p.Temp, p.Percent - step); break;
            case Key.PageUp: _marked = Math.Min(_marked + 1, _points.Count - 1); Describe(); InvalidateVisual(); break;
            case Key.PageDown: _marked = Math.Max(_marked - 1, 0); Describe(); InvalidateVisual(); break;
            case Key.Insert: Add(_marked + 1 < _points.Count ? (p.Temp + _points[_marked + 1].Temp) / 2 : p.Temp - 5); break;
            case Key.Delete: Remove(_marked); break;
            default: return;
        }
        e.Handled = true;
    }

    /// <summary>Moves one point between its neighbours. Neighbours give way in height, so warmer never means slower.</summary>
    private void Move(int i, double temp, double percent)
    {
        double lo = i > 0 ? _points[i - 1].Temp + 1 : FanCurve.MinTemp, hi = i + 1 < _points.Count ? _points[i + 1].Temp - 1 : FanCurve.MaxTemp;
        percent = Math.Round(Math.Clamp(percent, _minimum, 100));
        _points[i] = new CurvePoint(Math.Round(Math.Clamp(temp, lo, Math.Max(lo, hi))), percent);
        for (int k = 0; k < i; k++) if (_points[k].Percent > percent) _points[k] = _points[k] with { Percent = percent };
        for (int k = i + 1; k < _points.Count; k++) if (_points[k].Percent < percent) _points[k] = _points[k] with { Percent = percent };
        Raise();
    }

    private void Add(double temp)
    {
        temp = Math.Round(Math.Clamp(temp, FanCurve.MinTemp, FanCurve.MaxTemp));
        if (_points.Count >= FanCurve.MaxPoints || _points.Any(p => Math.Abs(p.Temp - temp) < 1)) return;
        var added = new CurvePoint(temp, Math.Round(Math.Max(_minimum, temp > _points[^1].Temp ? _points[^1].Percent : FanCurve.At(_points, temp))));
        _points = _points.Append(added).OrderBy(p => p.Temp).ToList();
        _marked = _points.IndexOf(added);
        Raise();
    }

    private void Remove(int i)
    {
        if (_points.Count <= 2) return;
        _points.RemoveAt(i);
        _marked = Math.Clamp(_marked, 0, _points.Count - 1);
        Raise();
    }

    private void Raise()
    {
        Describe();
        InvalidateVisual();
        Changed?.Invoke(_points.ToList());
    }

    private void Describe()
    {
        if (_points.Count == 0) return;
        AutomationProperties.SetHelpText(this, $"Point {_marked + 1} of {_points.Count}: {_points[_marked].Temp:0} degrees, {_points[_marked].Percent:0} percent. "
            + "Arrows move it, Page Up and Page Down go to another point, Insert adds one, Delete removes it.");
    }
}
