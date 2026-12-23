using System.Text.Json;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Testy zmieniają stan wspólny dla procesu (zmienna folderu konfiguracji, udawany odczyt dysku) - jedna kolekcja,
/// bez równoległości.
/// </summary>
[CollectionDefinition("SyncState", DisableParallelization = true)]
public sealed class SyncStateCollection;

/// <summary>Udawany dysk: <see cref="Uuid"/> i punkt montowania dla każdej ścieżki (zmieniany w teście).</summary>
sealed class FakeVolumes : IVolumeProbe
{
    public string? Uuid = "dysk-A";
    public string Mount = "/mnt/dysk";
    public VolumeInfo? Probe(string existingPath) => new(Uuid, Mount);
}

/// <summary>Kosz: po prostu usuwa.</summary>
sealed class DeletingTrash : ISyncTrash
{
    public IReadOnlyDictionary<string, string> Recycle(IReadOnlyList<string> paths)
    {
        foreach (var p in paths)
        {
            if (Directory.Exists(p)) Directory.Delete(p, true);
            else if (File.Exists(p)) File.Delete(p);
        }
        return new Dictionary<string, string>();
    }
}

/// <summary>Folder testowy: konfiguracja programu (stan, historia) i foldery par w osobnym katalogu tymczasowym.</summary>
public abstract class SyncTestBase : IDisposable
{
    protected readonly string Root;
    readonly string? _oldConfig;
    readonly IVolumeProbe _oldProbe;
    internal readonly FakeVolumes Volumes = new();

    protected SyncTestBase()
    {
        Root = Path.Combine(Path.GetTempPath(), "e3-sync-tests-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(Root);
        _oldConfig = Environment.GetEnvironmentVariable(ConfigService.OverrideVariable);
        Environment.SetEnvironmentVariable(ConfigService.OverrideVariable, Path.Combine(Root, "config"));
        _oldProbe = SyncTargets.Volumes;
        SyncTargets.Volumes = Volumes;
    }

    public void Dispose()
    {
        SyncTargets.Volumes = _oldProbe;
        Environment.SetEnvironmentVariable(ConfigService.OverrideVariable, _oldConfig);
        try { Directory.Delete(Root, true); } catch { }
    }

    protected string Dir(string name, int files = 0, string prefix = "plik")
    {
        var d = Path.Combine(Root, name);
        Directory.CreateDirectory(d);
        for (int i = 0; i < files; i++) File.WriteAllText(Path.Combine(d, $"{prefix}{i:000}.txt"), $"zawartość {i}");
        return d;
    }

    protected static int Count(string dir) => Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Count() : -1;

    protected static SyncJob Job(string left, string right, SyncMode mode = SyncMode.Mirror) => new()
    {
        Name = "Test",
        Mode = mode,
        Pairs = { new SyncPair { Left = left, Right = right } },
    };

    protected static SyncResult Run(SyncPlan plan) => SyncEngine.Execute(plan, new DeletingTrash());
}

[Collection("SyncState")]
public sealed class SyncTargetIdentityTests : SyncTestBase
{
    static readonly SyncPlanOptions Interactive = new(Interactive: true);

    [Fact]
    public void Recorded_marker_with_empty_mount_point_writes_nothing()
    {
        // Dysk niezamontowany: /mnt/dysk to pusty folder na dysku systemowym, znacznika nie ma.
        var src = Dir("zrodlo", 5);
        var dst = Dir("mnt-dane");
        var job = Job(src, dst);
        job.Pairs[0].RightTarget = new SyncTargetIdentity { Marker = "abc123" };

        foreach (var opts in new[] { SyncPlanOptions.Unattended, Interactive })
        {
            var plan = SyncEngine.Plan(job, opts);
            var pp = Assert.Single(plan.Pairs);
            Assert.Equal(SyncBlock.TargetIdentity, pp.Block);
            Assert.StartsWith("Cel niedostępny", pp.Fatal);
            Assert.True(pp.IsSafetyBlock);
            var result = Run(plan);
            Assert.Equal(1, result.SafetyBlocks);
            Assert.False(result.Ok);
            Assert.Equal(SyncReport.Held, SyncReport.StatusWord(result));
            Assert.Equal(0, Count(dst));
        }
    }

