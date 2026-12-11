using RgbSync.Core.Effects;
using RgbSync.Core.Engine;
using RgbSync.Core.Model;
using RgbSync.Core.Storage;
using Xunit;

namespace RgbSync.Tests;

public class V15Tests
{
    private static (RgbEngine Engine, FakeBackend Pc) MakeEngine(EffectSettings effect)
    {
        var pc = FakeBackend.ChristiansPc();
        pc.Connect();
        var engine = new RgbEngine(pc, new LayoutConfig(), effect) { SafeTransitions = false };
        DefaultLayout.Fill(engine.Layout, pc.Devices);
        typeof(RgbEngine).GetField("_devices", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .SetValue(engine, pc.Devices);
        return (engine, pc);
    }

    private static EffectSettings Solid(string hex) => new() { Type = EffectType.Static, Colors = new() { hex } };

    private static Rgb ColorOf(RgbEngine e, RgbDeviceKind kind, FakeBackend pc)
    {
        var f = e.LastFrame!;
        var dev = pc.Devices.First(d => d.Kind == kind);
        return f.Colors[f.Points.ToList().FindIndex(p => p.Device == dev.Index)];
    }

    [Fact]
    public void ProfilesCrossfadeSmoothly()
    {
        var (engine, pc) = MakeEngine(Solid("#FF0000"));
        engine.Render(0);
        engine.SetEffect(Solid("#0000FF"), fadeSeconds: 4);
        engine.Render(10); // fade starts here
        Assert.Equal(new Rgb(255, 0, 0), ColorOf(engine, RgbDeviceKind.Motherboard, pc));
        engine.Render(12); // halfway
        var mid = ColorOf(engine, RgbDeviceKind.Motherboard, pc);
        Assert.InRange(mid.R, 110, 145);
        Assert.InRange(mid.B, 110, 145);
        Assert.True(engine.Crossfading);
        engine.Render(14.1);
        Assert.Equal(new Rgb(0, 0, 255), ColorOf(engine, RgbDeviceKind.Motherboard, pc));
        Assert.False(engine.Crossfading);

        engine.SetEffect(Solid("#00FF00")); // live editing: at once
        engine.Render(15);
        Assert.Equal(new Rgb(0, 255, 0), ColorOf(engine, RgbDeviceKind.Motherboard, pc));
    }

    [Fact]
    public void PartsCanHaveTheirOwnEffect()
    {
        var s = Solid("#FF0000");
        s.Parts = new() { [PartKind.Ram] = Solid("#00FF00") };
        var json = System.Text.Json.JsonSerializer.Serialize(s);
        var back = System.Text.Json.JsonSerializer.Deserialize<EffectSettings>(json)!;
        Assert.Equal("#00FF00", back.Parts![PartKind.Ram].Colors[0]);
        Assert.NotSame(s.Parts[PartKind.Ram], s.Clone().Parts![PartKind.Ram]);

        var (engine, pc) = MakeEngine(back);
        engine.Render(0);
        Assert.Equal(new Rgb(0, 255, 0), ColorOf(engine, RgbDeviceKind.Ram, pc));
        Assert.Equal(new Rgb(255, 0, 0), ColorOf(engine, RgbDeviceKind.Gpu, pc));
        Assert.Equal(new Rgb(255, 0, 0), ColorOf(engine, RgbDeviceKind.Motherboard, pc));
    }

    [Fact]
    public void EveningWarmth()
    {
        var warm = RgbEngine.Warm(Rgb.White, 1);
        Assert.True(warm.R > warm.G && warm.G > warm.B);
        Assert.Equal(Rgb.White, RgbEngine.Warm(Rgb.White, 0));

        Assert.Equal(0, Schedule.WarmthAt(new TimeOnly(12, 0), "20:00", "07:00"));
        Assert.Equal(0.5, Schedule.WarmthAt(new TimeOnly(20, 45), "20:00", "07:00"), 3);
        Assert.Equal(1, Schedule.WarmthAt(new TimeOnly(1, 0), "20:00", "07:00"));
        Assert.Equal(0.5, Schedule.WarmthAt(new TimeOnly(6, 15), "20:00", "07:00"), 3);

        var (engine, pc) = MakeEngine(Solid("#FFFFFF"));
        engine.WarmthFadeSeconds = 0;
        engine.Warmth = 1;
        engine.Render(0);
        Assert.Equal(warm, ColorOf(engine, RgbDeviceKind.Motherboard, pc));
        engine.SetEffect(new EffectSettings { Type = EffectType.Screen });
        engine.Render(1);
        Assert.NotEqual(warm, ColorOf(engine, RgbDeviceKind.Motherboard, pc)); // screen sync keeps true colours
    }

    [Fact]
    public void FavouritesComeFirst()
    {
        var list = Schedule.FavoritesFirst(new[] { "A", "B", "C", "D" }, new[] { "C", "gone", "A" });
        Assert.Equal(new[] { "C", "A", "B", "D" }, list);
    }
}
