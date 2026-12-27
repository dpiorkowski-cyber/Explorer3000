using System.Diagnostics;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Kopie innego rodzaju (E5-E7): retencja, wybór migawki do wysłania, odczyt wyjść virsh / restic oraz pełne
/// przebiegi z atrapami programów (virsh, restic - skrypty w folderze testu) i ze skryptem pomocnika roota w trybie
/// testowym (bez roota, polecenia btrfs tylko wypisywane).
/// </summary>
[Collection("SyncState")]
public sealed class SyncBackupsTests : SyncTestBase, IDisposable
{
    readonly List<(string Var, string? Old)> _env = new();
    readonly Func<IReadOnlyList<string>, CancellationToken, (int, string, string)> _oldRunner = RootHelper.Runner;
    readonly ISecretStore? _oldSecrets = SyncBackups.Secrets;
    readonly string _oldConf = BtrfsSourceSnapshot.ConfigPath;
    readonly Func<List<MountLine>> _oldMounts = BtrfsSourceSnapshot.MountLines;

    void Env(string name, string value)
    {
        _env.Add((name, Environment.GetEnvironmentVariable(name)));
        Environment.SetEnvironmentVariable(name, value);
    }

    public new void Dispose()
    {
        foreach (var (v, old) in Enumerable.Reverse(_env)) Environment.SetEnvironmentVariable(v, old);
        RootHelper.Runner = _oldRunner;
        SyncBackups.Secrets = _oldSecrets;
        BtrfsSourceSnapshot.ConfigPath = _oldConf;
        BtrfsSourceSnapshot.MountLines = _oldMounts;
        base.Dispose();
    }

    static bool Linux => OperatingSystem.IsLinux() && Environment.UserName != "root";

    string Stub(string name, string script)
    {
        var path = Path.Combine(Root, "bin", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "#!/bin/bash\n" + script);
        File.SetUnixFileMode(path, (UnixFileMode)0b111_101_101);
        return path;
    }

