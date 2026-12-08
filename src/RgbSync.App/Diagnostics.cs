using System;
using System.Linq;
using System.Text;
using RgbSync.Core.Model;

namespace RgbSync.App;

/// <summary>A short report to paste into a chat when something isn't working. Contains no personal files or screen content.</summary>
public static class Diagnostics
{
    public static string Build(App app)
    {
        var e = app.Engine;
        var s = app.Settings;
        var sb = new StringBuilder();
        sb.AppendLine($"RgbSync {typeof(App).Assembly.GetName().Version?.ToString(3)} diagnostics, {DateTime.Now:yyyy-MM-dd HH:mm}");
        sb.AppendLine($"Windows {Environment.OSVersion.Version}, .NET {Environment.Version}");
        sb.AppendLine($"OpenRGB: {(e.IsConnected ? "connected" : "not connected")} ({s.OpenRgbHost}:{s.OpenRgbPort}), status \"{e.Status}\"");
        sb.AppendLine($"OpenRGB.exe set: {(System.IO.File.Exists(s.OpenRgbPath) ? "yes" : "no")}, running: {(Startup.OpenRgbRunning ? "yes" : "no")}, sign-in task: {(Startup.OpenRgbTaskExists ? "yes" : "no")}");
        sb.AppendLine($"Profile: {s.ActiveProfile}{(app.AutoProfile != null ? $" (automatic: {app.AutoProfile})" : "")}, effect {app.CurrentEffect.Type}");
        sb.AppendLine($"Brightness {e.Brightness:0.00} × factor {e.BrightnessFactor:0.00}, {e.Fps} fps, transition {s.TransitionSeconds * 1000:0} ms");
        sb.AppendLine($"Paused {e.Paused}, focus {app.FocusMode}, idle {app.Idle}, night {s.NightEnabled} ({s.NightStart}-{s.NightEnd}), off when locked {s.OffWhenLocked}");
        sb.AppendLine();
        sb.AppendLine("Devices:");
        foreach (var d in e.Devices)
        {
            var dl = e.ReadLayout(l => l.Find(d.Name, d.Location));
            sb.AppendLine($"  [{d.Index}] {d.Kind} {d.Name} ({d.LedCount} LEDs), {(dl?.Enabled == false ? "off" : "on")}, brightness {(dl?.Brightness ?? 1) * 100:0}%");
            foreach (var z in d.Zones)
                sb.AppendLine($"      zone {z.Index} {z.Name}: {z.LedCount} LEDs (start {z.Start}, {z.LedsMin}-{z.LedsMax}){(z.Matrix != null ? ", key matrix" : "")}");
        }
        sb.AppendLine();
        sb.Append(e.ReadLayout(l => FanMapReport.Build(e.Devices, l)));
        sb.AppendLine();
        sb.AppendLine("Recent log:");
        foreach (var line in Log.Recent(40)) sb.AppendLine("  " + line);
        return sb.ToString();
    }
}
