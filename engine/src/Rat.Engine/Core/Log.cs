using System.Diagnostics;
using System.Text;

namespace Rat.Core;

/// <summary>Console + file logging. Release builds have no console, so everything also goes to
/// ~/.ratwar/log.txt (truncated each launch); crashes are appended to crash_log.txt like the Python build.</summary>
public static class Log
{
    private static readonly object Gate = new();
    private static StreamWriter _file;

    public static void Init(string fileName = "log.txt")
    {
        try
        {
            Directory.CreateDirectory(Paths.UserDir);
            _file = new StreamWriter(Path.Combine(Paths.UserDir, fileName), false, Encoding.UTF8) { AutoFlush = true };
        }
        catch
        {
            _file = null;
        }
    }

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message) => Write("ERR ", message);

    [Conditional("DEBUG")]
    public static void Debug(string message) => Write("DBG ", message);

    private static void Write(string level, string message)
    {
        string line = $"{DateTime.Now:HH:mm:ss.fff} {level} {message}";
        lock (Gate)
        {
            Console.WriteLine(line);
            _file?.WriteLine(line);
        }
    }

    /// <summary>Appends an exception to ~/.ratwar/crash_log.txt. Never throws.</summary>
    public static void WriteCrash(Exception e) => WriteCrash(e.ToString());

    /// <summary>Appends a crash report (an exception, or a native fault's details) to ~/.ratwar/crash_log.txt, which
    /// unlike log.txt survives the next launch, and logs it. Never throws.</summary>
    public static void WriteCrash(string report)
    {
        try
        {
            Directory.CreateDirectory(Paths.UserDir);
            File.AppendAllText(Path.Combine(Paths.UserDir, "crash_log.txt"),
                $"\n=== crash at {DateTime.Now:O} ===\nplatform: {Environment.OSVersion}\n{report}\n");
            Error(report);
        }
        catch
        {
            // a crash log must never replace the original exception
        }
    }
}

public static class Paths
{
    /// <summary>~/.ratwar - settings, logs, crash logs, generated caches the install folder can't hold.</summary>
    public static readonly string UserDir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ratwar");

    /// <summary>Folder the executable lives in.</summary>
    public static readonly string AppDir = AppContext.BaseDirectory;

    /// <summary>Generated data (lightmaps, collision caches) for a source run lands next to the assets; a packed
    /// build can't write into its read-only install, so it uses ~/.ratwar/cache.</summary>
    public static string CacheDir => Vfs.IsPacked ? Path.Combine(UserDir, "cache") : Path.Combine(Vfs.AssetRoot, "_cache");
}
