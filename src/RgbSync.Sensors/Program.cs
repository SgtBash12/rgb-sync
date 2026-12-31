using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using LibreHardwareMonitor.Hardware;
using LibreHardwareMonitor.Hardware.Storage;
using LibreHardwareMonitor.KernelDriver;
using LibreHardwareMonitor.KernelDriver.PawnIo;
using RgbSync.Core.Monitoring;
using SensorValue = RgbSync.Core.Monitoring.SensorValue;

namespace RgbSync.Sensors;

/// <summary>
/// Started by the scheduled task "RgbSync sensors". Sends one line of readings a second to RgbSync and exits when
/// Control Center has been gone for a while.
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
                using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
                do
                {
                    if (reader.DriverChanged) return 0; // Control Center starts it again, and then the driver is used
                    var line = Encoding.UTF8.GetBytes(reader.Read().ToLine() + "\n");
                    await pipe.WriteAsync(line);
                    await pipe.FlushAsync();
                } while (await timer.WaitForNextTickAsync());
            }
            catch (IOException) { /* Control Center closed; wait a little in case it restarts */ }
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
    private static NamedPipeServerStream CreatePipe(SecurityIdentifier user)
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.Read | PipeAccessRights.Synchronize, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(SensorFrame.PipeName, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 65536, security);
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

    public Reader()
    {
        // The library's default is another driver. PawnIO is the one that was agreed on, and OpenRGB uses it as well.
        HardwareDriver.Kind = HardwareDriverKind.PawnIo;
        StorageDevice.SmartUpdateCycleCount = 1;
        // RAM stays off on purpose: its sensors sit on the same bus OpenRGB uses for the RAM lights.
        _computer = new Computer { IsCpuEnabled = true, IsGpuEnabled = true, IsMotherboardEnabled = true, IsStorageEnabled = true };
        try { _computer.Open(); }
        catch (Exception ex) { _openError = ex.Message; }
    }

    public bool DriverChanged => _tick % 10 == 0 && PawnIo.IsInstalled != _driver;

    public SensorFrame Read()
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
        return new SensorFrame
        {
            HelperVersion = SensorFrame.BundledHelper, TimeUtc = DateTime.UtcNow, DriverInstalled = _driver, Board = board, Error = error, Sensors = sensors,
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
        try { _computer.Close(); } catch { /* exiting */ }
    }
}
