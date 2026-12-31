using System.IO.Pipes;
using RgbSync.Core.Fans;
using RgbSync.Core.Monitoring;
using RgbSync.Core.Storage;

namespace RgbSync.Tests;

/// <summary>Behaves like the sensor library and the board's chip: values show up at the next read, and writes can get lost.</summary>
internal sealed class SimChip(params string[] headers) : IFanChip
{
    private readonly Dictionary<string, double?> _real = headers.ToDictionary(h => h, _ => (double?)null);
    private Dictionary<string, double?> _read = headers.ToDictionary(h => h, _ => (double?)null);
    private readonly Dictionary<string, double?> _library = new();
    public int LoseWrites;
    public bool Stubborn;
    public List<string> Writes { get; } = new();
    public IReadOnlyList<string> Headers => headers;
    public double? Percent(string h) => _read[h];
    public double? Real(string h) => _real[h];
    public void Read() => _read = new(_real);
    public void Leave(string h, double percent) { _real[h] = percent; Read(); }
    /// <summary>The BIOS sets the chip up again, as after sleep.</summary>
    public void Reset() { foreach (var h in headers) _real[h] = null; Read(); }
    public void Set(string h, double p)
    {
        if (_library.TryGetValue(h, out var was) && was == p) return; // the library skips a value it already sent
        _library[h] = p;
        Writes.Add($"{h}={p}");
        if (Lost()) return;
        _real[h] = p;
    }
    public void Release(string h)
    {
        if (!_library.TryGetValue(h, out var was) || was is null) return;
        _library[h] = null;
        Writes.Add($"{h}=bios");
        if (Lost()) return;
        _real[h] = null;
    }
    private bool Lost() => Stubborn || (LoseWrites > 0 && LoseWrites-- > 0);
}

