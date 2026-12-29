using MangaToolkit.CbzMeta;

namespace MangaToolkit.Tests;

[Collection("StaticState")]
public sealed class MatchingTests : DataDirTest
{
    private static Metadata M(params (string Key, string Value)[] pairs)
    {
        var m = new Metadata();
        foreach (var (k, v) in pairs) m[k] = v;
        return m;
    }

    [Theory]
    [InlineData("One Piece v01 (Digital) [Group]", "One Piece")]
    [InlineData("Bleach Chapter 12", "Bleach")]
    [InlineData("7th Time Loop Vol. 3", "7th Time Loop")]        // an ordinal number is not a volume
    [InlineData("  Many   Spaces  ", "Many Spaces")]
    public void Titles_are_cleaned_for_matching(string title, string expected)
    {
        Assert.Equal(expected, Matching.CleanTitleForMatching(title));
    }

    [Theory]
    [InlineData("Re:Zero!", "rezero")]
    [InlineData("  Ｔｅｓｔ_x  ", "ｔｅｓｔ_x")]
    [InlineData("A  B", "a b")]
    [InlineData("Café", "café")]
    public void Titles_are_normalized_for_comparison(string title, string expected)
    {
        Assert.Equal(expected, Matching.NormalizeForComparison(title));
    }

    private (SeriesDatabase Db, List<SeriesVariants> Variants) Library()
    {
        var db = new SeriesDatabase(Dir.File("series.db"));
        db.SaveSeriesMetadata("Attack on Titan", M(("Series", "Attack on Titan"), ("LocalizedSeries", "Shingeki no Kyojin, L'Attaque des Titans"), ("Native", "進撃の巨人")));
        db.SaveSeriesMetadata("Berserk", M(("Series", "Berserk")));
        db.SaveSeriesMetadata("Berserk of Gluttony", M(("Series", "Berserk of Gluttony")));
        db.SaveSeriesMetadata("Doctor Stone", M(("Series", "Doctor Stone")));
        db.SaveSeriesAliases("Doctor Stone", new[] { "Dr. Stone" });
        var infos = new[] { "Attack on Titan", "Berserk", "Berserk of Gluttony", "Doctor Stone" }
            .Select(n => new SeriesInfo(n, "t", db.LoadSeriesAliases(n))).ToList();
        return (db, Matching.BuildVariants(db, infos));
    }

    [Fact]
    public void Every_title_of_a_series_becomes_a_variant()
    {
        var (db, variants) = Library();
        using var _ = db;

        var aot = variants.Single(v => v.SeriesName == "Attack on Titan");
        Assert.Equal(new[] { "Attack on Titan", "Shingeki no Kyojin", "L'Attaque des Titans", "進撃の巨人" },
                     aot.Variants.Select(v => v.Raw).ToArray());
        Assert.Equal("shingeki no kyojin", aot.Variants[1].Normalized);

        var stone = variants.Single(v => v.SeriesName == "Doctor Stone");
        Assert.Contains(stone.Variants, v => v.Raw == "Dr. Stone");
    }

    [Fact]
    public void A_series_without_saved_metadata_still_matches_by_its_name()
    {
        using var db = new SeriesDatabase(Dir.File("series.db"));
        var variants = Matching.BuildVariants(db, new[] { new SeriesInfo("Ghost", "t", new[] { "Spirit" }) });
        Assert.Equal(new[] { "Ghost", "Spirit" }, variants[0].Variants.Select(v => v.Raw).ToArray());
    }

    [Theory]
    [InlineData("Berserk v03", "Berserk")]                          // exact beats the longer "Berserk of Gluttony"
    [InlineData("Dr. Stone", "Doctor Stone")]                        // alias, exact
    [InlineData("shingeki no kyojin", "Attack on Titan")]            // localized title, exact
    [InlineData("進撃の巨人 c1", "Attack on Titan")]
    [InlineData("Titan", "Attack on Titan")]                         // substring
    [InlineData("Berserk of Gluttony Official Guide", "Berserk of Gluttony")]   // the series name is inside the file's title
    [InlineData("Doctr Stone", "Doctor Stone")]                      // fuzzy, ratio >= 0.8
    [InlineData("Nothing Alike", null)]
    public void Best_match(string title, string? expected)
    {
        var (db, variants) = Library();
        using var _ = db;
        Assert.Equal(expected, Matching.FindBestMatch(title, variants));
    }

    [Fact]
    public void The_closest_substring_wins_and_nothing_matches_an_empty_title()
    {
        var (db, variants) = Library();
        using var _ = db;
        // "Berserk" is contained in two names; the one with the smaller length difference is the exact one
        Assert.Equal("Berserk", Matching.FindBestMatch("Berserk", variants));
        Assert.Null(Matching.FindBestMatch("", variants));
        Assert.Null(Matching.FindBestMatch(null, variants));
        Assert.Null(Matching.FindBestMatch("Berserk", new List<SeriesVariants>()));
    }
}