    [Fact]
    public void Recorded_marker_with_missing_folder_creates_nothing()
    {
        var src = Dir("zrodlo", 3);
        var dst = Path.Combine(Root, "mnt", "dane", "kopia");
        var job = Job(src, dst);
        job.Pairs[0].RightTarget = new SyncTargetIdentity { Marker = "abc123" };

        foreach (var opts in new[] { SyncPlanOptions.Unattended, Interactive })
        {
            var plan = SyncEngine.Plan(job, opts);
            Assert.Equal(SyncBlock.TargetIdentity, plan.Pairs[0].Block);
            Run(plan);
            Assert.False(Directory.Exists(dst));
            Assert.False(Directory.Exists(Path.Combine(Root, "mnt")));
        }
    }

    [Fact]
    public void Different_marker_blocks()
    {
        var src = Dir("zrodlo", 3);
        var dst = Dir("cel", 1);
        SyncTargets.WriteMarker(dst, "inne zadanie");
        var job = Job(src, dst);
        job.Pairs[0].RightTarget = new SyncTargetIdentity { Marker = "nie-ten" };
        var plan = SyncEngine.Plan(job, SyncPlanOptions.Unattended);
        Assert.Equal(SyncBlock.TargetIdentity, plan.Pairs[0].Block);
        Run(plan);
        Assert.Equal(2, Count(dst)); // znacznik i stary plik - nic nie doszło
    }

    [Fact]
    public void Matching_marker_runs_and_marker_is_neither_deleted_nor_copied()
    {
        var src = Dir("zrodlo", 4);
        SyncTargets.WriteMarker(src, "znacznik w źródle"); // np. lustro dysku kopii na drugi dysk
        var dst = Dir("cel", 2, prefix: "stary");
        var id = SyncTargets.WriteMarker(dst, "Test");
        var job = Job(src, dst);
        job.Pairs[0].RightTarget = new SyncTargetIdentity { Marker = id };

        var plan = SyncEngine.Plan(job, SyncPlanOptions.Unattended with { Overrides = SyncOverride.DeleteThreshold });
        Assert.Null(plan.Pairs[0].Fatal);
        var result = Run(plan);
        Assert.True(result.Ok, string.Join("\n", result.Errors));
        Assert.Equal(id, SyncTargets.ReadMarker(dst)?.TargetId); // nie usunięty i nie nadpisany znacznikiem źródła
        Assert.Equal(5, Count(dst)); // 4 pliki + znacznik
    }

    [Fact]
    public void Missing_root_without_record_is_created_only_interactively()
    {
        var src = Dir("zrodlo", 3);
        var dst = Path.Combine(Root, "nowy", "kopia");
        var job = Job(src, dst);

        var unattended = SyncEngine.Plan(job, SyncPlanOptions.Unattended);
        Assert.Equal(SyncBlock.TargetIdentity, unattended.Pairs[0].Block);
        var r1 = Run(unattended);
        Assert.Equal(SyncReport.Held, SyncReport.StatusWord(r1));
        Assert.False(Directory.Exists(Path.Combine(Root, "nowy")));

        // Także stara sygnatura (harmonogram sprzed 1.5) jest bez okna.
        Assert.Equal(SyncBlock.TargetIdentity, SyncEngine.Plan(job).Pairs[0].Block);

        var interactive = SyncEngine.Plan(job, Interactive);
        Assert.Null(interactive.Pairs[0].Fatal);
        Assert.Equal("/mnt/dysk", interactive.Pairs[0].CreatesRootOn);
        Assert.Contains(SyncPreview.Describe(interactive), l => l.Alert && l.Text.Contains("nie istnieje"));
        Assert.True(Run(interactive).Ok);
        Assert.Equal(3, Count(dst));
    }

