using System.Globalization;

namespace MangaToolkit.CbzMeta;

/// <summary>cbz_metadata.log next to the exe, same file name and line format as the standalone tool (was log.py).</summary>
public static class Log
{
    private static readonly object Gate = new();

    public static string LogFile => Path.Combine(Settings.DataDir, "cbz_metadata.log");

    public static void Info(string message) => Write("INFO", message);
    public static void Warning(string message) => Write("WARNING", message);
    public static void Error(string message) => Write("ERROR", message);

    private static void Write(string level, string message)
    {
        // "2026-12-20 10:15:30,123 INFO:message", like Python's logging default
        var stamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss,fff", CultureInfo.InvariantCulture);
        try
        {
            lock (Gate)
                File.AppendAllText(LogFile, $"{stamp} {level}:{message}{Environment.NewLine}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Logging must never take the app down (Python falls back to a NullHandler).
        }
    }
}
