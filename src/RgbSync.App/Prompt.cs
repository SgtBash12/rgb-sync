using System.Windows;
using System.Windows.Controls;

namespace RgbSync.App;

/// <summary>A small dark dialog that asks for one line of text.</summary>
public static class Prompt
{
    public static string? Ask(Window owner, string title, string message, string initial = "", string okText = "OK")
    {
        var res = Application.Current.Resources;
        var box = new TextBox { Text = initial, Width = 320, Margin = new Thickness(0, 8, 0, 14), MinHeight = 30 };
        var ok = new Button { Content = okText, IsDefault = true, Style = (Style)res["Primary"] };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Margin = new Thickness(0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 320 });
        panel.Children.Add(box);
        panel.Children.Add(buttons);

        var w = new Window
        {
            Owner = owner,
            Title = title,
            Content = panel,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            Background = (System.Windows.Media.Brush)res["Bg"],
            Foreground = (System.Windows.Media.Brush)res["Fg"],
            FontSize = 13,
        };
        ok.Click += (_, _) => w.DialogResult = true;
        w.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        return w.ShowDialog() == true ? box.Text.Trim() : null;
    }
}
