using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>Odzyskane testy porównania folderów (cmptest).</summary>
public sealed class RecoveredFolderCompareTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("e3cmp-").FullName;
    readonly string L, R;
    static readonly DateTime T0 = new(2024, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    public RecoveredFolderCompareTests()
    {
        L = Path.Combine(_root, "L");
        R = Path.Combine(_root, "R");
        F(L, "same.txt", "abc", T0); F(R, "same.txt", "abc", T0);
        F(L, "size.txt", "abc", T0); F(R, "size.txt", "abcd", T0);
        F(L, "tol.txt", "abc", T0); F(R, "tol.txt", "abc", T0.AddSeconds(1.5));
        F(L, "datesame.txt", "abc", T0); F(R, "datesame.txt", "abc", T0.AddSeconds(10));
        F(L, "datediff.txt", "abc", T0); F(R, "datediff.txt", "xyz", T0.AddSeconds(10));
        F(L, "onlyL.txt", "1", T0); F(R, "onlyR.txt", "22", T0);
        F(L, "onlyLdir/a.bin", "12345", T0); F(L, "onlyLdir/sub/b.bin", "123", T0);
        F(L, "mix", "file", T0); F(R, "mix/inner.txt", "x", T0);
        F(L, "deep/x/y.txt", "1", T0); F(R, "deep/x/y.txt", "22", T0); // inny rozmiar (ten sam rozmiar i data = „takie same” bez porównania treści)
        F(L, "equal/z.txt", "1", T0); F(R, "equal/z.txt", "1", T0);
        F(_root, "target/hidden.txt", "should not be visited", T0);
        Directory.CreateSymbolicLink(Path.Combine(L, "link"), Path.Combine(_root, "target"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    static void F(string dir, string rel, string content, DateTime mtime)
    {
        var p = Path.Combine(dir, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, content);
        File.SetLastWriteTimeUtc(p, mtime);
    }

    static CompareRow Row(CompareResult r, string rel) => r.Rows.Single(x => x.Relative == rel.Replace('/', Path.DirectorySeparatorChar));

    [Fact]
    public void Quick_compare_states_rows_and_counts()
    {
        int reports = 0;
        var res = FolderCompare.Compare(L, R, deep: false, new InlineProgress<CompareProgress>(_ => reports++));
        Assert.Equal(CompareState.Same, Row(res, "same.txt").State);
        Assert.Equal(CompareState.Different, Row(res, "size.txt").State);
        Assert.Equal(CompareState.Same, Row(res, "tol.txt").State); // tolerancja 2 s
        Assert.Equal(CompareState.Different, Row(res, "datesame.txt").State);
        Assert.Equal(CompareState.OnlyLeft, Row(res, "onlyL.txt").State);
        Assert.Null(Row(res, "onlyL.txt").RightSize);
        Assert.Equal(CompareState.OnlyRight, Row(res, "onlyR.txt").State);
        Assert.Equal(2, Row(res, "onlyR.txt").RightSize);
        var od = Row(res, "onlyLdir");
        Assert.Equal(CompareState.OnlyLeft, od.State);
        Assert.True(od.IsDirectory);
        Assert.Equal(8, od.LeftSize);
        Assert.DoesNotContain(res.Rows, x => x.Relative.StartsWith("onlyLdir" + Path.DirectorySeparatorChar));
        Assert.Equal(CompareState.Different, Row(res, "mix").State);
        Assert.NotNull(Row(res, "mix").Note);
        Assert.Equal(CompareState.Different, Row(res, "deep").State);
        Assert.True(Row(res, "deep").IsContainer);
        Assert.Equal(CompareState.Different, Row(res, "deep/x/y.txt").State);
        Assert.Equal(CompareState.Same, Row(res, "equal").State);
        Assert.DoesNotContain(res.Rows, x => x.Relative.StartsWith("link")); // dowiązanie pominięte
        Assert.True(reports > 0);
        Assert.Equal(2, res.Count(CompareState.OnlyLeft));
        Assert.Equal(1, res.Count(CompareState.OnlyRight));
        Assert.False(res.Identical);
    }

    [Fact]
    public void Deep_compare_checks_content_of_files_with_different_dates()
    {
        var deep = FolderCompare.Compare(L, R, deep: true);
        Assert.Equal(CompareState.Same, Row(deep, "datesame.txt").State);
        Assert.Equal(CompareState.Different, Row(deep, "datediff.txt").State);
        Assert.Equal(2, deep.DeepChecked);
        Assert.True(FolderCompare.Compare(Path.Combine(L, "equal"), Path.Combine(R, "equal")).Identical);
    }

    [Fact]
    public void Cancelled_compare_throws()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => FolderCompare.Compare(L, R, true, null, cts.Token));
    }

    [Fact]
    public void Two_files_compare()
    {
        var big1 = Path.Combine(_root, "big1.bin"); var big2 = Path.Combine(_root, "big2.bin");
        var data = new byte[3 << 20];
        new Random(1).NextBytes(data);
        File.WriteAllBytes(big1, data);
        data[^1] ^= 1;
        File.WriteAllBytes(big2, data);
        var fr = FolderCompare.Compare(big1, big2);
        Assert.True(fr.AreFiles);
        Assert.Equal(CompareState.Different, fr.Rows[0].State); // ten sam rozmiar, inny ostatni bajt
        Assert.Equal(CompareState.Same, FolderCompare.Compare(Path.Combine(L, "same.txt"), Path.Combine(L, "tol.txt")).Rows[0].State);
        Assert.Equal("Inny rozmiar", FolderCompare.Compare(Path.Combine(L, "same.txt"), Path.Combine(R, "size.txt")).Rows[0].Note);
    }
}
