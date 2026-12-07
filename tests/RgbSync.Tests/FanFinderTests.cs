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
