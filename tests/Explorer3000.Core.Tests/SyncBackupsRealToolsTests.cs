using System.Diagnostics;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Kopie restic i libvirt na prawdziwych programach (bez atrap). Uruchamiane tylko, gdy restic / virsh są w systemie
/// (libvirt: połączenie qemu:///session, maszyna definiowana na czas testu i usuwana) - gdzie ich nie ma, testy
/// kończą się od razu.
/// </summary>
[Collection("SyncState")]
public sealed class SyncBackupsRealToolsTests : SyncTestBase, IDisposable
{
    readonly ISecretStore? _oldSecrets = SyncBackups.Secrets;
    readonly Func<IReadOnlyList<string>, CancellationToken, (int, string, string)> _oldRunner = RootHelper.Runner;
    readonly string _oldConf = BtrfsSourceSnapshot.ConfigPath;

    public new void Dispose()
    {
        SyncBackups.Secrets = _oldSecrets;
        RootHelper.Runner = _oldRunner;
        BtrfsSourceSnapshot.ConfigPath = _oldConf;
        base.Dispose();
    }

    static bool Has(string exe, params string[] args)
    {
        if (!OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("EXPLORER3000_SKIP_REAL_TOOLS") == "1") return false;
        try
        {
            var psi = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            p.StandardOutput.ReadToEnd();
            p.StandardError.ReadToEnd();
            return p.WaitForExit(30000) && p.ExitCode == 0;
        }
        catch { return false; }
    }

    static string Sh(string exe, params string[] args)
    {
        var psi = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEndAsync();
        var e = p.StandardError.ReadToEndAsync();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new Exception($"{exe} {string.Join(' ', args)}: {e.Result}");
        return o.Result;
    }

    [Fact]
    public void Real_restic_backup_retention_check_snapshots_and_restore()
    {
        if (!Has("restic", "version")) return;
        var src = Dir("źródło restic", 3);
        File.WriteAllText(Path.Combine(src, "z spacją.txt"), "pierwsza");
        var repo = Path.Combine(Root, "repo restic");
        var secrets = new MemSecretStore();
        SyncBackups.Secrets = secrets;
        var job = new SyncJob
        {
            Name = "restic", Kind = SyncJobKind.Restic,
            Backup = new SyncBackupSettings { Sources = { src }, Target = repo, Check = true, KeepDaily = 1, KeepWeekly = 0, KeepMonthly = 0 },
        };
        secrets.Set(ResticBackup.PasswordTarget(job), "restic", "hasło z $ i spacją");

        var r = SyncRunner.RunUnattended(job, new DeletingTrash())!;
        Assert.True(r.Ok, string.Join("\n", r.Errors));
        Assert.Equal(4, r.Copied);
        Assert.Contains(r.Log, l => l.Action.Contains("Utworzono repozytorium") || l.Action.Contains("Created"));
        Assert.True(File.Exists(Path.Combine(repo, "config")));

        File.WriteAllText(Path.Combine(src, "z spacją.txt"), "druga wersja");
        File.WriteAllText(Path.Combine(src, "nowy.txt"), "nowy");
        r = SyncRunner.RunUnattended(job, new DeletingTrash())!;
        Assert.True(r.Ok, string.Join("\n", r.Errors));
        Assert.Equal(1, r.Copied);
        Assert.Equal(1, r.Overwritten);
        Assert.Equal(1, r.Deleted); // keep-daily 1: z dwóch dzisiejszych migawek zostaje nowsza

        var snaps = ResticBackup.Snapshots(job);
        Assert.Single(snaps);
        Assert.Equal(src, snaps[0].Paths.Single());

        var restored = Path.Combine(Root, "przywrócone");
        ResticBackup.Restore(job, snaps[0].Id, restored);
        Assert.Equal("druga wersja", File.ReadAllText(Path.Combine(restored + src, "z spacją.txt")));
        Assert.Equal("nowy", File.ReadAllText(Path.Combine(restored + src, "nowy.txt")));

        secrets.Set(ResticBackup.PasswordTarget(job), "restic", "złe");
        r = SyncRunner.RunUnattended(job, new DeletingTrash())!;
        Assert.False(r.Ok);
        Assert.Contains(r.Errors, e => e.Contains("hasło") || e.Contains("password"));
    }

