using RgbSync.Core.Effects;
using RgbSync.Core.Engine;
using RgbSync.Core.Model;
using RgbSync.Core.Storage;

namespace RgbSync.Tests;

public class V20BugTests
{
    private static string TempFolder() => Directory.CreateTempSubdirectory("rgbsync-test").FullName;

    private static async Task<bool> Eventually(Func<bool> check, int ms = 8000)
    {
        for (int i = 0; i < ms / 20; i++)
        {
            if (check()) return true;
            await Task.Delay(20);
        }
        return check();
    }

    [Fact]
    public async Task StillEffectNoticesThatOpenRgbWasRestartedAndSendsAgain()
    {
        var backend = FakeBackend.ChristiansPc();
        using var engine = new RgbEngine(backend, new LayoutConfig(), new EffectSettings { Type = EffectType.Static, Colors = new() { "#00FF00" } })
        { AliveCheckMs = 100, SafeTransitions = false };
        engine.Start();
        Assert.True(await Eventually(() => backend.SendCount >= 3));
        await Task.Delay(300);
        int still = backend.SendCount;
        await Task.Delay(300);
        Assert.Equal(still, backend.SendCount); // a still effect sends nothing

        backend.Dead = true;
        Assert.True(await Eventually(() => engine.Status.StartsWith("Lost") || engine.Status.StartsWith("OpenRGB not")));
        backend.Dead = false;
        Assert.True(await Eventually(() => backend.SendCount > still, 12000), "the colours are sent again after the reconnect");
        engine.Stop(false);
    }

    [Fact]
    public async Task RescanReloadsTheDeviceListAndSendsAgain()
    {
        var backend = FakeBackend.ChristiansPc();
        using var engine = new RgbEngine(backend, new LayoutConfig(), new EffectSettings { Type = EffectType.Static }) { RescanSettleMs = 50, SafeTransitions = false };
        engine.Start();
        Assert.True(await Eventually(() => backend.SendCount >= 3));
        int devices = engine.Devices.Count, sent = backend.SendCount;
        backend.Devices.RemoveAt(backend.Devices.Count - 1);
        backend.RaiseDevicesChanged();
        backend.RaiseDevicesChanged();
        Assert.True(await Eventually(() => backend.Refreshes == 1 && backend.SendCount > sent));
        engine.Stop(false);
        Assert.True(devices >= engine.Devices.Count);
        Assert.Equal(1, backend.Refreshes);
    }

    [Fact]
    public async Task TheBoardIsSetUpAfreshAfterConnectingSleepAndPauseOnly()
    {
        var backend = FakeBackend.ChristiansPc();
        using var engine = new RgbEngine(backend, new LayoutConfig(), new EffectSettings { Type = EffectType.Rainbow });
        engine.Start();
        Assert.True(await Eventually(() => backend.SendCount > 5));
        int devices = backend.Afresh, prepared = backend.Prepared.Count;
        Assert.Equal(prepared, devices);
        engine.ResizeZone(3, 1, 36); // the fan finder does this at every step
        Assert.True(await Eventually(() => backend.Prepared.Count > prepared));
        Assert.Equal(devices, backend.Afresh);
        engine.Blank();
        engine.Unblank();
        Assert.True(await Eventually(() => backend.Afresh == 2 * devices));
        engine.Paused = true;
        engine.Paused = false;
        Assert.True(await Eventually(() => backend.Afresh == 3 * devices));
        engine.SetUpAgain();
        Assert.True(await Eventually(() => backend.Afresh == 4 * devices));
        engine.Stop(false);
    }

    [Fact]
    public async Task TheBoardGetsAtMostThirtyPicturesASecond()
    {
        var backend = FakeBackend.ChristiansPc();
        using var engine = new RgbEngine(backend, new LayoutConfig(), new EffectSettings { Type = EffectType.Rainbow, Speed = 1 }) { Fps = 60 };
        engine.Start();
        Assert.True(await Eventually(() => backend.SendCount > 5));
        int Board() { lock (backend.SendsPerDevice) return backend.SendsPerDevice.GetValueOrDefault(3); }
        int before = Board();
        await Task.Delay(1000);
        Assert.InRange(Board() - before, 8, 33);
        engine.Stop(false);
    }