    static string HelperScript()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "packaging", "linux", "root-helper", "explorer3000-root-helper"))) d = d.Parent;
        return Path.Combine(d!.FullName, "packaging", "linux", "root-helper", "explorer3000-root-helper");
    }

    /// <summary>Pomocnik roota uruchamiany jako bash bez pkexec, z konfiguracją testową i bez prawdziwego btrfs.</summary>
    void UseHelper(string conf, List<string>? calls = null)
    {
        RootHelper.Runner = (args, ct) =>
        {
            calls?.Add(string.Join(' ', args));
            var psi = new ProcessStartInfo("bash") { RedirectStandardOutput = true, RedirectStandardError = true };
            psi.ArgumentList.Add(HelperScript());
            foreach (var a in args) psi.ArgumentList.Add(a);
            psi.Environment["E3K_HELPER_TEST_CONF"] = conf;
            psi.Environment["E3K_HELPER_DRYRUN"] = "1";
            using var p = Process.Start(psi)!;
            var o = p.StandardOutput.ReadToEndAsync();
            var e = p.StandardError.ReadToEndAsync();
            p.WaitForExit();
            return (p.ExitCode, o.Result, e.Result);
        };
    }

    [Fact]
    public void Gfs_keeps_newest_per_day_week_month_and_always_the_latest()
    {
        var now = new DateTime(2026, 12, 19, 12, 0, 0);
        var items = new List<(string, DateTime)>();
        for (int i = 0; i < 400; i++) items.Add(($"d{i}", now.AddDays(-i).AddHours(-1)));
        items.Add(("d0b", now.AddHours(-3))); // drugi wpis z dzisiaj - starszy
        var delete = SyncBackups.Gfs(items, 7, 4, 6, now);
        var keep = items.Select(i => i.Item1).Except(delete).ToList();
        Assert.Contains("d0", keep);
        Assert.DoesNotContain("d0b", keep);
        Assert.Contains("d6", keep);
        Assert.DoesNotContain("d399", keep);
        Assert.InRange(keep.Count, 7, 7 + 4 + 6);
        // Wszystko stare: najnowsza zostaje mimo pustego okna.
        Assert.Empty(SyncBackups.Gfs(new[] { ("x", now.AddYears(-3)) }, 7, 4, 6, now));
        Assert.Equal(new[] { "a" }, SyncBackups.Gfs(new[] { ("a", now.AddYears(-3)), ("b", now.AddYears(-2)) }, 1, 0, 0, now));
    }

    [Fact]
    public void Btrfs_plan_sends_newest_incrementally_from_latest_received()
    {
        BtrfsSnapshot S(string id) => new("snapper", id, null, $"/.snapshots/{id}/snapshot");
        var snaps = new[] { S("3"), S("10"), S("7") };
        var (send, parent) = BtrfsBackup.Plan(snaps, new HashSet<string> { "3", "7" });
        Assert.Equal("10", send!.Id);
        Assert.Equal("7", parent!.Id);
        (send, parent) = BtrfsBackup.Plan(snaps, new HashSet<string>());
        Assert.Equal("10", send!.Id);
        Assert.Null(parent);
        (send, _) = BtrfsBackup.Plan(snaps, new HashSet<string> { "10" });
        Assert.Null(send);
        // Rodzic musi być w źródle i w celu: odebrana 99 bez źródła nie jest rodzicem.
        (_, parent) = BtrfsBackup.Plan(snaps, new HashSet<string> { "99" });
        Assert.Null(parent);
    }

    [Fact]
    public void Btrfs_send_job_runs_through_helper_and_applies_retention()
    {
        if (!Linux) return;
        string src = Path.Combine(Root, "src"), target = Path.Combine(Root, "kopia");
        var today = DateTime.UtcNow;
        void Snap(int n, DateTime utc)
        {
            Directory.CreateDirectory(Path.Combine(src, ".snapshots", n.ToString(), "snapshot"));
            File.WriteAllText(Path.Combine(src, ".snapshots", n.ToString(), "info.xml"), $"<snapshot><date>{utc:yyyy-MM-dd HH:mm:ss}</date></snapshot>");
        }
        Snap(1, today.AddDays(-3));
        Snap(2, today.AddDays(-2));
        Snap(3, today.AddHours(-1));
        Directory.CreateDirectory(Path.Combine(target, "1", "snapshot"));
        Directory.CreateDirectory(Path.Combine(target, "2", "snapshot"));
        var conf = Path.Combine(Root, "helper.conf");
        File.WriteAllText(conf, $"source={src}\ntarget={target}\n");
        var calls = new List<string>();
        UseHelper(conf, calls);

        var job = new SyncJob { Name = "btrfs", Kind = SyncJobKind.BtrfsSend, Backup = new SyncBackupSettings { Source = src, Target = target, KeepDaily = 1, KeepWeekly = 0, KeepMonthly = 0 } };
        var r = SyncRunner.RunUnattended(job, new DeletingTrash())!;
        Assert.True(r.Ok, string.Join("\n", r.Errors));
        Assert.Contains(calls, c => c == $"send {src}/.snapshots/3/snapshot {src}/.snapshots/2/snapshot {target}");
        Assert.Equal(1, r.Copied);
        // Retencja 1 dzienna: zostaje tylko nowa 3 (dry-run nie tworzy folderu, ale lista odebranych ją zawiera).
        Assert.Contains(calls, c => c == $"delete-received {target} 1");
        Assert.Contains(calls, c => c == $"delete-received {target} 2");
        Assert.Equal(2, r.Deleted);

        // Cel spoza konfiguracji pomocnika: błąd z komunikatem pomocnika, nic nie wysłane.
        calls.Clear();
        job.Backup.Target = Path.Combine(Root, "inny");
        Directory.CreateDirectory(job.Backup.Target);
        r = SyncRunner.RunUnattended(job, new DeletingTrash())!;
        Assert.False(r.Ok);
        Assert.Contains("cel spoza konfiguracji", string.Join("\n", r.Errors));
        Assert.DoesNotContain(calls, c => c.StartsWith("send"));
    }

    [Fact]
    public void Snapshot_source_maps_pairs_into_snapshot_and_removes_it()
    {
        if (!Linux) return;
        var sub = Path.Combine(Root, "dom");
        var dane = Path.Combine(sub, "ja", "Dokumenty");
        Directory.CreateDirectory(dane);
        File.WriteAllText(Path.Combine(dane, "a.txt"), "a");
        var conf = Path.Combine(Root, "helper.conf");
        File.WriteAllText(conf, $"source={sub}\ntarget={Path.Combine(Root, "kopia")}\n");
        BtrfsSourceSnapshot.ConfigPath = conf;
        Assert.Equal(sub, BtrfsSourceSnapshot.SubvolumeFor(dane, new[] { "/", sub }));
        Assert.Null(BtrfsSourceSnapshot.SubvolumeFor("/inne", new[] { sub }));
        Assert.Equal("/snap/x/y", BtrfsSourceSnapshot.Map("/x/y", "/", "/snap"));
        Assert.Equal("/snap/ja", BtrfsSourceSnapshot.Map(sub + "/ja", sub, "/snap"));

        // Migawkę „robi” atrapa: kopiuje folder (prawdziwa migawka btrfs wymaga roota).
        var calls = new List<string>();
        string? made = null;
        RootHelper.Runner = (args, ct) =>
        {
            calls.Add(string.Join(' ', args));
            if (args[0] == "snapshot")
            {
                made = Path.Combine(sub, ".explorer3000-migawki", "20261219-120000");
                Directory.CreateDirectory(Path.Combine(made, "ja", "Dokumenty"));
                File.WriteAllText(Path.Combine(made, "ja", "Dokumenty", "a.txt"), "z migawki");
                return (0, made + "\n", "");
            }
            return (0, "", "");
        };
        var right = Path.Combine(Root, "cel");
        var job = new SyncJob { Name = "migawka", Mode = SyncMode.Mirror, SnapshotSource = true, Pairs = { new SyncPair { Left = dane, Right = right } } };
        Assert.Null(BtrfsSourceSnapshot.Problem(job));
        job.Mode = SyncMode.TwoWay;
        Assert.NotNull(BtrfsSourceSnapshot.Problem(job));
        job.Mode = SyncMode.Mirror;
        Directory.CreateDirectory(right);
        // Pierwszy przebieg z harmonogramu czeka na podgląd - tu udajemy, że był.
        SyncRunner.Record(job, new SyncResult(), scheduled: false);
        var r = SyncRunner.RunUnattended(job, new DeletingTrash())!;
        Assert.True(r.Ok, string.Join("\n", r.Errors));
        Assert.Equal("z migawki", File.ReadAllText(Path.Combine(right, "a.txt")));
        Assert.Equal($"snapshot {sub}", calls[0]);
        Assert.Equal($"delete-snapshot {made}", calls[^1]);
        Assert.Equal(dane, job.Pairs[0].Left); // zadanie bez zmian
    }

    [Fact]
    public void Z4_Snapshot_source_keeps_the_backup_of_a_folder_mounted_inside_the_source()
    {
        if (!Linux) return;
        var sub = Dir("dom");
        var live = Dir(Path.Combine("dom", "ja"), 1);
        var conf = Path.Combine(Root, "helper.conf");
        File.WriteAllText(conf, $"source={sub}\n");
        BtrfsSourceSnapshot.ConfigPath = conf;
        BtrfsSourceSnapshot.MountLines = () => [new MountLine("nas:/udzial", Path.Combine(live, "nas"), "nfs", "rw")];
        var made = Path.Combine(Root, "migawka");
        RootHelper.Runner = (args, ct) =>
        {
            if (args[0] != "snapshot") { Directory.Delete(made, true); return (0, "", ""); }
            Directory.CreateDirectory(Path.Combine(made, "ja", "nas")); // w migawce punkt montowania jest pusty
            File.Copy(Path.Combine(live, "plik000.txt"), Path.Combine(made, "ja", "plik000.txt"));
            return (0, made + "\n", "");
        };
        var right = Dir("cel");
        var kept = Path.Combine(Dir(Path.Combine("cel", "nas")), "dane.txt");
        File.WriteAllText(kept, "jedyna kopia");
        var job = new SyncJob { Name = "migawka", SnapshotSource = true, Pairs = { new SyncPair { Left = live, Right = right } } };
        SyncRunner.Record(job, new SyncResult(), scheduled: false);

        var r = SyncRunner.RunUnattended(job, new DeletingTrash())!;

        Assert.True(File.Exists(kept), string.Join("\n", r.Errors));
        Assert.False(r.Ok);
        Assert.Contains(r.Errors, e => e.Contains(Path.Combine(live, "nas"), StringComparison.Ordinal));

        job.Excludes.Add(@"\nas\"); // świadomie pominięty: bez błędu i nadal nie usuwany
        r = SyncRunner.RunUnattended(job, new DeletingTrash())!;
        Assert.True(r.Ok, string.Join("\n", r.Errors));
        Assert.True(File.Exists(kept));

        // Źródłem sam punkt montowania (albo folder pod nim): migawka go nie obejmuje.
        job.Excludes.Clear();
        job.Pairs[0].Left = Path.Combine(live, "nas", "podfolder");
        Assert.NotNull(BtrfsSourceSnapshot.Problem(job));
    }

    [Fact]
    public void Libvirt_parsers()
    {
        var blk = """
             Type   Device   Target   Source
            ------------------------------------------------------
             file   disk     vda      /var/lib/libvirt/images/win 11.qcow2
             file   cdrom    sda      /iso/install.iso
             block  disk     vdb      /dev/sdb
             file   disk     vdc      -
            """;
        Assert.Equal(new[] { "/var/lib/libvirt/images/win 11.qcow2" }, LibvirtBackup.ParseDisks(blk));
        Assert.Equal("/var/lib/libvirt/qemu/nvram/win_VARS.fd",
            LibvirtBackup.Nvram("<os><loader readonly='yes'>/usr/share/OVMF/x.fd</loader><nvram template='t'>/var/lib/libvirt/qemu/nvram/win_VARS.fd</nvram></os>"));
        Assert.Null(LibvirtBackup.Nvram("<os/>"));
    }

    [Fact]
    public void Libvirt_backs_up_only_shut_off_vm_with_disks_and_retention()
    {
        if (!Linux) return;
        var disk = Path.Combine(Root, "obrazy", "vm dysk.qcow2");
        Directory.CreateDirectory(Path.GetDirectoryName(disk)!);
        File.WriteAllText(disk, "DYSK");
        var stateFile = Path.Combine(Root, "stan");
        File.WriteAllText(stateFile, "running");
        Env("EXPLORER3000_VIRSH", Stub("virsh", $$"""
            [[ "$1" == -c ]] || exit 9
            case "$3" in
              domstate) cat '{{stateFile}}' ;;
              dumpxml) echo "<domain><name>$5</name></domain>" ;;
              domblklist) printf ' Type Device Target Source\n------\n file disk vda {{disk}}\n file cdrom sda /x.iso\n' ;;
              *) exit 1 ;;
            esac
            """));
        var target = Path.Combine(Root, "kopie-vm");
        var job = new SyncJob { Name = "vm", Kind = SyncJobKind.Libvirt, Backup = new SyncBackupSettings { Source = "test-vm", Target = target, KeepDaily = 2, KeepWeekly = 0, KeepMonthly = 0 } };

        var r = SyncRunner.RunUnattended(job, new DeletingTrash())!;
        Assert.False(r.Ok);
        Assert.Equal(1, r.SafetyBlocks);
        Assert.False(Directory.Exists(Path.Combine(target, "test-vm")));

        File.WriteAllText(stateFile, "shut off");
        // Stare kopie: 3 dni temu i 2 dni temu (retencja 2 dzienne zostawia nową i wczorajszą-najnowszą z okna).
        var root = Path.Combine(target, "test-vm");
        foreach (var d in new[] { -3, -2 }) Directory.CreateDirectory(Path.Combine(root, DateTime.Now.AddDays(d).ToString(SyncBackups.StampFormat)));
        Directory.CreateDirectory(Path.Combine(root, "20200101-000000" + LibvirtBackup.PartialSuffix));
        r = SyncRunner.RunUnattended(job, new DeletingTrash())!;
        Assert.True(r.Ok, string.Join("\n", r.Errors));
        Assert.Equal(1, r.Copied);
        var copies = Directory.GetDirectories(root).Select(Path.GetFileName).ToList();
        Assert.Single(copies); // nowa; obie stare poza oknem 2 dni, częściowa usunięta
        Assert.Equal("DYSK", File.ReadAllText(Path.Combine(root, copies[0]!, "vm dysk.qcow2")));
        Assert.Contains("<name>test-vm</name>", File.ReadAllText(Path.Combine(root, copies[0]!, "test-vm.xml")));
        Assert.Equal(2, r.Deleted);
    }

    /// <summary>Stub virsh: stan z kolejnych wierszy pliku (ostatni się powtarza), dyski z pliku.</summary>
    (SyncJob Job, string Copies) LibvirtJob(string domblklist, params string[] states)
    {
        var stateFile = Path.Combine(Root, "stany");
        File.WriteAllLines(stateFile, states);
        var blk = Path.Combine(Root, "dyski.txt");
        File.WriteAllText(blk, " Type Device Target Source\n------\n" + domblklist + "\n");
        Env("EXPLORER3000_VIRSH", Stub("virsh", $$"""
            case "$3" in
              domstate) head -n1 '{{stateFile}}'; if (( $(wc -l < '{{stateFile}}') > 1 )); then sed -i 1d '{{stateFile}}'; fi ;;
              dumpxml) echo "<domain/>" ;;
              domblklist) cat '{{blk}}' ;;
              *) exit 1 ;;
            esac
            """));
        var target = Path.Combine(Root, "kopie-vm");
        var job = new SyncJob { Name = "vm", Kind = SyncJobKind.Libvirt, Backup = new SyncBackupSettings { Source = "vm", Target = target, KeepDaily = 1, KeepWeekly = 0, KeepMonthly = 0 } };
        return (job, Path.Combine(target, "vm"));
    }

    [Fact]
    public void Z12_Libvirt_copy_made_while_the_vm_was_started_is_discarded_and_old_ones_stay()
    {
        if (!Linux) return;
        var disk = Path.Combine(Root, "vm.raw");
        File.WriteAllText(disk, "DYSK");
        var (job, copies) = LibvirtJob($" file disk vda {disk}", "shut off", "running");
        var old = Directory.CreateDirectory(Path.Combine(copies, DateTime.Now.AddDays(-3).ToString(SyncBackups.StampFormat))).FullName;

        var r = SyncRunner.RunUnattended(job, new DeletingTrash())!;

        Assert.False(r.Ok);
        Assert.Equal([old], Directory.GetDirectories(copies));
    }

    [Fact]
    public void Z12_Libvirt_disk_that_cannot_be_copied_is_reported()
    {
        if (!Linux) return;
        var disk = Path.Combine(Root, "vm.raw");
        File.WriteAllText(disk, "DYSK");
        var (job, copies) = LibvirtJob($" file disk vda {disk}\n block disk vdb /dev/sdz\n network disk vdc pula/obraz\n file cdrom sda /x.iso", "shut off");

        var r = SyncRunner.RunUnattended(job, new DeletingTrash())!;

        Assert.False(r.Ok);
        Assert.Contains(r.Errors, e => e.Contains("/dev/sdz", StringComparison.Ordinal));
        Assert.Contains(r.Errors, e => e.Contains("pula/obraz", StringComparison.Ordinal));
        Assert.Single(Directory.GetDirectories(copies)); // to, co się dało, jest skopiowane
    }

    [Fact]
    public void Z12_Libvirt_copies_the_backing_images_of_an_overlay()
    {
        if (!Linux) return;
        var images = Directory.CreateDirectory(Path.Combine(Root, "obrazy")).FullName;
        File.WriteAllText(Path.Combine(images, "baza.raw"), "SYSTEM");
        var overlay = Path.Combine(images, "nakladka.qcow2");
        // Nagłówek qcow2: magia, wersja 3, położenie i długość nazwy obrazu bazowego (względnej).
        var name = System.Text.Encoding.UTF8.GetBytes("baza.raw");
        var bytes = new byte[512];
        new byte[] { (byte)'Q', (byte)'F', (byte)'I', 0xfb, 0, 0, 0, 3 }.CopyTo(bytes, 0);
        System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(bytes.AsSpan(8), 200);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(16), name.Length);
        name.CopyTo(bytes, 200);
        File.WriteAllBytes(overlay, bytes);
        var (job, copies) = LibvirtJob($" file disk vda {overlay}", "shut off");

        var r = SyncRunner.RunUnattended(job, new DeletingTrash())!;

        Assert.True(r.Ok, string.Join("\n", r.Errors));
        var copy = Assert.Single(Directory.GetDirectories(copies));
        Assert.Equal("SYSTEM", File.ReadAllText(Path.Combine(copy, "baza.raw")));
    }

    [Fact]
    public async Task Two_jobs_copying_the_same_vm_to_the_same_folder_do_not_delete_each_others_copy()
    {
        if (!Linux) return;
        var disk = Path.Combine(Root, "vm.raw");
        File.WriteAllText(disk, "DYSK");
        var (first, copies) = LibvirtJob($" file disk vda {disk}", "shut off");
        var second = new SyncJob { Name = "vm drugie", Kind = SyncJobKind.Libvirt, Backup = first.Backup };
        var started = Path.Combine(Root, "cp-start");
        // Wolne „cp”: drugie zadanie rusza, gdy pierwsze jest w połowie kopii.
        Env("EXPLORER3000_CP", Stub("cp", $"touch '{started}'; sleep 1.5; exec /bin/cp \"$@\"\n"));

        var a = Task.Run(() => SyncRunner.RunUnattended(first, new DeletingTrash())!);
        for (int i = 0; i < 100 && !File.Exists(started); i++) await Task.Delay(50);
        var b = Task.Run(() => SyncRunner.RunUnattended(second, new DeletingTrash())!);
        var results = await Task.WhenAll(a, b);

        Assert.All(results, r => Assert.True(r.Ok, string.Join("\n", r.Errors)));
        var kept = Assert.Single(Directory.GetDirectories(copies)); // retencja: najnowsza z dnia
        Assert.Equal("DYSK", File.ReadAllText(Path.Combine(kept, "vm.raw")));
        Assert.Empty(Directory.GetFiles(copies));
    }

    [Fact]
    public void Restic_parsers()
    {
        var status = ResticBackup.ParseLine("""{"message_type":"status","percent_done":0.5,"current_files":["/home/a.txt"]}""");
        Assert.Equal(0.5, status!.Percent);
        Assert.Equal("/home/a.txt", status.Current);
        var sum = ResticBackup.ParseLine("""{"message_type":"summary","files_new":3,"files_changed":1,"files_unmodified":10,"data_added":2048,"snapshot_id":"0123456789abcdef"}""")!.Summary!;
        Assert.Equal(("01234567", 3, 1, 10, 2048L), (sum.SnapshotId, sum.FilesNew, sum.FilesChanged, sum.FilesUnmodified, sum.DataAdded));
        Assert.Null(ResticBackup.ParseLine("nie json"));
        Assert.Equal(3, ResticBackup.CountRemoved("""[{"keep":[{}],"remove":[{},{}]},{"remove":[{}]}]"""));
        // Z --prune restic dopisuje po wyniku wiersze postępu, też zaczynające się nawiasem.
        Assert.Equal(1, ResticBackup.CountRemoved("[{\"remove\":[{}]}]\nloading indexes...\n[0:00] 100.00%  1 / 1 snapshots\n[0:00] 100.00%  2 / 2 packs repacked\n"));
        Assert.Equal(0, ResticBackup.CountRemoved("[]\n[0:00] 100.00%  1 / 1 snapshots\n"));
        var snaps = ResticBackup.ParseSnapshots("""[{"id":"aaa","time":"2026-12-18T10:00:00Z","hostname":"h","paths":["/x"]},{"id":"bbb","time":"2026-12-19T10:00:00Z","hostname":"h","paths":["/y"]}]""");
        Assert.Equal(new[] { "bbb", "aaa" }, snaps.Select(s => s.Id));
    }

    [Fact]
    public void Restic_job_inits_repo_backs_up_and_forgets_with_password_from_env()
    {
        if (!Linux) return;
        var log = Path.Combine(Root, "restic.log");
        var repo = Path.Combine(Root, "repo");
        Env("EXPLORER3000_RESTIC", Stub("restic", $$"""
            echo "$* | repo=$RESTIC_REPOSITORY | pass=$RESTIC_PASSWORD" >> '{{log}}'
            case "$1" in
              cat) [[ -d "$RESTIC_REPOSITORY" ]] || { echo "Fatal: repository does not exist" >&2; exit 10; } ;;
              init) mkdir -p "$RESTIC_REPOSITORY" ;;
              backup) echo '{"message_type":"status","percent_done":0.4}'; echo '{"message_type":"summary","files_new":2,"files_changed":0,"files_unmodified":0,"data_added":10,"snapshot_id":"deadbeefcafe"}' ;;
              forget) echo '[{"remove":[{"id":"x"}]}]' ;;
              check) echo ok ;;
            esac
            """));
        var secrets = new MemSecretStore();
        SyncBackups.Secrets = secrets;
        var job = new SyncJob { Name = "restic", Kind = SyncJobKind.Restic, Backup = new SyncBackupSettings { Sources = { "/home/x y" }, Target = repo, Check = true } };

        var r = SyncRunner.RunUnattended(job, new DeletingTrash())!;
        Assert.False(r.Ok);
        Assert.Contains("hasła", string.Join("\n", r.Errors));

        secrets.Set(ResticBackup.PasswordTarget(job), "restic", "tajne $x");
        r = SyncRunner.RunUnattended(job, new DeletingTrash())!;
        Assert.True(r.Ok, string.Join("\n", r.Errors));
        Assert.Equal(2, r.Copied);
        Assert.Equal(1, r.Deleted);
        var lines = File.ReadAllLines(log);
        Assert.Contains(lines, l => l.StartsWith("init "));
        Assert.Contains(lines, l => l.StartsWith($"backup --json --exclude-caches --tag e3k-{job.Id} -- /home/x y "));
        Assert.Contains(lines, l => l.StartsWith("forget --prune --json --keep-daily 7 --keep-weekly 4 --keep-monthly 6 "));
        Assert.Contains(lines, l => l.StartsWith("check "));
        Assert.All(lines, l => Assert.EndsWith($"repo={repo} | pass=tajne $x", l));
        Assert.DoesNotContain(lines, l => l.Split('|')[0].Contains("tajne")); // hasło nie w argumentach

        // Drugi raz: repozytorium jest - bez init.
        File.Delete(log);
        r = SyncRunner.RunUnattended(job, new DeletingTrash())!;
        Assert.True(r.Ok);
        Assert.DoesNotContain(File.ReadAllLines(log), l => l.StartsWith("init "));
    }

    [Fact]
    public void Z8_Restic_partial_snapshot_does_not_run_retention()
    {
        if (!Linux) return;
        var log = Path.Combine(Root, "restic.log");
        Env("EXPLORER3000_RESTIC", Stub("restic", $$"""
            echo "$*" >> '{{log}}'
            case "$1" in
              backup) echo '{"message_type":"summary","files_new":1,"snapshot_id":"deadbeefcafe"}'; echo 'nie odczytano /x' >&2; exit 3 ;;
              forget) echo '[]' ;;
            esac
            """));
        var secrets = new MemSecretStore();
        SyncBackups.Secrets = secrets;
        var job = new SyncJob { Name = "restic", Kind = SyncJobKind.Restic, Backup = new SyncBackupSettings { Sources = { "/x" }, Target = Path.Combine(Root, "repo") } };
        secrets.Set(ResticBackup.PasswordTarget(job), "restic", "tajne");

        var r = SyncRunner.RunUnattended(job, new DeletingTrash())!;

        Assert.False(r.Ok);
        // „keep-daily” zostawia najnowszą z dnia, więc niepełna migawka wyparłaby dzisiejszą pełną.
        Assert.DoesNotContain(File.ReadAllLines(log), l => l.StartsWith("forget "));
    }

    [Fact]
    public void Restic_out_of_space_prunes_the_unfinished_packs()
    {
        if (!Linux) return;
        var log = Path.Combine(Root, "restic.log");
        Env("EXPLORER3000_RESTIC", Stub("restic", $$"""
            echo "$*" >> '{{log}}'
            case "$1" in
              backup) echo 'Fatal: unable to save snapshot: write /x: no space left on device' >&2; exit 1 ;;
            esac
            """));
        var secrets = new MemSecretStore();
        SyncBackups.Secrets = secrets;
        var job = new SyncJob { Name = "restic", Kind = SyncJobKind.Restic, Backup = new SyncBackupSettings { Sources = { "/x" }, Target = Path.Combine(Root, "repo") } };
        secrets.Set(ResticBackup.PasswordTarget(job), "restic", "tajne");

        var r = SyncRunner.RunUnattended(job, new DeletingTrash())!;

        Assert.False(r.Ok);
        var lines = File.ReadAllLines(log);
        Assert.Contains("prune --max-repack-size 0", lines);
        Assert.DoesNotContain(lines, l => l.StartsWith("forget ")); // starsze migawki zostają
    }

    [Theory]
    [InlineData(true)]  // liczniki rosną: kopia trwa dłużej niż limit i ma się skończyć
    [InlineData(false)] // status się powtarza (restic stoi): przerwać
    public void Restic_backup_is_limited_only_by_lack_of_progress(bool alive)
    {
        if (!Linux) return;
        var bytes = alive ? "$i" : "1";
        Env("EXPLORER3000_RESTIC", Stub("restic", $$"""
            case "$1" in
              backup)
                for i in $(seq 1 12); do echo "{\"message_type\":\"status\",\"seconds_elapsed\":$i,\"bytes_done\":{{bytes}}}"; sleep 0.5; done
                echo '{"message_type":"summary","files_new":1,"snapshot_id":"deadbeefcafe"}' ;;
              forget) echo '[]' ;;
            esac
            """));
        var secrets = new MemSecretStore();
        SyncBackups.Secrets = secrets;
        var job = new SyncJob { Name = "restic", Kind = SyncJobKind.Restic, Backup = new SyncBackupSettings { Sources = { "/x" }, Target = Path.Combine(Root, "repo") } };
        secrets.Set(ResticBackup.PasswordTarget(job), "restic", "tajne");
        var old = ResticBackup.StallLimit;
        ResticBackup.StallLimit = TimeSpan.FromSeconds(3);
        try
        {
            var r = SyncRunner.RunUnattended(job, new DeletingTrash())!;

            Assert.Equal(alive, r.Ok);
            Assert.Equal(alive ? 1 : 0, r.Copied);
        }
        finally { ResticBackup.StallLimit = old; }
    }

    [Fact]
    public void Settings_validation_and_json_round_trip()
    {
        var job = new SyncJob { Kind = SyncJobKind.Restic, Backup = new SyncBackupSettings() };
        Assert.NotNull(SyncBackups.SettingsError(job));
        job.Backup.Sources.Add(OperatingSystem.IsWindows() ? @"C:\Users\ja" : "/home/ja");
        job.Backup.Target = "sftp:ja@serwer:/kopie";
        Assert.Null(SyncBackups.SettingsError(job));
        job.Backup.KeepDaily = job.Backup.KeepWeekly = job.Backup.KeepMonthly = 0;
        Assert.NotNull(SyncBackups.SettingsError(job));
        Assert.NotNull(SyncBackups.SettingsError(new SyncJob { Kind = SyncJobKind.Libvirt, Backup = new SyncBackupSettings { Source = "vm", Target = "wzgledna" } }));

        var json = System.Text.Json.JsonSerializer.Serialize(new SyncJob { Name = "f" });
        Assert.DoesNotContain("Kind", json);
        Assert.DoesNotContain("Backup", json);
        var back = System.Text.Json.JsonSerializer.Deserialize<SyncJob>(System.Text.Json.JsonSerializer.Serialize(job))!;
        Assert.Equal(SyncJobKind.Restic, back.Kind);
        Assert.Equal("sftp:ja@serwer:/kopie", back.Backup!.Target);
        Assert.Contains("\"Restic\"", System.Text.Json.JsonSerializer.Serialize(job));
    }

    /// <summary>
    /// Folder kopii, którego nie ma: okno pyta, czy go utworzyć. Zadanie, które już z niego korzystało, i dysk, którego
    /// nie ma, to co innego: nowy folder powstałby na dysku systemowym i kopia trafiłaby nie tam, gdzie trzeba.
    /// </summary>
    [Fact]
    public void Missing_backup_folder_is_told_from_a_missing_disk()
    {
        var home = Directory.CreateDirectory(Path.Combine(Root, "kopie")).FullName;
        SyncJob Job(string target, SyncJobKind kind = SyncJobKind.Restic) => new() { Name = "kopia", Kind = kind, Backup = new SyncBackupSettings { Target = target } };

        Assert.Null(ResticBackup.MissingFolder(Job(Path.Combine(home, "repo"))));                 // folder jest, repozytorium powstanie w nim
        Assert.Null(ResticBackup.MissingFolder(Job(home)));
        Assert.Equal(Path.Combine(home, "nowy"), ResticBackup.MissingFolder(Job(Path.Combine(home, "nowy", "repo"))));
        Assert.Equal(Path.Combine(home, "nowy"), ResticBackup.MissingFolder(Job(Path.Combine(home, "nowy", "repo") + "/", SyncJobKind.AppBackup)));
        Assert.Null(ResticBackup.MissingFolder(Job(Path.Combine(home, "nowy", "repo"), SyncJobKind.Libvirt)));
        Assert.Null(ResticBackup.MissingFolder(Job("sftp:ola@nas:/kopie")));
        Assert.Null(ResticBackup.MissingFolder(Job("rclone:chmura:kopie")));

        var old = ResticBackup.NotMounted;
        try
        {
            ResticBackup.NotMounted = path => path.StartsWith("/mnt/dysk", StringComparison.Ordinal) ? "/mnt/dysk" : null;
            if (!OperatingSystem.IsWindows()) Assert.Contains("/mnt/dysk", ResticBackup.DiskMissing(" /mnt/dysk/kopie/repo "));
            Assert.Null(ResticBackup.DiskMissing(home));
            Assert.Null(ResticBackup.DiskMissing("sftp:ola@nas:/mnt/dysk"));
        }
        finally { ResticBackup.NotMounted = old; }
    }
}
