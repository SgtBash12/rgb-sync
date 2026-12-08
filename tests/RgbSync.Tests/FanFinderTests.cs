using RgbSync.Core.Effects;
using RgbSync.Core.Engine;
using RgbSync.Core.Model;
using Xunit;

namespace RgbSync.Tests;

public class FanFinderTests
{
    [Fact]
    public void WalksEveryHeaderAndSkipsEmptyOnes()
    {
        var pc = FakeBackend.ChristiansPc();
        var f = new FanFinder(pc.Devices);
        Assert.Equal(3, f.HeaderCount);

        // Header 1 (ARGB_V2_1, starts at LED 13) has nothing connected.
        Assert.Equal((3, 13, 12), f.Target);
        f.NothingLit();

        // Header 2 (starts at 61): three front fans.
        Assert.Equal((3, 61, 12), f.Target);
        f.Assign("Front fan 1 (top)");
        Assert.Equal((3, 73, 12), f.Target);
        Assert.Equal(2, f.FanOnHeader);
        f.Assign("Front fan 2 (middle)");
        f.Assign("Front fan 3 (bottom)");
        // 36 LEDs used up: moves on to header 3 by itself.
        Assert.Equal((3, 97, 12), f.Target);
        f.Assign("Shroud fan 1 (rear)");
        f.NothingLit();
        Assert.True(f.Done);
        Assert.Null(f.Target);
        Assert.Equal(4, f.Found.Count);
    }

    [Fact]
    public void ResizeShiftAndUndo()
    {
        var f = new FanFinder(FakeBackend.ChristiansPc().Devices);
        f.Resize(-4); // pump head has 8 LEDs
        Assert.Equal((3, 13, 8), f.Target);
        f.Assign("Pump head");
        Assert.Equal((3, 21, 12), f.Target);
        f.Shift(1);
        Assert.Equal((3, 22, 12), f.Target);
        f.Undo();
        Assert.Equal((3, 13, 8), f.Target);
        Assert.Empty(f.Found);
        Assert.False(f.CanUndo);
    }

    [Fact]
    public void ApplyUsesCurrentZoneStarts()
    {
        var pc = FakeBackend.ChristiansPc();
        var f = new FanFinder(pc.Devices);
        f.NothingLit();
        f.Assign("Front fan 1 (top)");
        f.Assign("Front fan 2 (middle)");
        f.NothingLit();
        f.NothingLit();

        // OpenRGB has since resized ARGB_V2_1 to 0, so ARGB_V2_2 now starts at 13.
        var board = pc.Devices[3];
        var resized = board with
        {
            LedCount = 13 + 24,
            Zones = new[]
            {
                board.Zones[0],
                board.Zones[1] with { LedCount = 0, Start = 13 },
                board.Zones[2] with { LedCount = 24, Start = 13 },
                board.Zones[3] with { LedCount = 0, Start = 37 },
            },
        };
        var devices = pc.Devices.Select(d => d.Index == 3 ? resized : d).ToList();
        var layout = new LayoutConfig();
        DefaultLayout.Fill(layout, devices);
        FanFinder.Apply(layout, devices, f.Found, f.WalkedHeaders());

        var dl = layout.Find(board.Name, board.Location)!;
        var rings = dl.Groups.Where(g => g.Shape == GroupShape.Ring).ToList();
        Assert.Equal(new[] { 13, 25 }, rings.Select(r => r.Start));
        Assert.Contains(dl.Groups, g => g.Name == "I/O Cover");
        Assert.DoesNotContain(dl.Groups, g => g.Name.StartsWith("ARGB"));
        Assert.Equal(new[] { 0, 24, 0 }, f.UsedPerHeader().Select(u => u.Used));
    }

    [Fact]
    public void ApplyRemovesStaleGroupsFromOldHeaderSizes()
    {
        var pc = FakeBackend.ChristiansPc();
        var layout = new LayoutConfig();
        DefaultLayout.Fill(layout, pc.Devices);
        var board = pc.Devices[3];
        // An old ring far down the third header (starts at 97 + 24).
        layout.Find(board.Name, board.Location)!.Groups.Add(new LedGroup { Name = "Old", Start = 121, Count = 12, Shape = GroupShape.Ring });

        var f = new FanFinder(pc.Devices);
        f.NothingLit();
        f.Assign("Front fan 1 (top)");
        f.NothingLit();
        f.NothingLit();

        // Header 2 shrinks to 12 LEDs and header 3 to 0, so the old ring is now past the end of the board.
        var resized = board with
        {
            LedCount = 25,
            Zones = new[]
            {
                board.Zones[0],
                board.Zones[1] with { LedCount = 0, Start = 13 },
                board.Zones[2] with { LedCount = 12, Start = 13 },
                board.Zones[3] with { LedCount = 0, Start = 25 },
            },
        };
        var devices = pc.Devices.Select(d => d.Index == 3 ? resized : d).ToList();
        FanFinder.Apply(layout, devices, f.Found, f.WalkedHeaders());

        var groups = layout.Find(board.Name, board.Location)!.Groups;
        Assert.DoesNotContain(groups, g => g.Name == "Old");
        Assert.Equal(new[] { "I/O Cover", "Front fan 1 (top)" }, groups.Select(g => g.Name));
    }
}

