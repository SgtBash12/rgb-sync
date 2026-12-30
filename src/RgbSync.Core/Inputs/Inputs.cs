using RgbSync.Core.Model;

namespace RgbSync.Core.Inputs;

/// <summary>A small, downscaled copy of the screen. Lives in memory only; it is never saved or sent anywhere.</summary>
public sealed class ScreenFrame
{
    public ScreenFrame(int width, int height, Rgb[] pixels)
    {
        if (width <= 0 || height <= 0 || pixels.Length != width * height)
            throw new ArgumentException("Pixel count does not match the frame size.");
        Width = width;
        Height = height;
        Pixels = pixels;
    }

    public int Width { get; }
    public int Height { get; }
    public Rgb[] Pixels { get; }

    /// <summary>Colour at a normalised position (0..1 on both axes).</summary>
    public Rgb At(double x, double y)
    {
        int ix = Math.Clamp((int)(x * Width), 0, Width - 1);
        int iy = Math.Clamp((int)(y * Height), 0, Height - 1);
        return Pixels[iy * Width + ix];
    }

    public Rgb Average()
    {
        long r = 0, g = 0, b = 0;
        foreach (var p in Pixels) { r += p.R; g += p.G; b += p.B; }
        int n = Pixels.Length;
        return new Rgb((byte)(r / n), (byte)(g / n), (byte)(b / n));
    }
}

public interface IScreenSource
{
    /// <summary>The newest captured frame, or null when nothing has been captured yet.</summary>
    ScreenFrame? Latest { get; }
}

public enum MetricKind
{
    GpuTemperature,
    GpuLoad,
    CpuLoad,
    CpuTemperature,
}

public static class MetricKinds
{
    public static bool IsTemperature(this MetricKind k) => k is MetricKind.GpuTemperature or MetricKind.CpuTemperature;
}

public interface IMetricSource
{
    /// <summary>Latest value: °C for temperatures, 0..100 for loads. Null when not available.</summary>
    double? Read(MetricKind kind);
}

/// <summary>Live inputs that some effects read. Either may be missing (for example in tests).</summary>
public sealed class EffectInputs
{
    public IScreenSource? Screen { get; init; }
    public IMetricSource? Metrics { get; init; }

    public static readonly EffectInputs None = new();
}
