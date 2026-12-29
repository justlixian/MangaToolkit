namespace MangaToolkit.CbzMeta;

/// <summary>
/// The ComicInfo-style fields of one file or series ("Series", "Volume", ...) plus a few helper keys
/// (type, content_rating, entry_id, _final_volume, _total_chapters). Every value is a string; a missing
/// key reads as "" through <see cref="Get"/>, like Python's dict.get(...) or "".
/// </summary>
public sealed class Metadata : Dictionary<string, string>
{
    public Metadata() { }

    public Metadata(IEnumerable<KeyValuePair<string, string>> other) : base(other) { }

    /// <summary>The value, or "" when the key is missing.</summary>
    public string Get(string key) => TryGetValue(key, out var v) ? v : "";

    /// <summary>Copy every pair of <paramref name="other"/> over this one (dict.update).</summary>
    public void Update(IEnumerable<KeyValuePair<string, string>> other)
    {
        foreach (var (k, v) in other) this[k] = v;
    }
}
