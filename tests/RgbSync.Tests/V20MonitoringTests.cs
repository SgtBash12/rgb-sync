using System.IO.Pipes;
using System.Text;
using RgbSync.Core.Monitoring;

namespace RgbSync.Tests;

public class V20MonitoringTests
{
    private static readonly DateTime T0 = new(2026, 12, 30, 12, 0, 0, DateTimeKind.Utc);
    private static string TempFolder() => Directory.CreateTempSubdirectory("rgbsync-test").FullName;

    private static SensorValue S(string id, HardwareGroup g, string hw, SensorUnit u, string name, double v) => new(id, g, hw, u, name, v);

    /// <summary>Names as LibreHardwareMonitor gives them for this board, CPU and graphics card.</summary>
    private static SensorFrame Frame() => new()
    {
        TimeUtc = T0, DriverInstalled = true, Board = "B860 AORUS ELITE WIFI7 ICE",
        Sensors = new[]
        {
            S("/intelcpu/0/temperature/0", HardwareGroup.Cpu, "Intel Core Ultra 7", SensorUnit.Temperature, "Core Max", 60),
            S("/intelcpu/0/temperature/9", HardwareGroup.Cpu, "Intel Core Ultra 7", SensorUnit.Temperature, "CPU Package", 58),
            S("/intelcpu/0/load/0", HardwareGroup.Cpu, "Intel Core Ultra 7", SensorUnit.Load, "CPU Total", 12),
            S("/intelcpu/0/power/0", HardwareGroup.Cpu, "Intel Core Ultra 7", SensorUnit.Power, "CPU Package", 61),
            S("/gpu-nvidia/0/temperature/0", HardwareGroup.Gpu, "RTX 5070 Ti", SensorUnit.Temperature, "GPU Core", 66),
            S("/gpu-nvidia/0/power/0", HardwareGroup.Gpu, "RTX 5070 Ti", SensorUnit.Power, "GPU Package", 288),
            S("/lpc/it8696e/0/temperature/0", HardwareGroup.Board, "ITE IT8696E", SensorUnit.Temperature, "System #1", 34),
            S("/lpc/it8696e/0/temperature/5", HardwareGroup.Board, "ITE IT8696E", SensorUnit.Temperature, "System #2", -55),
            S("/lpc/it8696e/0/temperature/4", HardwareGroup.Board, "ITE IT8696E", SensorUnit.Temperature, "VRM MOS", 48),
            S("/lpc/it8696e/0/fan/0", HardwareGroup.Board, "ITE IT8696E", SensorUnit.Fan, "CPU Fan", 1040),
            S("/lpc/it8696e/0/fan/1", HardwareGroup.Board, "ITE IT8696E", SensorUnit.Fan, "System Fan #1", 880),
            S("/lpc/it8696e/0/control/0", HardwareGroup.Board, "ITE IT8696E", SensorUnit.Percent, "CPU Fan", 30),
            S("/nvme/0/temperature/0", HardwareGroup.Storage, "Crucial P310", SensorUnit.Temperature, "Temperature", 44),
            S("/nvme/0/temperature/10", HardwareGroup.Storage, "Crucial P310", SensorUnit.Temperature, "Warning Temperature", 83),
            S("/nvme/0/level/20", HardwareGroup.Storage, "Crucial P310", SensorUnit.Level, "Life", 99),
            S("/nvme/0/data/32", HardwareGroup.Storage, "Crucial P310", SensorUnit.Data, "Total Space", 2e12),
            S("/nvme/1/temperature/0", HardwareGroup.Storage, "Samsung 9100 PRO", SensorUnit.Temperature, "Temperature", 47),
        },
    };

    [Fact]
    public void PicksTheUsefulReadingsAndDropsImpossibleOnes()
    {
        var r = Readings.From(SensorFrame.FromLine(Frame().ToLine())!);
        Assert.Equal(58, r.CpuTemp);
        Assert.Equal(66, r.GpuTemp);
        Assert.Equal(349, r.TotalPower);
        Assert.Equal(34, r.CaseTemp); // the -55 of an empty sensor header is ignored
        Assert.Equal(48, r.VrmTemp);
        Assert.Equal(2, r.Fans.Count);
        Assert.Equal(30, r.Fans[0].Percent);
        Assert.Null(r.Fans[1].Percent);
        Assert.Equal(2, r.Drives.Count);
        Assert.Equal((99d, 44d, 2e12), (r.Drives[0].LifeLeft, r.Drives[0].Temperature, r.Drives[0].TotalBytes));
        Assert.Null(r.Drives[1].LifeLeft);
    }

