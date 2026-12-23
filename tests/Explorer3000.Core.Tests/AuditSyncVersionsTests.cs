using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Audyt 2026-12: wersjonowanie w synchronizacji. Testy padały przed poprawką.
/// </summary>
[Collection("SyncState")]
public sealed class AuditSyncVersionsTests : SyncTestBase
{
    static bool Linux => OperatingSystem.IsLinux() && Environment.UserName != "root";

    static SyncPlan P(SyncJob job) =>
        SyncEngine.Plan(job, new SyncPlanOptions(Interactive: true, Overrides: SyncOverride.DeleteThreshold));

    static string Mk(string root, string rel, string content = "x", DateTime? time = null)
    {
        var p = Path.Combine(root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, content);
        File.SetLastWriteTimeUtc(p, time ?? DateTime.UtcNow.AddHours(-1));
        return p;
    }

    static List<string> Contents(string dir) => Directory.Exists(dir)
        ? Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Select(File.ReadAllText).ToList()
        : new List<string>();

    // ------------------------------------------------------------------ Z2

    [Fact]
    public void Z2_Deleting_folder_with_symlink_must_not_move_files_from_outside_the_pair()
    {
        if (!Linux) return;
        string l = Path.Combine(Root, "L"), r = Path.Combine(Root, "R"), outside = Path.Combine(Root, "poza-para");
        Mk(l, "zostaje.txt");
        Mk(r, "zostaje.txt");
        File.SetLastWriteTimeUtc(Path.Combine(r, "zostaje.txt"), File.GetLastWriteTimeUtc(Path.Combine(l, "zostaje.txt")));
        Mk(r, "stary/a.txt", "A");
        var important = Mk(outside, "wazne.txt", "dane spoza pary");
        Directory.CreateSymbolicLink(Path.Combine(r, "stary", "skrot"), outside); // dowiązanie do folderu poza parą
        var job = Job(l, r);
        job.Versioning = true;

        var result = SyncEngine.Execute(P(job), new DeletingTrash());

        Assert.True(File.Exists(important),
            "Usunięcie folderu „stary” (z dowiązaniem w środku) do folderu wersji przeniosło pliki z folderu, na który wskazuje dowiązanie: " +
            "poza-para/wazne.txt zniknął z miejsca i leży teraz w folderze wersji (retencja go kiedyś usunie). " +
            $"Usunięto: {result.Deleted}, błędy: {string.Join("; ", result.Errors)}");
    }

    // ------------------------------------------------------------------ Z5

    [Fact]
    public void Z5_Size_limit_must_not_delete_versions_made_in_this_run()
    {
        string l = Path.Combine(Root, "L"), r = Path.Combine(Root, "R");
        Mk(l, "zostaje.txt");
        var big = Mk(r, "projekt.bin", "x");
        File.WriteAllBytes(big, new byte[2 * 1024 * 1024]); // 2 MB, usuwany z celu (nie ma go w źródle)
        var job = Job(l, r);
        job.Versioning = true;
        job.VersionMaxMB = 1; // limit folderu wersji: 1 MB

        var result = SyncEngine.Execute(P(job), new DeletingTrash());

        Assert.False(File.Exists(big));
        var versions = Path.Combine(r, SyncVersions.Name);
        bool saved = Directory.Exists(versions) && Directory.GetFiles(versions, "projekt.bin*", SearchOption.AllDirectories).Length == 1;
        Assert.True(saved || !result.Ok,
            "Plik usunięty z celu miał trafić do folderu wersji (dziennik: „" + string.Join(" | ", result.Log.Select(e => e.Action)) +
            "”), a limit rozmiaru wersji usunął go trwale w tym samym przebiegu - bez błędu i bez wpisu w dzienniku.");
    }

    // ------------------------------------------------------------------ Z6

