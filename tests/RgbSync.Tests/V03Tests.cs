using RgbSync.Core.Effects;
using RgbSync.Core.Engine;
using RgbSync.Core.Inputs;
using RgbSync.Core.Model;
using Xunit;

namespace RgbSync.Tests;

internal sealed class FakeScreen : IScreenSource
{
    public ScreenFrame? Latest { get; set; }

    public static ScreenFrame LeftRedRightBlue() => new(2, 1, new[] { new Rgb(255, 0, 0), new Rgb(0, 0, 255) });
}

internal sealed class FakeMetrics : IMetricSource
{
    public Dictionary<MetricKind, double> Values { get; } = new();
    public double? Read(MetricKind kind) => Values.TryGetValue(kind, out var v) ? v : null;
}

public class InputEffectTests
{
    private static readonly LedPoint Rear = new(0, 0, 0.1, 0.5, 0, "a", false);
    private static readonly LedPoint Front = new(0, 1, 0.9, 0.5, 0, "b", false);

    [Fact]
    public void ScreenMapFollowsScreenPosition()
    {
        var screen = new FakeScreen { Latest = FakeScreen.LeftRedRightBlue() };
        var e = (IFrameEffect)EffectFactory.Create(
            new EffectSettings { Type = EffectType.Screen, ScreenMode = ScreenMode.Map, Saturation = 1, Smoothing = 0 },
            new EffectInputs { Screen = screen });
        e.BeginFrame(0);
        Assert.Equal(new Rgb(255, 0, 0), e.Evaluate(Rear, 0));
        Assert.Equal(new Rgb(0, 0, 255), e.Evaluate(Front, 0));
    }

    [Fact]
    public void ScreenAverageAndSmoothing()
    {
        var screen = new FakeScreen { Latest = new ScreenFrame(1, 1, new[] { Rgb.Black }) };
        var e = (IFrameEffect)EffectFactory.Create(
            new EffectSettings { Type = EffectType.Screen, ScreenMode = ScreenMode.Average, Saturation = 1, Smoothing = 0.5 },
            new EffectInputs { Screen = screen });
        e.BeginFrame(0);
        Assert.Equal(Rgb.Black, e.Evaluate(Rear, 0));
        screen.Latest = new ScreenFrame(1, 1, new[] { Rgb.White });
        e.BeginFrame(1.0 / 30);
        // Half way after one 1/30 s step with smoothing 0.5.
        Assert.InRange(e.Evaluate(Rear, 0).R, 126, 129);
    }

    [Fact]
    public void ScreenWithoutCaptureIsDark()
    {
        var e = (IFrameEffect)EffectFactory.Create(new EffectSettings { Type = EffectType.Screen });
        e.BeginFrame(0);
        Assert.Equal(Rgb.Black, e.Evaluate(Rear, 0));
    }

    [Fact]
    public void MonitorMapsValueToPalette()
    {
        var m = new FakeMetrics();
        var e = (MonitorEffect)EffectFactory.Create(new EffectSettings
        {
            Type = EffectType.Monitor, Metric = MetricKind.GpuTemperature, MetricMin = 40, MetricMax = 80,
            Colors = new() { "#0000FF", "#FF0000" },
        }, new EffectInputs { Metrics = m });

        m.Values[MetricKind.GpuTemperature] = 40;
        e.BeginFrame(0);
        Assert.Equal(new Rgb(0, 0, 255), e.Evaluate(Rear, 0));

        m.Values[MetricKind.GpuTemperature] = 90;
        e.BeginFrame(1);
        Assert.Equal(new Rgb(255, 0, 0), e.Evaluate(Rear, 0));
        Assert.Equal(1.0, e.Level);

        m.Values[MetricKind.GpuTemperature] = 60;
        e.BeginFrame(2);
        Assert.Equal(0.5, e.Level);
    }
}

