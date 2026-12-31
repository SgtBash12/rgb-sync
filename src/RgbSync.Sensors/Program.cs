using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using LibreHardwareMonitor.Hardware;
using LibreHardwareMonitor.Hardware.Storage;
using LibreHardwareMonitor.KernelDriver;
using LibreHardwareMonitor.KernelDriver.PawnIo;
using RgbSync.Core.Fans;
using RgbSync.Core.Monitoring;
using SensorValue = RgbSync.Core.Monitoring.SensorValue;

namespace RgbSync.Sensors;

/// <summary>
/// Started by the scheduled task "RgbSync sensors". Sends one line of readings a second to Control Center, sets the fan
/// speeds it asks for within the limits of <see cref="FanGuard"/>, and exits when Control Center has been gone for a while.
/// </summary>
internal static class Program
{
    private static readonly TimeSpan WaitForClient = TimeSpan.FromSeconds(30);

    private static async Task<int> Main(string[] args)
    {
        using var single = new Mutex(true, @"Global\RgbSync.Sensors", out bool first);
        if (!first) return 0;
        if (UserSid(args) is not { } user) return 2;

        using var reader = new Reader();
        using var commands = new CommandServer(user);
        while (true)
        {
            NamedPipeServerStream created;
            try { created = CreatePipe(user); }
            // The pipe's name is taken, by a helper that is still closing. Control Center starts this one again.
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 3; }
            await using var pipe = created;
            using (var timeout = new CancellationTokenSource(WaitForClient))
            {
                try { await pipe.WaitForConnectionAsync(timeout.Token); }
                catch (OperationCanceledException) { return 0; }
            }
            try
            {
                while (true)
                {
                    long next = Environment.TickCount64 + 1000;
                    if (reader.DriverChanged) return 0; // Control Center starts it again, and then the driver is used
                    var line = Encoding.UTF8.GetBytes(reader.Read(commands.Current).ToLine() + "\n");
                    using (var limit = new CancellationTokenSource(5000)) await pipe.WriteAsync(line, limit.Token);
                    while (next - Environment.TickCount64 is var left and > 0)
                        // The fans don't wait for the next reading when Control Center lets go of them.
                        if (await commands.LetGo.WaitAsync((int)left) && commands.Current is null) reader.ReleaseFans();
                }
            }
            // Control Center closed, or it hangs; wait a little in case it comes back.
            catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
            finally { reader.ReleaseFans(); }
        }
    }

    private static SecurityIdentifier? UserSid(string[] args)
    {
        int i = Array.IndexOf(args, "--user");
        if (i < 0 || i + 1 >= args.Length) return null;
        try { return new SecurityIdentifier(args[i + 1]); }
        catch (ArgumentException) { return null; }
    }

    /// <summary>Only the person who installed the helper can read the pipe, and only from this PC.</summary>
    private static NamedPipeServerStream CreatePipe(SecurityIdentifier user) =>
        CreatePipe(SensorFrame.PipeName, PipeDirection.Out, PipeAccessRights.Read, user);

    internal static NamedPipeServerStream CreatePipe(string name, PipeDirection direction, PipeAccessRights rights, SecurityIdentifier user)
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        security.AddAccessRule(new PipeAccessRule(user, rights | PipeAccessRights.Synchronize, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(name, direction, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, FanCommand.MaxLine, 65536, security);
    }
}

/// <summary>Receives fan speeds from Control Center. The newest command counts for a few seconds and ends with the connection.</summary>
internal sealed class CommandServer : IDisposable
{
    /// <summary>What opening a pipe for writing asks for in Windows. The pipe has one instance, so nobody can add a second.</summary>
    private const PipeAccessRights Write = PipeAccessRights.Write | PipeAccessRights.ReadAttributes | PipeAccessRights.ReadPermissions | PipeAccessRights.CreateNewInstance;

    private readonly CancellationTokenSource _stop = new();
    private readonly SecurityIdentifier _user;
    private volatile Received? _latest;

    private sealed record Received(FanCommand Command, long At);

    public CommandServer(SecurityIdentifier user)
    {
        _user = user;
        _ = Task.Run(LoopAsync);
    }

    /// <summary>Released each time the fans go back to the BIOS.</summary>
    public SemaphoreSlim LetGo { get; } = new(0);

