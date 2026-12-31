using RgbSync.Core.Effects;
using RgbSync.Core.Engine;
using RgbSync.Core.Model;
using RgbSync.Core.Storage;
using Xunit;

namespace RgbSync.Tests;

public class ColorTests
{
    [Theory]
    [InlineData("#FF8000", 255, 128, 0)]
    [InlineData("00ff00", 0, 255, 0)]
    public void ParsesHex(string text, int r, int g, int b) =>
        Assert.Equal(new Rgb((byte)r, (byte)g, (byte)b), Rgb.Parse(text));

    [Theory]
    [InlineData("")]
    [InlineData("#12345")]
    [InlineData("#GGGGGG")]
    public void RejectsBadHex(string text) => Assert.False(Rgb.TryParse(text, out _));

    [Fact]
    public void HsvPrimaries()
    {
        Assert.Equal(new Rgb(255, 0, 0), Rgb.FromHsv(0, 1, 1));
        Assert.Equal(new Rgb(0, 255, 0), Rgb.FromHsv(1.0 / 3, 1, 1));
        Assert.Equal(new Rgb(0, 0, 255), Rgb.FromHsv(2.0 / 3, 1, 1));
        Assert.Equal(new Rgb(255, 0, 0), Rgb.FromHsv(1.0, 1, 1));
    }

    [Fact]
    public void PaletteWrapsBackToFirstColour()
    {
        var p = new[] { new Rgb(255, 0, 0), new Rgb(0, 0, 255) };
        Assert.Equal(p[0], Palette.Sample(p, 0));
        Assert.Equal(p[1], Palette.Sample(p, 0.5));
        Assert.Equal(p[0], Palette.Sample(p, 1.0));
        Assert.Equal(p[1], Palette.Sample(p, 1.0, wrap: false));
    }
}

public class LayoutTests
{
    [Fact]
    public void RingLedsSitAroundCentre()
    {
        var g = new LedGroup { Shape = GroupShape.Ring, Count = 12, X = 0.5, Y = 0.5, RadiusX = 0.1, RadiusY = 0.1 };
        var pts = LayoutBuilder.Expand(0, g).ToList();
        Assert.Equal(12, pts.Count);
        Assert.All(pts, p => Assert.InRange(Math.Sqrt(Math.Pow(p.X - 0.5, 2) + Math.Pow(p.Y - 0.5, 2)), 0.0999, 0.1001));
        Assert.Equal(0, pts[0].Angle, 6);
        Assert.Equal(0.25, pts[3].Angle, 6);
        Assert.All(pts, p => Assert.True(p.IsRing));
    }

    [Fact]
    public void DefaultLayoutCoversEveryCaseDevice()
    {
        var pc = FakeBackend.ChristiansPc();
        var layout = new LayoutConfig();
        DefaultLayout.Fill(layout, pc.Devices);
        Assert.Equal(5, layout.Devices.Count);
        Assert.True(layout.Find("Corsair Strafe MK.2", "HID: usb2")!.Enabled);

        var pts = LayoutBuilder.Build(pc.Devices, layout);
        // 10 + 10 + 1 + 133 in the case, plus 120 keyboard keys below it.
        Assert.Equal(274, pts.Count);
        Assert.All(pts.Where(p => !p.Group.StartsWith("Keyboard")), p => { Assert.InRange(p.X, 0, 1); Assert.InRange(p.Y, 0, 1); });
        Assert.All(pts.Where(p => p.Group.StartsWith("Keyboard")), p => Assert.True(p.Y > 1));
        // The two identical RAM sticks get separate positions.
        var ram = pts.Where(p => p.Group.StartsWith("RAM")).Select(p => p.X).Distinct().Count();
        Assert.Equal(2, ram);
    }

    [Fact]
    public void FillKeepsExistingLayouts()
    {
        var pc = FakeBackend.ChristiansPc();
        var layout = new LayoutConfig();
        DefaultLayout.Fill(layout, pc.Devices);
        layout.Devices[0].Groups[0].X = 0.123;
        DefaultLayout.Fill(layout, pc.Devices);
        Assert.Equal(5, layout.Devices.Count);
        Assert.Equal(0.123, layout.Devices[0].Groups[0].X);
    }

