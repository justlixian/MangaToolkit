using System.Text.Json.Nodes;

namespace MangaToolkit.Tests;

[Collection("StaticState")]
public sealed class SettingsTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly string _legacy;

    public SettingsTests()
    {
        _legacy = _dir.File("legacy-settings.json");
        Settings.UseDataDir(_dir.Path, _legacy);
    }

    public void Dispose()
    {
        Settings.ResetPaths();
        _dir.Dispose();
    }

    [Fact]
    public void No_files_means_an_empty_config()
    {
        Assert.Empty(Settings.LoadConfig());
    }

    [Fact]
    public void Config_overrides_legacy_and_legacy_fills_gaps()
    {
        File.WriteAllText(_legacy, """{"folder": "D:\\Old", "dry_run": true, "pad": 3}""");
        File.WriteAllText(Settings.ConfigFile, """{"folder": "E:\\New", "theme": "dark"}""");

        var cfg = Settings.LoadConfig();
        Assert.Equal(@"E:\New", (string?)cfg["folder"]);
        Assert.Equal("dark", (string?)cfg["theme"]);
        Assert.True((bool?)cfg["dry_run"]);
        Assert.Equal(3, (int?)cfg["pad"]);
    }

    [Fact]
    public void Old_cover_sync_root_replaces_the_legacy_folder()
    {
        File.WriteAllText(_legacy, """{"folder": "D:\\Old", "dry_run": true}""");
        File.WriteAllText(Settings.ConfigFile, """{"root": "E:\\Manga"}""");

        var cfg = Settings.LoadConfig();
        Assert.Null(cfg["folder"]);                                // the legacy folder no longer wins
        Assert.Equal(@"E:\Manga", (string?)cfg["root"]);
        Assert.True((bool?)cfg["dry_run"]);                        // other legacy options still apply
    }

    [Fact]
    public void Unreadable_files_are_ignored()
    {
        File.WriteAllText(Settings.ConfigFile, "{ not json");
        File.WriteAllText(_legacy, "[1, 2, 3]");                   // valid JSON, but not an object
        Assert.Empty(Settings.LoadConfig());
        Assert.Null(Settings.LoadJson(_dir.File("missing.json")));
    }

    [Fact]
    public void Save_then_load_round_trips_and_keeps_non_ascii_readable()
    {
        var cfg = new JsonObject { ["folder"] = @"E:\マンガ", ["n"] = 2 };
        Settings.SaveConfig(cfg);

        var text = File.ReadAllText(Settings.ConfigFile);
        Assert.Contains("マンガ", text);                            // not escaped to \uXXXX
        Assert.Contains("\n  \"n\": 2", text);                     // indented by two spaces

        var back = Settings.LoadConfig();
        Assert.Equal(@"E:\マンガ", (string?)back["folder"]);
        Assert.Equal(2, (int?)back["n"]);
    }

    [Fact]
    public void Saving_into_a_missing_folder_fails_quietly()
    {
        Assert.False(Settings.SaveJson(Path.Combine(_dir.Path, "nope", "x.json"), new JsonObject()));
    }

    [Fact]
    public void Log_error_appends_a_stamped_entry()
    {
        Settings.LogError("first");
        Settings.LogError("second");
        var text = File.ReadAllText(Settings.ErrorLog);
        Assert.Matches(@"^\[\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\]", text);
        Assert.Contains("first", text);
        Assert.True(text.IndexOf("first", StringComparison.Ordinal) < text.IndexOf("second", StringComparison.Ordinal));
    }
}
