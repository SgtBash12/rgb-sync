using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace RgbSync.App;

public static class ForegroundApp
{
    /// <summary>
    /// Process name (without .exe) of the window in front, or null. Control Center itself is always "ControlCenter",
    /// because its file has the version in its name.
    /// </summary>
    public static string? Current()
    {
        try
        {
            var hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return null;
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0) return null;
            if (pid == Environment.ProcessId) return "ControlCenter";
            using var p = Process.GetProcessById((int)pid);
            return p.ProcessName;
        }
        catch
        {
            return null;
        }
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
}