    SyncJob ResticJob(string source, string repo)
    {
        var job = new SyncJob { Name = "restic", Kind = SyncJobKind.Restic, Backup = new SyncBackupSettings { Sources = { source }, Target = repo, Check = true } };
        var secrets = new MemSecretStore();
        SyncBackups.Secrets = secrets;
        secrets.Set(ResticBackup.PasswordTarget(job), "restic", "tajne");
        return job;
    }

    [Fact]
    public void Real_restic_finds_and_extracts_earlier_versions_also_with_pattern_characters_in_the_name()
    {
        if (!Has("restic", "version")) return;
        var src = Dir("źródło wersji", 0);
        var name = OperatingSystem.IsWindows() ? "raport [1].txt" : @"raport [1] *a? \b.txt";
        var file = Path.Combine(src, "sub", name);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(Path.Combine(src, "sub", "raport 1 xa.txt"), "inny plik"); // pasowałby do wzorca
        var job = ResticJob(src, Path.Combine(Root, "repo wersji"));
        var first = new DateTime(2026, 12, 14, 9, 0, 0);
        foreach (var (text, day) in new[] { ("pierwsza", 0), ("druga wersja", 1) })
        {
            File.WriteAllText(file, text);
            File.SetLastWriteTime(file, first.AddDays(day));
            Assert.True(SyncRunner.RunUnattended(job, new DeletingTrash())!.Ok);
        }
        File.WriteAllText(file, "trzecia");

        var source = Assert.Single(FileVersions.Sources(file, [job]));
        var found = FileVersions.Merge(source.Find!(CancellationToken.None), file);
        Assert.Equal([first.AddDays(1), first], found.Select(v => v.Modified));
        var into = Dir("wyjęte", 0);
        var restored = found[1].Extract!(into, CancellationToken.None);
        Assert.Equal((name, "pierwsza", first), (Path.GetFileName(restored), File.ReadAllText(restored), File.GetLastWriteTime(restored)));
        Assert.Single(Directory.GetFiles(into, "*", SearchOption.AllDirectories));
        Assert.Empty(FileVersions.Sources(Path.Combine(Root, "obok.txt"), [job]));
    }

    [Fact]
    public void Real_restic_missing_disk_is_an_error_not_a_new_empty_repository()
    {
        if (!Has("restic", "version")) return;
        var disk = Dir("dysk", 0);
        var repo = Path.Combine(disk, "repo");
        var job = ResticJob(Dir("dane", 2), repo);
        Assert.True(SyncRunner.RunUnattended(job, new DeletingTrash())!.Ok);

        // Dysk odłączony, został pusty punkt montowania: kiedyś „OK” i nowe repozytorium na dysku systemowym.
        Directory.Move(disk, disk + "-odłączony");
        Directory.CreateDirectory(disk);
        var scheduled = SyncRunner.RunUnattended(job, new DeletingTrash())!;
        var window = SyncBackups.Run(job, CancellationToken.None);
        Assert.False(scheduled.Ok);
        Assert.False(window.Ok);
        Assert.Contains(repo, Assert.Single(window.Errors));
        Assert.Empty(Directory.GetFileSystemEntries(disk));

        // Po podłączeniu wszystko działa dalej, historia jest.
        Directory.Delete(disk);
        Directory.Move(disk + "-odłączony", disk);
        Assert.True(SyncRunner.RunUnattended(job, new DeletingTrash())!.Ok);

        // Inne miejsce podane w zadaniu: nowe repozytorium wolno założyć.
        job.Backup!.Target = Path.Combine(Dir("nowy dysk", 0), "repo");
        Assert.True(SyncBackups.Run(job, CancellationToken.None).Ok);
    }

    [Fact]
    public void Real_restic_job_from_an_older_version_creates_a_new_repository_only_from_the_window()
    {
        if (!Has("restic", "version")) return;
        var repo = Path.Combine(Dir("dysk", 0), "repo");
        var job = ResticJob(Dir("dane", 1), repo);
        SyncRunner.Record(job, new SyncResult(), scheduled: true); // udany przebieg starszej wersji: adresu nie zapisywała

        Assert.False(SyncRunner.RunUnattended(job, new DeletingTrash())!.Ok);
        Assert.False(Directory.Exists(repo));
        Assert.True(SyncBackups.Run(job, CancellationToken.None).Ok);
    }

