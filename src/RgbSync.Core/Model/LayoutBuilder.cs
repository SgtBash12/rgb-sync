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

    /// <summary>Builds the LED map for all enabled devices. LEDs outside the device range are dropped.</summary>
    public static List<LedPoint> Build(IEnumerable<RgbDevice> devices, LayoutConfig layout)
    {
        var points = new List<LedPoint>();
        foreach (var dev in devices)
        {
            var dl = layout.Find(dev.Name, dev.Location);
            if (dl is null || !dl.Enabled) continue;
            foreach (var g in dl.Groups)
                points.AddRange(Expand(dev.Index, g).Where(p => p.Led >= 0 && p.Led < dev.LedCount));
        }
        return points;
    }
}
