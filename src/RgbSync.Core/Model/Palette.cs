namespace RgbSync.Core.Model;

public static class Palette
{
    /// <summary>Samples a palette at position <paramref name="pos"/>. When wrapping, the last colour blends back into the first.</summary>
    public static Rgb Sample(IReadOnlyList<Rgb> colors, double pos, bool wrap = true)
    {
        if (colors.Count == 0) return Rgb.Black;
        if (colors.Count == 1) return colors[0];
        if (wrap)
        {
            pos -= Math.Floor(pos);
            double scaled = pos * colors.Count;
            int i = (int)Math.Floor(scaled) % colors.Count;
            return Rgb.Lerp(colors[i], colors[(i + 1) % colors.Count], scaled - Math.Floor(scaled));
        }
        else
        {
            pos = Math.Clamp(pos, 0, 1);
            double scaled = pos * (colors.Count - 1);
            int i = Math.Min((int)Math.Floor(scaled), colors.Count - 2);
            return Rgb.Lerp(colors[i], colors[i + 1], scaled - i);
        }
    }
}