    [Theory]
    [InlineData("")]
    [InlineData("\0\0\0\0\0\0")]
    [InlineData("{ \"Brightness\": 0.")]
    public void DamagedSettingsFallBackToThePreviousCopy(string damage)
    {
        var dir = TempFolder();
        var store = new SettingsStore(dir);
        store.SaveSettings(new AppSettings { ActiveProfile = "Calm breathing", Brightness = 0.4, LayoutVersion = DefaultLayout.Version });
        store.SaveSettings(new AppSettings { ActiveProfile = "Calm breathing", Brightness = 0.5, LayoutVersion = DefaultLayout.Version });
        var path = Path.Combine(dir, "settings.json");
        File.WriteAllText(path, damage);

        var s = store.LoadSettings();
        Assert.Equal("Calm breathing", s.ActiveProfile);
        Assert.Equal(0.4, s.Brightness);
        Assert.NotNull(store.RecoveredFrom);
        Assert.Equal(damage, File.ReadAllText(path + ".broken"));

        // The next save must not push the damaged file over the good copy.
        store.SaveSettings(s);
        File.WriteAllText(path, damage);
        Assert.Equal("Calm breathing", store.LoadSettings().ActiveProfile);
    }

    [Fact]
    public void DamagedSettingsFallBackToTheNewestBackup()
    {
        var dir = TempFolder();
        var store = new SettingsStore(dir);
        store.SaveSettings(new AppSettings { ActiveProfile = "Sunset", LayoutVersion = DefaultLayout.Version });
        store.Backup("1.5.0");
        File.WriteAllText(Path.Combine(dir, "settings.json"), "");
        File.Delete(Path.Combine(dir, "settings.json.previous"));
        Assert.Equal("Sunset", store.LoadSettings().ActiveProfile);
        Assert.Contains("backups", store.RecoveredFrom);
    }

    [Fact]
    public void DamagedProfileFallsBackAndPreviousCopiesAreNotListed()
    {
        var store = new SettingsStore(TempFolder());
        var e = new EffectSettings { Type = EffectType.Wave, Speed = 0.33 };
        store.SaveProfile("Mine", e);
        store.SaveProfile("Mine", e);
        File.WriteAllText(Path.Combine(store.ProfilesFolder, "Mine.json"), "\0\0");
        Assert.Equal(0.33, store.LoadProfile("Mine").Speed);
        Assert.Single(store.ListProfiles(), p => p.StartsWith("Mine"));
    }

    [Fact]
    public void DraftsAreKeptUntilCleared()
    {
        var store = new SettingsStore(TempFolder());
        store.SaveDrafts(new() { ["Mine"] = new EffectSettings { Speed = 1.25 } });
        Assert.Equal(1.25, store.LoadDrafts()["Mine"].Speed);
        store.SaveDrafts(new());
        Assert.Empty(store.LoadDrafts());
    }

    private static readonly AutoProfileRule[] Rules =
    {
        new() { Program = "blender", Profile = "Ocean wave" },
        new() { Program = "SLDWORKS", Profile = "Arctic white" },
    };

    [Fact]
    public void ManualPickHoldsUntilAnotherProgramIsInFront()
    {
        var p = new ProfilePicker();
        var t = new DateTime(2026, 12, 30, 12, 0, 0);
        string? At(string program, int s) => p.Pick(Rules, program, _ => true, t.AddSeconds(s));

        Assert.Equal("Ocean wave", At("blender", 0));
        Assert.Null(At("explorer", 2)); // the tray was clicked
        p.PickedByHand(t.AddSeconds(3));
        Assert.Null(At("blender", 5));
        Assert.Null(At("blender", 500));
        Assert.Equal("Arctic white", At("SLDWORKS", 510)); // other rules still work
        Assert.Equal("Ocean wave", At("blender", 520)); // and the first one is back
    }

    [Fact]
    public void ManualPickWithoutARecentRuleChangesNothing()
    {
        var p = new ProfilePicker();
        var t = new DateTime(2026, 12, 30, 12, 0, 0);
        p.PickedByHand(t);
        Assert.Null(p.Held);
        Assert.Equal("Ocean wave", p.Pick(Rules, "Blender", _ => true, t));
        Assert.Null(p.Pick(Rules, "blender", _ => false, t)); // the profile was deleted
    }
}
