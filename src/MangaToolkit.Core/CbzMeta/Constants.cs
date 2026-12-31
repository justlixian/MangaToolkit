using System.Text.RegularExpressions;

namespace MangaToolkit.CbzMeta;

/// <summary>
/// Tunable settings, field lists and compiled patterns for the Metadata screen (was cbzmeta/constants.py).
/// Generated from the Python module so the lists and patterns are identical; the one pattern that
/// differs (<see cref="SpecialCharsRemoval"/>) is explained where it is defined.
/// </summary>
public static class Constants
{
    private const RegexOptions Opts = RegexOptions.CultureInvariant;

    // ---- user configurable settings

    /// <summary>Maximum number of threads for bulk metadata insertion; null lets the app pick from the CPU count.</summary>
    public static int? MaxWorkerThreads { get; set; } = null;

    /// <summary>If true, a copy of each CBZ is saved as '&lt;name&gt;.cbz.bak' before metadata is written.</summary>
    public const bool BackupBeforeWrite = false;

    public static readonly IReadOnlyList<string> WebLinkBlacklist = new[]
    {
        "amazon.co.jp",
        "ja.wikipedia.org",
        "pocket.shonenmagazine.com",
        "noeve-grafx.com",
        "s.accessbooks.jp",
        "animate-onlineshop.jp",
        "bookpass.auone.jp",
        "product.kyobobook.co.kr",
        "ebookjapan.yahoo.co.jp",
        "booksmart.jp",
        "comipo.app",
        "galapagosstore.com",
        "dbook.docomo.ne.jp",
        "comic.k-manga.jp",
        "mechacomic.jp",
        "books.rakuten.co.jp",
        "honto.jp",
        "renta.papy.co.jp",
        "mangazenkan.com",
        "nadeshiko-shoten.jp",
        "yamadashoten.com",
        "tower.jp",
        "video.unext.jp",
        "mechacomi.jp",
        "maruzenjunkudo.co.jp",
        "kinokuniya.co.jp",
        "comic.iowl.jp",
        "honyaclub.com",
        "sp.handycomic.jp",
        "galcomi.jp",
        "animatebookstore.com",
        "ebookstore.sony.jp",
        "rakurakucomic.com",
        "happycomic.jp",
        "paburi.com",
        "sokuyomi.jp",
        "coicomi.com",
        "j-pop.it",
        "comic-days.com",
        "x.com",
    };

    // Allowed 'type' and 'language' values for Mangabaka's Weblinks API
    public static readonly IReadOnlySet<string> AllowedWeblinkTypes = new HashSet<string> { "info", "publisher", "retailer", "webplatform" };
    public static readonly IReadOnlySet<string> AllowedWeblinkLanguages = new HashSet<string> { "en", "fr", "ja", "ko", "zh" };

    /// <summary>Allowed languages for the LocalizedSeries field.</summary>
    public static readonly IReadOnlySet<string> AllowedLocalizedLanguages = new HashSet<string> { "en", "fr", "ja", "ja-Latn", "ko", "ko-Latn", "mr", "zh", "zh-Latn" };

    /// <summary>One rule for picking the main Series title; tried top to bottom.</summary>
    public sealed record TitleRule(string Lang, string? Trait, bool IsPrimary);

    /// <summary>Title extraction priority for the main 'Series' name (Mangabaka API v2 format).</summary>
    public static readonly IReadOnlyList<TitleRule> SeriesTitlePriority = new TitleRule[]
    {
        new("en", "official", true),
        new("en", "alternative", true),
        new("en", null, true),
        new("ja-Latn", null, true),
        new("ko-Latn", null, true),
        new("zh-Latn", null, true),
    };

    /// <summary>Publisher language preference for the main Publisher field.</summary>
    public static readonly IReadOnlySet<string> PreferredPublisherTypes = new HashSet<string> { "en", "english" };

    /// <summary>Age rating mapping from Mangabaka content_rating.</summary>
    public static readonly IReadOnlyDictionary<string, string> AgeRatingMapping = new Dictionary<string, string>
    {
        ["safe"] = "Everyone",
        ["suggestive"] = "Teen",
        ["erotica"] = "Mature 17+",
        ["pornographic"] = "Adults Only 18+",
    };

    /// <summary>The exact ComicInfo.xml fields supported by the GUI (order matters for the UI layout).</summary>
    public static readonly IReadOnlyList<string> MetadataFields = new[]
    {
        "Title",
        "Series",
        "LocalizedSeries",
        "AgeRating",
        "Number",
        "Count",
        "Volume",
        "PageCount",
        "Summary",
        "Year",
        "Month",
        "Day",
        "Writer",
        "Penciller",
        "Inker",
        "Colorist",
        "Letterer",
        "CoverArtist",
        "Editor",
        "Translator",
        "Publisher",
        "Imprint",
        "GTIN",
        "Genre",
        "Tags",
        "LanguageISO",
        "Web",
        "Notes",
        "Format",
        "Characters",
        "CommunityRating",
        "Review",
        "AlternateSeries",
        "AlternateNumber",
        "AlternateCount",
        "Teams",
        "Locations",
        "ScanInformation",
        "StoryArc",
        "StoryArcNumber",
        "SeriesGroup",
        "MainCharacterOrTeam",
    };

