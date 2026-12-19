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

    public new void Dispose()
    {
        SyncBackups.Secrets = _oldSecrets;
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
        }
        finally
        {
            Has("virsh", "-c", conn, "destroy", dom);
            Has("virsh", "-c", conn, "undefine", dom);
        }
    }
}