    [Fact]
    public void Real_restic_first_run_does_not_create_the_folder_of_an_unplugged_disk()
    {
        if (!Has("restic", "version")) return;
        var disk = Path.Combine(Root, "media", "DYSK");
        var job = ResticJob(Dir("dane", 1), Path.Combine(disk, "repo") + "/");

        Assert.False(SyncBackups.Run(job, CancellationToken.None).Ok);
        Assert.False(Directory.Exists(Path.Combine(Root, "media")));
        Directory.CreateDirectory(disk);
        Assert.True(SyncBackups.Run(job, CancellationToken.None).Ok);
    }

    [Fact]
    public void Real_restic_lock_left_by_a_killed_program_does_not_break_the_next_backup()
    {
        if (!Has("restic", "version")) return;
        var repo = Path.Combine(Dir("dysk", 0), "repo");
        var job = ResticJob(Dir("dane", 2), repo);
        Assert.True(SyncRunner.RunUnattended(job, new DeletingTrash())!.Ok);

        var psi = new ProcessStartInfo("restic") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { "-r", repo, "backup", "--stdin" }) psi.ArgumentList.Add(a);
        psi.Environment["RESTIC_PASSWORD"] = "tajne";
        using (var p = Process.Start(psi)!)
        {
            var locks = Path.Combine(repo, "locks");
            Assert.True(SpinWait.SpinUntil(() => Directory.GetFiles(locks).Length > 0, 20000));
            p.Kill();
            p.WaitForExit();
            Assert.NotEmpty(Directory.GetFiles(locks));
        }

