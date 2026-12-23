using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Synchronizacja, wersje i kosz nie zastępują pliku, który pojawił się w celu między sprawdzeniem „nic tam nie ma”
/// a zapisem (drugie zadanie, inny program). Wyścigi jak w <see cref="MoveNoReplaceTests"/>.
/// </summary>
[Collection("SyncState")]
public sealed class SyncNoReplaceTests : SyncTestBase
{
    const int Rounds = 300;

    static void Together(Action first, Action second)
    {
        using var start = new Barrier(2);
        Exception? failed = null;
        Thread Worker(Action action)
        {
            var t = new Thread(() =>
            {
                start.SignalAndWait();
                try { action(); }
                catch (Exception ex) { failed = ex; }
            });
            t.Start();
            return t;
        }
        var a = Worker(first);
        var b = Worker(second);
        a.Join();
        b.Join();
        Assert.Null(failed);
    }

    [Fact]
    public void Sync_bin_does_not_replace_a_file_that_appeared_under_the_chosen_name()
    {
        var now = DateTime.Now;
        int lost = 0;
        for (int r = 0; r < Rounds; r++)
        {
            var root = Dir($"r{r}");
            File.WriteAllText(Path.Combine(root, "x"), "nasz");
            var day = Directory.CreateDirectory(Path.Combine(root, SyncBin.Name, now.ToString("yyyy-MM-dd"))).FullName;
            var taken = Path.Combine(day, "x");
            bool created = false;
            Together(
                () => SyncBin.Move(root, "x", now),
                () =>
                {
                    try
                    {
                        using var w = new StreamWriter(new FileStream(taken, FileMode.CreateNew));
                        w.Write("cudzy");
                        created = true;
                    }
                    catch (IOException) { }
                });
            if (created && File.ReadAllText(taken) != "cudzy") lost++;
        }
        Assert.Equal(0, lost);
    }

    [Fact]
    public void Two_runs_putting_versions_into_one_folder_keep_both()
    {
        var folder = Dir("wersje");
        var stamp = DateTime.Now;
        var a = Dir("a");
        var b = Dir("b");
        int lost = 0;
        for (int r = 0; r < Rounds; r++)
        {
            var name = $"x{r}.txt";
            File.WriteAllText(Path.Combine(a, name), "a");
            File.WriteAllText(Path.Combine(b, name), "b");
            Together(
                () => Assert.Empty(new SyncVersions.Trash([(a, folder)], stamp).Recycle([Path.Combine(a, name)])),
                () => Assert.Empty(new SyncVersions.Trash([(b, folder)], stamp).Recycle([Path.Combine(b, name)])));
            if (Directory.GetFiles(folder, $"x{r}*").Length != 2) lost++;
        }
        Assert.Equal(0, lost);
    }

    [Fact]
    public void Two_jobs_marking_one_target_agree_on_its_identity()
    {
        int lost = 0;
        for (int r = 0; r < Rounds; r++)
        {
            var root = Dir($"cel{r}");
            string first = "", second = "";
            Together(() => first = SyncTargets.WriteMarker(root, "a"), () => second = SyncTargets.WriteMarker(root, "b"));
            if (first != second || SyncTargets.ReadMarker(root)?.TargetId != first) lost++;
            Assert.Single(Directory.GetFiles(root));
        }
        Assert.Equal(0, lost);
    }

    [Fact]
    public void Damaged_marker_is_still_replaced()
    {
        var root = Dir("uszkodzony");
        File.WriteAllText(Path.Combine(root, SyncTargets.MarkerName), "{ śmieci");
        var id = SyncTargets.WriteMarker(root, "a");
        Assert.Equal(id, SyncTargets.ReadMarker(root)!.TargetId);
    }

    [Fact]
    public void Two_restores_to_one_name_do_not_delete_each_others_file()
    {
        var target = Dir("cel");
        var folder = Dir("wersje");
        var store = new SyncVersionStore { Folder = folder, Root = target, Targets = [target], DefaultTarget = target };
        var content = new string('x', 64 * 1024);
        for (int r = 0; r < 50; r++)
        {
            var file = Path.Combine(folder, $"p{r}.txt");
            File.WriteAllText(file, content);
            var version = new SyncVersion(file, $"p{r}.txt", new DateTime(2026, 1, 2, 3, 4, 0), content.Length);
            var done = new List<string>();
            void Restore()
            {
                try
                {
                    var path = SyncVersionsBrowser.RestoreAsCopy(store, version, target);
                    lock (done) done.Add(path);
                }
                catch (IOException) { } // drugi zajął nazwę - wolno odmówić
            }
            Together(Restore, Restore);
            Assert.NotEmpty(done);
            Assert.All(done, p => Assert.Equal(content, File.ReadAllText(p)));
        }
        Assert.Empty(Directory.GetFiles(target, "*" + SyncEngine.TempSuffix));
    }

