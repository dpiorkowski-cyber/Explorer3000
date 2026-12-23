namespace Explorer3000.Core.Tests;

/// <summary>Sprawdzenie samego narzędzia audytu: powtarzalność, zmniejszanie, migawka, piaskownica.</summary>
public sealed class AuditCoreTests
{
    [Fact]
    public void Dice_is_repeatable_and_replays_what_it_took()
    {
        var a = new Dice(42);
        var first = Enumerable.Range(0, 50).Select(_ => a.Next(1000)).ToList();
        var b = new Dice(42);
        Assert.Equal(first, Enumerable.Range(0, 50).Select(_ => b.Next(1000)).ToList());
        var r = new Dice(a.Taken);
        Assert.Equal(first, Enumerable.Range(0, 50).Select(_ => r.Next(1000)).ToList());
        Assert.Equal(0, r.Next(1000)); // po końcu zapisu same zera
        Assert.NotEqual(first, Enumerable.Range(0, 50).Select(_ => new Dice(43).Next(1000)).ToList());
    }

    [Fact]
    public void Failing_case_is_shrunk_to_the_smallest_one()
    {
        // Własność: lista nie zawiera dwóch liczb ≥ 50. Najmniejszy kontrprzykład: dokładnie [50, 50].
        List<int>? last = null;
        var ex = Assert.Throws<Xunit.Sdk.XunitException>(() => Fuzz.Run("samotest", 200, (d, t) =>
        {
            var list = d.Many(0, 30, 90).Select(_ => d.Next(100)).ToList();
            t.Add(string.Join(" ", list));
            last = list;
            Fuzz.Check(list.Count(x => x >= 50) < 2, "dwie-duze", "są dwie duże liczby");
        }));
        Assert.Contains("dwie-duze", ex.Message);
        Assert.Contains("ziarno:", ex.Message);
        Assert.Contains("\n  50 50\n", ex.Message.ReplaceLineEndings("\n"));
    }

    [Fact]
    public void Snapshot_sees_content_time_mode_links_and_hard_links()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var box = new Sandbox();
        var dir = Path.Combine(box.A, "t");
        Directory.CreateDirectory(Path.Combine(dir, "sub"));
        var f = Path.Combine(dir, "f");
        File.WriteAllText(f, "abc");
        File.SetLastWriteTimeUtc(f, new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        Sys.HardLink(f, Path.Combine(dir, "sub", "twardy"));
        box.Symlink(Path.Combine(dir, "wisi"), "nie-ma");
        Sys.MkFifo(Path.Combine(dir, "fifo"));
        var a = Snap.Take(dir);
        Assert.Equal(5, a.Entries.Count);
        Assert.Equal("f", a.Entries["sub/twardy"].HardGroup);
        Assert.Equal('l', a.Entries["wisi"].Kind);
        Assert.Equal('p', a.Entries["fifo"].Kind);
        Assert.Empty(Snap.Diff(a, Snap.Take(dir)));

        File.SetLastWriteTimeUtc(f, new DateTime(2024, 1, 2, 3, 4, 6, DateTimeKind.Utc));
        Assert.Contains(Snap.Diff(a, Snap.Take(dir)), x => x.Contains("czas"));
        Assert.Empty(Snap.Diff(a, Snap.Take(dir), SnapCompare.Modes | SnapCompare.HardLinks));
        File.Delete(Path.Combine(dir, "sub", "twardy"));
        File.WriteAllText(Path.Combine(dir, "sub", "twardy"), "abc");
        Assert.Contains(Snap.Diff(a, Snap.Take(dir), SnapCompare.HardLinks), x => x.Contains("twarde"));
        Sys.Chmod(f, 0); // plik bez praw: migawka czyta treść i zostawia prawa
        var locked = Snap.Take(dir);
        Assert.Equal(a.Entries["f"].Hash, locked.Entries["f"].Hash);
        Assert.Equal(0, Sys.LStat(f)!.Value.Mode);
    }

    [Fact]
    public void Sandbox_refuses_paths_and_link_targets_outside()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var box = new Sandbox(secondFs: true);
        box.Guard(Path.Combine(box.A, "x"));
        Assert.Throws<InvalidOperationException>(() => box.Guard("/tmp"));
        Assert.Throws<InvalidOperationException>(() => box.Guard(Path.Combine(box.A, "..", "..", "..", "x")));
        Assert.Throws<InvalidOperationException>(() => box.Guard(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
        Assert.Throws<InvalidOperationException>(() => box.Symlink(Path.Combine(box.A, "l"), "/etc/passwd"));
        Assert.Throws<InvalidOperationException>(() => box.Symlink(Path.Combine(box.A, "l"), "../../../x"));
        if (box.B != null)
        {
            box.Guard(Path.Combine(box.B, "x"));
            Assert.NotEqual(Sys.LStat(box.A)!.Value.Dev, Sys.LStat(box.B)!.Value.Dev);
        }
    }

    [Fact]
    public void Tree_generator_is_repeatable()
    {
        if (!OperatingSystem.IsLinux()) return;
        Snap Build(Dice d)
        {
            using var box = new Sandbox();
            new TreeGen(d, box, new Trace(), new TreeOptions()).Fill(box.A);
            return Snap.Take(box.A);
        }
        for (ulong seed = 1; seed <= 20; seed++)
        {
            var d = new Dice(seed);
            var one = Build(d);
            // Cele bezwzględne dowiązań zawierają ścieżkę piaskownicy (inną za każdym razem) - poza porównaniem.
            static bool Real(string diff) => !diff.Contains("cel dowiązania");
            Assert.DoesNotContain(Snap.Diff(one, Build(new Dice(seed))), Real);
            Assert.DoesNotContain(Snap.Diff(one, Build(new Dice(d.Taken))), Real);
        }
    }
}
