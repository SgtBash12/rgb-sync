using System.Net;
using System.Text;
using RgbSync.Core.Effects;
using RgbSync.Core.Engine;
using RgbSync.Core.Hue;
using RgbSync.Core.Model;
using Xunit;

namespace RgbSync.Tests;

public class CaseLayoutTests
{
    [Fact]
    public void PresetsHaveUniqueNamesAndSaneSizes()
    {
        foreach (var (name, slots) in CasePresets.All)
        {
            Assert.Equal(slots.Count, slots.Select(s => s.Name).Distinct().Count());
            Assert.All(slots, s => { Assert.InRange(s.X, 0, 1); Assert.InRange(s.Y, 0, 1); });
        }
    }

    [Fact]
    public void FacingAndSizeRoundTrip()
    {
        var s = CasePresets.Make("x", 0.5, 0.5, 140, SlotFacing.Standing);
        Assert.Equal(SlotFacing.Standing, CasePresets.FacingOf(s));
        Assert.Equal(140, CasePresets.MillimetresOf(s));
        Assert.Equal(SlotFacing.FacingYou, CasePresets.FacingOf(CasePresets.Make("p", 0, 0, 60, SlotFacing.FacingYou)));
    }

    [Fact]
    public void RingsFollowAMovedAndRenamedPlace()
    {
        var old = CasePresets.Make("Top fan", 0.3, 0.05, 120, SlotFacing.Lying);
        var layout = new LayoutConfig();
        layout.Devices.Add(new DeviceLayout { Name = "Board", Groups = { DefaultLayout.RingFromSlot(old, 0, 12), new LedGroup { Name = "Top fan", Shape = GroupShape.Line } } });
        var now = CasePresets.Make("Exhaust", 0.4, 0.1, 140, SlotFacing.FacingYou);
        Assert.Equal(1, CasePresets.SyncRings(layout, old, now));
        var ring = layout.Devices[0].Groups[0];
        Assert.Equal(("Exhaust", 0.4, 0.1), (ring.Name, ring.X, ring.Y));
        Assert.Equal(now.RadiusY, ring.RadiusY);
        Assert.Equal("Top fan", layout.Devices[0].Groups[1].Name); // only rings follow
        Assert.Equal("New fan 2", CasePresets.FreeName(new[] { CasePresets.Make("New fan", 0, 0, 120, SlotFacing.FacingYou) }));
    }

    [Fact]
    public void FinderUsesCustomPlaces()
    {
        var pc = FakeBackend.ChristiansPc();
        var slots = new List<FanSlot> { CasePresets.Make("Side fan", 0.9, 0.5, 120, SlotFacing.Standing) };
        var f = new FanFinder(pc.Devices);
        f.Assign("Side fan");
        f.NothingLit(); f.NothingLit(); f.NothingLit();
        var layout = new LayoutConfig();
        DefaultLayout.Fill(layout, pc.Devices);
        FanFinder.Apply(layout, pc.Devices, f.Found, f.WalkedHeaders(), slots);
        var ring = layout.Find(pc.Devices[3].Name, pc.Devices[3].Location)!.Groups.Single(g => g.Shape == GroupShape.Ring);
        Assert.Equal("Side fan", ring.Name);
        Assert.Equal(0.9, ring.X);
    }
}

public class HueTests
{
    [Fact]
    public void ColourConversion()
    {
        var red = HueColor.ToXy(new Rgb(255, 0, 0));
        Assert.InRange(red.X, 0.68, 0.71);
        var white = HueColor.ToXy(Rgb.White);
        Assert.InRange(white.X, 0.30, 0.34);
        Assert.Equal(0, HueColor.Brightness(Rgb.Black, 1));
        Assert.Equal(127, HueColor.Brightness(Rgb.White, 0.5));
    }

