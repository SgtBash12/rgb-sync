using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace RgbSync.App;

/// <summary>Small text log in %APPDATA%\RgbSync\log.txt. Rotates to log.old.txt at 256 KB. Never throws.</summary>
public static class Log
{
    private static readonly object Gate = new();
    private const long MaxBytes = 256 * 1024;
    public static string Folder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RgbSync");
    public static string FilePath => Path.Combine(Folder, "log.txt");

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message, Exception? ex = null) =>
        Write("ERROR", ex is null ? message : $"{message}: {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}");

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Folder);
                var file = new FileInfo(FilePath);
                if (file.Exists && file.Length > MaxBytes)
                    File.Move(FilePath, Path.Combine(Folder, "log.old.txt"), overwrite: true);
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {level} {message}{Environment.NewLine}");
            }
        }
        catch
        {
            // Logging must never break the app.
        }
    }

    public static IReadOnlyList<string> Recent(int lines)
    {
        try
        {
            lock (Gate)
                return File.Exists(FilePath) ? File.ReadLines(FilePath).TakeLast(lines).ToList() : new List<string>();
        }
        catch
        {
            return new List<string>();
        }
    }
}
