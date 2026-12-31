using RgbSync.Core.Effects;
using RgbSync.Core.Fans;
using RgbSync.Core.Monitoring;
using RgbSync.Core.Storage;

namespace RgbSync.Tests;

/// <summary>Problems found in the review after 2.2.0.</summary>
public class V23ReviewTests
{
    private const string Cpu = "CPU Fan", Front = "System Fan #1";
    private static readonly DateTime T0 = new(2027, 1, 1, 12, 0, 0, DateTimeKind.Utc);
    private static string TempFolder() => Directory.CreateTempSubdirectory().FullName;
    private static FanCommand Ask(double cpu, double front) => new() { Fans = { [Cpu] = cpu, [Front] = front } };

    /// <summary>A chip where one header throws, for example because the library lost it.</summary>
    private sealed class FaultyChip(SimChip inner, string broken) : IFanChip
    {
        public bool Broken;
        public IReadOnlyList<string> Headers => inner.Headers;
        public double? Percent(string h) => inner.Percent(h);
        public void Set(string h, double p) { Check(h); inner.Set(h, p); }
        public void Release(string h) { Check(h); inner.Release(h); }
        private void Check(string h) { if (Broken && h == broken) throw new InvalidOperationException("gone"); }
    }

    [Theory]
    [InlineData(null, 50.0, 97.0, 50.0)]
    [InlineData(50.0, null, 50.0, 91.0)]
    public void AHotPartThatStopsReportingKeepsFullSpeed(double? laterCpu, double? laterGpu, double cpu, double gpu)
    {
        var chip = new SimChip(Cpu, Front);
        var g = new FanGuard(chip, Array.Empty<string>(), _ => { });
        var now = T0;
        FanStatus Run(double? c, double? v, int seconds)
        {
            FanStatus s = new();
            for (int i = 0; i < seconds; i++) { chip.Read(); s = g.Step(now = now.AddSeconds(1), Ask(40, 30), c, v); }
            return s;
        }
        Run(cpu, gpu, 3);
        Assert.Equal(100, chip.Real(Cpu));
        Assert.True(Run(laterCpu, laterGpu, 3).TooHot);
        Assert.Equal((100d, 100d), (chip.Real(Cpu), chip.Real(Front)));
        Run(60, 60, 2); // it reports again, and it's cool
        Assert.Equal((40d, 30d), (chip.Real(Cpu), chip.Real(Front)));
        // A sensor that never comes back doesn't mean full speed for ever.
        Run(cpu, gpu, 3);
        Run(60, null, 40);
        Assert.Equal((40d, 30d), (chip.Real(Cpu), chip.Real(Front)));
    }

    [Fact]
    public void OneBrokenHeaderDoesNotKeepTheOthersFromTheBios()
    {
        var sim = new SimChip(Cpu, Front);
        var chip = new FaultyChip(sim, Cpu);
        var g = new FanGuard(chip, Array.Empty<string>(), _ => { });
        for (int i = 1; i < 4; i++) { sim.Read(); g.Step(T0.AddSeconds(i), Ask(40, 30), 50, 50); }
        chip.Broken = true;
        Assert.ThrowsAny<Exception>(() => g.ReleaseAll(sim.Read));
        Assert.Null(sim.Real(Front));
    }

    [Fact]
    public void StuckReadingsGiveTheFansBackButKeepASafeSpeedAfterAKilledHelper()
    {
        var chip = new SimChip(Cpu, Front);
        chip.Leave(Cpu, 35); // an earlier helper was killed
        var g = new FanGuard(chip, new[] { Cpu }, _ => { });
        var now = T0;
        void Run(int seconds) { for (int i = 0; i < seconds; i++) { chip.Read(); g.Step(now = now.AddSeconds(1), Ask(45, 30), 50, 50); } }
        Run(3);
        Assert.Equal((45d, 30d), (chip.Real(Cpu), chip.Real(Front)));
        g.LetGoWhileStuck();
        Assert.Equal((FanGuard.SafeSpeed, null), (chip.Real(Cpu), chip.Real(Front)));
        Run(3); // the readings are back
        Assert.Equal((45d, 30d), (chip.Real(Cpu), chip.Real(Front)));
    }

    [Fact]
    public void ACurveThatIsInUseButNotSavedCanBeShownAgain()
    {
        var c = new FanController(new CoolingSettings());
        var draft = FanSettings.Default(Front);
        draft.UpSeconds = 7;
        c.Draft(Front, draft);
        c.Drafts()[Front].UpSeconds = 9; // a copy
        Assert.Equal(7, c.Drafts()[Front].UpSeconds);
        c.Draft(Front, null);
        Assert.Empty(c.Drafts());
    }

    [Fact]
    public void ACheckEndsEvenWhenItsResultCannotBeSaved()
    {
        var dir = TempFolder();
        Directory.CreateDirectory(Path.Combine(dir, "cooling-checks.json.tmp")); // nothing can be written there
        using var hub = new MonitorHub(dir, new HealthSettings());
        CoolingCheckRun? ended = null;
        hub.CheckEnded += c => ended = c;
        hub.StartCoolingCheck(T0);
        // Only the last two readings go through the hub, so the test doesn't load this machine for ten minutes.
        hub.Check!.Feed(new Readings { TimeUtc = T0, CpuTemp = 40, CaseTemp = 30 });
        for (int s = 1; s <= 600; s++)
        {
            var r = new Readings { TimeUtc = T0.AddSeconds(s), CpuTemp = 60, CaseTemp = 30, CpuPower = 100 };
            if (s < 599) hub.Check.Feed(r);
            else try { hub.Add(r); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        Assert.NotNull(ended?.Result);
        Assert.Single(hub.Cooling.Results);
    }

    [Fact]
    public void ClosingWorksWhenTheCrashLogCannotBeWritten()
    {
        var dir = TempFolder();
        var hub = new MonitorHub(dir, new HealthSettings());
        Directory.CreateDirectory(Path.Combine(dir, "crashlog", "session.json.tmp"));
        hub.Dispose(); // the lights are set after this, so it must not throw
    }

    [Fact]
    public void ARestoredBackupIsNotHiddenByUnsavedChanges()
    {
        var store = new SettingsStore(TempFolder());
        store.SaveSettings(new AppSettings());
        var backup = store.Backup("2.2.0")!;
        store.SaveDrafts(new() { ["Calm breathing"] = new EffectSettings { Type = EffectType.Fireworks } });
        store.Restore(backup);
        Assert.Empty(store.LoadDrafts());
        // Unsaved changes from the time of the backup come back with it.
        store.SaveDrafts(new() { ["Calm breathing"] = new EffectSettings { Type = EffectType.Spin } });
        backup = store.Backup("2.3.0")!;
        store.SaveDrafts(new());
        store.Restore(backup);
        Assert.Equal(EffectType.Spin, store.LoadDrafts()["Calm breathing"].Type);
    }

    [Fact]
    public void ABrokenBackupLeavesTheProfilesAlone()
    {
        var store = new SettingsStore(TempFolder());
        store.SaveSettings(new AppSettings());
        var backup = store.Backup("2.2.0")!;
        Directory.Delete(Path.Combine(backup, "profiles"), recursive: true);
        int before = store.ListProfiles().Count;
        Assert.ThrowsAny<IOException>(() => store.Restore(backup));
        Assert.Equal(before, store.ListProfiles().Count);
    }
}
