using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RgbSync.Core.Effects;
using RgbSync.Core.Model;
using RgbSync.Core.Storage;

namespace RgbSync.App;

/// <summary>1.5: per-part effects, live gallery thumbnails, favourites, evening warmth and the profile crossfade.</summary>
public partial class MainWindow
{
    // ---------- parts ----------

    private enum PartChoice { Same, Solid, Breathing, Cycle, Off }

    private static readonly string[] PartChoiceNames =
    {
        "Same as the case",
        "One still colour",
        "Slow breathing in your colours",
        "Slow colour cycle in your colours",
        "Off",
    };

    private static readonly (PartKind Kind, string Name)[] PartRows =
    {
        (PartKind.Ram, "RAM"),
        (PartKind.Gpu, "Graphics card"),
        (PartKind.Desk, "Keyboard and mouse"),
    };

    /// <summary>Slow on purpose: parts that breathe or cycle on their own should be calm next to the case.</summary>
    private const double PartSpeed = 0.08;

    private readonly Dictionary<PartKind, (PartChoice Choice, string Hex)> _parts = new();
    private readonly Dictionary<PartKind, (ComboBox Box, Button Color)> _partControls = new();

    private void InitParts()
    {
        foreach (var (kind, name) in PartRows)
        {
            var grid = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center });
            var box = new ComboBox { ItemsSource = PartChoiceNames, SelectedIndex = 0, MinHeight = 30 };
            System.Windows.Automation.AutomationProperties.SetName(box, "Effect for " + name);
            Grid.SetColumn(box, 1);
            grid.Children.Add(box);
            var color = new Button
            {
                Style = (Style)FindResource("ChipButton"),
                Width = 44, Height = 30, Margin = new Thickness(8, 0, 0, 0),
                ToolTip = "Pick the colour",
                Visibility = Visibility.Collapsed,
            };
            System.Windows.Automation.AutomationProperties.SetName(color, "Colour for " + name);
            Grid.SetColumn(color, 2);
            grid.Children.Add(color);
            PartsPanel.Children.Add(grid);
            _partControls[kind] = (box, color);