    [Fact]
    public void Rclone_upload_does_not_overwrite_a_file_that_appeared_after_the_check()
    {
        var local = Path.Combine(Root, "nasz.txt");
        File.WriteAllText(local, "nasz plik");
        WithRcloneRace($"\"$1\" == copyto && \" $* \" == *\" {local} \"*", "e3k-wyscig.txt", (side, taken) =>
        {
            Assert.ThrowsAny<IOException>(() => side.Upload(local, "e3k-wyscig.txt", null, null, default));
            Assert.Equal("cudzy", File.ReadAllText(taken));
        });
    }

    [Fact]
    public void Rclone_move_to_bin_does_not_overwrite_a_version_that_appeared_after_the_check()
    {
        var now = new DateTime(2026, 12, 23);
        WithRcloneRace("\"$1\" == moveto", $"{SyncBin.Name}/2026-12-23/plik.txt", (side, taken) =>
        {
            var file = side.PathOf("plik.txt")["rclone:e3krace:".Length..];
            File.WriteAllText(file, "nasz plik");
            Assert.ThrowsAny<IOException>(() => side.MoveToBin("plik.txt", default, now));
            Assert.Equal("cudzy", File.ReadAllText(taken));
            Assert.Equal("nasz plik", File.ReadAllText(file));
        });
    }

    /// <summary>Atrapa rclone: tuż przed poleceniem pasującym do warunku ktoś inny tworzy plik w celu, potem rusza prawdziwy rclone.</summary>
    void WithRcloneRace(string condition, string takenRelative, Action<RcloneSide, string> test)
    {
        if (!OperatingSystem.IsLinux()) return;
        try { if (RcloneCli.RunRaw(["version"], default, TimeSpan.FromSeconds(20)).Code != 0) return; }
        catch { return; }
        var cloud = Dir("chmura");
        var taken = Path.Combine(cloud, takenRelative);
        var stub = Path.Combine(Root, "rclone-atrapa");
        File.WriteAllText(stub, $$"""
            #!/usr/bin/env bash
            if [[ {{condition}} ]]; then
              mkdir -p '{{Path.GetDirectoryName(taken)}}'
              printf 'cudzy' > '{{taken}}'
            fi
            exec rclone "$@"
            """.Replace("\r", "") + "\n");
        File.SetUnixFileMode(stub, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var oldExe = Environment.GetEnvironmentVariable("EXPLORER3000_RCLONE");
        Environment.SetEnvironmentVariable("RCLONE_CONFIG_E3KRACE_TYPE", "local");
        Environment.SetEnvironmentVariable("EXPLORER3000_RCLONE", stub);
        try { test(new RcloneSide($"rclone:e3krace:{cloud}", default), taken); }
        finally
        {
            Environment.SetEnvironmentVariable("EXPLORER3000_RCLONE", oldExe);
            Environment.SetEnvironmentVariable("RCLONE_CONFIG_E3KRACE_TYPE", null);
        }
    }

    /// <summary>Folder wersji na innym, pełnym dysku. Uruchamia się w <c>tools/test-fs.sh</c>.</summary>
    [Fact]
    public void Version_move_to_a_full_disk_keeps_the_original_and_leaves_no_truncated_version_full_disk()
    {
        if (Environment.GetEnvironmentVariable("E3K_SMALLFS_DIR") is not { Length: > 0 } small) return;
        var folder = Directory.CreateDirectory(Path.Combine(small, "wersje-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        try
        {
            var src = Dir("zrodlo");
            var file = Path.Combine(src, "duzy.bin");
            File.WriteAllBytes(file, new byte[4 * 1024 * 1024]); // dysk ma 2 MB

            var errors = new SyncVersions.Trash([(src, folder)], DateTime.Now).Recycle([file]);

            Assert.Single(errors);
            Assert.Equal(4 * 1024 * 1024, new FileInfo(file).Length);
            Assert.Empty(Directory.GetFiles(folder, "*", SearchOption.AllDirectories));
        }
        finally { Directory.Delete(folder, true); }
    }
}
