using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using RgbSync.Core.Engine;
using RgbSync.Core.Model;

namespace RgbSync.App;

public partial class MainWindow
{
    private const double MapScale = 460, MapOffset = 20, DotSize = 10;
    /// <summary>While finding fans, each header gets room for this many LEDs so fans far down a chain can light up too.</summary>
    private const int FinderHeaderRoom = 120;

    public sealed record SlotItem(string Name, string Label, bool Free);

    public sealed class DeviceRow(RgbDevice device, bool enabled, double brightness, bool calm) : System.ComponentModel.INotifyPropertyChanged
    {
        private double _brightness = brightness;
        public RgbDevice Device { get; } = device;
        public bool Enabled { get; set; } = enabled;
        public bool Calm { get; set; } = calm;
        public string CalmName => $"Calm updates for {Device.Name}";
        public string Label => $"{Device.Name}  ({Device.LedCount} LEDs)";
        public string BrightnessName => $"Brightness of {Device.Name}";
        public double Brightness
        {
            get => _brightness;
            set
            {
                _brightness = value;
                PropertyChanged?.Invoke(this, new(nameof(BrightnessText)));
            }
        }
        public string BrightnessText => $"{_brightness * 100:0}%";
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    }

    private readonly List<Ellipse> _dots = new();
    /// <summary>Bulb bases and name labels drawn with the Hue lamp dots.</summary>
    private readonly List<UIElement> _dotExtras = new();
    private const double LampSize = 18;
    private readonly List<UIElement> _slotShapes = new();
    private IReadOnlyList<LedPoint>? _drawnPoints;

    // Fan finder
    private FanFinder? _finder;
    private readonly List<(int Device, int Zone, int Count)> _finderOriginalSizes = new();

    // Selection and dragging on the map
    private (int Device, string Group)? _selected;
    private Point? _dragStart;
    private bool _dragging;
    private readonly Stack<(string Name, string Location, string Group, double Dx, double Dy)> _moves = new();

    private void InitCaseMap()
    {
        PerFanBox.Text = DefaultLayout.LedsPerFan.ToString();
        DrawCase();
        RefreshDevices();
        UpdatePreviewTitle();
    }

    private void UpdatePreviewTitle()
    {
        PreviewTitle.Text = _finder != null
            ? "Click the place where the white fan is. Places you already used are green."
            : _editingPlaces
            ? "Editing places: click one to select it, then drag it or use the arrow keys."
            : HuePageActive
            ? "The lamps are the dots around the case. Drag one to move it; it takes the colour the effect has there."
            : CasePageActive
                ? "Case map: click a fan, the pump or a strip to select it, then drag it or use the arrow keys."
                : "Live preview, seen through the side window: rear on the left, front on the right.";
    }

    // ---------- fan finder ----------

    private void StartFinder_Click(object sender, RoutedEventArgs e)
    {
        if (!_app.Engine.IsConnected)
        {
            MessageBox.Show(this, "Control Center isn't connected to OpenRGB yet. Use the button at the bottom left to start OpenRGB, then try again.", "Control Center");
            return;
        }
        if (!int.TryParse(PerFanBox.Text, out var perFan) || perFan < 1 || perFan > 64)
        {
            MessageBox.Show(this, "LEDs per fan should be a number from 1 to 64. Arctic A-RGB fans have 12.", "Control Center");
            PerFanBox.Focus();
            return;
        }

        var problems = new List<string>();
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            _finderOriginalSizes.Clear();
            var headers = _app.Engine.Devices
                .Where(d => d.Kind is RgbDeviceKind.Motherboard or RgbDeviceKind.LedStrip)
                .SelectMany(d => d.Zones.Where(z => z.Resizable).Select(z => (d.Index, z)))
                .ToList();
            foreach (var (device, zone) in headers)
            {
                _finderOriginalSizes.Add((device, zone.Index, zone.LedCount));
                int room = Math.Min(zone.LedsMax, Math.Max(zone.LedCount, FinderHeaderRoom));
                if (room == zone.LedCount) continue;
                try { _app.Engine.ResizeZone(device, zone.Index, room); }
                catch (Exception ex) { problems.Add($"{zone.Name}: {ex.Message}"); }
            }
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }

