using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

/// <summary>Kosz, który zapamiętuje, co dostał (i usuwa jak <see cref="DeletingTrash"/>).</summary>
sealed class AuditRecordingTrash : ISyncTrash
{
    public readonly List<string> Paths = new();
    public IReadOnlyDictionary<string, string> Recycle(IReadOnlyList<string> paths)
    {
        foreach (var p in paths)
        {
            Paths.Add(p);
            if (Directory.Exists(p)) Directory.Delete(p, true);
            else if (File.Exists(p)) File.Delete(p);
        }
        return new Dictionary<string, string>();
    }
}

/// <summary>
/// Audyt 2026-12: silnik synchronizacji folderów. Każdy test opisuje błąd
/// potwierdzony w kodzie z gałęzi feat/v1.5 i padał przed poprawką. Numer w nazwie = numer znaleziska w raporcie audytu.
/// </summary>
[Collection("SyncState")]
public sealed class AuditSyncEngineTests : SyncTestBase
{
    static bool Linux => OperatingSystem.IsLinux() && Environment.UserName != "root";
    const UnixFileMode Rwx = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    static string Mk(string root, string rel, string content = "x")
    {
        var p = Path.Combine(root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, content);
        File.SetLastWriteTimeUtc(p, DateTime.UtcNow.AddHours(-1));
        return p;
    }

    /// <summary>Źródło: 40 plików w korzeniu i podfolder „zdjecia” z 3 plikami (3 z 43 = 7%, poniżej limitu usuwania 20%).</summary>
    (string Src, string Sub, string Dst, SyncJob Job) SyncedPair(SyncMode mode)
    {
        var src = Dir("zrodlo", 40);
        var sub = Path.Combine(src, "zdjecia");
        for (int i = 0; i < 3; i++) Mk(sub, $"foto{i}.jpg", "obraz " + i);
        var dst = Dir("cel");
        var job = Job(src, dst, mode);
        var first = Run(SyncEngine.Plan(job, new SyncPlanOptions(Interactive: true)));
        Assert.True(first.Ok, string.Join("\n", first.Errors));
        Assert.Equal(43, Count(dst));
        return (src, sub, dst, job);
    }

    // ------------------------------------------------------------------ Z1

    [Fact]
    public void Z1_Mirror_unreadable_source_subfolder_must_not_delete_its_copy()
    {
        if (!Linux) return;
        var (_, sub, dst, job) = SyncedPair(SyncMode.Mirror);
        File.SetUnixFileMode(sub, UnixFileMode.None); // folder nie do odczytania (uprawnienia, błąd dysku, zerwany montaż)
        try
        {
            var plan = SyncEngine.Plan(job, SyncPlanOptions.Unattended);
            Assert.NotEmpty(plan.Pairs[0].ScanErrors); // silnik wie, że nie odczytał folderu
            var deletes = plan.All.Where(a => a.IsDelete).Select(a => a.Relative).ToList();
            var result = Run(plan);
            Assert.True(Count(Path.Combine(dst, "zdjecia")) == 3,
                "Folder źródłowy „zdjecia” nie dał się odczytać, a synchronizacja lustrzana usunęła jego kopię z celu. " +
                $"Zaplanowane usunięcia: {string.Join(", ", deletes)}; usunięto: {result.Deleted}.");
        }
        finally { File.SetUnixFileMode(sub, Rwx); }
    }

    [Fact]
    public void Z1_TwoWay_unreadable_subfolder_must_not_delete_files_on_the_other_side()
    {
        if (!Linux) return;
        var (_, sub, dst, job) = SyncedPair(SyncMode.TwoWay);
        File.SetUnixFileMode(sub, UnixFileMode.None);
        try
        {
            var plan = SyncEngine.Plan(job, SyncPlanOptions.Unattended);
            Assert.NotEmpty(plan.Pairs[0].ScanErrors);
            var deletes = plan.All.Where(a => a.IsDelete).Select(a => a.Relative).ToList();
            var result = Run(plan);
            Assert.True(Count(Path.Combine(dst, "zdjecia")) == 3,
                "Lewy folder „zdjecia” nie dał się odczytać, a synchronizacja obustronna uznała jego pliki za usunięte i usunęła je po prawej. " +
                $"Zaplanowane usunięcia: {string.Join(", ", deletes)}; usunięto: {result.Deleted}.");
        }
        finally { File.SetUnixFileMode(sub, Rwx); }
    }

    [Fact]
    public void Z1_Preview_must_not_claim_unreadable_items_are_only_skipped()
    {
        if (!Linux) return;
        var (_, sub, _, job) = SyncedPair(SyncMode.Mirror);
        File.SetUnixFileMode(sub, UnixFileMode.None);
        try
        {
            var plan = SyncEngine.Plan(job, new SyncPlanOptions(Interactive: true));
            var deletesUnderUnreadable = plan.All.Count(a => a.IsDelete && a.Relative.StartsWith("zdjecia", StringComparison.Ordinal));
            var summary = string.Join("\n", SyncPreview.Describe(plan).Select(l => l.Text));
            Assert.True(deletesUnderUnreadable == 0 || !summary.Contains("zostaną pominięte", StringComparison.Ordinal),
                $"Podgląd mówi „…nie udało się odczytać … - zostaną pominięte”, a plan usuwa {deletesUnderUnreadable} elementów z nieodczytanego folderu:\n{summary}");
        }
        finally { File.SetUnixFileMode(sub, Rwx); }
    }

