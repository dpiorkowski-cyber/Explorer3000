using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

/// <summary>Audyt 2026-12: przegląd po scaleniu poprawek synchronizacji z poprawkami ustawień.</summary>
[Collection("SyncState")]
public sealed class AuditSyncReviewTests : SyncTestBase
{
    static bool Linux => OperatingSystem.IsLinux() && Environment.UserName != "root";
    static string ConfigPath => Path.Combine(ConfigService.Dir, "config.json");
    const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    /// <summary>Zadanie z wersjami (7 dni), którego przebieg zastępuje jeden plik.</summary>
    SyncJob VersionedJob(string versions)
    {
        var src = Dir("zrodlo", 2);
        var job = Job(src, Dir("cel", 2));
        job.Versioning = true;
        job.VersioningFolder = versions;
        job.VersionKeepDays = 7;
        File.WriteAllText(Path.Combine(src, "plik000.txt"), "nowsza, dłuższa treść");
        return job;
    }

    [Fact]
    public void Synchronization_does_not_lift_the_protection_of_settings_that_could_not_be_read()
    {
        if (!Linux) return;
        var precious = AppConfig.CreateDefault();
        precious.Pinned.Add(new PinnedFolder { Path = "/dane/cenny" });
        ConfigService.Save(precious);
        File.SetUnixFileMode(ConfigPath, UnixFileMode.None);
        var inMemory = ConfigService.Load(); // domyślne: pliku nie dało się odczytać, więc program go nie zapisuje
        File.SetUnixFileMode(ConfigPath, Private);

        var result = Run(SyncEngine.Plan(VersionedJob(Dir("wersje")), new SyncPlanOptions(Interactive: true)));
        ConfigService.Save(inMemory);

        Assert.True(result.Ok, string.Join("\n", result.Errors));
        Assert.Contains(ConfigService.Load().Pinned, p => p.Path == "/dane/cenny");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Without_readable_settings_retention_waits_because_another_job_may_use_the_folder(bool damaged)
    {
        if (!Linux) return;
        var folder = Dir("wersje");
        var old = Path.Combine(folder, SyncVersions.VersionName("ich plik.txt", DateTime.Now.AddDays(-30)));
        File.WriteAllText(old, "jedyna wersja");
        var job = VersionedJob(folder);
        ConfigService.Save(AppConfig.CreateDefault());
        if (damaged) File.WriteAllText(ConfigPath, "{ to nie jest json");
        else File.SetUnixFileMode(ConfigPath, UnixFileMode.None);

        SyncResult result;
        try { result = Run(SyncEngine.Plan(job, new SyncPlanOptions(Interactive: true))); }
        finally { File.SetUnixFileMode(ConfigPath, Private); }

        Assert.True(result.Ok, string.Join("\n", result.Errors));
        Assert.True(File.Exists(old));
        Assert.Empty(Directory.GetFiles(ConfigService.Dir, "config.json.broken*")); // sam odczyt nie robi kopii
    }

    [Fact]
    public void Deleting_many_files_from_one_server_folder_lists_that_folder_once()
    {
        var server = new CountingSide(Enumerable.Range(0, 50).Select(i => $"plik{i}.txt"));
        var plan = new SyncPairPlan { Pair = new SyncPair { Left = "/nic", Right = server.Root } };
        foreach (var name in server.Files)
        {
            plan.Actions.Add(new SyncAction(SyncActionKind.DeleteRight, name, false, 1, false, ""));
            plan.RightExpected[name] = CountingSide.File;
        }
        var recheck = new SyncRecheck(plan, new CountingSide([]), server, default);

        foreach (var a in plan.Actions)
        {
            Assert.Null(recheck.Delete(a));
            server.Files.Remove(a.Relative);
            recheck.Removed(a);
            Assert.Equal("", recheck.Delete(a)); // usuniętego już nie ma także na zapamiętanej liście
        }

        Assert.Equal(1, server.Listings);
    }

    sealed class CountingSide(IEnumerable<string> files) : SyncSide
    {
        public static readonly SyncEngine.Entry File = new(false, 1, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        public readonly List<string> Files = files.ToList();
        public int Listings;

        public override string Root => "sftp://test/cel";
        public override bool IsRemote => true;
        public override string ScanKey => Root;
        public override bool CaseInsensitive => false;
        public override bool IsFat => false;
        public override bool PreservesTimes => true;
        public override bool Exists() => true;
        public override bool CanCreate() => true;
        public override void EnsureRoot() { }
        public override string PathOf(string relative) => Root + "/" + relative;
        public override Dictionary<string, SyncEngine.Entry> Scan(SyncFilter filter, SyncScanNotes notes, CancellationToken ct, SyncEngine.ScanCounter? counter = null) => new();
        public override void CreateDirectory(string relative, CancellationToken ct) { }
        public override List<SyncListed>? List(string relativeDir, CancellationToken ct)
        {
            Listings++;
            return Files.Select(f => new SyncListed(f, false, File)).ToList();
        }
    }
}
