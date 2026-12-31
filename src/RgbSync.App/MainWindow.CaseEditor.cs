using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using RgbSync.Core.Model;

namespace RgbSync.App;

/// <summary>"Your case": pick a case type and edit the places where fans can sit, so Control Center fits any build.</summary>
public partial class MainWindow
{
    private static readonly int[] PlaceSizes = { 60, 80, 92, 120, 140, 200 };
    private static readonly string[] FacingNames =
    {
        "Facing you (side fan, pump head)",
        "Standing (front or rear fan, seen from the edge)",
        "Lying (top or bottom fan, seen from the edge)",
    };

    private bool _editingPlaces;
    private int _placeIndex = -1;
    private bool _placeFieldsLoading;
    private (Point Start, int Index, FrameworkElement Shape, double Left, double Top, bool Moved)? _placeDrag;
    private readonly Stack<List<FanSlot>> _placeUndo = new();

    private void InitCaseEditor()
    {
        CasePresetBox.ItemsSource = CasePresets.All.Keys.ToList();
        CasePresetBox.SelectedItem = CasePresets.All.ContainsKey(_app.Settings.CasePreset) ? _app.Settings.CasePreset : CasePresets.Default;
        PlaceFacingBox.ItemsSource = FacingNames;
        PlaceSizeBox.ItemsSource = PlaceSizes.Select(s => s == 60 ? "60 mm (pump head)" : $"{s} mm fan").ToList();
        UpdateCaseNowText();
    }

    private void UpdateCaseNowText()
    {
        var name = _app.Settings.CasePreset;
        bool changed = CasePresets.All.TryGetValue(name, out var preset) && !preset.SequenceEqual(_app.Slots);
        CaseNowText.Text = $"Now: {name}{(changed ? ", with your changes" : "")}. {_app.Slots.Count} places.";
    }

