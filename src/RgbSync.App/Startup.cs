using System;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace RgbSync.App;

/// <summary>Start-with-Windows helpers.</summary>
public static class Startup
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "RgbSync";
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

    /// <summary>
    /// With one UAC prompt:
    /// 1. creates a Task Scheduler task that starts OpenRGB as administrator (needed for the RAM's SMBus access)
    ///    with its SDK server on, minimised, at sign-in;
    /// 2. adds a Windows Firewall rule that blocks the SDK port (6742) from the network, so only programs on this
    ///    PC can control the lights. Local connections (127.0.0.1) are not affected by the firewall.
    /// </summary>
    public static bool CreateOpenRgbTask(string openRgbExe, int port = 6742)
    {
        if (!File.Exists(openRgbExe)) throw new FileNotFoundException("OpenRGB.exe not found. Use Browse to pick it first.", openRgbExe);
        if (openRgbExe.Contains('"') || openRgbExe.Contains('%')) throw new ArgumentException("The OpenRGB path contains characters that are not supported.");

        string script = string.Join("\r\n",
            "@echo off",
            $"schtasks /Create /F /TN \"{OpenRgbTaskName}\" /SC ONLOGON /DELAY 0000:15 /RL HIGHEST /TR \"\\\"{openRgbExe}\\\" --server --startminimized\"",
            "if errorlevel 1 exit /b 1",
            $"netsh advfirewall firewall delete rule name=\"{FirewallRuleName}\" >nul 2>&1",
            $"netsh advfirewall firewall add rule name=\"{FirewallRuleName}\" dir=in action=block protocol=TCP localport={port} remoteip=any",
            "if errorlevel 1 exit /b 2",
            "exit /b 0");
        var path = Path.Combine(Path.GetTempPath(), "rgbsync-openrgb-setup.cmd");
        File.WriteAllText(path, script);
        try
        {
            var psi = new ProcessStartInfo("cmd.exe", $"/c \"\"{path}\"\"")
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            using var p = Process.Start(psi);
            p?.WaitForExit(20000);
            return p?.ExitCode == 0;
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
    }

    /// <summary>
    /// Starts OpenRGB with its SDK server. Uses the sign-in task when it exists (it already has administrator rights,
    /// so there is no prompt); otherwise starts OpenRGB.exe directly, which shows one administrator prompt.
    /// </summary>
    /// <summary>True when an OpenRGB process is running in this session.</summary>
    public static bool OpenRgbRunning => Process.GetProcessesByName("OpenRGB").Length > 0;

    /// <summary>Runs the sign-in task silently (no prompt). Returns false when the task doesn't exist.</summary>
    public static bool RunOpenRgbTask()
    {
        try
        {
            using var task = Process.Start(new ProcessStartInfo("schtasks.exe", $"/Run /TN \"{OpenRgbTaskName}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });
            return task != null && task.WaitForExit(5000) && task.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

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
    public static bool OpenRgbTaskExists
    {
        get
        {
            try
            {
                using var p = Process.Start(new ProcessStartInfo("schtasks.exe", $"/Query /TN \"{OpenRgbTaskName}\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                });
                return p != null && p.WaitForExit(5000) && p.ExitCode == 0;
            }
            catch
            {
                return false;
            }
        }
    }

    private static string StartMenuShortcut => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Programs), "RgbSync.lnk");

    public static bool StartMenuShortcutExists => File.Exists(StartMenuShortcut);

    /// <summary>Creates (or points to the current exe) the Start menu shortcut, so RgbSync can be found by typing its name.</summary>
    public static void CreateStartMenuShortcut()
    {
        var type = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("Windows Script Host is not available.");
        dynamic shell = Activator.CreateInstance(type)!;
        try
        {
            dynamic link = shell.CreateShortcut(StartMenuShortcut);
            link.TargetPath = ExePath;
            link.WorkingDirectory = Path.GetDirectoryName(ExePath) ?? "";
            link.Description = "RgbSync: lighting for the whole PC";
            link.IconLocation = ExePath + ",0";
            link.Save();
            System.Runtime.InteropServices.Marshal.FinalReleaseComObject(link);
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
        }
    }

    /// <summary>When the exe has moved, the Start menu shortcut is pointed at the new place. Silent.</summary>
    public static void RefreshStartMenuShortcut()
    {
        if (!StartMenuShortcutExists) return;
        try { CreateStartMenuShortcut(); } catch { /* keep the old one */ }
    }
}