    [Fact]
    public void ChainMapperSplitsHeaderIntoFans()
    {
        var pc = FakeBackend.ChristiansPc();
        var board = pc.Devices[3];
        var layout = new LayoutConfig();
        DefaultLayout.Fill(layout, pc.Devices);
        var dl = layout.Find(board.Name, board.Location)!;
        var zone = board.Zones[1]; // ARGB_V2_1, 48 LEDs = pump + 3 radiator fans

        Assert.Equal(4, ChainMapper.ChunkCount(zone, 12));
        ChainMapper.Apply(dl, zone, 12, new[] { "Pump head", "Radiator fan 1 (rear)", null, "Radiator fan 3 (front)" });

        var rings = dl.Groups.Where(g => g.Shape == GroupShape.Ring).ToList();
        Assert.Equal(3, rings.Count);
        Assert.Equal(13, rings[0].Start);
        Assert.Equal("Pump head", rings[0].Name);
        Assert.Equal(13 + 36, rings[2].Start);
        // The I/O cover and other headers are untouched.
        Assert.Contains(dl.Groups, g => g.Name == "I/O Cover");
        Assert.Contains(dl.Groups, g => g.Name == "ARGB_V2_2");
        Assert.DoesNotContain(dl.Groups, g => g.Name == "ARGB_V2_1");

        Assert.Equal(new string?[] { "Pump head", "Radiator fan 1 (rear)", null, "Radiator fan 3 (front)" },
            ChainMapper.Current(dl, zone, 12));
    }

    [Fact]
    public void ChainMapperHandlesShortLastFan()
    {
        var zone = new RgbZone(1, "ARGB_V2_2", 10, 30, 0, 1024);
        Assert.Equal(3, ChainMapper.ChunkCount(zone, 12));
        Assert.Equal((34, 6), ChainMapper.Chunk(zone, 12, 2));
    }
}

public class EffectTests
{
    private static readonly LedPoint Rear = new(0, 0, 0.0, 0.5, 0, "a", false);
    private static readonly LedPoint Front = new(0, 1, 1.0, 0.5, 0, "b", false);

    [Theory]
    [MemberData(nameof(AllTypes))]
    public void EveryEffectRendersWithoutThrowing(EffectType type)
    {
        var s = BuiltInProfiles.All["Day cycle"].Clone();
        s.Type = type;
        var e = EffectFactory.Create(s);
        for (double t = 0; t < 30; t += 0.37)
        {
            e.Evaluate(Rear, t);
            e.Evaluate(new LedPoint(0, 2, 0.5, 0.5, 0.3, "ring", true), t);
        }
    }

    public static IEnumerable<object[]> AllTypes() => Enum.GetValues<EffectType>().Select(t => new object[] { t });

    [Fact]
    public void EffectsCopeWithEmptyPalette()
    {
        foreach (var type in Enum.GetValues<EffectType>())
        {
            var e = EffectFactory.Create(new EffectSettings { Type = type, Colors = new(), Keyframes = new() });
            e.Evaluate(Rear, 1.5);
        }
    }

    [Fact]
    public void WaveMovesTowardsChosenDirection()
    {
        // Direction 0 = towards the front: the colour at the rear now reaches the front a bit later.
        var e = EffectFactory.Create(new EffectSettings
        {
            Type = EffectType.Wave, Colors = new() { "#FF0000", "#00FF00", "#0000FF", "#FFFFFF" }, Scale = 0.25, Speed = 0.25, Direction = 0,
        });
        var atRearNow = e.Evaluate(Rear, 0);
        // Front is 1.0 further along; at scale 0.25 and speed 0.25 that is 1 second.
        Assert.Equal(atRearNow, e.Evaluate(Front, 1.0));
    }

    [Fact]
    public void GradientRunsFromFirstToLastColour()
    {
        var e = EffectFactory.Create(new EffectSettings { Type = EffectType.Gradient, Colors = new() { "#FF0000", "#0000FF" }, Direction = 0, Scale = 1 });
        Assert.Equal(new Rgb(255, 0, 0), e.Evaluate(Rear, 0));
        Assert.Equal(new Rgb(0, 0, 255), e.Evaluate(Front, 0));
    }

    [Fact]
    public void KeyframesBlendBetweenFrames()
    {
        var e = EffectFactory.Create(new EffectSettings
        {
            Type = EffectType.Keyframes, LoopBlend = 2,
            Keyframes = new()
            {
                new() { Time = 0, Colors = new() { "#000000" } },
                new() { Time = 2, Colors = new() { "#FFFFFF" } },
            },
        });
        Assert.Equal(Rgb.Black, e.Evaluate(Rear, 0));
        Assert.Equal(new Rgb(128, 128, 128), e.Evaluate(Rear, 1));
        Assert.Equal(Rgb.White, e.Evaluate(Rear, 2));
        // Loop: blends back to black over 2 s, then repeats.
        Assert.Equal(new Rgb(128, 128, 128), e.Evaluate(Rear, 3));
        Assert.Equal(Rgb.Black, e.Evaluate(Rear, 4));
    }