public class FanGuardTests
{
    private const string Cpu = "CPU Fan", Front = "System Fan #1";
    private readonly SimChip _chip = new(Cpu, Front);
    private List<string> _note = new();
    private DateTime _now = new(2027, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    private FanGuard Guard(params string[] left) { _note = left.ToList(); return new(_chip, left, n => _note = n.ToList()); }

    private FanStatus Run(FanGuard g, FanCommand? c, double? cpu = 50, double? gpu = 50, int seconds = 1)
    {
        FanStatus s = new();
        for (int i = 0; i < seconds; i++) { _now = _now.AddSeconds(1); _chip.Read(); s = g.Step(_now, c, cpu, gpu); }
        return s;
    }

    private static FanCommand Ask(double cpu, double front) => new() { Fans = { [Cpu] = cpu, [Front] = front } };

    [Fact]
    public void WithoutACommandNothingIsWritten()
    {
        Run(Guard(), null, seconds: 20);
        Run(Guard(), FanCommand.None, seconds: 20);
        Assert.Empty(_chip.Writes);
    }

    [Fact]
    public void FollowsCommandsAndGivesTheFansBack()
    {
        var g = Guard();
        var s = Run(g, Ask(50, 40), seconds: 3);
        Assert.Equal((50d, 40d), (_chip.Real(Cpu), _chip.Real(Front)));
        Assert.Equal(2, s.Controlled.Count);
        Assert.Equal(2, _note.Count);
        Run(g, new FanCommand { Fans = { [Cpu] = 50 } }, seconds: 2);
        Assert.Null(_chip.Real(Front));
        Run(g, null, seconds: 2);
        Assert.Null(_chip.Real(Cpu));
        Assert.Empty(_note);
        Assert.Equal(4, _chip.Writes.Count);
    }

    [Fact]
    public void LimitsHoldWhateverIsAsked()
    {
        var g = Guard();
        Run(g, Ask(0, -50), seconds: 2);
        Assert.Equal((FanGuard.CoolerMinimum, 0d), (_chip.Real(Cpu), _chip.Real(Front)));
        Run(g, Ask(1e9, 250), seconds: 2);
        Assert.Equal((100d, 100d), (_chip.Real(Cpu), _chip.Real(Front)));
        Run(g, new FanCommand { Fans = { [Cpu] = double.NaN, ["Nonsense"] = 20 } }, seconds: 2);
        Assert.Null(_chip.Real(Cpu));
    }

    [Theory]
    [InlineData(97.0, 50.0)]
    [InlineData(60.0, 91.0)]
    public void TooHotMeansFullSpeedUntilItCooledDown(double cpu, double gpu)
    {
        var g = Guard();
        Run(g, Ask(40, 30), seconds: 3);
        Run(g, Ask(40, 30), cpu, gpu); // one odd reading isn't enough
        Assert.Equal(40, _chip.Real(Cpu));
        var s = Run(g, Ask(40, 30), cpu, gpu, 2);
        Assert.True(s.TooHot);
        Assert.Equal((100d, 100d), (_chip.Real(Cpu), _chip.Real(Front)));
        Run(g, Ask(40, 30), cpu - 5, gpu - 5, 5);
        Assert.Equal(100, _chip.Real(Cpu));
        Run(g, Ask(40, 30), 70, 70, 2);
        Assert.Equal(40, _chip.Real(Cpu));
    }

    [Fact]
    public void ALostCpuTemperatureGivesTheFansToTheBios()
    {
        var g = Guard();
        Run(g, Ask(40, 30), seconds: 3);
        Run(g, Ask(40, 30), cpu: null, seconds: 4);
        Assert.Equal(40, _chip.Real(Cpu));
        Run(g, Ask(40, 30), cpu: null, seconds: 3);
        Assert.Null(_chip.Real(Cpu));
        Run(g, Ask(40, 30), seconds: 2);
        Assert.Equal(40, _chip.Real(Cpu));
        // Never seen at all: don't even start.
        var blind = new SimChip(Cpu);
        new FanGuard(blind, Array.Empty<string>(), _ => { }).Step(_now, Ask(40, 30), null, 50);
        Assert.Empty(blind.Writes);
    }

    [Fact]
    public void LostWritesAreRepeated()
    {
        var g = Guard();
        _chip.LoseWrites = 3;
        Run(g, Ask(40, 30), seconds: 6);
        Assert.Equal((40d, 30d), (_chip.Real(Cpu), _chip.Real(Front)));
        _chip.LoseWrites = 2;
        g.ReleaseAll(_chip.Read);
        Assert.Equal((null, null), (_chip.Real(Cpu), _chip.Real(Front)));
        Assert.Empty(_note);
    }

    [Fact]
    public void ABoardThatIgnoresUsIsLeftToTheBios()
    {
        var g = Guard();
        _chip.Stubborn = true;
        var s = Run(g, Ask(40, 30), seconds: 20);
        Assert.Empty(s.Controlled);
        Assert.Contains("doesn't take a speed", s.Problem);
        int writes = _chip.Writes.Count;
        Run(g, Ask(40, 30), seconds: 20);
        Assert.Equal(writes, _chip.Writes.Count); // it doesn't keep trying
    }

    [Fact]
    public void AfterSleepTheSpeedIsSetAgain()
    {
        var g = Guard();
        Run(g, Ask(40, 30), seconds: 3);
        _chip.Reset();
        _now = _now.AddHours(8);
        Run(g, Ask(40, 30));
        Run(g, Ask(40, 30), seconds: 3);
        Assert.Equal((40d, 30d), (_chip.Real(Cpu), _chip.Real(Front)));
    }

    [Fact]
    public void AfterAKilledHelperTheFansGetASafeSpeed()
    {
        _chip.Leave(Cpu, 35);
        _chip.Leave(Front, 20);
        var g = Guard(Cpu, Front);
        var s = Run(g, null, seconds: 3);
        Assert.Equal((FanGuard.SafeSpeed, FanGuard.SafeSpeed), (_chip.Real(Cpu), _chip.Real(Front)));
        Assert.Equal(2, s.Held.Count);
        Run(g, Ask(45, 35), seconds: 3); // curves keep working
        Assert.Equal(45, _chip.Real(Cpu));
        g.ReleaseAll(_chip.Read);
        Assert.Equal((FanGuard.SafeSpeed, FanGuard.SafeSpeed), (_chip.Real(Cpu), _chip.Real(Front)));
        Assert.Equal(2, _note.Count); // the next helper knows as well
        Assert.True(g.AnyHeld);
    }

    [Fact]
    public void AfterARestartAnOldNoteMeansNothing()
    {
        var g = Guard(Cpu, Front);
        var s = Run(g, null, seconds: 2);
        Assert.Empty(s.Held);
        Assert.Empty(_chip.Writes);
        Assert.Empty(_note);
    }
}

public class FanCurveTests
{
    private static readonly DateTime T0 = new(2027, 1, 1, 12, 0, 0, DateTimeKind.Utc);
    private const string Cpu = "CPU Fan", Front = "System Fan #1";

