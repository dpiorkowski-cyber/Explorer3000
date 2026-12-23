using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Nazwa dłuższa niż ok. 230 bajtów mieści się na dysku, ale „nazwa + data.ext” w folderze wersji już nie: wersja i tak
/// ma powstać, a przeglądarka, przywracanie i retencja mają ją widzieć pod prawdziwą nazwą.
/// </summary>
[Collection("SyncState")]
public sealed class AuditSyncLongNameTests : SyncTestBase
{
    static SyncPlan P(SyncJob job) =>
        SyncEngine.Plan(job, new SyncPlanOptions(Interactive: true, Overrides: SyncOverride.DeleteThreshold));

    static void Put(string path, string content, int hoursAgo)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(-hoursAgo));
    }

    public static TheoryData<string> LongNames => new()
    {
        new string('ż', 118) + ".txt",                  // 240 bajtów, 122 znaki
        new string('a', 251) + ".txt",                  // 255 bajtów: tyle, ile się da
        new string('b', 245),                           // bez rozszerzenia
        new string('c', 100) + "." + new string('d', 150), // „rozszerzenie” dłuższe niż zmieści się dwa razy
        "x" + string.Concat(Enumerable.Repeat("📷", 62)) + ".jpg", // pary zastępcze na granicy cięcia
    };

    [Theory]
    [MemberData(nameof(LongNames))]
    public void Long_name_goes_to_versions_and_comes_back_under_its_name(string name)
    {
        if (OperatingSystem.IsWindows()) return;
        string l = Path.Combine(Root, "L"), r = Path.Combine(Root, "R");
        var rel = Path.Combine("sub", name);
        Put(Path.Combine(l, rel), "nowa treść", 1);
        Put(Path.Combine(r, rel), "stara", 5);
        Put(Path.Combine(r, "sub", "usuwany-" + name[^Math.Min(name.Length, 4)..]), "u", 5);
        var job = Job(l, r);
        job.Versioning = true;

        var result = SyncEngine.Execute(P(job), new DeletingTrash());

        Assert.Empty(result.Errors);
        Assert.Equal("nowa treść", File.ReadAllText(Path.Combine(r, rel)));
        var store = Assert.Single(SyncVersionsBrowser.Stores(job, out _), s => s.Folder == Path.Combine(r, SyncVersions.Name));
        var index = SyncVersionsBrowser.Scan(store);
        var version = Assert.Single(index.Files[rel]);
        Assert.Equal("stara", File.ReadAllText(version.Path));
        Assert.Contains(SyncVersions.List(store.Folder), e => e.Key == rel);

        var copy = SyncVersionsBrowser.RestoreAsCopy(store, version, r);
        Assert.Equal("stara", File.ReadAllText(copy));
        File.Delete(copy);
        Assert.Equal(Path.Combine(r, rel), SyncVersionsBrowser.Restore(store, version, r, DateTime.Now.AddMinutes(1)));
        Assert.Equal("stara", File.ReadAllText(Path.Combine(r, rel)));
        // Zastąpiony przy przywracaniu plik też trafił do wersji.
        Assert.Equal(2, SyncVersionsBrowser.Scan(store).Files[rel].Count);

        // Retencja: po terminie znikają razem z pustymi folderami.
        SyncVersions.Clean(store.Folder, 1, removeEmptyRoot: true, now: DateTime.Now.AddDays(3));
        Assert.False(Directory.Exists(store.Folder));
    }

    [Fact]
    public void Ordinary_names_and_real_folders_with_the_marker_are_read_as_before()
    {
        var stamp = new DateTime(2026, 12, 17, 15, 30, 12);
        Assert.Equal(("", "plan.xlsx 2026-12-17 153012.xlsx"), SyncVersions.VersionPlace("plan.xlsx", stamp));
        var (folder, file) = SyncVersions.VersionPlace(new string('a', 251) + ".txt", stamp);
        Assert.NotEqual("", folder);
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(folder) <= 255 && System.Text.Encoding.UTF8.GetByteCount(file) <= 255);
        // Zwykły folder o nazwie z tym dopiskiem (krótki): to nie jest podzielona nazwa.
        var real = Path.Combine("krotki" + SyncVersions.LongMarker, "plik.txt 2026-12-17 153012.txt");
        Assert.Equal(Path.Combine("krotki" + SyncVersions.LongMarker, "plik.txt"), SyncVersions.KeyOf(real));
    }
}
