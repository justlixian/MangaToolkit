using System.Text.Json.Nodes;

namespace MangaToolkit.Tabs;

/// <summary>What one rename/merge run was started with: (folder, merge, keep, max part, naming word, fix titles).</summary>
public sealed record RenameParams(string Folder, bool Merge, bool Keep, int MaxPart, string Word, bool FixTitle);

/// <summary>The Rename &amp; Merge screen's saved options (the part of config.json it owns).</summary>
public sealed class RenameSettings
{
    public bool Dry { get; set; }
    public bool AutoCheck { get; set; }
    public bool Merge { get; set; } = true;
    public bool Keep { get; set; }
    public int MaxPart { get; set; } = ChapterLib.DefaultMaxPart;
    public string LabelWord { get; set; } = ChapterLib.DefaultWord;
    public bool FixTitle { get; set; }

    /// <summary>Anything of the wrong type falls back to its default, like the original.</summary>
    public static RenameSettings FromConfig(JsonObject cfg)
    {
        bool Flag(string key, bool def) =>
            cfg[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : def;

        var maxPart = cfg["max_part"] is JsonValue m && m.TryGetValue<int>(out var n) ? n : ChapterLib.DefaultMaxPart;
        var word = cfg["label_word"] is JsonValue w && w.TryGetValue<string>(out var s) ? s : ChapterLib.DefaultWord;
        return new RenameSettings
        {
            Dry = Flag("dry", false),
            AutoCheck = Flag("auto_check", false),
            Merge = Flag("merge", true),
            Keep = Flag("keep", false),
            MaxPart = ClampPart(maxPart),
            LabelWord = ChapterLib.CleanWord(word),
            FixTitle = Flag("fix_title", false),
        };
    }

    public static int ClampPart(int maxPart) => Math.Min(Math.Max(maxPart, 2), ChapterLib.MaxPartLimit);

    public JsonObject ToJson() => new()
    {
        ["dry"] = Dry, ["merge"] = Merge, ["keep"] = Keep, ["max_part"] = MaxPart,
        ["auto_check"] = AutoCheck, ["label_word"] = LabelWord, ["fix_title"] = FixTitle,
    };
}

/// <summary>One line to add to a result list.</summary>
public readonly record struct LogLine(string Kind, string Text, string Tag);

/// <summary>
/// Sorts the messages of a rename/merge run into the OK / Problems / Skipped lists: each list gets the folder as a
/// heading once, then its entries (first line, then indented detail lines). Pure bookkeeping, so it can be tested.
/// </summary>
public sealed class RenameResults
{
    public static readonly IReadOnlyList<(string Kind, string Title)> Tabs = new[]
    {
        (ReportKindName(ReportKind.Ok), "OK"), (ReportKindName(ReportKind.Problem), "Problems"), (ReportKindName(ReportKind.Skipped), "Skipped"),
    };

    private readonly Dictionary<string, int> _counts = new();
    private readonly Dictionary<string, string?> _headerShown = new();

    public RenameResults() => Reset();

    public string? CurrentFolder { get; private set; }
    public int Done { get; private set; }
    public int Total { get; private set; }

    public static string ReportKindName(ReportKind kind) => kind.ToString().ToLowerInvariant();

    public int Count(string kind) => _counts[kind];

    public void Reset()
    {
        foreach (var (kind, _) in Tabs)
        {
            _counts[kind] = 0;
            _headerShown[kind] = null;
        }
        CurrentFolder = null;
        Done = Total = 0;
    }

    /// <summary>Tab caption: "Problems  3".</summary>
    public string TabTitle(string kind) => $"{Tabs.First(t => t.Kind == kind).Title}  {_counts[kind]}";

    /// <summary>Take in one message; returns the lines to append to the lists (none for folder and progress messages).</summary>
    public IReadOnlyList<LogLine> Apply(ReportMessage message)
    {
        switch (message.Kind)
        {
            case ReportKind.Folder:
                CurrentFolder = message.Lines[0];
                return Array.Empty<LogLine>();
            case ReportKind.Progress:
                (Done, Total) = (message.Done, message.Total);
                return Array.Empty<LogLine>();
        }

        var kind = ReportKindName(message.Kind);
        var lines = new List<LogLine>();
        if (_headerShown[kind] != CurrentFolder)
        {
            lines.Add(new LogLine(kind, $"[{CurrentFolder}]", "head"));
            _headerShown[kind] = CurrentFolder;
        }
        lines.Add(new LogLine(kind, $"  {message.Lines[0]}", kind));
        foreach (var extra in message.Lines.Skip(1))
            lines.Add(new LogLine(kind, $"      {extra}", "detail"));
        _counts[kind]++;
        return lines;
    }

    /// <summary>"3 / 10 files", or nothing before the total is known.</summary>
    public string ProgressText() => Total > 0 ? $"{Done} / {Total} files" : "";

    /// <summary>The tab to show when a run ends: Problems if there are any, else OK.</summary>
    public int TabToShow() => _counts["problem"] > 0 ? 1 : 0;
}

public static class RenameText
{
    /// <summary>The status line after a run. <paramref name="stats"/> may be null if the run failed unexpectedly.</summary>
    public static string Summary(RunStats? stats, bool dryRun, RenameParams run, int total)
    {
        if (total == 0) return "No .cbz files found in that folder.";
        var s = stats ?? new RunStats();
        var prefix = s.Cancelled ? "Cancelled: " : dryRun ? "Preview: " : "Finished: ";
        var merged = run.Merge ? $"{s.MergedGroups} merged ({s.MergedFiles} files), " : "";
        var titles = run.FixTitle ? $"{s.Titles} titles fixed, " : "";
        return $"{prefix}{merged}{s.Renamed} renamed, {titles}{s.Skipped} skipped, {s.Problems} problems.";
    }

    /// <summary>A finished preview that would change something can be applied as it is.</summary>
    public static bool CanApplyPreview(RunStats? stats, bool dryRun) =>
        dryRun && stats is { Cancelled: false } && (stats.Renamed > 0 || stats.MergedGroups > 0 || stats.Titles > 0);
}
