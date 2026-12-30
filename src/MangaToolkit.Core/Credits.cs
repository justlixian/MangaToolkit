namespace MangaToolkit;

/// <summary>Who this app builds on and whose data it uses (shown in the About box).</summary>
public static class Credits
{
    public sealed record Credit(string Name, string Note, string Url);

    public const string Repository = "https://github.com/justlixian/Manga-Toolkit";

    public static readonly IReadOnlyList<Credit> BasedOn = new Credit[]
    {
        new("its-Goose/CBZ-Editor", "The Editor screen is based on it. MIT, \u00a9 2025 its-goose.",
            "https://github.com/its-Goose/CBZ-Editor"),
        new("gonssalu/mangadex-cover-scraper", "The Covers screen grew from it. MIT, \u00a9 2023 tgn.",
            "https://github.com/gonssalu/mangadex-cover-scraper"),
        new("Ark1369/CBZ-Metadata-Manager", "The Metadata screen is a port of it. MIT, \u00a9 2025 Ark1369.",
            "https://github.com/Ark1369/CBZ-Metadata-Manager"),
    };

    public static readonly IReadOnlyList<Credit> Services = new Credit[]
    {
        new("MangaBaka", "Series database used by the Metadata screen.", "https://mangabaka.org"),
        new("MangaDex", "Cover art and matching on the Covers screen.", "https://mangadex.org"),
        new("AniList", "Creator credits on the Metadata screen.", "https://anilist.co"),
    };
}