    private void UsePreset_Click(object sender, RoutedEventArgs e)
    {
        if (CasePresetBox.SelectedItem is not string name || !CasePresets.All.TryGetValue(name, out var preset)) return;
        if (MessageBox.Show(this,
                $"Use \"{name}\"?\n\nThe places in the picture are replaced. Fans you already found stay lit where they are now. " +
                "Run Find your fans again afterwards to put them in the new places.",
                "Control Center", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        _placeUndo.Push(_app.Slots.ToList());
        PlacesUndoButton.IsEnabled = true;
        _app.Settings.CasePreset = name;
        _app.Settings.Slots = name == CasePresets.Default ? null : preset.ToList();
        _app.SaveSettings();
        _placeIndex = -1;
        AfterPlacesChanged();
        if (name.StartsWith("Empty", StringComparison.Ordinal) && !_editingPlaces) StartEditingPlaces();
    }

    // ---------- edit mode ----------

    private void EditPlaces_Click(object sender, RoutedEventArgs e)
    {
        if (_editingPlaces) StopEditingPlaces();
        else StartEditingPlaces();
    }

    private void StartEditingPlaces()
    {
        if (_finder != null) return;
        _editingPlaces = true;
        _selected = null;
        ApplySelectionVisual();
        UpdateSelectedText();
        PlacesEditor.Visibility = Visibility.Visible;
        EditPlacesButton.Content = "Done editing";
        SelectPlace(-1);
        UpdatePreviewTitle();
        PreviewBorder.Focus();
    }

    private void StopEditingPlaces()
    {
        CommitPlaceName();
        _editingPlaces = false;
        _placeDrag = null;
        PlacesEditor.Visibility = Visibility.Collapsed;
        EditPlacesButton.Content = "Edit places";
        ClearSlotOverlay();
        UpdatePreviewTitle();
    }

    private void SelectPlace(int index)
    {
        _placeIndex = index < _app.Slots.Count ? index : -1;
        LoadPlaceFields();
        DrawPlacesOverlay();
    }

    private void LoadPlaceFields()
    {
        _placeFieldsLoading = true;
        PlaceProblemText.Visibility = Visibility.Collapsed;
        bool any = _placeIndex >= 0;
        PlaceFields.IsEnabled = any;
        RemovePlaceButton.IsEnabled = any;
        if (any)
        {
            var slot = _app.Slots[_placeIndex];
            PlaceNameBox.Text = slot.Name;
            PlaceFacingBox.SelectedIndex = (int)CasePresets.FacingOf(slot);
            int mm = CasePresets.MillimetresOf(slot);
            PlaceSizeBox.SelectedIndex = Array.IndexOf(PlaceSizes, PlaceSizes.OrderBy(s => Math.Abs(s - mm)).First());
        }
        else
        {
            PlaceNameBox.Text = "";
            PlaceFacingBox.SelectedIndex = -1;
            PlaceSizeBox.SelectedIndex = -1;
        }
        _placeFieldsLoading = false;
    }

    /// <summary>Replaces one place, moves the fan rings found there with it, and saves.</summary>
    private void ChangePlace(int index, FanSlot now, bool undoable = true)
    {
        var list = _app.Slots.ToList();
        if (index < 0 || index >= list.Count) return;
        var old = list[index];
        if (old == now) return;
        if (undoable)
        {
            _placeUndo.Push(list.ToList());
            PlacesUndoButton.IsEnabled = true;
        }
        list[index] = now;
        _app.Settings.Slots = list;
        _app.Engine.EditLayout(l => CasePresets.SyncRings(l, old, now));
        _app.SaveSettings();
        AfterPlacesChanged();
    }

    private void AfterPlacesChanged()
    {
        UpdateCaseNowText();
        if (!_editingPlaces) return;
        LoadPlaceFields();
        DrawPlacesOverlay();
        LoadGroups();
    }

    private void PlacesUndo_Click(object sender, RoutedEventArgs e) => PlacesUndo();

    private void PlacesUndo()
    {
        if (_placeUndo.Count == 0) return;
        var before = _placeUndo.Pop();
        var now = _app.Slots.ToList();
        if (before.Count == now.Count)
            _app.Engine.EditLayout(l =>
            {
                for (int i = 0; i < now.Count; i++)
                    if (now[i] != before[i]) CasePresets.SyncRings(l, now[i], before[i]);
            });
        _app.Settings.Slots = before;
        if (_placeIndex >= before.Count) _placeIndex = -1;
        _app.SaveSettings();
        PlacesUndoButton.IsEnabled = _placeUndo.Count > 0;
        AfterPlacesChanged();
    }

    private void AddPlace_Click(object sender, RoutedEventArgs e)
    {
        var list = _app.Slots.ToList();
        _placeUndo.Push(list.ToList());
        PlacesUndoButton.IsEnabled = true;
        list.Add(CasePresets.Make(CasePresets.FreeName(list), 0.5, 0.45, 120, SlotFacing.FacingYou));
        _app.Settings.Slots = list;
        _app.SaveSettings();
        _placeIndex = list.Count - 1;
        AfterPlacesChanged();
        PlaceNameBox.Focus();
        PlaceNameBox.SelectAll();
    }

    private void RemovePlace_Click(object sender, RoutedEventArgs e) => RemovePlace();

    private void RemovePlace()
    {
        if (_placeIndex < 0) return;
        var list = _app.Slots.ToList();
        _placeUndo.Push(list.ToList());
        PlacesUndoButton.IsEnabled = true;
        list.RemoveAt(_placeIndex);
        _app.Settings.Slots = list;
        _app.SaveSettings();
        _placeIndex = -1;
        AfterPlacesChanged();
    }

    private void PlaceName_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        CommitPlaceName();
        e.Handled = true;
    }

    private void PlaceName_Commit(object sender, RoutedEventArgs e) => CommitPlaceName();

    private void CommitPlaceName()
    {
        if (_placeFieldsLoading || _placeIndex < 0 || _placeIndex >= _app.Slots.Count) return;
        var old = _app.Slots[_placeIndex];
        var name = PlaceNameBox.Text.Trim();
        if (name == old.Name) return;
        string? problem = name.Length == 0 ? "A place needs a name."
            : _app.Slots.Any(s => s.Name == name) ? $"There is already a place called \"{name}\"."
            : null;
        if (problem != null)
        {
            PlaceProblemText.Text = problem + " The old name was kept.";
            PlaceProblemText.Visibility = Visibility.Visible;
            _placeFieldsLoading = true;
            PlaceNameBox.Text = old.Name;
            _placeFieldsLoading = false;
            return;
        }
        ChangePlace(_placeIndex, old with { Name = name });
    }

    private void PlaceShape_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_placeFieldsLoading || _placeIndex < 0 || PlaceFacingBox.SelectedIndex < 0 || PlaceSizeBox.SelectedIndex < 0) return;
        var old = _app.Slots[_placeIndex];
        var now = CasePresets.Make(old.Name, old.X, old.Y, PlaceSizes[PlaceSizeBox.SelectedIndex], (SlotFacing)PlaceFacingBox.SelectedIndex);
        ChangePlace(_placeIndex, now);
    }

    private void MovePlace(int index, double dx, double dy)
    {
        var old = _app.Slots[index];
        ChangePlace(index, old with
        {
            X = Math.Round(Math.Clamp(old.X + dx, 0, 1), 3),
            Y = Math.Round(Math.Clamp(old.Y + dy, 0, 1), 3),
        });
    }

    private void PlacesKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Delete) { RemovePlace(); e.Handled = true; return; }
        if (_placeIndex < 0) return;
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
        MovePlace(_placeIndex, dx, dy);
        e.Handled = true;
    }

    // ---------- drawing and dragging the places ----------

    private void DrawPlacesOverlay()
    {
        ClearSlotOverlay();
        if (!_editingPlaces) return;
        var accent = (Brush)FindResource("FocusColor");
        var slots = _app.Slots;
        for (int i = 0; i < slots.Count; i++)
        {
            var slot = slots[i];
            int index = i;
            bool selected = i == _placeIndex;
            double w = Math.Max(slot.RadiusX * 2 * MapScale, 16), h = Math.Max(slot.RadiusY * 2 * MapScale, 16);
            var shape = new Ellipse
            {
                Width = w,
                Height = h,
                Stroke = selected ? Brushes.White : accent,
                StrokeThickness = selected ? 3 : 2,
                StrokeDashArray = selected ? null : new DoubleCollection { 3, 2 },
                Fill = new SolidColorBrush(selected ? Color.FromArgb(90, 138, 180, 255) : Color.FromArgb(28, 138, 180, 255)),
                Cursor = Cursors.SizeAll,
                ToolTip = slot.Name,
                Tag = i,
            };
            shape.MouseLeftButtonDown += (_, ev) => PlaceMouseDown(index, ev);
            shape.MouseMove += (_, ev) => PlaceMouseMove(ev);
            shape.MouseLeftButtonUp += (_, ev) => PlaceMouseUp(ev);
            Canvas.SetLeft(shape, MapX(slot.X) - w / 2);
            Canvas.SetTop(shape, MapY(slot.Y) - h / 2);
            Panel.SetZIndex(shape, selected ? 12 : 10);
            PreviewCanvas.Children.Add(shape);
            _slotShapes.Add(shape);

            if (!selected) continue;
            var label = new TextBlock { Text = slot.Name, Foreground = Brushes.White, FontSize = 12, IsHitTestVisible = false };
            Canvas.SetLeft(label, Math.Clamp(MapX(slot.X) - 40, 0, 400));
            Canvas.SetTop(label, MapY(slot.Y) + h / 2 + 2);
            Panel.SetZIndex(label, 13);
            PreviewCanvas.Children.Add(label);
            _slotShapes.Add(label);
        }
    }

    private void PlaceMouseDown(int index, MouseButtonEventArgs e)
    {
        e.Handled = true;
        PreviewBorder.Focus(); // may commit a typed name, which redraws the shapes
        CommitPlaceName();
        if (index != _placeIndex)
        {
            _placeIndex = index;
            LoadPlaceFields();
            DrawPlacesOverlay();
        }
        if (_slotShapes.OfType<Ellipse>().FirstOrDefault(el => el.Tag is int t && t == index) is not { } shape) return;
        _placeDrag = (e.GetPosition(PreviewCanvas), index, shape, Canvas.GetLeft(shape), Canvas.GetTop(shape), false);
        shape.CaptureMouse();
    }

    private void PlaceMouseMove(MouseEventArgs e)
    {
        if (_placeDrag is not { } d) return;
        var delta = e.GetPosition(PreviewCanvas) - d.Start;
        if (!d.Moved && delta.Length < 3) return;
        _placeDrag = d with { Moved = true };
        Canvas.SetLeft(d.Shape, d.Left + delta.X);
        Canvas.SetTop(d.Shape, d.Top + delta.Y);
    }

    private void PlaceMouseUp(MouseButtonEventArgs e)
    {
        if (_placeDrag is not { } d) return;
        _placeDrag = null;
        d.Shape.ReleaseMouseCapture();
        e.Handled = true;
        if (!d.Moved) return;
        var delta = e.GetPosition(PreviewCanvas) - d.Start;
        MovePlace(d.Index, delta.X / MapScale, delta.Y / MapScale);
    }
}