    // ------------------------------------------------------------------ Z9

    [Fact]
    public void Z9_File_that_appeared_on_target_after_analysis_is_not_destroyed_without_trash()
    {
        var src = Dir("zrodlo");
        Mk(src, "notatka.txt", "wersja z lewej");
        var dst = Dir("cel");
        var job = Job(src, dst, SyncMode.TwoWay);
        var plan = SyncEngine.Plan(job, new SyncPlanOptions(Interactive: true)); // okno podglądu jest otwarte…
        Assert.Contains(plan.All, a => a.Kind == SyncActionKind.CopyToRight && !a.Overwrite);

        // …a w tym czasie po prawej powstaje plik o tej samej nazwie (inny program, drugi komputer, sam użytkownik).
        var other = Mk(dst, "notatka.txt", "wersja z prawej - jedyna kopia");
        var trash = new AuditRecordingTrash();
        var result = SyncEngine.Execute(plan, trash);

        bool kept = File.ReadAllText(other) == "wersja z prawej - jedyna kopia";
        bool trashed = trash.Paths.Contains(other);
        Assert.True(kept || trashed || !result.Ok,
            "Plik, który pojawił się w celu po analizie, został nadpisany bez kosza i bez błędu (File.Move z overwrite: true dla akcji „nowy plik”).");
    }

    // ------------------------------------------------------------------ Z10

    [Fact]
    public void Z10_File_with_name_close_to_the_limit_is_copied()
    {
        if (!Linux) return;
        var src = Dir("zrodlo");
        var name = new string('a', 246) + ".txt"; // 250 bajtów: poprawna nazwa (limit 255)
        Mk(src, name, "dane");
        var dst = Dir("cel");
        var result = Run(SyncEngine.Plan(Job(src, dst), new SyncPlanOptions(Interactive: true)));
        Assert.True(File.Exists(Path.Combine(dst, name)) && result.Ok,
            "Plik o poprawnej nazwie 250 bajtów nie da się zsynchronizować: nazwa tymczasowa „<nazwa>.e3sync.tmp” przekracza 255 bajtów. " +
            string.Join("\n", result.Errors));
    }

    // ------------------------------------------------------------------ Z11

    [Fact]
    public void Z11_Target_inside_source_through_symlink_is_refused()
    {
        if (!Linux) return;
        var src = Dir("dane");
        Mk(src, "a.txt", "A");
        Directory.CreateDirectory(Path.Combine(src, "kopie"));
        var link = Path.Combine(Root, "skrot");
        Directory.CreateSymbolicLink(link, Path.Combine(src, "kopie")); // cel leży w źródle, ale pod inną ścieżką
        var job = Job(src, link);

        var error = SyncRunner.PairsError(job.Pairs, "pełne ścieżki");
        var plan = SyncEngine.Plan(job, new SyncPlanOptions(Interactive: true));
        Assert.True(error != null || plan.Pairs[0].Fatal != null,
            "Cel leży w źródle (przez dowiązanie): ani okno zadania, ani analiza tego nie zauważają - każde uruchomienie dokłada kolejny poziom kopii w kopii.");
    }

    // ------------------------------------------------------------------ Z1: folder pary i komunikaty

    [Fact]
    public void Z1_Unreadable_source_root_is_an_error_even_with_empty_side_override()
    {
        if (!Linux) return;
        var (src, _, dst, job) = SyncedPair(SyncMode.Mirror);
        File.SetUnixFileMode(src, UnixFileMode.None);
        try
        {
            var plan = SyncEngine.Plan(job, new SyncPlanOptions(Interactive: true, Overrides: SyncOverride.EmptySide | SyncOverride.DeleteThreshold));
            var result = Run(plan);
            Assert.Equal(43, Count(dst));
            Assert.Equal(SyncBlock.Error, plan.Pairs[0].Block);
            Assert.False(result.Ok);
        }
        finally { File.SetUnixFileMode(src, Rwx); }
    }

    [Fact]
    public void Z1_Preview_and_report_say_that_nothing_is_touched_under_unreadable_paths()
    {
        if (!Linux) return;
        var (_, sub, _, job) = SyncedPair(SyncMode.Mirror);
        File.SetUnixFileMode(sub, UnixFileMode.None);
        try
        {
            var plan = SyncEngine.Plan(job, new SyncPlanOptions(Interactive: true));
            Assert.Contains(SyncPreview.Describe(plan), l => l.Alert && l.Text.Contains("nic pod tymi ścieżkami", StringComparison.Ordinal));
            var result = Run(plan);
            Assert.Contains(result.Errors, e => e.Contains("zdjecia", StringComparison.Ordinal) && e.Contains("nie zostało usunięte", StringComparison.Ordinal));
        }
        finally { File.SetUnixFileMode(sub, Rwx); }
    }