    [Fact]
    public void RainbowFansTurnAndPulseAroundEveryHub()
    {
        var fan = DefaultLayout.RingFromSlot(DefaultLayout.FindSlot("Rear fan (140 mm)")!, 0, 12);
        var leds = LayoutBuilder.Expand(0, fan).ToList();
        var e = EffectFactory.Create(new EffectSettings { Type = EffectType.RainbowFans, Speed = 0.25, Pulse = 0.5 });
        Assert.Equal(12, leds.Select(p => e.Evaluate(p, 0)).Distinct().Count());
        // A quarter of a turn later the colours moved three LEDs along, and the light is dimmer.
        static double Hue(Rgb c) => System.Drawing.Color.FromArgb(c.R, c.G, c.B).GetHue();
        static int Light(Rgb c) => Math.Max(c.R, Math.Max(c.G, c.B));
        Assert.Equal(Hue(e.Evaluate(leds[2], 0)), Hue(e.Evaluate(leds[5], 1)), 1.5);
        Assert.Equal(255, Light(e.Evaluate(leds[0], 0)));
        Assert.InRange(Light(e.Evaluate(leds[0], 2)), 126, 129);
        // Memory has no ring: the whole stick is one colour.
        var ram = LayoutBuilder.Expand(1, DefaultLayout.Line("RAM", 0, 6, 0.51, 0.12, 0.51, 0.36)).Select(p => e.Evaluate(p, 3)).Distinct();
        Assert.Single(ram);
        // Steady when the pulse is off.
        var steady = EffectFactory.Create(new EffectSettings { Type = EffectType.RainbowFans, Speed = 0.25, Pulse = 0 });
        Assert.Equal(255, Light(steady.Evaluate(leds[0], 2)));
    }

    [Fact]
    public void RainbowSweepGoesOnceAcrossTheCase()
    {
        var e = EffectFactory.Create(BuiltInProfiles.All["Rainbow sweep"]);
        double Hue(string slot)
        {
            var s = DefaultLayout.FindSlot(slot)!;
            var c = e.Evaluate(new LedPoint(0, 0, s.X, s.Y, 0, "", true), 0);
            return System.Drawing.Color.FromArgb(c.R, c.G, c.B).GetHue();
        }
        Assert.InRange(Hue("Rear fan (140 mm)"), 280, 330);
        Assert.InRange(Hue("Pump head"), 210, 250);
        Assert.InRange(Hue("Front fan 2 (middle)"), 0, 30);
    }

    [Fact]
    public void ChristmasShowsRedAndGreenOnEveryFanAndOnTheMemory()
    {
        var e = EffectFactory.Create(new EffectSettings { Type = EffectType.Christmas, Speed = 0.05, Pulse = 0 });
        var fan = LayoutBuilder.Expand(3, DefaultLayout.RingFromSlot(DefaultLayout.Slots[3], 0, 12)).Select(p => e.Evaluate(p, 7)).ToList();
        Assert.Contains(fan, c => c.R > 200 && c.G < 30);
        Assert.Contains(fan, c => c.G > 150 && c.R < 30);
        // The two sticks are never the same colour.
        Rgb Stick(int i) => e.Evaluate(new LedPoint(i, 0, 0.51 + 0.03 * i, 0.2, 0, "RAM", false), 0);
        Assert.NotEqual(Stick(0), Stick(1));
    }

    [Fact]
    public void GoldStaysRichAndMovesSlowly()
    {
        var steady = BuiltInProfiles.All["Gold"].Clone();
        steady.Pulse = 0;
        var e = EffectFactory.Create(steady);
        var leds = DefaultLayout.Slots.SelectMany((s, i) => LayoutBuilder.Expand(0, DefaultLayout.RingFromSlot(s, i * 12, 12))).ToList();
        int low = 255, high = 0;
        foreach (var p in leds)
            for (int f = 0; f < 1800; f++)
            {
                var c = e.Evaluate(p, f / 30.0);
                Assert.True(c.B <= 25 && c.G > c.R * 0.3 && c.G < c.R * 0.8, $"{c} isn't gold");
                low = Math.Min(low, c.R); high = Math.Max(high, c.R);
                var next = e.Evaluate(p, (f + 1) / 30.0);
                Assert.True(Math.Abs(c.R - next.R) <= 10 && Math.Abs(c.G - next.G) <= 10);
            }
        Assert.True(low < 200 && high == 255);

        // With the pulse, every light dims by the same share at the same time, and softly.
        var breathing = EffectFactory.Create(BuiltInProfiles.All["Gold"]);
        for (int f = 0; f < 600; f++)
        {
            var share = leds.Select(p => (double)breathing.Evaluate(p, f / 30.0).R / e.Evaluate(p, f / 30.0).R).ToList();
            Assert.InRange(share.Max() - share.Min(), 0, 0.02);
            Assert.InRange(share[0], 0.48, 1);
            Assert.True(Math.Abs(breathing.Evaluate(leds[0], f / 30.0).R - breathing.Evaluate(leds[0], (f + 1) / 30.0).R) <= 10);
        }
        Assert.True(breathing.Evaluate(leds[0], 1 / 0.06 / 4).R < 0.55 * e.Evaluate(leds[0], 1 / 0.06 / 4).R);
    }