    [Fact]
    public void BrokenLinesAreIgnored()
    {
        Assert.Null(SensorFrame.FromLine("{\"Protocol\":"));
        Assert.Null(SensorFrame.FromLine("hello"));
    }

    [Fact]
    public async Task ClientReceivesFramesStartsTheHelperAndReconnects()
    {
        var pipe = "rgbsync-test-" + Guid.NewGuid().ToString("N");
        int starts = 0;
        using var client = new SensorClient(() => Interlocked.Increment(ref starts), pipe) { RetryEvery = TimeSpan.FromMilliseconds(50), StaleAfter = TimeSpan.FromMilliseconds(400) };
        client.Start();
        await Until(() => starts > 0);
        for (int round = 0; round < 2; round++)
        {
            await using (var server = new NamedPipeServerStream(pipe, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous))
            {
                await server.WaitForConnectionAsync();
                var line = Encoding.UTF8.GetBytes(Frame().ToLine() + "\n");
                // Split over two writes: a frame can arrive in pieces.
                await server.WriteAsync(line.AsMemory(0, 100));
                await server.FlushAsync();
                await Task.Delay(50);
                Assert.Null(round == 0 ? client.Latest : null);
                await server.WriteAsync(line.AsMemory(100));
                await Until(() => client.Latest != null);
                Assert.True(client.Connected);
            }
            await Until(() => client.Latest is null); // too old, so not shown as current
            Assert.False(client.Connected);
        }
        Assert.Equal(1, starts); // at most every 30 s
    }

    private static async Task Until(Func<bool> check)
    {
        for (int i = 0; i < 400 && !check(); i++) await Task.Delay(20);
        Assert.True(check());
    }

    private static Readings R(double seconds, double cpu = 50, double gpu = 50, double rpm = 900, double? percent = 40, string fan = "System Fan #3") => new()
    {
        TimeUtc = T0.AddSeconds(seconds), CpuTemp = cpu, GpuTemp = gpu, CaseTemp = 30, CpuPower = 60, GpuPower = 40, CpuLoad = 5, GpuLoad = 5,
        Fans = new[] { new FanReading("x", "CPU Fan", 1000, 50), new FanReading("y", fan, rpm, percent) },
    };

    [Fact]
    public void HistoryAveragesKeepsGapsAndSurvivesCutRows()
    {
        var store = new HistoryStore(TempFolder());
        for (int s = 0; s < 60; s++) store.Add(R(s, cpu: s < 30 ? 40 : 60));
        for (int s = 3600; s < 3660; s++) store.Add(R(s, fan: "System Fan #1")); // the PC was off; another fan set
        store.Flush();
        File.AppendAllText(Directory.GetFiles(store.Folder).Single(), "2026-12-30T13:02:00Z,5");
        var p = store.Load(T0, T0.AddHours(2), 10_000);
        Assert.Equal(12, p.Count);
        Assert.Equal(40, p[0].CpuTemp);
        Assert.Equal(100, p[0].TotalPower);
        Assert.Equal(900, p[0].Fans["System Fan #3"]);
        Assert.False(p[^1].Fans.ContainsKey("System Fan #3"));
        var few = store.Load(T0, T0.AddHours(2), 2);
        Assert.Equal(2, few.Count);
        Assert.Equal(50, few[0].CpuTemp!.Value, 3);

        var csv = Path.Combine(TempFolder(), "out.csv");
        store.Export(csv, T0, T0.AddHours(2));
        var lines = File.ReadAllLines(csv);
        Assert.Equal(13, lines.Length);
        Assert.All(lines, l => Assert.Equal(10, l.Count(c => c == ',')));
    }

    [Fact]
    public void HistoryKeepsThirtyDays()
    {
        var dir = TempFolder();
        File.WriteAllText(Path.Combine(dir, "2026-11-29.csv"), "old");
        File.WriteAllText(Path.Combine(dir, "2026-11-30.csv"), "kept");
        var store = new HistoryStore(dir);
        store.Add(R(0));
        store.Flush();
        Assert.False(File.Exists(Path.Combine(dir, "2026-11-29.csv")));
        Assert.True(File.Exists(Path.Combine(dir, "2026-11-30.csv")));
    }