    // ------------------------------------------------------------------ Z3: dowiązania to nie „brak pliku”

    [Theory]
    [InlineData(SyncMode.Mirror)]
    [InlineData(SyncMode.TwoWay)]
    public void Z3_Folder_replaced_by_symlink_does_not_delete_its_counterpart(SyncMode mode)
    {
        if (!Linux) return;
        var (_, sub, dst, job) = SyncedPair(mode);
        var moved = Path.Combine(Root, "przeniesione"); // np. zdjęcia na inny dysk, a w źródle skrót do nich
        Directory.Move(sub, moved);
        Directory.CreateSymbolicLink(sub, moved);
        var plan = SyncEngine.Plan(job, SyncPlanOptions.Unattended);
        var result = Run(plan);
        Assert.True(Count(Path.Combine(dst, "zdjecia")) == 3, $"usunięto: {result.Deleted}");
        Assert.Contains(plan.All, a => a.Kind == SyncActionKind.Conflict && a.Relative == "zdjecia");
        Assert.True(result.Ok, string.Join("\n", result.Errors));
    }

    [Fact]
    public void Z3_File_replaced_by_symlink_keeps_the_copy()
    {
        if (!Linux) return;
        var (src, _, dst, job) = SyncedPair(SyncMode.Mirror);
        var file = Path.Combine(src, "plik000.txt");
        File.Delete(file);
        File.CreateSymbolicLink(file, Path.Combine(Root, "gdzie-indziej.txt"));
        Run(SyncEngine.Plan(job, SyncPlanOptions.Unattended));
        Assert.True(File.Exists(Path.Combine(dst, "plik000.txt")));
    }

    [Fact]
    public void Z3_Copies_do_not_go_through_a_folder_symlink_on_the_target()
    {
        if (!Linux) return;
        var src = Dir("zrodlo");
        Mk(src, "pod/ustawienia.txt", "z kopii źródła");
        Mk(src, "pod/nowy.txt", "nowy");
        var outside = Path.Combine(Root, "poza-para");
        var mine = Mk(outside, "ustawienia.txt", "moje dane spoza pary");
        File.SetLastWriteTimeUtc(mine, DateTime.UtcNow.AddDays(-3));
        var dst = Dir("cel");
        Directory.CreateSymbolicLink(Path.Combine(dst, "pod"), outside);

        var result = Run(SyncEngine.Plan(Job(src, dst), new SyncPlanOptions(Interactive: true)));

        Assert.Equal("moje dane spoza pary", File.ReadAllText(mine));
        Assert.False(File.Exists(Path.Combine(outside, "nowy.txt")), "kopia przez dowiązanie wyszła poza folder pary");
        Assert.Equal(1, result.Conflicts);
    }

    // ------------------------------------------------------------------ Z9: analiza sprzed chwili

    static SyncPlan Interactive(SyncJob job) =>
        SyncEngine.Plan(job, new SyncPlanOptions(Interactive: true, Overrides: SyncOverride.DeleteThreshold));

    [Fact]
    public void Z9_Target_edited_after_analysis_is_not_overwritten()
    {
        var src = Dir("zrodlo");
        Mk(src, "a.txt", "nowa wersja ze źródła");
        var dst = Dir("cel");
        var target = Mk(dst, "a.txt", "stara");
        File.SetLastWriteTimeUtc(target, DateTime.UtcNow.AddDays(-2));
        var plan = Interactive(Job(src, dst, SyncMode.Update));
        Assert.Equal(1, plan.Overwrites);

        File.WriteAllText(target, "praca zapisana przy otwartym podglądzie");
        var trash = new AuditRecordingTrash();
        var result = SyncEngine.Execute(plan, trash);

        Assert.Equal("praca zapisana przy otwartym podglądzie", File.ReadAllText(target));
        Assert.Empty(trash.Paths);
        Assert.False(result.Ok);
        Assert.Equal(0, result.Overwritten);
        Assert.False(File.Exists(target + SyncEngine.TempSuffix));
    }

    [Theory]
    [InlineData("zmieniony")]
    [InlineData("wrocil")]
    [InlineData("nowy-w-folderze")]
    public void Z9_Delete_is_skipped_when_things_changed_after_analysis(string change)
    {
        var src = Dir("zrodlo", 3);
        var dst = Dir("cel", 3);
        foreach (var f in Directory.GetFiles(src)) File.SetLastWriteTimeUtc(Path.Combine(dst, Path.GetFileName(f)), File.GetLastWriteTimeUtc(f));
        Mk(dst, "stare/plik.txt", "do usunięcia");
        var plan = Interactive(Job(src, dst));
        Assert.Equal("stare", Assert.Single(plan.All).Relative);

        if (change == "zmieniony") Mk(dst, "stare/plik.txt", "dopisane po analizie");
        else if (change == "wrocil") Mk(src, "stare/plik.txt", "do usunięcia");
        else Mk(dst, "stare/pod/nowy.txt", "nowy");
        var result = Run(plan);

        Assert.True(File.Exists(Path.Combine(dst, "stare", "plik.txt")));
        Assert.Equal(0, result.Deleted);
        Assert.False(result.Ok);
    }

