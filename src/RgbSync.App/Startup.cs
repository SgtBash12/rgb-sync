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

    /// <summary>
    /// Creates a Task Scheduler task that starts OpenRGB as administrator (needed for the RAM's SMBus access)
    /// with its SDK server on, minimised, at sign-in. Shows one UAC prompt.
    /// </summary>
    public static bool CreateOpenRgbTask(string openRgbExe)
    {
        if (!File.Exists(openRgbExe)) throw new FileNotFoundException("OpenRGB.exe not found.", openRgbExe);
        // Small delay so USB devices are ready before OpenRGB scans.
        string args = $"/Create /F /TN \"{OpenRgbTaskName}\" /SC ONLOGON /DELAY 0000:15 /RL HIGHEST " +
                      $"/TR \"\\\"{openRgbExe}\\\" --server --startminimized\"";
        var psi = new ProcessStartInfo("schtasks.exe", args)
        {
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        using var p = Process.Start(psi);
        p?.WaitForExit(15000);
        return p?.ExitCode == 0;
    }
}
