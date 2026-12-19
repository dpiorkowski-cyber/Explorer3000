using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

/// <summary>Remote rclone jako cel (E3, D32): adresy, lista, zadanie wrażliwe i pełny przebieg na prawdziwym rclone.</summary>
[Collection("SyncState")]
public sealed class RcloneSideTests : SyncTestBase
{
    [Fact]
    public void Parses_and_combines_addresses()
    {
        Assert.True(RclonePath.IsRclone("rclone:proton:Kopie/Dom"));
        Assert.True(RclonePath.IsRclone("rclone:gdrive:"));
        Assert.False(RclonePath.IsRclone("rclone:"));
        Assert.False(RclonePath.IsRclone("/home/ja/rclone:x"));
        Assert.False(RclonePath.IsRclone("rclone:-x:a")); // nie wygląda jak opcja
        Assert.Equal("rclone:proton:Kopie/Dom", RclonePath.Canonical(" rclone:proton:Kopie/Dom/ "));
        Assert.Equal("proton:Kopie/Dom", RclonePath.Arg("rclone:proton:Kopie/Dom"));
        Assert.Equal("rclone:proton:Kopie/a/b.txt", RclonePath.Combine("rclone:proton:Kopie", "a" + Path.DirectorySeparatorChar + "b.txt"));
        Assert.Equal("rclone:proton:x.txt", RclonePath.Combine("rclone:proton:", "x.txt"));
        Assert.Equal("rclone:s:/x", RclonePath.Combine("rclone:s:/", "x"));
        Assert.Equal("rclone:s:/srv/x", RclonePath.Combine("rclone:s:/srv", "x"));
        Assert.True(RclonePath.IsSameOrInside("rclone:p:a/b", "rclone:p:a"));
        Assert.True(RclonePath.IsSameOrInside("rclone:p:a", "rclone:p:"));
        Assert.False(RclonePath.IsSameOrInside("rclone:p:ab", "rclone:p:a"));
        Assert.False(RclonePath.IsSameOrInside("rclone:q:a", "rclone:p:a"));
        Assert.True(SyncSide.IsServerPath("rclone:p:a"));
        Assert.Equal("rclone:p:a", SyncSide.Normalize("rclone:p:a/"));
    }

    [Fact]
    public void Error_message_without_log_prefix()
    {
        Assert.Equal("Failed to lsjson: directory not found",
            RcloneCli.Describe(3, "2026/12/19 14:05:22 NOTICE: Failed to lsjson: directory not found\n"));
        Assert.Equal("x.txt: brak miejsca", RcloneCli.Describe(1, "2026/12/19 14:05:22 ERROR : x.txt: brak miejsca"));
        Assert.Contains("7", RcloneCli.Describe(7, ""));
    }

