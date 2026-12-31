using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using RgbSync.Core.Hue;

namespace RgbSync.App;

/// <summary>Philips Hue: pair with the bridge, pick the lamps that follow the case, and place them around the PC.</summary>
public partial class MainWindow
{
    /// <summary>Named spots around the case (X: rear 0 → front 1, Y: top 0 → bottom 1).</summary>
    private static readonly (string Name, double X, double Y)[] LampPlaces =
    {
        ("Left of the PC (rear side)", -0.03, 0.5),
        ("Right of the PC (front side)", 1.03, 0.5),
        ("Above the PC", 0.5, -0.03),
        ("Behind the PC", 0.5, 0.5),
        ("On the desk", 0.79, 1.16),
    };
    private const string CustomPlace = "Somewhere else (dragged on the map)";
    private static readonly List<string> LampPlaceNames = LampPlaces.Select(p => p.Name).Append(CustomPlace).ToList();

    public sealed record HueGroupItem(HueGroup Group)
    {
        public string Label => $"{Group.Name} ({Group.Type.ToLowerInvariant()}, {Group.LightIds.Count} lamps)";
    }

    public sealed class HueLampRow(HueLamp lamp, bool reachable) : INotifyPropertyChanged
    {
        private string _place = PlaceOf(lamp);
        public HueLamp Lamp { get; } = lamp;
        public bool Enabled { get; set; } = lamp.Enabled;
        public string Label => Lamp.Name + (reachable ? "" : "  (not reachable)");
        public List<string> Places => LampPlaceNames;
        public string PlaceName => $"Where {Lamp.Name} is";
        public string Place
        {
            get => _place;
            set { _place = value; PropertyChanged?.Invoke(this, new(nameof(Place))); }
        }
        public void Refresh() => Place = PlaceOf(Lamp);
        public event PropertyChangedEventHandler? PropertyChanged;

        private static string PlaceOf(HueLamp l) =>
            LampPlaces.FirstOrDefault(p => Math.Abs(p.X - l.X) < 0.005 && Math.Abs(p.Y - l.Y) < 0.005).Name ?? CustomPlace;
    }

    private IReadOnlyList<HueLight> _hueLights = Array.Empty<HueLight>();
    private bool _hueLoaded, _hueBusy, _hueListLoading;

    private HueSettings HueCfg => _app.Settings.Hue;

    private void InitHue()
    {
        HueIpBox.Text = HueCfg.BridgeIp;
        HueEnabledBox.IsChecked = HueCfg.Enabled;
        HueBrightnessSlider.Value = HueCfg.Brightness;
        HueFadeSlider.Value = HueCfg.UpdateSeconds;
        HueBrightnessSlider.ValueChanged += (_, _) =>
        {
            HueCfg.Brightness = Math.Round(HueBrightnessSlider.Value, 2);
            _app.SaveSettings();
        };
        HueFadeSlider.ValueChanged += (_, _) =>
        {
            HueCfg.UpdateSeconds = Math.Round(HueFadeSlider.Value, 1);
            _app.SaveSettings();
        };
        UpdateHueStatus();
    }

    private bool HuePaired => HueCfg.BridgeIp.Length > 0 && HueCfg.Username.Length > 0;

    private void UpdateHueStatus()
    {
        if (_hueBusy) return;
        HueLampsCard.IsEnabled = HuePaired;
        HuePairButton.Content = HuePaired ? "Pair again" : "Pair";
        HueStatusText.Text = !HuePaired
            ? "Not paired yet. Press the round button on top of the bridge, then click Pair within 30 seconds."
            : _app.Hue is { } hue
                ? $"Paired with {HueCfg.BridgeIp}{(HueCfg.BridgeId.Length > 0 ? ", encrypted" : "")}. {hue.Status}."
                : $"Paired with {HueCfg.BridgeIp}. The lamps aren't following the case right now.";
    }

    private void OnHuePageShown()
    {
        UpdateHueStatus();
        if (HuePaired && !_hueLoaded) _ = LoadHueGroups();
    }

    private async Task RunHue(string busyText, Func<Task> work)
    {
        if (_hueBusy) return;
        _hueBusy = true;
        HueStatusText.Text = busyText;
        Mouse.OverrideCursor = Cursors.AppStarting;
        try
        {
            await work();
            _hueBusy = false;
            UpdateHueStatus();
        }
        catch (HueLinkButtonException ex)
        {
            HueStatusText.Text = ex.Message;
        }
        catch (HueCertificateException ex)
        {
            Log.Warn("Hue: " + ex.Message);
            HueStatusText.Text = ex.Message;
        }
        catch (Exception ex)
        {
            Log.Error("Hue", ex);
            HueStatusText.Text = $"That didn't work: {ex.Message} Check that the PC and the bridge are on the same network and the address is right.";
        }
        finally
        {
            _hueBusy = false;
            Mouse.OverrideCursor = null;
        }
    }

    private async void HueFind_Click(object sender, RoutedEventArgs e) =>
        await RunHue("Looking for bridges…", async () =>
        {
            var found = await HueClient.DiscoverAsync(App.Http);
            if (found.Count == 0) throw new InvalidOperationException("No bridge found.");
            HueIpBox.Text = found[0];
        });

