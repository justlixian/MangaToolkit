using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.Json.Nodes;
using MangaToolkit.Ui;

namespace MangaToolkit.Tabs;

/// <summary>The Covers screen's saved options.</summary>
public sealed class CoversSettings
{
    /// <summary>"ja" | "all" | "custom".</summary>
    public string Lang { get; set; } = "ja";
    public string LangCustom { get; set; } = "ja, en";

    public static CoversSettings FromConfig(JsonObject cfg)
    {
        var lang = cfg["lang"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "ja";
        return new CoversSettings
        {
            Lang = lang is "all" or "custom" ? lang : "ja",
            LangCustom = cfg["lang_custom"] is JsonValue c ? c.TryGetValue<string>(out var text) ? text : c.ToJsonString() : "ja, en",
        };
    }

    public JsonObject ToJson() => new() { ["lang"] = Lang, ["lang_custom"] = LangCustom };

    /// <summary>The language codes to download for the chosen mode: null means every language. When the custom text
    /// has a bad or no code, <paramref name="error"/> says what to tell the user.</summary>
    public static IReadOnlyList<string>? ResolveLocales(string lang, string customText, out string? error)
    {
        error = null;
        if (lang == "all") return null;
        if (lang != "custom") return new[] { "ja" };

        var (codes, bad) = MangaDex.ParseLocales(customText);
        if (bad.Count > 0 || codes.Count == 0)
        {
            error = bad.Count > 0 ? $"Not a language code: {string.Join(", ", bad)}"
                                  : "Type at least one code, or press Supported languages.";
            return null;
        }
        return codes;
    }
}

/// <summary>One folder in the Covers preview list. Raises change notifications so a bound list stays current.</summary>
public sealed class CoverRow : INotifyPropertyChanged
{
    public static readonly IReadOnlyDictionary<string, int> Order = new Dictionary<string, int>
    {
        [MatchStatus.Uncertain] = 0, [MatchStatus.NotFound] = 1, ["unmatched"] = 2, [MatchStatus.Matched] = 3, [MatchStatus.Saved] = 4,
    };

    public static readonly IReadOnlyDictionary<string, string> Labels = new Dictionary<string, string>
    {
        [MatchStatus.Matched] = "Matched", [MatchStatus.Saved] = "Matched (saved)", [MatchStatus.Uncertain] = "Uncertain",
        [MatchStatus.NotFound] = "Not found", ["unmatched"] = "Not matched",
    };

    private bool _checked;

    public CoverRow(string name, string status, string? id, string title, IReadOnlyList<Candidate> candidates, string note)
    {
        Name = name;
        Status = status;
        Id = id;
        Title = title;
        Candidates = candidates;
        Note = note;
        _checked = status is MatchStatus.Matched or MatchStatus.Saved;
    }

    public string Name { get; }
    public string Status { get; internal set; }
    public string? Id { get; internal set; }
    public string Title { get; internal set; }
    public IReadOnlyList<Candidate> Candidates { get; }
    public string Note { get; internal set; }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>The "Use" tick. Only a row with a MangaDex id can be ticked.</summary>
    public bool Checked
    {
        get => _checked;
        set
        {
            if (_checked == value) return;
            _checked = value;
            Raise(nameof(Checked));
        }
    }

    public bool HasId => !string.IsNullOrEmpty(Id);

    public string StatusLabel => Labels[Status];

    /// <summary>The "MangaDex match" column: the matched title, or what is known about the candidates.</summary>
    public string MatchText
    {
        get
        {
            if (Title.Length > 0) return Title;
            if (Candidates.Count > 0 && Status is MatchStatus.Uncertain or MatchStatus.NotFound)
                return (Note.Length > 0 ? Note + "  -  " : "") + $"{Candidates.Count} candidate(s), right-click to fix";
            return Note;
        }
    }

    /// <summary>Row background: a light wash of amber (uncertain) or red (not found), none for good rows. "#rrggbb" or null.</summary>
    public string? TintHex
    {
        get
        {
            var tint = Status switch
            {
                MatchStatus.Uncertain => "WARN",
                MatchStatus.NotFound or "unmatched" => "ERROR",
                _ => null,
            };
            return tint is null ? null : Theme.Blend(Theme.Colors["SURFACE"], Theme.Colors[tint], .16);
        }
    }

    /// <summary>Tell the list that everything about this row may have changed (after an edit or a theme switch).</summary>
    public void Refresh() => Raise(null);