public class PowerTests
{
    [Fact]
    public void BlankTurnsEverythingOffAndStopsSendingUntilUnblank()
    {
        var pc = FakeBackend.ChristiansPc();
        using var engine = new RgbEngine(pc, new LayoutConfig(), new EffectSettings { Type = EffectType.Static, Colors = new() { "#FFFFFF" } });
        engine.Start();
        Thread.Sleep(400);
        engine.Blank();
        Assert.All(pc.Sent.Values, buf => Assert.All(buf, c => Assert.Equal(Rgb.Black, c)));
        int sent = pc.SendCount;
        Thread.Sleep(300);
        Assert.Equal(sent, pc.SendCount);
        engine.Unblank();
        Thread.Sleep(300);
        engine.Stop(applyFallback: false);
        Assert.Contains(pc.Sent.Values, buf => buf.Any(c => c != Rgb.Black));
    }

    [Fact]
    public void ShutdownStopLeavesLightsOff()
    {
        var pc = FakeBackend.ChristiansPc();
        using var engine = new RgbEngine(pc, new LayoutConfig(), new EffectSettings { Type = EffectType.Static, Colors = new() { "#FF0000" } });
        engine.Start();
        Thread.Sleep(300);
        engine.Stop(applyFallback: true, Rgb.Black);
        Assert.All(pc.Sent.Values, buf => Assert.All(buf, c => Assert.Equal(Rgb.Black, c)));
    }
}

public class DeskTests
{
    [Fact]
    public void KeyboardKeysUseTheMatrixPositions()
    {
        var m = new int[2, 3] { { 0, 1, -1 }, { 2, -1, 3 } };
        var kb = new RgbDevice(0, "Corsair Strafe MK.2", "HID", RgbDeviceKind.Keyboard, 4,
            new[] { new RgbZone(0, "Keyboard", 0, 4, 4, 4, m) });
        var dl = DefaultLayout.Create(kb);
        Assert.True(dl.Enabled);
        var layout = new LayoutConfig();
        layout.Devices.Add(dl);
        var pts = LayoutBuilder.Build(new[] { kb }, layout).OrderBy(p => p.Led).ToList();
        Assert.Equal(4, pts.Count);
        var g = dl.Groups.Single();
        Assert.Equal(g.X, pts[0].X, 6);
        Assert.Equal(g.X2, pts[3].X, 6);
        Assert.Equal(g.Y, pts[1].Y, 6);
        Assert.Equal(g.Y2, pts[2].Y, 6);
        Assert.Equal(pts[0].X, pts[2].X, 6);
    }

    [Fact]
    public void IdleFactorFadesInsteadOfJumping()
    {
        var pc = FakeBackend.ChristiansPc();
        pc.Connect();
        var engine = new RgbEngine(pc, new LayoutConfig(), new EffectSettings { Type = EffectType.Static, Colors = new() { "#FFFFFF" } })
        { FactorFadeSeconds = 1, SafeTransitions = false };
        DefaultLayout.Fill(engine.Layout, pc.Devices);
        typeof(RgbEngine).GetField("_devices", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .SetValue(engine, pc.Devices);
        engine.Render(0);
        engine.BrightnessFactor = 0;
        engine.Render(0.5);
        byte half = engine.LastFrame!.Colors[0].R;
        Assert.InRange(half, 120, 135);
        engine.Render(1.5);
        Assert.Equal(0, engine.LastFrame!.Colors[0].R);
    }
}

public class V1Tests
{
    [Fact]
    public void FanMapReportListsFansPerHeader()
    {
        var pc = FakeBackend.ChristiansPc();
        var f = new FanFinder(pc.Devices);
        f.NothingLit();
        f.Assign("Front fan 1 (top)");
        f.Assign("Front fan 2 (middle)");
        f.NothingLit();
        f.NothingLit();
        var layout = new LayoutConfig();
        DefaultLayout.Fill(layout, pc.Devices);
        FanFinder.Apply(layout, pc.Devices, f.Found, f.WalkedHeaders());
        var text = FanMapReport.Build(pc.Devices, layout);
        Assert.Contains("ARGB_V2_1 (48 LEDs): nothing connected", text);
        Assert.Contains("1. Front fan 1 (top), LEDs 1-12", text);
        Assert.Contains("2. Front fan 2 (middle), LEDs 13-24", text);
    }