    /// <summary>UI tooltips for the metadata fields.</summary>
    public static readonly IReadOnlyDictionary<string, string> FieldTooltips = new Dictionary<string, string>
    {
        ["Title"] = "The title of this specific issue or volume (e.g., 'Attack on Titan #1')",
        ["Series"] = "The name of the manga/comic series (e.g., 'Attack on Titan')",
        ["LocalizedSeries"] = "Series name in local language or alternate region name",
        ["Number"] = "Issue number within the series (e.g., 1, 2, 3.5)",
        ["Count"] = "Total number of issues in the series (if known)",
        ["Volume"] = "Volume number for collected editions or multi-volume series",
        ["Summary"] = "Brief description or synopsis of this issue's content",
        ["Year"] = "Publication year (YYYY format)",
        ["Month"] = "Publication month (1-12)",
        ["Day"] = "Publication day (1-31)",
        ["LanguageISO"] = "Language code (e.g., 'en' for English, 'ja' for Japanese)",
        ["Web"] = "Related website URL or online resource",
        ["PageCount"] = "Total number of pages in this issue",
        ["Format"] = "Publication format (e.g., 'TPB', 'One-Shot', 'Annual')",
        ["Characters"] = "Characters featured - separate with commas",
        ["SeriesGroup"] = "Group or Collection this series belongs to",
        ["AgeRating"] = "Content rating indicating appropriate age group",
    };

    /// <summary>Dropdown choices for the AgeRating field.</summary>
    public static readonly IReadOnlyList<string> AgeRatingOptions = new[]
    {
        "Unknown",
        "Rating Pending",
        "Early Childhood",
        "Everyone",
        "G",
        "Everyone 10+",
        "PG",
        "Kids to Adults",
        "Teen",
        "MA15+",
        "Mature 17+",
        "M",
        "R18+",
        "Adults Only 18+",
        "X18+",
    };

    /// <summary>Dropdown choices for the Format field.</summary>
    public static readonly IReadOnlyList<string> FormatOptions = new[]
    {
        "",
        "(none)",
        "Special",
        "Reference",
        "Director's Cut",
        "Box Set",
        "Box-Set",
        "Annual",
        "Anthology",
        "Epilogue",
        "One Shot",
        "One-Shot",
        "Prologue",
        "TPB",
        "Trade Paper Back",
        "Omnibus",
        "Compendium",
        "Absolute",
        "Graphic Novel",
        "GN",
        "FCBD",
    };

    /// <summary>Folders containing any of these keywords prefer 'total_chapters' over 'final_volume' for Manhwa/Manhua/OEL.</summary>
    public static readonly IReadOnlyList<string> WebcomicCountKeywords = new[]
    {
        "manhwa",
        "pornhwa",
        "manhua",
        "webcomic",
        "webtoon",
    };

    /// <summary>External source URL patterns.</summary>
    public static readonly IReadOnlyDictionary<string, string> SourceUrlPatterns = new Dictionary<string, string>
    {
        ["manga_updates"] = "https://www.mangaupdates.com/series/",
        ["my_anime_list"] = "https://myanimelist.net/manga/",
        ["anilist"] = "https://anilist.co/manga/",
        ["anime_planet"] = "https://www.anime-planet.com/manga/",
        ["kitsu"] = "https://kitsu.app/manga/",
        ["shikimori"] = "https://shikimori.one/mangas/",
        ["anime_news_network"] = "https://www.animenewsnetwork.com/encyclopedia/manga.php?id=",
    };

    /// <summary>The curly quotes and look-alikes that become a plain apostrophe.</summary>
    public static readonly IReadOnlyDictionary<char, char> ApostropheMap = new Dictionary<char, char>
    {
        ['\u2018'] = '\'', ['\u2019'] = '\'', ['\u201B'] = '\'', ['\u02BC'] = '\'', ['\uFF07'] = '\'', ['`'] = '\'', ['\u00B4'] = '\'',
    };

    // ---- patterns

