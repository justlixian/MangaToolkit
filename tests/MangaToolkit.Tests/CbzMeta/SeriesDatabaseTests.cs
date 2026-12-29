using MangaToolkit.CbzMeta;

namespace MangaToolkit.Tests;

/// <summary>Runs against a real SQLite database file in a temp folder.</summary>
[Collection("StaticState")]
public sealed class SeriesDatabaseTests : DataDirTest
{
    private SeriesDatabase Open() => new(Dir.File("series.db"));

    private static Metadata M(params (string Key, string Value)[] pairs)
    {
        var m = new Metadata();
        foreach (var (k, v) in pairs) m[k] = v;
        return m;
    }

    [Theory]
    [InlineData("Series 2.5 Extra", "Series Extra")]
    [InlineData("A 1.25  B 3.5", "A B")]
    [InlineData("  x 1.0 ", "x")]
    [InlineData("1.5", "")]
    [InlineData("Lv. 9999", "Lv. 9999")]                           // a number without decimals stays
    [InlineData("7th Time Loop", "7th Time Loop")]
    [InlineData("Vol 2.5 and 3.14159 end", "Vol and end")]
    public void Decimal_numbers_are_dropped_from_series_names(string name, string expected)
    {
        Assert.Equal(expected, SeriesDatabase.NormalizeSeriesName(name));
    }

    [Fact]
    public void Saved_metadata_comes_back_unchanged_including_non_ascii()
    {
        using var db = Open();
        var meta = M(("Series", "進撃の巨人"), ("Summary", "line1\nline2 \"quoted\" <b>&</b>"), ("Year", "2009"));

        Assert.True(db.SaveSeriesMetadata("進撃の巨人", meta));

        var loaded = db.LoadSeriesMetadata("進撃の巨人")!;
        Assert.Equal(meta.OrderBy(k => k.Key).ToArray(), loaded.OrderBy(k => k.Key).ToArray());
    }

    [Fact]
    public void Saving_again_updates_instead_of_adding()
    {
        using var db = Open();
        db.SaveSeriesMetadata("One Piece", M(("Year", "1997")));
        db.SaveSeriesMetadata("One Piece", M(("Year", "1999")));

        Assert.Equal("1999", db.LoadSeriesMetadata("One Piece")!["Year"]);
        Assert.Single(db.GetAllSeriesWithAliases());
    }

    [Fact]
    public void Names_are_trimmed_and_normalized_when_saved_and_when_loaded()
    {
        using var db = Open();
        db.SaveSeriesMetadata("  Bleach 2.5  ", M(("Year", "2001")));

        Assert.Equal("2001", db.LoadSeriesMetadata("Bleach")!["Year"]);
        Assert.Equal("2001", db.LoadSeriesMetadata("Bleach 2.5")!["Year"]);    // the lookup retries without the decimal
        Assert.Null(db.LoadSeriesMetadata("Naruto"));
        Assert.Null(db.LoadSeriesMetadata("   "));
    }

    [Fact]
    public void An_empty_name_is_rejected()
    {
        using var db = Open();
        Assert.Throws<ArgumentException>(() => db.SaveSeriesMetadata("  ", new Metadata()));
        Assert.Throws<ArgumentException>(() => db.SaveSeriesMetadata("1.5", new Metadata()));    // empty once normalized
        Assert.Throws<ArgumentException>(() => db.SaveSeriesAliases("", new[] { "x" }));
    }

    [Fact]
    public void Numbers_in_stored_json_load_as_text()
    {
        using var db = Open();
        Open().Dispose();                                        // creates the tables
        // an entry written by another version of the app, with a number and a nested value
        using (var raw = SqliteDb.Open(Dir.File("series.db")))
            raw.Execute("INSERT INTO series_metadata VALUES (?, ?, ?)", "Legacy", """{"Year": 2010, "all_titles": {"en": "x"}, "Series": "Legacy"}""", "2020-01-01T00:00:00");

        var loaded = db_Load("Legacy");
        Assert.Equal("2010", loaded["Year"]);
        Assert.Equal("""{"en":"x"}""", loaded["all_titles"]);
        Assert.Equal("Legacy", loaded["Series"]);
    }

    private Metadata db_Load(string name)
    {
        using var db = Open();
        return db.LoadSeriesMetadata(name)!;
    }

