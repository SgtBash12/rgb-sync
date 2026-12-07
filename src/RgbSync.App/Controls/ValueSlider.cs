using System;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace RgbSync.App.Controls;

/// <summary>
/// A slider with its name on the left and its current value on the right.
/// Double-click (or right-click → Reset) returns it to its default. Changes made from code do not raise <see cref="ValueChanged"/>.
/// </summary>
public sealed class ValueSlider : Grid
{
    private readonly TextBlock _label = new();
    private readonly TextBlock _value = new() { HorizontalAlignment = HorizontalAlignment.Right };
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
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        _label.SetResourceReference(StyleProperty, "Label");
        _label.Margin = new Thickness(0, 0, 0, 2);
        _value.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
        _value.Margin = new Thickness(8, 0, 0, 2);
        _help.SetResourceReference(StyleProperty, "HelpButton");
        _help.Click += (_, _) =>
            MessageBox.Show(Window.GetWindow(this), _help.ToolTip as string ?? "", Label, MessageBoxButton.OK, MessageBoxImage.Information);

        SetColumn(_help, 1);
        SetColumn(_value, 2);
        SetRow(_slider, 1);
        SetColumnSpan(_slider, 3);
        Children.Add(_label);
        Children.Add(_help);
        Children.Add(_value);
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
        set { _label.Text = value; AutomationProperties.SetName(_slider, value); }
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

    /// <summary>Shown value = Value × DisplayScale, formatted with <see cref="Format"/>, then <see cref="Unit"/>.</summary>
    public double DisplayScale { get; set; } = 1;
    public string Format { get; set; } = "0.00";
    public string Unit { get; set; } = "";
    /// <summary>Optional: replaces the formatted value text.</summary>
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
        _value.Text = Describe?.Invoke(_slider.Value)
            ?? (_slider.Value * DisplayScale).ToString(Format, CultureInfo.CurrentCulture) + Unit;
        AutomationProperties.SetItemStatus(_slider, _value.Text);
    }
}