    [Fact]
    public void Recorded_uuid_mismatch_blocks()
    {
        var src = Dir("zrodlo", 3);
        var dst = Dir("cel", 1);
        var job = Job(src, dst, SyncMode.Update);
        job.Pairs[0].RightTarget = new SyncTargetIdentity { FsUuid = "dysk-A", Mount = "/mnt/dysk" };

        Assert.Null(SyncEngine.Plan(job, SyncPlanOptions.Unattended).Pairs[0].Fatal);

        Volumes.Uuid = "dysk-systemowy";
        Volumes.Mount = "/";
        var plan = SyncEngine.Plan(job, SyncPlanOptions.Unattended);
        Assert.Equal(SyncBlock.TargetIdentity, plan.Pairs[0].Block);
        Run(plan);
        Assert.Equal(1, Count(dst));

        // Pominięcie świadome (z okna) przepuszcza.
        Assert.Null(SyncEngine.Plan(job, new SyncPlanOptions(true, SyncOverride.TargetIdentity)).Pairs[0].Fatal);
    }

    [Fact]
    public void Mount_point_is_compared_when_there_is_no_uuid()
    {
        // tmpfs (/run/media/ja) albo udział sieciowy: bez UUID, liczy się punkt montowania.
        var src = Dir("zrodlo", 2);
        var dst = Dir("cel", 1);
        var job = Job(src, dst, SyncMode.Update);
        job.Pairs[0].RightTarget = new SyncTargetIdentity { FsUuid = "dysk-A", Mount = "/run/media/ja/USB" };
        Volumes.Uuid = null;
        Volumes.Mount = "/run";
        Assert.Equal(SyncBlock.TargetIdentity, SyncEngine.Plan(job, SyncPlanOptions.Unattended).Pairs[0].Block);
        Volumes.Mount = "/run/media/ja/USB";
        Assert.Null(SyncEngine.Plan(job, SyncPlanOptions.Unattended).Pairs[0].Fatal);
    }

    [Fact]
    public void Learned_disk_protects_job_without_marker()
    {
        var src = Dir("zrodlo", 3);
        var dst = Dir("cel", 1, prefix: "inny");
        var job = Job(src, dst, SyncMode.Update);

        // Udana synchronizacja do niepustego celu zapamiętuje dysk (bez zapisu konfiguracji).
        Assert.True(Run(SyncEngine.Plan(job, SyncPlanOptions.Unattended)).Ok);
        Assert.Equal("dysk-A", SyncTargets.LoadLearned(job.Id)[SyncSide.Normalize(dst)].Uuid);

        // Dysk odmontowany: ta sama ścieżka jest teraz na dysku systemowym.
        File.WriteAllText(Path.Combine(src, "nowy.txt"), "x");
        Volumes.Uuid = "dysk-systemowy";
        Volumes.Mount = "/";
        var plan = SyncEngine.Plan(job, SyncPlanOptions.Unattended);
        Assert.Equal(SyncBlock.TargetIdentity, plan.Pairs[0].Block);
        Run(plan);
        Assert.False(File.Exists(Path.Combine(dst, "nowy.txt")));
    }

    [Fact]
    public void Empty_target_is_not_learned()
    {
        // Pierwsza synchronizacja do pustego folderu (może to być pusty punkt montowania) niczego nie uczy.
        var src = Dir("zrodlo", 2);
        var dst = Dir("cel");
        var job = Job(src, dst, SyncMode.Update);
        Assert.True(Run(SyncEngine.Plan(job, SyncPlanOptions.Unattended)).Ok);
        Assert.Empty(SyncTargets.LoadLearned(job.Id));
    }