public class SafetyTests
{
    private static RgbEngine EngineFor(FakeBackend pc, EffectSettings effect)
    {
        pc.Connect();
        var engine = new RgbEngine(pc, new LayoutConfig(), effect);
        DefaultLayout.Fill(engine.Layout, pc.Devices);
        typeof(RgbEngine).GetField("_devices", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .SetValue(engine, pc.Devices);
        return engine;
    }

    private static Rgb FirstGpuLed(RgbEngine e)
    {
        var f = e.LastFrame!;
        int i = f.Points.ToList().FindIndex(p => p.Device == 2);
        return f.Colors[i];
    }

    [Fact]
    public void SafeTransitionsLimitHowFastLedsChange()
    {
        var pc = FakeBackend.ChristiansPc();
        var engine = EngineFor(pc, new EffectSettings { Type = EffectType.Static, Colors = new() { "#000000" } });
        engine.Render(0);
        engine.SetEffect(new EffectSettings { Type = EffectType.Static, Colors = new() { "#FFFFFF" } });

        // One 30 fps frame later the LED has only moved part of the way.
        engine.Render(1.0 / 30);
        Assert.InRange(FirstGpuLed(engine).R, 20, 40);
        // After 0.4 s it has arrived.
        for (int i = 2; i <= 12; i++) engine.Render(i / 30.0);
        Assert.Equal(Rgb.White, FirstGpuLed(engine));
    }

    [Fact]
    public void WithoutSafeTransitionsChangesAreInstant()
    {
        var pc = FakeBackend.ChristiansPc();
        var engine = EngineFor(pc, new EffectSettings { Type = EffectType.Static, Colors = new() { "#000000" } });
        engine.SafeTransitions = false;
        engine.Render(0);
        engine.SetEffect(new EffectSettings { Type = EffectType.Static, Colors = new() { "#FFFFFF" } });
        engine.Render(1.0 / 30);
        Assert.Equal(Rgb.White, FirstGpuLed(engine));
    }

    [Fact]
    public void BrightnessFactorDimsEverything()
    {
        var pc = FakeBackend.ChristiansPc();
        var engine = EngineFor(pc, new EffectSettings { Type = EffectType.Static, Colors = new() { "#C8C8C8" } });
        engine.SafeTransitions = false;
        engine.BrightnessFactor = 0.5;
        engine.Render(0);
        Assert.Equal(new Rgb(100, 100, 100), FirstGpuLed(engine));
        engine.BrightnessFactor = 0;
        engine.Render(0.1);
        Assert.Equal(Rgb.Black, FirstGpuLed(engine));
    }

    [Fact]
    public void FlashPulsesSoftlyThenEnds()
    {
        var pc = FakeBackend.ChristiansPc();
        var engine = EngineFor(pc, new EffectSettings { Type = EffectType.Static, Colors = new() { "#000000" } });
        engine.SafeTransitions = false;
        engine.Flash(new Rgb(0, 255, 0), pulses: 2);
        // The flash starts at the engine clock's current time; render relative to it.
        var start = ((System.Diagnostics.Stopwatch)typeof(RgbEngine)
            .GetField("_clock", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .GetValue(engine)!).Elapsed.TotalSeconds;

        engine.Render(start + RgbEngine.FlashPulseSeconds / 2);
        Assert.True(FirstGpuLed(engine).G > 240);
        engine.Render(start + RgbEngine.FlashPulseSeconds * 0.05);
        Assert.True(FirstGpuLed(engine).G < 40);
        engine.Render(start + RgbEngine.FlashPulseSeconds * 2 + 0.1);
        Assert.Equal(Rgb.Black, FirstGpuLed(engine));
    }
}

public class ScheduleTests
{
    [Theory]
    [InlineData("23:30", "23:00", "07:00", true)]
    [InlineData("03:00", "23:00", "07:00", true)]
    [InlineData("07:00", "23:00", "07:00", false)]
    [InlineData("12:00", "23:00", "07:00", false)]
    [InlineData("13:00", "12:00", "14:00", true)]
    [InlineData("13:00", "bad", "14:00", false)]
    public void NightWindow(string now, string start, string end, bool night) =>
        Assert.Equal(night, RgbSync.Core.Storage.Schedule.IsNight(TimeOnly.Parse(now), start, end));

    [Fact]
    public void AutoProfileMatchesProgramName()
    {
        var rules = new List<RgbSync.Core.Storage.AutoProfileRule>
        {
            new() { Program = "SLDWORKS", Profile = "White" },
            new() { Program = "blender.exe", Profile = "Wave" },
            new() { Program = "game", Profile = "Off", Enabled = false },
        };
        Assert.Equal("White", RgbSync.Core.Storage.Schedule.ProfileFor(rules, "sldworks"));
        Assert.Equal("Wave", RgbSync.Core.Storage.Schedule.ProfileFor(rules, "blender"));
        Assert.Null(RgbSync.Core.Storage.Schedule.ProfileFor(rules, "game"));
        Assert.Null(RgbSync.Core.Storage.Schedule.ProfileFor(rules, "explorer"));
    }

    [Fact]
    public void NewBuiltInProfilesAreAddedButDeletedOnesStayDeleted()
    {
        var dir = Path.Combine(Path.GetTempPath(), "rgbsync-test-" + Guid.NewGuid());
        try
        {
            var store = new RgbSync.Core.Storage.SettingsStore(dir);
            Assert.Contains("Screen sync", store.ListProfiles());
            store.DeleteProfile("Screen sync");
            Assert.DoesNotContain("Screen sync", store.ListProfiles());
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