    private static Readings R(double? cpu, double? gpu = 40, params (string, double)[] fans) => new()
    {
        TimeUtc = T0, CpuTemp = cpu, GpuTemp = gpu,
        Fans = (fans.Length > 0 ? fans : new[] { (Cpu, 1500d), (Front, 900d) }).Select(f => new FanReading(f.Item1, f.Item1, f.Item2, null)).ToList(),
    };

    [Fact]
    public void CurveIsLinearAndFullWhenHot()
    {
        var c = new List<CurvePoint> { new(40, 20), new(60, 40), new(80, 60) };
        Assert.Equal(20, FanCurve.At(c, 10));
        Assert.Equal(30, FanCurve.At(c, 50));
        Assert.Equal(60, FanCurve.At(c, 90));
        Assert.Equal(100, FanCurve.At(c, 95));
        Assert.Equal(100, FanCurve.At(new List<CurvePoint>(), 40));
    }

    [Fact]
    public void ShortSpikesStayQuietAndSpeedChangesGently()
    {
        var s = FanSettings.Default(Cpu);
        var f = new FanFollower(Cpu);
        var now = T0;
        double Go(double temp, int seconds) { double v = 0; for (int i = 0; i < seconds; i++) v = f.Next(now = now.AddSeconds(1), temp, s); return v; }
        double calm = Go(45, 15);
        Assert.Equal(calm, Go(85, 2)); // two seconds of load
        Assert.Equal(calm, Go(45, 5));
        double before = Go(80, 4), after = Go(80, 1);
        Assert.InRange(after - before, 0.1, 4);
        Assert.Equal(75, Go(80, 30), 0.01);
        Assert.Equal(75, Go(50, 5), 0.01); // still hot a moment ago
        Assert.InRange(Go(50, 10), 45, 74);
        Assert.True(Go(96, 6) >= 99); // full speed comes fast
    }

    [Fact]
    public void NoisyRangeIsSkipped()
    {
        var s = FanSettings.Default(Front);
        (s.NoisyFrom, s.NoisyTo) = (40, 50);
        var f = new FanFollower(Front);
        var seen = new List<double>();
        for (int i = 0; i < 200; i++) seen.Add(f.Next(T0.AddSeconds(i), 45 + i * 0.25, s));
        Assert.DoesNotContain(seen, v => v is > 40 and < 50);
        Assert.Contains(seen, v => v >= 50);
        Assert.Single(seen.Zip(seen.Skip(1)), p => p.Second - p.First > 5); // one jump, no hopping
    }