    [Fact]
    public void Target_disappearing_after_preview_is_caught_before_writing()
    {
        var src = Dir("zrodlo", 3);
        var dst = Dir("cel", 1);
        var job = Job(src, dst, SyncMode.Update);
        job.Pairs[0].RightTarget = new SyncTargetIdentity { Marker = SyncTargets.WriteMarker(dst, "Test") };
        var plan = SyncEngine.Plan(job, Interactive);
        Assert.Null(plan.Pairs[0].Fatal);

        File.Delete(Path.Combine(dst, SyncTargets.MarkerName)); // dysk odmontowany w czasie podglądu
        var result = Run(plan);
        Assert.Equal(1, result.SafetyBlocks);
        Assert.Equal(1, Count(dst));
    }

    [Fact]
    public void Two_way_guards_both_sides()
    {
        var a = Dir("a", 2);
        var b = Dir("b", 2, prefix: "b");
        var job = Job(a, b, SyncMode.TwoWay);
        job.Pairs[0].LeftTarget = new SyncTargetIdentity { Marker = "lewy" };
        Assert.Equal(SyncBlock.TargetIdentity, SyncEngine.Plan(job, Interactive).Pairs[0].Block);
        Assert.Equal(2, Count(a));
        Assert.Equal(2, Count(b));
    }

    [Fact]
    public void Marker_is_created_only_with_consent()
    {
        var src = Dir("zrodlo", 2);
        var dst = Dir("cel");
        var job = Job(src, dst);

        Assert.True(Run(SyncEngine.Plan(job, Interactive)).Ok);
        Assert.Null(SyncTargets.ReadMarker(dst)); // sama synchronizacja nie zostawia znacznika
        Assert.True(SyncTargets.ShouldAsk(job));

        // „Nie teraz”: cisza przy tym zadaniu do ponownego uruchomienia (w zadaniu nic się nie zapisuje).
        var later = Job(src, dst);
        SyncTargets.Postpone(later);
        Assert.False(SyncTargets.ShouldAsk(later));
        Assert.Null(later.MarkTargets);
        Assert.True(SyncTargets.ShouldAsk(job));

        // Odmowa: bez znacznika i bez kolejnych pytań.
        var declined = Job(src, dst);
        Assert.True(SyncTargets.AfterRun(declined, consent: false, out _));
        Assert.False(declined.MarkTargets);
        Assert.False(SyncTargets.ShouldAsk(declined));
        Assert.Null(SyncTargets.ReadMarker(dst));
        Assert.Null(declined.Pairs[0].RightTarget);

        // Zgoda: znacznik w folderze, id i dysk w zadaniu.
        Assert.True(SyncTargets.AfterRun(job, consent: true, out var errors));
        Assert.Empty(errors);
        var marker = SyncTargets.ReadMarker(dst);
        Assert.NotNull(marker);
        Assert.Equal("Test", marker.Job);
        Assert.Equal(marker.TargetId, job.Pairs[0].RightTarget?.Marker);
        Assert.Equal("dysk-A", job.Pairs[0].RightTarget?.FsUuid);
        Assert.False(SyncTargets.ShouldAsk(job));
        Assert.Null(SyncTargets.ReadMarker(src)); // źródło lustrzanej nie jest celem

        // Kolejne uruchomienie: znacznik się zgadza, nic do zmiany.
        Assert.Null(SyncEngine.Plan(job, SyncPlanOptions.Unattended).Pairs[0].Fatal);
        Assert.False(SyncTargets.AfterRun(job, consent: null, out _));
    }

    [Fact]
    public void Saving_job_does_not_mark_folder_with_mismatched_marker()
    {
        var dst = Dir("cel");
        var job = Job(Dir("zrodlo", 1), dst);
        job.MarkTargets = true;
        job.Pairs[0].RightTarget = new SyncTargetIdentity { Marker = "zapamietany" };
        Assert.Empty(SyncTargets.Mark(job)); // zapis zadania: znacznik nie powstaje w (może pustym) punkcie montowania
        Assert.Null(SyncTargets.ReadMarker(dst));
        Assert.Equal("zapamietany", job.Pairs[0].RightTarget?.Marker);
    }

