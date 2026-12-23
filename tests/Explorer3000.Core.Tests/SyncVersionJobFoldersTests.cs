using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

/// <summary>Osobny podfolder na zadanie we wspólnym folderze wersji (decyzja właściciela, punkt 7).</summary>
[Collection("SyncState")]
public sealed class SyncVersionJobFoldersTests : SyncTestBase
{
    static string Put(string path, string text, DateTime? modified = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        File.SetLastWriteTimeUtc(path, modified ?? DateTime.UtcNow.AddHours(-5));
        return path;
    }

    /// <summary>Plik-wersja sprzed <paramref name="daysAgo"/> dni.</summary>
    static string Old(string folder, string name, int daysAgo, string text = "stara wersja") =>
        Put(Path.Combine(folder, SyncVersions.VersionName(name, DateTime.Now.AddDays(-daysAgo))), text);

    static List<string> Contents(string dir) => Directory.Exists(dir)
        ? Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Where(f => SyncVersionsBrowser.OriginalName(Path.GetFileName(f)) != null)
            .Select(File.ReadAllText).ToList()
        : new List<string>();

    static void Save(params SyncJob[] jobs)
    {
        var config = ConfigService.Load();
        config.SyncJobs.Clear();
        config.SyncJobs.AddRange(jobs);
        ConfigService.Save(config);
    }

    SyncJob Versioned(string name, string folder, int keepDays = 30)
    {
        var src = Dir(name + "-zrodlo");
        var dst = Dir(name + "-cel");
        var job = Job(src, dst);
        job.Name = name;
        job.Versioning = true;
        job.VersioningFolder = folder;
        job.VersionKeepDays = keepDays;
        return job;
    }

    /// <summary>Dwa przebiegi: plik skopiowany, potem zastąpiony (stara treść idzie do wersji).</summary>
    static void Replace(SyncJob job, string file, string first, string second)
    {
        var src = job.Pairs[0].Left;
        Put(Path.Combine(src, file), first, DateTime.UtcNow.AddHours(-5));
        Assert.True(Run(SyncEngine.Plan(job, new SyncPlanOptions(Interactive: true))).Ok);
        Put(Path.Combine(src, file), second, DateTime.UtcNow.AddHours(-3));
        Assert.True(Run(SyncEngine.Plan(job, new SyncPlanOptions(Interactive: true))).Ok);
    }

    static SyncVersionIndex[] Indexes(SyncJob job) =>
        SyncVersionsBrowser.Stores(job, out _).Select(s => SyncVersionsBrowser.Scan(s)).ToArray();

    static List<string> Seen(SyncJob job) =>
        Indexes(job).SelectMany(i => i.Files.Values).SelectMany(v => v).Select(v => File.ReadAllText(v.Path)).Distinct().Order().ToList();

    [Fact]
    public void Two_jobs_in_one_folder_get_their_own_subfolders_and_browsers()
    {
        var folder = Dir("wersje");
        var a = Versioned("praca", folder);
        var b = Versioned("dom", folder);
        Save(a, b);

        Replace(a, "plan.txt", "PRACA-1", "PRACA-2 nowsza");
        Replace(b, "plan.txt", "DOM-1", "DOM-2 nowsza");

        var subs = Directory.GetDirectories(folder).Select(Path.GetFileName).Order().ToList();
        Assert.Equal([$"dom ~e3k-{b.Id}", $"praca ~e3k-{a.Id}"], subs);
        Assert.Empty(Directory.GetFiles(folder));
        // Wersje są przenoszone, nie kopiowane: po jednej na zastąpiony plik.
        Assert.Equal(["DOM-1", "PRACA-1"], Contents(folder).Order());
        Assert.Equal(["PRACA-1"], Seen(a));
        Assert.Equal(["DOM-1"], Seen(b));
        var store = Assert.Single(SyncVersionsBrowser.Stores(a, out _));
        Assert.Equal(folder, store.Shown);
        Assert.Equal($"{a.Pairs[0].Right}  ({folder})", store.Label);
    }

    [Fact]
    public void Renamed_job_keeps_its_subfolder_and_versions()
    {
        var folder = Dir("wersje");
        var job = Versioned("stara nazwa", folder);
        Save(job);
        Replace(job, "a.txt", "A-1", "A-2 nowsza");

        job.Name = "nowa/nazwa";
        Save(job);
        Put(Path.Combine(job.Pairs[0].Left, "a.txt"), "A-3 jeszcze nowsza", DateTime.UtcNow.AddHours(-1));
        Thread.Sleep(1100); // data wersji ma dokładność do sekundy
        Assert.True(Run(SyncEngine.Plan(job, new SyncPlanOptions(Interactive: true))).Ok);

        Assert.Equal([$"stara nazwa ~e3k-{job.Id}"], Directory.GetDirectories(folder).Select(Path.GetFileName));
        Assert.Equal(["A-1", "A-2 nowsza"], Seen(job));
    }

