using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MangaToolkit;

/// <summary>
/// Where things live on disk, and the one config file the whole app shares (was settings.py).
/// Everything sits next to the exe. If that folder is read-only the app falls back to
/// %APPDATA%\MangaToolkit instead.
/// </summary>
public static class Settings
{
    public const string DefaultRoot = @"E:\E-Books\Manga";

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,   // keep non-ASCII titles readable
    };

    public static string BaseDir { get; } = ResolveBaseDir();
    public static string DataDir { get; private set; } = ResolveDataDir(BaseDir);

    public static string ConfigFile => Path.Combine(DataDir, "config.json");
    public static string MatchesFile => Path.Combine(DataDir, "matches.json");
    public static string UnresolvedFile => Path.Combine(DataDir, "unresolved.json");
    public static string ErrorLog => Path.Combine(DataDir, "error.log");

    /// <summary>The old Chapter Tool settings, read once to fill in anything config.json lacks.</summary>
    internal static string LegacySettingsFile { get; set; } = DefaultLegacyFile();

    private static string ResolveBaseDir()
    {
        // Published as a single file the assembly has no Location; the exe's own folder is what we want.
        var bundled = string.IsNullOrEmpty(typeof(Settings).Assembly.Location);
        var dir = bundled ? Path.GetDirectoryName(Environment.ProcessPath) : AppContext.BaseDirectory;
        return Path.TrimEndingDirectorySeparator(dir ?? AppContext.BaseDirectory);
    }

    private static string AppData() =>
        Environment.GetEnvironmentVariable("APPDATA") is { Length: > 0 } appData
            ? appData
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    private static string DefaultLegacyFile() => Path.Combine(AppData(), "ChapterTool", "settings.json");

    private static string ResolveDataDir(string baseDir)
    {
        try
        {
            var probe = Path.Combine(baseDir, ".write_test");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return baseDir;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            var dir = Path.Combine(AppData(), "MangaToolkit");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    /// <summary>Tests only: point every data file at another folder.</summary>
    internal static void UseDataDir(string dir, string legacyFile)
    {
        DataDir = dir;
        LegacySettingsFile = legacyFile;
    }

    /// <summary>Tests only: back to the real locations.</summary>
    internal static void ResetPaths()
    {
        DataDir = ResolveDataDir(BaseDir);
        LegacySettingsFile = DefaultLegacyFile();
    }

    /// <summary>Parsed JSON from <paramref name="path"/>, or null if it is missing or unreadable.</summary>
    public static JsonNode? LoadJson(string path)
    {
        try
        {
            using var f = File.OpenRead(path);
            return JsonNode.Parse(f);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Write JSON (indented, UTF-8). Disk errors are swallowed; returns whether it worked.</summary>
    public static bool SaveJson(string path, JsonNode? data)
    {
        try
        {
            File.WriteAllText(path, (data?.ToJsonString(WriteOptions)) ?? "null");
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// config.json, topped up with the old Chapter Tool settings for anything it lacks.
    /// The old Cover Sync config.json is read as it is: its manga "root" becomes the shared parent
    /// folder, and the old %APPDATA%\ChapterTool settings fill in the rename options.
    /// </summary>
    public static JsonObject LoadConfig()
    {
        var data = new JsonObject();
        if (LoadJson(LegacySettingsFile) is JsonObject old)
            Update(data, old);
        if (LoadJson(ConfigFile) is JsonObject cur)
        {
            if (Util.IsTruthy(cur["root"]) && !Util.IsTruthy(cur["folder"]))
                data.Remove("folder");
            Update(data, cur);
        }
        return data;
    }

    public static void SaveConfig(JsonObject data) => SaveJson(ConfigFile, data);

    public static void LogError(string text)
    {
        try
        {
            var stamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
            File.AppendAllText(ErrorLog, $"[{stamp}]{Environment.NewLine}{text}{Environment.NewLine}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Logging must never take the app down.
        }
    }

    private static void Update(JsonObject target, JsonObject source)
    {
        foreach (var (key, value) in source)
            target[key] = value?.DeepClone();
    }
}
