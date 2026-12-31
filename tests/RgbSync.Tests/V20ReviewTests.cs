using System.Xml.Linq;
using RgbSync.Core.Engine;
using RgbSync.Core.Hue;
using RgbSync.Core.Model;
using RgbSync.Core.Monitoring;
using RgbSync.Core.Setup;
using RgbSync.Core.Storage;

namespace RgbSync.Tests;

/// <summary>What the security and performance review of 2.0 changed.</summary>
public class V20ReviewTests
{
    private const string Sid = "S-1-5-21-1-2-3-1001";
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
    private static readonly DateTime T0 = new(2026, 12, 30, 12, 0, 0, DateTimeKind.Utc);
    private static string TempFolder() => Directory.CreateTempSubdirectory("rgbsync-test").FullName;

    [Fact]
    public void OnlyAnAdministratorCanChangeTheTasks()
    {
        foreach (var xml in new[] { TaskXml.OpenRgb(@"C:\A & B\OpenRGB.exe", Sid), TaskXml.Sensors(@"C:\A & B\OpenRGB.exe", Sid) })
        {
            var task = XDocument.Parse(xml);
            Assert.Equal($"D:P(A;;FA;;;BA)(A;;FA;;;SY)(A;;FRFX;;;{Sid})", task.Descendants(Ns + "SecurityDescriptor").Single().Value);
            Assert.Equal("\"C:\\A & B\\OpenRGB.exe\"", task.Descendants(Ns + "Command").Single().Value);
            Assert.Equal("PT0S", task.Descendants(Ns + "ExecutionTimeLimit").Single().Value); // the default stops it after three days
        }
        Assert.Single(XDocument.Parse(TaskXml.OpenRgb("x", Sid)).Descendants(Ns + "LogonTrigger"));
        Assert.Empty(XDocument.Parse(TaskXml.Sensors("x", Sid)).Descendants(Ns + "LogonTrigger"));
    }

    [Theory]
    [InlineData("192.168.1.20", true)]
    [InlineData("10.0.0.7", true)]
    [InlineData("172.16.3.4", true)]
    [InlineData("172.32.3.4", false)]
    [InlineData("8.8.8.8", false)]
    [InlineData("192.168.1", false)]
    [InlineData("192.168.1.20/x@evil.example", false)]
    [InlineData("evil.example", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void TheHueKeyOnlyGoesToTheHomeNetwork(string? address, bool ok) => Assert.Equal(ok, HueClient.IsBridgeAddress(address));

    [Fact]
    public void ImportedProfilesAreCleaned()
    {
        var file = Path.Combine(TempFolder(), "x.rgbprofile.json");
        File.WriteAllText(file, """
            {"Type":"Wave","Colors":null,"Speed":1e300,"Keyframes":[null,{"Time":-5,"Colors":["#112233","nonsense",null]}],
             "Parts":{"Ram":{"Type":"Static","Colors":["#zz","#FFFFFF"],"Parts":{"Gpu":{"Type":"Static"}}},"Gpu":null}}
            """);
        var (_, e) = SettingsStore.ReadProfileFile(file);
        Assert.Empty(e.Colors);
        Assert.Equal(20, e.Speed);
        Assert.Equal(new[] { "#112233" }, Assert.Single(e.Keyframes).Colors);
        var part = Assert.Single(e.Parts!).Value;
        Assert.Equal(new[] { "#FFFFFF" }, part.Colors);
        Assert.Null(part.Parts);
        e.Clone();

        File.WriteAllText(file, """{"Type":"Static","Parts":{"Ram":{"Type":99}}}""");
        Assert.Throws<InvalidDataException>(() => SettingsStore.ReadProfileFile(file));
        File.WriteAllText(file, new string(' ', 2 << 20) + "{}");
        Assert.Throws<InvalidDataException>(() => SettingsStore.ReadProfileFile(file));
    }

    [Theory]
    [InlineData("""{"Sensors":null}""")]
    [InlineData("""{"Sensors":[null]}""")]
    [InlineData("""{"Sensors":[{"Id":null,"Name":"x","Hardware":"y"}]}""")]
    [InlineData("null")]
    [InlineData("nonsense")]
    public void BrokenSensorLinesAreIgnored(string line) => Assert.Null(SensorFrame.FromLine(line));

    [Fact]
    public void AFullDiskDoesNotStopTheCoolingCheckFromWatchingTheTemperature()
    {
        var dir = TempFolder();
        using var hub = new MonitorHub(dir, new HealthSettings());
        CoolingCheckRun? ended = null;
        hub.CheckEnded += c => ended = c;
        hub.StartCoolingCheck(T0);
        Directory.Delete(Path.Combine(dir, "crashlog"), true); // every write to the crash log fails from now on
        int failed = 0;
        for (int s = 1; s <= 5 && ended is null; s++)
            try { hub.Add(new Readings { TimeUtc = T0.AddSeconds(s), CpuTemp = 120, CaseTemp = 30 }); }
            catch (IOException) { failed++; }
        Assert.True(failed > 0);
        Assert.Contains("reached 120", ended!.Problem);
        Directory.CreateDirectory(Path.Combine(dir, "crashlog"));
    }

    [Fact]
    public void UnchangedSettingsAreNotWrittenAgain()
    {
        var store = new SettingsStore(TempFolder());
        var path = Path.Combine(store.Folder, "settings.json");
        var s = new AppSettings { Brightness = 0.5 };
        store.SaveSettings(s);
        File.WriteAllText(path, "marker");
        store.SaveSettings(s);
        Assert.Equal("marker", File.ReadAllText(path));
        s.Brightness = 0.6;
        store.SaveSettings(s);
        Assert.Contains("0.6", File.ReadAllText(path));
        File.Delete(path);
        store.SaveSettings(s);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void MovingAPartDoesNotSetTheModeAgain()
    {
        var pc = FakeBackend.ChristiansPc();
        using var engine = new RgbEngine(pc, new LayoutConfig(), new() { Type = Core.Effects.EffectType.Static, Colors = { "#FFFFFF" } }) { Fps = 60 };
        void Until(Func<bool> done) => Assert.True(SpinWait.SpinUntil(done, 3000));
        engine.Start();
        Until(() => pc.SendCount > 3);
        int prepared = pc.Prepared.Count;
        for (int i = 0; i < 5; i++)
        {
            int sent = pc.SendCount;
            engine.EditLayout(_ => { });
            Until(() => pc.SendCount > sent);
        }
        Assert.Equal(prepared, pc.Prepared.Count);
        engine.Paused = true;
        Until(() => pc.Prepared.Count > prepared); // other software may have changed the mode meanwhile
        engine.Stop(false);
    }
}
