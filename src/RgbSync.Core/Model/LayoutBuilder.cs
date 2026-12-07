namespace RgbSync.Core.Model;

public static class LayoutBuilder
{
    /// <summary>Expands a group into individual LED points for the given device.</summary>
    public static IEnumerable<LedPoint> Expand(int device, LedGroup g)
    {
        for (int i = 0; i < g.Count; i++)
        {
            if (g.Shape == GroupShape.Ring)
            {
                double step = g.Count > 0 ? (double)i / g.Count : 0;
                double a = g.StartAngle + (g.Clockwise ? step : -step);
                a -= Math.Floor(a);
                double rad = a * 2 * Math.PI;
                // Screen coordinates: Y grows downwards, so +sin is clockwise.
                yield return new LedPoint(device, g.Start + i,
                    g.X + g.RadiusX * Math.Cos(rad), g.Y + g.RadiusY * Math.Sin(rad), a, g.Name, true);
            }
            else
            {
                double t = g.Count > 1 ? (double)i / (g.Count - 1) : 0.5;
                yield return new LedPoint(device, g.Start + i,
                    g.X + (g.X2 - g.X) * t, g.Y + (g.Y2 - g.Y) * t, 0, g.Name, false);
            }
        }
    }

    /// <summary>
    /// Places keyboard keys by OpenRGB's key matrix: each key sits at its column and row inside the group's box.
    /// Without a matrix the keys fall back to a line.
    /// </summary>
    public static IEnumerable<LedPoint> ExpandMatrix(RgbDevice dev, LedGroup g)
    {
        var zone = dev.Zones.FirstOrDefault(z => z.Matrix != null && g.Start >= z.Start && g.Start < z.Start + Math.Max(z.LedCount, 1));
        if (zone?.Matrix is not { } m)
        {
            foreach (var p in Expand(dev.Index, new LedGroup { Name = g.Name, Start = g.Start, Count = g.Count, Shape = GroupShape.Line, X = g.X, Y = (g.Y + g.Y2) / 2, X2 = g.X2, Y2 = (g.Y + g.Y2) / 2 }))
                yield return p;
            yield break;
        }
        int rows = m.GetLength(0), cols = m.GetLength(1);
        for (int r = 0; r < rows; r++)
            for (int c = 0; c < cols; c++)
            {
                int led = m[r, c];
                if (led < 0 || led >= zone.LedCount) continue;
                double x = g.X + (g.X2 - g.X) * (cols > 1 ? (double)c / (cols - 1) : 0.5);
                double y = g.Y + (g.Y2 - g.Y) * (rows > 1 ? (double)r / (rows - 1) : 0.5);
                yield return new LedPoint(dev.Index, zone.Start + led, x, y, 0, g.Name, false);
            }
    }

    /// <summary>Builds the LED map for all enabled devices. LEDs outside the device range are dropped.</summary>
    public static List<LedPoint> Build(IEnumerable<RgbDevice> devices, LayoutConfig layout)
    {
        var points = new List<LedPoint>();
        foreach (var dev in devices)
        {
            var dl = layout.Find(dev.Name, dev.Location);
            if (dl is null || !dl.Enabled) continue;
            foreach (var g in dl.Groups)
            {
                var expanded = g.Shape == GroupShape.Matrix ? ExpandMatrix(dev, g) : Expand(dev.Index, g);
                points.AddRange(expanded.Where(p => p.Led >= 0 && p.Led < dev.LedCount));
            }
        }
        return points;
    }
}