    private void Raise(string? name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>A downloaded-covers line of the Results list.</summary>
public sealed record CoverResultRow(string Folder, int Downloaded, int Skipped, int Failed)
{
    /// <summary>Row background for a folder with failures, or null.</summary>
    public string? TintHex => Failed > 0 ? Theme.Blend(Theme.Colors["SURFACE"], Theme.Colors["ERROR"], .14) : null;
}

/// <summary>
/// The Covers screen's data: the folder rows, the saved matches (matches.json) and the folders that still need a decision
/// (unresolved.json). All the rules of the original page live here; the page only shows them.
/// </summary>
public sealed class CoversModel
{
    private readonly Dictionary<string, CoverRow> _byName = new();

    public CoversModel()
    {
        Matches = LoadMap(Settings.MatchesFile, o => o["id"] is JsonValue i && i.TryGetValue<string>(out var id)
            ? new SavedMatch(id, o["title"] is JsonValue t && t.TryGetValue<string>(out var title) ? title : "") : null);
        Unresolved = LoadMap(Settings.UnresolvedFile, o => new CachedResult(
            o["status"] is JsonValue s && s.TryGetValue<string>(out var status) ? status : MatchStatus.NotFound,
            (o["cands"] as JsonArray)?.OfType<JsonArray>().Where(c => c.Count >= 2)
                .Select(c => new Candidate(c[0]?.ToString() ?? "", c[1]?.ToString() ?? "")).ToList() ?? new List<Candidate>(),
            o["note"] is JsonValue n && n.TryGetValue<string>(out var note) ? note : ""));
    }

    public ObservableCollection<CoverRow> Rows { get; } = new();
    public Dictionary<string, SavedMatch> Matches { get; }
    public Dictionary<string, CachedResult> Unresolved { get; }

    private static Dictionary<string, T> LoadMap<T>(string path, Func<JsonObject, T?> read) where T : class
    {
        var map = new Dictionary<string, T>();
        if (Settings.LoadJson(path) is not JsonObject obj) return map;
        foreach (var (name, node) in obj)
            if (node is JsonObject o && read(o) is { } value) map[name] = value;
        return map;
    }

    private void SaveMatches() => Settings.SaveJson(Settings.MatchesFile, new JsonObject(
        Matches.Select(m => KeyValuePair.Create<string, JsonNode?>(m.Key, new JsonObject { ["id"] = m.Value.Id, ["title"] = m.Value.Title }))));

    private void SaveUnresolved() => Settings.SaveJson(Settings.UnresolvedFile, new JsonObject(
        Unresolved.Select(u => KeyValuePair.Create<string, JsonNode?>(u.Key, new JsonObject
        {
            ["status"] = u.Value.Status,
            ["cands"] = new JsonArray(u.Value.Candidates.Select(c => (JsonNode)new JsonArray(c.Id, c.Title)).ToArray()),
            ["note"] = u.Value.Note,
        }))));

    public CoverRow? Find(string name) => _byName.GetValueOrDefault(name);

    public void Clear()
    {
        Rows.Clear();
        _byName.Clear();
    }

    /// <summary>Take in one row from the scan worker, remembering good matches and undecided folders.</summary>
    public CoverRow AddScanRow(ScanRow msg)
    {
        var row = new CoverRow(msg.Name, msg.Status, msg.Id, msg.Title, msg.Candidates, msg.Note);
        _byName[msg.Name] = row;
        Rows.Add(row);

        if (msg.Status == MatchStatus.Matched)
        {
            Matches[msg.Name] = new SavedMatch(msg.Id!, msg.Title);
            Unresolved.Remove(msg.Name);
        }
        else if (msg.Status is MatchStatus.Uncertain or MatchStatus.NotFound && !msg.Note.StartsWith("search failed", StringComparison.Ordinal))
        {
            Unresolved[msg.Name] = new CachedResult(msg.Status, msg.Candidates.ToList(), msg.Note);
        }
        return row;
    }

    /// <summary>The scan has finished: save what was learned and put the rows needing attention first.</summary>
    public void CompleteScan()
    {
        SaveMatches();
        SaveUnresolved();
        var sorted = Rows.OrderBy(r => CoverRow.Order[r.Status]).ThenBy(r => r.Name.ToLowerInvariant(), StringComparer.Ordinal).ToList();
        Rows.Clear();
        foreach (var row in sorted) Rows.Add(row);
    }

    /// <summary>The user picked a candidate or pasted a link: that folder is matched and remembered.</summary>
    public void SetMatch(string name, string id, string title)
    {
        var row = _byName[name];
        (row.Id, row.Title, row.Status, row.Note) = (id, title, MatchStatus.Saved, "");
        row.Checked = true;
        Matches[name] = new SavedMatch(id, title);
        SaveMatches();
        if (Unresolved.Remove(name)) SaveUnresolved();
        row.Refresh();
    }

    /// <summary>Drop the saved match of a folder.</summary>
    public void Forget(string name)
    {
        if (Matches.Remove(name)) SaveMatches();
        var row = _byName[name];
        (row.Id, row.Title, row.Status, row.Note) = (null, "", "unmatched", "saved match cleared (scan again, or right-click > Fix match)");
        row.Checked = false;
        row.Refresh();
    }

    public void Toggle(string name)
    {
        var row = _byName[name];
        if (!row.HasId) return;
        row.Checked = !row.Checked;
        row.Refresh();
    }

    /// <summary>Tick every folder that has a match, or untick all.</summary>
    public void SetAll(bool value)
    {
        foreach (var row in Rows)
        {
            row.Checked = value && row.HasId;
            row.Refresh();
        }
    }

    public int TickedCount => Rows.Count(r => r.Checked && r.HasId);

    public bool CanDownload => TickedCount > 0;

    /// <summary>"3 matched  ·  1 uncertain  ·  2 not found  ·  3 ticked".</summary>
    public string Summary()
    {
        var matched = Rows.Count(r => r.Status is MatchStatus.Matched or MatchStatus.Saved);
        var uncertain = Rows.Count(r => r.Status == MatchStatus.Uncertain);
        var notFound = Rows.Count(r => r.Status is MatchStatus.NotFound or "unmatched");
        return $"{matched} matched  \u00b7  {uncertain} uncertain  \u00b7  {notFound} not found  \u00b7  {TickedCount} ticked";
    }

    /// <summary>The download list: (folder name, folder path, MangaDex id) for each ticked row.</summary>
    public List<(string Name, string Path, string MangaId)> Jobs(string root) =>
        Rows.Where(r => r.Checked && r.HasId).Select(r => (r.Name, System.IO.Path.Combine(root, r.Name), r.Id!)).ToList();

    public IReadOnlyList<string> TickedMangaIds() => Rows.Where(r => r.Checked && r.HasId).Select(r => r.Id!).ToList();

    /// <summary>Re-colour every row (after a theme switch).</summary>
    public void RefreshAll()
    {
        foreach (var row in Rows) row.Refresh();
    }
}

/// <summary>A language in the "Cover languages" dialog.</summary>
public sealed class LanguageRow : INotifyPropertyChanged
{
    private bool _checked;
    private string _available = "";

    public LanguageRow(string code, string language, bool isChecked)
    {
        Code = code;
        Language = language;
        _checked = isChecked;
    }

    public string Code { get; }
    public string Language { get; }

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool Checked
    {
        get => _checked;
        set
        {
            _checked = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Checked)));
        }
    }

