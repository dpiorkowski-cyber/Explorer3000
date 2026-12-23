using System.Diagnostics;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Odzyskane testy analizy zajętości (dutest z Windows, twarde dowiązania z t-sync). Junction z Windows zastąpione
/// dowiązaniami symbolicznymi; pomiar C:\Windows i przydział w klastrach (zależny od systemu plików) pominięte.
/// </summary>
public sealed class RecoveredDiskUsageTests : IDisposable
{
    readonly string _base = Directory.CreateTempSubdirectory("e3k-du-").FullName;
    readonly string _root, _outside;

    public RecoveredDiskUsageTests()
    {
        _root = Path.Combine(_base, "root");
        _outside = Path.Combine(_base, "outside");
        F("a/a1.bin", 1000);
        F("a/a2.txt", 5000);
        F("a/sub/s1.bin", 100000);
        F("b/b1.TXT", 300);
        F("c.dat", 10);
        F("noext", 7);
        Directory.CreateDirectory(Path.Combine(_root, "empty"));
        Directory.CreateDirectory(_outside);
        File.WriteAllBytes(Path.Combine(_outside, "big.bin"), new byte[2_000_000]);
        Directory.CreateSymbolicLink(Path.Combine(_root, "jself"), Path.Combine(_root, "a"));
        Directory.CreateSymbolicLink(Path.Combine(_root, "jbig"), _outside);
    }

    public void Dispose()
    {
        try { Directory.Delete(_base, true); } catch { }
    }

    void F(string rel, int size)
    {
        var p = Path.Combine(_root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, new byte[size]);
    }

    [Fact]
    public async Task Scan_totals_tree_view_remove_and_rescan()
    {
        var sc = new DiskUsageScanner(_root);
        await sc.StartAsync();
        var r = sc.Root;
        var p = sc.Progress;
        Assert.Equal(106317, r.Size);
        Assert.Equal(6, r.Files);
        Assert.Equal(4, r.Folders); // a, a/sub, b, empty - dowiązania pominięte
        Assert.True(p.Skipped >= 2, $"pominięte: {p.Skipped}");
        Assert.True(r.IsComplete && !p.Running && !p.Cancelled);
        var a = r.Children.Single(c => c.Name == "a");
        Assert.Equal(106000, a.Size);
        Assert.Equal(3, a.Files);
        Assert.Equal(1, a.Folders);
        Assert.Equal(6000, a.FilesSize);
        Assert.Equal(17, r.FilesSize);
        Assert.Equal(2, r.FileList.Count);
        Assert.NotEqual(default, r.LatestWrite);

        var top = DiskUsageScanner.TopFiles(r, 3);
        Assert.Equal(new[] { "s1.bin", "a2.txt", "a1.bin" }, top.Select(f => f.Name));
        var ext = DiskUsageScanner.Extensions(r);
        Assert.Equal(".bin", ext[0].Extension);
        Assert.Equal(101000, ext[0].Size);
        Assert.Equal(2, ext[0].Count);
        Assert.Contains(ext, e => e.Extension == ".txt" && e.Size == 5300 && e.Count == 2); // bez wielkości liter
        Assert.Contains(ext, e => e.Extension == DiskUsageScanner.NoExtension && e.Count == 1);

        // Widok drzewa
        var tree = new DiskUsageTree(r);
        Assert.Equal(5, tree.Rows.Count); // root, a, b, [2 pliki], empty
        Assert.Same(a, tree.Rows[1].Node);
        Assert.Equal("b", tree.Rows[2].Name);
        Assert.True(tree.Rows[3].IsGroup);
        tree.Expand(tree.Rows[1]);
        Assert.Equal("sub", tree.Rows[2].Name);
        Assert.True(tree.Rows[3].IsGroup);
        var fileRow = tree.Reveal(top[0]);
        Assert.NotNull(fileRow);
        Assert.Contains(fileRow, tree.Rows);
        Assert.Equal("s1.bin", fileRow!.Name);
        tree.SetViewRoot(a);
        Assert.Same(a, tree.Rows[0].Node);
        Assert.Equal(2, tree.Breadcrumb.Count);
        Assert.True(tree.ViewUp());
        Assert.Same(r, tree.ViewRoot);

        // Usuwanie bez ponownego skanowania
        var b = r.Children.Single(c => c.Name == "b");
        Assert.True(DiskUsageScanner.RemoveFile(r.FileList.Single(f => f.Name == "c.dat")));
        Assert.Equal(106307, r.Size);
        Assert.Equal(5, r.Files);
        Assert.Equal(7, r.FilesSize);
        Assert.True(DiskUsageScanner.Remove(b));
        Assert.Equal(106007, r.Size);
        Assert.Equal(4, r.Files);
        Assert.Equal(3, r.Folders);
        tree.Forget(b);
        tree.Update();
        Assert.DoesNotContain(tree.Rows, x => x.Node == b);

        // Ponowne skanowanie gałęzi
        File.WriteAllBytes(Path.Combine(_root, "a", "sub", "new.bin"), new byte[50000]);
        var sub = a.Children.Single();
        await sc.RescanAsync(sub);
        Assert.Equal(150000, sub.Size);
        Assert.Equal(156000, a.Size);
        Assert.Equal(156007, r.Size);
        Assert.Equal(5, r.Files);
        Assert.Equal(3, r.Folders);
        Assert.True(sub.IsComplete);

        // Measure (bez listy plików) - widzi też b i c.dat, które są nadal na dysku
        var m = await DiskUsageScanner.MeasureAsync(_root);
        Assert.Equal(156007 + 300 + 10, m.Size);
        Assert.Empty(m.FileList);
        Assert.Equal(7, m.Files);
    }

    [Fact]
    public async Task Cancelled_scan_is_quick_and_incomplete()
    {
        for (int d = 0; d < 50; d++)
        {
            var dir = Path.Combine(_root, "many", "d" + d);
            Directory.CreateDirectory(dir);
            for (int f = 0; f < 20; f++) File.WriteAllBytes(Path.Combine(dir, $"f{f}"), Array.Empty<byte>());
        }
        var big = new DiskUsageScanner(_root);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var sw = Stopwatch.StartNew();
        await big.StartAsync(cts.Token);
        var bp = big.Progress;
        Assert.True(bp.Cancelled);
        Assert.False(big.Root.IsComplete);
        Assert.False(bp.Running);
        // Wątki skanu mają niski priorytet: przy zajętym komputerze same na start czekały ponad 2 s.
        Assert.True(sw.ElapsedMilliseconds < 30_000, $"{sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public async Task Hard_links_counted_once()
    {
        if (OperatingSystem.IsWindows()) return;
        var hl = Path.Combine(_base, "hardlinks");
        Directory.CreateDirectory(Path.Combine(hl, "sub"));
        File.WriteAllBytes(Path.Combine(hl, "big.bin"), new byte[1024 * 1024]);
        using (var p = Process.Start("ln", new[] { Path.Combine(hl, "big.bin"), Path.Combine(hl, "link1.bin") })) p.WaitForExit();
        using (var p = Process.Start("ln", new[] { Path.Combine(hl, "big.bin"), Path.Combine(hl, "sub", "link2.bin") })) p.WaitForExit();
        File.WriteAllBytes(Path.Combine(hl, "other.bin"), new byte[1000]);
        var scanner = new DiskUsageScanner(hl, new DiskUsageOptions { Threads = 3 });
        await scanner.StartAsync();
        Assert.Equal(1024 * 1024 + 1000, scanner.Root.Size);
        Assert.Equal(2, scanner.HardLinkDuplicates);
        Assert.Equal(4, scanner.Root.Files);
    }
}