        _finder = new FanFinder(_app.Engine.Devices, perFan);
        if (_finder.HeaderCount == 0)
        {
            _finder = null;
            MessageBox.Show(this, "OpenRGB doesn't show any ARGB headers on the motherboard. Check that OpenRGB lists the board's ARGB_V2 zones.", "Control Center");
            return;
        }
        if (problems.Count > 0)
            MessageBox.Show(this, "OpenRGB couldn't make room on some headers, so fans far down those chains may stay dark:\n\n" + string.Join("\n", problems), "Control Center");

        if (_editingPlaces) StopEditingPlaces();
        _selected = null;
        ApplySelectionVisual();
        FinderIntro.Visibility = Visibility.Collapsed;
        FinderSteps.Visibility = Visibility.Visible;
        NavCase.IsChecked = true;
        ShowFinderStep();
    }

    private void ShowFinderStep()
    {
        if (_finder is null) return;
        // A header OpenRGB couldn't give any LEDs is skipped.
        while (!_finder.Done && _finder.Target is null) _finder.NothingLit();
        if (_finder.Done)
        {
            FinishFinder();
            return;
        }

        var t = _finder.Target!.Value;
        _app.Engine.SetIdentify(new IdentifyTarget(t.Device, t.Start, t.Count, Rgb.White));
        FinderProgress.Text = $"Header {_finder.HeaderIndex + 1} of {_finder.HeaderCount} ({_finder.Zone!.Name}), fan {_finder.FanOnHeader} on this header";
        FinderLeds.Text = $"LEDs {_finder.Offset + 1} to {_finder.Offset + t.Count} of this header are lit white. Everything else is off.";
        FinderUndoButton.IsEnabled = _finder.CanUndo;

        var used = _finder.Found.Select(f => f.Slot).ToHashSet();
        SlotButtons.ItemsSource = _app.Slots.Select(s => new SlotItem(s.Name, s.Name, !used.Contains(s.Name))).ToList();
        DrawSlotOverlay(used);
        UpdatePreviewTitle();
        UpdateStatusBar();
    }

    private void AssignSlot(string slot)
    {
        if (_finder is null) return;
        _finder.Assign(slot);
        ShowFinderStep();
    }

    private void SlotButton_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string slot) AssignSlot(slot);
    }

    private void NothingLit_Click(object sender, RoutedEventArgs e)
    {
        _finder?.NothingLit();
        ShowFinderStep();
    }

    /// <summary>Something lit that isn't a place on the map: keep its LEDs, but don't draw it.</summary>
    private void SkipFan_Click(object sender, RoutedEventArgs e) => AssignSlot("");

    private void FinderResize_Click(object sender, RoutedEventArgs e)
    {
        if (_finder is null || (sender as FrameworkElement)?.Tag is not string tag) return;
        _finder.Resize(int.Parse(tag));
        ShowFinderStep();
    }

    private void FinderShift_Click(object sender, RoutedEventArgs e)
    {
        if (_finder is null || (sender as FrameworkElement)?.Tag is not string tag) return;
        int d = int.Parse(tag);
        _finder.Shift(d);
        if (_finder.Target is null) _finder.Shift(-d); // don't slide past the end of the header
        ShowFinderStep();
    }

    private void FinderUndo_Click(object sender, RoutedEventArgs e) => FinderUndo();

    private void FinderUndo()
    {
        if (_finder is null) return;
        _finder.Undo();
        while (_finder.Target is null && _finder.CanUndo) _finder.Undo();
        ShowFinderStep();
    }

    private void FinderCancel_Click(object sender, RoutedEventArgs e)
    {
        CancelFinder();
        FinderResult.Text = "Cancelled. Nothing was changed.";
        FinderResult.Visibility = Visibility.Visible;
    }

    /// <summary>Stops the finder and puts the headers back to their old sizes.</summary>
    private void CancelFinder()
    {
        if (_finder is null) return;
        _finder = null;
        _app.Engine.SetIdentify(null);
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            foreach (var (device, zone, count) in _finderOriginalSizes)
            {
                var now = _app.Engine.Devices.FirstOrDefault(d => d.Index == device)?.Zones.FirstOrDefault(z => z.Index == zone);
                if (now is null || now.LedCount == count) continue;
                try { _app.Engine.ResizeZone(device, zone, count); } catch { /* best effort */ }
            }
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }
        EndFinderUi();
    }

    private void FinishFinder()
    {
        var finder = _finder!;
        _finder = null;
        _app.Engine.SetIdentify(null);

        var problems = new List<string>();
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            // Shrink each header to the LEDs that were found, so nothing is sent to LEDs that don't exist.
            foreach (var (dev, zone, used) in finder.UsedPerHeader().ToList())
            {
                int size = Math.Clamp(used, zone.LedsMin, zone.LedsMax);
                var now = _app.Engine.Devices.FirstOrDefault(d => d.Index == dev.Index)?.Zones.FirstOrDefault(z => z.Index == zone.Index);
                if (now is null || now.LedCount == size) continue;
                try { _app.Engine.ResizeZone(dev.Index, zone.Index, size); }
                catch (Exception ex) { problems.Add($"{zone.Name}: {ex.Message}"); }
            }

            var devices = _app.Engine.Devices;
            var found = finder.Found.ToList();
            var walked = finder.WalkedHeaders().ToList();
            var slots = _app.Slots;
            _app.Engine.EditLayout(layout => FanFinder.Apply(layout, devices, found, walked, slots));
            _app.SaveSettings();
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }

        var placed = finder.Found.Where(f => f.Slot.Length > 0).ToList();
        var lines = finder.Found
            .GroupBy(f => f.ZoneIndex)
            .Select(g =>
            {
                var zoneName = finder.UsedPerHeader().First(u => u.Zone.Index == g.Key).Zone.Name;
                return $"{zoneName}: " + string.Join(", ", g.Select(f => f.Slot.Length > 0 ? f.Slot : "(skipped)"));
            });
        FinderResult.Text = $"Done. Found {placed.Count} fans and saved the map.\n" + string.Join("\n", lines)
                            + (problems.Count > 0 ? "\n\nOpenRGB couldn't resize: " + string.Join("; ", problems) : "");
        FinderResult.Visibility = Visibility.Visible;
        EndFinderUi();
        RefreshDevices();
        LoadGroups();
    }

    private void EndFinderUi()
    {
        FinderSteps.Visibility = Visibility.Collapsed;
        FinderIntro.Visibility = Visibility.Visible;
        StartFinderButton.Content = "Run again";
        ClearSlotOverlay();
        UpdatePreviewTitle();
        UpdateStatusBar();
    }

    private void DrawSlotOverlay(HashSet<string> used)
    {
        ClearSlotOverlay();
        var free = (Brush)FindResource("FocusColor");
        var good = (Brush)FindResource("Good");
        foreach (var slot in _app.Slots)
        {
            bool isUsed = used.Contains(slot.Name);
            double w = Math.Max(slot.RadiusX * 2 * MapScale, 28), h = Math.Max(slot.RadiusY * 2 * MapScale, 28);
            var shape = new Ellipse
            {
                Width = w,
                Height = h,
                Stroke = isUsed ? good : free,
                StrokeThickness = 2,
                StrokeDashArray = isUsed ? null : new DoubleCollection { 3, 2 },
                Fill = new SolidColorBrush(isUsed ? Color.FromArgb(70, 52, 211, 153) : Color.FromArgb(28, 138, 180, 255)),
                Cursor = isUsed ? Cursors.Arrow : Cursors.Hand,
                ToolTip = isUsed ? slot.Name + " (already used)" : slot.Name,
                Tag = slot.Name,
            };
            if (!isUsed)
            {
                shape.MouseEnter += (_, _) => shape.Fill = new SolidColorBrush(Color.FromArgb(90, 138, 180, 255));
                shape.MouseLeave += (_, _) => shape.Fill = new SolidColorBrush(Color.FromArgb(28, 138, 180, 255));
                shape.MouseLeftButtonUp += (_, ev) => { ev.Handled = true; AssignSlot(slot.Name); };
            }
            Canvas.SetLeft(shape, MapX(slot.X) - w / 2);
            Canvas.SetTop(shape, MapY(slot.Y) - h / 2);
            Panel.SetZIndex(shape, 10);
            PreviewCanvas.Children.Add(shape);
            _slotShapes.Add(shape);
        }
    }

    private void ClearSlotOverlay()
    {
        foreach (var s in _slotShapes) PreviewCanvas.Children.Remove(s);
        _slotShapes.Clear();
    }

    // ---------- devices ----------

    private void RefreshDevices()
    {
        var devices = _app.Engine.Devices;
        DeviceList.ItemsSource = _app.Engine.ReadLayout(layout => devices.Select(d =>
        {
            var dl = layout.Find(d.Name, d.Location);
            return new DeviceRow(d, dl?.Enabled ?? true, dl?.Brightness ?? 1, dl?.CalmUpdates ?? false);
        }).ToList());

        var prevDev = (GroupDeviceBox.SelectedItem as RgbDevice)?.Index;
        GroupDeviceBox.ItemsSource = devices;
        GroupDeviceBox.DisplayMemberPath = nameof(RgbDevice.Name);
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

    private void DeviceBrightness_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if ((sender as FrameworkElement)?.DataContext is not DeviceRow row) return;
        double v = Math.Round(e.NewValue, 2);
        row.Brightness = v;
        _app.Engine.EditLayout(layout =>
        {
            var dl = layout.Find(row.Device.Name, row.Device.Location);
            if (dl != null) dl.Brightness = v;
        });
    }

    private void DeviceCalm_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not DeviceRow row) return;
        _app.Engine.EditLayout(layout =>
        {
            var dl = layout.Find(row.Device.Name, row.Device.Location);
            if (dl != null) dl.CalmUpdates = row.Calm;
        });
        _app.SaveSettings();
    }

    /// <summary>Saves once the slider is let go, not on every step of a drag.</summary>
    private void DeviceBrightness_Commit(object sender, RoutedEventArgs e) => _app.SaveSettings();

    // ---------- fan map export ----------

    private string FanMapText() => _app.Engine.ReadLayout(l => FanMapReport.Build(_app.Engine.Devices, l));

    private void CopyFanMap_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(FanMapText());
            FanMapCopiedText.Text = "Copied. Paste it into a chat with Ctrl+V.";
        }
        catch (Exception ex)
        {
            FanMapCopiedText.Text = "Couldn't use the clipboard: " + ex.Message;
        }
    }

    private void SaveFanMap_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog { FileName = "Control Center fan map.txt", Filter = "Text file|*.txt" };
        if (dlg.ShowDialog(this) != true) return;
        System.IO.File.WriteAllText(dlg.FileName, FanMapText());
        FanMapCopiedText.Text = "Saved to " + dlg.FileName;
    }

    private void ResetDevice_Click(object sender, RoutedEventArgs e)
    {
        var dev = _selected is { } sel
            ? _app.Engine.Devices.FirstOrDefault(d => d.Index == sel.Device)
            : GroupDeviceBox.SelectedItem as RgbDevice;
        if (dev is null)
        {
            MessageBox.Show(this, "Select something on the map first, or pick a device under Advanced.", "Control Center");
            return;
        }
        if (MessageBox.Show(this, $"Put everything on {dev.Name} back to the starting positions?", "Control Center",
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        int ramIndex = _app.Engine.Devices.Where(d => d.Kind == RgbDeviceKind.Ram)
            .OrderBy(d => d.Location, StringComparer.Ordinal).ToList().FindIndex(d => d.Index == dev.Index);
        _app.Engine.EditLayout(layout =>
        {
            bool enabled = layout.Find(dev.Name, dev.Location)?.Enabled ?? true;
            layout.Devices.RemoveAll(d => d.Name == dev.Name && d.Location == dev.Location);
            var fresh = DefaultLayout.Create(dev, Math.Max(0, ramIndex));
            fresh.Enabled = enabled;
            layout.Devices.Add(fresh);
        });
        _app.SaveSettings();
        _moves.Clear();
        MapUndoButton.IsEnabled = false;
        _selected = null;
        UpdateSelectedText();
        LoadGroups();
    }

    // ---------- advanced group table ----------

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

    private static LedGroup CloneGroup(LedGroup g) => new()
    {
        Name = g.Name, Start = g.Start, Count = g.Count, Shape = g.Shape, X = g.X, Y = g.Y, X2 = g.X2, Y2 = g.Y2,
        RadiusX = g.RadiusX, RadiusY = g.RadiusY, StartAngle = g.StartAngle, Clockwise = g.Clockwise,
    };

    // ---------- selecting and moving on the map ----------

    private void Preview_MouseDown(object sender, MouseButtonEventArgs e)
    {
        PreviewBorder.Focus();
        if (_editingPlaces)
        {
            // A click on a place is handled by its shape; a click anywhere else clears the selection.
            SelectPlace(-1);
            return;
        }
        if (_finder != null || !(CasePageActive || HuePageActive) || _drawnPoints is null) return;

        var pos = e.GetPosition(PreviewCanvas);
        int nearest = -1;
        double best = 14 * 14; // generous hit area around each LED
        for (int i = 0; i < _drawnPoints.Count; i++)
        {
            double dx = MapX(_drawnPoints[i].X) - pos.X, dy = MapY(_drawnPoints[i].Y) - pos.Y;
            double d2 = dx * dx + dy * dy;
            if (d2 < best) { best = d2; nearest = i; }
        }

        if (nearest < 0)
        {
            _selected = null;
        }
        else
        {
            var p = _drawnPoints[nearest];
            _selected = (p.Device, p.Group);
            _dragStart = pos;
            _dragging = false;
            PreviewCanvas.CaptureMouse();
        }
        ApplySelectionVisual();
        UpdateSelectedText();
        e.Handled = true;
    }

    private void Preview_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragStart is not { } start || _selected is not { } sel || !PreviewCanvas.IsMouseCaptured || _drawnPoints is null) return;
        var d = e.GetPosition(PreviewCanvas) - start;
        if (!_dragging && d.Length < 3) return;
        _dragging = true;
        for (int i = 0; i < _dots.Count && i < _drawnPoints.Count; i++)
        {
            var p = _drawnPoints[i];
            if (p.Device != sel.Device || p.Group != sel.Group) continue;
            double size = _dots[i].Width;
            Canvas.SetLeft(_dots[i], MapX(p.X) - size / 2 + d.X);
            Canvas.SetTop(_dots[i], MapY(p.Y) - size / 2 + d.Y);
        }
    }

    private void Preview_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (PreviewCanvas.IsMouseCaptured) PreviewCanvas.ReleaseMouseCapture();
        if (_dragging && _dragStart is { } start)
        {
            var d = e.GetPosition(PreviewCanvas) - start;
            MoveSelected(d.X / MapScale, d.Y / MapScale);
        }
        _dragStart = null;
        _dragging = false;
    }

    private void Preview_KeyDown(object sender, KeyEventArgs e)
    {
        if (_editingPlaces) { PlacesKeyDown(e); return; }
        if (_selected is null || !(CasePageActive || HuePageActive) || _finder != null) return;
        double step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 0.02 : 0.005;
        (double dx, double dy) = e.Key switch
        {
            Key.Left => (-step, 0.0),
            Key.Right => (step, 0.0),
            Key.Up => (0.0, -step),
            Key.Down => (0.0, step),
            _ => (0.0, 0.0),
        };
        if (dx == 0 && dy == 0) return;
        MoveSelected(dx, dy);
        e.Handled = true;
    }

    private void MoveSelected(double dx, double dy)
    {
        if (_selected is not { } sel) return;
        if (sel.Device == RgbEngine.ExtraDevice)
        {
            MoveLamp(sel.Group, dx, dy);
            return;
        }
        var dev = _app.Engine.Devices.FirstOrDefault(d => d.Index == sel.Device);
        if (dev is null) return;
        MoveGroup(dev.Name, dev.Location, sel.Group, dx, dy);
        _moves.Push((dev.Name, dev.Location, sel.Group, dx, dy));
        MapUndoButton.IsEnabled = true;
    }

    private void MoveGroup(string name, string location, string group, double dx, double dy)
    {
        _app.Engine.EditLayout(layout =>
        {
            var g = layout.Find(name, location)?.Groups.FirstOrDefault(x => x.Name == group);
            if (g is null) return;
            g.X = Math.Round(g.X + dx, 3);
            g.Y = Math.Round(g.Y + dy, 3);
            if (g.Shape == GroupShape.Line)
            {
                g.X2 = Math.Round(g.X2 + dx, 3);
                g.Y2 = Math.Round(g.Y2 + dy, 3);
            }
        });
        _app.SaveSettings();
        UpdateSelectedText();
        LoadGroups();
    }

    private void MapUndo_Click(object sender, RoutedEventArgs e) => MapUndo();

    private void MapUndo()
    {
        if (_moves.Count == 0) return;
        var (name, location, group, dx, dy) = _moves.Pop();
        if (name.Length == 0) MoveLamp(group, -dx, -dy, record: false);
        else MoveGroup(name, location, group, -dx, -dy);
        MapUndoButton.IsEnabled = _moves.Count > 0;
    }

    private void UpdateSelectedText()
    {
        if (_selected is not { } sel)
        {
            SelectedText.Text = "Nothing selected.";
            return;
        }
        if (sel.Device == RgbEngine.ExtraDevice)
        {
            var lamp = LampFor(sel.Group);
            SelectedText.Text = lamp is null ? $"Selected: {sel.Group}" : $"Selected: Hue lamp {lamp.Name}, at {lamp.X:0.000} across, {lamp.Y:0.000} down.";
            return;
        }
        var dev = _app.Engine.Devices.FirstOrDefault(d => d.Index == sel.Device);
        var g = dev is null ? null : _app.Engine.ReadLayout(l => l.Find(dev.Name, dev.Location)?.Groups.FirstOrDefault(x => x.Name == sel.Group));
        SelectedText.Text = g is null
            ? $"Selected: {sel.Group}"
            : $"Selected: {sel.Group} on {dev!.Name}, {g.Count} LEDs at {g.X:0.000} across, {g.Y:0.000} down.";
    }

    private void ApplySelectionVisual()
    {
        if (_drawnPoints is null) return;
        bool show = (CasePageActive || HuePageActive) && _selected is not null;
        for (int i = 0; i < _dots.Count && i < _drawnPoints.Count; i++)
        {
            var p = _drawnPoints[i];
            bool hit = show && p.Device == _selected!.Value.Device && p.Group == _selected.Value.Group;
            _dots[i].Stroke = hit ? Brushes.White : null;
            _dots[i].StrokeThickness = hit ? 2 : 0;
        }
    }

    // ---------- preview drawing ----------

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

    // ---------- Hue lamps on the map ----------

    private RgbSync.Core.Hue.HueLamp? LampFor(string pointName) =>
        _app.Settings.Hue.Lamps.FirstOrDefault(l => "Hue: " + l.Name == pointName);

    private void MoveLamp(string pointName, double dx, double dy, bool record = true)
    {
        if (LampFor(pointName) is not { } lamp) return;
        lamp.X = Math.Round(Math.Clamp(lamp.X + dx, -0.04, 1.04), 3);
        lamp.Y = Math.Round(Math.Clamp(lamp.Y + dy, -0.04, 1.17), 3);
        _app.Hue?.UpdatePoints();
        _app.SaveSettings();
        if (record)
        {
            _moves.Push(("", "", pointName, dx, dy));
            MapUndoButton.IsEnabled = true;
        }
        UpdateSelectedText();
        RefreshLampPlaces();
    }

    private void AddLabel(string text, double x, double y)
    {
        var t = new TextBlock { Text = text, Foreground = new SolidColorBrush(Color.FromRgb(140, 143, 150)), FontSize = 12 };
        Canvas.SetLeft(t, MapX(x) + 4);
        Canvas.SetTop(t, MapY(y) + 2);
        PreviewCanvas.Children.Add(t);
    }

    private void DrawPreview()
    {
        if (!IsVisible || WindowState == WindowState.Minimized || _dragging || _placeDrag != null) return;
        var frame = _app.Engine.LastFrame;
        if (frame is null) return;

        if (!ReferenceEquals(frame.Points, _drawnPoints))
        {
            foreach (var d in _dots) PreviewCanvas.Children.Remove(d);
            foreach (var d in _dotExtras) PreviewCanvas.Children.Remove(d);
            _dots.Clear();
            _dotExtras.Clear();
            foreach (var p in frame.Points)
            {
                bool lamp = p.Device == RgbEngine.ExtraDevice;
                double size = lamp ? LampSize : DotSize;
                var dot = new Ellipse { Width = size, Height = size, ToolTip = lamp ? p.Group.Replace("Hue: ", "Hue lamp: ") : p.Group };
                Canvas.SetLeft(dot, MapX(p.X) - size / 2);
                Canvas.SetTop(dot, MapY(p.Y) - size / 2);
                if (lamp)
                {
                    // A bulb: the coloured glass, a grey screw base under it, and the lamp's name.
                    Panel.SetZIndex(dot, 5);
                    var cap = new Rectangle { Width = 8, Height = 5, RadiusX = 1, RadiusY = 1, Fill = new SolidColorBrush(Color.FromRgb(150, 153, 160)), IsHitTestVisible = false };
                    Canvas.SetLeft(cap, MapX(p.X) - 4);
                    Canvas.SetTop(cap, MapY(p.Y) + size / 2 - 1);
                    var label = new TextBlock
                    {
                        Text = p.Group.Replace("Hue: ", ""),
                        FontSize = 10,
                        Foreground = new SolidColorBrush(Color.FromRgb(190, 193, 200)),
                        IsHitTestVisible = false,
                    };
                    label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    Canvas.SetLeft(label, Math.Clamp(MapX(p.X) - label.DesiredSize.Width / 2, 0, PreviewCanvas.Width - label.DesiredSize.Width));
                    Canvas.SetTop(label, Math.Min(MapY(p.Y) + size / 2 + 4, PreviewCanvas.Height - 12));
                    PreviewCanvas.Children.Add(cap);
                    PreviewCanvas.Children.Add(label);
                    _dotExtras.Add(cap);
                    _dotExtras.Add(label);
                }
                PreviewCanvas.Children.Add(dot);
                _dots.Add(dot);
            }
            _drawnPoints = frame.Points;
            ApplySelectionVisual();
        }

        for (int i = 0; i < _dots.Count && i < frame.Colors.Length; i++)
        {
            var c = frame.Colors[i];
            // Keep dark LEDs faintly visible so the layout is always readable.
            var shown = c == Rgb.Black ? Color.FromRgb(45, 47, 52) : Color.FromRgb(c.R, c.G, c.B);
            // The brush is kept and only its colour changes: a new one per light and frame was thousands a second.
            if (_dots[i].Fill is not SolidColorBrush { IsFrozen: false } b) _dots[i].Fill = new SolidColorBrush(shown);
            else if (b.Color != shown) b.Color = shown;
        }
    }
}
