using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using RgbSync.Core.Effects;
using RgbSync.Core.Engine;
using RgbSync.Core.Inputs;
using RgbSync.Core.Model;
using RgbSync.Core.Storage;
using Forms = System.Windows.Forms;

namespace RgbSync.App;

public partial class MainWindow : Window
{
    private const string SkipSlot = "(no fan here / skip)";
    private const double MapScale = 460, MapOffset = 20;

    private readonly App _app = App.Current;
    private readonly DispatcherTimer _previewTimer;
    private readonly ObservableCollection<KeyframeRow> _keyframes = new();
    private readonly ObservableCollection<AutoProfileRule> _autoRules = new();
    private readonly List<Ellipse> _dots = new();
    private IReadOnlyList<LedPoint>? _drawnPoints;
    private bool _loading;
    private bool _dirty;

    // Fan identify state
    private RgbDevice? _zoneDevice;
    private RgbZone? _zone;
    private List<string?> _chunkSlots = new();
    private int _chunk;

    public MainWindow()
    {
        InitializeComponent();

        TypeBox.ItemsSource = Enum.GetValues<EffectType>();
        ScreenModeBox.ItemsSource = Enum.GetValues<ScreenMode>();
        MetricBox.ItemsSource = Enum.GetValues<MetricKind>();
        AutoGrid.ItemsSource = _autoRules;
        FpsBox.ItemsSource = new[] { 15, 20, 30, 45, 60 };
        SlotBox.ItemsSource = new[] { SkipSlot }.Concat(DefaultLayout.Slots.Select(s => s.Name)).ToList();
        KeyframeGrid.ItemsSource = _keyframes;
        VersionText.Text = $"RgbSync {typeof(App).Assembly.GetName().Version?.ToString(3)} · settings in {_app.Store.Folder}";

        LoadProfileList();
        LoadEffectIntoControls(_app.CurrentEffect);
        LoadSettingsIntoControls();
        RefreshDevices();
        DrawCase();

        _app.Engine.StatusChanged += Engine_StatusChanged;
        _app.Engine.Connected += Engine_Connected;
        StatusText.Text = _app.Engine.Status;

        _previewTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
        _previewTimer.Tick += (_, _) => { DrawPreview(); UpdateMetricNow(); };
        _previewTimer.Start();

        Closing += MainWindow_Closing;
    }

    // ---------- window lifetime ----------

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (_dirty && !_app.IsExiting)
        {
            var r = MessageBox.Show(this, $"Save changes to \"{_app.Settings.ActiveProfile}\"?", "RgbSync",
                MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (r == MessageBoxResult.Cancel) { e.Cancel = true; return; }
            if (r == MessageBoxResult.Yes) SaveCurrentProfile(_app.Settings.ActiveProfile);
            else _app.LoadProfile(_app.Settings.ActiveProfile);
        }
        StopIdentify();
        _previewTimer.Stop();
        _app.Engine.StatusChanged -= Engine_StatusChanged;
        _app.Engine.Connected -= Engine_Connected;
        // Closing the window keeps RgbSync running in the tray.
    }

    private void Engine_StatusChanged(object? sender, string status) =>
        Dispatcher.BeginInvoke(() => StatusText.Text = status);

    private void Engine_Connected(object? sender, IReadOnlyList<RgbDevice> devices) =>
        Dispatcher.BeginInvoke(RefreshDevices);

    public void OnProfileLoadedElsewhere()
    {
        LoadProfileList();
        LoadEffectIntoControls(_app.CurrentEffect);
        SetDirty(false);
    }

    public void OnPausedChanged() => PauseBox.IsChecked = _app.Engine.Paused;

    // ---------- profiles ----------

    private void LoadProfileList()
    {
        _loading = true;
        ProfileBox.ItemsSource = _app.Store.ListProfiles();
        AutoProfileColumn.ItemsSource = _app.Store.ListProfiles();
        ProfileBox.SelectedItem = _app.Settings.ActiveProfile;
        _loading = false;
    }

