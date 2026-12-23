using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Audyt 2026-12: logika okien i usług aplikacji przeniesiona do Core.
/// Numer w nazwie = numer znaleziska w raporcie audytu.
/// </summary>
[Collection("SyncState")]
public sealed class AuditAppWindowsTests : SyncTestBase
{
    // ------------------------------------------------------------------ O1

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void O1_Deletions_on_a_drive_without_recycle_bin_go_to_the_sync_bin(bool folder)
    {
        var src = Dir("zrodlo", 20);
        var dst = Dir("cel");
        var job = Job(src, dst);
        Assert.True(Run(SyncEngine.Plan(job, new SyncPlanOptions(Interactive: true))).Ok);
        var gone = folder ? "podfolder/plik.txt" : "plik000.txt";
        if (folder)
        {
            Directory.CreateDirectory(Path.Combine(src, "podfolder"));
            File.WriteAllText(Path.Combine(src, "podfolder", "plik.txt"), "x");
            Assert.True(Run(SyncEngine.Plan(job, SyncPlanOptions.Unattended)).Ok);
            Directory.Delete(Path.Combine(src, "podfolder"), true);
        }
        else File.Delete(Path.Combine(src, gone));

        // Jak SHFileOperation na dysku bez Kosza: usuwa na stałe i mówi, że się udało.
        var system = new AuditRecordingTrash();
        var result = SyncEngine.Execute(SyncEngine.Plan(job, SyncPlanOptions.Unattended), new BinOnlyTrash(system, _ => false));

        Assert.True(result.Ok, string.Join("\n", result.Errors));
        Assert.Empty(system.Paths);
        var bin = Path.Combine(dst, SyncBin.Name, DateTime.Now.ToString("yyyy-MM-dd"));
        Assert.True(File.Exists(Path.Combine(bin, gone)), "usunięty plik ma być w koszu synchronizacji");
    }

    [Fact]
    public void O1_Overwritten_version_on_a_drive_without_recycle_bin_is_kept_in_the_sync_bin()
    {
        var src = Dir("zrodlo", 20);
        var dst = Dir("cel");
        var job = Job(src, dst);
        Assert.True(Run(SyncEngine.Plan(job, new SyncPlanOptions(Interactive: true))).Ok);
        File.WriteAllText(Path.Combine(src, "plik000.txt"), "nowa, dłuższa zawartość");

        var system = new AuditRecordingTrash();
        var result = SyncEngine.Execute(SyncEngine.Plan(job, SyncPlanOptions.Unattended), new BinOnlyTrash(system, _ => false));

        Assert.True(result.Ok, string.Join("\n", result.Errors));
        Assert.Empty(system.Paths);
        var bin = Path.Combine(dst, SyncBin.Name, DateTime.Now.ToString("yyyy-MM-dd"), "plik000.txt");
        Assert.Equal("zawartość 0", File.ReadAllText(bin));
    }

    [Fact]
    public void O1_A_drive_with_a_recycle_bin_still_uses_it()
    {
        var src = Dir("zrodlo", 20);
        var dst = Dir("cel");
        var job = Job(src, dst);
        Assert.True(Run(SyncEngine.Plan(job, new SyncPlanOptions(Interactive: true))).Ok);
        File.Delete(Path.Combine(src, "plik000.txt"));

        var system = new AuditRecordingTrash();
        var result = SyncEngine.Execute(SyncEngine.Plan(job, SyncPlanOptions.Unattended), new BinOnlyTrash(system, _ => true));

        Assert.True(result.Ok, string.Join("\n", result.Errors));
        Assert.Equal(Path.Combine(dst, "plik000.txt"), Assert.Single(system.Paths));
        Assert.False(Directory.Exists(Path.Combine(dst, SyncBin.Name)));
    }

    // ------------------------------------------------------------------ O2

    static SyncJob HookJob() => new() { Before = new SyncHook { Program = "stop" }, After = new SyncHook { Program = "start" } };

    [Fact]
    public void O2_Continuing_a_run_after_the_queue_already_ran_the_after_command_starts_with_before_again()
    {
        var hooks = new RunHooksState();
        Assert.True(hooks.NeedsBefore);
        hooks.BeforeDone();
        Assert.True(hooks.AfterPending(HookJob()));
        Assert.True(hooks.TakeAfter()); // kolejka: wstrzymane zabezpieczeniem, „po” w tle
        Assert.False(hooks.AfterPending(HookJob()));
        Assert.False(hooks.TakeAfter());

        Assert.True(hooks.RestartIfAfterRan()); // „Usuń mimo to”
        Assert.True(hooks.NeedsBefore);
        hooks.BeforeDone();
        Assert.True(hooks.TakeAfter());
    }

