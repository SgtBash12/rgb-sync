using System;
using System.Diagnostics;
using System.Linq;
using Microsoft.Win32;

namespace RgbSync.App;

/// <summary>Finds other programs that may control the same lights. Two programs on one light controller make the lights flicker.</summary>
public static class LightConflicts
{
    private static readonly string[] Names = { "RGBFusion", "SelLed", "GigabyteControlCenter", "iCUE", "SignalRgb", "LightingService", "Aura", "MysticLight", "Razer Synapse", "RazerAppEngine" };

    /// <summary>For the log and the diagnostics, for example "GCC, 2 × OpenRGB, Windows Dynamic Lighting on".</summary>
    public static string Describe()
    {
        var all = Process.GetProcesses();
        try
        {
            var found = all.Select(p => p.ProcessName)
                .Where(n => n.Equals("GCC", StringComparison.OrdinalIgnoreCase) || Names.Any(x => n.StartsWith(x, StringComparison.OrdinalIgnoreCase)))
                .Distinct(StringComparer.OrdinalIgnoreCase).Order().ToList();
            int openRgb = all.Count(p => p.ProcessName.Equals("OpenRGB", StringComparison.OrdinalIgnoreCase));
            if (openRgb > 1) found.Add($"{openRgb} × OpenRGB");
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Lighting");
            if (key?.GetValue("AmbientLightingEnabled") is int on) found.Add("Windows Dynamic Lighting " + (on != 0 ? "on" : "off"));
            return found.Count > 0 ? string.Join(", ", found) : "none found";
        }
        finally { foreach (var p in all) p.Dispose(); }
    }
}