    [Fact]
    public void Carry_over_keeps_identity_only_for_unchanged_folders()
    {
        var old = Job("/a", "/b");
        old.Pairs[0].RightTarget = new SyncTargetIdentity { Marker = "x" };
        var same = Job("/a", "/b/");
        SyncTargets.CarryOver(old, same);
        Assert.Equal("x", same.Pairs[0].RightTarget?.Marker);
        var moved = Job("/a", "/c");
        SyncTargets.CarryOver(old, moved);
        Assert.Null(moved.Pairs[0].RightTarget);
    }

    [Theory]
    [InlineData("UUID=\"4c81d1af-40ae\" TARGET=\"/home\"", "4c81d1af-40ae", "/home")]
    [InlineData("UUID=\"\" TARGET=\"/run/media/ja/M\\x20dysk\"", null, "/run/media/ja/M dysk")]
    public void Findmnt_output_is_parsed(string line, string? uuid, string mount)
    {
        var v = SystemVolumeProbe.ParseFindmnt(line);
        Assert.NotNull(v);
        Assert.Equal(uuid, v.Uuid);
        Assert.Equal(mount, v.Mount);
    }

    [Fact]
    public void Real_probe_finds_mount_of_temp_dir()
    {
        if (!OperatingSystem.IsLinux()) return;
        var v = new SystemVolumeProbe().Probe(Path.GetTempPath());
        Assert.NotNull(v);
        Assert.StartsWith("/", v.Mount);
    }
}

[Collection("SyncState")]
public sealed class SyncDeleteLimitTests : SyncTestBase
{
    [Fact]
    public void Deleting_30_percent_with_20_percent_limit_is_held()
    {
        var src = Dir("zrodlo", 14);
        var dst = Dir("cel", 20); // te same nazwy plik000..plik019: 6 do usunięcia = 30%
        foreach (var f in Directory.GetFiles(src)) File.SetLastWriteTimeUtc(Path.Combine(dst, Path.GetFileName(f)), File.GetLastWriteTimeUtc(f));
        var job = Job(src, dst);
        Assert.Equal(20, job.MaxDeletePercent);

        var plan = SyncEngine.Plan(job, SyncPlanOptions.Unattended);
        var pp = plan.Pairs[0];
        Assert.Equal(SyncBlock.DeleteThreshold, pp.Block);
        Assert.Equal(6, pp.DeleteFiles);
        Assert.Equal(20, pp.TargetFiles);
        Assert.True(plan.DeleteLimitHit);
        Assert.False(plan.HasChanges);
        var result = Run(plan);
        Assert.Equal(SyncReport.Held, SyncReport.StatusWord(result));
        Assert.Equal(20, Count(dst));

        // Z okna: „Usuń mimo to” bez ponownej analizy.
        var again = SyncEngine.Plan(job, new SyncPlanOptions(true));
        Assert.True(again.DeleteLimitHit);
        again.ReleaseDeleteLimit();
        Assert.False(again.DeleteLimitHit);
        Assert.Equal(6, again.Deletes);
        Assert.True(Run(again).Ok);
        Assert.Equal(14, Count(dst));
    }

    [Fact]
    public void Override_flag_skips_the_limit()
    {
        var src = Dir("zrodlo", 10);
        var dst = Dir("cel", 20);
        var plan = SyncEngine.Plan(Job(src, dst), new SyncPlanOptions(true, SyncOverride.DeleteThreshold));
        Assert.Null(plan.Pairs[0].Fatal);
        Assert.Equal(10, plan.Deletes);
    }

