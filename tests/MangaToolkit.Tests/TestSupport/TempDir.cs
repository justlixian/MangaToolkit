namespace MangaToolkit.Tests;

/// <summary>A scratch folder that is deleted when the test ends (pytest's tmp_path).</summary>
internal sealed class TempDir : IDisposable
{
    public string Path { get; } =
        Directory.CreateDirectory(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "mtk-" + Guid.NewGuid().ToString("N"))).FullName;

    public string File(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>Names of stray temp files left in the folder.</summary>
    public string[] Leftovers() =>
        Directory.GetFiles(Path).Select(System.IO.Path.GetFileName).Where(n => n!.EndsWith(".tmp")).ToArray()!;
}
