using System.Numerics;
using System.Text.RegularExpressions;

namespace MangaToolkit;

/// <summary>Small helpers shared by several tabs (was util.py).</summary>
public static partial class Util
{
    [GeneratedRegex(@"(\d+)")]
    private static partial Regex DigitRuns();

    /// <summary>Sorts so that "Chapter 2" comes before "Chapter 10". Text is compared case-insensitively,
    /// digit runs by value (any length). Equal keys compare as 0, so a stable sort keeps their order.</summary>
    public static IComparer<string> NaturalComparer { get; } = Comparer<string>.Create(NaturalCompare);

    public static int NaturalCompare(string? a, string? b)
    {
        if (ReferenceEquals(a, b)) return 0;
        if (a is null) return -1;
        if (b is null) return 1;

        // Regex.Split with a capture group yields: text, digits, text, digits, ..., text.
        var x = DigitRuns().Split(a);
        var y = DigitRuns().Split(b);
        for (var i = 0; i < Math.Min(x.Length, y.Length); i++)
        {
            var c = i % 2 == 1
                ? BigInteger.Compare(ParseDecimal(x[i]), ParseDecimal(y[i]))
                : string.CompareOrdinal(x[i].ToLowerInvariant(), y[i].ToLowerInvariant());
            if (c != 0) return Math.Sign(c);
        }
        return x.Length.CompareTo(y.Length);
    }

    /// <summary>Digits of any script rewritten as ASCII digits ("１２.５" becomes "12.5"); other characters stay.</summary>
    public static string ToAsciiDigits(string text)
    {
        var chars = text.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            var d = System.Globalization.CharUnicodeInfo.GetDecimalDigitValue(chars[i]);
            if (d >= 0) chars[i] = (char)('0' + d);
        }
        return new string(chars);
    }

    /// <summary>Value of a run of decimal digits of any script (fullwidth "１２" is 12), like Python's int().</summary>
    public static BigInteger ParseDecimal(string digits) => BigInteger.Parse(ToAsciiDigits(digits));

    /// <summary>Python's str.title(): the first cased letter of each run of letters is upper-cased, the rest lower-cased.</summary>
    public static string PyTitle(string text)
    {
        var sb = new System.Text.StringBuilder(text.Length);
        var prevCased = false;
        foreach (var c in text)
        {
            var cased = char.IsUpper(c) || char.IsLower(c);
            sb.Append(cased ? (prevCased ? char.ToLowerInvariant(c) : char.ToUpperInvariant(c)) : c);
            prevCased = cased;
        }
        return sb.ToString();
    }

    private static (string Drive, string Tail) SplitDrive(string path) =>
        path.Length >= 2 && path[1] == ':' ? (path[..2], path[2..]) : ("", path);

    /// <summary>ntpath.basename: the part after the last / or \ (empty for a trailing slash). Same on every OS.</summary>
    public static string BaseName(string path)
    {
        var rest = SplitDrive(path).Tail;
        var i = Math.Max(rest.LastIndexOf('/'), rest.LastIndexOf('\\'));
        return rest[(i + 1)..];
    }

    /// <summary>ntpath.dirname: everything before the last / or \ ("" if there is none). Same on every OS.</summary>
    public static string DirName(string path)
    {
        var (drive, rest) = SplitDrive(path);
        var i = Math.Max(rest.LastIndexOf('/'), rest.LastIndexOf('\\'));
        var head = rest[..(i + 1)];
        var trimmed = head.TrimEnd('/', '\\');
        return drive + (trimmed.Length > 0 ? trimmed : head);
    }

    /// <summary>os.path.splitext: the extension is the last ".xyz" of the final name; a leading dot is not one.</summary>
    public static (string Root, string Ext) SplitExt(string path)
    {
        var sep = Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\'));
        var dot = path.LastIndexOf('.');
        if (dot > sep)
        {
            for (var i = sep + 1; i < dot; i++)
                if (path[i] != '.') return (path[..dot], path[dot..]);
        }
        return (path, "");
    }

    /// <summary>Python truthiness of a JSON value: false for null, "", 0, false, [] and {}. Works for values that were
    /// parsed from a file as well as values created in code.</summary>
    public static bool IsTruthy(System.Text.Json.Nodes.JsonNode? node) => node?.GetValueKind() switch
    {
        null or System.Text.Json.JsonValueKind.Null or System.Text.Json.JsonValueKind.False => false,
        System.Text.Json.JsonValueKind.True => true,
        System.Text.Json.JsonValueKind.String => node.GetValue<string>().Length > 0,
        System.Text.Json.JsonValueKind.Number => double.Parse(node.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture) != 0,
        System.Text.Json.JsonValueKind.Array => node.AsArray().Count > 0,
        System.Text.Json.JsonValueKind.Object => node.AsObject().Count > 0,
        _ => true,
    };

    /// <summary>Open a file or folder with Windows' default program. Failures are ignored.</summary>
    public static void OpenPath(string path) => TryOpenPath(path);

    /// <summary>Like <see cref="OpenPath"/>, but says whether something was started.</summary>
    public static bool TryOpenPath(string path)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
            return true;
        }
        catch (Exception)
        {
            return false;                       // no associated program, path vanished, ...
        }
    }
}
