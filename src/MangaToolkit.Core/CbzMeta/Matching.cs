using System.Text.RegularExpressions;

namespace MangaToolkit.CbzMeta;

/// <summary>One title a series can be found by: as written, and normalized for comparison.</summary>
public sealed record Variant(string Raw, string Normalized);

/// <summary>A series name with every title it can be matched by.</summary>
public sealed record SeriesVariants(string SeriesName, IReadOnlyList<Variant> Variants);

/// <summary>Match a file's title against the saved series (names, aliases, localized titles). Was cbzmeta/matching.py.</summary>
public static class Matching
{
    /// <summary>Minimum similarity for the last-resort fuzzy match.</summary>
    public const double FuzzyThreshold = 0.8;

    private static readonly Regex Spaces = new(@"\s+", RegexOptions.CultureInvariant);

    /// <summary>Clean a title, keeping ordinal numbers like '7th Time Loop'.</summary>
    public static string CleanTitleForMatching(string title)
    {
        var cleaned = Constants.BracketContentPattern.Replace(title, "");
        cleaned = Constants.ParenContentPattern.Replace(cleaned, "");
        cleaned = Constants.VolumePattern.Replace(cleaned, "");
        cleaned = Constants.ChapterPattern.Replace(cleaned, "");
        cleaned = Constants.IssuePattern.Replace(cleaned, "");
        return Constants.WhitespacePattern.Replace(cleaned, " ").Trim();
    }

    public static string NormalizeForComparison(string title)
    {
        var normalized = Constants.SpecialCharsRemoval.Replace(title.ToLowerInvariant(), "");
        return string.Join(' ', Spaces.Split(normalized.Trim()).Where(w => w.Length > 0));
    }

    private static IEnumerable<string> SplitList(string? text, char separator) =>
        (text ?? "").Split(separator).Select(t => t.Trim()).Where(t => t.Length > 0);

    /// <summary>Every series with all its titles pre-normalized, so matching a whole folder does no database work per file.</summary>
    public static List<SeriesVariants> BuildVariants(SeriesDatabase db, IEnumerable<SeriesInfo> allSeries)
    {
        var result = new List<SeriesVariants>();
        foreach (var item in allSeries)
        {
            var meta = db.LoadSeriesMetadata(item.Name) ?? new Metadata { ["Series"] = item.Name };

            var titles = new List<string> { item.Name };
            titles.AddRange(item.Aliases);
            titles.AddRange(SplitList(meta.Get("LocalizedSeries"), ','));
            foreach (var field in new[] { "Native", "Romaji", "Secondary" })
            {
                var alt = meta.Get(field).Trim();
                if (alt.Length > 0) titles.Add(alt);
            }

            var variants = titles.Distinct(StringComparer.Ordinal).Where(t => t.Length > 0)
                                 .Select(t => new Variant(t, NormalizeForComparison(CleanTitleForMatching(t)))).ToList();
            result.Add(new SeriesVariants(item.Name, variants));
        }
        return result;
    }

    /// <summary>The series name that best matches the title: exact, then substring either way, then fuzzy.</summary>
    public static string? FindBestMatch(string? extractedTitle, IReadOnlyList<SeriesVariants> variants)
    {
        if (string.IsNullOrEmpty(extractedTitle) || variants.Count == 0) return null;
        var wanted = NormalizeForComparison(CleanTitleForMatching(extractedTitle));

        foreach (var series in variants)                                         // 1. exact
            foreach (var v in series.Variants)
                if (v.Normalized == wanted) return series.SeriesName;

        var candidates = new List<(string Name, int Distance, string Kind)>();   // 2. substring (both ways)
        foreach (var series in variants)
        {
            foreach (var v in series.Variants)
            {
                var norm = v.Normalized;
                if (norm.Contains(wanted, StringComparison.Ordinal))
                    candidates.Add((series.SeriesName, norm.Length - wanted.Length, "contains"));
                else if (wanted.Contains(norm, StringComparison.Ordinal))
                    candidates.Add((series.SeriesName, wanted.Length - norm.Length, "contained"));
            }
        }
        if (candidates.Count > 0)
            return candidates.OrderBy(c => c.Distance).ThenBy(c => c.Kind, StringComparer.Ordinal).First().Name;

        string? best = null;                                                     // 3. fuzzy
        var bestRatio = 0.0;
        foreach (var series in variants)
        {
            foreach (var v in series.Variants)
            {
                var ratio = SequenceMatcher.Ratio(wanted, v.Normalized);
                if (ratio > bestRatio && ratio >= FuzzyThreshold)
                {
                    bestRatio = ratio;
                    best = series.SeriesName;
                }
            }
        }
        return best;
    }
}
