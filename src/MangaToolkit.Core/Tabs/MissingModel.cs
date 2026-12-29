using System.Text.Json.Nodes;

namespace MangaToolkit.Tabs;

/// <summary>The Find Missing screen's saved options.</summary>
public sealed class MissingSettings
{
    public bool Lowest { get; set; }
    public bool Lenient { get; set; }

    public static MissingSettings FromConfig(JsonObject cfg)
    {
        bool Flag(string key) => cfg[key] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
        return new MissingSettings { Lowest = Flag("check_lowest"), Lenient = Flag("check_lenient") };
    }

    public JsonObject ToJson() => new() { ["check_lowest"] = Lowest, ["check_lenient"] = Lenient };
}

/// <summary>Texts and choices of the Find Missing screen.</summary>
public static class MissingText
{
    public static string MissingTitle(int count) => $"Missing  {count}";
    public static string ProblemsTitle(int count) => $"Problems  {count}";

    /// <summary>"Folder\Series: 3-4, 8" per series, for the clipboard.</summary>
    public static IReadOnlyList<string> CopyLines(IEnumerable<MissingRow> rows) =>
        rows.Select(r => $"{(r.Parent.Length > 0 ? Path.Combine(r.Parent, r.Series) : r.Series)}: {r.MissingText}").ToList();

    public static string Summary(ScanResult result)
    {
        var totalMissing = result.Missing.Sum(m => m.Count);
        return $"Scanned {result.Series} series folder(s): {result.Missing.Count} with missing chapters " +
               $"({totalMissing} missing in total), {result.Problems.Count} problem(s).";
    }

    /// <summary>Which tab to show after a scan: Missing, unless there is nothing missing but there are problems.</summary>
    public static int TabToShow(ScanResult result) => result.Missing.Count > 0 || result.Problems.Count == 0 ? 0 : 1;
}