    [Fact]
    public void Deleted_folder_counts_all_its_files()
    {
        var src = Dir("zrodlo", 10);
        var dst = Dir("cel", 10);
        foreach (var f in Directory.GetFiles(src)) File.SetLastWriteTimeUtc(Path.Combine(dst, Path.GetFileName(f)), File.GetLastWriteTimeUtc(f));
        var sub = Path.Combine(dst, "stary");
        Directory.CreateDirectory(sub);
        for (int i = 0; i < 5; i++) File.WriteAllText(Path.Combine(sub, $"{i}.txt"), "x");
        var plan = SyncEngine.Plan(Job(src, dst), SyncPlanOptions.Unattended);
        Assert.Equal(5, plan.Pairs[0].DeleteFiles); // jedno usunięcie folderu = 5 plików z 15 (33%)
        Assert.Equal(SyncBlock.DeleteThreshold, plan.Pairs[0].Block);
    }

    /// <summary>Obie strony takie same i zapamiętane, potem na jednej znika <paramref name="gone"/> plików.</summary>
    SyncJob TwoWayAfterLoss(int files, int gone, bool left)
    {
        var a = Dir("lewy", files);
        var b = Dir("prawy");
        var job = Job(a, b, SyncMode.TwoWay);
        Assert.True(Run(SyncEngine.Plan(job, new SyncPlanOptions(true))).Ok);
        Assert.Equal(files, Count(b));
        foreach (var f in Directory.GetFiles(left ? a : b).Order().Take(gone)) File.Delete(f);
        return job;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Two_way_counts_each_side_separately(bool left)
    {
        // Razem byłoby 30 z 170 (17,6%), czyli poniżej limitu 20%.
        var job = TwoWayAfterLoss(100, 30, left);
        var pp = SyncEngine.Plan(job, SyncPlanOptions.Unattended).Pairs[0];
        Assert.Equal(SyncBlock.DeleteThreshold, pp.Block);
        Assert.Equal((30, 100), (pp.DeleteFiles, pp.TargetFiles));
        Assert.Contains($"„{(left ? pp.Pair.Right : pp.Pair.Left)}”", pp.Fatal); // strona, z której zniknęłyby pliki
        Assert.Empty(pp.Actions);
    }

    [Fact]
    public void Two_way_within_the_limit_is_not_held()
    {
        var plan = SyncEngine.Plan(TwoWayAfterLoss(100, 20, left: true), SyncPlanOptions.Unattended);
        Assert.Null(plan.Pairs[0].Fatal);
        Assert.Equal(20, plan.Deletes);
    }

    [Fact]
    public void Two_way_with_two_small_sides_is_still_checked_together()
    {
        // Każda strona ma mniej niż 10 plików, ale razem 5 z 13 (38%): tak było wstrzymywane i tak zostaje.
        var pp = SyncEngine.Plan(TwoWayAfterLoss(9, 5, left: true), SyncPlanOptions.Unattended).Pairs[0];
        Assert.Equal(SyncBlock.DeleteThreshold, pp.Block);
        Assert.Equal((5, 13), (pp.DeleteFiles, pp.TargetFiles));
    }

    [Fact]
    public void Small_target_is_not_checked()
    {
        var src = Dir("zrodlo", 1);
        var dst = Dir("cel", 5);
        var plan = SyncEngine.Plan(Job(src, dst), SyncPlanOptions.Unattended);
        Assert.Null(plan.Pairs[0].Fatal); // 4 z 5 (80%), ale cel ma mniej niż 10 plików
        Assert.Equal(4, plan.Deletes);
    }

    [Fact]
    public void Zero_turns_the_limit_off()
    {
        var src = Dir("zrodlo", 1);
        var dst = Dir("cel", 30);
        var job = Job(src, dst);
        job.MaxDeletePercent = 0;
        Assert.Null(SyncEngine.Plan(job, SyncPlanOptions.Unattended).Pairs[0].Fatal);
    }

    [Theory]
    [InlineData(20, 6, 20, true)]
    [InlineData(20, 4, 20, false)] // dokładnie 20% - jeszcze w limicie
    [InlineData(20, 5, 20, true)]
    [InlineData(20, 9, 9, false)] // mały cel
    [InlineData(0, 100, 100, false)]
    [InlineData(100, 100, 100, false)]
    public void Limit_arithmetic(int max, int deleted, int target, bool exceeded) =>
        Assert.Equal(exceeded, SyncEngine.DeleteLimitExceeded(max, deleted, target));

    [Fact]
    public void Empty_side_block_is_a_safety_block()
    {
        var src = Dir("zrodlo");
        var dst = Dir("cel", 3);
        var plan = SyncEngine.Plan(Job(src, dst), SyncPlanOptions.Unattended);
        Assert.Equal(SyncBlock.EmptySide, plan.Pairs[0].Block);
        Assert.True(plan.CanOverride);
        Assert.Equal(SyncOverride.EmptySide, plan.Overrides());
        Assert.Equal(SyncReport.Held, SyncReport.StatusWord(Run(plan)));
        Assert.Equal(3, Count(dst));
    }

    [Fact]
    public void Missing_source_is_an_error_not_a_safety_block()
    {
        var plan = SyncEngine.Plan(Job(Path.Combine(Root, "brak"), Dir("cel", 1)), SyncPlanOptions.Unattended);
        Assert.Equal(SyncBlock.Error, plan.Pairs[0].Block);
        Assert.Equal("błędy", SyncReport.StatusWord(Run(plan)));
    }
}

[Collection("SyncState")]
public sealed class SyncCompatibilityTests : SyncTestBase
{
    [Fact]
    public void Old_config_without_new_fields_loads_with_defaults()
    {
        Directory.CreateDirectory(ConfigService.Dir);
        File.WriteAllText(Path.Combine(ConfigService.Dir, "config.json"), """
        {
          "SyncJobs": [
            {
              "Id": "abc123def456",
              "Name": "Kopia",
              "Mode": "Mirror",
              "Pairs": [ { "Left": "/home/ja/Dokumenty", "Right": "/mnt/dysk/Dokumenty" } ],
              "Excludes": [],
              "Schedules": [ { "Kind": "Daily", "Time": "21:00", "Day": "Sunday", "IntervalMinutes": 60 } ],
              "VersionKeepDays": 30
            }
          ]
        }
        """);
        var cfg = ConfigService.Load();
        var job = Assert.Single(cfg.SyncJobs);
        Assert.Equal(SyncJob.DefaultMaxDeletePercent, job.MaxDeletePercent);
        Assert.Null(job.MarkTargets);
        Assert.Null(job.Pairs[0].LeftTarget);
        Assert.Null(job.Pairs[0].RightTarget);

        // Zapis bez nowych pustych pól (poza limitem) i odczyt z powrotem.
        job.Pairs[0].RightTarget = new SyncTargetIdentity { Marker = "m1", FsUuid = "u1", Mount = "/mnt/dysk" };
        job.MarkTargets = true;
        var json = JsonSerializer.Serialize(job);
        Assert.DoesNotContain("LeftTarget", json);
        var back = JsonSerializer.Deserialize<SyncJob>(json)!;
        Assert.Equal("m1", back.Pairs[0].RightTarget?.Marker);
        Assert.Equal("u1", back.Pairs[0].RightTarget?.FsUuid);
        Assert.True(back.MarkTargets);
    }