    [Fact]
    public void O2_Before_is_not_repeated_while_after_is_still_waiting()
    {
        var hooks = new RunHooksState();
        hooks.BeforeDone();
        Assert.False(hooks.RestartIfAfterRan()); // ponowna analiza w podglądzie: usługa nadal zatrzymana
        Assert.False(hooks.NeedsBefore);
    }

    [Fact]
    public void O2_After_is_never_taken_without_a_successful_before()
    {
        var hooks = new RunHooksState();
        Assert.False(hooks.TakeAfter());
        Assert.False(hooks.AfterPending(HookJob()));
    }

    // ------------------------------------------------------------------ O3

    [Fact]
    public void O3_Restic_listing_reports_only_files_that_are_already_there()
    {
        var target = Dir("cel");
        var there = ResticRestoreCheck.Destination(target, "/dane/a.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(there)!);
        File.WriteAllText(there, "nowsze");
        string[] lines =
        {
            """{"struct_type":"snapshot","paths":["/dane"]}""",
            """{"name":"dane","type":"dir","path":"/dane"}""",
            """{"name":"a.txt","type":"file","path":"/dane/a.txt"}""",
            """{"name":"b.txt","type":"file","path":"/dane/b.txt"}""",
        };

        Assert.Equal(new[] { there }, lines.Select(l => ResticRestoreCheck.Existing(l, target)).OfType<string>());
    }

    [Fact]
    public void O3_An_unreadable_listing_stops_the_program_and_is_reported()
    {
        if (!OperatingSystem.IsLinux()) return;
        // Bez zatrzymania „yes” pisałby bez końca do nieczytanego potoku.
        var run = Task.Run(() => ExternalTool.Check("yes", new[] { "{zepsuty" }, CancellationToken.None,
            line: l => ResticRestoreCheck.Existing(l, Root), keepOutput: false));
        Assert.True(Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(20))).Result == run, "program nie został zatrzymany");
        Assert.IsAssignableFrom<System.Text.Json.JsonException>(run.Exception!.InnerException);
    }

    [Fact]
    public void O3_Real_restic_restore_over_originals_is_detected_first()
    {
        if (!Has("restic")) return;
        var src = Dir("dane", 3);
        var secrets = new MemSecretStore();
        var old = SyncBackups.Secrets;
        SyncBackups.Secrets = secrets;
        try
        {
            var job = new SyncJob
            {
                Name = "restic", Kind = SyncJobKind.Restic,
                Backup = new SyncBackupSettings { Sources = { src }, Target = Path.Combine(Root, "repo") },
            };
            secrets.Set(ResticBackup.PasswordTarget(job), "restic", "tajne");
            var run = SyncRunner.RunUnattended(job, new DeletingTrash())!;
            Assert.True(run.Ok, string.Join("\n", run.Errors));
            var snapshot = ResticBackup.Snapshots(job)[0].Id;
            File.WriteAllText(Path.Combine(src, "plik000.txt"), "poprawione po kopii");

            // Przywracanie do „/” trafia w oryginały.
            var top = ResticRestoreCheck.Find(job, snapshot, Path.GetPathRoot(src)!);
            Assert.Equal(3, top.Count);
            // Nowy folder: nie ma o co pytać.
            var fresh = Path.Combine(Root, "przywrocone");
            Assert.Equal(0, ResticRestoreCheck.Find(job, snapshot, fresh).Count);
            ResticBackup.Restore(job, snapshot, fresh);
            // Drugi raz do tego samego folderu: restic nadpisałby wszystkie trzy.
            Assert.Equal(3, ResticRestoreCheck.Find(job, snapshot, fresh).Count);
        }
        finally { SyncBackups.Secrets = old; }
    }

    static bool Has(string program)
    {
        try
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(program, "version") { RedirectStandardOutput = true })!;
            p.WaitForExit();
            return p.ExitCode == 0;
        }
        catch { return false; }
    }

    // ------------------------------------------------------------------ O4

    [Fact]
    public void O4_Saving_an_edited_job_keeps_fields_from_a_newer_version()
    {
        var old = System.Text.Json.JsonSerializer.Deserialize<SyncJob>(
            """{"Id":"abc","Name":"x","NowaOpcja":true,"Schedules":[{"Kind":"Daily","Time":"21:00","Rozrzut":5}]}""")!;
        var edited = new SyncJob { Id = old.Id, Name = "nowa nazwa", Schedules = { new SyncSchedule { Time = "21:00" }, new SyncSchedule { Kind = SyncScheduleKind.AtLogon } } };

        edited.KeepUnknown(old);

        var json = System.Text.Json.JsonSerializer.Serialize(edited);
        Assert.Contains("\"NowaOpcja\":true", json);
        Assert.Contains("\"Rozrzut\":5", json);
        Assert.Null(edited.Schedules[1].Extra);
    }

    [Fact]
    public void O5_Permanent_delete_of_a_folder_link_does_not_touch_the_target()
    {
        var target = Dir("cel", 1);
        var file = Path.Combine(target, "plik000.txt");
        File.SetAttributes(file, File.GetAttributes(file) | FileAttributes.ReadOnly);
        var link = Path.Combine(Root, "dowiazanie");
        Directory.CreateSymbolicLink(link, target);

        Assert.Empty(PermanentDelete.Delete(new[] { link }));

        Assert.False(Path.Exists(link));
        Assert.True(File.Exists(file));
        Assert.True((File.GetAttributes(file) & FileAttributes.ReadOnly) != 0, "cel dowiązania stracił „tylko do odczytu”");
        File.SetAttributes(file, FileAttributes.Normal);
    }

    [Fact]
    public void O5_Permanent_delete_removes_a_broken_link()
    {
        Directory.CreateDirectory(Root);
        var link = Path.Combine(Root, "zerwane");
        File.CreateSymbolicLink(link, Path.Combine(Root, "nie-ma"));

        Assert.Empty(PermanentDelete.Delete(new[] { link }));

        Assert.False(new FileInfo(link).LinkTarget != null, "zerwane dowiązanie zostało, a zgłoszono sukces");
    }

    [Fact]
    public void O6_Pending_deletions_keep_earlier_batches_until_they_are_gone()
    {
        var dir = Dir("odlozone", 2);
        string a = Path.Combine(dir, "plik000.txt"), b = Path.Combine(dir, "plik001.txt");
        var pending = new PendingDeletes(Path.Combine(Root, "pending.json"));

        pending.Add(new[] { new PendingDeletes.Entry("a", a) });
        pending.Add(new[] { new PendingDeletes.Entry("b", b) }); // następne Delete, gdy poprzednie jeszcze trafia do Kosza
        Assert.Equal(2, pending.Load().Count);

        File.Delete(b);
        pending.Prune();
        Assert.Equal(a, Assert.Single(pending.Load()).StagedPath);
    }

    [Fact]
    public void O6_Pending_deletions_on_an_unavailable_drive_are_not_forgotten()
    {
        Directory.CreateDirectory(Root);
        var pending = new PendingDeletes(Path.Combine(Root, "pending.json"), driveAvailable: _ => false); // np. zablokowany BitLocker
        pending.Add(new[] { new PendingDeletes.Entry("a", Path.Combine(Root, "niewidoczny")) });
        pending.Prune();
        Assert.Single(pending.Load());
    }

    [Fact]
    public void O6_A_damaged_pending_list_is_kept_aside_and_does_not_block_new_entries()
    {
        Directory.CreateDirectory(Root);
        var file = Path.Combine(Root, "pending.json");
        File.WriteAllText(file, "[{\"OriginalPath\": \"ucię");
        var pending = new PendingDeletes(file);
        pending.Add(new[] { new PendingDeletes.Entry("a", "b") });
        Assert.Single(pending.Load());
        Assert.True(File.Exists(file + ".broken"));
    }

    [Fact]
    public void O7_A_failed_replace_of_the_downloaded_copy_keeps_watching_for_edits()
    {
        var dir = Dir("kopia", 1);
        var local = Path.Combine(dir, "zajety");
        Directory.CreateDirectory(local); // podmiana się nie uda - jak przy pliku trzymanym przez edytor w Windows
        var part = Path.Combine(dir, "plik000.txt");
        using var watcher = new FileSystemWatcher(dir) { EnableRaisingEvents = true };

        Assert.ThrowsAny<Exception>(() => RemoteStamp.ReplaceCopy(watcher, part, local));
        Assert.True(watcher.EnableRaisingEvents, "po nieudanej podmianie zmiany w kopii nie byłyby już zauważane");
    }
}