    [Theory]
    [InlineData("a:b/c", "a_b_c")]
    [InlineData(".ukryte", "_ukryte")]
    [InlineData("CON", "_CON")]
    [InlineData("  ", "zadanie")]
    public void Job_folder_name_is_safe_and_ends_with_id(string name, string expected)
    {
        var job = new SyncJob { Id = "0123456789ab", Name = name };
        Assert.Equal(expected + " ~e3k-0123456789ab", SyncVersions.JobFolderName(job));
        job.Id = "../dziwne id"; // ręcznie zmieniony plik ustawień
        var folder = SyncVersions.JobFolderName(job);
        Assert.Matches(@"^[^/\\]+ ~e3k-[0-9a-f]{12}$", folder);
        Assert.Matches(@"^[^/\\]+ ~e3k-[0-9a-f]{12}$", SyncVersions.JobFolderName(new SyncJob { Name = new string('x', 300) }));
    }

    [Fact]
    public void Old_layout_of_the_only_job_is_shown_with_new_versions_restorable_and_cleaned()
    {
        var folder = Dir("wersje");
        var job = Versioned("jedno", folder, keepDays: 30);
        Save(job);
        // Układ sprzed podfolderów: wprost w folderze i w podfolderze pary (z czasów dwóch par).
        var old = Old(folder, "dawny.txt", 10, "dawna wersja");
        var pairFolder = Path.Combine(folder, SyncVersions.PairFolderName(job, job.Pairs[0]));
        var inPair = Old(pairFolder, "z-pary.txt", 10, "z podfolderu pary");
        var expired = Old(folder, "przeterminowany.txt", 40);
        var expiredInPair = Old(pairFolder, "przeterminowany2.txt", 40);

        // Przed pierwszym przebiegiem po zmianie: wszystko w jednej pozycji.
        var store = Assert.Single(SyncVersionsBrowser.Stores(job, out _));
        var index = SyncVersionsBrowser.Scan(store);
        Assert.Contains("dawny.txt", index.Files.Keys);
        Assert.Contains("z-pary.txt", index.Files.Keys);

        Replace(job, "dawny.txt", "bieżący 1", "bieżący 2 nowszy");

        Assert.True(File.Exists(old));
        Assert.True(File.Exists(inPair));
        Assert.False(File.Exists(expired), "wersja w starym układzie starsza niż 30 dni miała zniknąć");
        Assert.False(File.Exists(expiredInPair), "wersja w starym podfolderze pary starsza niż 30 dni miała zniknąć");

        store = Assert.Single(SyncVersionsBrowser.Stores(job, out _));
        index = SyncVersionsBrowser.Scan(store);
        Assert.Equal(2, index.Files["dawny.txt"].Count); // nowa i sprzed zmiany razem
        var version = index.Files["dawny.txt"].Single(v => v.Path == old);
        var dst = job.Pairs[0].Right;
        var restored = SyncVersionsBrowser.Restore(store, version, dst);
        Assert.Equal("dawna wersja", File.ReadAllText(restored!));
        // Bieżący plik odłożony do wersji zadania (podfolderu), nie do starego układu.
        Assert.Contains("bieżący 2 nowszy", Contents(Path.Combine(folder, SyncVersions.JobFolderName(job))));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Shared_folder_with_different_retention_cleans_each_job_on_its_own(bool gfs)
    {
        var folder = Dir("wersje");
        var a = Versioned("krotko", folder, keepDays: 7);
        var b = Versioned("dlugo", folder, keepDays: 365);
        a.VersionGfs = gfs;
        a.VersionKeepDaily = 7;
        a.VersionKeepWeekly = 1;
        a.VersionKeepMonthly = 0;
        Save(a, b);
        var mine = Path.Combine(folder, SyncVersions.JobFolderName(a));
        var theirs = Path.Combine(folder, SyncVersions.JobFolderName(b));
        var mineOld = Old(mine, "moje.txt", 40);
        var mineNew = Old(mine, "moje-nowe.txt", 3);
        var theirsOld = Old(theirs, "ich.txt", 40);
        var sharedOld = Old(folder, "wspolny.txt", 40);       // dla „dlugo” jeszcze ważny
        var sharedAncient = Old(folder, "pradawny.txt", 400); // dla nikogo

        Put(Path.Combine(a.Pairs[0].Left, "x.txt"), "x");
        var result = Run(SyncEngine.Plan(a, new SyncPlanOptions(Interactive: true)));

        Assert.True(result.Ok, string.Join("\n", result.Errors));
        Assert.False(File.Exists(mineOld));
        Assert.True(File.Exists(mineNew));
        Assert.True(File.Exists(theirsOld), "sprzątanie jednego zadania ruszyło wersje drugiego");
        Assert.True(File.Exists(sharedOld));
        Assert.False(File.Exists(sharedAncient));
        Assert.Contains(result.Log, l => l.ToString()!.Contains("dlugo", StringComparison.Ordinal));

        // Przeglądarka „krotko”: własne wersje, wspólne jako osobna pozycja, cudzych nie ma.
        var stores = SyncVersionsBrowser.Stores(a, out _);
        Assert.Equal(2, stores.Count);
        Assert.Equal(["moje-nowe.txt"], SyncVersionsBrowser.Scan(stores[0]).Files.Keys);
        Assert.Equal(["wspolny.txt"], SyncVersionsBrowser.Scan(stores[1]).Files.Keys);
        Assert.Contains("sprzed podziału", stores[1].Label);
        var version = SyncVersionsBrowser.Scan(stores[1]).Files["wspolny.txt"][0];
        Put(Path.Combine(a.Pairs[0].Right, "wspolny.txt"), "obecny", DateTime.UtcNow.AddHours(-1));
        SyncVersionsBrowser.Restore(stores[1], version, a.Pairs[0].Right);
        Assert.Contains("obecny", Contents(mine));
    }

    [Fact]
    public void Shared_folder_with_a_job_that_keeps_everything_leaves_old_layout_alone()
    {
        var folder = Dir("wersje");
        var a = Versioned("krotko", folder, keepDays: 7);
        var b = Versioned("bez-konca", folder, keepDays: 0);
        Save(a, b);
        var sharedAncient = Old(folder, "pradawny.txt", 4000);
        var mineOld = Old(Path.Combine(folder, SyncVersions.JobFolderName(a)), "moje.txt", 40);

        Put(Path.Combine(a.Pairs[0].Left, "x.txt"), "x");
        var result = Run(SyncEngine.Plan(a, new SyncPlanOptions(Interactive: true)));

        Assert.True(File.Exists(sharedAncient));
        Assert.False(File.Exists(mineOld));
        Assert.Contains(result.Log, l => l.ToString()!.Contains("bez-konca", StringComparison.Ordinal));
    }

    [Fact]
    public void Size_limit_in_shared_folder_counts_only_own_versions()
    {
        var folder = Dir("wersje");
        var a = Versioned("maly", folder, keepDays: 0);
        a.VersionMaxMB = 1;
        var b = Versioned("duzy", folder);
        Save(a, b);
        var big = new string('x', 800 * 1024);
        var mine = Path.Combine(folder, SyncVersions.JobFolderName(a));
        var older = Old(mine, "raport.txt", 3, big);
        var newer = Old(mine, "raport.txt", 2, big);
        var theirs = Old(Path.Combine(folder, SyncVersions.JobFolderName(b)), "ich.txt", 3, big);

        Put(Path.Combine(a.Pairs[0].Left, "x.txt"), "x");
        Assert.True(Run(SyncEngine.Plan(a, new SyncPlanOptions(Interactive: true))).Ok);

        Assert.False(File.Exists(older));
        Assert.True(File.Exists(newer));
        Assert.True(File.Exists(theirs));
    }

    [Fact]
    public void Recreated_job_sees_and_cleans_versions_of_the_removed_one_but_not_of_strangers()
    {
        var folder = Dir("wersje");
        var first = Versioned("kopia", folder, keepDays: 30);
        Save(first);
        Replace(first, "a.txt", "A-1", "A-2 nowsza");
        var was = Path.Combine(folder, SyncVersions.JobFolderName(first));
        var expired = Old(was, "dawno.txt", 40);
        // Zadanie z innego komputera: ten sam folder wersji, inne foldery.
        var stranger = Versioned("obce", folder, keepDays: 30);
        Save(stranger);
        Replace(stranger, "o.txt", "O-1", "O-2 nowsza");
        var strangerOld = Old(Path.Combine(folder, SyncVersions.JobFolderName(stranger)), "obcy-dawny.txt", 40);

        // To samo zadanie utworzone od nowa (inne id), u nas w ustawieniach tylko ono.
        var again = Job(first.Pairs[0].Left, first.Pairs[0].Right);
        again.Name = "kopia od nowa";
        again.Versioning = true;
        again.VersioningFolder = folder;
        again.VersionKeepDays = 365;
        Save(again);

        var stores = SyncVersionsBrowser.Stores(again, out _);
        Assert.Contains("A-1", Seen(again));
        Assert.DoesNotContain("O-1", Seen(again));
        Assert.Contains(stores, s => s.Label.Contains("kopia", StringComparison.Ordinal) && s.Note != null);

        Put(Path.Combine(again.Pairs[0].Left, "x.txt"), "x");
        Assert.True(Run(SyncEngine.Plan(again, new SyncPlanOptions(Interactive: true))).Ok);

        Assert.False(File.Exists(expired), "po usuniętym zadaniu obowiązują jego zasady (30 dni)");
        Assert.Contains("A-1", Contents(was));
        Assert.True(File.Exists(strangerOld), "wersje zadania z innego komputera nie mogą być sprzątane przez nasze");
    }

    [Fact]
    public void Default_folder_shared_by_two_jobs_to_one_target_is_split_too()
    {
        var dst = Dir("cel");
        var a = Job(Dir("z1"), dst, SyncMode.Update);
        var b = Job(Dir("z2"), dst, SyncMode.Update);
        a.Name = "jeden";
        b.Name = "drugi";
        a.Versioning = b.Versioning = true;
        Save(a, b);
        var versions = Path.Combine(dst, SyncVersions.Name);

        Replace(a, "a.txt", "A-1", "A-2 nowsza");
        Replace(b, "b.txt", "B-1", "B-2 nowsza");

        Assert.Equal(["drugi ~e3k-" + b.Id, "jeden ~e3k-" + a.Id], Directory.GetDirectories(versions).Select(Path.GetFileName).Order());
        Assert.Equal(["A-1"], Seen(a));
        Assert.Equal(["B-1"], Seen(b));

        // Drugie zadanie usunięte: pierwsze zostaje przy swoim podfolderze, a tamte wersje (ten sam cel) są osobno.
        Save(a);
        var stores = SyncVersionsBrowser.Stores(a, out _);
        Assert.Equal(["a.txt"], SyncVersionsBrowser.Scan(stores[0]).Files.Keys);
        Assert.Contains(stores, s => s.Note?.Contains("drugi", StringComparison.Ordinal) == true);
        Assert.Equal(Path.Combine(versions, SyncVersions.JobFolderName(a)), SyncVersions.FolderFor(a, a.Pairs[0], dst, [a]));
    }

    [Fact]
    public void Default_folder_of_one_job_stays_flat()
    {
        var job = Job(Dir("zrodlo"), Dir("cel"));
        job.Versioning = true;
        Save(job);
        Replace(job, "a.txt", "A-1", "A-2 nowsza");
        var versions = Path.Combine(job.Pairs[0].Right, SyncVersions.Name);
        Assert.Empty(Directory.GetDirectories(versions));
        Assert.Single(Directory.GetFiles(versions));
    }

    [Fact]
    public void Versions_stay_visible_once_when_the_number_of_pairs_changes()
    {
        var folder = Dir("wersje");
        var job = Versioned("pary", folder);
        Save(job);
        var first = job.Pairs[0];
        var own = Path.Combine(folder, SyncVersions.JobFolderName(job));
        Old(own, "z-jednej.txt", 3);
        var second = new SyncPair { Left = Dir("z2"), Right = Dir("c2") };
        job.Pairs.Add(second);
        Old(Path.Combine(own, SyncVersions.PairFolderName(job, first)), "z-dwoch.txt", 2);
        Save(job);

        // Dwie pary: każda ma swój podfolder, a to sprzed dodania drugiej jest osobno.
        var files = Indexes(job).SelectMany(i => i.Files.Keys).Order().ToList();
        Assert.Equal(["z-dwoch.txt", "z-jednej.txt"], files);

        // Z powrotem jedna: razem, każda wersja raz i pod nazwą bez podfolderu pary.
        job.Pairs.Remove(second);
        Save(job);
        var index = SyncVersionsBrowser.Scan(Assert.Single(SyncVersionsBrowser.Stores(job, out _)));
        Assert.Equal(["z-dwoch.txt", "z-jednej.txt"], index.Files.Keys.Order());
        Assert.Equal(2, index.Count);
    }

    [Fact]
    public void Horizon_is_the_oldest_date_any_rule_could_keep()
    {
        var now = new DateTime(2026, 12, 22, 12, 0, 0);
        Assert.Equal(now.AddDays(-30), SyncVersions.Horizon(new SyncJob { VersionKeepDays = 30 }, now));
        Assert.Null(SyncVersions.Horizon(new SyncJob { VersionKeepDays = 0, VersionMaxMB = 5 }, now));
        var gfs = new SyncJob { VersionGfs = true, VersionKeepDaily = 7, VersionKeepWeekly = 4, VersionKeepMonthly = 6 };
        Assert.Equal(new DateTime(2026, 7, 1), SyncVersions.Horizon(gfs, now));
        gfs.VersionKeepMonthly = 0;
        Assert.Equal(new DateTime(2026, 11, 30), SyncVersions.Horizon(gfs, now));
    }
}