    [Fact]
    public void FireworksBloomAndFadeWithoutFlashing()
    {
        var e = EffectFactory.Create(BuiltInProfiles.All["Fireworks"]);
        var again = EffectFactory.Create(BuiltInProfiles.All["Fireworks"]);
        var leds = DefaultLayout.Slots.SelectMany((s, i) => LayoutBuilder.Expand(0, DefaultLayout.RingFromSlot(s, i * 12, 12))).ToList();
        var last = new int[leds.Count];
        int step = 0, brightest = 0;
        for (int f = 0; f < 1800; f++)
            for (int i = 0; i < leds.Count; i++)
            {
                var c = e.Evaluate(leds[i], f / 30.0);
                Assert.Equal(c, again.Evaluate(leds[i], f / 30.0));
                int light = Math.Max(c.R, Math.Max(c.G, c.B));
                if (f > 0) step = Math.Max(step, Math.Abs(light - last[i]));
                last[i] = light;
                brightest = Math.Max(brightest, light);
                // Bold colours only: overlapping bursts must not wash out to white.
                if (light > 120) Assert.True(Math.Min(c.R, Math.Min(c.G, c.B)) < light * 0.45, $"{c} is pale");
            }
        Assert.True(brightest > 200);
        Assert.InRange(step, 1, 45); // from dark to full in no less than about a fifth of a second
    }

    [Fact]
    public void SpinLightsHeadBrightest()
    {
        var e = EffectFactory.Create(new EffectSettings { Type = EffectType.Spin, Colors = new() { "#FFFFFF" }, Speed = 1, TailLength = 0.5 });
        var head = new LedPoint(0, 0, 0.5, 0.5, 0.25, "f", true);
        var behind = new LedPoint(0, 1, 0.5, 0.5, 0.0, "f", true);
        var ahead = new LedPoint(0, 2, 0.5, 0.5, 0.5, "f", true);
        Assert.Equal(Rgb.White, e.Evaluate(head, 0.25));
        Assert.True(e.Evaluate(behind, 0.25).R < 255);
        Assert.True(e.Evaluate(ahead, 0.25).R < 30);
    }
}

public class EngineTests
{
    [Fact]
    public void RendersAndSendsOnlyEnabledDevices()
    {
        var pc = FakeBackend.ChristiansPc();
        using var engine = new RgbEngine(pc, new LayoutConfig(), new EffectSettings { Type = EffectType.Static, Colors = new() { "#102030" } });
        engine.Start();
        SpinWait.SpinUntil(() => pc.Sent.Count >= 4, TimeSpan.FromSeconds(5));
        engine.Stop(applyFallback: false);

        Assert.True(pc.Sent.ContainsKey(0) && pc.Sent.ContainsKey(1) && pc.Sent.ContainsKey(2) && pc.Sent.ContainsKey(3));
        Assert.True(pc.Sent.ContainsKey(4)); // keyboard joins in since v0.5
        Assert.All(pc.Sent[3], c => Assert.Equal(new Rgb(0x10, 0x20, 0x30), c));
        Assert.Contains(3, pc.Prepared);
    }

    [Fact]
    public void StaticEffectIsNotResentEveryFrame()
    {
        var pc = FakeBackend.ChristiansPc();
        using var engine = new RgbEngine(pc, new LayoutConfig(), new EffectSettings { Type = EffectType.Static, Colors = new() { "#FFFFFF" } });
        engine.Start();
        Thread.Sleep(600);
        engine.Stop(applyFallback: false);
        Assert.InRange(pc.SendCount, 5, 5); // once per device, keyboard included
    }

