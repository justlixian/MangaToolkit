using System.Text.Json.Nodes;

namespace MangaToolkit.Editor;

/// <summary>The editor screen's saved options.</summary>
public sealed class EditorSettings
{
    public int GridColumns { get; set; } = 8;
    public bool SidebarVisible { get; set; } = true;
    public string LastDir { get; set; } = "";

    public static int ClampColumns(int n) => Math.Max(1, Math.Min(12, n));

    public static EditorSettings FromConfig(JsonObject cfg)
    {
        var columns = cfg["grid_columns"] is JsonValue c && c.TryGetValue<int>(out var n) && n != 0 ? n : 8;      // missing, 0 or odd -> 8
        return new EditorSettings
        {
            GridColumns = ClampColumns(columns),
            SidebarVisible = !cfg.ContainsKey("sidebar_visible") || Util.IsTruthy(cfg["sidebar_visible"]),
            LastDir = cfg["last_dir"] is JsonValue d && d.TryGetValue<string>(out var s) ? s : "",
        };
    }

    public JsonObject ToJson() => new() { ["grid_columns"] = GridColumns, ["sidebar_visible"] = SidebarVisible, ["last_dir"] = LastDir };
}

/// <summary>One chapter file in the editor's queue.</summary>
public sealed class ChapterItem
{
    public ChapterItem(string path, string name, string sub, string label)
    {
        Path = path;
        Name = name;
        Sub = sub;
        Label = label;
    }

    public string Path { get; }
    /// <summary>The file name.</summary>
    public string Name { get; }
    /// <summary>The folder below the scanned root ("" when none).</summary>
    public string Sub { get; }
    /// <summary>What the title bar shows: the path below the root, or the file name.</summary>
    public string Label { get; }
    /// <summary>pending | saved | skipped | error</summary>
    public string Status { get; set; } = "pending";
}

/// <summary>The list of chapters being edited, which one is open and how each ended (was the chapter state of editor/tab.py).</summary>
public sealed class ChapterQueue
{
    public List<ChapterItem> Items { get; private set; } = new();

    /// <summary>The open chapter; equals <see cref="Count"/> once every chapter is done.</summary>
    public int Current { get; set; }

    public int Count => Items.Count;
    public string? CurrentPath => Current >= 0 && Current < Items.Count ? Items[Current].Path : null;
    public bool HasPrevious => Count > 0 && Current > 0;
    public bool HasNext => Count > 0 && Current < Count - 1;
    public int SavedCount => Items.Count(i => i.Status == "saved");

    /// <summary>Replace the queue. With a <paramref name="scanRoot"/> each chapter is labelled by its path below it.</summary>
    public void Load(IEnumerable<string> files, string? scanRoot)
    {
        Items = new List<ChapterItem>();
        foreach (var path in files)
        {
            var name = System.IO.Path.GetFileName(path);
            string sub = "", label = name;
            if (scanRoot is not null)
            {
                var rel = System.IO.Path.GetRelativePath(scanRoot, path);
                if (rel != path)                                          // not on another drive
                {
                    label = rel;
                    sub = System.IO.Path.GetDirectoryName(rel) ?? "";
                }
            }
            Items.Add(new ChapterItem(path, name, sub, label));
        }
        Current = 0;
    }

    public void SetStatus(int index, string status)
    {
        if (index >= 0 && index < Items.Count) Items[index].Status = status;
    }

    /// <summary>"3 of 10 saved", or "Nothing loaded".</summary>
    public string HeaderText() => Count == 0 ? "Nothing loaded" : $"{SavedCount} of {Count} saved";

    /// <summary>Progress bar value, 0 to 1000.</summary>
    public int ProgressPermille() => Count == 0 ? 0 : (int)(1000.0 * SavedCount / Count);

    /// <summary>"4 saved  ·  2 not saved", shown when every chapter is done.</summary>
    public string DoneText()
    {
        var saved = SavedCount;
        var rest = Count - saved;
        return $"{saved} saved" + (rest > 0 ? $"  \u00b7  {rest} not saved" : "");
    }

    /// <summary>Every .cbz under a folder, in natural order of the full paths.</summary>
    public static List<string> FindCbzInFolder(string root)
    {
        var found = new List<string>();

        void Walk(string dir)
        {
            string[] files, dirs;
            try
            {
                files = Directory.GetFiles(dir);
                dirs = Directory.GetDirectories(dir);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return;                                                   // like os.walk: skip what can't be read
            }
            found.AddRange(files.Where(f => f.EndsWith(".cbz", StringComparison.OrdinalIgnoreCase)));
            foreach (var d in dirs)
                if (new DirectoryInfo(d).LinkTarget is null) Walk(d);
        }

        if (Directory.Exists(root)) Walk(root);
        return found.OrderBy(p => p, Util.NaturalComparer).ToList();
    }
}
