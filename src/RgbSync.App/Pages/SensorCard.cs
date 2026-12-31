using System;
using System.Windows;
using System.Windows.Controls;

namespace RgbSync.App.Pages;

/// <summary>Says what is needed for the CPU, fan and drive readings, and disappears when everything works.</summary>
public sealed class SensorCard : Border
{
    private readonly App _app = App.Current;
    private readonly TextBlock _title = Ui.Text("", 14, bold: true), _text = Ui.Note("");
    private readonly Button _button;
    private App.SensorState _state;
    private bool _busy;
    private string? _result;

    public SensorCard()
    {
        Background = Ui.Brush("Panel");
        BorderBrush = Ui.Brush("Accent");
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(12);
        Padding = new Thickness(16);
        _title.TextWrapping = TextWrapping.Wrap;
        _button = Ui.Button("", Act, primary: true).Margin(0, 12);
        _button.HorizontalAlignment = HorizontalAlignment.Left;
        Child = Ui.Stack(_title, _text.Margin(0, 4), _button);
        Refresh();
    }

    public void Refresh()
    {
        var state = _app.Sensors;
        if (state != _state) _result = null;
        _state = state;
        Visibility = state == App.SensorState.Running ? Visibility.Collapsed : Visibility.Visible;
        (_title.Text, var text, var button) = state switch
        {
            App.SensorState.NotInstalled => ("Turn on all readings",
                "CPU temperature, fan speeds and drive health need a small helper with administrator rights. It only reads. Windows asks once.",
                SensorSetup.Available ? "Set it up" : null),
            App.SensorState.Outdated => ("The sensor helper needs an update", "This version of Control Center comes with a newer one. Windows asks once.", "Update it"),
            App.SensorState.NoDriver => ("One driver is missing",
                "CPU temperature and fan speeds are read through PawnIO, a signed driver that OpenRGB uses for the RAM lights too.", "Install PawnIO"),
            _ => ("Starting the sensor helper", "The readings appear here in a few seconds.", null),
        };
        _text.Text = _result ?? text;
        _button.Content = button;
        _button.Visibility = button is null ? Visibility.Collapsed : Visibility.Visible;
        _button.IsEnabled = !_busy;
    }

    private async void Act()
    {
        if (_state == App.SensorState.NoDriver)
        {
            _result = SensorSetup.InstallDriver();
            Refresh();
            return;
        }
        _busy = true;
        Refresh();
        try
        {
            _result = await SensorSetup.InstallAsync() ? null : "The administrator prompt was answered with No, so nothing was changed.";
            if (_result is null)
            {
                Log.Info("Sensor helper installed");
                await System.Threading.Tasks.Task.Run(SensorSetup.RunTask);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Sensor setup", ex);
            _result = ex.Message;
        }
        _busy = false;
        Refresh();
    }
}
