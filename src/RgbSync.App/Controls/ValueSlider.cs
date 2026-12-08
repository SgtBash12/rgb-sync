using System;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace RgbSync.App.Controls;

/// <summary>
/// A slider with its name on the left and a box on the right where the value can be typed.
/// Double-click (or right-click → Reset) returns it to its default. Changes made from code do not raise <see cref="ValueChanged"/>.
/// </summary>
public sealed class ValueSlider : Grid
{
    private readonly TextBlock _label = new();
    private readonly TextBox _box = new() { Width = 64, MinHeight = 26, Padding = new Thickness(4, 1, 4, 1), TextAlignment = TextAlignment.Right, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBlock _unit = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Slider _slider = new();
    private readonly Button _help = new() { Visibility = Visibility.Collapsed, Focusable = true };
    private bool _setting;

    public event EventHandler? ValueChanged;

    public ValueSlider()
    {
        Margin = new Thickness(0, 10, 0, 0);
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        _label.SetResourceReference(StyleProperty, "Label");
        _label.Margin = new Thickness(0, 0, 0, 2);
        _unit.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        _unit.Margin = new Thickness(6, 0, 0, 2);
        _box.Margin = new Thickness(8, 0, 0, 2);
        _box.ToolTip = "Type a value and press Enter";
        _box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Commit(); _box.SelectAll(); e.Handled = true; }
            else if (e.Key == Key.Escape) { UpdateText(); _box.SelectAll(); e.Handled = true; }
        };
        _box.LostKeyboardFocus += (_, _) => Commit();
        _box.GotKeyboardFocus += (_, _) => _box.SelectAll();
        _help.SetResourceReference(StyleProperty, "HelpButton");
        _help.Click += (_, _) =>
            MessageBox.Show(Window.GetWindow(this), _help.ToolTip as string ?? "", Label, MessageBoxButton.OK, MessageBoxImage.Information);

        SetColumn(_help, 1);
        SetColumn(_box, 3);
        SetColumn(_unit, 4);
        SetRow(_slider, 1);
        SetColumnSpan(_slider, 5);
        Children.Add(_label);
        Children.Add(_help);
        Children.Add(_box);
        Children.Add(_unit);
        Children.Add(_slider);

        _slider.ValueChanged += (_, _) =>
        {
            UpdateText();
            if (!_setting) ValueChanged?.Invoke(this, EventArgs.Empty);
        };
        _slider.MouseDoubleClick += (_, e) => { Reset(); e.Handled = true; };
        var reset = new MenuItem { Header = "Reset to default" };
        reset.Click += (_, _) => Reset();
        _slider.ContextMenu = new ContextMenu { Items = { reset } };
        _slider.ToolTip = "Double-click to reset";
    }

    public string Label
    {
        get => _label.Text;
        set { _label.Text = value; AutomationProperties.SetName(_slider, value); AutomationProperties.SetName(_box, value + ", value"); }
    }

    /// <summary>Text for the "?" button next to the label.</summary>
    public string? Help
    {
        get => _help.ToolTip as string;
        set
        {
            _help.ToolTip = value;
            _help.Visibility = string.IsNullOrEmpty(value) ? Visibility.Collapsed : Visibility.Visible;
            AutomationProperties.SetName(_help, "Help: " + Label);
            AutomationProperties.SetHelpText(_slider, value ?? "");
        }
    }

    public double Minimum { get => _slider.Minimum; set => _slider.Minimum = value; }
    public double Maximum { get => _slider.Maximum; set => _slider.Maximum = value; }
    public double SmallChange { get => _slider.SmallChange; set => _slider.SmallChange = value; }
    public double LargeChange { get => _slider.LargeChange; set => _slider.LargeChange = value; }
    public double Default { get; set; }

    /// <summary>The box shows Value × DisplayScale, formatted with <see cref="Format"/>; <see cref="Unit"/> follows it.</summary>
    public double DisplayScale { get; set; } = 1;
    public string Format { get; set; } = "0.00";
    public string Unit { get; set; } = "";
    /// <summary>Optional extra words after the unit, for example "(towards the front)".</summary>
    public Func<double, string>? Describe { get; set; }

    public double Value
    {
        get => _slider.Value;
        set
        {
            _setting = true;
            _slider.Value = value;
            _setting = false;
            UpdateText();
        }
    }

    public void Reset()
    {
        _slider.Value = Math.Clamp(Default, Minimum, Maximum);
    }

    public void Refresh() => UpdateText();

    private void UpdateText()
    {
        _box.Text = (_slider.Value * DisplayScale).ToString(Format, CultureInfo.CurrentCulture);
        var note = Describe?.Invoke(_slider.Value);
        _unit.Text = (Unit.Trim() + (string.IsNullOrEmpty(note) ? "" : " " + note)).Trim();
        AutomationProperties.SetItemStatus(_slider, _box.Text + " " + _unit.Text);
    }

    /// <summary>Takes the typed number (comma or point as decimal mark), clamps it to the range and applies it.</summary>
    private void Commit()
    {
        var text = _box.Text.Trim().TrimEnd('%', '°', '×', 's').Trim();
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out var shown)
            && !double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out shown))
        {
            UpdateText(); // not a number: show the current value again
            return;
        }
        double v = Math.Clamp(shown / (DisplayScale == 0 ? 1 : DisplayScale), Minimum, Maximum);
        if (Math.Abs(v - _slider.Value) < 1e-9) { UpdateText(); return; }
        _slider.Value = v; // raises ValueChanged like dragging does
        UpdateText();
    }
}