    [Fact]
    public void Z6_Shared_versions_folder_keeps_versions_of_files_from_different_pairs_apart()
    {
        string l1 = Path.Combine(Root, "praca", "L"), r1 = Path.Combine(Root, "praca", "R");
        string l2 = Path.Combine(Root, "dom", "L"), r2 = Path.Combine(Root, "dom", "R");
        var v = Path.Combine(Root, "wersje");
        Mk(l1, "plan.txt", "PRACA-1", DateTime.UtcNow.AddHours(-5));
        Mk(l2, "plan.txt", "DOM-1", DateTime.UtcNow.AddHours(-5));
        var job = new SyncJob
        {
            Name = "dwie pary",
            Mode = SyncMode.Mirror,
            Pairs = { new SyncPair { Left = l1, Right = r1 }, new SyncPair { Left = l2, Right = r2 } },
            Versioning = true,
            VersioningFolder = v, // jeden folder wersji dla zadania (tak importuje się też zadania FreeFileSync)
            VersionGfs = true,    // domyślna retencja 7 / 4 / 6
        };
        Assert.Null(SyncVersions.Problem(job)); // okno zadania przyjmuje takie ustawienie
        Assert.True(SyncEngine.Execute(P(job), new DeletingTrash()).Ok);

        Mk(l1, "plan.txt", "PRACA-2 nowsza", DateTime.UtcNow.AddHours(-3));
        Assert.True(SyncEngine.Execute(P(job), new DeletingTrash()).Ok);
        Assert.Contains("PRACA-1", Contents(v)); // stara wersja pliku z pary 1 jest w folderze wersji

        Thread.Sleep(1100); // następny przebieg w innej sekundzie (data wersji ma dokładność do sekundy)
        Mk(l2, "plan.txt", "DOM-2 nowsza", DateTime.UtcNow.AddHours(-2));
        Assert.True(SyncEngine.Execute(P(job), new DeletingTrash()).Ok);

        var kept = Contents(v);
        Assert.Contains("DOM-1", kept);
        Assert.True(kept.Contains("PRACA-1"),
            "Wersja pliku praca/plan.txt zniknęła z folderu wersji: plik dom/plan.txt z drugiej pary ma tę samą ścieżkę względną, " +
            "więc retencja („najnowsza wersja pliku z każdego dnia”) uznała je za wersje jednego pliku. Zostało: " + string.Join(", ", kept));
    }

    [Fact]
    public void Z2_Folder_with_symlink_stays_when_recycled_to_versions()
    {
        if (!Linux) return;
        string r = Path.Combine(Root, "R"), outside = Path.Combine(Root, "poza-para");
        Mk(r, "stary/a.txt", "A");
        var important = Mk(outside, "wazne.txt", "dane spoza pary");
        Directory.CreateSymbolicLink(Path.Combine(r, "stary", "skrot"), outside); // np. powstało po analizie
        var trash = new SyncVersions.Trash([(r, Path.Combine(r, SyncVersions.Name))], DateTime.Now);

        var errors = trash.Recycle([Path.Combine(r, "stary")]);

        Assert.Single(errors);
        Assert.True(File.Exists(important));
        Assert.True(Directory.Exists(Path.Combine(r, "stary", "skrot")));
        Assert.False(File.Exists(Path.Combine(r, "stary", "a.txt"))); // zwykły plik trafił do wersji
    }

    // ------------------------------------------------------------------ Z17

    [Fact]
    public void Z17_Retention_does_not_follow_links_out_of_the_versions_folder()
    {
        if (!Linux) return;
        string versions = Path.Combine(Root, "wersje"), outside = Path.Combine(Root, "poza");
        var old = DateTime.Now.AddDays(-90);
        var mine = Mk(outside, SyncVersions.VersionName("plan.txt", old), "cudze");
        var emptyDir = Directory.CreateDirectory(Path.Combine(outside, "pusty")).FullName;
        Directory.CreateDirectory(versions);
        Directory.CreateSymbolicLink(Path.Combine(versions, "skrot"), outside);

        SyncVersions.Clean(versions, 30, removeEmptyRoot: false);

        Assert.True(File.Exists(mine), "retencja usunęła plik spoza folderu wersji (przez dowiązanie)");
        Assert.True(Directory.Exists(emptyDir), "retencja usunęła pusty folder spoza folderu wersji");
    }

    [Theory]
    [InlineData("Zrzut ekranu 2026-01-05 101500.png")]
    [InlineData("kopia 2026-01-05 101500.tar.gz")]
    public void Z17_Retention_keeps_files_that_only_look_dated(string name)
    {
        var folder = Path.Combine(Root, "wersje"); // ktoś wskazał folder, w którym ma też własne pliki
        var mine = Mk(folder, name, "moje");

        SyncVersions.Clean(folder, 30, removeEmptyRoot: false, now: new DateTime(2026, 12, 1));

        Assert.True(File.Exists(mine));
    }

    [Fact]
    public void Z5_Size_limit_removes_extra_versions_before_the_only_one()
    {
        long mb = 1024 * 1024;
        var now = new DateTime(2026, 12, 20, 12, 0, 0);
        static SyncVersions.Entry V(string key, DateTime stamp, long size) => new($"{key} {stamp:O}", key, stamp, size);
        var only = V("usuniety", now.AddDays(-9), mb);          // jedyna wersja usuniętego pliku - najstarsza w folderze
        var older = V("raport", now.AddDays(-5), mb);
        var newer = V("raport", now.AddDays(-1), mb);
        var job = new SyncJob { VersionKeepDays = 0, VersionMaxMB = 2 };
        Assert.Equal([older.Path], SyncVersions.ToDelete([only, older, newer], job, now));
    }

