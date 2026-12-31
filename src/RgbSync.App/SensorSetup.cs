using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Threading.Tasks;
using RgbSync.Core.Setup;

namespace RgbSync.App;

/// <summary>
/// Installs the sensor helper with one administrator prompt. The helper goes to Program Files, where only an
/// administrator can change it, and a Windows task starts it on request with administrator rights. Control Center itself keeps
/// running without them.
/// </summary>
public static class SensorSetup
{
    public const string TaskName = "RgbSync sensors";
    public const string InstallArg = "--install-sensors", RemoveArg = "--remove-sensors";
    private const string ProcessName = "RgbSync.Sensors";

    private static string HelperPath => Path.Combine(Elevated.Folder, "RgbSync.Sensors.exe");

    public static bool Installed => File.Exists(HelperPath);

    /// <summary>This build has the helper inside. A build made without it (during development) can't install it.</summary>
    public static bool Available => typeof(SensorSetup).Assembly.GetManifestResourceNames().Contains("RgbSync.Sensors.exe");

    /// <summary>Asks for administrator rights and installs or updates the helper. False when the prompt was refused.</summary>
    public static Task<bool> InstallAsync() => WithFansReleased(() => Elevated.RunAsync(InstallArg, WindowsIdentity.GetCurrent().User!.Value));

    public static Task<bool> RemoveAsync() => WithFansReleased(() => Elevated.RunAsync(RemoveArg));

    /// <summary>The setup ends the running helper, so it has to give the fans back to the BIOS before that.</summary>
    private static async Task<bool> WithFansReleased(Func<Task<bool>> work)
    {
        App.Current.HoldFans(true);
        try
        {
            await Task.Delay(1500);
            return await work();
        }
        finally { App.Current.HoldFans(false); }
    }

    /// <summary>Starts the helper through its task, without a prompt.</summary>
    public static void RunTask()
    {
        if (Installed) Elevated.Tool("schtasks.exe", "/Run", "/TN", TaskName);
    }

    // ---------- the part that runs with administrator rights ----------

    public static void Remove()
    {
        StopHelper();
        Elevated.Tool("schtasks.exe", "/Delete", "/F", "/TN", TaskName);
        if (!Installed) return;
        File.Delete(HelperPath);
        File.Delete(Path.Combine(Elevated.Folder, "fans-in-use.txt"));
    }

    public static void Install(string[] args)
    {
        var userSid = new SecurityIdentifier(args[1]).Value;
        using var helper = typeof(SensorSetup).Assembly.GetManifestResourceStream("RgbSync.Sensors.exe")
                           ?? throw new InvalidOperationException("This build doesn't contain the sensor helper.");
        StopHelper();
        Directory.CreateDirectory(Elevated.Folder); // takes over the protection of Program Files
        using (var file = new FileStream(HelperPath, FileMode.Create, FileAccess.Write, FileShare.None)) helper.CopyTo(file);
        Elevated.CreateTask(TaskName, TaskXml.Sensors(HelperPath, userSid));
    }

    private static void StopHelper()
    {
        Elevated.Tool("schtasks.exe", "/End", "/TN", TaskName);
        foreach (var p in Process.GetProcessesByName(ProcessName))
            using (p)
            {
                // Only the installed one, not something else with the same name.
                try
                {
                    if (!string.Equals(p.MainModule?.FileName, HelperPath, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!p.WaitForExit(3000)) { p.Kill(); p.WaitForExit(3000); }
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { /* already gone */ }
            }
    }

    // ---------- the PawnIO driver ----------

    /// <summary>
    /// Installs the signed PawnIO driver with Windows' own package manager, in a visible window, or opens its website.
    /// Returns what the person should do next.
    /// </summary>
    public static string InstallDriver()
    {
        try
        {
            var winget = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\winget.exe");
            Process.Start(new ProcessStartInfo(winget, "install --id namazso.PawnIO --exact --source winget") { UseShellExecute = true });
            return "Follow the window that opened. The readings appear here within a minute after it is done.";
        }
        catch (Win32Exception)
        {
            Process.Start(new ProcessStartInfo("https://pawnio.eu") { UseShellExecute = true });
            return "Download and run the installer from the page that opened. The readings appear here within a minute.";
        }
    }
}
