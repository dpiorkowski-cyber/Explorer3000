using System.Diagnostics;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

/// <summary>Kosz, który liczy wywołania i usuwa.</summary>
sealed class CountingTrash : ISyncTrash
{
    public int Count;
    public IReadOnlyDictionary<string, string> Recycle(IReadOnlyList<string> paths)
    {
        foreach (var p in paths)
        {
            Count++;
            if (Directory.Exists(p)) Directory.Delete(p, true);
            else if (File.Exists(p)) File.Delete(p);
        }
        return new Dictionary<string, string>();
    }
}

/// <summary>Kosz systemu, który zawsze odmawia (np. dysk bez prawa zapisu w katalogu głównym).</summary>
sealed class FailingTrash : ISyncTrash
{
    public IReadOnlyDictionary<string, string> Recycle(IReadOnlyList<string> paths) =>
        paths.ToDictionary(p => p, _ => "Permission denied: /mnt/backup/.Trash-1000");
}

/// <summary>Synchroniczny IProgress (Progress&lt;T&gt; raportuje na wątkach puli, z opóźnieniem).</summary>
sealed class InlineProgress<T>(Action<T> a) : IProgress<T>
{
    readonly object _gate = new();
    public void Report(T value) { lock (_gate) a(value); }
}

/// <summary>
/// Odzyskane testy silnika synchronizacji (synctest, t-sync, copytest, reporttest z wersji 1.2-1.5):
/// filtr „uwzględnij”, wersjonowanie, kosz synchronizacji, przesunięcie o godzinę, FIFO, postęp kopiowania i skanu, podgląd.
/// </summary>
[Collection("SyncState")]
public sealed class RecoveredSyncEngineTests : SyncTestBase
{
    readonly CountingTrash _trash = new();

    /// <summary>Plan z okna (cel może powstać), bez limitu usuwania.</summary>
    static SyncPlan P(SyncJob job) =>
        SyncEngine.Plan(job, new SyncPlanOptions(Interactive: true, Overrides: SyncOverride.DeleteThreshold));

    SyncResult RunJob(SyncJob job) => SyncEngine.Execute(P(job), _trash);

    static string Mk(string root, string rel, string content = "x", DateTime? time = null)
    {
        var p = Path.Combine(root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, content);
        File.SetLastWriteTimeUtc(p, time ?? DateTime.UtcNow.AddHours(-1));
        return p;
    }

    static bool Has(string root, string rel) => File.Exists(Path.Combine(root, rel)) || Directory.Exists(Path.Combine(root, rel));

    SyncJob J(string l, string r, SyncMode mode = SyncMode.Mirror) =>
        new() { Name = "t", Mode = mode, Pairs = { new SyncPair { Left = l, Right = r } } };

    // ---------------------------------------------------------------- synctest

    [Fact]
    public void Include_jpg_mirror_touches_only_filtered_files()
    {
        string l = Path.Combine(Root, "1L"), r = Path.Combine(Root, "1R");
        Mk(l, "a.jpg"); Mk(l, "b.txt"); Mk(l, "sub/c.jpg"); Mk(l, "sub/d.txt"); Mk(l, "inny/e.txt");
        Mk(r, "z.jpg"); Mk(r, "z.txt"); Mk(r, "stary/q.txt");
        var job = J(l, r);
        job.Includes.Add("*.jpg");
        var res = RunJob(job);
        Assert.True(Has(r, "a.jpg"));
        Assert.True(Has(r, "sub/c.jpg"));
        Assert.False(Has(r, "b.txt"));
        Assert.False(Has(r, "sub/d.txt"));
        Assert.False(Has(r, "inny"), "folder bez pasujących plików nie powstaje");
        Assert.False(Has(r, "z.jpg"), "z.jpg usunięty (nie ma go po lewej)");
        Assert.True(Has(r, "z.txt"), "z.txt poza filtrem - nietknięty");
        Assert.True(Has(r, "stary/q.txt"));
        Assert.Empty(res.Errors);
    }

