using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Media;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using RgbSync.App.Controls;
using RgbSync.Core.Effects;
using RgbSync.Core.Inputs;
using RgbSync.Core.Model;
using RgbSync.Core.Storage;

namespace RgbSync.App;

public partial class MainWindow
{
    public sealed record EffectTile(EffectType Type, string Name, Brush Thumbnail, string Help);

    public sealed record ColorChip(int Index, string Hex, Brush Brush)
    {
        public string Name => $"Colour {Index + 1}, {Hex}. Click to change.";
        public string RemoveName => $"Remove colour {Index + 1}";
    }

    public sealed class KeyframeRow
    {
        public double Time { get; set; }
        public string Colors { get; set; } = "";
    }

    private static readonly EffectTile[] Tiles =
    {
        new(EffectType.Static, "Solid colour", Solid("#3B82F6"), "One colour on everything."),
        new(EffectType.Gradient, "Gradient", Grad("#22D3EE", "#3B82F6", "#A855F7"), "A still gradient across the case."),
        new(EffectType.Wave, "Wave", Grad("#0EA5E9", "#14B8A6", "#0EA5E9", "#14B8A6"), "Your colours flow across the whole case, from part to part."),
        new(EffectType.Rainbow, "Rainbow", Grad("#EF4444", "#F59E0B", "#84CC16", "#06B6D4", "#6366F1", "#EC4899"), "One rainbow sweeping across the whole case, so each part is mostly one colour."),
        new(EffectType.RainbowFans, "Rainbow fans", Grad("#EF4444", "#FACC15", "#22C55E", "#06B6D4", "#6366F1", "#EF4444"), "A small rainbow turns around the hub of every fan and the pump, and pulses slowly. The other parts drift through the same colours."),
        new(EffectType.Christmas, "Christmas", Grad("#DC2626", "#FDBA74", "#15803D", "#FDBA74", "#DC2626"), "Red, warm white and green turn slowly around every fan, and single lights twinkle."),
        new(EffectType.Fireworks, "Fireworks", Grad("#020617", "#FF0000", "#020617", "#00FF14", "#020617", "#8C00FF", "#020617", "#FF0082"), "Rockets rise from the bottom of the case and open into soft bursts of bold colour."),
        new(EffectType.Gold, "Gold", Grad("#AF4600", "#FF9100", "#FFB900", "#FF9100", "#AF4600"), "Rich gold flows slowly across the whole case and breathes softly, and single lights glint."),
        new(EffectType.Breathing, "Breathing", Grad("#111827", "#8B5CF6", "#111827"), "Everything fades in and out together, a new colour each breath."),
        new(EffectType.ColorCycle, "Colour cycle", Grad("#F97316", "#EC4899", "#8B5CF6"), "The whole case fades through your colours in sync."),
        new(EffectType.Spin, "Spinning fans", Grad("#111827", "#F8FAFC", "#38BDF8", "#111827"), "A comet spins around every fan and the pump, on top of a slow colour wave."),
        new(EffectType.Keyframes, "Custom pattern", Grad("#F43F5E", "#111827", "#FACC15", "#111827", "#22C55E"), "Your own pattern: set colours at points in time and the case blends between them."),
        new(EffectType.Screen, "Screen sync", Grad("#1E3A8A", "#F59E0B", "#065F46", "#7C3AED"), "The case follows what is on your main screen."),
        new(EffectType.Monitor, "Temperature / load", Grad("#2563EB", "#22C55E", "#F59E0B", "#DC2626"), "The case colour follows GPU temperature, GPU load or CPU load."),
    };

