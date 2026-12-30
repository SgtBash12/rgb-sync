using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;

namespace RgbSync.App;

/// <summary>Small building blocks for the pages that are made in code.</summary>
internal static class Ui
{
    public static Brush Brush(string key) => (Brush)Application.Current.FindResource(key);
    public static Style Style(string key) => (Style)Application.Current.FindResource(key);

    public static TextBlock Text(string text = "", double size = 13, string color = "Fg", bool bold = false) => new()
    {
        Text = text, FontSize = size, Foreground = Brush(color), FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
    };

    public static TextBlock Note(string text) => new() { Text = text, Foreground = Brush("Muted"), TextWrapping = TextWrapping.Wrap, FontSize = 13 };

    public static TextBlock Title(string text) => Text(text, 22, bold: true);

    public static T At<T>(this T e, int row = 0, int column = 0, int columnSpan = 1) where T : UIElement
    {
        Grid.SetRow(e, row);
        Grid.SetColumn(e, column);
        Grid.SetColumnSpan(e, columnSpan);
        return e;
    }

    public static T Margin<T>(this T e, double left, double top = 0, double right = 0, double bottom = 0) where T : FrameworkElement
    {
        e.Margin = new Thickness(left, top, right, bottom);
        return e;
    }

    public static Border Card(UIElement content, double padding = 16) => new()
    {
        Background = Brush("Panel"), CornerRadius = new CornerRadius(12), Padding = new Thickness(padding), Child = content,
    };

    public static StackPanel Stack(params UIElement[] children) => Fill(new StackPanel(), children);
    public static StackPanel Row(params UIElement[] children) => Fill(new StackPanel { Orientation = Orientation.Horizontal }, children);

    private static StackPanel Fill(StackPanel p, UIElement[] children)
    {
        foreach (var c in children) p.Children.Add(c);
        return p;
    }

    /// <summary>One line with something on the left and something on the right.</summary>
    public static DockPanel Split(UIElement left, UIElement right)
    {
        var d = new DockPanel();
        DockPanel.SetDock(right, Dock.Right);
        d.Children.Add(right);
        d.Children.Add(left);
        return d;
    }

    public static Button Button(string text, Action click, bool primary = false)
    {
        var b = new Button { Content = text, Style = Style(primary ? "Primary" : "BaseButton"), MinWidth = 0, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0) };
        b.Click += (_, _) => click();
        return b;
    }

    public static CheckBox Switch(string name, bool on, Action<bool> changed)
    {
        var s = new CheckBox { Style = Style("Switch"), IsChecked = on, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(s, name);
        s.Click += (_, _) => changed(s.IsChecked == true);
        return s;
    }

    public static TextBlock Link(string text, Action click)
    {
        var h = new Hyperlink(new Run(text)) { Foreground = Brush("Ice") };
        h.Click += (_, _) => click();
        return new TextBlock(h) { VerticalAlignment = VerticalAlignment.Center };
    }

    public static Border Line() => new() { Height = 1, Background = Brush("Grid") };

    /// <summary>A round tick, or a warning triangle.</summary>
    public static FrameworkElement Mark(bool good, double size = 16) => good
        ? Icon("M12 1a11 11 0 1 0 0 22a11 11 0 0 0 0-22z M7 12.5l3.5 3.5l6.5-7", size, Brush("Good"), "Good")
        : Icon("M12 2L23 21H1z M12 9v5 M12 17.4v.3", size, Brush("Warn"), "Warning");

    private static FrameworkElement Icon(string data, double size, Brush fill, string name)
    {
        // The outline is filled; the sign inside is drawn over it in the dark background colour.
        int cut = data.IndexOf("z ", StringComparison.Ordinal) + 1;
        var canvas = new Canvas { Width = 24, Height = 24 };
        canvas.Children.Add(new Path { Data = Geometry.Parse(data[..cut]), Fill = fill });
        canvas.Children.Add(new Path
        {
            Data = Geometry.Parse(data[cut..]), Stroke = Brush("Bg"), StrokeThickness = 2.6,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
        });
        var v = new Viewbox { Width = size, Height = size, Child = canvas, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(v, name);
        return v;
    }

    public static string Bytes(double bytes) => bytes >= 1e12 ? $"{bytes / 1e12:0.##} TB" : $"{bytes / 1e9:0} GB";
    public static string Or(double? v, string format, string unit) => v is { } d ? d.ToString(format) + unit : "–";

    /// <summary>"Today 14:51", "Yesterday 09:12" or "12 Jun 22:14".</summary>
    public static string When(DateTime utc)
    {
        var t = utc.ToLocalTime();
        var day = t.Date == DateTime.Today ? "Today" : t.Date == DateTime.Today.AddDays(-1) ? "Yesterday" : t.ToString("d MMM", System.Globalization.CultureInfo.InvariantCulture);
        return $"{day} {t:HH:mm}";
    }

    public static string Length(TimeSpan t) => t.TotalMinutes < 1 ? $"{t.TotalSeconds:0} s" : t.TotalHours < 1 ? $"{t.TotalMinutes:0} min" : $"{(int)t.TotalHours} h {t.Minutes:00}";

    /// <summary>Dark title bar to match the window (Windows 10 2004 and later).</summary>
    public static void DarkTitleBar(Window w)
    {
        int on = 1;
        try { DwmSetWindowAttribute(new WindowInteropHelper(w).EnsureHandle(), 20, ref on, sizeof(int)); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
    }

    /// <summary>Lets clicks go through a window and keeps it out of Alt+Tab.</summary>
    public static void ClickThrough(Window w)
    {
        const int exStyle = -20, transparent = 0x20, toolWindow = 0x80, noActivate = 0x08000000;
        var h = new WindowInteropHelper(w).Handle;
        SetWindowLong(h, exStyle, GetWindowLong(h, exStyle) | transparent | toolWindow | noActivate);
    }

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr window, int index, int value);
}