    [Fact]
    public void Include_folder_copies_whole_content_and_mirror_keeps_folders_with_skipped_content()
    {
        string l = Path.Combine(Root, "2L"), r = Path.Combine(Root, "2R");
        Mk(l, "Docs/x.txt"); Mk(l, "Docs/g/y.bin"); Mk(l, "Inne/z.txt"); Mk(l, "luzem.txt");
        Mk(r, "Docs/stary.txt");
        var job = J(l, r);
        job.Includes.Add(@"\Docs\");
        RunJob(job);
        Assert.True(Has(r, "Docs/x.txt"));
        Assert.True(Has(r, "Docs/g/y.bin"));
        Assert.False(Has(r, "Docs/stary.txt"));
        Assert.False(Has(r, "Inne"));
        Assert.False(Has(r, "luzem.txt"));
    }

    [Fact]
    public void Star_include_means_no_filter_and_exclude_wins()
    {
        Assert.False(new SyncFilter(null, new[] { "*" }).HasIncludes);
        string l = Path.Combine(Root, "3L"), r = Path.Combine(Root, "3R");
        Mk(l, "a.jpg"); Mk(l, "b.jpg");
        var job = J(l, r);
        job.Includes.Add("*.jpg");
        job.Excludes.Add("b.jpg");
        RunJob(job);
        Assert.True(Has(r, "a.jpg"));
        Assert.False(Has(r, "b.jpg"));
    }

    [Fact]
    public void Versions_in_pair_folder_on_overwrite_and_delete()
    {
        string l = Path.Combine(Root, "4L"), r = Path.Combine(Root, "4R");
        Mk(l, "x.txt", "nowe", DateTime.UtcNow.AddMinutes(-5));
        Mk(r, "x.txt", "stare-dluzsze", DateTime.UtcNow.AddDays(-2));
        Mk(r, "y.txt", "do-usuniecia");
        Mk(r, "folder/a.txt", "A"); Mk(r, "folder/b/c.txt", "C");
        var job = J(l, r);
        job.Versioning = true;
        var res = RunJob(job);
        var vdir = Path.Combine(r, SyncVersions.Name);
        var versions = Directory.Exists(vdir)
            ? Directory.GetFiles(vdir, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(vdir, f)).ToList()
            : new List<string>();
        Assert.Equal("nowe", File.ReadAllText(Path.Combine(r, "x.txt")));
        var xv = Assert.Single(versions, v => v.StartsWith("x.txt ") && v.EndsWith(".txt"));
        Assert.Equal("stare-dluzsze", File.ReadAllText(Path.Combine(vdir, xv)));
        Assert.Contains(versions, v => v.StartsWith("y.txt "));
        Assert.False(Has(r, "y.txt"));
        Assert.Contains(versions, v => v.StartsWith(Path.Combine("folder", "a.txt ")));
        Assert.Contains(versions, v => v.StartsWith(Path.Combine("folder", "b", "c.txt ")));
        Assert.False(Has(r, "folder"));
        Assert.Equal(0, _trash.Count); // kosz systemu nieużyty
        Assert.Empty(res.Errors);
        Assert.Contains(res.Log, e => e.Action.Contains("wersji"));
        // Kolejne uruchomienie: folder wersji nie jest synchronizowany ani usuwany.
        Assert.False(P(job).All.Any());
        Assert.Single(versions.Select(v => SyncVersions.StampOf(Path.GetFileName(v))).Distinct());
    }

    [Fact]
    public void Own_version_folder_two_way_delete_on_left()
    {
        string l = Path.Combine(Root, "5L"), r = Path.Combine(Root, "5R"), v = Path.Combine(Root, "5V");
        Mk(l, "a.txt", "A"); Mk(l, "b.txt", "B");
        Directory.CreateDirectory(r); // obustronna nie tworzy brakującej strony (1.5)
        var job = J(l, r, SyncMode.TwoWay);
        job.Versioning = true;
        job.VersioningFolder = v;
        RunJob(job);
        Assert.True(Has(r, "a.txt") && Has(r, "b.txt"));
        File.Delete(Path.Combine(l, "a.txt"));
        RunJob(job);
        var vs = Directory.Exists(v) ? Directory.GetFiles(v, "*", SearchOption.AllDirectories) : Array.Empty<string>();
        Assert.False(Has(r, "a.txt"));
        Assert.Contains(vs, f => Path.GetFileName(f).StartsWith("a.txt "));
        Assert.False(Has(r, SyncVersions.Name));
        Assert.False(Has(l, SyncVersions.Name));
    }

    [Fact]
    public void Version_names_and_cleaning()
    {
        var t = new DateTime(2026, 12, 17, 15, 30, 12);
        Assert.Equal("plan.xlsx 2026-12-17 153012.xlsx", SyncVersions.VersionName("plan.xlsx", t));
        Assert.Equal("Makefile 2026-12-17 153012", SyncVersions.VersionName("Makefile", t));
        Assert.Equal(t, SyncVersions.StampOf("plan.xlsx 2026-12-17 153012.xlsx"));
        Assert.Equal(t, SyncVersions.StampOf("Makefile 2026-12-17 153012"));
        Assert.Null(SyncVersions.StampOf("plan.xlsx"));

        var dir = Path.Combine(Root, "6");
        var now = DateTime.Now;
        Mk(dir, SyncVersions.VersionName("stary.txt", now.AddDays(-40)));
        Mk(dir, Path.Combine("pod", SyncVersions.VersionName("stary2.txt", now.AddDays(-31))));
        Mk(dir, SyncVersions.VersionName("nowy.txt", now.AddDays(-3)));
        Mk(dir, "zwykly.txt");
        SyncVersions.Clean(dir, 0, true, now);
        Assert.Equal(4, Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Length); // 0 dni = nic
        SyncVersions.Clean(dir, 30, false, now);
        Assert.Empty(Directory.GetFiles(dir, "stary*", SearchOption.AllDirectories));
        Assert.True(Has(dir, SyncVersions.VersionName("nowy.txt", now.AddDays(-3))));
        Assert.True(Has(dir, "zwykly.txt"));
        Assert.False(Has(dir, "pod"), "pusty podfolder usunięty");
    }

    [Fact]
    public void Version_folder_validation()
    {
        string l = Path.Combine(Root, "7L"), r = Path.Combine(Root, "7R");
        SyncJob Jv(string? f) => new() { Pairs = { new() { Left = l, Right = r } }, Versioning = true, VersioningFolder = f };
        Assert.Null(SyncVersions.Problem(Jv(null)));
        Assert.Null(SyncVersions.Problem(Jv(Path.Combine(Root, "wersje"))));
        Assert.NotNull(SyncVersions.Problem(Jv(Path.Combine(r, "w"))));
        Assert.NotNull(SyncVersions.Problem(Jv(Root)));
        Assert.NotNull(SyncVersions.Problem(Jv("sftp://ja@serwer/w")));
        Assert.NotNull(SyncVersions.Problem(Jv("wersje")));
        Assert.Null(SyncVersions.Problem(new SyncJob { Pairs = { new() { Left = l, Right = r } }, VersioningFolder = Path.Combine(r, "w") }));
    }

    [Fact]
    public void FreeFileSync_import_reads_versioning_and_includes()
    {
        var ffs = Path.Combine(Root, "zadanie.ffs_gui");
        File.WriteAllText(ffs, """
            <?xml version="1.0" encoding="utf-8"?>
            <FreeFileSync XmlType="GUI" XmlFormat="17">
              <Synchronize>
                <Differences LeftOnly="right" LeftNewer="right" RightNewer="right" RightOnly="right"/>
                <DeletionPolicy>Versioning</DeletionPolicy>
                <VersioningFolder Style="TimeStamp-File" MaxAge="14">D:\Wersje</VersioningFolder>
              </Synchronize>
              <Filter>
                <Include><Item>*.jpg</Item><Item>\Docs\</Item></Include>
                <Exclude><Item>*\thumbs.db</Item></Exclude>
              </Filter>
              <FolderPairs><Pair><Left>C:\A</Left><Right>D:\B</Right></Pair></FolderPairs>
            </FreeFileSync>
            """);
        var imp = FfsImport.Load(ffs);
        Assert.True(imp.Job.Versioning);
        Assert.Equal(@"D:\Wersje", imp.Job.VersioningFolder);
        Assert.Equal(14, imp.Job.VersionKeepDays);
        Assert.Equal(new[] { "*.jpg", @"\Docs\" }, imp.Job.Includes);
        Assert.Empty(imp.Warnings);
    }

    [Fact]
    public void Old_job_json_without_new_fields_and_default_fields_not_written()
    {
        var json = """{"SyncJobs":[{"Id":"abc","Name":"x","Mode":"Mirror","Pairs":[{"Left":"C:\\a","Right":"D:\\b"}]}]}""";
        var cfg = ConfigService.Parse(json);
        var j = cfg.SyncJobs[0];
        Assert.False(j.Versioning);
        Assert.Empty(j.Includes);
        Assert.Equal(30, j.VersionKeepDays);
        Assert.Null(j.VersioningFolder);
        var back = ConfigService.Serialize(cfg);
        Assert.DoesNotContain("\"Versioning\"", back);
        Assert.DoesNotContain("VersioningFolder", back);
    }

    [Fact]
    public void History_job_tree_groups_search_and_deleted_jobs()
    {
        var cfg = new AppConfig
        {
            SyncGroups = new() { "Lokal na D", "Lokal na D/Zdjęcia", "Rzadkie" },
            SyncJobs = new()
            {
                new SyncJob { Id = "a", Name = "pulpit", Group = "Lokal na D" },
                new SyncJob { Id = "b", Name = "obrazy", Group = "Lokal na D/Zdjęcia" },
                new SyncJob { Id = "c", Name = "VisualStudio", Group = "Rzadkie" },
                new SyncJob { Id = "d", Name = "luźne" },
            },
        };
        var entries = new List<SyncHistoryEntry>
        {
            new() { JobId = "x", JobName = "stare zdjęcia" },
            new() { JobId = "a", JobName = "pulpit" },
        };
        var t = SyncHistoryFilter.JobTree(cfg, entries, null);
        Assert.Equal("Wszystkie zadania|Lokal na D|    Zdjęcia|        obrazy|    pulpit|Rzadkie|    VisualStudio|luźne|Usunięte zadania|    stare zdjęcia",
            string.Join("|", t.Select(c => c.Display)));
        var grp = t.First(c => c.Name == "Lokal na D");
        Assert.True(grp.IsGroup);
        Assert.True(grp.Ids!.SetEquals(new[] { "a", "b" }));
        Assert.Null(t[0].Ids);

        var s = SyncHistoryFilter.JobTree(cfg, entries, "zdję");
        // „Zdjęcia” pasuje nazwą grupy (obrazy), „stare zdjęcia” nazwą usuniętego zadania.
        Assert.Equal("Wszystkie pasujące (2)|Lokal na D|    Zdjęcia|        obrazy|Usunięte zadania|    stare zdjęcia", string.Join("|", s.Select(c => c.Display)));
        Assert.True(s[0].Ids!.SetEquals(new[] { "b", "x" }));
        var none = SyncHistoryFilter.JobTree(cfg, entries, "nic-takiego");
        Assert.Single(none);
        Assert.Empty(none[0].Ids!);
        var filtered = SyncHistoryFilter.Apply(entries, 0, 0, DateTime.Now, s[0].Ids);
        Assert.Equal("x", Assert.Single(filtered).JobId);
    }

    // ---------------------------------------------------------------- t-sync

    [Fact]
    public void Mountinfo_parsing_and_mount_lookup()
    {
        var m = FileSystems.ParseMountInfo("36 35 98:0 /mnt1 /mnt/moj\\040dysk rw,noatime master:1 - vfat /dev/sdb1 rw,errors=continue");
        Assert.Equal("/mnt/moj dysk", m?.MountPoint);
        Assert.Equal("vfat", m?.FsType);
        var m2 = FileSystems.ParseMountInfo("22 1 0:21 / /proc rw,nosuid shared:5 - proc proc rw");
        Assert.True(m2 is { MountPoint: "/proc", FsType: "proc" });
        Assert.Null(FileSystems.ParseMountInfo("abc"));
        Assert.Equal("/media/zażółć", FileSystems.Unescape("/media/zażółć"));
        Assert.Equal("a\tb\\c", FileSystems.Unescape("a\\011b\\134c"));
        var list = new List<MountEntry> { new("/", "ext4"), new("/media/usb", "vfat"), new("/media/usb2", "exfat") };
        Assert.Equal("vfat", FileSystems.MountOf("/media/usb/x", list)?.FsType);
        Assert.Equal("exfat", FileSystems.MountOf("/media/usb2/x", list)?.FsType); // prefiks nazwy to nie folder
        Assert.Equal("ext4", FileSystems.MountOf("/home/a", list)?.FsType);
    }

    [Fact]
    public void Sync_bin_move_versions_folders_and_cleaning()
    {
        var root = Dir("bin");
        Mk(root, "a/b.txt");
        var moved = SyncBin.Move(root, Path.Combine("a", "b.txt"), new DateTime(2026, 12, 1));
        Assert.True(File.Exists(moved));
        Assert.Contains(Path.Combine(SyncBin.Name, "2026-12-01", "a"), moved);
        Mk(root, "a/b.txt", "y");
        var moved2 = SyncBin.Move(root, Path.Combine("a", "b.txt"), new DateTime(2026, 12, 1));
        Assert.True(File.Exists(moved2));
        Assert.NotEqual(moved, moved2);
        Directory.CreateDirectory(Path.Combine(root, "dir", "sub"));
        var movedDir = SyncBin.Move(root, "dir", new DateTime(2026, 12, 20));
        Assert.True(Directory.Exists(Path.Combine(movedDir, "sub")));
        SyncBin.Clean(root, new DateTime(2027, 1, 5)); // 01.12 starsze niż 30 dni, 20.12 nie
        Assert.False(Directory.Exists(Path.Combine(root, SyncBin.Name, "2026-12-01")));
        Assert.True(Directory.Exists(Path.Combine(root, SyncBin.Name, "2026-12-20")));
    }

    [Fact]
    public void Refusing_system_trash_falls_back_to_sync_bin()
    {
        var l = Dir("fb-left"); var r = Dir("fb-right");
        var t0 = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        Mk(l, "keep.txt", "new version", t0.AddHours(3));
        Mk(r, "keep.txt", "old", t0);
        Mk(r, "extra.txt", "remove me", t0);
        Directory.CreateDirectory(Path.Combine(r, "extradir", "x"));
        var job = J(l, r);
        var res = SyncEngine.Execute(P(job), new FailingTrash());
        Assert.True(res.Ok, string.Join(" | ", res.Errors));
        Assert.Equal("new version", File.ReadAllText(Path.Combine(r, "keep.txt")));
        var day = Path.Combine(r, SyncBin.Name, DateTime.Now.ToString("yyyy-MM-dd"));
        Assert.Equal("old", File.ReadAllText(Path.Combine(day, "keep.txt")));
        Assert.True(File.Exists(Path.Combine(day, "extra.txt")));
        Assert.False(File.Exists(Path.Combine(r, "extra.txt")));
        Assert.True(Directory.Exists(Path.Combine(day, "extradir", "x")));
        Assert.Contains(res.Log, x => x.Action.Contains(SyncBin.Name));
        var again = P(job);
        Assert.False(again.HasChanges, string.Join(", ", again.All.Select(a => $"{a.Kind}:{a.Relative}")));
        // Kosz w źródle też nie jest kopiowany.
        Mk(l, Path.Combine(SyncBin.Name, "2026-01-01", "z.txt"), "z");
        Assert.False(P(job).HasChanges);
        // Kosz działa - bez kosza synchronizacji.
        Mk(r, "extra2.txt", "x", t0);
        var res2 = SyncEngine.Execute(P(job), new DeletingTrash());
        Assert.True(res2.Ok);
        Assert.False(File.Exists(Path.Combine(r, "extra2.txt")));
        Assert.False(File.Exists(Path.Combine(day, "extra2.txt")));
    }

    [Fact]
    public void Hour_shift_option_ignores_exactly_one_hour()
    {
        var l = Dir("h-left"); var r = Dir("h-right");
        var t0 = new DateTime(2026, 3, 1, 10, 0, 0, DateTimeKind.Utc);
        Mk(l, "a.txt", "same", t0); Mk(r, "a.txt", "same", t0.AddHours(1).AddSeconds(1));
        Mk(l, "b.txt", "same", t0); Mk(r, "b.txt", "same", t0.AddHours(-1));
        Mk(l, "c.txt", "same", t0); Mk(r, "c.txt", "same", t0.AddMinutes(50)); // nie pełna godzina
        Mk(l, "d.txt", "diff1", t0); Mk(r, "d.txt", "diff22", t0.AddHours(1)); // inny rozmiar
        var off = P(J(l, r)).All.Select(a => a.Relative).OrderBy(x => x).ToList();
        Assert.Equal(new[] { "a.txt", "b.txt", "c.txt", "d.txt" }, off);
        var shifted = J(l, r);
        shifted.IgnoreHourShift = true;
        var on = P(shifted).All.Select(a => a.Relative).OrderBy(x => x).ToList();
        Assert.Equal(new[] { "c.txt", "d.txt" }, on);
        Mk(r, "a.txt", "same", t0.AddHours(1).AddSeconds(5));
        Assert.Contains(P(shifted).All, a => a.Relative == "a.txt");
    }

    [Fact]
    public void Fifo_in_source_is_skipped_and_copy_does_not_hang()
    {
        if (OperatingSystem.IsWindows()) return;
        var l = Dir("f-left"); var r = Dir("f-right");
        Mk(l, "normal.txt");
        using (var p = Process.Start("mkfifo", Path.Combine(l, "pipe"))) p.WaitForExit();
        Mk(l, "empty.txt", "");
        var plan = P(J(l, r));
        Assert.Contains(plan.Pairs[0].Skipped, s => s.EndsWith("pipe"));
        Assert.DoesNotContain(plan.All, a => a.Relative == "pipe");
        Assert.Contains(plan.All, a => a.Relative == "empty.txt");
        var task = Task.Run(() => SyncEngine.Execute(plan, new DeletingTrash()));
        Assert.True(task.Wait(TimeSpan.FromSeconds(20)), "synchronizacja się zawiesiła");
        Assert.Contains(task.Result.Log, x => x.Action.StartsWith("Pominięto") && x.Path.EndsWith("pipe"));
    }

    // ---------------------------------------------------------------- copytest (zmniejszony)

    [Fact]
    public void Copy_keeps_bytes_and_times_reports_progress_and_cancels_cleanly()
    {
        var a = Dir("A"); var b = Path.Combine(Root, "B");
        Directory.CreateDirectory(Path.Combine(a, "sub"));
        var big = Path.Combine(a, "sub", "duzy.bin");
        var rnd = new Random(1);
        using (var fs = File.Create(big))
        {
            var buf = new byte[1 << 20];
            for (int i = 0; i < 24; i++) { rnd.NextBytes(buf); fs.Write(buf); }
            fs.Write(buf, 0, 12345); // rozmiar niewyrównany do sektora
        }
        var t = new DateTime(2024, 5, 6, 7, 8, 10, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(big, t);
        Mk(a, "maly.txt", "abc", t);
        var job = J(a, b);

        int reports = 0; string? lastDescribe = null;
        var progress = new InlineProgress<SyncProgress>(p =>
        {
            reports++;
            if (p.Target.Length > 0) lastDescribe = p.Describe();
        });
        var res = SyncEngine.Execute(P(job), new DeletingTrash(), progress);
        var bigB = Path.Combine(b, "sub", "duzy.bin");
        Assert.True(res.Ok, string.Join("; ", res.Errors));
        Assert.Equal(2, res.Copied);
        Assert.True(File.ReadAllBytes(big).AsSpan().SequenceEqual(File.ReadAllBytes(bigB)));
        Assert.Equal(t, File.GetLastWriteTimeUtc(bigB));
        Assert.Equal(t, File.GetLastWriteTimeUtc(Path.Combine(b, "maly.txt")));
        Assert.True(reports > 2, $"raportów postępu: {reports}");
        Assert.NotNull(lastDescribe);
        Assert.StartsWith("Z:   " + a, lastDescribe);
        Assert.Contains("\nDo: " + b, lastDescribe);
        Assert.Empty(Directory.EnumerateFiles(b, "*" + SyncEngine.TempSuffix, SearchOption.AllDirectories));

        // Przerwanie przy dużym pliku: bez pliku i bez pliku tymczasowego.
        // (Postęp w trakcie pliku co 100 ms - lokalnie 24 MB kopiuje się szybciej, więc przerwanie na starcie tego pliku.)
        Directory.Delete(b, true);
        var cts = new CancellationTokenSource();
        var cancelling = new InlineProgress<SyncProgress>(p => { if (p.Target.EndsWith("duzy.bin")) cts.Cancel(); });
        var res2 = SyncEngine.Execute(P(job), new DeletingTrash(), cancelling, cts.Token);
        Assert.True(res2.Cancelled);
        Assert.False(File.Exists(bigB));
        Assert.True(!Directory.Exists(b) || !Directory.EnumerateFiles(b, "*" + SyncEngine.TempSuffix, SearchOption.AllDirectories).Any());
    }

    // ---------------------------------------------------------------- reporttest: dziennik, skan, podgląd

    [Fact]
    public void Execute_writes_journal_entries()
    {
        var l = Dir("L"); var r = Dir("R");
        Mk(l, "a.txt", "A"); Mk(l, "sub/b.txt", "BB"); Mk(r, "old.txt", "O");
        var res = Run(P(J(l, r)));
        Assert.True(res.Ok, string.Join("; ", res.Errors));
        Assert.Equal(2, res.Log.Count(e => e.Action == "Skopiowano"));
        Assert.Contains(res.Log, e => e.Action.StartsWith("Usunięto") && e.Path.EndsWith("old.txt"));
        Assert.Contains(res.Log, e => e.Action == "Utworzono folder" && e.Path.EndsWith("sub"));
        Assert.Equal(2, res.Log.First(e => e.Path.EndsWith("b.txt")).Bytes);
    }

    [Fact]
    public void Scan_progress_statistics_and_estimate()
    {
        var sl = Dir("sL"); var sr = Dir("sR");
        for (int d = 0; d < 20; d++)
        {
            Directory.CreateDirectory(Path.Combine(sl, "d" + d));
            for (int f = 0; f < 50; f++) File.WriteAllText(Path.Combine(sl, "d" + d, $"f{f}.txt"), new string('x', 10));
        }
        Directory.CreateDirectory(Path.Combine(sr, "d0"));
        for (int f = 0; f < 30; f++) File.WriteAllText(Path.Combine(sr, "d0", $"f{f}.txt"), new string('x', 10));
        var r2 = Dir("sR2");
        var job = new SyncJob { Name = "skan", Mode = SyncMode.Mirror, Pairs = { new SyncPair { Left = sl, Right = sr }, new SyncPair { Left = Path.Combine(sl, "d1"), Right = r2 } } };
        var reports = new List<SyncScanProgress>();
        var plan = SyncEngine.Plan(job, new SyncPlanOptions(Interactive: true), default, new InlineProgress<SyncScanProgress>(reports.Add));
        Assert.Equal(1000 + 30 + 50, plan.ScannedFiles);
        var lastPair1 = reports.Last(x => x.Pair == 1);
        Assert.Equal(1000, lastPair1.LeftFiles);
        Assert.Equal(30, lastPair1.RightFiles);
        Assert.Equal(10_000, lastPair1.LeftBytes);
        var lastAll = reports.Last();
        Assert.Equal(2, lastAll.Pair);
        Assert.Equal(1080, lastAll.TotalFiles);
        Assert.Equal(1000 - 30 + 50, plan.Copies);
        Assert.All(plan.Pairs, p => Assert.Null(p.Fatal));
        SyncRunner.SaveScanStats(job, plan);
        var st = SyncRunner.LoadScanStats(job);
        Assert.Equal(1080, st?.Files);
        var est = SyncRunner.ScanEstimate(st, 540, TimeSpan.FromSeconds(10));
        Assert.NotNull(est);
        Assert.Equal(0.5, est!.Value.Fraction, 3);
        Assert.Equal(TimeSpan.FromSeconds(10), est.Value.Remaining);
        Assert.Equal(0.99, SyncRunner.ScanEstimate(st, 5000, TimeSpan.FromSeconds(10))?.Fraction);
        Assert.Null(SyncRunner.ScanEstimate(null, 5, TimeSpan.FromSeconds(10)));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            SyncEngine.Plan(job, new SyncPlanOptions(Interactive: true), cts.Token, new InlineProgress<SyncScanProgress>(_ => { })));
        SyncRunner.Forget(job);
    }

    [Fact]
    public void Preview_rows_filters_and_description()
    {
        Assert.Equal("plik", SyncPreview.Pl(1, "plik", "pliki", "plików"));
        Assert.Equal("b", SyncPreview.Pl(3, "a", "b", "c"));
        Assert.Equal("b", SyncPreview.Pl(22, "a", "b", "c"));
        Assert.All(new long[] { 5, 12, 14, 112, 0, 11 }, n => Assert.Equal("c", SyncPreview.Pl(n, "a", "b", "c")));

        var pl = Path.Combine(Root, "Źródło"); var pr = Path.Combine(Root, "Kopia");
        var old = DateTime.UtcNow.AddDays(-3);
        for (int i = 0; i < 12; i++) Mk(pl, Path.Combine("Projekty", $"p{i}.txt"), "nowy", old);
        Mk(pl, Path.Combine("Zdjęcia", "a.jpg"), "jpg", old);
        Mk(pl, "zmieniony.txt", "nowa wersja", DateTime.UtcNow.AddHours(-1));
        Mk(pr, "zmieniony.txt", "stara", old);
        Mk(pr, "stary.txt", "do usunięcia", old);
        Mk(pr, Path.Combine("StaryFolder", "x.txt"), "x", old);
        Mk(pr, Path.Combine("StaryFolder", "y.txt"), "y", old);
        var job = new SyncJob { Name = "podgląd", Mode = SyncMode.Mirror, Pairs = { new SyncPair { Left = pl, Right = pr } } };

        var plan = P(job);
        var rows = SyncPreview.Rows(plan);
        Assert.Equal(plan.Pairs[0].Actions.Count, rows.Count);
        Assert.Equal(13, SyncPreview.Count(rows, SyncChange.Copy));
        Assert.Equal(1, SyncPreview.Count(rows, SyncChange.Update));
        Assert.Equal(2, SyncPreview.Count(rows, SyncChange.Delete));
        Assert.Equal(2, SyncPreview.Count(rows, SyncChange.Folder));
        var p0 = rows.First(x => x.Name == "p0.txt");
        Assert.Equal("Projekty", p0.Folder);
        Assert.NotNull(p0.Modified);
        Assert.True(Math.Abs((p0.Modified!.Value.ToUniversalTime() - old).TotalSeconds) < 2);
        Assert.Equal("Kopiuj →", p0.Action);
        var del = rows.First(x => x.Name == "StaryFolder");
        Assert.Equal(SyncChange.Delete, del.Change);
        Assert.Equal(2, del.Bytes);
        Assert.True(del.IsDirectory);
        Assert.Equal(Path.Combine(pr, "StaryFolder"), del.Target);

        var lines = SyncPreview.Describe(plan).Select(x => x.Text).ToList();
        var all = string.Join(" | ", lines);
        Assert.True(lines.Any(x => x.StartsWith($"Do „{pr}” trafi 13 nowych plików") && x.Contains("powstaną 2 nowe foldery")), all);
        Assert.True(lines.Any(x => x.StartsWith($"1 plik w „{pr}” zostanie zastąpiony nowszą wersją")), all);
        Assert.True(lines.Any(x => x.StartsWith($"Z „{pr}” znikną 2 elementy") && x.Contains("w tym 1 folder z całą zawartością") && x.Contains("bo nie ma ich w")), all);
        Assert.True(lines.Any(x => x.StartsWith("Najwięcej zmian w: Projekty (12), Zdjęcia (1)")), all);
        Run(plan);
        Assert.Equal(new[] { "Foldery są takie same - nie ma nic do zrobienia." }, SyncPreview.Describe(P(job)).Select(x => x.Text));
    }
}