    private sealed class FakeBridge : HttpMessageHandler
    {
        public List<(string Method, string Url, string Body)> Calls { get; } = new();
        public bool ButtonPressed { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            Calls.Add((request.Method.Method, request.RequestUri!.ToString(), body));
            string json = request.RequestUri!.AbsolutePath switch
            {
                "/api" => ButtonPressed ? "[{\"success\":{\"username\":\"abc\"}}]" : "[{\"error\":{\"type\":101,\"description\":\"link button not pressed\"}}]",
                "/api/abc/groups" => "{\"1\":{\"name\":\"TV\",\"type\":\"Zone\",\"lights\":[\"3\",\"4\"]},\"2\":{\"name\":\"x\",\"type\":\"LightGroup\",\"lights\":[]}}",
                "/api/abc/lights" => "{\"3\":{\"name\":\"TV left\",\"state\":{\"on\":true,\"bri\":100,\"colormode\":\"xy\",\"reachable\":true,\"xy\":[0.3,0.3]}},\"4\":{\"name\":\"TV right\",\"state\":{\"reachable\":false}}}",
                _ => "[{\"success\":{}}]",
            };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }

    [Fact]
    public async Task PairListAndSet()
    {
        var bridge = new FakeBridge();
        var client = new HueClient(new HttpClient(bridge), "192.168.1.2");
        await Assert.ThrowsAsync<HueLinkButtonException>(() => client.PairAsync());
        bridge.ButtonPressed = true;
        Assert.Equal("abc", await client.PairAsync());
        var groups = await client.GetGroupsAsync();
        Assert.Equal("TV", Assert.Single(groups).Name);
        var lights = await client.GetLightsAsync();
        Assert.True(lights.Single(l => l.Id == "3").HasColor);
        await client.SetLightAsync("3", (0.5, 0.4), 0, 1.5);
        Assert.Contains("\"on\":false", bridge.Calls[^1].Body);
        Assert.Contains("\"transitiontime\":15", bridge.Calls[^1].Body);
    }

    [Fact]
    public async Task LampsFollowTheEffectAndUnchangedLampsAreSkipped()
    {
        var pc = FakeBackend.ChristiansPc();
        pc.Connect();
        var engine = new RgbEngine(pc, new LayoutConfig(), new EffectSettings { Type = EffectType.Static, Colors = new() { "#FF0000" } }) { SafeTransitions = false };
        DefaultLayout.Fill(engine.Layout, pc.Devices);
        typeof(RgbEngine).GetField("_devices", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .SetValue(engine, pc.Devices);
        var settings = new HueSettings
        {
            Enabled = true, Brightness = 1,
            Lamps = { new HueLamp { Id = "3", Name = "TV left", X = -0.03 }, new HueLamp { Id = "4", Name = "TV right", Enabled = false } },
        };
        var bridge = new FakeBridge();
        var sync = new HueSync(engine, new HueClient(new HttpClient(bridge), "192.168.1.2", "abc"), () => settings);
        sync.UpdatePoints();
        engine.Render(0);
        Assert.Single(engine.ExtraColors());
        await sync.SendOnce(settings, 1.5, CancellationToken.None);
        Assert.Equal("GET", bridge.Calls[0].Method); // the lamps' own state is saved first
        var call = Assert.Single(bridge.Calls, c => c.Method == "PUT");
        Assert.EndsWith("/lights/3/state", call.Url);
        Assert.Contains("\"bri\":254", call.Body);
        await sync.SendOnce(settings, 1.5, CancellationToken.None);
        Assert.Equal(2, bridge.Calls.Count); // nothing changed
        engine.BrightnessFactor = 0; // PC locked
        engine.Render(1);
        await sync.SendOnce(settings, 1.5, CancellationToken.None);
        Assert.Contains("\"on\":false", bridge.Calls[^1].Body);

        // Locked: the lamp goes back to how it was before RgbSync, once.
        sync.Suspended = true;
        await sync.SendOnce(settings, 1.5, CancellationToken.None);
        var restore = bridge.Calls[^1];
        Assert.EndsWith("/lights/3/state", restore.Url);
        Assert.Contains("\"bri\":100", restore.Body);
        Assert.Contains("\"xy\":[0.3,0.3]", restore.Body);
        int calls = bridge.Calls.Count;
        await sync.SendOnce(settings, 1.5, CancellationToken.None);
        Assert.Equal(calls, bridge.Calls.Count);
    }
}