            var k = kind;
            box.SelectionChanged += (_, _) =>
            {
                if (_loading) return;
                var hex = _parts.TryGetValue(k, out var old) ? old.Hex : (_colors.FirstOrDefault() ?? "#FFFFFF");
                _parts[k] = ((PartChoice)Math.Max(0, box.SelectedIndex), hex);
                ShowPartColor(k);
                EditorChanged();
            };
            color.Click += (_, _) =>
            {
                var hex = _parts.TryGetValue(k, out var cur) ? cur.Hex : "#FFFFFF";
                if (PickColor(Rgb.Parse(hex)) is not { } c) return;
                _parts[k] = (PartChoice.Solid, c.ToHex());
                ShowPartColor(k);
                EditorChanged();
            };
        }
    }

    private void ShowPartColor(PartKind kind)
    {
        var (box, color) = _partControls[kind];
        var (choice, hex) = _parts.TryGetValue(kind, out var p) ? p : (PartChoice.Same, "#FFFFFF");
        box.SelectedIndex = (int)choice;
        color.Visibility = choice == PartChoice.Solid ? Visibility.Visible : Visibility.Collapsed;
        color.Background = BrushOf(Rgb.TryParse(hex, out var c) ? c : Rgb.White);
    }

    private void LoadParts(Dictionary<PartKind, EffectSettings>? parts)
    {
        _parts.Clear();
        foreach (var (kind, e) in parts ?? new())
        {
            var hex = e.Colors.FirstOrDefault() ?? "#FFFFFF";
            var choice = e.Type switch
            {
                EffectType.Static when hex.Equals("#000000", StringComparison.OrdinalIgnoreCase) => PartChoice.Off,
                EffectType.Static => PartChoice.Solid,
                EffectType.Breathing => PartChoice.Breathing,
                EffectType.ColorCycle => PartChoice.Cycle,
                _ => PartChoice.Same,
            };
            if (choice != PartChoice.Same) _parts[kind] = (choice, hex);
        }
        foreach (var kind in _partControls.Keys) ShowPartColor(kind);
    }

    /// <summary>The part effects as saved in the profile. Breathing and cycling use the profile's own colours.</summary>
    private Dictionary<PartKind, EffectSettings>? ReadParts()
    {
        var result = new Dictionary<PartKind, EffectSettings>();
        foreach (var (kind, (choice, hex)) in _parts.OrderBy(p => p.Key))
        {
            EffectSettings? e = choice switch
            {
                PartChoice.Solid => new EffectSettings { Type = EffectType.Static, Colors = new() { hex } },
                PartChoice.Off => new EffectSettings { Type = EffectType.Static, Colors = new() { "#000000" } },
                PartChoice.Breathing => new EffectSettings { Type = EffectType.Breathing, Colors = _colors.ToList(), Speed = PartSpeed },
                PartChoice.Cycle => new EffectSettings { Type = EffectType.ColorCycle, Colors = _colors.ToList(), Speed = PartSpeed },
                _ => null,
            };
            if (e != null) result[kind] = e;
        }
        return result.Count > 0 ? result : null;
    }

    // ---------- live thumbnails ----------

    private DispatcherTimer? _thumbTimer;
    private (Border Border, EffectTile Tile, IEffect Effect, DateTime Start, LinearGradientBrush Brush)? _thumb;
    private const int ThumbSteps = 24;

    private void Tile_MouseEnter(object sender, MouseEventArgs e)
    {
        if (sender is not StackPanel { DataContext: EffectTile tile } panel || panel.Children[0] is not Border border) return;
        StopThumb();
        // Screen sync and temperature need live readings; their picture says enough.
        if (tile.Type is EffectType.Screen or EffectType.Monitor) return;
        var settings = _current.Clone();
        settings.Type = tile.Type;
        settings.Parts = null;
        if (settings.Colors.Count == 0) settings.Colors = new() { "#3B82F6", "#A855F7" };
        if (settings.Type == EffectType.Keyframes && settings.Keyframes.Count == 0)
            settings.Keyframes = new() { new() { Time = 0, Colors = settings.Colors.ToList() }, new() { Time = 2, Colors = settings.Colors.AsEnumerable().Reverse().ToList() } };
        // A still effect would show nothing; give moving ones at least a visible pace.
        settings.Speed = Math.Max(settings.Speed, 0.2);
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
        for (int i = 0; i < ThumbSteps; i++) brush.GradientStops.Add(new GradientStop(Colors.Black, i / (double)(ThumbSteps - 1)));
        _thumb = (border, tile, EffectFactory.Create(settings), DateTime.UtcNow, brush);
        border.Background = brush;
        _thumbTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Render, (_, _) => DrawThumb(), Dispatcher);
        DrawThumb();
        _thumbTimer.Start();
    }

    private void Tile_MouseLeave(object sender, MouseEventArgs e) => StopThumb();

    private void StopThumb()
    {
        _thumbTimer?.Stop();
        if (_thumb is { } th) th.Border.Background = th.Tile.Thumbnail;
        _thumb = null;
    }

    private void DrawThumb()
    {
        if (_thumb is not { } th) return;
        double t = (DateTime.UtcNow - th.Start).TotalSeconds;
        for (int i = 0; i < ThumbSteps; i++)
        {
            double x = i / (double)(ThumbSteps - 1);
            // A strip across the case at mid height; as a ring too, so spinning comets travel along it.
            var p = new LedPoint(0, i, x, 0.5, x, "", th.Tile.Type == EffectType.Spin);
            var c = th.Effect.Evaluate(p, t);
            th.Brush.GradientStops[i].Color = Color.FromRgb(c.R, c.G, c.B);
        }
    }

    // ---------- favourites ----------

    public sealed record FavoriteItem(string Name)
    {
        public string Label => "★ " + Name;
    }

    private void RefreshFavorites()
    {
        var all = _app.Store.ListProfiles();
        FavoritesBar.ItemsSource = _app.Settings.Favorites.Where(all.Contains).Select(n => new FavoriteItem(n)).ToList();
        FavoritesBar.Visibility = _app.Settings.Favorites.Any(all.Contains) ? Visibility.Visible : Visibility.Collapsed;
        bool fav = _app.Settings.Favorites.Contains(_app.Settings.ActiveProfile);
        FavoriteToggle.IsChecked = fav;
        FavoriteToggle.Content = fav ? "★" : "☆";
        FavoriteToggle.ToolTip = fav ? "Unpin this favourite" : "Pin this profile as a favourite: it goes to the top of the list, the tray menu and the tray panel";
    }

    private void FavoriteToggle_Click(object sender, RoutedEventArgs e)
    {
        _app.ToggleFavorite(_app.Settings.ActiveProfile);
        LoadProfileList();
    }

    private void Favorite_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not string name || name == _app.Settings.ActiveProfile) return;
        if (IsDirty && MessageBox.Show(this, $"Discard your unsaved changes to \"{_app.Settings.ActiveProfile}\"?", "RgbSync",
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        _app.LoadProfile(name);
    }

    // ---------- evening warmth and crossfade settings ----------

    private void InitV15Settings()
    {
        ProfileFadeSlider.Value = _app.Settings.ProfileFadeSeconds;
        ProfileFadeSlider.Describe = v => v <= 0 ? "(at once)" : "";
        ProfileFadeSlider.ValueChanged += (_, _) =>
        {
            _app.Settings.ProfileFadeSeconds = Math.Round(ProfileFadeSlider.Value, 1);
            _app.SaveSettings();
        };

        WarmthBox.IsChecked = _app.Settings.WarmthEnabled;
        WarmthStartBox.Text = _app.Settings.WarmthStart;
        WarmthEndBox.Text = _app.Settings.WarmthEnd;
        WarmthSlider.Value = _app.Settings.WarmthStrength;
        WarmthSlider.ValueChanged += (_, _) =>
        {
            _app.Settings.WarmthStrength = Math.Round(WarmthSlider.Value, 2);
            _app.UpdateWarmth();
            _app.SaveSettings();
            UpdateWarmthText();
        };
        UpdateWarmthText();
    }

    private void Warmth_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading || !IsInitialized) return;
        _app.Settings.WarmthEnabled = WarmthBox.IsChecked == true;
        if (TimeOnly.TryParse(WarmthStartBox.Text, CultureInfo.InvariantCulture, out var start))
            _app.Settings.WarmthStart = start.ToString("HH:mm", CultureInfo.InvariantCulture);
        if (TimeOnly.TryParse(WarmthEndBox.Text, CultureInfo.InvariantCulture, out var end))
            _app.Settings.WarmthEnd = end.ToString("HH:mm", CultureInfo.InvariantCulture);
        WarmthStartBox.Text = _app.Settings.WarmthStart;
        WarmthEndBox.Text = _app.Settings.WarmthEnd;
        _app.UpdateWarmth();
        _app.SaveSettings();
        UpdateWarmthText();
    }

    private void UpdateWarmthText()
    {
        double now = _app.WarmthNow;
        WarmthNowText.Text = !_app.Settings.WarmthEnabled ? "Off."
            : now <= 0 ? "Right now: normal colours."
            : $"Right now: {now * 100:0}% warm.";
    }
}
