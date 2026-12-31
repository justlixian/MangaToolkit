using System.Numerics;
using System.Text.RegularExpressions;

namespace MangaToolkit.CbzMeta;

/// <summary>Pulling volume, chapter and series title out of file and folder names (was cbzmeta/filenames.py).</summary>
public static class Filenames
{
    private static readonly Regex TrailingSeparators = new(@"[\s\-_]+$", RegexOptions.CultureInvariant);
    private static readonly Regex NumberRuns = new(@"(\d+(?:\.\d+)?)", RegexOptions.CultureInvariant);
    private static readonly Regex WholeNumber = new(@"\A\d+(?:\.\d+)?\z", RegexOptions.CultureInvariant);

    private static readonly Regex[] VolumePatterns =
    {
        Constants.VolumePattern, Constants.VolumeStartPattern, Constants.StandaloneVPattern,
        Constants.ReversedVolumePattern, Constants.SeasonPattern,
    };

    private static readonly Regex[] ChapterPatterns = { Constants.ChapterPattern, Constants.IssuePattern, Constants.EpisodePattern };

    public static string? ExtractVolumeFromFilename(string filename) => FirstGroup(VolumePatterns, filename);

    public static string? ExtractChapterFromFilename(string filename) => FirstGroup(ChapterPatterns, filename);

    private static string? FirstGroup(IEnumerable<Regex> patterns, string text)
    {
        foreach (var p in patterns)
        {
            var m = p.Match(text);
            if (m.Success) return m.Groups[1].Value;
        }
        return null;
    }

    /// <summary>The series title in a file name: everything before the volume / chapter / year marker.</summary>
    public static string? AutoExtractTitle(string filename)
    {
        var name = Util.SplitExt(Util.BaseName(filename)).Root;

        foreach (var pattern in Constants.TitleCleanupPatterns)
        {
            var m = pattern.Match(name);
            if (m.Success)
                return TrailingSeparators.Replace(m.Groups[1].Value.Trim(), "");
        }

        var cleaned = Constants.BracketRemovalPattern.Replace(name, "");
        cleaned = Constants.ScanlatorRemovalPattern.Replace(cleaned, "").Trim();
        return cleaned.Length > 0 ? cleaned : null;
    }

    /// <summary>One piece of a natural sort key: a number sorts before text.</summary>
    private readonly record struct Token(bool IsText, BigInteger Whole, double Real, bool IsReal, string Text);

    /// <summary>Sort key that orders paths naturally (2 before 10, 1.5 before 2) with folders grouped together.</summary>
    public sealed class NaturalSortKey : IComparable<NaturalSortKey>
    {
        private readonly List<Token> _tokens = new();

        internal NaturalSortKey(string path)
        {
            foreach (var part in NumberRuns.Split(path.Replace('\\', '/').ToLowerInvariant()))
            {
                if (part.Length == 0) continue;
                if (WholeNumber.IsMatch(part))
                {
                    var ascii = Util.ToAsciiDigits(part);
                    _tokens.Add(part.Contains('.')
                        ? new Token(false, default, double.Parse(ascii, System.Globalization.CultureInfo.InvariantCulture), true, "")
                        : new Token(false, BigInteger.Parse(ascii), 0, false, ""));
                }
                else
                {
                    _tokens.Add(new Token(true, default, 0, false, part));
                }
            }
        }

        public int CompareTo(NaturalSortKey? other)
        {
            if (other is null) return 1;
            for (var i = 0; i < Math.Min(_tokens.Count, other._tokens.Count); i++)
            {
                var a = _tokens[i];
                var b = other._tokens[i];
                if (a.IsText != b.IsText) return a.IsText ? 1 : -1;      // numbers (0, n) before text (1, s)
                int c;
                if (a.IsText) c = string.CompareOrdinal(a.Text, b.Text);
                else if (!a.IsReal && !b.IsReal) c = a.Whole.CompareTo(b.Whole);
                else c = (a.IsReal ? a.Real : (double)a.Whole).CompareTo(b.IsReal ? b.Real : (double)b.Whole);
                if (c != 0) return Math.Sign(c);
            }
            return _tokens.Count.CompareTo(other._tokens.Count);
        }
    }

    public static NaturalSortKey NaturalSortKeyOf(string path) => new(path);

    /// <summary>Series title for a file: from its parent folder name, or from the file name itself.</summary>
    public static string? TitleFromPath(string filePath, bool useFolder)
    {
        if (!useFolder) return AutoExtractTitle(Util.BaseName(filePath));

        var parent = Util.BaseName(Util.DirName(filePath));
        var target = parent.Length > 0 ? parent : Util.BaseName(filePath);
        var cleaned = Constants.BracketRemovalPattern.Replace(target, "");
        cleaned = Constants.ScanlatorRemovalPattern.Replace(cleaned, "");
        return cleaned.Trim().Length > 0 ? cleaned.Trim() : target;
    }

    /// <summary>Title field guess: the file name up to and including the volume marker.</summary>
    public static string TitleFromFilenameFallback(string filePath)
    {
        var name = Util.SplitExt(Util.BaseName(filePath)).Root;
        var m = Constants.TitleFallbackPattern.Match(name);
        return (m.Success ? name[..(m.Index + m.Length)] : name).Trim();
    }
}