    [Fact]
    public void Deleting_a_series_removes_its_aliases_too()
    {
        using var db = Open();
        db.SaveSeriesMetadata("Berserk", M(("Year", "1989")));
        db.SaveSeriesMetadata("Other", new Metadata());
        db.SaveSeriesAliases("Berserk", new[] { "Berserk (Manga)", "ベルセルク" });
        db.SaveSeriesAliases("Other", new[] { "Keep" });

        Assert.True(db.DeleteSeries("Berserk"));
        Assert.False(db.DeleteSeries("Berserk"));
        Assert.False(db.DeleteSeries(" "));

        Assert.Null(db.LoadSeriesMetadata("Berserk"));
        Assert.Empty(db.LoadSeriesAliases("Berserk"));
        Assert.Equal(new[] { "Keep" }, db.LoadSeriesAliases("Other"));
    }

    [Fact]
    public void Aliases_are_replaced_trimmed_and_sorted()
    {
        using var db = Open();
        Assert.True(db.SaveSeriesAliases(" Series ", new[] { "  b alias ", "A alias", "", "   " }));
        Assert.Equal(new[] { "A alias", "b alias" }, db.LoadSeriesAliases("Series"));

        Assert.True(db.SaveSeriesAliases("Series", new[] { "Only" }));
        Assert.Equal(new[] { "Only" }, db.LoadSeriesAliases("Series"));

        Assert.True(db.SaveSeriesAliases("Series", null));
        Assert.Empty(db.LoadSeriesAliases("Series"));
    }

    [Fact]
    public void A_repeated_alias_fails_and_leaves_the_old_aliases_alone()
    {
        using var db = Open();
        db.SaveSeriesAliases("S", new[] { "keep me" });

        Assert.False(db.SaveSeriesAliases("S", new[] { "dup", "dup" }));

        Assert.Equal(new[] { "keep me" }, db.LoadSeriesAliases("S"));
        Assert.Contains("Error saving series aliases", File.ReadAllText(Log.LogFile));
    }

    [Fact]
    public void Search_finds_names_and_aliases_newest_first()
    {
        using var db = Open();
        db.SaveSeriesMetadata("Alpha Series", new Metadata());
        Thread.Sleep(5);
        db.SaveSeriesMetadata("Beta Series", new Metadata());
        Thread.Sleep(5);
        db.SaveSeriesMetadata("Gamma", new Metadata());
        db.SaveSeriesAliases("Gamma", new[] { "The Series Formerly Known" });

        Assert.Equal(new[] { "Beta Series", "Alpha Series" }, db.SearchSeries("series").Select(s => s.Name).ToArray());
        Assert.Empty(db.SearchSeries(" "));

        Assert.Equal(new[] { "Gamma", "Beta Series", "Alpha Series" }, db.SearchSeriesWithAliases("SERIES").Select(s => s.Name).ToArray());
        Assert.Equal(new[] { "Gamma" }, db.SearchSeriesWithAliases("Formerly").Select(s => s.Name).ToArray());
        Assert.Equal(3, db.SearchSeriesWithAliases("").Count);
    }

    [Fact]
    public void All_series_come_with_their_aliases()
    {
        using var db = Open();
        db.SaveSeriesMetadata("A", new Metadata());
        db.SaveSeriesMetadata("B", new Metadata());
        db.SaveSeriesAliases("A", new[] { "a1", "a2" });

        var all = db.GetAllSeriesWithAliases().ToDictionary(s => s.Name);

        Assert.Equal(new[] { "a1", "a2" }, all["A"].Aliases.Order().ToArray());
        Assert.Empty(all["B"].Aliases);
        Assert.Matches(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d", all["A"].UpdatedAt);
    }

    [Fact]
    public void Data_survives_closing_and_reopening()
    {
        using (var db = Open()) db.SaveSeriesMetadata("Persisted", M(("Year", "2020")));
        using var again = Open();
        Assert.Equal("2020", again.LoadSeriesMetadata("Persisted")!["Year"]);
    }

    [Fact]
    public void The_shared_database_lives_in_the_data_folder()
    {
        var shared = SeriesDatabase.Shared;
        Assert.Same(shared, SeriesDatabase.Shared);
        Assert.Equal(Dir.File("series.db"), shared.DbPath);
        Assert.True(File.Exists(Dir.File("series.db")));
    }
}