    [Fact]
    public void Held_status_round_trips_through_history_and_status()
    {
        var job = Job(Dir("zrodlo", 2), Path.Combine(Root, "brak-celu"));
        var result = SyncRunner.RunUnattended(job, new DeletingTrash());
        Assert.NotNull(result);
        Assert.Equal(1, result.SafetyBlocks);
        Assert.Contains(L.T("wstrzymano"), result.Summary());

        var e = Assert.Single(SyncHistory.Load());
        Assert.Equal(SyncReport.Held, e.Status);
        Assert.Contains("zabezpieczenie", e.StatusText);
        Assert.True(e.Scheduled);
        Assert.Contains("wstrzymano (zabezpieczenie)", File.ReadAllText(e.ReportPath!));

        var status = SyncRunner.LoadStatus(job);
        Assert.Equal(SyncReport.Held, status?.Outcome);
        Assert.False(status?.Ok);
        var row = Assert.Single(SyncPlanRow.For(new[] { WithSchedule(job) }, DateTime.Now));
        Assert.Equal("HELD", row.StatusKey);
    }

    /// <summary>Panel synchronizacji podmieniał wiersze przy każdym powrocie do okna i gubił kliknięcie w pole wyboru.</summary>
    [Fact]
    public void Plan_rows_are_replaced_only_when_something_shown_changed()
    {
        var job = WithSchedule(Job(Dir("zrodlo", 2), Path.Combine(Root, "cel")));
        var now = DateTime.Now;
        List<SyncPlanRow> Rows() => SyncPlanRow.For(new[] { job }, now);
        var shown = Rows();
        Assert.True(SyncPlanRow.Same(shown, Rows()));
        Assert.False(SyncPlanRow.Same(shown, []));

        job.Name = "nowa nazwa"; // zadanie zmieniane w miejscu: ten sam obiekt
        Assert.False(SyncPlanRow.Same(shown, Rows()));
        shown = Rows();
        SyncRunner.Record(job, new SyncResult(), scheduled: true);
        Assert.False(SyncPlanRow.Same(shown, Rows()));
        shown = Rows();
        Assert.True(SyncPlanRow.Same(shown, Rows()));

        // Po imporcie ustawień zadanie to nowy obiekt, choć wygląda tak samo: uruchomić trzeba nowy.
        var old = job;
        job = System.Text.Json.JsonSerializer.Deserialize<SyncJob>(System.Text.Json.JsonSerializer.Serialize(old))!;
        Assert.False(SyncPlanRow.Same(shown, Rows()));
    }