    [Fact]
    public void BrokenSettingsBecomeAWorkingCurve()
    {
        var c = new CoolingSettings { Fans = { [Cpu] = new FanSettings
        {
            Source = (FanSource)99, Curve = { new(double.NaN, 10), new(80, 20), new(50, 60), new(-500, 900), null! }, UpSeconds = double.PositiveInfinity, NoisyFrom = 80, NoisyTo = 20,
            Calibration = new() { LowestStable = double.NaN },
        } , [Front] = null! } };
        c.Clean();
        var f = c.Fans[Cpu];
        Assert.Equal(new[] { 100d, 100, 100 }, f.Curve.Select(p => p.Percent));
        Assert.Equal((3d, 0d, 0d), (f.UpSeconds, f.NoisyFrom, f.NoisyTo));
        Assert.Null(f.Calibration);
        Assert.False(c.Fans.ContainsKey(Front));
        Assert.True(f.Minimum(Cpu) >= FanGuard.CoolerMinimum);
        var store = new SettingsStore(Directory.CreateTempSubdirectory().FullName);
        store.SaveSettings(new AppSettings { Cooling = c, LayoutVersion = 3 });
        Assert.Equal(3, store.LoadSettings().Cooling.Fans[Cpu].Curve.Count);
    }

    [Fact]
    public void ControllerAsksOnlyWhenItShould()
    {
        var c = new FanController(new CoolingSettings());
        var known = new[] { Cpu, Front };
        Assert.Null(c.Next(T0, R(50), null, known, false)); // off by default
        c.Locked(s => s.FanControl = true);
        var cmd = c.Next(T0.AddSeconds(1), R(50), null, known, false)!;
        Assert.Equal(2, cmd.Fans.Count);
        Assert.Null(c.Next(T0.AddSeconds(2), R(50), null, known, hold: true)); // cooling check
        Assert.Null(c.Next(T0.AddSeconds(3), null, null, known, false)); // no readings
        cmd = c.Next(T0.AddSeconds(4), R(50, gpu: null), null, known, false)!;
        Assert.Equal(new[] { Cpu }, cmd.Fans.Keys); // the front fans follow the hotter part, and one is missing
        Assert.Equal(new[] { Cpu }, c.Next(T0.AddSeconds(5), R(50, 40, (Cpu, 1500)), null, known, false)!.Fans.Keys);
    }

    [Fact]
    public void TheCpuCoolerNeverFollowsOnlyTheGraphicsCard()
    {
        foreach (var header in new[] { "CPU Fan", "CPU Optional Fan", "System Fan #4 / Pump" })
        {
            var s = new FanSettings { Source = FanSource.Gpu, Curve = { new(45, 35), new(95, 100) } };
            s.Clean(header);
            Assert.Equal(FanSource.Hotter, s.Source);
        }
        var front = new FanSettings { Source = FanSource.Gpu, Curve = { new(45, 35), new(95, 100) } };
        front.Clean("System Fan #1");
        Assert.Equal(FanSource.Gpu, front.Source);
    }

    [Fact]
    public void AVeryHotCpuBringsEveryFanToFullSpeed()
    {
        var gpu = FanSource.Gpu;
        Assert.Equal(40, FanCurve.Demand(gpu, new Readings { CpuTemp = 94, GpuTemp = 40 }));
        Assert.Equal(96, FanCurve.Demand(gpu, new Readings { CpuTemp = 96, GpuTemp = 40 }));
        Assert.Equal(96, FanCurve.Demand(FanSource.Cpu, new Readings { CpuTemp = 40, GpuTemp = 96 }));
        Assert.Null(FanCurve.Demand(gpu, new Readings { CpuTemp = 40 }));
    }

    [Fact]
    public void FindingAFanRunsItAtFullSpeedForAMoment()
    {
        var c = new FanController(new CoolingSettings());
        c.Try(Front, 100, T0);
        var cmd = c.Next(T0, R(40), null, new[] { Cpu, Front }, false)!;
        Assert.Equal(100, cmd.Fans[Front]);
        Assert.InRange(cmd.Fans[Cpu], 30, 50);
        Assert.Null(c.Next(T0 + FanController.FindTime, R(40), null, new[] { Cpu, Front }, false));
    }