    [Fact]
    public void IdentifyLightsOnlyTheChosenRange()
    {
        var pc = FakeBackend.ChristiansPc();
        pc.Connect();
        var engine = new RgbEngine(pc, new LayoutConfig(), new EffectSettings { Type = EffectType.Static, Colors = new() { "#FF0000" } });
        // Connect through the engine's own path so the starting layout is filled in.
        var layout = engine.Layout;
        DefaultLayout.Fill(layout, pc.Devices);
        typeof(RgbEngine).GetField("_devices", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .SetValue(engine, pc.Devices);

        engine.SetIdentify(new IdentifyTarget(3, 13, 12, Rgb.White));
        engine.Render(0);
        var frame = engine.LastFrame!;
        var lit = frame.Points.Select((p, i) => (p, c: frame.Colors[i])).Where(x => x.c != Rgb.Black).ToList();
        Assert.Equal(12, lit.Count);
        Assert.All(lit, x => { Assert.Equal(3, x.p.Device); Assert.InRange(x.p.Led, 13, 24); });
    }

    [Fact]
    public void FallbackColourAppliedOnStop()
    {
        var pc = FakeBackend.ChristiansPc();
        var engine = new RgbEngine(pc, new LayoutConfig(), new EffectSettings { Type = EffectType.Rainbow })
        {
            FallbackColor = new Rgb(1, 2, 3),
        };
        engine.Start();
        SpinWait.SpinUntil(() => pc.Sent.Count >= 4, TimeSpan.FromSeconds(5));
        engine.Stop(applyFallback: true);
        Assert.All(pc.Sent[3], c => Assert.Equal(new Rgb(1, 2, 3), c));
    }
}

public class StoreTests
{
    [Fact]
    public void LockChoiceKeepsWhatOlderVersionsSaved()
    {
        static AppSettings Read(string json) => System.Text.Json.JsonSerializer.Deserialize<AppSettings>(json, SettingsStore.Json)!;
        Assert.Equal(LockedLights.Off, Read("{}").WhenLocked);
        Assert.Equal(LockedLights.Off, Read("{\"OffWhenLocked\": true}").WhenLocked);
        Assert.Equal(LockedLights.DimWhenAway, Read("{\"OffWhenLocked\": false}").WhenLocked);
        foreach (var choice in Enum.GetValues<LockedLights>())
        {
            var json = System.Text.Json.JsonSerializer.Serialize(new AppSettings { WhenLocked = choice }, SettingsStore.Json);
            Assert.Equal(choice, Read(json).WhenLocked);
        }
    }

    [Fact]
    public void SettingsAndProfilesRoundTrip()
    {
        var dir = Path.Combine(Path.GetTempPath(), "rgbsync-test-" + Guid.NewGuid());
        try
        {
            var store = new SettingsStore(dir);
            Assert.Contains("Ocean wave", store.ListProfiles());

            var s = store.LoadSettings();
            s.Brightness = 0.4;
            DefaultLayout.Fill(s.Layout, FakeBackend.ChristiansPc().Devices);
            store.SaveSettings(s);
            var back = store.LoadSettings();
            Assert.Equal(0.4, back.Brightness);
            Assert.Equal(5, back.Layout.Devices.Count);

            store.SaveProfile("Mine", BuiltInProfiles.All["Day cycle"]);
            Assert.Equal(EffectType.Keyframes, store.LoadProfile("Mine").Type);
            Assert.Equal(4, store.LoadProfile("Mine").Keyframes.Count);
            Assert.Contains("\"Keyframes\"", File.ReadAllText(Path.Combine(dir, "profiles", "Mine.json")));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void OldLayoutIsReplacedByNewDefaults()
    {
        var dir = Path.Combine(Path.GetTempPath(), "rgbsync-test-" + Guid.NewGuid());
        try
        {
            var store = new SettingsStore(dir);
            var old = new AppSettings { LayoutVersion = 1, Brightness = 0.7 };
            DefaultLayout.Fill(old.Layout, FakeBackend.ChristiansPc().Devices);
            store.SaveSettings(old);

            var loaded = store.LoadSettings();
            Assert.Empty(loaded.Layout.Devices);
            Assert.Equal(DefaultLayout.Version, loaded.LayoutVersion);
            Assert.Equal(0.7, loaded.Brightness);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Theory]
    [InlineData("Night mode", true)]
    [InlineData("", false)]
    [InlineData("a/b", false)]
    [InlineData(" x", false)]
    public void ValidatesProfileNames(string name, bool ok) => Assert.Equal(ok, SettingsStore.IsValidProfileName(name));
}