    /// <summary>"12 cover(s) in 3 manga", "none", or empty before availability was checked.</summary>
    public string Available
    {
        get => _available;
        set
        {
            _available = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Available)));
        }
    }
}

public static class LanguageChoices
{
    /// <summary>Every language MangaDex knows, then any custom code that was selected, ticked if selected.</summary>
    public static List<LanguageRow> Build(IReadOnlyCollection<string> selected)
    {
        var rows = MangaDex.Languages.Select(kv => new LanguageRow(kv.Key, kv.Value, selected.Contains(kv.Key))).ToList();
        rows.AddRange(selected.Where(c => !MangaDex.Languages.ContainsKey(c)).Select(c => new LanguageRow(c, c, true)));
        return rows;
    }

    /// <summary>Fill in the availability column: unknown codes found on MangaDex are added, and the languages with the most
    /// manga (then covers) go to the top. Returns the rows in their new order and how many languages are available.</summary>
    public static (List<LanguageRow> Rows, int Found) ApplyCounts(List<LanguageRow> rows, IReadOnlyDictionary<string, (int Covers, int Manga)> counts)
    {
        var known = rows.Select(r => r.Code).ToHashSet();
        var all = new List<LanguageRow>(rows);
        foreach (var code in counts.Keys)
            if (!known.Contains(code) && code != "unknown") all.Add(new LanguageRow(code, code, false));

        (int Covers, int Manga) Of(LanguageRow r) => counts.GetValueOrDefault(r.Code);
        var sorted = all.OrderBy(r => -Of(r).Manga).ThenBy(r => -Of(r).Covers).ToList();           // stable
        foreach (var r in sorted)
        {
            var (n, m) = Of(r);
            r.Available = n > 0 ? $"{n} cover(s) in {m} manga" : "none";
        }
        return (sorted, counts.Keys.Count(c => c != "unknown"));
    }

    public static List<string> Selected(IEnumerable<LanguageRow> rows) => rows.Where(r => r.Checked).Select(r => r.Code).ToList();
}