    [Fact]
    public void Listing_skips_service_folders_and_excluded_trees()
    {
        var json = """
        [
        {"Path":"a","Name":"a","Size":-1,"ModTime":"2026-01-02T03:04:05Z","IsDir":true},
        {"Path":"a/x.txt","Name":"x.txt","Size":3,"ModTime":"2026-01-02T03:04:05.5+01:00","IsDir":false},
        {"Path":"a/node_modules","Name":"node_modules","Size":0,"ModTime":"2026-01-02T03:04:05Z","IsDir":true},
        {"Path":"a/node_modules/m.js","Name":"m.js","Size":9,"ModTime":"2026-01-02T03:04:05Z","IsDir":false},
        {"Path":".explorer3000-kosz","Name":".explorer3000-kosz","Size":0,"ModTime":"2026-01-02T03:04:05Z","IsDir":true},
        {"Path":".explorer3000-kosz/2026-01-01/y.txt","Name":"y.txt","Size":1,"ModTime":"2026-01-02T03:04:05Z","IsDir":false},
        {"Path":"b.txt.e3sync-tmp","Name":"b.txt.e3sync-tmp","Size":1,"ModTime":"2026-01-02T03:04:05Z","IsDir":false}
        ]
        """.Replace(".e3sync-tmp", SyncEngine.TempSuffix);
        var items = RcloneSide.ParseListing(json);
        var filter = new SyncFilter(["*\\node_modules\\"], []);
        var entries = RcloneSide.BuildEntries(items, filter, [], null);
        var sep = Path.DirectorySeparatorChar;
        Assert.Equal(new[] { "a", $"a{sep}x.txt" }, entries.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(new DateTime(2026, 1, 2, 2, 4, 5, 500, DateTimeKind.Utc), entries[$"a{sep}x.txt"].Modified);
        Assert.Equal(3, entries[$"a{sep}x.txt"].Size);
    }

    static SyncPair Pair(string l, string r) => new() { Left = l, Right = r };

    [Fact]
    public void Sensitive_job_needs_crypt_remote()
    {
        var remotes = new List<RcloneRemote> { new("tajne", "crypt"), new("gdrive", "drive") };
        var mounts = new List<MountLine> { new("gdrive:", "/home/ja/Chmura/gdrive", "fuse.rclone", ""), new("tajne:", "/home/ja/Chmura/tajne", "fuse.rclone", "") };
        string? Check(SyncJob j, SyncPair p) => SyncSensitive.Problem(j, p, () => remotes, () => mounts);

        var job = new SyncJob { Sensitive = true, Mode = SyncMode.Mirror };
        Assert.Null(Check(job, Pair("/home/ja/klucze", "rclone:tajne:kopia")));
        Assert.Contains("gdrive", Check(job, Pair("/home/ja/klucze", "rclone:gdrive:kopia")));
        Assert.Contains("brak", Check(job, Pair("/home/ja/klucze", "rclone:brak:kopia")));
        Assert.NotNull(Check(job, Pair("/home/ja/klucze", "/home/ja/Chmura/gdrive/kopia"))); // montowanie rclone bez crypt
        Assert.Null(Check(job, Pair("/home/ja/klucze", "/home/ja/Chmura/tajne/kopia")));
        Assert.Null(Check(job, Pair("/home/ja/klucze", "/mnt/dysk/kopia")));
        Assert.Null(Check(job, Pair("rclone:gdrive:zrodlo", "/mnt/dysk/kopia"))); // lustrzana czyta lewą stronę
        Assert.NotNull(Check(new SyncJob { Sensitive = true, Mode = SyncMode.TwoWay }, Pair("rclone:gdrive:zrodlo", "/mnt/dysk/kopia")));
        Assert.Null(Check(new SyncJob { Sensitive = false }, Pair("/a", "rclone:gdrive:kopia")));
    }

    static bool HaveRclone()
    {
        try { return RcloneCli.RunRaw(["version"], default, TimeSpan.FromSeconds(20)).Code == 0; }
        catch { return false; }
    }

    [Fact]
    public void Mirror_to_rclone_remote_with_bin_and_held_sensitive_job()
    {
        if (!OperatingSystem.IsLinux() || !HaveRclone()) return; // rclone tylko tam, gdzie jest zainstalowany
        Environment.SetEnvironmentVariable("RCLONE_CONFIG_E3KTEST_TYPE", "local");
        try
        {
            var src = Dir("zrodlo", 3);
            Directory.CreateDirectory(Path.Combine(src, "pod"));
            File.WriteAllText(Path.Combine(src, "pod", "z spacją.txt"), "abc");
            var remoteDir = Path.Combine(Root, "chmura");
            var target = $"rclone:e3ktest:{remoteDir}/Kopia";
            var job = Job(src, target);

            var plan = SyncEngine.Plan(job, new SyncPlanOptions(Interactive: true));
            Assert.All(plan.Pairs, p => Assert.Null(p.Fatal));
            var r = Run(plan);
            Assert.True(r.Ok, string.Join("; ", r.Errors));
            Assert.Equal(4, r.Copied);
            Assert.Equal("abc", File.ReadAllText(Path.Combine(remoteDir, "Kopia", "pod", "z spacją.txt")));

            // Bez zmian: daty zachowane, nic do zrobienia.
            var again = SyncEngine.Plan(job, new SyncPlanOptions(Interactive: true));
            Assert.Empty(again.Pairs.SelectMany(p => p.Actions));

            // Zmiana i usunięcie: stara wersja i usunięty plik w koszu synchronizacji.
            File.WriteAllText(Path.Combine(src, "plik000.txt"), "nowa treść");
            File.SetLastWriteTimeUtc(Path.Combine(src, "plik000.txt"), DateTime.UtcNow.AddMinutes(5));
            File.Delete(Path.Combine(src, "plik001.txt"));
            var r2 = Run(SyncEngine.Plan(job, new SyncPlanOptions(Interactive: true, Overrides: SyncOverride.DeleteThreshold)));
            Assert.True(r2.Ok, string.Join("; ", r2.Errors));
            Assert.Equal("nowa treść", File.ReadAllText(Path.Combine(remoteDir, "Kopia", "plik000.txt")));
            Assert.False(File.Exists(Path.Combine(remoteDir, "Kopia", "plik001.txt")));
            var bin = Path.Combine(remoteDir, "Kopia", SyncBin.Name, DateTime.Now.ToString("yyyy-MM-dd"));
            Assert.Equal("zawartość 0", File.ReadAllText(Path.Combine(bin, "plik000.txt")));
            Assert.True(File.Exists(Path.Combine(bin, "plik001.txt")));
            // Kosz nie wraca jako zmiana do usunięcia.
            Assert.Empty(SyncEngine.Plan(job, new SyncPlanOptions(Interactive: true)).Pairs.SelectMany(p => p.Actions));

            // Zadanie wrażliwe: remote typu local to nie crypt - para wstrzymana, nic nie wysłane.
            File.WriteAllText(Path.Combine(src, "tajne.txt"), "x");
            job.Sensitive = true;
            var held = SyncEngine.Plan(job, new SyncPlanOptions(Interactive: true));
            Assert.Equal(SyncBlock.Sensitive, held.Pairs[0].Block);
            Assert.True(held.Pairs[0].IsSafetyBlock);
            Assert.False(held.Pairs[0].Overridable);
            Run(held);
            Assert.False(File.Exists(Path.Combine(remoteDir, "Kopia", "tajne.txt")));
        }
        finally
        {
            Environment.SetEnvironmentVariable("RCLONE_CONFIG_E3KTEST_TYPE", null);
        }
    }

    [Fact]
    public void Missing_remote_folder_is_created_and_bad_remote_holds_pair()
    {
        if (!OperatingSystem.IsLinux() || !HaveRclone()) return;
        var src = Dir("zrodlo2", 1);
        var bad = SyncEngine.Plan(Job(src, "rclone:nie-ma-takiego-e3k:x"), new SyncPlanOptions(Interactive: true));
        Assert.NotNull(bad.Pairs[0].Fatal);
        Assert.Equal(SyncBlock.Error, bad.Pairs[0].Block);
    }
}