    public FanCommand? Current =>
        _latest is { } r && Environment.TickCount64 - r.At <= FanGuard.CommandLife.TotalMilliseconds ? r.Command : null;

    private async Task LoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await using var pipe = Program.CreatePipe(FanCommand.PipeName, PipeDirection.In, Write, _user);
                await pipe.WaitForConnectionAsync(_stop.Token);
                try { await ReadAsync(pipe); }
                finally
                {
                    _latest = null;
                    LetGo.Release();
                }
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                try { await Task.Delay(1000, _stop.Token); } catch (OperationCanceledException) { return; }
            }
        }
    }

    private async Task ReadAsync(Stream pipe)
    {
        var buffer = new byte[FanCommand.MaxLine];
        int have = 0;
        while (have < buffer.Length) // a longer line isn't from Control Center: hang up
        {
            int n = await pipe.ReadAsync(buffer.AsMemory(have), _stop.Token);
            if (n == 0) return;
            have += n;
            int end;
            while ((end = Array.IndexOf(buffer, (byte)'\n', 0, have)) >= 0)
            {
                if (FanCommand.FromLine(Encoding.UTF8.GetString(buffer, 0, end)) is not { } command) return;
                _latest = new Received(command, Environment.TickCount64);
                have -= end + 1;
                Buffer.BlockCopy(buffer, end + 1, buffer, 0, have);
            }
        }
    }

    public void Dispose() => _stop.Cancel();
}

/// <summary>The fan headers of the motherboard, through the sensor library.</summary>
internal sealed class Chip : IFanChip
{
    private readonly Dictionary<string, ISensor> _controls = new();
    private readonly IHardware[] _hardware;

    public Chip(IEnumerable<IHardware> board)
    {
        _hardware = board.ToArray();
        foreach (var hw in _hardware)
        {
            hw.Update();
            foreach (var s in hw.Sensors)
                if (s is { SensorType: SensorType.Control, Control: not null }) _controls.TryAdd(s.Name, s);
        }
        Headers = _controls.Keys.ToList();
    }

    public IReadOnlyList<string> Headers { get; }
    public double? Percent(string header) => _controls[header].Value;
    public void Set(string header, double percent) { lock (_controls) _controls[header].Control.SetSoftware((float)percent); }
    public void Release(string header) { lock (_controls) _controls[header].Control.SetDefault(); }
    public void ReleaseAll() { foreach (var h in Headers) Release(h); }

    public void Reread()
    {
        Thread.Sleep(20);
        foreach (var hw in _hardware) hw.Update();
    }
}

internal sealed class Reader : IDisposable
{
    // Drives are slow to ask and change slowly.
    private const int DriveEvery = 30;

    private readonly Computer _computer;
    private readonly bool _driver = PawnIo.IsInstalled;
    private string? _openError;
    private int _tick;

    /// <summary>Lists the headers under control while there are any. Only an administrator can change this folder.</summary>
    private static readonly string NotePath = Path.Combine(AppContext.BaseDirectory, "fans-in-use.txt");
    private Chip? _chip;
    private FanGuard? _guard;
    private Timer? _watchdog;
    private long _lastRead = Environment.TickCount64;
    private const int StuckAfter = 15000;

    public Reader()
    {
        // The library's default is another driver. PawnIO is the one that was agreed on, and OpenRGB uses it as well.
        HardwareDriver.Kind = HardwareDriverKind.PawnIo;
        StorageDevice.SmartUpdateCycleCount = 1;
        // RAM stays off on purpose: its sensors sit on the same bus OpenRGB uses for the RAM lights.
        _computer = new Computer { IsCpuEnabled = true, IsGpuEnabled = true, IsMotherboardEnabled = true, IsStorageEnabled = true };
        try
        {
            _computer.Open();
            _chip = new Chip(_computer.Hardware.Where(h => h.HardwareType == HardwareType.Motherboard).SelectMany(h => h.SubHardware)
                .Where(h => h.HardwareType == HardwareType.SuperIO));
            _guard = new FanGuard(_chip, ReadNote(), WriteNote);
            // A drive that doesn't answer can block a reading. The fans must not stay at an old speed for that long.
            _watchdog = new Timer(_ =>
            {
                if (_guardActive && Environment.TickCount64 - Interlocked.Read(ref _lastRead) > StuckAfter) _chip.ReleaseAll();
            }, null, 5000, 5000);
        }
        catch (Exception ex) { _openError = ex.Message; }
    }