    private static List<HealthAlert> Feed(HealthMonitor h, double from, double to, Func<double, Readings> r)
    {
        var all = new List<HealthAlert>();
        for (double s = from; s < to; s++) all.AddRange(h.Check(r(s)));
        return all;
    }

    [Fact]
    public void StoppedFanAlertsOnceAndAgainAfterItRan()
    {
        var settings = new HealthSettings { FanNames = { ["System Fan #3"] = "Rear fan" } };
        var h = new HealthMonitor(settings);
        Assert.Empty(Feed(h, 0, 60, s => R(s)));
        Assert.Contains("System Fan #3", settings.KnownFans);
        Assert.Empty(Feed(h, 60, 65, s => R(s, rpm: 0))); // a short dropout
        Assert.Empty(Feed(h, 65, 70, s => R(s)));
        var a = Assert.Single(Feed(h, 70, 200, s => R(s, rpm: 0)));
        Assert.Equal("Rear fan has stopped", a.Title);
        Assert.Contains("The other fans are running", a.Text);
        Assert.Single(h.Active);
        Assert.Empty(Feed(h, 200, 240, s => R(s)));
        Assert.Empty(h.Active);
        Assert.Single(Feed(h, 240, 260, s => R(s, rpm: 0)));
    }

    [Fact]
    public void FanThatMayStandStillOrWasNeverThereDoesNotAlert()
    {
        var h = new HealthMonitor(new HealthSettings());
        Assert.Empty(Feed(h, 0, 100, s => R(s, rpm: 0))); // empty header
        h = new HealthMonitor(new HealthSettings { KnownFans = { "System Fan #3" } });
        Assert.Empty(Feed(h, 0, 100, s => R(s, rpm: 0, percent: 0))); // the BIOS stopped it on purpose
    }

    [Fact]
    public void KnownFanThatNeverStartsAlertsAfterSpinUpAndSleepDoesNot()
    {
        var h = new HealthMonitor(new HealthSettings { KnownFans = { "System Fan #3" } });
        Assert.Empty(Feed(h, 0, 30, s => R(s, rpm: 0)));
        Assert.Single(Feed(h, 30, 60, s => R(s, rpm: 0)));

        h = new HealthMonitor(new HealthSettings { KnownFans = { "System Fan #3" } });
        Feed(h, 0, 60, s => R(s));
        Assert.Empty(Feed(h, 5000, 5020, s => R(s, rpm: 0))); // just woke up
    }

    [Fact]
    public void HeatAlertsNeedTenSecondsAndRespectTheSwitch()
    {
        var h = new HealthMonitor(new HealthSettings());
        Assert.Empty(Feed(h, 0, 5, s => R(s, cpu: 99)));
        Assert.Empty(Feed(h, 5, 10, s => R(s)));
        var a = Assert.Single(Feed(h, 10, 60, s => R(s, cpu: s % 20 < 15 ? 97 : 92))); // dips just under the limit are the same event
        Assert.Contains("97 °C", a.Title);
        h = new HealthMonitor(new HealthSettings { HeatAlerts = false });
        Assert.Empty(Feed(h, 0, 60, s => R(s, gpu: 95)));
    }

    [Fact]
    public void DriveAlerts()
    {
        var h = new HealthMonitor(new HealthSettings());
        var a = h.Check(R(0) with { Drives = new[] { new DriveReading { Id = "a", Name = "A", LifeLeft = 9 }, new DriveReading { Id = "b", Name = "B", UsedPercent = 97, LifeLeft = 99 }, new DriveReading { Id = "c", Name = "C" } } });
        Assert.Equal(new[] { "A is wearing out", "B is almost full" }, a.Select(x => x.Title));
    }

    private static CoolingCheckRun RunCheck(double cpuUnderLoad, double power, Func<double, Readings, Readings>? change = null)
    {
        var run = new CoolingCheckRun(T0);
        for (double s = 0; s <= 700 && run.Running; s++)
        {
            var r = R(s, cpu: run.LoadWanted ? cpuUnderLoad : 40) with { CpuPower = power, CpuLoad = run.LoadWanted ? 100 : 3 };
            run.Feed(change?.Invoke(s, r) ?? r);
        }
        return run;
    }

