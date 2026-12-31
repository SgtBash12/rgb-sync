using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace RgbSync.App;

/// <summary>Start-with-Windows helpers.</summary>
public static class Startup
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "RgbSync";
    // The app was called RgbSync until 2.0. These names, the settings folder and the helper keep the old name, so an update
    // replaces what is already set up instead of adding a second copy.
    public const string OpenRgbTaskName = "OpenRGB server (RgbSync)";

    private static string ExePath => Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule!.FileName;

    public static bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string;
        }
    }

    public static void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) key.SetValue(ValueName, $"\"{ExePath}\" --minimized");
        else key.DeleteValue(ValueName, throwOnMissingValue: false);
    }

    public const string FirewallRuleName = "Block OpenRGB SDK from network (RgbSync)";

    public const string OpenRgbArg = "--set-up-openrgb";

    /// <summary>
    /// With one administrator prompt:
    /// 1. creates a Task Scheduler task that starts OpenRGB as administrator (needed for the RAM's SMBus access)
    ///    with its SDK server on, minimised, at sign-in;
    /// 2. adds a Windows Firewall rule that blocks the SDK port (6742) from the network, so only programs on this
    ///    PC can control the lights. Local connections (127.0.0.1) are not affected by the firewall.
    /// False when the prompt was answered with No.
    /// </summary>
    public static Task<bool> SetUpOpenRgbAsync(string openRgbExe, int port = 6742)
    {
        CheckOpenRgbPath(openRgbExe);
        return Elevated.RunAsync(OpenRgbArg, System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value,
            port.ToString(CultureInfo.InvariantCulture), openRgbExe);
    }

    private static void CheckOpenRgbPath(string exe)
    {
        if (!File.Exists(exe)) throw new FileNotFoundException("OpenRGB.exe not found. Use Browse to pick it first.", exe);
        if (!Path.IsPathFullyQualified(exe) || exe.StartsWith(@"\\", StringComparison.Ordinal) || exe.Contains('"') || exe.Contains('%')
            || !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("OpenRGB has to be an .exe on one of this PC's own drives.");
    }

    /// <summary>The part that runs with administrator rights. Arguments: the person's SID, the port and OpenRGB.exe.</summary>
    public static void SetUpOpenRgb(string[] args)
    {
        var sid = new System.Security.Principal.SecurityIdentifier(args[1]).Value;
        int port = int.Parse(args[2], CultureInfo.InvariantCulture);
        if (port is < 1 or > 65535) throw new ArgumentException("The OpenRGB port isn't valid.");
        CheckOpenRgbPath(args[3]);
        Elevated.CreateTask(OpenRgbTaskName, Core.Setup.TaskXml.OpenRgb(args[3], sid));
        Elevated.Tool("netsh.exe", "advfirewall", "firewall", "delete", "rule", $"name={FirewallRuleName}");
        var (code, output) = Elevated.Tool("netsh.exe", "advfirewall", "firewall", "add", "rule", $"name={FirewallRuleName}",
            "dir=in", "action=block", "protocol=TCP", $"localport={port}", "remoteip=any");
        if (code != 0) throw new InvalidOperationException("OpenRGB starts at sign-in now, but the firewall rule failed: " + output);
    }

    /// <summary>
    /// True when any program can change files next to this one without a prompt. OpenRGB runs with administrator rights,
    /// so in such a folder another program could swap it and get those rights too.
    /// </summary>
    public static bool AnyoneCanChange(string exe)
    {
        try
        {
            var probe = Path.Combine(Path.GetDirectoryName(exe)!, $".rgbsync-{Guid.NewGuid():N}");
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
            return !Environment.IsPrivilegedProcess;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>True when an OpenRGB process is running in this session.</summary>
    public static bool OpenRgbRunning => Process.GetProcessesByName("OpenRGB").Length > 0;

    /// <summary>Runs the sign-in task silently (no prompt). Returns false when the task doesn't exist.</summary>
    public static bool RunOpenRgbTask() => Tasks("/Run");

    private static bool Tasks(string what)
    {
        try { return Elevated.Tool("schtasks.exe", what, "/TN", OpenRgbTaskName).Code == 0; }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return false; }
    }

    /// <summary>
    /// Starts OpenRGB with its SDK server. Uses the sign-in task when it exists (it already has administrator rights,
    /// so there is no prompt); otherwise starts OpenRGB.exe directly, which shows one administrator prompt.
    /// </summary>
    public static void StartOpenRgb(string openRgbExe)
    {
        if (RunOpenRgbTask()) return;

        if (!File.Exists(openRgbExe)) throw new FileNotFoundException("OpenRGB.exe was not found. Pick it under Settings → OpenRGB.", openRgbExe);
        Process.Start(new ProcessStartInfo(openRgbExe, "--server --startminimized")
        {
            UseShellExecute = true,
            Verb = "runas",
            WorkingDirectory = Path.GetDirectoryName(openRgbExe) ?? "",
        });
    }

    /// <summary>True when the "OpenRGB server (RgbSync)" sign-in task exists.</summary>
    public static bool OpenRgbTaskExists => Tasks("/Query");

    private static string StartMenuShortcut => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Control Center.lnk");
    private static string OldShortcut => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Programs), "RgbSync.lnk");

    public static bool StartMenuShortcutExists => File.Exists(StartMenuShortcut) || File.Exists(OldShortcut);

    /// <summary>Creates (or points to the current exe) the Start menu shortcut, so Control Center can be found by typing its name.</summary>
    public static void CreateStartMenuShortcut()
    {
        var type = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("Windows Script Host is not available.");
        dynamic shell = Activator.CreateInstance(type)!;
        try
        {
            dynamic link = shell.CreateShortcut(StartMenuShortcut);
            link.TargetPath = ExePath;
            link.WorkingDirectory = Path.GetDirectoryName(ExePath) ?? "";
            link.Description = "Control Center: lighting for the whole PC";
            link.IconLocation = ExePath + ",0";
            link.Save();
            if (File.Exists(OldShortcut)) File.Delete(OldShortcut);
            System.Runtime.InteropServices.Marshal.FinalReleaseComObject(link);
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
        }
    }

    /// <summary>
    /// When the exe has moved or got a new name, the sign-in entry and the Start menu shortcut are pointed at it. Silent.
    /// Without this, Windows would go on starting the old version.
    /// </summary>
    public static void RefreshPaths()
    {
        try { if (IsEnabled) SetEnabled(true); } catch { /* keep the old one */ }
        if (!StartMenuShortcutExists) return;
        try { CreateStartMenuShortcut(); } catch { /* keep the old one */ }
    }
}