    [Fact]
    public void DeviceBrightnessScalesOnlyThatDevice()
    {
        var pc = FakeBackend.ChristiansPc();
        pc.Connect();
        var engine = new RgbEngine(pc, new LayoutConfig(), new EffectSettings { Type = EffectType.Static, Colors = new() { "#FFFFFF" } }) { SafeTransitions = false };
        DefaultLayout.Fill(engine.Layout, pc.Devices);
        typeof(RgbEngine).GetField("_devices", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .SetValue(engine, pc.Devices);
        engine.EditLayout(l => l.Find(pc.Devices[0].Name, pc.Devices[0].Location)!.Brightness = 0.5);
        engine.Render(0);
        var fr = engine.LastFrame!;
        var ram0 = fr.Points.Select((p, i) => (p, c: fr.Colors[i])).First(x => x.p.Device == 0).c;
        var board = fr.Points.Select((p, i) => (p, c: fr.Colors[i])).First(x => x.p.Device == 3).c;
        Assert.InRange(ram0.R, 126, 129);
        Assert.Equal(255, board.R);
    }

    [Fact]
    public void BackupAndRestoreRoundTrip()
    {
        var dir = Path.Combine(Path.GetTempPath(), "rgbsync-test-" + Guid.NewGuid());
        try
        {
            var store = new RgbSync.Core.Storage.SettingsStore(dir);
            var s = store.LoadSettings();
            s.Brightness = 0.42;
            store.SaveSettings(s);
            Assert.Contains("Ice breathing", store.ListProfiles());
            var backup = store.Backup("0.5.0");
            Assert.NotNull(backup);
            s.Brightness = 0.9;
            store.SaveSettings(s);
            store.DeleteProfile("Ice breathing");
            store.Restore(backup!);
            Assert.Equal(0.42, store.LoadSettings().Brightness);
            Assert.Contains("Ice breathing", store.ListProfiles());
            for (int i = 0; i < 7; i++) { store.Backup("x" + i); Thread.Sleep(1100); if (i > 1) break; }
            Assert.True(store.ListBackups().Count <= 5);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}

public class GpuThrottleTests
{
    [Fact]
    public void GpuGetsFewerUpdatesThanTheFans()
    {
        var pc = FakeBackend.ChristiansPc();
        var sends = new Dictionary<int, int>();
        using var engine = new RgbEngine(pc, new LayoutConfig(), new EffectSettings { Type = EffectType.Rainbow, Speed = 1 }) { SafeTransitions = false };
        engine.Start();
        Thread.Sleep(300);
        var start = pc.SendsPerDevice.ToDictionary(k => k.Key, k => k.Value);
        Thread.Sleep(1000);
        engine.Stop(applyFallback: false);
        int gpu = pc.SendsPerDevice[2] - start.GetValueOrDefault(2);
        int board = pc.SendsPerDevice[3] - start.GetValueOrDefault(3);
        Assert.InRange(gpu, 3, 10);
        Assert.True(board > gpu * 2, $"board {board}, gpu {gpu}");
    }
}

public class SmoothTests
{
    [Fact]
    public void CalmDeviceGetsAboutOneUpdateASecond()
    {
        var pc = FakeBackend.ChristiansPc();
        var layout = new LayoutConfig();
        DefaultLayout.Fill(layout, pc.Devices);
        layout.Find(pc.Devices[3].Name, pc.Devices[3].Location)!.CalmUpdates = true;
        using var engine = new RgbEngine(pc, layout, new EffectSettings { Type = EffectType.Rainbow, Speed = 1 }) { SafeTransitions = false };
        engine.Start();
        Thread.Sleep(300);
        var start = pc.SendsPerDevice.ToDictionary(k => k.Key, k => k.Value);
        Thread.Sleep(2100);
        engine.Stop(applyFallback: false);
        Assert.InRange(pc.SendsPerDevice[3] - start.GetValueOrDefault(3), 1, 3);
        Assert.True(pc.SendsPerDevice[4] - start.GetValueOrDefault(4) > 20); // keyboard: every frame
    }

    [Fact]
    public void OldShortTransitionIsLiftedOnce()
    {
        var dir = Path.Combine(Path.GetTempPath(), "rgbsync-test-" + Guid.NewGuid());
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "settings.json"), "{\"TransitionSeconds\":0.1,\"LayoutVersion\":3}");
            var store = new RgbSync.Core.Storage.SettingsStore(dir);
            var s = store.LoadSettings();
            Assert.Equal(0.4, s.TransitionSeconds);
            s.TransitionSeconds = 0.05; // the person may still choose short
            store.SaveSettings(s);
            Assert.Equal(0.05, store.LoadSettings().TransitionSeconds);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}

public class ProfileFileTests
{
    [Fact]
    public void ExportThenImportKeepsTheEffect()
    {
        var dir = Path.Combine(Path.GetTempPath(), "rgbsync-test-" + Guid.NewGuid());
        try
        {
            var store = new RgbSync.Core.Storage.SettingsStore(dir);
            Assert.Contains("Ice breathing", store.ListProfiles());
            var file = Path.Combine(dir, "Ice breathing.rgbprofile.json");
            store.ExportProfile("Ice breathing", file);
            var (name, effect) = RgbSync.Core.Storage.SettingsStore.ReadProfileFile(file);
            Assert.Equal("Ice breathing", name);
            Assert.Equal(EffectType.Breathing, effect.Type);
            Assert.Equal(5, effect.Colors.Count);
            File.WriteAllText(Path.Combine(dir, "junk.json"), "not json");
            Assert.Throws<InvalidDataException>(() => RgbSync.Core.Storage.SettingsStore.ReadProfileFile(Path.Combine(dir, "junk.json")));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