    [Fact]
    public void Z9_Already_deleted_target_is_not_an_error_and_not_counted()
    {
        var src = Dir("zrodlo", 3);
        var dst = Dir("cel", 4);
        foreach (var f in Directory.GetFiles(src)) File.SetLastWriteTimeUtc(Path.Combine(dst, Path.GetFileName(f)), File.GetLastWriteTimeUtc(f));
        var plan = Interactive(Job(src, dst));
        File.Delete(Path.Combine(dst, "plik003.txt"));
        var result = Run(plan);
        Assert.True(result.Ok, string.Join("\n", result.Errors));
        Assert.Equal(0, result.Deleted);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Z9_Source_emptied_or_gone_after_analysis_holds_the_pair(bool gone)
    {
        var (src, _, dst, job) = SyncedPair(SyncMode.Mirror);
        File.Delete(Path.Combine(src, "plik000.txt"));
        var plan = Interactive(job);
        Assert.Equal(1, plan.Deletes);

        Directory.Delete(src, true); // odłączony dysk źródłowy przy otwartym podglądzie
        if (!gone) Directory.CreateDirectory(src); // pusty punkt montowania
        var result = Run(plan);

        Assert.Equal(43, Count(dst));
        Assert.Equal(1, result.SafetyBlocks);
    }

    [Fact]
    public void Z9_Released_delete_limit_still_checks_the_target()
    {
        var src = Dir("zrodlo", 5);
        var dst = Dir("cel", 20);
        foreach (var f in Directory.GetFiles(src)) File.SetLastWriteTimeUtc(Path.Combine(dst, Path.GetFileName(f)), File.GetLastWriteTimeUtc(f));
        var plan = SyncEngine.Plan(Job(src, dst), new SyncPlanOptions(Interactive: true));
        Assert.True(plan.DeleteLimitHit);
        File.WriteAllText(Path.Combine(dst, "plik019.txt"), "zmienione, zanim ktoś kliknął „Usuń mimo to”");
        plan.ReleaseDeleteLimit();
        var result = Run(plan);
        Assert.Equal(14, result.Deleted);
        Assert.True(File.Exists(Path.Combine(dst, "plik019.txt")));
    }

    [Fact]
    public void Z9_Folder_turned_into_symlink_after_analysis_is_not_written_through()
    {
        if (!Linux) return;
        var src = Dir("zrodlo");
        Mk(src, "pod/nowy.txt", "nowy");
        var dst = Dir("cel");
        Directory.CreateDirectory(Path.Combine(dst, "pod"));
        var outside = Path.Combine(Root, "poza-para");
        Directory.CreateDirectory(outside);
        var plan = Interactive(Job(src, dst));

        Directory.Delete(Path.Combine(dst, "pod"));
        Directory.CreateSymbolicLink(Path.Combine(dst, "pod"), outside);
        var result = Run(plan);

        Assert.Empty(Directory.GetFiles(outside));
        Assert.False(result.Ok);
    }

    [Theory]
    [InlineData(SyncMode.Mirror)]
    [InlineData(SyncMode.TwoWay)]
    public void Z9_Replacing_file_with_folder_and_folder_with_file_still_works(SyncMode mode)
    {
        var src = Dir("zrodlo", 12);
        var dst = Dir("cel");
        var job = Job(src, dst, mode);
        Mk(src, "a/wewnatrz.txt", "1");
        Mk(src, "b", "plik");
        Assert.True(Run(Interactive(job)).Ok);

        Directory.Delete(Path.Combine(src, "a"), true);
        Mk(src, "a", "teraz plik");
        File.Delete(Path.Combine(src, "b"));
        Mk(src, "b/wewnatrz.txt", "teraz folder");
        var plan = Interactive(job);
        var result = Run(plan);

        if (mode == SyncMode.Mirror)
        {
            Assert.True(result.Ok, string.Join("\n", result.Errors));
            Assert.Equal("teraz plik", File.ReadAllText(Path.Combine(dst, "a")));
            Assert.Equal("teraz folder", File.ReadAllText(Path.Combine(dst, "b", "wewnatrz.txt")));
        }
        else Assert.Equal(2, result.Conflicts); // obustronna: do rozstrzygnięcia ręcznie
    }

    [Theory]
    [InlineData('a', 250)] // limit 255 bajtów
    [InlineData('ż', 125)] // dwa bajty na znak
    public void Z10_Temporary_name_fits_in_the_name_limit(char c, int count)
    {
        var name = new string(c, count) + ".txt";
        var tmp = SyncEngine.TempFor(Path.Combine(Root, name));
        Assert.Equal(Root, Path.GetDirectoryName(tmp));
        Assert.EndsWith(SyncEngine.TempSuffix, tmp);
        Assert.InRange(System.Text.Encoding.UTF8.GetByteCount(Path.GetFileName(tmp)), 1, 255);
        Assert.NotEqual(tmp, SyncEngine.TempFor(Path.Combine(Root, name[..^1] + "a"))); // różne pliki - różne nazwy
        var src = Dir("zrodlo");
        Mk(src, name, "dane");
        var dst = Dir("cel");
        var result = Run(SyncEngine.Plan(Job(src, dst), new SyncPlanOptions(Interactive: true)));
        Assert.True(result.Ok, string.Join("\n", result.Errors));
        Assert.Equal([Path.Combine(dst, name)], Directory.GetFiles(dst));
    }

    [Fact]
    public void Z11_Versions_folder_and_sensitive_target_are_checked_through_symlinks()
    {
        if (!Linux) return;
        var src = Dir("dane");
        var dst = Dir("cel");
        var inside = Path.Combine(Root, "wersje-skrot");
        Directory.CreateSymbolicLink(inside, Directory.CreateDirectory(Path.Combine(dst, "w")).FullName);
        var job = Job(src, dst);
        job.Versioning = true;
        job.VersioningFolder = inside;
        Assert.NotNull(SyncVersions.Problem(job));

        var cloud = Dir("chmura");
        var link = Path.Combine(Root, "kopia");
        Directory.CreateSymbolicLink(link, cloud);
        var mounts = new List<MountLine> { new("gdrive:", cloud, "fuse.rclone", "") };
        var sensitive = new SyncJob { Sensitive = true, Mode = SyncMode.Mirror };
        Assert.NotNull(SyncSensitive.Problem(sensitive, new SyncPair { Left = src, Right = Path.Combine(link, "nowy") },
            () => [new RcloneRemote("gdrive", "drive")], () => mounts));
    }

    // ------------------------------------------------------------------ Z7: stan obustronnej

    /// <summary>Kosz, który po usunięciu robi jeszcze coś (przerwanie, „odłączenie dysku”).</summary>
    sealed class HookTrash(Action after) : ISyncTrash
    {
        public IReadOnlyDictionary<string, string> Recycle(IReadOnlyList<string> paths)
        {
            var errors = new DeletingTrash().Recycle(paths);
            after();
            return errors;
        }
    }

    sealed class RefusingTrash : ISyncTrash
    {
        public IReadOnlyDictionary<string, string> Recycle(IReadOnlyList<string> paths) => paths.ToDictionary(p => p, _ => "brak dostępu");
    }

    [Fact]
    public void Z7_Failed_delete_is_retried_instead_of_bringing_the_file_back()
    {
        if (!Linux) return;
        var (src, _, dst, job) = SyncedPair(SyncMode.TwoWay);
        var bin = Directory.CreateDirectory(Path.Combine(dst, SyncBin.Name)).FullName;
        File.SetUnixFileMode(bin, UnixFileMode.UserRead | UnixFileMode.UserExecute); // ani kosz, ani kosz synchronizacji
        try
        {
            File.Delete(Path.Combine(src, "plik000.txt"));
            var result = SyncEngine.Execute(Interactive(job), new RefusingTrash());
            Assert.False(result.Ok);

            var again = Interactive(job);
            Assert.Equal(SyncActionKind.DeleteRight, Assert.Single(again.All).Kind);
        }
        finally { File.SetUnixFileMode(bin, Rwx); }
    }

    [Fact]
    public void Z7_Cancelled_run_remembers_what_it_already_did()
    {
        var (src, _, dst, job) = SyncedPair(SyncMode.TwoWay);
        var file = Path.Combine(src, "plik000.txt");
        var time = File.GetLastWriteTimeUtc(file);
        var content = File.ReadAllText(file);
        File.Delete(file);
        Mk(src, "nowy.txt", "nowy"); // jest jeszcze co robić po usunięciu, więc przerwanie trafia w środek
        using var cts = new CancellationTokenSource();
        var result = SyncEngine.Execute(Interactive(job), new HookTrash(cts.Cancel), ct: cts.Token);
        Assert.True(result.Cancelled);
        Assert.False(File.Exists(Path.Combine(dst, "plik000.txt")));

        // Ktoś przywraca plik (z kosza: ta sama treść i data) - to nie jest „usunięty po prawej”.
        File.WriteAllText(file, content);
        File.SetLastWriteTimeUtc(file, time);
        var again = Interactive(job);
        Assert.DoesNotContain(again.All, a => a.IsDelete);
        Assert.Contains(again.All, a => a.Kind == SyncActionKind.CopyToRight && a.Relative == "plik000.txt");
    }

    [Fact]
    public void Z7_Side_emptied_during_the_run_does_not_wipe_the_state()
    {
        var (src, _, dst, job) = SyncedPair(SyncMode.TwoWay);
        File.Delete(Path.Combine(src, "plik000.txt"));
        SyncEngine.Execute(Interactive(job), new HookTrash(() =>
        {
            Directory.Delete(dst, true); // dysk celu odłączony w trakcie: zostaje pusty punkt montowania
            Directory.CreateDirectory(dst);
        }));

        var again = SyncEngine.Plan(job, SyncPlanOptions.Unattended);
        Assert.NotEqual(SyncBlock.None, again.Pairs[0].Block);
        Assert.Empty(again.All);
    }

    [Fact]
    public void Z7_Unreadable_folder_keeps_its_state_for_later()
    {
        if (!Linux) return;
        var (src, sub, dst, job) = SyncedPair(SyncMode.TwoWay);
        File.SetUnixFileMode(sub, UnixFileMode.None);
        try { Run(Interactive(job)); }
        finally { File.SetUnixFileMode(sub, Rwx); }

        File.Delete(Path.Combine(dst, "zdjecia", "foto0.jpg")); // usunięte po prawej, gdy lewy folder był nieczytelny
        var again = Interactive(job);
        Assert.Equal(SyncActionKind.DeleteLeft, Assert.Single(again.All).Kind);
    }

    [Fact]
    public void Z14_State_from_two_way_is_dropped_after_running_the_job_in_another_mode()
    {
        var (src, _, dst, job) = SyncedPair(SyncMode.TwoWay);
        job.Mode = SyncMode.Update;
        File.Delete(Path.Combine(dst, "plik000.txt"));
        File.Delete(Path.Combine(src, "plik001.txt"));
        Assert.True(Run(Interactive(job)).Ok); // plik000 wraca na prawą, plik001 zostaje po prawej
        File.Delete(Path.Combine(src, "plik002.txt"));
        Assert.True(Run(Interactive(job)).Ok);

        job.Mode = SyncMode.TwoWay;
        var plan = Interactive(job);
        Assert.DoesNotContain(plan.All, a => a.IsDelete); // stary stan nie może usunąć plików na podstawie zdarzeń sprzed zmian
    }

    sealed class ThrowingTrash : ISyncTrash
    {
        public IReadOnlyDictionary<string, string> Recycle(IReadOnlyList<string> paths) => throw new IOException("kosz uszkodzony");
    }

    [Fact]
    public void Z20_Trash_that_throws_does_not_lose_the_report()
    {
        var src = Dir("zrodlo", 3);
        var dst = Dir("cel", 4);
        File.WriteAllText(Path.Combine(src, "plik000.txt"), "nowsza, dłuższa treść");
        var bin = Path.Combine(dst, SyncBin.Name);
        File.WriteAllText(bin, "zajęte"); // także kosz synchronizacji nie zadziała
        var plan = Interactive(Job(src, dst));

        var result = SyncEngine.Execute(plan, new ThrowingTrash());

        Assert.False(result.Ok);
        Assert.Contains(result.Errors, e => e.Contains("kosz uszkodzony", StringComparison.Ordinal));
        Assert.True(File.Exists(Path.Combine(dst, "plik003.txt")));
        Assert.Equal("zawartość 0", File.ReadAllText(Path.Combine(dst, "plik000.txt")));
        Assert.Empty(Directory.GetFiles(dst, "*" + SyncEngine.TempSuffix));
    }

    /// <summary>„.e3000-kosz” trzyma przez chwilę pliki właśnie usunięte (Delete w Windows) - to nie są dane.</summary>
    [Theory]
    [InlineData(SyncMode.Mirror)]
    [InlineData(SyncMode.TwoWay)]
    public void Files_waiting_in_the_delete_staging_folder_are_never_synchronized(SyncMode mode)
    {
        var src = Dir("zrodlo", 1);
        var dst = Dir("cel", 1);
        Dir(Path.Combine("zrodlo", "a", ".e3000-kosz"), 1, "usuniety");
        Dir(Path.Combine("zrodlo", ".e3000-kosz"), 1, "usuniety");
        var waiting = Dir(Path.Combine("cel", "stary", ".e3000-kosz"), 1, "czeka");
        var job = Job(src, dst, mode);
        job.Excludes.Clear(); // import albo ręcznie zmieniona lista wykluczeń

        var plan = Interactive(job);
        Run(plan);

        Assert.DoesNotContain(plan.All, a => a.Relative.Contains(".e3000-kosz", StringComparison.OrdinalIgnoreCase));
        Assert.False(Directory.Exists(Path.Combine(dst, ".e3000-kosz")));
        Assert.False(Directory.Exists(Path.Combine(dst, "a", ".e3000-kosz")));
        Assert.Single(Directory.GetFiles(waiting)); // folder nadrzędny nie znika z zawartością kosza podręcznego
    }

    FfsImport.Imported ImportFfs(string synchronize, string pairExtra = "", string filterExtra = "")
    {
        var ffs = Path.Combine(Root, "z.ffs_gui");
        File.WriteAllText(ffs, $"""
            <?xml version="1.0" encoding="utf-8"?>
            <FreeFileSync XmlType="GUI" XmlFormat="17">
              <Synchronize>{synchronize}</Synchronize>
              <Filter><Include><Item>*</Item></Include><Exclude/>{filterExtra}</Filter>
              <FolderPairs><Pair><Left>/a</Left><Right>/b</Right>{pairExtra}</Pair></FolderPairs>
            </FreeFileSync>
            """);
        return FfsImport.Load(ffs);
    }

    const string FfsMirror = """<Differences LeftOnly="right" LeftNewer="right" RightNewer="right" RightOnly="right"/>""";

    [Theory]
    // Własne ustawienia, które niczego nie usuwają (dotąd: lustro albo obustronna).
    [InlineData("""<Differences LeftOnly="right" LeftNewer="none" RightNewer="none" RightOnly="none"/>""", SyncMode.Update)]
    [InlineData("""<Differences LeftOnly="none" LeftNewer="right" RightNewer="left" RightOnly="none"/>""", SyncMode.Merge)]
    [InlineData("""<Changes><Left Create="right" Update="none" Delete="none"/><Right Create="none" Update="none" Delete="none"/></Changes>""", SyncMode.Update)]
    [InlineData("""<Changes><Left Create="right" Update="right" Delete="none"/><Right Create="left" Update="none" Delete="none"/></Changes>""", SyncMode.Merge)]
    [InlineData("<Variant>Custom</Variant>", SyncMode.Update)]
    [InlineData("", SyncMode.Update)]
    public void Z13_Ffs_settings_that_are_not_recognised_never_become_a_deleting_job(string synchronize, SyncMode expected)
    {
        var imported = ImportFfs(synchronize);

        Assert.Equal(expected, imported.Job.Mode);
        Assert.NotEmpty(imported.Warnings);
    }

    [Theory]
    [InlineData(FfsMirror, SyncMode.Mirror)]
    [InlineData("<Variant>Mirror</Variant>", SyncMode.Mirror)]
    [InlineData("<Variant>TwoWay</Variant>", SyncMode.TwoWay)]
    [InlineData("""<Changes><Left Create="right" Update="right" Delete="right"/><Right Create="left" Update="left" Delete="left"/></Changes>""", SyncMode.TwoWay)]
    public void Z13_Ffs_known_settings_keep_their_mode(string synchronize, SyncMode expected)
    {
        var imported = ImportFfs(synchronize);

        Assert.Equal(expected, imported.Job.Mode);
        Assert.Empty(imported.Warnings);
    }

    [Fact]
    public void Z13_Ffs_pair_settings_and_filters_that_are_dropped_do_not_make_the_job_delete_more()
    {
        // Para z własnymi kierunkami: jeden rodzaj na zadanie, więc ten, który niczego nie usuwa.
        var own = ImportFfs(FfsMirror, pairExtra: "<Synchronize><Variant>Update</Variant></Synchronize>");
        Assert.Equal(SyncMode.Update, own.Job.Mode);
        Assert.NotEmpty(own.Warnings);

        // Wykluczenie pary: bez niego lustro usuwałoby to, czego FFS nie ruszał.
        var excluded = ImportFfs(FfsMirror, pairExtra: """<Filter><Include><Item>*</Item></Include><Exclude><Item>\cache\</Item></Exclude></Filter>""");
        Assert.Contains(@"\cache\", excluded.Job.Excludes);
        Assert.NotEmpty(excluded.Warnings);

        // „Uwzględnij” pary i filtry czasu / rozmiaru nie mają odpowiednika.
        foreach (var imported in new[]
                 {
                     ImportFfs(FfsMirror, pairExtra: """<Filter><Include><Item>*.jpg</Item></Include><Exclude/></Filter>"""),
                     ImportFfs(FfsMirror, filterExtra: """<SizeMax Unit="MB">100</SizeMax>"""),
                     ImportFfs(FfsMirror, filterExtra: """<TimeSpan Type="LastDays">30</TimeSpan>"""),
                 })
        {
            Assert.Equal(SyncMode.Update, imported.Job.Mode);
            Assert.NotEmpty(imported.Warnings);
        }

        var none = ImportFfs(FfsMirror, filterExtra: """<TimeSpan Type="None">0</TimeSpan><SizeMin Unit="None">0</SizeMin><SizeMax Unit="None">0</SizeMax>""");
        Assert.Equal(SyncMode.Mirror, none.Job.Mode);
        Assert.Empty(none.Warnings);
    }

    // ------------------------------------------------------------------ Z15

    /// <summary>Dysk odłączony w trakcie przebiegu zostawia pod punktem montowania pusty folder dysku systemowego.</summary>
    [Theory]
    [InlineData("cel")]
    [InlineData("wersje")]
    public void Z15_Folder_that_disappears_during_the_run_is_not_rebuilt_on_the_system_disk(string lost)
    {
        if (OperatingSystem.IsWindows()) return;
        var src = Dir("zrodlo", 3);
        Dir(Path.Combine("zrodlo", "nowy"), 2);
        var dst = Dir("cel", 4); // plik003 do usunięcia
        File.WriteAllText(Path.Combine(src, "plik000.txt"), "nowsza, dłuższa treść");
        var job = Job(src, dst);
        if (lost == "wersje")
        {
            job.Versioning = true;
            job.VersioningFolder = Dir("wersje");
        }
        var folder = lost == "cel" ? dst : job.VersioningFolder!;
        var plan = Interactive(job);
        void Unmount()
        {
            Directory.Move(folder, folder + "-odlaczony");
            Directory.CreateDirectory(folder);
        }

        SyncResult result;
        if (lost == "cel") result = SyncEngine.Execute(plan, new HookTrash(Unmount));
        else
        {
            // Wersje przenosi sam silnik - „odłączamy” po analizie, zanim zacznie się wykonanie pierwszego pliku.
            var fired = false;
            result = SyncEngine.Execute(plan, new DeletingTrash(), new Reports(() => { if (!fired) { fired = true; Unmount(); } }));
        }

        Assert.Empty(Directory.GetFileSystemEntries(folder));
        Assert.False(result.Ok);
        Assert.NotEmpty(result.SafetyMessages);
    }

    sealed class Reports(Action first) : IProgress<SyncProgress>
    {
        public void Report(SyncProgress value) => first();
    }

    // ------------------------------------------------------------------ Z16

    /// <summary>Uruchamia się w <c>tools/test-fs.sh</c> (folder bez rozróżniania wielkości liter).</summary>
    [Theory]
    [InlineData(SyncMode.Update)]
    [InlineData(SyncMode.Merge)]
    [InlineData(SyncMode.TwoWay)]
    [InlineData(SyncMode.Mirror)]
    public void Z16_Names_differing_in_case_between_the_sides_on_a_case_insensitive_target(SyncMode mode)
    {
        if (Environment.GetEnvironmentVariable("E3K_CASEFOLD_DIR") is not { Length: > 0 } fold) return;
        var dst = Directory.CreateDirectory(Path.Combine(fold, "z16-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        try
        {
            var src = Dir("zrodlo");
            File.WriteAllText(Path.Combine(src, "Foto.jpg"), "lewa treść");
            File.WriteAllText(Path.Combine(Dir(Path.Combine("zrodlo", "Album")), "a.txt"), "a");
            File.WriteAllText(Path.Combine(src, "inny.txt"), "inny");
            File.WriteAllText(Path.Combine(dst, "foto.jpg"), "prawa, dłuższa treść");
            File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(dst, "album")).FullName, "b.txt"), "b");

            var plan = Interactive(Job(src, dst, mode));
            var result = Run(plan);

            Assert.True(result.Ok, string.Join("\n", result.Errors));
            Assert.Equal("inny", File.ReadAllText(Path.Combine(dst, "inny.txt")));
            if (mode == SyncMode.Mirror)
            {
                Assert.Equal("lewa treść", File.ReadAllText(Path.Combine(dst, "Foto.jpg"))); // lustro zmienia nazwę
                return;
            }
            var conflicts = plan.All.Where(a => a.Kind == SyncActionKind.Conflict).Select(a => a.Relative).ToList();
            Assert.Contains("Foto.jpg", conflicts);
            Assert.Contains("Album", conflicts);
            Assert.Equal("prawa, dłuższa treść", File.ReadAllText(Path.Combine(dst, "foto.jpg")));
            Assert.Equal(["Foto.jpg", "inny.txt"], Directory.GetFiles(src).Select(Path.GetFileName).Order(StringComparer.Ordinal));
            Assert.Equal(["Album"], Directory.GetDirectories(src).Select(Path.GetFileName));
        }
        finally { Directory.Delete(dst, true); }
    }

    // ------------------------------------------------------------------ blokada zadania

    /// <summary>Podejrzenie wyścigu (plik blokady usuwany przy zamknięciu) - nie potwierdziło się.</summary>
    [Fact]
    public void Job_lock_is_never_held_twice()
    {
        var job = Job(Dir("zrodlo"), Dir("cel"));
        int holders = 0, taken = 0, twice = 0;
        var threads = Enumerable.Range(0, 8).Select(_ => new Thread(() =>
        {
            for (int i = 0; i < 20000; i++)
            {
                using var held = SyncRunner.TryLock(job);
                if (held == null) continue;
                Interlocked.Increment(ref taken);
                if (Interlocked.Increment(ref holders) > 1) Interlocked.Increment(ref twice);
                Thread.SpinWait(50);
                Interlocked.Decrement(ref holders);
            }
        })).ToList();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());

        Assert.True(taken > 0);
        Assert.Equal(0, twice);
    }
}
