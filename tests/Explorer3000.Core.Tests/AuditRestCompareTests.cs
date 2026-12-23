using System.Diagnostics;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>Rewizja „reszta”: porównywanie folderów (FIFO, dowiązania, głębokie drzewa).</summary>
public sealed class AuditRestCompareTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("e3k-rest-cmp-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    string Dir(string name)
    {
        var d = Path.Combine(_root, name);
        Directory.CreateDirectory(d);
        return d;
    }

    static void MkFifo(string path)
    {
        using var p = Process.Start("mkfifo", path);
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
    }

    static void SetTime(string path, int day) => File.SetLastWriteTimeUtc(path, new DateTime(2024, 1, day, 0, 0, 0, DateTimeKind.Utc));

    /// <summary>Porównanie w tle z limitem czasu: otwarcie potoku bez piszącego wisi bez końca, anulowanie nie pomaga.</summary>
    static CompareResult InTime(Func<CompareResult> compare, params string[] fifos)
    {
        var task = Task.Run(compare);
        if (task.Wait(TimeSpan.FromSeconds(10))) return task.Result;
        // Uwolnienie zawieszonego wątku, żeby nie został po teście.
        foreach (var f in fifos)
            try { using var w = new FileStream(f, FileMode.Open, FileAccess.ReadWrite); Thread.Sleep(200); } catch { }
        throw new Xunit.Sdk.XunitException("porównanie zawisło na potoku");
    }

    [Fact]
    public void Deep_compare_does_not_open_fifos()
    {
        if (OperatingSystem.IsWindows()) return;
        var l = Dir("l");
        var r = Dir("r");
        MkFifo(Path.Combine(l, "potok"));
        MkFifo(Path.Combine(r, "potok"));
        SetTime(Path.Combine(l, "potok"), 1);
        SetTime(Path.Combine(r, "potok"), 2);
        MkFifo(Path.Combine(l, "mieszany"));
        File.WriteAllText(Path.Combine(r, "mieszany"), "");
        SetTime(Path.Combine(l, "mieszany"), 1);
        SetTime(Path.Combine(r, "mieszany"), 2);

        var result = InTime(() => FolderCompare.Compare(l, r, deep: true),
            Path.Combine(l, "potok"), Path.Combine(r, "potok"), Path.Combine(l, "mieszany"));

        Assert.Equal(CompareState.Same, result.Rows.Single(x => x.Relative == "potok").State);
        Assert.Equal(CompareState.Different, result.Rows.Single(x => x.Relative == "mieszany").State);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void Compare_of_two_fifo_paths_does_not_hang()
    {
        if (OperatingSystem.IsWindows()) return;
        var a = Path.Combine(_root, "a");
        var b = Path.Combine(_root, "b");
        MkFifo(a);
        File.WriteAllText(b, "");
        var result = InTime(() => FolderCompare.Compare(a, b), a);
        Assert.Equal(CompareState.Different, result.Rows.Single().State);
    }

    [Fact]
    public void Two_files_given_through_a_link_compare_by_content_of_the_target()
    {
        if (OperatingSystem.IsWindows()) return;
        var real = Path.Combine(_root, "dane.bin");
        File.WriteAllText(real, "ta sama zawartość");
        var copy = Path.Combine(_root, "kopia.bin");
        File.WriteAllText(copy, "ta sama zawartość");
        var link = Path.Combine(_root, "skrot.bin");
        File.CreateSymbolicLink(link, real);

        var result = FolderCompare.Compare(link, copy);

        var row = result.Rows.Single();
        Assert.Equal(CompareState.Same, row.State);
        Assert.Equal(new FileInfo(real).Length, row.LeftSize);
        Assert.Equal(link, row.LeftPath);
    }

    [Fact]
    public void Skipped_links_are_mentioned_in_the_summary()
    {
        if (OperatingSystem.IsWindows()) return;
        var l = Dir("l");
        var r = Dir("r");
        File.WriteAllText(Path.Combine(l, "a"), "1");
        File.WriteAllText(Path.Combine(r, "a"), "1");
        SetTime(Path.Combine(l, "a"), 1);
        SetTime(Path.Combine(r, "a"), 1);
        File.CreateSymbolicLink(Path.Combine(l, "tylko-tu"), "/etc/hostname");

        var result = FolderCompare.Compare(l, r);

        Assert.Equal(1, result.SkippedLinks);
        // Bez tej wzmianki „Foldery są takie same” zachęca do usunięcia jednej strony, a dowiązanie jest tylko w jednej.
        Assert.Contains("dowiąza", FolderCompare.Summary(result));
    }

    /// <summary>Podejrzenie obalone: głębokie drzewo (rekurencja) mieści się w stosie, bo ścieżka ma limit 4096.</summary>
    [Fact]
    public void Very_deep_tree_does_not_overflow_the_stack()
    {
        if (OperatingSystem.IsWindows()) return;
        var l = Dir("l");
        var r = Dir("r");
        var deep = string.Join('/', Enumerable.Repeat("a", 1900));
        Directory.CreateDirectory(Path.Combine(l, deep));
        Directory.CreateDirectory(Path.Combine(r, deep));

        Exception? error = null;
        CompareResult? result = null;
        // Najmniejszy stos, jaki dostaje wątek w tle na Linuksie (1,5 MB).
        var thread = new Thread(() =>
        {
            try { result = FolderCompare.Compare(l, r); }
            catch (Exception ex) { error = ex; }
        }, 1536 * 1024);
        thread.Start();
        thread.Join();

        Assert.Null(error);
        Assert.True(result!.Identical);
    }
}
