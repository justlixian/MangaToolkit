using System.IO.Compression;

namespace MangaToolkit.Tests;

/// <summary>Writing a .cbz must never damage the original, whatever goes wrong.</summary>
[Collection("StaticState")]
public sealed class SafeZipTests : IDisposable
{
    public SafeZipTests() => SafeZip.ResetHooks();
    public void Dispose() => SafeZip.ResetHooks();

    private static void Write(Job job, string entry, string data = "x")
    {
        using var z = job.Create();
        Cbz.Add(z, entry, System.Text.Encoding.UTF8.GetBytes(data));
    }

    [Fact]
    public void Success_replaces_original()
    {
        using var dir = new TempDir();
        var cbz = Cbz.Make(dir.File("a.cbz"));
        SafeZip.AtomicZip(cbz, job =>
        {
            Write(job, "new.jpg");
            job.Expect.Add("new.jpg");
        });
        Assert.Equal(new[] { "new.jpg" }, Cbz.Names(cbz));
        Assert.Empty(dir.Leftovers());
    }

    [Fact]
    public void Error_while_writing_keeps_original()
    {
        using var dir = new TempDir();
        var cbz = Cbz.Make(dir.File("a.cbz"));
        var before = File.ReadAllBytes(cbz);
        Assert.Throws<InvalidOperationException>(() =>
            SafeZip.AtomicZip(cbz, job =>
            {
                using var z = job.Create();
                Cbz.Add(z, "half.jpg", new[] { (byte)'x' });
                throw new InvalidOperationException("crash mid-write");
            }));
        Assert.Equal(before, File.ReadAllBytes(cbz));
        Assert.Empty(dir.Leftovers());
    }

    [Fact]
    public void Wrong_entry_list_is_rejected()
    {
        using var dir = new TempDir();
        var cbz = Cbz.Make(dir.File("a.cbz"));
        var before = File.ReadAllBytes(cbz);
        Assert.Throws<SafeWriteException>(() =>
            SafeZip.AtomicZip(cbz, job =>
            {
                Write(job, "1.jpg");
                job.Expect.AddRange(new[] { "1.jpg", "2.jpg" });          // one page went missing
            }));
        Assert.Equal(before, File.ReadAllBytes(cbz));
        Assert.Empty(dir.Leftovers());
    }

    [Fact]
    public void Corrupt_archive_is_rejected()
    {
        using var dir = new TempDir();
        var cbz = Cbz.Make(dir.File("a.cbz"));
        var before = File.ReadAllBytes(cbz);
        Assert.Throws<SafeWriteException>(() =>
            SafeZip.AtomicZip(cbz, job => File.WriteAllText(job.Path, "not a zip")));
        Assert.Equal(before, File.ReadAllBytes(cbz));
        Assert.Empty(dir.Leftovers());
    }

    [Fact]
    public void Bad_crc_is_rejected_by_the_full_check_only()
    {
        using var dir = new TempDir();
        var good = Cbz.Make(dir.File("good.cbz"), names: new[] { "a.jpg" });

        // Flip a byte inside the compressed payload (just after the local header: 30 + name length).
        var broken = dir.File("broken.cbz");
        var data = File.ReadAllBytes(good);
        data[30 + "a.jpg".Length + 2] ^= 0xFF;
        File.WriteAllBytes(broken, data);

        SafeZip.Verify(broken, full: false);                        // opens fine: only the data is damaged
        Assert.Throws<SafeWriteException>(() => SafeZip.Verify(broken, full: true));
        SafeZip.Verify(Cbz.Make(dir.File("ok.cbz")), full: true);   // an intact file passes
    }

    [Fact]
    public void Locked_file_is_retried_then_reported()
    {
        using var dir = new TempDir();
        var cbz = Cbz.Make(dir.File("a.cbz"));
        SafeZip.ReplaceDelay = TimeSpan.Zero;

        var calls = 0;
        SafeZip.MoveOver = (tmp, final) =>
        {
            if (++calls < 3) throw new UnauthorizedAccessException("in use");
            File.Move(tmp, final, overwrite: true);
        };
        SafeZip.AtomicZip(cbz, job => Write(job, "ok.jpg"));        // succeeds on the third try
        Assert.Equal(new[] { "ok.jpg" }, Cbz.Names(cbz));

        SafeZip.MoveOver = (_, _) => throw new UnauthorizedAccessException("in use");
        var before = File.ReadAllBytes(cbz);
        var ex = Assert.Throws<SafeWriteException>(() =>
            SafeZip.AtomicZip(cbz, job => Write(job, "never.jpg")));
        Assert.Contains("in use", ex.Message);
        Assert.Equal(before, File.ReadAllBytes(cbz));
        Assert.Empty(dir.Leftovers());
    }

    [Fact]
    public void Not_enough_disk_space()
    {
        using var dir = new TempDir();
        var cbz = Cbz.Make(dir.File("a.cbz"));
        SafeZip.FreeSpace = _ => 10;
        var ex = Assert.Throws<SafeWriteException>(() =>
            SafeZip.AtomicZip(cbz, _ => throw new InvalidOperationException("must not start writing"), needed: 10_000_000));
        Assert.Contains("free disk space", ex.Message);
    }

    [Fact]
    public void Backup_keeps_old_copy_until_new_one_is_complete()
    {
        using var dir = new TempDir();
        var cbz = Cbz.Make(dir.File("a.cbz"));
        SafeZip.Backup(cbz);
        Assert.Equal(Cbz.Names(cbz), Cbz.Names(cbz + ".bak"));
        Assert.Empty(dir.Leftovers());
    }
}
