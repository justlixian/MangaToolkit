using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MangaToolkit.CbzMeta;

/// <summary>A saved series: its name, when it was last saved, and its aliases.</summary>
public sealed record SeriesInfo(string Name, string UpdatedAt, IReadOnlyList<string> Aliases);

/// <summary>Saved series metadata and aliases (series.db, SQLite). Was cbzmeta/seriesdb.py.</summary>
public sealed partial class SeriesDatabase : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,                                    // json.dumps(indent=2, ensure_ascii=False)
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    [GeneratedRegex(@"\b\d+\.\d+\b\s*")]
    private static partial Regex DecimalNumber();

    private readonly SqliteDb _db;

    public SeriesDatabase(string? dbPath = null)
    {
        DbPath = dbPath ?? Path.Combine(Settings.DataDir, "series.db");
        _db = SqliteDb.Open(DbPath);
        _db.Execute("PRAGMA journal_mode=WAL");                   // better concurrent read/write behaviour
        InitDatabase();
    }

    public string DbPath { get; }

    public void Dispose() => _db.Dispose();

    // ---- the one shared database, opened on first use (was get_db)

    private static SeriesDatabase? _shared;
    private static readonly object SharedLock = new();

    public static SeriesDatabase Shared
    {
        get
        {
            lock (SharedLock) return _shared ??= new SeriesDatabase();
        }
    }

    /// <summary>Remove decimal numbers from a series name (2.5 goes; 7th and "Lv. 9999" stay).</summary>
    public static string NormalizeSeriesName(string seriesName)
    {
        if (string.IsNullOrEmpty(seriesName)) return seriesName;
        var normalized = DecimalNumber().Replace(seriesName, "");
        return Constants.WhitespacePattern.Replace(normalized, " ").Trim();
    }

    private void InitDatabase()
    {
        try
        {
            _db.Execute("""
                CREATE TABLE IF NOT EXISTS series_metadata (
                    series_name TEXT PRIMARY KEY,
                    metadata_json TEXT NOT NULL,
                    updated_at TEXT NOT NULL
                )
                """);
            _db.Execute("""
                CREATE TABLE IF NOT EXISTS series_aliases (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    series_name TEXT NOT NULL,
                    alias TEXT NOT NULL,
                    FOREIGN KEY (series_name) REFERENCES series_metadata (series_name) ON DELETE CASCADE,
                    UNIQUE(series_name, alias)
                )
                """);
        }
        catch (SqliteException e)
        {
            Log.Error($"Error initializing database: {e.Message}");
        }
    }

    /// <summary>datetime.now().isoformat(): fractional seconds only when there are any.</summary>
    private static string Now()
    {
        var now = DateTime.Now;
        var micro = now.ToString("ffffff", CultureInfo.InvariantCulture);
        return now.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture) + (micro == "000000" ? "" : "." + micro);
    }

    private static string FormatMetadata(Metadata metadata)
    {
        var obj = new JsonObject();
        foreach (var (k, v) in metadata) obj[k] = v;
        return obj.ToJsonString(JsonOptions);
    }

    private static Metadata? ParseMetadata(string json)
    {
        if (JsonNode.Parse(json) is not JsonObject obj) return null;
        var meta = new Metadata();
        foreach (var (k, v) in obj)
        {
            meta[k] = v switch
            {
                null => "",
                JsonValue jv when jv.TryGetValue<string>(out var s) => s,
                JsonValue jv when jv.TryGetValue<bool>(out var b) => b ? "True" : "False",
                _ => v.ToJsonString(),                           // numbers keep their text; nested values stay JSON
            };
        }
        return meta;
    }

    /// <summary>Save or update series metadata. Throws <see cref="ArgumentException"/> for an empty name;
    /// returns false when the database refuses.</summary>
    public bool SaveSeriesMetadata(string seriesName, Metadata metadata)
    {
        if (string.IsNullOrWhiteSpace(seriesName))
            throw new ArgumentException("Series name cannot be empty");
        seriesName = NormalizeSeriesName(seriesName.Trim());
        if (seriesName.Length == 0)
            throw new ArgumentException("Series name cannot be empty after normalization");

        var json = FormatMetadata(metadata);
        try
        {
            _db.InTransaction(() =>
            {
                // upsert without ON CONFLICT, so older Windows SQLite builds work too
                var changed = _db.Execute("UPDATE series_metadata SET metadata_json = ?, updated_at = ? WHERE series_name = ?",
                                          json, Now(), seriesName);
                if (changed == 0)
                    _db.Execute("INSERT INTO series_metadata (series_name, metadata_json, updated_at) VALUES (?, ?, ?)",
                                seriesName, json, Now());
            });
            return true;
        }
        catch (SqliteException e)
        {
            Log.Error($"Error saving series metadata: {e.Message}");
            return false;
        }
    }

    public Metadata? LoadSeriesMetadata(string seriesName)
    {
        if (string.IsNullOrWhiteSpace(seriesName)) return null;
        seriesName = seriesName.Trim();
        try
        {
            var rows = _db.Query("SELECT metadata_json FROM series_metadata WHERE series_name = ?", seriesName);
            if (rows.Count == 0)
            {
                // Saved names are normalized (2.5 stripped), so retry with the normalized name
                var normalized = NormalizeSeriesName(seriesName);
                if (normalized.Length > 0 && normalized != seriesName)
                    rows = _db.Query("SELECT metadata_json FROM series_metadata WHERE series_name = ?", normalized);
            }
            return rows.Count > 0 ? ParseMetadata((string)rows[0][0]!) : null;
        }
        catch (Exception e) when (e is SqliteException or JsonException)
        {
            Log.Error($"Error loading series metadata: {e.Message}");
            return null;
        }
    }

    /// <summary>Delete a series and its aliases. True if the series existed.</summary>
    public bool DeleteSeries(string seriesName)
    {
        if (string.IsNullOrWhiteSpace(seriesName)) return false;
        seriesName = seriesName.Trim();
        try
        {
            var deleted = 0;
            // foreign keys are not enforced, so the aliases are deleted explicitly
            _db.InTransaction(() =>
            {
                _db.Execute("DELETE FROM series_aliases WHERE series_name = ?", seriesName);
                deleted = _db.Execute("DELETE FROM series_metadata WHERE series_name = ?", seriesName);
            });
            return deleted > 0;
        }
        catch (SqliteException e)
        {
            Log.Error($"Error deleting series metadata: {e.Message}");
            return false;
        }
    }

    /// <summary>Series whose name contains the text (case-insensitive for plain letters), newest first.</summary>
    public List<(string Name, string UpdatedAt)> SearchSeries(string searchTerm)
    {
        if (string.IsNullOrWhiteSpace(searchTerm)) return new();
        try
        {
            return _db.Query("SELECT series_name, updated_at FROM series_metadata WHERE series_name LIKE ? ORDER BY updated_at DESC",
                             $"%{searchTerm.Trim()}%")
                      .Select(r => ((string)r[0]!, (string)r[1]!)).ToList();
        }
        catch (SqliteException e)
        {
            Log.Error($"Error searching series: {e.Message}");
            return new();
        }
    }

    /// <summary>Replace all aliases of a series. Throws <see cref="ArgumentException"/> for an empty name.
    /// If anything fails (a repeated alias, say) nothing is changed and false is returned.</summary>
    public bool SaveSeriesAliases(string seriesName, IEnumerable<string>? aliases)
    {
        if (string.IsNullOrWhiteSpace(seriesName))
            throw new ArgumentException("Series name cannot be empty");
        seriesName = seriesName.Trim();
        try
        {
            _db.InTransaction(() =>
            {
                _db.Execute("DELETE FROM series_aliases WHERE series_name = ?", seriesName);
                foreach (var alias in (aliases ?? Array.Empty<string>()).Select(a => a.Trim()).Where(a => a.Length > 0))
                    _db.Execute("INSERT INTO series_aliases (series_name, alias) VALUES (?, ?)", seriesName, alias);
            });
            return true;
        }
        catch (SqliteException e)
        {
            Log.Error($"Error saving series aliases: {e.Message}");
            return false;
        }
    }

    public List<string> LoadSeriesAliases(string seriesName)
    {
        if (string.IsNullOrWhiteSpace(seriesName)) return new();
        try
        {
            return _db.Query("SELECT alias FROM series_aliases WHERE series_name = ? ORDER BY alias", seriesName.Trim())
                      .Select(r => (string)r[0]!).ToList();
        }
        catch (SqliteException e)
        {
            Log.Error($"Error loading series aliases: {e.Message}");
            return new();
        }
    }

    private const string SeriesWithAliases = """
        SELECT sm.series_name, sm.updated_at, GROUP_CONCAT(sa.alias, '|') as aliases
        FROM series_metadata sm
        LEFT JOIN series_aliases sa ON sm.series_name = sa.series_name
        {0}
        GROUP BY sm.series_name, sm.updated_at
        ORDER BY sm.updated_at DESC
        """;

    private static List<SeriesInfo> ToSeriesInfos(List<object?[]> rows) =>
        rows.Select(r => new SeriesInfo((string)r[0]!, (string)r[1]!,
                                        r[2] is string aliases && aliases.Length > 0 ? aliases.Split('|') : Array.Empty<string>()))
            .ToList();

    /// <summary>Every series with its aliases, newest first (what matching works from).</summary>
    public List<SeriesInfo> GetAllSeriesWithAliases()
    {
        try
        {
            return ToSeriesInfos(_db.Query(string.Format(SeriesWithAliases, "")));
        }
        catch (SqliteException e)
        {
            Log.Error($"Error getting all series with aliases: {e.Message}");
            return new();
        }
    }

    /// <summary>Series whose name or any alias contains the text; everything for an empty search.</summary>
    public List<SeriesInfo> SearchSeriesWithAliases(string searchTerm)
    {
        if (string.IsNullOrWhiteSpace(searchTerm)) return GetAllSeriesWithAliases();
        var pattern = $"%{searchTerm.Trim()}%";
        try
        {
            return ToSeriesInfos(_db.Query(string.Format(SeriesWithAliases,
                "WHERE sm.series_name LIKE ? OR sm.series_name IN (SELECT series_name FROM series_aliases WHERE alias LIKE ?)"),
                pattern, pattern));
        }
        catch (SqliteException e)
        {
            Log.Error($"Error searching series with aliases: {e.Message}");
            return new();
        }
    }
}