    static SyncJob WithSchedule(SyncJob j)
    {
        j.Schedules.Add(new SyncSchedule());
        return j;
    }

    [Fact]
    public void Old_history_lines_still_load_and_filter()
    {
        Directory.CreateDirectory(SyncEngine.StateDir);
        File.WriteAllLines(SyncHistory.HistoryFile, new[]
        {
            """{"JobId":"a","JobName":"A","Started":"2026-12-01T10:00:00","Seconds":1,"Status":"OK","Scheduled":false,"Files":1,"Folders":0,"Bytes":5,"Errors":0,"Report":""}""",
            """{"JobId":"a","JobName":"A","Started":"2026-12-02T10:00:00","Seconds":1,"Status":"błędy","Scheduled":true,"Files":0,"Folders":0,"Bytes":0,"Errors":2,"Report":""}""",
            """{"JobId":"a","JobName":"A","Started":"2026-12-03T10:00:00","Seconds":1,"Status":"wstrzymano","Scheduled":true,"Files":0,"Folders":0,"Bytes":0,"Errors":1,"Report":""}""",
        });
        var all = SyncHistory.Load();
        Assert.Equal(3, all.Count);
        var now = new DateTime(2026, 12, 10);
        Assert.Single(SyncHistoryFilter.Apply(all, 0, 1, now));
        Assert.Equal(2, SyncHistoryFilter.Apply(all, 0, 2, now).Count);
        var held = Assert.Single(SyncHistoryFilter.Apply(all, 0, 3, now));
        Assert.Equal(SyncReport.Held, held.Status);
        Assert.Equal(4, SyncHistoryFilter.Outcomes.Length);
    }

    [Fact]
    public void Old_status_file_without_outcome_still_works()
    {
        var old = JsonSerializer.Deserialize<SyncStatus>("""{"LastRunUtc":"2026-12-01T10:00:00Z","Ok":false,"Summary":"błędów 1","Scheduled":true}""")!;
        Assert.Null(old.Outcome);
        var next = SyncStatus.Next(old, DateTime.UtcNow, false, "x", scheduled: false, SyncReport.Held);
        Assert.Equal(SyncReport.Held, next.Outcome);
        Assert.False(next.LastScheduledOk);
    }
}