    private static Brush Solid(string hex) => new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));

    private static Brush Grad(params string[] hex)
    {
        var b = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
        for (int i = 0; i < hex.Length; i++)
            b.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(hex[i]), hex.Length == 1 ? 0 : (double)i / (hex.Length - 1)));
        b.Freeze();
        return b;
    }

    private readonly ObservableCollection<KeyframeRow> _keyframes = new();
    private List<string> _colors = new();
    private readonly Stack<EffectSettings> _undo = new();
    private EffectSettings _current = new();
    private string _savedJson = "";
    private DateTime _lastUndoPush = DateTime.MinValue;

    private IEnumerable<ValueSlider> EffectSliders => new[]
    {
        SpeedSlider, ScaleSlider, DirectionSlider, TailSlider, PulseSlider, GlintsSlider, LoopSlider, SmoothingSlider, SaturationSlider, MetricMinSlider, MetricMaxSlider,
    };

    private void InitEffects()
    {
        EffectGallery.ItemsSource = Tiles;
        ScreenModeBox.ItemsSource = Enum.GetValues<ScreenMode>();
        MetricBox.ItemsSource = Enum.GetValues<MetricKind>();
        KeyframeGrid.ItemsSource = _keyframes;
        DirectionSlider.Describe = v => $"({DirectionName(v)})";
        foreach (var s in EffectSliders) s.ValueChanged += (_, _) => EditorChanged();

        LoadProfileList();
        LoadActiveProfile();
    }

    /// <summary>
    /// Shows the profile that is being edited. That isn't always the one on the lights: focus mode and automatic
    /// profiles show something else for a while. Unsaved edits come back as unsaved edits.
    /// </summary>
    private void LoadActiveProfile()
    {
        var name = _app.Settings.ActiveProfile;
        LoadEffectIntoControls(_app.Store.LoadProfile(name));
        _savedJson = Json(_current);
        if (_app.DraftOf(name) is { } draft) LoadEffectIntoControls(draft);
        UpdateDirty();
    }

    private bool IsDirty => Json(_current) != _savedJson;

    private static string Json(EffectSettings s) => JsonSerializer.Serialize(s);

    private void MarkSaved()
    {
        _savedJson = Json(_current);
        UpdateDirty();
    }

    private void UpdateDirty()
    {
        bool dirty = IsDirty;
        DirtyText.Text = dirty ? "● Unsaved changes" : "All changes saved";
        DirtyText.Foreground = (Brush)FindResource(dirty ? "Warn" : "Muted");
        SaveButton.IsEnabled = dirty;
        RevertButton.IsEnabled = dirty;
        UndoButton.IsEnabled = _undo.Count > 0;
    }

    // ---------- profiles ----------

    public void OnProfileLoadedElsewhere()
    {
        LoadProfileList();
        _undo.Clear();
        LoadActiveProfile();
        UpdateStatusBar();
        RefreshPage();
    }

    private void LoadProfileList()
    {
        _loading = true;
        var profiles = Schedule.FavoritesFirst(_app.Store.ListProfiles(), _app.Settings.Favorites);
        ProfileBox.ItemsSource = profiles;
        AutoProfileColumn.ItemsSource = profiles;
        ProfileBox.SelectedItem = _app.Settings.ActiveProfile;
        _loading = false;
        RefreshFavorites();
    }

    private void ProfileBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || ProfileBox.SelectedItem is not string name || name == _app.Settings.ActiveProfile) return;
        _app.LoadProfile(name); // unsaved changes stay with their profile and come back with it
    }

    private void Save_Click(object sender, RoutedEventArgs e) => SaveCurrentProfile(_app.Settings.ActiveProfile);

    private void SaveAs_Click(object sender, RoutedEventArgs e)
    {
        var name = Prompt.Ask(this, "Save as new profile", "Name for the new profile:", _app.Settings.ActiveProfile + " 2", "Save");
        if (name is null) return;
        if (!SettingsStore.IsValidProfileName(name))
        {
            MessageBox.Show(this, "Letters, numbers, spaces, - and _ work for a profile name.", "Control Center");
            return;
        }
        if (_app.Store.ListProfiles().Contains(name) &&
            MessageBox.Show(this, $"Replace the existing profile \"{name}\"?", "Control Center", MessageBoxButton.OKCancel) != MessageBoxResult.OK)
            return;
        SaveCurrentProfile(name);
    }

    private void SaveCurrentProfile(string name)
    {
        _app.Store.SaveProfile(name, _current);
        _app.SetDraft(_app.Settings.ActiveProfile, null);
        _app.SetDraft(name, null);
        _app.Settings.ActiveProfile = name;
        _app.ApplyEffect(_current);
        _app.SaveSettings();
        LoadProfileList();
        MarkSaved();
        UpdateStatusBar();
    }

    private void DeleteProfile_Click(object sender, RoutedEventArgs e)
    {
        var name = _app.Settings.ActiveProfile;
        if (_app.Store.ListProfiles().Count <= 1)
        {
            MessageBox.Show(this, "You need at least one profile.", "Control Center");
            return;
        }
        if (MessageBox.Show(this, $"Delete the profile \"{name}\"? This can't be undone.", "Control Center",
                MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
        _app.Store.DeleteProfile(name);
        _app.SetDraft(name, null);
        _app.LoadProfile(_app.Store.ListProfiles().First());
    }

    private const string ProfileFilter = "Control Center profile|*.rgbprofile.json;*.json";

    private void ExportProfile_Click(object sender, RoutedEventArgs e)
    {
        if (IsDirty && MessageBox.Show(this, "The file gets the saved version of this profile, without your unsaved changes. Continue?",
                "Control Center", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        var name = _app.Settings.ActiveProfile;
        var dlg = new Microsoft.Win32.SaveFileDialog { FileName = name + ".rgbprofile.json", Filter = ProfileFilter };
        if (dlg.ShowDialog(this) != true) return;
        _app.Store.ExportProfile(name, dlg.FileName);
    }

    private void ImportProfile_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = ProfileFilter, Multiselect = true };
        if (dlg.ShowDialog(this) != true) return;
        var imported = new List<string>();
        var failed = new List<string>();
        foreach (var file in dlg.FileNames)
        {
            try
            {
                var (name, effect) = SettingsStore.ReadProfileFile(file);
                if (_app.Store.ProfileExists(name))
                {
                    var r = MessageBox.Show(this, $"A profile called \"{name}\" already exists. Replace it?\n\nNo keeps both and names the new one \"{name} (imported)\".",
                        "Control Center", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                    if (r == MessageBoxResult.Cancel) continue;
                    if (r == MessageBoxResult.No) name += " (imported)";
                }
                _app.Store.SaveProfile(name, effect);
                _app.SetDraft(name, null);
                imported.Add(name);
            }
            catch (Exception ex)
            {
                Log.Warn($"Import of {file} failed: {ex.Message}");
                failed.Add(System.IO.Path.GetFileName(file));
            }
        }
        LoadProfileList();
        if (imported.Contains(_app.Settings.ActiveProfile)) _app.LoadProfile(_app.Settings.ActiveProfile);
        if (failed.Count > 0)
            MessageBox.Show(this, "These files aren't Control Center profiles and were skipped:\n" + string.Join("\n", failed), "Control Center");
        if (imported.Count == 1 && !IsDirty) _app.LoadProfile(imported[0]);
    }

    private void Undo_Click(object sender, RoutedEventArgs e) => UndoEffect();

    private void UndoEffect()
    {
        if (_undo.Count == 0) return;
        var previous = _undo.Pop();
        LoadEffectIntoControls(previous);
        KeepDraft();
        _app.ApplyEffect(_current);
        _lastUndoPush = DateTime.MinValue;
        UpdateDirty();
    }

    private void Revert_Click(object sender, RoutedEventArgs e)
    {
        _undo.Push(_current);
        LoadEffectIntoControls(_app.Store.LoadProfile(_app.Settings.ActiveProfile));
        KeepDraft();
        _app.ApplyEffect(_current);
        UpdateDirty();
    }

    // ---------- editor ----------

    private void LoadEffectIntoControls(EffectSettings s)
    {
        _loading = true;
        EffectGallery.SelectedItem = Tiles.FirstOrDefault(t => t.Type == s.Type) ?? Tiles[0];
        _colors = s.Colors.Where(c => Rgb.TryParse(c, out _)).ToList();
        RefreshChips();
        SpeedSlider.Value = s.Speed;
        ScaleSlider.Value = s.Scale;
        DirectionSlider.Value = s.Direction;
        TailSlider.Value = s.TailLength;
        PulseSlider.Value = s.Pulse;
        GlintsSlider.Value = s.Glints;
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
        LoadParts(s.Parts);
        _loading = false;
        _current = ReadEffectFromControls();
        UpdateEditorLabels(_current);
    }

    private EffectSettings ReadEffectFromControls() => new()
    {
        Type = (EffectGallery.SelectedItem as EffectTile)?.Type ?? EffectType.Static,
        Colors = _colors.ToList(),
        Speed = Math.Round(SpeedSlider.Value, 3),
        Scale = Math.Round(ScaleSlider.Value, 3),
        Direction = Math.Round(DirectionSlider.Value),
        TailLength = Math.Round(TailSlider.Value, 3),
        Pulse = Math.Round(PulseSlider.Value, 3),
        Glints = Math.Round(GlintsSlider.Value, 3),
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
        Parts = ReadParts(),
    };

    private static List<string> SplitColors(string? text) =>
        (text ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(c => Rgb.TryParse(c, out var rgb) ? rgb.ToHex() : null)
            .OfType<string>()
            .ToList();

    private void Setting_Changed(object sender, RoutedEventArgs e) => EditorChanged();

    private void EffectGallery_SelectionChanged(object sender, SelectionChangedEventArgs e) => EditorChanged();

    private void EditorChanged()
    {
        if (_loading || !IsInitialized) return;
        // One undo step per burst of changes, so dragging a slider is undone in one go.
        if ((DateTime.Now - _lastUndoPush).TotalMilliseconds > 700) _undo.Push(_current);
        _lastUndoPush = DateTime.Now;
        _current = ReadEffectFromControls();
        KeepDraft();
        _app.ApplyEffect(_current);
        UpdateEditorLabels(_current);
        UpdateDirty();
    }

    /// <summary>Hands unsaved edits to the app, so they survive a profile switch from anywhere, focus mode and a restart.</summary>
    private void KeepDraft() => _app.SetDraft(_app.Settings.ActiveProfile, IsDirty ? _current : null);

    private void UpdateEditorLabels(EffectSettings s)
    {
        var t = s.Type;
        TypeHelp.Text = Tiles.FirstOrDefault(x => x.Type == t)?.Help ?? "";
        ColorsPanel.Visibility = Show(t is not (EffectType.Rainbow or EffectType.RainbowFans or EffectType.Christmas or EffectType.Fireworks or EffectType.Gold or EffectType.Keyframes or EffectType.Screen));
        ScreenPanel.Visibility = Show(t == EffectType.Screen);
        MonitorPanel.Visibility = Show(t == EffectType.Monitor);
        SpeedSlider.Visibility = Show(t is EffectType.RainbowFans or EffectType.Christmas or EffectType.Fireworks or EffectType.Gold or EffectType.Wave or EffectType.Rainbow or EffectType.Breathing or EffectType.ColorCycle or EffectType.Spin);
        ScaleSlider.Visibility = Show(t is EffectType.Gradient or EffectType.Wave or EffectType.Rainbow or EffectType.Spin or EffectType.Keyframes);
        DirectionSlider.Visibility = Show(t is EffectType.Gradient or EffectType.Wave or EffectType.Rainbow or EffectType.Spin or EffectType.Keyframes);
        TailSlider.Visibility = Show(t == EffectType.Spin);
        PulseSlider.Visibility = Show(t is EffectType.RainbowFans or EffectType.Christmas or EffectType.Gold);
        GlintsSlider.Visibility = Show(t == EffectType.Gold);
        (PulseSlider.Label, PulseSlider.Help) = t == EffectType.Christmas
            ? ("Twinkle", "How strongly single lights glint in warm white. 0% keeps them steady.")
            : t == EffectType.Gold ? ("Pulse", "How far all the gold dims together in each soft breath. 0% keeps it steady.")
            : ("Pulse", "How far the light dims in each pulse, once per turn. 0% keeps it steady.");
        KeyframePanel.Visibility = Show(t == EffectType.Keyframes);

        SpeedSlider.Unit = t == EffectType.Fireworks ? " rockets/s" : t is EffectType.Spin or EffectType.RainbowFans or EffectType.Christmas ? " turns/s" : " cycles/s";
        SpeedSlider.Refresh();
        string unit = s.Metric.IsTemperature() ? " °C" : " %";
        MetricMinSlider.Unit = unit;
        MetricMaxSlider.Unit = unit;
        MetricMinSlider.Refresh();
        MetricMaxSlider.Refresh();
    }

    private void UpdateMetricNow()
    {
        if (MonitorPanel.Visibility != Visibility.Visible || MetricBox.SelectedItem is not MetricKind mk) return;
        var v = _app.Monitor.Read(mk);
        MetricNowText.Text = v is null
            ? "Now: no reading yet. The CPU temperature needs the sensor helper."
            : $"Now: {v:0} {(mk.IsTemperature() ? "°C" : "%")}";
    }

    private static string DirectionName(double deg)
    {
        string[] names = { "towards the front", "front and down", "downwards", "rear and down", "towards the rear", "rear and up", "upwards", "front and up" };
        return names[(int)Math.Round(((deg % 360) + 360) % 360 / 45.0) % 8];
    }

    // ---------- colour chips ----------

    private void RefreshChips()
    {
        ColorChips.ItemsSource = _colors
            .Select((hex, i) => new ColorChip(i, hex, BrushOf(Rgb.Parse(hex))))
            .ToList();
    }

    private void Chip_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not int i || i >= _colors.Count) return;
        if (PickColor(Rgb.Parse(_colors[i])) is not { } c) return;
        _colors[i] = c.ToHex();
        RefreshChips();
        EditorChanged();
    }

    private void RemoveChip_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not int i || i >= _colors.Count) return;
        if (_colors.Count <= 1)
        {
            SystemSounds.Beep.Play();
            return;
        }
        _colors.RemoveAt(i);
        RefreshChips();
        EditorChanged();
    }

    private void AddColor_Click(object sender, RoutedEventArgs e)
    {
        var start = _colors.Count > 0 ? Rgb.Parse(_colors[^1]) : Rgb.White;
        if (PickColor(start) is not { } c) return;
        _colors.Add(c.ToHex());
        RefreshChips();
        EditorChanged();
    }

    // ---------- keyframes ----------

    private void KeyframeGrid_CellEditEnding(object? sender, DataGridCellEditEndingEventArgs e) =>
        Dispatcher.BeginInvoke(EditorChanged, DispatcherPriority.Background);

    private void KeyframeGrid_RowEditEnding(object? sender, DataGridRowEditEndingEventArgs e) =>
        Dispatcher.BeginInvoke(EditorChanged, DispatcherPriority.Background);
}