    private volatile bool _guardActive;

    private static string[] ReadNote()
    {
        try { return File.Exists(NotePath) ? File.ReadAllLines(NotePath) : Array.Empty<string>(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Array.Empty<string>(); }
    }

    private static void WriteNote(IReadOnlyCollection<string> headers)
    {
        try
        {
            if (headers.Count == 0) { File.Delete(NotePath); return; }
            using var f = new FileStream(NotePath, FileMode.Create, FileAccess.Write, FileShare.Read);
            f.Write(Encoding.UTF8.GetBytes(string.Join("\n", headers)));
            f.Flush(flushToDisk: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* only matters if the helper is killed as well */ }
    }

    public void ReleaseFans()
    {
        if (_chip is null || _guard is null) return;
        try { _guard.ReleaseAll(_chip.Reread); }
        catch (Exception ex) { _openError ??= ex.Message; }
        _guardActive = false;
    }

    private FanStatus? StepFans(FanCommand? command, List<SensorValue> sensors)
    {
        if (_guard is null) return null;
        var r = Readings.From(new SensorFrame { TimeUtc = DateTime.UtcNow, Sensors = sensors });
        _guardActive = true;
        var status = _guard.Step(r.TimeUtc, command, r.CpuTemp, r.GpuTemp);
        _guardActive = status.Controlled.Count > 0;
        return status;
    }

    public bool DriverChanged => _tick % 10 == 0 && PawnIo.IsInstalled != _driver;

    public SensorFrame Read(FanCommand? command)
    {
        var sensors = new List<SensorValue>();
        string? error = _openError;
        string board = "";
        bool drives = _tick % DriveEvery == 0;
        foreach (var hw in _computer.Hardware.ToArray())
        {
            if (hw.HardwareType == HardwareType.Motherboard) board = hw.Name;
            try { Collect(hw, drives, sensors); }
            catch (Exception ex) { error = $"{hw.Name}: {ex.Message}"; }
        }
        _tick++;
        Interlocked.Exchange(ref _lastRead, Environment.TickCount64);
        FanStatus? fans = null;
        try { fans = StepFans(command, sensors); }
        catch (Exception ex) { error = "Fans: " + ex.Message; ReleaseFans(); }
        return new SensorFrame
        {
            HelperVersion = SensorFrame.BundledHelper, TimeUtc = DateTime.UtcNow, DriverInstalled = _driver, Board = board, Error = error, Fans = fans, Sensors = sensors,
        };
    }

    private static void Collect(IHardware hw, bool drives, List<SensorValue> into)
    {
        var group = hw.HardwareType switch
        {
            HardwareType.Cpu => HardwareGroup.Cpu,
            HardwareType.GpuNvidia or HardwareType.GpuAmd => HardwareGroup.Gpu,
            HardwareType.Motherboard or HardwareType.SuperIO or HardwareType.EmbeddedController => HardwareGroup.Board,
            HardwareType.Storage => HardwareGroup.Storage,
            _ => HardwareGroup.Other, // the CPU's own graphics would otherwise be taken for the card
        };
        if (group != HardwareGroup.Storage || drives) hw.Update();
        foreach (var s in hw.Sensors)
        {
            SensorUnit? unit = s.SensorType switch
            {
                SensorType.Temperature => SensorUnit.Temperature,
                SensorType.Fan => SensorUnit.Fan,
                SensorType.Control => SensorUnit.Percent,
                SensorType.Load => SensorUnit.Load,
                SensorType.Power => SensorUnit.Power,
                SensorType.Data => SensorUnit.Data,
                SensorType.Level => SensorUnit.Level,
                SensorType.Factor => SensorUnit.Factor,
                _ => null,
            };
            if (unit is { } u && s.Value is { } v && float.IsFinite(v))
                into.Add(new SensorValue(s.Identifier.ToString(), group, hw.Name, u, s.Name, v));
        }
        foreach (var sub in hw.SubHardware) Collect(sub, drives, into);
    }

    public void Dispose()
    {
        _watchdog?.Dispose();
        ReleaseFans();
        // Closing would put back the speed an earlier, killed helper left behind. The safe speed is better.
        if (_guard is { AnyHeld: true }) return;
        try { _computer.Close(); } catch { /* exiting */ }
    }
}
