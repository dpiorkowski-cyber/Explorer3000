using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

[Collection("SyncState")]
public sealed class SyncVersionsBrowserTests : SyncTestBase
{
    static readonly DateTime T1 = new(2026, 12, 10, 12, 0, 0);
    static readonly DateTime T2 = new(2026, 12, 15, 12, 0, 0);
    static readonly DateTime Now = new(2026, 12, 19, 12, 0, 0);

    /// <summary>Plik z treścią i czasem modyfikacji.</summary>
    static string Put(string path, string text, DateTime modified)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        File.SetLastWriteTime(path, modified);
        return path;
    }

    /// <summary>Wersja w folderze wersji: zawartość zastąpiona o <paramref name="stamp"/>.</summary>
    static string Version(string folder, string rel, DateTime stamp, string text, DateTime modified) =>
        Put(Path.Combine(folder, Path.GetDirectoryName(rel) ?? "", SyncVersions.VersionName(Path.GetFileName(rel), stamp)), text, modified);

    (SyncJob Job, string Src, string Dst, SyncVersionStore Store) Mirror()
    {
        var src = Dir("zrodlo");
        var dst = Dir("kopia");
        var job = Job(src, dst);
        job.Versioning = true;
        var stores = SyncVersionsBrowser.Stores(job, out var remote);
        Assert.Empty(remote);
        var store = stores[0];
        return (job, src, dst, store);
    }

    [Theory]
    [InlineData("plan.xlsx 2026-12-17 153012.xlsx", "plan.xlsx")]
    [InlineData("README 2026-12-17 153012", "README")]
    [InlineData("a.tar.gz 2026-12-17 153012.gz", "a.tar.gz")]
    [InlineData("plan.xlsx 2026-12-17 153012.txt", null)]
    [InlineData("plan.xlsx", null)]
    public void Original_name_from_version_name(string name, string? original) =>
        Assert.Equal(original, SyncVersionsBrowser.OriginalName(name));

    [Fact]
    public void Stores_in_mirror_restore_to_source_by_default()
    {
        var (_, src, dst, store) = Mirror();
        Assert.Equal(Path.Combine(dst, SyncVersions.Name), store.Folder);
        Assert.Equal(dst, store.Root);
        Assert.Equal(src, store.DefaultTarget);
        Assert.Contains(src, store.Targets);
        Assert.Contains(dst, store.Targets);
    }

    [Fact]
    public void Changes_group_versions_by_day_and_lead_to_the_moment_before()
    {
        var (_, _, _, store) = Mirror();
        Version(store.Folder, "a/plan.txt", T1, "1", T1.AddDays(-2));
        Version(store.Folder, "a/plan.txt", T1.AddHours(3), "2", T1.AddDays(-1));
        Version(store.Folder, "a/b/inny.txt", T1.AddMinutes(5), "3", T1.AddDays(-1));
        Version(store.Folder, "c.txt", T2, "4", T1);
        var index = SyncVersionsBrowser.Scan(store);

        Assert.Equal([new SyncChangeDay(T2, 1), new SyncChangeDay(T1, 2)], index.Changes(""));
        Assert.Equal([new SyncChangeDay(T1, 2)], index.Changes("a"));
        Assert.Equal(new DateTime(2026, 12, 10, 11, 59, 0), index.Changes("a")[0].Before);
        Assert.Equal(["", "a", Path.Combine("a", "b")], index.Folders("").OrderBy(f => f));
        Assert.Equal([Path.Combine("a", "b")], index.Folders("B"));
    }

    [Fact]
    public void Version_tells_how_it_differs_from_current_file()
    {
        var v = new SyncVersion("", "", T1, 5000);
        Assert.Equal("ten sam rozmiar", v.Against(5000));
        Assert.Equal("większy o " + Fmt.Size(1000), v.Against(4000));
        Assert.Equal("mniejszy o " + Fmt.Size(3000), v.Against(8000));
        Assert.Equal("", v.Against(null)); // pliku już nie ma
    }

    [Fact]
    public void Remote_sides_are_reported_and_skipped()
    {
        var src = Dir("zrodlo");
        var job = Job(src, "sftp://ja@serwer:22/kopie");
        job.Versioning = true;
        var stores = SyncVersionsBrowser.Stores(job, out var remote);
        Assert.Single(remote);
        var s = Assert.Single(stores);
        Assert.Equal(src, s.Root);
        Assert.Equal(new[] { src }, s.Targets);
    }

    [Fact]
    public void Scan_groups_by_original_path_newest_first()
    {
        var (_, _, _, store) = Mirror();
        Version(store.Folder, Path.Combine("Dok", "a.txt"), T1, "v1", T1.AddDays(-1));
        Version(store.Folder, Path.Combine("Dok", "a.txt"), T2, "v2", T1.AddHours(1));
        Version(store.Folder, "b.txt", T2, "b", T1);
        Put(Path.Combine(store.Folder, "obcy.txt"), "x", T1);
        var index = SyncVersionsBrowser.Scan(store);
        Assert.Equal(2, index.Files.Count);
        var a = index.Files[Path.Combine("Dok", "a.txt")];
        Assert.Equal(new[] { T2, T1 }, a.Select(v => v.Stamp));
        Assert.Equal(2, a[0].Size);
        Assert.Equal(new[] { Path.Combine("Dok", "a.txt") }, index.FilesUnder("Dok"));
        Assert.Single(index.Filter("B.TX"));
        Assert.Equal(3, index.VersionsUnder("").Count());
    }

    [Fact]
    public void Version_at_is_the_earliest_version_stamped_after_t()
    {
        var v1 = new SyncVersion("x1", "a", T1, 1);
        var v2 = new SyncVersion("x2", "a", T2, 1);
        Assert.Same(v1, SyncVersionsBrowser.VersionAt(new[] { v2, v1 }, T1.AddDays(-1)));
        Assert.Same(v2, SyncVersionsBrowser.VersionAt(new[] { v2, v1 }, T1));      // wersja z T1 to stan sprzed T1
        Assert.Same(v2, SyncVersionsBrowser.VersionAt(new[] { v2, v1 }, T1.AddDays(1)));
        Assert.Null(SyncVersionsBrowser.VersionAt(new[] { v2, v1 }, T2.AddSeconds(1))); // potem: bieżący plik
    }

    [Fact]
    public void Restore_moves_current_file_to_versions_first()
    {
        var (_, src, _, store) = Mirror();
        var ver = Version(store.Folder, "a.txt", T1, "stara", T1.AddDays(-1));
        Put(Path.Combine(src, "a.txt"), "nowa", T1.AddDays(1));
        var v = SyncVersionsBrowser.Scan(store).Files["a.txt"][0];

        var restored = SyncVersionsBrowser.Restore(store, v, src, Now);
        Assert.Equal(Path.Combine(src, "a.txt"), restored);
        Assert.Equal("stara", File.ReadAllText(restored!));
        Assert.True(File.Exists(ver)); // wersja zostaje
        var displaced = Path.Combine(store.Folder, SyncVersions.VersionName("a.txt", Now));
        Assert.Equal("nowa", File.ReadAllText(displaced));
        // Drugi raz: na miejscu ta sama zawartość - nic się nie dzieje.
        Assert.Null(SyncVersionsBrowser.Restore(store, v, src, Now.AddMinutes(1)));
        Assert.Equal(2, SyncVersionsBrowser.Scan(store).Files["a.txt"].Count);
    }

    [Fact]
    public void Restore_as_copy_never_overwrites()
    {
        var (_, src, _, store) = Mirror();
        Version(store.Folder, Path.Combine("Dok", "a.txt"), new DateTime(2026, 12, 17, 15, 30, 12), "stara", T1);
        Put(Path.Combine(src, "Dok", "a.txt"), "nowa", T2);
        var v = SyncVersionsBrowser.Scan(store).Files[Path.Combine("Dok", "a.txt")][0];
        var first = SyncVersionsBrowser.RestoreAsCopy(store, v, src);
        var second = SyncVersionsBrowser.RestoreAsCopy(store, v, src);
        Assert.Equal(Path.Combine(src, "Dok", "a (wersja 2026-12-17 1530).txt"), first);
        Assert.Equal(Path.Combine(src, "Dok", "a (wersja 2026-12-17 1530) (2).txt"), second);
        Assert.Equal("nowa", File.ReadAllText(Path.Combine(src, "Dok", "a.txt")));
        Assert.Equal("stara", File.ReadAllText(first));
    }

    [Fact]
    public void Paths_outside_pair_are_refused()
    {
        var (_, src, _, store) = Mirror();
        var outside = Dir("obcy");
        Version(store.Folder, "a.txt", T1, "x", T1);
        var v = SyncVersionsBrowser.Scan(store).Files["a.txt"][0];
        Assert.Throws<IOException>(() => SyncVersionsBrowser.Restore(store, v, outside));
        Assert.Throws<IOException>(() => SyncVersionsBrowser.Restore(store, v with { Relative = Path.Combine("..", "obcy", "a.txt") }, src));
        Assert.Throws<IOException>(() => SyncVersionsBrowser.Restore(store, v with { Path = Path.Combine(outside, "a.txt 2026-12-10 120000.txt") }, src));
        Assert.False(SyncVersionsBrowser.SafeRelative(Path.Combine("a", "..", "b")));
        Assert.False(SyncVersionsBrowser.SafeRelative(Path.GetFullPath("/etc/passwd")));
        Assert.True(SyncVersionsBrowser.SafeRelative(Path.Combine("a", "b.txt")));
        Assert.Equal(0, Count(outside));
    }

    [Fact]
    public void Folder_state_at_t_uses_versions_after_t_and_current_files()
    {
        var (_, src, dst, store) = Mirror();
        var dok = "Dok";
        // a.txt: zawartość „a0” zastąpiona o T1 przez „a1”, „a1” zastąpiona o T2 przez bieżącą „a2”.
        Version(store.Folder, Path.Combine(dok, "a.txt"), T1, "a0", T1.AddDays(-5));
        Version(store.Folder, Path.Combine(dok, "a.txt"), T2, "a1", T1.AddDays(-1));
        Put(Path.Combine(dst, dok, "a.txt"), "a2", T2.AddDays(-1));
        // b.txt: usunięta o T2 (w kopii jej nie ma).
        Version(store.Folder, Path.Combine(dok, "b.txt"), T2, "b", T1.AddDays(-3));
        // c.txt: bez wersji, niezmieniona od dawna.
        Put(Path.Combine(dst, dok, "c.txt"), "c", T1.AddDays(-10));
        // d.txt: powstała po T (w chwili T jej nie było).
        Put(Path.Combine(dst, dok, "d.txt"), "d", Now.AddDays(-1));
        // e.txt: powstała i została usunięta po T.
        Version(store.Folder, Path.Combine(dok, "e.txt"), T2, "e", T1.AddDays(2));
        // Poza folderem.
        Version(store.Folder, "z.txt", T2, "z", T1.AddDays(-3));
        // Źródło: a.txt zmieniony, c.txt zgodny z kopią.
        Put(Path.Combine(src, dok, "a.txt"), "a3", Now);
        Put(Path.Combine(src, dok, "c.txt"), "c", T1.AddDays(-10));

        var at = T1.AddDays(1); // między T1 a T2: a = „a1”, b = „b”, c = „c”
        var index = SyncVersionsBrowser.Scan(store);
        var plan = SyncVersionsBrowser.PlanFolder(index, dok, at, src);
        var kinds = plan.Items.ToDictionary(i => Path.GetFileName(i.Relative), i => i.Kind);
        Assert.Equal(SyncRestoreKind.Restore, kinds["a.txt"]);
        Assert.Equal(SyncRestoreKind.Restore, kinds["b.txt"]);
        Assert.Equal(SyncRestoreKind.Same, kinds["c.txt"]);
        Assert.Equal(SyncRestoreKind.NotYet, kinds["d.txt"]);
        Assert.Equal(SyncRestoreKind.NotYet, kinds["e.txt"]);
        Assert.False(kinds.ContainsKey("z.txt"));
        Assert.Equal((2, 1, 2), (plan.ToRestore, plan.Same, plan.NotYet));

        var result = SyncVersionsBrowser.RestoreFolder(plan, Now);
        Assert.Empty(result.Errors);
        Assert.Equal(2, result.Restored);
        Assert.Equal("a1", File.ReadAllText(Path.Combine(src, dok, "a.txt")));
        Assert.Equal("b", File.ReadAllText(Path.Combine(src, dok, "b.txt")));
        Assert.False(File.Exists(Path.Combine(src, dok, "d.txt")));
        // Bieżący „a3” ze źródła nie zginął: jest wersją.
        Assert.Equal("a3", File.ReadAllText(Path.Combine(store.Folder, dok, SyncVersions.VersionName("a.txt", Now))));

        // Stan sprzed T1 przywrócony do kopii (strony z wersjami): a = „a0”.
        var before = SyncVersionsBrowser.PlanFolder(SyncVersionsBrowser.Scan(store), dok, T1.AddDays(-1), dst);
        SyncVersionsBrowser.RestoreFolder(before, Now.AddMinutes(1));
        Assert.Equal("a0", File.ReadAllText(Path.Combine(dst, dok, "a.txt")));
        Assert.Equal("a2", File.ReadAllText(Path.Combine(store.Folder, dok, SyncVersions.VersionName("a.txt", Now.AddMinutes(1)))));
    }
}
