using MangaToolkit.CbzMeta;

namespace MangaToolkit.Tests;

/// <summary>
/// Base class for tests that read or write the app's data folder: every data file goes to a temp folder, and all
/// the static hooks are put back afterwards. Tests deriving from it must be in the "StaticState" collection.
/// </summary>
public abstract class DataDirTest : IDisposable
{
    internal TempDir Dir { get; } = new();

    protected DataDirTest()
    {
        Settings.UseDataDir(Dir.Path, Dir.File("legacy-settings.json"));
        ResetStatics();
    }

    public void Dispose()
    {
        ResetStatics();
        Settings.ResetPaths();
        Dir.Dispose();
    }

    private static void ResetStatics()
    {
        SafeZip.ResetHooks();
        MangaDex.ResetHooks();
        ComicInfo.ResetHooks();
        ComicInfo.BackupBeforeWrite = false;
        ComicInfo.ClearUndoLog();
        Dump.ResetState();
    }
}