    /// <summary>A whole calibration against fans that behave like real ones: the front fans stop below 12% and start at 20%.</summary>
    [Fact]
    public void CalibrationFindsWhereAFanStopsAndStarts()
    {
        var settings = new CoolingSettings();
        var c = new FanController(settings);
        CalibrationRun? ended = null;
        c.CalibrationEnded += r => ended = r;
        Assert.Null(c.StartCalibration(R(40), new[] { Cpu, Front }, T0));
        double cpu = 1500, front = 900, lowestCpu = 100;
        var status = new FanStatus { Controlled = { Cpu, Front } };
        int s = 0;
        for (; s < 400 && ended is null; s++)
        {
            var cmd = c.Next(T0.AddSeconds(s), R(40, 40, (Cpu, cpu), (Front, front)), status, new[] { Cpu, Front }, false);
            if (cmd is null) break;
            lowestCpu = Math.Min(lowestCpu, cmd.Fans[Cpu]);
            cpu += (300 + 25 * cmd.Fans[Cpu] - cpu) * 0.6;
            double p = cmd.Fans[Front];
            bool turns = front > 100 ? p >= 12 : p >= 20;
            front += ((turns ? 15 * p : 0) - front) * 0.6;
        }
        Assert.True(ended!.Finished, ended.Problem);
        Assert.InRange(s, 60, 240);
        Assert.Equal(FanGuard.CoolerMinimum, lowestCpu);
        Assert.Equal((30d, false), (settings.Fans[Cpu].Calibration!.LowestStable, settings.Fans[Cpu].Calibration!.Stopped));
        var f = settings.Fans[Front].Calibration!;
        Assert.Equal((20d, true, true), (f.LowestStable, f.Stopped, f.Responds));
        Assert.InRange(f.TopRpm, 1450, 1500);
        Assert.Equal(23, settings.Fans[Front].Minimum(Front));
    }

    [Theory]
    [InlineData("hot", "too warm")]
    [InlineData("gone", "readings stopped")]
    [InlineData("refused", "didn't take over")]
    [InlineData("cancel", "Stopped")]
    public void CalibrationEndsWhenSomethingIsWrong(string what, string message)
    {
        var c = new FanController(new CoolingSettings());
        Assert.Contains("busy", c.StartCalibration(R(70), new[] { Front }, T0));
        Assert.Null(c.StartCalibration(R(40), new[] { Front }, T0));
        var ok = new FanStatus { Controlled = { Front } };
        FanCommand? last = null;
        for (int s = 0; s < 12; s++)
        {
            if (s == 5 && what == "cancel") c.CancelCalibration();
            last = c.Next(T0.AddSeconds(s), what == "gone" && s > 4 ? null : R(what == "hot" && s > 4 ? 82 : 40), what == "refused" ? new FanStatus() : ok, new[] { Front }, false);
        }
        Assert.Null(last); // the BIOS gets the fans back
        Assert.Contains(message, c.Calibration!.Problem);
    }

    [Fact]
    public void AStoppedFanUnderTestRaisesNoAlert()
    {
        var health = new HealthMonitor(new HealthSettings { KnownFans = { Front } }) { Testing = () => Front };
        for (int i = 0; i < 90; i++) Assert.Empty(health.Check(R(40, 40, (Front, 0)) with { TimeUtc = T0.AddSeconds(i) }));
        health.Testing = () => null;
        Assert.NotEmpty(Enumerable.Range(90, 20).SelectMany(i => health.Check(R(40, 40, (Front, 0)) with { TimeUtc = T0.AddSeconds(i) })));
    }

    [Fact]
    public async Task CommandsReachTheOtherSideAndClosingEndsThem()
    {
        var name = "fans-" + Guid.NewGuid().ToString("N");
        using var client = new FanClient(name);
        Assert.False(client.Send(FanCommand.None)); // nobody there
        await using var server = new NamedPipeServerStream(name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var wait = server.WaitForConnectionAsync();
        Assert.True(client.Send(new FanCommand { Fans = { [Front] = 42 } }));
        await wait;
        using var reader = new StreamReader(server);
        Assert.Equal(42, FanCommand.FromLine((await reader.ReadLineAsync())!)!.Fans[Front]);
        client.Release();
        Assert.Null(await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.Null(FanCommand.FromLine("{\"Fans\":null}"));
        Assert.Null(FanCommand.FromLine("nonsense"));
    }
}