    [Fact]
    public void CoolingCheckMeasuresAndCompares()
    {
        var history = new CoolingHistory(Path.Combine(TempFolder(), "c.json"));
        Assert.True(history.IsDue(T0));
        var first = RunCheck(61, 120);
        Assert.Equal(CoolingPhase.Done, first.Phase);
        Assert.Equal(31, first.Result!.Rise, 6);
        history.Add(first.Result);
        Assert.False(history.IsDue(T0.AddDays(29)));
        Assert.True(history.IsDue(T0.AddDays(31)));
        Assert.Null(history.WarmerThanNew);

        history.Add(RunCheck(66.5, 120).Result!);
        Assert.True(history.NeedsCleaning);
        history.Add(RunCheck(66.5, 144).Result!); // same temperature at 20% more power: the cooler is fine
        Assert.False(history.NeedsCleaning);
    }

    [Fact]
    public void CoolingCheckStopsWhenSomethingIsWrong()
    {
        Assert.Contains("99 °C", RunCheck(99, 120).Problem);
        Assert.Contains("Another program", RunCheck(60, 120, (s, r) => r with { GpuLoad = 90 }).Problem);
        var lost = RunCheck(60, 120, (s, r) => s > 200 ? r with { CpuTemp = null } : r);
        Assert.Contains("readings stopped", lost.Problem);
        Assert.False(lost.LoadWanted);
    }

    [Fact]
    public void HubStopsTheLoadWhenReadingsStop()
    {
        using var hub = new MonitorHub(TempFolder(), new HealthSettings());
        CoolingCheckRun? ended = null;
        hub.CheckEnded += c => ended = c;
        hub.StartCoolingCheck(T0);
        hub.Add(R(1));
        hub.NoReading(T0.AddSeconds(5));
        Assert.Null(ended);
        hub.NoReading(T0.AddSeconds(15));
        Assert.Equal(CoolingPhase.Failed, ended!.Phase);
    }

    [Fact]
    public void CrashReportOnlyAfterAnUncleanRestartOfThePc()
    {
        var dir = TempFolder();
        var limits = new HealthSettings { KnownFans = { "System Fan #3" } };
        var boot1 = T0.AddHours(-1);
        CrashLog Session(double from, double to, Func<double, Readings> r)
        {
            var log = new CrashLog(dir);
            Assert.Null(log.Begin(T0.AddSeconds(from), boot1, limits));
            for (double s = from; s < to; s++) log.Add(r(s));
            return log;
        }

        Session(0, 100, s => R(s)).EndClean();
        Session(200, 900, s => R(s, cpu: s > 890 ? 58 : 40)); // RgbSync itself is killed: same boot, no report
        Session(1000, 1500, s => R(s, cpu: 58)); // then the PC freezes
        var after = new CrashLog(dir);
        var report = after.Begin(T0.AddSeconds(2000), T0.AddSeconds(1900), limits);
        Assert.NotNull(report);
        Assert.InRange((T0.AddSeconds(1500) - report!.TimeUtc).TotalSeconds, 0, 3);
        Assert.Contains("heat is unlikely", report.Verdict);
        Assert.InRange(report.Last.Count, 40, 50);
        after.EndClean();
        Assert.Null(new CrashLog(dir).Begin(T0.AddSeconds(5000), T0.AddSeconds(4900), limits));
        Assert.Single(new CrashLog(dir).Reports);
    }

    [Fact]
    public void CrashVerdicts()
    {
        var limits = new HealthSettings { KnownFans = { "System Fan #3" } };
        Assert.Contains("likely cause", CrashLog.Judge(new[] { R(0, cpu: 101), R(1) }, limits));
        Assert.Contains("graphics card was at 90", CrashLog.Judge(new[] { R(0, gpu: 90) }, limits));
        Assert.Contains("stood still", CrashLog.Judge(new[] { R(0, rpm: 0) }, limits));
    }

    [Fact]
    public void RenderLogMeasuresOneRender()
    {
        var path = Path.Combine(TempFolder(), "r.json");
        var log = new RenderLog(path);
        Assert.Null(log.Finished(false, T0)); // old add-on: no start signal
        log.Started("housing_v4", T0);
        log.Add(R(0, gpu: 60, rpm: 1100));
        log.Add(R(1, gpu: 70, rpm: 1190));
        log.Finished(false, T0.AddMinutes(45));
        var e = new RenderLog(path).Entries.Single();
        Assert.Equal(("housing_v4", 70d, 65d, 100d, 1190d), (e.Name, e.GpuPeak, e.GpuAverage, e.PowerAverage, e.FanTop));
        Assert.Equal(45, (e.EndUtc - e.StartUtc).TotalMinutes);
    }
}