        var r = SyncRunner.RunUnattended(job, new DeletingTrash())!; // retencja i check potrzebują blokady wyłącznej
        Assert.True(r.Ok, string.Join("\n", r.Errors));
    }

    [Fact]
    public void Real_restic_interrupted_backup_leaves_no_lock()
    {
        if (!Has("restic", "version")) return;
        var src = Dir("dane", 0);
        Sh("mkfifo", Path.Combine(src, "zwykły")); // potok restic pomija; dużo danych daje czas na przerwanie
        var rnd = new Random(1);
        var block = new byte[8 << 20];
        for (int i = 0; i < 40; i++)
        {
            rnd.NextBytes(block);
            File.WriteAllBytes(Path.Combine(src, $"{i}.bin"), block);
        }
        var repo = Path.Combine(Dir("dysk", 0), "repo");
        var job = ResticJob(src, repo);
        var locks = Path.Combine(repo, "locks");
        using var cts = new CancellationTokenSource();
        var run = Task.Run(() => SyncBackups.Run(job, cts.Token));
        Assert.True(SpinWait.SpinUntil(() => Directory.Exists(Path.Combine(repo, "data")) && Directory.EnumerateFiles(Path.Combine(repo, "data"), "*", SearchOption.AllDirectories).Any(), 30000));
        cts.Cancel();

        Assert.True(run.Result.Cancelled);
        Assert.Empty(Directory.GetFiles(locks));
    }

    [Fact]
    public void Z8_Real_restic_retention_leaves_snapshots_of_others_in_the_repository()
    {
        if (!Has("restic", "version")) return;
        var src = Dir("moje", 2);
        var other = Dir("innego zadania", 1);
        var repo = Path.Combine(Root, "repo");
        var secrets = new MemSecretStore();
        SyncBackups.Secrets = secrets;
        SyncJob Job(string source)
        {
            var job = new SyncJob
            {
                Name = "restic", Kind = SyncJobKind.Restic,
                Backup = new SyncBackupSettings { Sources = { source }, Target = repo, KeepDaily = 1, KeepWeekly = 0, KeepMonthly = 0 },
            };
            secrets.Set(ResticBackup.PasswordTarget(job), "restic", "tajne");
            return job;
        }
        var mine = Job(src);
        Assert.True(SyncRunner.RunUnattended(Job(other), new DeletingTrash())!.Ok); // drugie zadanie w tym samym repo
        // Migawki zrobione ręcznie (bez programu), z dwóch dawnych dni.
        foreach (var day in new[] { "2020-01-01 10:00:00", "2020-01-02 10:00:00" })
            Sh("env", $"RESTIC_REPOSITORY={repo}", "RESTIC_PASSWORD=tajne", "restic", "backup", "--time", day, src);

        var r = SyncRunner.RunUnattended(mine, new DeletingTrash())!;
        Assert.True(r.Ok, string.Join("\n", r.Errors));
        r = SyncRunner.RunUnattended(mine, new DeletingTrash())!;
        Assert.True(r.Ok, string.Join("\n", r.Errors));

        var snaps = ResticBackup.Snapshots(mine);
        Assert.Equal(2, snaps.Count(s => s.Time.Year == 2020)); // ręczne zostają
        Assert.Single(snaps, s => s.Paths.Single() == other);
        Assert.Equal(1, r.Deleted); // z dwóch dzisiejszych migawek tego zadania zostaje nowsza
        Assert.Equal(4, snaps.Count);
    }

    /// <summary>
    /// Podwolumen i migawkę btrfs może zrobić zwykły użytkownik (tu zamiast pomocnika roota). /tmp to tmpfs, więc
    /// pliki leżą w folderze z wynikami kompilacji; gdy to nie btrfs, test nic nie robi.
    /// </summary>
    [Fact]
    public void Z4_Real_btrfs_snapshot_keeps_the_backup_of_a_nested_subvolume()
    {
        if (!Has("btrfs", "version")) return;
        var work = Path.Combine(AppContext.BaseDirectory, "e3k-btrfs-" + Guid.NewGuid().ToString("N")[..8]);
        var sub = Path.Combine(work, "dom");
        var nested = Path.Combine(sub, "maszyny");
        var made = Path.Combine(work, "migawka");
        Directory.CreateDirectory(work);
        try
        {
            if (!Has("btrfs", "subvolume", "create", sub)) return;
            Sh("btrfs", "subvolume", "create", nested);
            File.WriteAllText(Path.Combine(nested, "dysk.img"), "DYSK");
            File.WriteAllText(Path.Combine(sub, "plik.txt"), "a");
            var conf = Path.Combine(Root, "helper.conf");
            File.WriteAllText(conf, $"source={sub}\n");
            BtrfsSourceSnapshot.ConfigPath = conf;
            RootHelper.Runner = (args, ct) =>
            {
                if (args[0] == "snapshot") Sh("btrfs", "subvolume", "snapshot", sub, made);
                else Directory.Delete(made, true);
                return (0, made + "\n", "");
            };
            var right = Dir("cel");
            var kept = Path.Combine(Dir(Path.Combine("cel", "maszyny")), "dysk.img");
            File.WriteAllText(kept, "jedyna kopia");
            var job = new SyncJob { Name = "migawka", SnapshotSource = true, Pairs = { new SyncPair { Left = sub, Right = right } } };
            SyncRunner.Record(job, new SyncResult(), scheduled: false);

            var r = SyncRunner.RunUnattended(job, new DeletingTrash())!;

            Assert.True(File.Exists(kept), string.Join("\n", r.Errors));
            Assert.Equal("a", File.ReadAllText(Path.Combine(right, "plik.txt")));
            Assert.Contains(r.Errors, e => e.Contains(nested, StringComparison.Ordinal));

            job.Pairs[0].Left = nested; // źródłem sam zagnieżdżony podwolumen: odmowa zamiast „pusto”
            r = SyncRunner.RunUnattended(job, new DeletingTrash())!;
            Assert.False(r.Ok);
            Assert.Contains(r.Errors, e => e.Contains("migawk", StringComparison.Ordinal) && e.Contains(nested, StringComparison.Ordinal));
            Assert.False(Directory.Exists(made)); // migawka usunięta także po odmowie
        }
        finally
        {
            foreach (var d in new[] { made, work })
                try { if (Directory.Exists(d)) Directory.Delete(d, true); } catch { }
        }
    }

    [Fact]
    public void Real_libvirt_session_vm_held_while_running_then_copied_when_shut_off()
    {
        const string conn = "qemu:///session";
        if (!Has("virsh", "-c", conn, "uri") || !Has("qemu-img", "--version")) return;
        var dom = "e3k-test-" + Guid.NewGuid().ToString("N")[..8];
        var images = Dir("obrazy vm");
        var disk = Path.Combine(images, "dysk systemowy.qcow2");
        Sh("qemu-img", "create", "-q", "-f", "qcow2", disk, "64M");
        var xml = Path.Combine(Root, "dom.xml");
        File.WriteAllText(xml, $"""
            <domain type='qemu'><name>{dom}</name><memory unit='MiB'>64</memory><vcpu>1</vcpu>
            <os><type arch='x86_64'>hvm</type></os>
            <devices><disk type='file' device='disk'><driver name='qemu' type='qcow2'/>
            <source file='{System.Security.SecurityElement.Escape(disk)}'/><target dev='vda' bus='virtio'/></disk>
            <graphics type='vnc' autoport='yes' listen='127.0.0.1'/></devices></domain>
            """);
        Sh("virsh", "-c", conn, "define", xml);
        try
        {
            var target = Path.Combine(Root, "kopie vm");
            var job = new SyncJob
            {
                Name = "vm", Kind = SyncJobKind.Libvirt,
                Backup = new SyncBackupSettings { Source = dom, Connection = conn, Target = target },
            };
            Assert.Contains(dom, LibvirtBackup.Domains(conn));

            Sh("virsh", "-c", conn, "start", dom);
            var held = SyncRunner.RunUnattended(job, new DeletingTrash())!;
            Assert.False(held.Ok);
            Assert.Equal(1, held.SafetyBlocks);
            Assert.Contains(held.SafetyMessages, m => m.Contains("running"));
            Assert.False(Directory.Exists(Path.Combine(target, dom)));
            Sh("virsh", "-c", conn, "destroy", dom);

            var r = SyncRunner.RunUnattended(job, new DeletingTrash())!;
            Assert.True(r.Ok, string.Join("\n", r.Errors));
            Assert.Equal(1, r.Copied);
            var copy = Assert.Single(Directory.GetDirectories(Path.Combine(target, dom)));
            Assert.Contains($"<name>{dom}</name>", File.ReadAllText(Path.Combine(copy, dom + ".xml")));
            var info = Sh("qemu-img", "info", Path.Combine(copy, "dysk systemowy.qcow2"));
            Assert.Contains("qcow2", info);

            // Zalecany układ: „przed” zatrzymuje maszynę, „po” uruchamia ją z powrotem.
            Sh("virsh", "-c", conn, "start", dom);
            job.Before = new SyncHook { Program = "virsh", Arguments = $"-c {conn} destroy {dom}" };
            job.After = new SyncHook { Program = "virsh", Arguments = $"-c {conn} start {dom}" };
            r = SyncRunner.RunUnattended(job, new DeletingTrash())!;
            Assert.True(r.Ok, string.Join("\n", r.Errors));
            Assert.Equal("running", Sh("virsh", "-c", conn, "domstate", dom).Trim());
            Assert.Equal(1, r.Deleted); // retencja: jedna kopia na dzień - nowsza (w tej samej sekundzie co poprzednia, inna nazwa) zostaje
            var only = Assert.Single(Directory.GetDirectories(Path.Combine(target, dom)));
            Assert.NotEqual(copy, only);

            // „virsh shutdown” kończy się od razu, a system w maszynie zamyka się jeszcze chwilę: kopia czeka na wyłączenie.
            job.Before = new SyncHook { Program = "/bin/sh", Arguments = $"-c \"(sleep 3; virsh -c {conn} destroy {dom}) >/dev/null 2>&1 &\"" };
            r = SyncRunner.RunUnattended(job, new DeletingTrash())!;
            Assert.True(r.Ok, string.Join("\n", r.Errors));
            Assert.Equal(1, r.Copied);
            Assert.Equal("running", Sh("virsh", "-c", conn, "domstate", dom).Trim());

            // Maszyna, która się nie wyłącza: po limicie czasu polecenia „przed” wstrzymano, jak bez polecenia.
            job.Before = new SyncHook { Program = "/bin/true", TimeoutMinutes = 1 };
            job.After = null;
            LibvirtBackup.ShutdownPoll = TimeSpan.FromMilliseconds(50);
            LibvirtBackup.ShutdownLimit = _ => TimeSpan.FromMilliseconds(300);
            held = SyncRunner.RunUnattended(job, new DeletingTrash())!;
            Assert.Equal(1, held.SafetyBlocks);
            Assert.Contains(held.SafetyMessages, m => m.Contains("running"));
        }
        finally
        {
            LibvirtBackup.ShutdownPoll = TimeSpan.FromSeconds(1);
            LibvirtBackup.ShutdownLimit = h => TimeSpan.FromMinutes(h.TimeoutMinutes);
            Has("virsh", "-c", conn, "destroy", dom);
            Has("virsh", "-c", conn, "undefine", dom);
        }
    }
}
