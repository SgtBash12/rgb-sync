using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace RgbSync.App;

/// <summary>
/// A message in the bottom-right corner that doesn't take the keyboard away from what you're doing. Warnings stay until
/// they are answered, others leave after half a minute.
/// </summary>
public sealed class Toast : Window
{
    private static readonly List<Toast> Open = new();
    private DispatcherTimer? _timer;

    public static void Show(App app, string title, string text, bool warning, params (string Label, Action Do)[] actions)
    {
        if (app.IsExiting) return;
        // The same problem again replaces the old message.
        foreach (var old in Open.Where(t => t.Title == title).ToList()) old.Close();
        if (Open.Count >= 4) Open[0].Close();
        var toast = new Toast(title, text, warning, actions);
        Open.Add(toast);
        toast.Closed += (_, _) => { toast._timer?.Stop(); Open.Remove(toast); Arrange(); };
        toast.SizeChanged += (_, _) => Arrange();
        toast.Show();
        Arrange();
    }

    public static void CloseAll()
    {
        foreach (var t in Open.ToList()) t.Close();
    }

    private static void Arrange()
    {
        var area = SystemParameters.WorkArea;
        double bottom = area.Bottom - 12;
        foreach (var t in Open)
        {
            t.Left = area.Right - t.ActualWidth - 12;
            t.Top = bottom - t.ActualHeight;
            bottom = t.Top - 10;
        }
    }

    private Toast(string title, string text, bool warning, (string Label, Action Do)[] actions)
    {
        Title = title;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Width = 380;
        SizeToContent = SizeToContent.Height;
        FontFamily = new FontFamily("Segoe UI");

        var buttons = Ui.Row();
        bool first = true;
        foreach (var (label, action) in actions)
        {
            buttons.Children.Add(Ui.Button(label, () => { Close(); action(); }, primary: first).Margin(0, 0, 8));
            first = false;
        }
        if (actions.Length < 2) buttons.Children.Add(Ui.Button("Dismiss", Close));
        var head = Ui.Text(title, 14, bold: true);
        head.TextWrapping = TextWrapping.Wrap;
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var mark = Ui.Mark(!warning, 18).Margin(0, 1, 12);
        mark.VerticalAlignment = VerticalAlignment.Top;
        grid.Children.Add(mark);
        grid.Children.Add(Ui.Stack(head, Ui.Note(text).Margin(0, 4, 0, 12), buttons).At(column: 1));
        Content = new Border
        {
            Background = Ui.Brush("Panel"), BorderBrush = Ui.Brush("Border"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12), Padding = new Thickness(16), Child = grid,
        };
        if (warning) return;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _timer.Tick += (_, _) => { if (!IsMouseOver) Close(); };
        _timer.Start();
    }
}
