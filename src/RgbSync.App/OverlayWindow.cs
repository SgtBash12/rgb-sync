using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using RgbSync.Core.Monitoring;
using RgbSync.Core.Storage;

namespace RgbSync.App;

/// <summary>The small readout on the desktop. The mouse goes straight through it, so it is never in the way.</summary>
public sealed class OverlayWindow : Window
{
    private readonly Grid _rows = new();
    private string _shown = "";
    private OverlayCorner _corner;

    public OverlayWindow()
    {
        Title = "Control Center readings";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        Topmost = true;
        IsHitTestVisible = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        FontFamily = new FontFamily("Segoe UI");
        _rows.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _rows.ColumnDefinitions.Add(new ColumnDefinition { MinWidth = 76 });
        Content = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xE0, 0x17, 0x18, 0x1B)), CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 8, 12, 8), Child = _rows,
        };
        SourceInitialized += (_, _) => Ui.ClickThrough(this);
        SizeChanged += (_, _) => Place();
        SystemEvents.DisplaySettingsChanged += Displays;
        Closed += (_, _) => SystemEvents.DisplaySettingsChanged -= Displays;
    }

    private void Displays(object? sender, System.EventArgs e) => Dispatcher.BeginInvoke(Place);

    public OverlayCorner Corner
    {
        get => _corner;
        set { _corner = value; Place(); }
    }

    private void Place()
    {
        var a = SystemParameters.WorkArea;
        bool right = Corner is OverlayCorner.TopRight or OverlayCorner.BottomRight, top = Corner is OverlayCorner.TopRight or OverlayCorner.TopLeft;
        Left = right ? a.Right - ActualWidth - 14 : a.Left + 14;
        // Below the title bar of a maximised window, so its buttons stay visible.
        Top = top ? a.Top + 44 : a.Bottom - ActualHeight - 14;
    }

    public void Update(Readings? r)
    {
        var lines = new (string Name, string? Value)[]
        {
            ("CPU", r?.CpuTemp is { } c ? $"{c:0} °C" : r?.CpuLoad is { } cl ? $"{cl:0}%" : null),
            ("Graphics", r?.GpuTemp is { } g ? $"{g:0} °C" : null),
            ("Graphics load", r?.GpuLoad is { } gl ? $"{gl:0}%" : null),
            ("Fastest fan", r is { Fans.Count: > 0 } ? $"{r.Fans.Max(f => f.Rpm):#,0} rpm" : null),
            ("Power", r?.TotalPower is { } p ? $"{p:0} W" : null),
        }.Where(l => l.Value != null).ToList();
        if (lines.Count == 0) lines.Add(("No readings", ""));
        var text = string.Join("|", lines);
        if (text == _shown) return;
        _shown = text;
        _rows.Children.Clear();
        _rows.RowDefinitions.Clear();
        for (int i = 0; i < lines.Count; i++)
        {
            _rows.RowDefinitions.Add(new RowDefinition { Height = new GridLength(20) });
            _rows.Children.Add(Ui.Text(lines[i].Name, 13, "Muted").At(i));
            var v = Ui.Text(lines[i].Value!, 13, bold: true).At(i, 1);
            v.HorizontalAlignment = HorizontalAlignment.Right;
            _rows.Children.Add(v);
        }
    }
}