    private async void HuePair_Click(object sender, RoutedEventArgs e)
    {
        if (!HueClient.IsBridgeAddress(HueIpBox.Text.Trim()))
        {
            HueStatusText.Text = "Type the bridge's address first, such as 192.168.1.20, or click Find bridge.";
            HueIpBox.Focus();
            return;
        }
        await RunHue("Pairing…", async () =>
        {
            // Pairing may be with a new bridge, so any real one is accepted, and from then on only that one.
            string id = "", ip = HueIpBox.Text.Trim();
            using var http = HueConnection.Create(() => id, seen => id = seen);
            var user = await new HueClient(http, ip).PairAsync();
            HueCfg.BridgeIp = ip;
            HueCfg.BridgeId = id;
            HueCfg.Username = user;
            _app.SaveSettings();
            Log.Info("Hue: paired with " + HueCfg.BridgeIp);
            await LoadHueGroupsCore();
        });
    }

    private async void HueReload_Click(object sender, RoutedEventArgs e) => await LoadHueGroups();

    private Task LoadHueGroups() => RunHue("Asking the bridge for its rooms and lamps…", LoadHueGroupsCore);

    private async Task LoadHueGroupsCore()
    {
        var client = new HueClient(_app.HueHttp, HueCfg.BridgeIp, HueCfg.Username);
        var groups = await client.GetGroupsAsync();
        _hueLights = await client.GetLightsAsync();
        _hueLoaded = true;

        var items = groups.Select(g => new HueGroupItem(g)).ToList();
        // Start with the saved room or zone, else one with "TV" in its name, else the first.
        var pick = items.FirstOrDefault(i => i.Group.Id == HueCfg.GroupId)
                   ?? items.FirstOrDefault(i => i.Group.Name.Contains("TV", StringComparison.OrdinalIgnoreCase))
                   ?? items.FirstOrDefault();
        _hueListLoading = true;
        HueGroupBox.ItemsSource = items;
        HueGroupBox.SelectedItem = pick;
        _hueListLoading = false;
        if (pick != null) UseHueGroup(pick.Group);
    }

    private void HueGroup_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_hueListLoading || HueGroupBox.SelectedItem is not HueGroupItem item) return;
        UseHueGroup(item.Group);
    }

    /// <summary>Lists the colour lamps of a room or zone. Lamps seen before keep their place and tick.</summary>
    private void UseHueGroup(HueGroup group)
    {
        var lights = group.LightIds.Select(id => _hueLights.FirstOrDefault(l => l.Id == id)).OfType<HueLight>().ToList();
        var colour = lights.Where(l => l.HasColor).ToList();
        var old = HueCfg.Lamps.ToDictionary(l => l.Id);
        int n = 0;
        var lamps = colour.Select(l =>
        {
            if (old.TryGetValue(l.Id, out var known))
            {
                known.Name = l.Name;
                return known;
            }
            var p = LampPlaces[n++ % LampPlaces.Length];
            return new HueLamp { Id = l.Id, Name = l.Name, X = p.X, Y = p.Y };
        }).ToList();

        HueCfg.GroupId = group.Id;
        HueCfg.GroupName = group.Name;
        HueCfg.Lamps = lamps; // a new list, so the running sync never sees it half changed
        _app.SaveSettings();
        _app.RestartHue();

        HueLampList.ItemsSource = lamps.Select(l => new HueLampRow(l, colour.First(c => c.Id == l.Id).Reachable)).ToList();
        int white = lights.Count - colour.Count;
        HueLampsHint.Text = (white > 0 ? $"{white} lamp{(white == 1 ? "" : "s")} in {group.Name} can't show colours, so {(white == 1 ? "it is" : "they are")} left out. " : "")
                            + "Each lamp takes the colour the effect has at its place. You can also drag a lamp's dot on the map. Lamps you don't tick keep doing what they do now.";
    }

    /// <summary>After a lamp was dragged on the map.</summary>
    private void RefreshLampPlaces()
    {
        if (HueLampList.ItemsSource is IEnumerable<HueLampRow> rows)
        {
            _hueListLoading = true;
            foreach (var r in rows) r.Refresh();
            _hueListLoading = false;
        }
    }

    private void HueEnabled_Click(object sender, RoutedEventArgs e)
    {
        HueCfg.Enabled = HueEnabledBox.IsChecked == true;
        _app.SaveSettings();
        _app.RestartHue();
        UpdateHueStatus();
    }

    private void HueLamp_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not HueLampRow row) return;
        row.Lamp.Enabled = row.Enabled;
        HueCfg.Lamps = HueCfg.Lamps.ToList();
        _app.SaveSettings();
        _app.RestartHue();
        UpdateHueStatus();
    }

    private void HueLampPlace_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_hueListLoading || (sender as FrameworkElement)?.DataContext is not HueLampRow row) return;
        if (e.AddedItems.Count == 0 || e.AddedItems[0] is not string place) return;
        var p = LampPlaces.FirstOrDefault(x => x.Name == place);
        if (p.Name is null) return; // "somewhere else": drag it on the map
        row.Lamp.X = p.X;
        row.Lamp.Y = p.Y;
        _app.Hue?.UpdatePoints();
        _app.SaveSettings();
    }
}