    public static readonly Regex VolumePattern = new(@"v(?:ol)?\.?\s*(\d+(?:\.\d+)*(?:-\d+(?:\.\d+)*)?)", Opts | RegexOptions.IgnoreCase);
    public static readonly Regex SeasonPattern = new(@"s(?:eason)?\.?\s*(\d+(?:\.\d+)*(?:-\d+(?:\.\d+)*)?)", Opts | RegexOptions.IgnoreCase);
    public static readonly Regex ChapterPattern = new(@"\bc(?:h(?:ap(?:ter)?)?)?\.?\s*(\d+(?:\.\d+)*(?:-\d+(?:\.\d+)*)?)", Opts | RegexOptions.IgnoreCase);
    public static readonly Regex EpisodePattern = new(@"\be(?:p(?:isode)?)?\.?\s*(\d+(?:\.\d+)*(?:-\d+(?:\.\d+)*)?)", Opts | RegexOptions.IgnoreCase);
    public static readonly Regex IssuePattern = new(@"\bissue\.?\s*#?\s*(\d+(?:\.\d+)*(?:-\d+(?:\.\d+)*)?)", Opts | RegexOptions.IgnoreCase);
    public static readonly Regex HtmlTagPattern = new(@"<[^>]+>", Opts);
    public static readonly Regex WhitespacePattern = new(@"\s+", Opts);
    public static readonly Regex NewlineCleanupPattern = new(@"\n\s*\n\s*\n+", Opts);
    public static readonly Regex YearPattern = new(@"\b(19|20)\d{2}\b", Opts);
    public static readonly Regex BracketContentPattern = new(@"\[([^\]]+)\]", Opts);
    public static readonly Regex ParenContentPattern = new(@"\(([^)]+)\)", Opts);
    public static readonly Regex SpecialCharsPattern = new(@"[^a-zA-Z0-9\s]", Opts);
    public static readonly Regex ReversedVolumePattern = new(@"(\d+(?:\.\d+)*(?:-\d+(?:\.\d+)*)?)(?:st|nd|rd|th)?\s*(?:vol|volume)", Opts | RegexOptions.IgnoreCase);
    public static readonly Regex VolumeStartPattern = new(@"^(?:volume|vol)\.?\s*(\d+(?:\.\d+)*(?:-\d+(?:\.\d+)*)?)", Opts | RegexOptions.IgnoreCase);
    public static readonly Regex StandaloneVPattern = new(@"\bv\.?\s*0*(\d+(?:\.\d+)*(?:-\d+(?:\.\d+)*)?)\b", Opts | RegexOptions.IgnoreCase);
    public static readonly Regex SeparatorPattern = new(@"[_\-]+", Opts);
    public static readonly Regex ExtensionPattern = new(@"\.(cbz|cbr|zip|rar|pdf)$", Opts | RegexOptions.IgnoreCase);
    public static readonly Regex TitleFallbackPattern = new(@"\b(?:v|vol|volume)\.?\s*-?\s*\d+(?:\.\d+)?", Opts | RegexOptions.IgnoreCase);

    public static readonly IReadOnlyList<Regex> TitleCleanupPatterns = new[]
    {
        new Regex(@"^(.*?)\s*(?<![A-Za-z])(?:v|vol)\.?\s*\d+(?:\.\d+)?", Opts | RegexOptions.IgnoreCase),
        new Regex(@"^(.*?)\s*volume\.?\s*\d+(?:\.\d+)?", Opts | RegexOptions.IgnoreCase),
        new Regex(@"^(.*?)\s*(?<![A-Za-z])ch(?:apter)?\.?\s*\d+(?:\.\d+)?", Opts | RegexOptions.IgnoreCase),
        new Regex(@"^(.*?)\s*(?<![A-Za-z])issue\.?\s*#?\s*\d+(?:\.\d+)?", Opts | RegexOptions.IgnoreCase),
        new Regex(@"^(.*?)\s*(?<![A-Za-z])v\.?\s*\d+", Opts | RegexOptions.IgnoreCase),
        new Regex(@"^(.*?)\s+(?:S\d+|SS\d*)\s+C\d+(?:\.\d+)?", Opts | RegexOptions.IgnoreCase),
        new Regex(@"^(.*?)\s+(?:S\d+|SS\d*)(?:\s|$|\-)", Opts | RegexOptions.IgnoreCase),
        new Regex(@"^(.*?)\s+C\d+(?:\.\d+)?", Opts | RegexOptions.IgnoreCase),
        new Regex(@"^(.*?)\s*\d{4}", Opts | RegexOptions.IgnoreCase),
    };

    public static readonly Regex TrailingHyphenPattern = new(@"[\s\-]+$", Opts);
    public static readonly Regex BracketRemovalPattern = new(@"\s*\(.*?\)|\[.*?\]", Opts);
    public static readonly Regex ScanlatorRemovalPattern = new(@"\s+(?:Digital|LuCaZ|1r0n|(?:\S+\s+)?\w*Scans?)\b.*$", Opts | RegexOptions.IgnoreCase);

    /// <summary>Everything except letters, digits, underscore and whitespace. Written with explicit Unicode
    /// classes because .NET's \w counts combining marks as word characters and Python's does not.</summary>
    public static readonly Regex SpecialCharsRemoval = new(@"[^\p{L}\p{N}_\s]", Opts);

    public static readonly IReadOnlySet<string> ImageExtensions = new HashSet<string> { ".avif", ".bmp", ".gif", ".jpeg", ".jpg", ".jxl", ".png", ".webp" };

    /// <summary>Fields that belong to one file and survive when series-wide metadata is applied.</summary>
    public static readonly IReadOnlyList<string> FileFields = new[]
    {
        "Title",
        "Number",
        "Volume",
        "PageCount",
    };
}
