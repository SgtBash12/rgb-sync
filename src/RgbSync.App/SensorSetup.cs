using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using RgbSync.Core.Monitoring;

namespace RgbSync.App;

/// <summary>
/// Installs the sensor helper with one administrator prompt. The helper goes to Program Files, where only an
/// administrator can change it, and a Windows task starts it on request with administrator rights. RgbSync itself keeps
/// running without them.
/// </summary>
public static class SensorSetup
{
    public const string TaskName = "RgbSync sensors";
    private const string InstallArg = "--install-sensors", RemoveArg = "--remove-sensors";
    private const string ProcessName = "RgbSync.Sensors";

    private static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "RgbSync");
    private static string HelperPath => Path.Combine(Folder, "RgbSync.Sensors.exe");

    public static bool Installed => File.Exists(HelperPath);

    /// <summary>This build has the helper inside. A build made without it (during development) can't install it.</summary>
    public static bool Available => typeof(SensorSetup).Assembly.GetManifestResourceNames().Contains("RgbSync.Sensors.exe");

    /// <summary>Asks for administrator rights and installs or updates the helper. False when the prompt was refused.</summary>
    public static Task<bool> InstallAsync() => RunElevatedAsync($"{InstallArg} {WindowsIdentity.GetCurrent().User!.Value}");

    public static Task<bool> RemoveAsync() => RunElevatedAsync(RemoveArg);

    private static async Task<bool> RunElevatedAsync(string arguments)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, arguments) { UseShellExecute = true, Verb = "runas" });
            if (p is null) return false;
            await p.WaitForExitAsync();
            if (p.ExitCode == 0) return true;
            throw new InvalidOperationException($"The sensor setup stopped with code {p.ExitCode}. {ReadError()}".Trim());
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) // the prompt was answered with No
        {
            return false;
        }
    }

    private static string ErrorFile => Path.Combine(Folder, "setup-error.txt");
    private static string ReadError()
    {
        try { return File.Exists(ErrorFile) ? File.ReadAllText(ErrorFile) : ""; } catch (IOException) { return ""; }
    }

    /// <summary>Starts the helper through its task, without a prompt.</summary>
    public static void RunTask()
    {
        if (Installed) Tool("schtasks.exe", "/Run", "/TN", TaskName);
    }

    // ---------- the part that runs with administrator rights ----------

    /// <summary>Handles the setup arguments. Null means this is a normal start.</summary>
    public static int? HandleArguments(string[] args)
    {
        if (args.Length == 0 || args[0] is not (InstallArg or RemoveArg)) return null;
        try
        {
            if (args[0] == RemoveArg)
            {
                StopHelper();
                Tool("schtasks.exe", "/Delete", "/F", "/TN", TaskName);
                if (Installed) File.Delete(HelperPath);
                if (File.Exists(ErrorFile)) File.Delete(ErrorFile);
                if (Directory.Exists(Folder) && !Directory.EnumerateFileSystemEntries(Folder).Any()) Directory.Delete(Folder);
                return 0;
            }
            Install(new SecurityIdentifier(args[1]).Value);
            return 0;
        }
        catch (Exception ex)
        {
            try { File.WriteAllText(ErrorFile, ex.Message); } catch { }
            return 1;
        }
    }

    private static void Install(string userSid)
    {
        using var helper = typeof(SensorSetup).Assembly.GetManifestResourceStream("RgbSync.Sensors.exe")
                           ?? throw new InvalidOperationException("This build doesn't contain the sensor helper.");
        StopHelper();
        Directory.CreateDirectory(Folder); // takes over the protection of Program Files
        if (File.Exists(ErrorFile)) File.Delete(ErrorFile);
        using (var file = new FileStream(HelperPath, FileMode.Create, FileAccess.Write, FileShare.None)) helper.CopyTo(file);

        // Written next to the helper, not in Temp: a program without administrator rights could change it there.
        var xml = Path.Combine(Folder, "task.xml");
        File.WriteAllText(xml, TaskXml(HelperPath, userSid), Encoding.Unicode);
        try
        {
            var (code, output) = Tool("schtasks.exe", "/Create", "/F", "/TN", TaskName, "/XML", xml);
            if (code != 0) throw new InvalidOperationException("Windows didn't accept the task: " + output);
        }
        finally { File.Delete(xml); }
    }

    /// <summary>
    /// No trigger: it only runs when RgbSync asks. The person may start it but not change it.
    /// </summary>
    public static string TaskXml(string exe, string userSid) => $"""
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <RegistrationInfo>
            <Description>Reads temperatures, fan speeds and drive health for RgbSync. Started by RgbSync, and stops when RgbSync closes.</Description>
            <SecurityDescriptor>D:P(A;;FA;;;BA)(A;;FA;;;SY)(A;;FRFX;;;{userSid})</SecurityDescriptor>
          </RegistrationInfo>
          <Principals>
            <Principal id="Author">
              <UserId>{userSid}</UserId>
              <LogonType>InteractiveToken</LogonType>
              <RunLevel>HighestAvailable</RunLevel>
            </Principal>
          </Principals>
          <Settings>
            <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
            <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
            <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
            <AllowStartOnDemand>true</AllowStartOnDemand>
            <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
          </Settings>
          <Actions Context="Author">
            <Exec>
              <Command>"{System.Security.SecurityElement.Escape(exe)}"</Command>
              <Arguments>--user {userSid}</Arguments>
            </Exec>
          </Actions>
        </Task>
        """;

    private static void StopHelper()
    {
        Tool("schtasks.exe", "/End", "/TN", TaskName);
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

    private static (int Code, string Output) Tool(string name, params string[] args)
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, name))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var a in args) info.ArgumentList.Add(a);
        using var p = Process.Start(info);
        if (p is null) return (-1, "");
        var error = p.StandardError.ReadToEndAsync();
        string output = p.StandardOutput.ReadToEnd();
        p.WaitForExit(20000);
        return (p.HasExited ? p.ExitCode : -1, (output + " " + error.Result).Trim());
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
            Process.Start(new ProcessStartInfo("winget.exe", "install --id namazso.PawnIO --exact --source winget") { UseShellExecute = true });
            return "Follow the window that opened. The readings appear here within a minute after it is done.";
        }
        catch (Win32Exception)
        {
            Process.Start(new ProcessStartInfo("https://pawnio.eu") { UseShellExecute = true });
            return "Download and run the installer from the page that opened. The readings appear here within a minute.";
        }
    }
}