    [Fact]
    public void Z18_Gfs_with_all_counts_zero_does_not_delete_everything()
    {
        var now = new DateTime(2026, 12, 20, 12, 0, 0);
        var v = new SyncVersions.Entry("a", "a", now.AddDays(-1), 1);
        var job = new SyncJob { VersionGfs = true, VersionKeepDaily = 0, VersionKeepWeekly = 0, VersionKeepMonthly = 0 };
        Assert.Empty(SyncVersions.ToDelete([v], job, now));
    }

    [Fact]
    public void Z6_Browser_shows_each_pair_of_a_shared_folder_and_restores_into_that_pair()
    {
        string l1 = Path.Combine(Root, "praca", "L"), r1 = Path.Combine(Root, "praca", "R");
        string l2 = Path.Combine(Root, "dom", "L"), r2 = Path.Combine(Root, "dom", "R");
        var v = Path.Combine(Root, "wersje");
        Mk(l1, "plan.txt", "PRACA-1", DateTime.UtcNow.AddHours(-5));
        Mk(l2, "plan.txt", "DOM-1", DateTime.UtcNow.AddHours(-5));
        var old = Mk(v, SyncVersions.VersionName("sprzed.txt", DateTime.Now.AddDays(-1)), "stary układ");
        var job = new SyncJob
        {
            Mode = SyncMode.Mirror,
            Pairs = { new SyncPair { Left = l1, Right = r1 }, new SyncPair { Left = l2, Right = r2 } },
            Versioning = true,
            VersioningFolder = v,
        };
        Assert.True(SyncEngine.Execute(P(job), new DeletingTrash()).Ok);
        Mk(l1, "plan.txt", "PRACA-2 nowsza", DateTime.UtcNow.AddHours(-3));
        Mk(l2, "plan.txt", "DOM-2 nowsza", DateTime.UtcNow.AddHours(-3));
        Assert.True(SyncEngine.Execute(P(job), new DeletingTrash()).Ok);

        var stores = SyncVersionsBrowser.Stores(job, out _);

        Assert.Equal(3, stores.Count); // dwie pary i to, co leżało w korzeniu przed podfolderami
        var home = stores.Single(s => s.DefaultTarget == l2 && s.Folder != v);
        var index = SyncVersionsBrowser.Scan(home);
        var version = Assert.Single(index.Files["plan.txt"]);
        Assert.Equal("DOM-1", File.ReadAllText(version.Path));
        var legacy = SyncVersionsBrowser.Scan(stores.Single(s => s.Folder == v));
        Assert.Equal(["sprzed.txt"], legacy.Files.Keys);

        SyncVersionsBrowser.Restore(home, version, l2);
        Assert.Equal("DOM-1", File.ReadAllText(Path.Combine(l2, "plan.txt")));
        Assert.Equal("PRACA-2 nowsza", File.ReadAllText(Path.Combine(l1, "plan.txt")));
        Assert.True(File.Exists(old));
    }

    [Theory]
    [InlineData(365, false, true)] // inne zadanie chce trzymać dłużej - nasze sprzątanie usunęłoby jego wersje
    [InlineData(7, true, true)]    // ta sama retencja po dniach - wolno sprzątać
    [InlineData(365, false, false)] // dwa zadania do tego samego celu, wersje w domyślnym podfolderze
    public void Z19_Retention_in_a_versions_folder_shared_with_another_job_never_beats_that_jobs_retention(int theirDays, bool cleaned, bool customFolder)
    {
        var src = Dir("zrodlo", 2);
        var dst = Dir("cel", 2);
        var folder = customFolder ? Dir("wersje") : Dir(Path.Combine("cel", SyncVersions.Name));
        var theirs = Path.Combine(folder, SyncVersions.VersionName("ich plik.txt", DateTime.Now.AddDays(-30)));
        File.WriteAllText(theirs, "jedyna wersja");
        var job = Job(src, dst);
        job.Versioning = true;
        job.VersioningFolder = customFolder ? folder : null;
        job.VersionKeepDays = 7;
        var other = Job(Dir("ich zrodlo"), customFolder ? Dir("ich cel") : dst);
        other.Name = "drugie";
        other.Versioning = true;
        other.VersioningFolder = job.VersioningFolder;
        other.VersionKeepDays = theirDays;
        var config = ConfigService.Load();
        config.SyncJobs.AddRange([job, other]);
        ConfigService.Save(config);
        File.WriteAllText(Path.Combine(src, "plik000.txt"), "nowsza, dłuższa treść");

        var result = Run(SyncEngine.Plan(job, new SyncPlanOptions(Interactive: true)));

        Assert.True(result.Ok, string.Join("\n", result.Errors));
        Assert.Equal(cleaned, !File.Exists(theirs));
        Assert.Equal(!cleaned, result.Log.Any(l => l.ToString()!.Contains("drugie", StringComparison.Ordinal)));
    }
}
