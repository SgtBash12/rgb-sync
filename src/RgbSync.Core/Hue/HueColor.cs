using RgbSync.Core.Model;

namespace RgbSync.Core.Hue;

/// <summary>Converts sRGB to the CIE xy colour space the Hue bridge uses (Philips' recommended formula).</summary>
public static class HueColor
{
    public static (double X, double Y) ToXy(Rgb c)
    {
        static double Lin(byte v)
        {
            double s = v / 255.0;
            return s > 0.04045 ? Math.Pow((s + 0.055) / 1.055, 2.4) : s / 12.92;
        }
        double r = Lin(c.R), g = Lin(c.G), b = Lin(c.B);
        double x = r * 0.664511 + g * 0.154324 + b * 0.162028;
        double y = r * 0.283881 + g * 0.668433 + b * 0.047685;
        double z = r * 0.000088 + g * 0.072310 + b * 0.986039;
        double sum = x + y + z;
        if (sum <= 0) return (0.3227, 0.329); // white point, for black
        return (Math.Round(x / sum, 4), Math.Round(y / sum, 4));
    }

    /// <summary>Hue brightness 1..254 from the brightest channel, scaled by the lamp brightness setting. 0 means off.</summary>
    public static int Brightness(Rgb c, double scale)
    {
        double v = Math.Max(c.R, Math.Max(c.G, c.B)) / 255.0 * Math.Clamp(scale, 0, 1);
        return v < 0.01 ? 0 : Math.Clamp((int)Math.Round(v * 254), 1, 254);
    }
}
