using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace RgbSync.App;

/// <summary>
/// Setup steps that need administrator rights. Control Center starts itself again with one argument, after the Windows prompt.
/// No scripts and nothing in Temp: another program could change those between writing and running them.
/// </summary>
public static class Elevated
{
    /// <summary>Control Center's folder in Program Files, where only an administrator can change files.</summary>
    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "RgbSync");
    private static string ErrorFile => Path.Combine(Folder, "setup-error.txt");

    /// <summary>Asks for administrator rights and runs one setup step. False when the prompt was answered with No.</summary>
    public static async Task<bool> RunAsync(params string[] arguments)
    {
        try
        {
            var info = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" };
            foreach (var a in arguments) info.ArgumentList.Add(a);
            using var p = Process.Start(info);
            if (p is null) return false;
            await p.WaitForExitAsync();
            if (p.ExitCode == 0) return true;
            throw new InvalidOperationException($"The setup stopped with code {p.ExitCode}. {ReadError()}".Trim());
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) // the prompt was answered with No
        {
            return false;
        }
    }

    private static string ReadError()
    {
        try { return File.Exists(ErrorFile) ? File.ReadAllText(ErrorFile) : ""; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; }
    }

    // ---------- the part that runs with administrator rights ----------

    /// <summary>Runs the setup step the arguments ask for. Null means this is a normal start.</summary>
    public static int? Handle(string[] args)
    {
        if (args.Length == 0) return null;
        Action<string[]>? step = args[0] switch
        {
            SensorSetup.InstallArg => SensorSetup.Install,
            SensorSetup.RemoveArg => _ => SensorSetup.Remove(),
            Startup.OpenRgbArg => Startup.SetUpOpenRgb,
            _ => null,
        };
        if (step is null) return null;
        try
        {
            if (File.Exists(ErrorFile)) File.Delete(ErrorFile);
            step(args);
            if (Directory.Exists(Folder) && !Directory.EnumerateFileSystemEntries(Folder).Any()) Directory.Delete(Folder);
            return 0;
        }
        catch (Exception ex)
        {
            try { Directory.CreateDirectory(Folder); File.WriteAllText(ErrorFile, ex.Message); } catch { /* the exit code still says it */ }
            return 1;
        }
    }

    public static void CreateTask(string name, string taskXml)
    {
        Directory.CreateDirectory(Folder); // takes over the protection of Program Files
        var file = Path.Combine(Folder, "task.xml");
        File.WriteAllText(file, taskXml, Encoding.Unicode);
        try
        {
            var (code, output) = Tool("schtasks.exe", "/Create", "/F", "/TN", name, "/XML", file);
            if (code != 0) throw new InvalidOperationException("Windows didn't accept the task: " + output);
        }
        finally { File.Delete(file); }
    }

    /// <summary>Runs one of Windows' own tools, always the one from System32.</summary>
    public static (int Code, string Output) Tool(string name, params string[] args)
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, name))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var a in args) info.ArgumentList.Add(a);
        using var p = Process.Start(info);
        if (p is null) return (-1, "");
        var output = p.StandardOutput.ReadToEndAsync();
        var error = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(20000)) return (-1, name + " didn't answer.");
        return (p.ExitCode, (output.Result + " " + error.Result).Trim());
    }
}