    private void ProfileBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || ProfileBox.SelectedItem is not string name || name == _app.Settings.ActiveProfile) return;
        if (_dirty)
        {
            var r = MessageBox.Show(this, $"Discard unsaved changes to \"{_app.Settings.ActiveProfile}\"?", "RgbSync",
                MessageBoxButton.OKCancel, MessageBoxImage.Question);
            if (r != MessageBoxResult.OK)
            {
                _loading = true;
                ProfileBox.SelectedItem = _app.Settings.ActiveProfile;
                _loading = false;
                return;
            }
        }
        _app.LoadProfile(name);
    }

    private void SaveProfile_Click(object sender, RoutedEventArgs e) => SaveCurrentProfile(_app.Settings.ActiveProfile);

    private void SaveAsProfile_Click(object sender, RoutedEventArgs e)
    {
        var name = NewProfileName.Text.Trim();
        if (!SettingsStore.IsValidProfileName(name))
        {
            MessageBox.Show(this, "Type a name for the new profile first (letters, numbers and spaces work best).", "RgbSync");
            return;
        }
        SaveCurrentProfile(name);
        NewProfileName.Text = "";
    }

    private void SaveCurrentProfile(string name)
    {
        var effect = ReadEffectFromControls();
        _app.Store.SaveProfile(name, effect);
        _app.Settings.ActiveProfile = name;
        _app.ApplyEffect(effect);
        _app.SaveSettings();
        LoadProfileList();
        SetDirty(false);
    }

    private void DeleteProfile_Click(object sender, RoutedEventArgs e)
    {
        var name = _app.Settings.ActiveProfile;
        var profiles = _app.Store.ListProfiles();
        if (profiles.Count <= 1)
        {
            MessageBox.Show(this, "You need at least one profile.", "RgbSync");
            return;
        }
        if (MessageBox.Show(this, $"Delete the profile \"{name}\"?", "RgbSync", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        _app.Store.DeleteProfile(name);
        _dirty = false;
        _app.LoadProfile(_app.Store.ListProfiles().First());
    }

    private void SetDirty(bool dirty)
    {
        _dirty = dirty;
        DirtyText.Visibility = dirty ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------- effect editor ----------

    private void LoadEffectIntoControls(EffectSettings s)
    {
        _loading = true;
        TypeBox.SelectedItem = s.Type;
        ColorsBox.Text = string.Join(", ", s.Colors);
        SpeedSlider.Value = s.Speed;
        ScaleSlider.Value = s.Scale;
        DirectionSlider.Value = s.Direction;
        TailSlider.Value = s.TailLength;
        LoopSlider.Value = s.LoopBlend;
        ScreenModeBox.SelectedItem = s.ScreenMode;
        SmoothingSlider.Value = s.Smoothing;
        SaturationSlider.Value = s.Saturation;
        MetricBox.SelectedItem = s.Metric;
        MetricMinSlider.Value = s.MetricMin;
        MetricMaxSlider.Value = s.MetricMax;
        _keyframes.Clear();
        foreach (var k in s.Keyframes)
            _keyframes.Add(new KeyframeRow { Time = k.Time, Colors = string.Join(", ", k.Colors) });
        _loading = false;
        UpdateEditorLabels(s);
    }

    private EffectSettings ReadEffectFromControls() => new()
    {
        Type = TypeBox.SelectedItem is EffectType t ? t : EffectType.Static,
        Colors = SplitColors(ColorsBox.Text),
        Speed = Math.Round(SpeedSlider.Value, 3),
        Scale = Math.Round(ScaleSlider.Value, 3),
        Direction = Math.Round(DirectionSlider.Value),
        TailLength = Math.Round(TailSlider.Value, 3),
        LoopBlend = Math.Round(LoopSlider.Value, 2),
        ScreenMode = ScreenModeBox.SelectedItem is ScreenMode sm ? sm : ScreenMode.Map,
        Smoothing = Math.Round(SmoothingSlider.Value, 2),
        Saturation = Math.Round(SaturationSlider.Value, 2),
        Metric = MetricBox.SelectedItem is MetricKind mk ? mk : MetricKind.GpuTemperature,
        MetricMin = Math.Round(MetricMinSlider.Value),
        MetricMax = Math.Round(MetricMaxSlider.Value),
        Keyframes = _keyframes
            .Where(k => k.Time >= 0)
            .Select(k => new Keyframe { Time = k.Time, Colors = SplitColors(k.Colors) })
            .ToList(),
    };

    private static List<string> SplitColors(string? text) =>
        (text ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(c => Rgb.TryParse(c, out var rgb) ? rgb.ToHex() : null)
            .OfType<string>()
            .ToList();

    private void Setting_Changed(object sender, RoutedEventArgs e) => EditorChanged();

    private void EditorChanged()
    {
        if (_loading || !IsInitialized) return;
        var effect = ReadEffectFromControls();
        _app.ApplyEffect(effect);
        UpdateEditorLabels(effect);
        SetDirty(true);
    }

    private void UpdateEditorLabels(EffectSettings s)
    {
        if (BrightnessLabel is null) return;
        var t = s.Type;
        TypeHelp.Text = t switch
        {
            EffectType.Static => "One colour on everything.",
            EffectType.Gradient => "A still gradient across the case.",
            EffectType.Wave => "Your colours flow across the whole case, from part to part.",
            EffectType.Rainbow => "A rainbow sweeping across the case.",
            EffectType.Breathing => "Everything fades in and out together, a new colour each breath.",
            EffectType.ColorCycle => "The whole case fades through your colours in sync.",
            EffectType.Spin => "A comet spins around every fan and the pump, on top of a slow colour wave.",
            EffectType.Keyframes => "Your own pattern: set colours at points in time and the case blends between them.",
            EffectType.Screen => "The case follows what is on your main screen.",
            EffectType.Monitor => "The case colour follows GPU temperature, GPU load or CPU load.",
            _ => "",
        };
        ColorsPanel.Visibility = Show(t is not (EffectType.Rainbow or EffectType.Keyframes or EffectType.Screen));
        ScreenPanel.Visibility = Show(t == EffectType.Screen);
        MonitorPanel.Visibility = Show(t == EffectType.Monitor);
        SpeedPanel.Visibility = Show(t is EffectType.Wave or EffectType.Rainbow or EffectType.Breathing or EffectType.ColorCycle or EffectType.Spin);
        ScalePanel.Visibility = Show(t is EffectType.Gradient or EffectType.Wave or EffectType.Rainbow or EffectType.Spin or EffectType.Keyframes);
        DirectionPanel.Visibility = Show(t is EffectType.Gradient or EffectType.Wave or EffectType.Rainbow or EffectType.Spin or EffectType.Keyframes);
        TailPanel.Visibility = Show(t == EffectType.Spin);
        KeyframePanel.Visibility = Show(t == EffectType.Keyframes);

        SpeedLabel.Text = t == EffectType.Spin
            ? $"Speed: {s.Speed:0.00} turns per second"
            : $"Speed: {s.Speed:0.00} cycles per second";
        ScaleLabel.Text = $"Size: palette repeats {s.Scale:0.00}× across the case";
        DirectionLabel.Text = $"Direction: {s.Direction:0}° ({DirectionName(s.Direction)})";
        TailLabel.Text = $"Tail length: {s.TailLength * 100:0}% of the ring";
        LoopLabel.Text = $"Blend from last keyframe back to first: {s.LoopBlend:0.0} s";
        SmoothingLabel.Text = $"Smoothing: {s.Smoothing * 100:0}% (higher is calmer)";
        SaturationLabel.Text = $"Colour boost: {s.Saturation:0.00}×";
        string unit = s.Metric == MetricKind.GpuTemperature ? "°C" : "%";
        MetricMinLabel.Text = $"First colour at: {s.MetricMin:0} {unit}";
        MetricMaxLabel.Text = $"Last colour at: {s.MetricMax:0} {unit}";
        BrightnessLabel.Text = $"Brightness: {_app.Engine.Brightness * 100:0}%";

        Swatches.ItemsSource = s.Colors
            .Select(c => Rgb.TryParse(c, out var rgb) ? new SolidColorBrush(Color.FromRgb(rgb.R, rgb.G, rgb.B)) : null)
            .OfType<SolidColorBrush>()
            .ToList();
    }

    private void UpdateMetricNow()
    {
        if (MonitorPanel.Visibility != Visibility.Visible || MetricBox.SelectedItem is not MetricKind mk) return;
        var v = _app.Metrics.Read(mk);
        MetricNowText.Text = v is null
            ? "Now: no reading yet (for GPU values the NVIDIA driver must be installed)"
            : $"Now: {v:0} {(mk == MetricKind.GpuTemperature ? "°C" : "%")}";
    }

    public void OnBrightnessChangedElsewhere()
    {
        _loading = true;
        BrightnessSlider.Value = _app.Engine.Brightness;
        _loading = false;
        BrightnessLabel.Text = $"Brightness: {_app.Engine.Brightness * 100:0}%";
    }

    private static Visibility Show(bool b) => b ? Visibility.Visible : Visibility.Collapsed;

    private static string DirectionName(double deg)
    {
        string[] names = { "towards the front", "front and down", "downwards", "rear and down", "towards the rear", "rear and up", "upwards", "front and up" };
        return names[(int)Math.Round(((deg % 360) + 360) % 360 / 45.0) % 8];
    }

    private void PickColor_Click(object sender, RoutedEventArgs e)
    {
        using var dlg = new Forms.ColorDialog { FullOpen = true };
        if (dlg.ShowDialog() != Forms.DialogResult.OK) return;
        var hex = new Rgb(dlg.Color.R, dlg.Color.G, dlg.Color.B).ToHex();
        ColorsBox.Text = string.IsNullOrWhiteSpace(ColorsBox.Text) ? hex : ColorsBox.Text.TrimEnd(' ', ',') + ", " + hex;
    }

    private void KeyframeGrid_CellEditEnding(object? sender, DataGridCellEditEndingEventArgs e) =>
        Dispatcher.BeginInvoke(EditorChanged, DispatcherPriority.Background);

    private void KeyframeGrid_RowEditEnding(object? sender, DataGridRowEditEndingEventArgs e) =>
        Dispatcher.BeginInvoke(EditorChanged, DispatcherPriority.Background);

    private void Brightness_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || !IsInitialized) return;
        _app.Engine.Brightness = BrightnessSlider.Value;
        BrightnessLabel.Text = $"Brightness: {BrightnessSlider.Value * 100:0}%";
        _app.SaveSettings();
    }

    private void PauseBox_Click(object sender, RoutedEventArgs e) => _app.SetPaused(PauseBox.IsChecked == true);

    // ---------- settings ----------

    private void LoadSettingsIntoControls()
    {
        _loading = true;
        BrightnessSlider.Value = _app.Engine.Brightness;
        PauseBox.IsChecked = _app.Engine.Paused;
        AutostartBox.IsChecked = Startup.IsEnabled;
        MinimizedBox.IsChecked = _app.Settings.StartMinimized;
        FpsBox.SelectedItem = _app.Engine.Fps;
        FallbackBox.Text = _app.Engine.FallbackColor.ToHex();
        OpenRgbPathBox.Text = _app.Settings.OpenRgbPath;
        SafeBox.IsChecked = _app.Engine.SafeTransitions;
        NightBox.IsChecked = _app.Settings.NightEnabled;
        NightStartBox.Text = _app.Settings.NightStart;
        NightEndBox.Text = _app.Settings.NightEnd;
        NightLevelSlider.Value = _app.Settings.NightBrightness;
        NightLevelLabel.Text = $"Night brightness: {_app.Settings.NightBrightness * 100:0}%";
        LockBox.IsChecked = _app.Settings.OffWhenLocked;
        _autoRules.Clear();
        foreach (var r in _app.Settings.AutoProfiles)
            _autoRules.Add(new AutoProfileRule { Program = r.Program, Profile = r.Profile, Enabled = r.Enabled });
        AlertsBox.IsChecked = _app.Settings.AlertsEnabled;
        HotkeysBox.IsChecked = _app.Settings.HotkeysEnabled;
        HotkeyStatusText.Text = _app.HotkeyStatus;
        _loading = false;
        BrightnessLabel.Text = $"Brightness: {_app.Engine.Brightness * 100:0}%";
    }

    private void SafeBox_Click(object sender, RoutedEventArgs e)
    {
        if (SafeBox.IsChecked != true)
        {
            var r = MessageBox.Show(this,
                "Without soft transitions, effects can change instantly and some settings can make the lights flash quickly. " +
                "Fast flashing can trigger seizures in people with photosensitive epilepsy. Turn soft transitions off?",
                "RgbSync", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
            if (r != MessageBoxResult.OK) { SafeBox.IsChecked = true; return; }
        }
        _app.Engine.SafeTransitions = SafeBox.IsChecked == true;
        _app.SaveSettings();
    }

    private void Night_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _app.Settings.NightEnabled = NightBox.IsChecked == true;
        _app.Settings.OffWhenLocked = LockBox.IsChecked == true;
        foreach (var (box, apply) in new (TextBox, Action<string>)[]
                 {
                     (NightStartBox, v => _app.Settings.NightStart = v),
                     (NightEndBox, v => _app.Settings.NightEnd = v),
                 })
        {
            if (TimeOnly.TryParse(box.Text, CultureInfo.InvariantCulture, out var time)) apply(time.ToString("HH:mm", CultureInfo.InvariantCulture));
        }
        NightStartBox.Text = _app.Settings.NightStart;
        NightEndBox.Text = _app.Settings.NightEnd;
        _app.UpdateBrightnessFactor();
        _app.SaveSettings();
    }

    private void NightLevel_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || !IsInitialized) return;
        _app.Settings.NightBrightness = Math.Round(NightLevelSlider.Value, 2);
        NightLevelLabel.Text = $"Night brightness: {_app.Settings.NightBrightness * 100:0}%";
        _app.UpdateBrightnessFactor();
        _app.SaveSettings();
    }

    private void SaveAutoRules_Click(object sender, RoutedEventArgs e)
    {
        AutoGrid.CommitEdit(DataGridEditingUnit.Row, true);
        _app.Settings.AutoProfiles = _autoRules
            .Where(r => !string.IsNullOrWhiteSpace(r.Program) && !string.IsNullOrWhiteSpace(r.Profile))
            .Select(r => new AutoProfileRule { Program = r.Program.Trim(), Profile = r.Profile, Enabled = r.Enabled })
            .ToList();
        _app.SaveSettings();
        MessageBox.Show(this, $"Saved {_app.Settings.AutoProfiles.Count} rule(s).", "RgbSync");
    }

    private void AlertsBox_Click(object sender, RoutedEventArgs e)
    {
        _app.Settings.AlertsEnabled = AlertsBox.IsChecked == true;
        _app.SaveSettings();
    }

    private void BlenderAddon_Click(object sender, RoutedEventArgs e)
    {
        var path = _app.ExportBlenderAddon();
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
    }

    private void TestAlert_Click(object sender, RoutedEventArgs e)
    {
        var failed = (sender as FrameworkElement)?.Tag as string == "failed";
        _app.Engine.Flash(failed ? new Rgb(255, 30, 0) : new Rgb(0, 255, 90), 3);
    }

    private void HotkeysBox_Click(object sender, RoutedEventArgs e)
    {
        _app.Settings.HotkeysEnabled = HotkeysBox.IsChecked == true;
        _app.ApplyHotkeys();
        HotkeyStatusText.Text = _app.HotkeyStatus;
        _app.SaveSettings();
    }

    private void AutostartBox_Click(object sender, RoutedEventArgs e) => Startup.SetEnabled(AutostartBox.IsChecked == true);

    private void MinimizedBox_Click(object sender, RoutedEventArgs e)
    {
        _app.Settings.StartMinimized = MinimizedBox.IsChecked == true;
        _app.SaveSettings();
    }

    private void FpsBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || FpsBox.SelectedItem is not int fps) return;
        _app.Engine.Fps = fps;
        _app.SaveSettings();
    }

    private void FallbackBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (Rgb.TryParse(FallbackBox.Text, out var c))
        {
            _app.Engine.FallbackColor = c;
            _app.SaveSettings();
        }
        FallbackBox.Text = _app.Engine.FallbackColor.ToHex();
    }

    private void OpenRgbPathBox_LostFocus(object sender, RoutedEventArgs e)
    {
        _app.Settings.OpenRgbPath = OpenRgbPathBox.Text.Trim().Trim('"');
        _app.SaveSettings();
    }

    private void BrowseOpenRgb_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "OpenRGB|OpenRGB.exe|Programs|*.exe", Title = "Find OpenRGB.exe" };
        if (dlg.ShowDialog(this) != true) return;
        OpenRgbPathBox.Text = dlg.FileName;
        _app.Settings.OpenRgbPath = dlg.FileName;
        _app.SaveSettings();
    }

    private void CreateOpenRgbTask_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            bool ok = Startup.CreateOpenRgbTask(_app.Settings.OpenRgbPath, _app.Settings.OpenRgbPort);
            MessageBox.Show(this, ok
                    ? $"Done. Windows will start OpenRGB at sign-in (task \"{Startup.OpenRgbTaskName}\"), and the firewall rule \"{Startup.FirewallRuleName}\" keeps other devices on the network away from OpenRGB."
                    : "Windows did not finish the setup. Did you accept the administrator prompt?",
                "RgbSync");
        }
        catch (System.ComponentModel.Win32Exception)
        {
            MessageBox.Show(this, "The administrator prompt was cancelled, so nothing was changed.", "RgbSync");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "RgbSync");
        }
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_app.Store.Folder}\"") { UseShellExecute = true });

    // ---------- devices ----------

    private void RefreshDevices()
    {
        var devices = _app.Engine.Devices;
        var rows = _app.Engine.ReadLayout(layout => devices.Select(d =>
        {
            var dl = layout.Find(d.Name, d.Location);
            return new DeviceRow(d, dl?.Enabled ?? true);
        }).ToList());
        DeviceList.ItemsSource = rows;

        var zones = devices
            .SelectMany(d => d.Zones.Where(z => z.Resizable).Select(z => new ZoneItem(d, z)))
            .ToList();
        var prevZone = (ZoneBox.SelectedItem as ZoneItem)?.Key;
        ZoneBox.ItemsSource = zones;
        ZoneBox.SelectedItem = zones.FirstOrDefault(z => z.Key == prevZone) ?? zones.FirstOrDefault();

        var prevDev = (GroupDeviceBox.SelectedItem as RgbDevice)?.Index;
        GroupDeviceBox.ItemsSource = devices;
        GroupDeviceBox.SelectedItem = devices.FirstOrDefault(d => d.Index == prevDev) ?? devices.FirstOrDefault();
    }

    private void DeviceEnabled_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not DeviceRow row) return;
        _app.Engine.EditLayout(layout =>
        {
            var dl = layout.Find(row.Device.Name, row.Device.Location);
            if (dl != null) dl.Enabled = row.Enabled;
        });
        _app.SaveSettings();
    }

    // ---------- fan identify ----------

    private int PerFan => int.TryParse(PerFanBox?.Text, out var n) && n > 0 && n <= 64 ? n : DefaultLayout.LedsPerFan;

    private void ZoneBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => LoadZone();

    private void PerFanBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (IsInitialized) LoadZone();
    }

    private void LoadZone()
    {
        if (ZoneBox.SelectedItem is not ZoneItem item)
        {
            _zoneDevice = null;
            _zone = null;
            ChunkText.Text = "No resizable ARGB headers found.";
            return;
        }
        _zoneDevice = item.Device;
        _zone = item.Zone;
        ZoneSizeBox.Text = _zone.LedCount.ToString(CultureInfo.InvariantCulture);
        _chunkSlots = _app.Engine.ReadLayout(layout =>
        {
            var dl = layout.Find(item.Device.Name, item.Device.Location);
            return dl == null ? new List<string?>() : ChainMapper.Current(dl, item.Zone, PerFan);
        });
        int chunks = ChainMapper.ChunkCount(_zone, PerFan);
        while (_chunkSlots.Count < chunks) _chunkSlots.Add(null);
        _chunk = 0;
        ShowChunk();
    }

    private void ShowChunk()
    {
        if (_zone is null || _zoneDevice is null) return;
        int chunks = ChainMapper.ChunkCount(_zone, PerFan);
        if (chunks == 0)
        {
            ChunkText.Text = "This header has 0 LEDs. Set the number of LEDs first.";
            return;
        }
        _chunk = Math.Clamp(_chunk, 0, chunks - 1);
        var (start, count) = ChainMapper.Chunk(_zone, PerFan, _chunk);
        ChunkText.Text = $"Fan {_chunk + 1} of {chunks} on {_zone.Name} (LEDs {start - _zone.Start + 1}–{start - _zone.Start + count})";
        _loading = true;
        SlotBox.SelectedItem = _chunkSlots[_chunk] ?? SkipSlot;
        _loading = false;
        if (IdentifyToggle.IsChecked == true)
            _app.Engine.SetIdentify(new IdentifyTarget(_zoneDevice.Index, start, count, Rgb.White));
    }

    private void PrevChunk_Click(object sender, RoutedEventArgs e) { _chunk--; ShowChunk(); }
    private void NextChunk_Click(object sender, RoutedEventArgs e) { _chunk++; ShowChunk(); }

    private void SlotBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || _chunk >= _chunkSlots.Count) return;
        var name = SlotBox.SelectedItem as string;
        _chunkSlots[_chunk] = name == SkipSlot ? null : name;
    }

    private void IdentifyToggle_Click(object sender, RoutedEventArgs e)
    {
        if (IdentifyToggle.IsChecked == true) ShowChunk();
        else StopIdentify();
    }

    private void StopIdentify()
    {
        IdentifyToggle.IsChecked = false;
        _app.Engine.SetIdentify(null);
    }

    private void SaveChain_Click(object sender, RoutedEventArgs e)
    {
        if (_zone is null || _zoneDevice is null) return;
        var used = _chunkSlots.OfType<string>().GroupBy(s => s).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        if (used.Count > 0)
        {
            MessageBox.Show(this, $"These positions are used twice: {string.Join(", ", used)}.", "RgbSync");
            return;
        }
        var zone = _zone;
        var dev = _zoneDevice;
        var slots = _chunkSlots.ToList();
        int perFan = PerFan;
        _app.Engine.EditLayout(layout =>
        {
            var dl = layout.Find(dev.Name, dev.Location);
            if (dl != null) ChainMapper.Apply(dl, zone, perFan, slots);
        });
        _app.SaveSettings();
        StopIdentify();
        LoadGroups();
        MessageBox.Show(this, $"Saved the fan layout for {zone.Name}.", "RgbSync");
    }

    private void ResizeZone_Click(object sender, RoutedEventArgs e)
    {
        if (_zone is null || _zoneDevice is null) return;
        if (!int.TryParse(ZoneSizeBox.Text, out var n) || n < _zone.LedsMin || n > _zone.LedsMax)
        {
            MessageBox.Show(this, $"Enter a number from {_zone.LedsMin} to {_zone.LedsMax}.", "RgbSync");
            return;
        }
        try
        {
            _app.Engine.ResizeZone(_zoneDevice.Index, _zone.Index, n);
            // Zone starts after this one have moved, so the board's layout starts over from defaults.
            var dev = _app.Engine.Devices.First(d => d.Index == _zoneDevice.Index);
            _app.Engine.EditLayout(layout =>
            {
                layout.Devices.RemoveAll(d => d.Name == dev.Name && d.Location == dev.Location);
                layout.Devices.Add(DefaultLayout.Create(dev));
            });
            _app.SaveSettings();
            RefreshDevices();
            MessageBox.Show(this,
                $"{_zone.Name} now has {n} LEDs. The board's fan layout was reset, so run the identify step again for each header.",
                "RgbSync");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "OpenRGB could not resize the header: " + ex.Message, "RgbSync");
        }
    }

    // ---------- group editor ----------

    private void GroupDeviceBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => LoadGroups();

    private void LoadGroups()
    {
        if (GroupDeviceBox.SelectedItem is not RgbDevice dev) { GroupGrid.ItemsSource = null; return; }
        // Edit a copy; Apply writes it back under the engine lock.
        GroupGrid.ItemsSource = _app.Engine.ReadLayout(layout =>
            layout.Find(dev.Name, dev.Location)?.Groups.Select(CloneGroup).ToList() ?? new List<LedGroup>());
    }

    private void ApplyGroups_Click(object sender, RoutedEventArgs e)
    {
        GroupGrid.CommitEdit(DataGridEditingUnit.Row, true);
        if (GroupDeviceBox.SelectedItem is not RgbDevice dev || GroupGrid.ItemsSource is not List<LedGroup> groups) return;
        var copy = groups.Select(CloneGroup).ToList();
        _app.Engine.EditLayout(layout =>
        {
            var dl = layout.Find(dev.Name, dev.Location);
            if (dl != null) dl.Groups = copy;
        });
        _app.SaveSettings();
    }

    private void ResetDevice_Click(object sender, RoutedEventArgs e)
    {
        if (GroupDeviceBox.SelectedItem is not RgbDevice dev) return;
        if (MessageBox.Show(this, $"Reset all positions for {dev.Name}?", "RgbSync", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        int ramIndex = _app.Engine.Devices.Where(d => d.Kind == RgbDeviceKind.Ram)
            .OrderBy(d => d.Location, StringComparer.Ordinal).ToList().FindIndex(d => d.Index == dev.Index);
        _app.Engine.EditLayout(layout =>
        {
            var old = layout.Find(dev.Name, dev.Location);
            bool enabled = old?.Enabled ?? true;
            layout.Devices.RemoveAll(d => d.Name == dev.Name && d.Location == dev.Location);
            var fresh = DefaultLayout.Create(dev, Math.Max(0, ramIndex));
            fresh.Enabled = enabled;
            layout.Devices.Add(fresh);
        });
        _app.SaveSettings();
        LoadGroups();
        LoadZone();
    }

    private static LedGroup CloneGroup(LedGroup g) => new()
    {
        Name = g.Name, Start = g.Start, Count = g.Count, Shape = g.Shape, X = g.X, Y = g.Y, X2 = g.X2, Y2 = g.Y2,
        RadiusX = g.RadiusX, RadiusY = g.RadiusY, StartAngle = g.StartAngle, Clockwise = g.Clockwise,
    };

    // ---------- preview ----------

    private static double MapX(double x) => MapOffset + x * MapScale;
    private static double MapY(double y) => MapOffset + y * MapScale;

    private void DrawCase()
    {
        var outline = new Rectangle { Width = MapScale, Height = MapScale, Stroke = new SolidColorBrush(Color.FromRgb(70, 72, 78)), StrokeThickness = 2, RadiusX = 8, RadiusY = 8 };
        Canvas.SetLeft(outline, MapOffset);
        Canvas.SetTop(outline, MapOffset);
        PreviewCanvas.Children.Add(outline);
        var board = new Rectangle { Width = MapScale * 0.52, Height = MapScale * 0.46, Stroke = new SolidColorBrush(Color.FromRgb(50, 52, 58)), StrokeThickness = 1, RadiusX = 4, RadiusY = 4 };
        Canvas.SetLeft(board, MapX(0.08));
        Canvas.SetTop(board, MapY(0.10));
        PreviewCanvas.Children.Add(board);
        AddLabel("REAR", 0.0, 1.0);
        AddLabel("FRONT", 0.86, 1.0);
    }

    private void AddLabel(string text, double x, double y)
    {
        var t = new TextBlock { Text = text, Foreground = new SolidColorBrush(Color.FromRgb(90, 92, 98)), FontSize = 11 };
        Canvas.SetLeft(t, MapX(x) + 4);
        Canvas.SetTop(t, MapY(y) + 2);
        PreviewCanvas.Children.Add(t);
    }

    private void DrawPreview()
    {
        if (!IsVisible || WindowState == WindowState.Minimized) return;
        var frame = _app.Engine.LastFrame;
        if (frame is null) return;

        if (!ReferenceEquals(frame.Points, _drawnPoints))
        {
            foreach (var d in _dots) PreviewCanvas.Children.Remove(d);
            _dots.Clear();
            foreach (var p in frame.Points)
            {
                var dot = new Ellipse { Width = 9, Height = 9, ToolTip = p.Group };
                Canvas.SetLeft(dot, MapX(p.X) - 4.5);
                Canvas.SetTop(dot, MapY(p.Y) - 4.5);
                PreviewCanvas.Children.Add(dot);
                _dots.Add(dot);
            }
            _drawnPoints = frame.Points;
        }

        for (int i = 0; i < _dots.Count && i < frame.Colors.Length; i++)
        {
            var c = frame.Colors[i];
            if (_dots[i].Fill is SolidColorBrush b && b.Color.R == c.R && b.Color.G == c.G && b.Color.B == c.B) continue;
            // Keep dark LEDs faintly visible so the layout is always readable.
            var shown = c == Rgb.Black ? Color.FromRgb(35, 36, 40) : Color.FromRgb(c.R, c.G, c.B);
            _dots[i].Fill = new SolidColorBrush(shown);
        }
    }

    // ---------- row types ----------

    public sealed class KeyframeRow
    {
        public double Time { get; set; }
        public string Colors { get; set; } = "";
    }

    public sealed class DeviceRow(RgbDevice device, bool enabled)
    {
        public RgbDevice Device { get; } = device;
        public bool Enabled { get; set; } = enabled;
        public string Label => $"{Device.Name}  ({Device.LedCount} LEDs)";
    }

    public sealed record ZoneItem(RgbDevice Device, RgbZone Zone)
    {
        public string Key => $"{Device.Name}|{Device.Location}|{Zone.Index}";
        public override string ToString() => $"{Zone.Name}  ({Zone.LedCount} LEDs, {Device.Name})";
    }
}
