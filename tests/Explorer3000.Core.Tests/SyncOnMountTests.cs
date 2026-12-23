using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

/// <summary>„Uruchom, gdy podłączę dysk celu” (4.9): wybór zadań i wykrywanie podłączenia.</summary>
public sealed class SyncOnMountTests
{
    const string Usb = "1111-AAAA";
    const string Luks = "2b6c0d1e-0000-4000-8000-000000000001";

    static SyncJob Job(string name, SyncMode mode, string? rightUuid, string? leftUuid = null, bool on = true, string? mount = "/run/media/u/KOPIA") => new()
    {
        Name = name,
        Mode = mode,
        RunOnTargetMount = on,
        Pairs =
        {
            new SyncPair
            {
                Left = "/home/u/Dokumenty",
                Right = "/run/media/u/KOPIA/Dokumenty",
                RightTarget = rightUuid == null ? null : new SyncTargetIdentity { Marker = "m1", FsUuid = rightUuid, Mount = mount },
                LeftTarget = leftUuid == null ? null : new SyncTargetIdentity { Marker = "m2", FsUuid = leftUuid, Mount = "/mnt/dysk" },
            },
        },
    };

    [Fact]
    public void Offered_only_with_remembered_disk()
    {
        Assert.True(SyncOnMount.CanOffer(Job("a", SyncMode.Mirror, Usb)));
        Assert.False(SyncOnMount.CanOffer(Job("b", SyncMode.Mirror, null)));
        Assert.False(SyncOnMount.CanOffer(Job("c", SyncMode.Mirror, Usb, mount: "/"))); // dysk systemowy
        Assert.False(SyncOnMount.CanOffer(new SyncJob { Pairs = { new SyncPair { RightTarget = new SyncTargetIdentity { Marker = "x" } } } }));
    }

    [Fact]
    public void Left_side_counts_only_when_job_writes_there()
    {
        Assert.Empty(SyncOnMount.TargetUuids(Job("a", SyncMode.Mirror, null, leftUuid: Luks)));
        Assert.Equal(new[] { Luks }, SyncOnMount.TargetUuids(Job("b", SyncMode.TwoWay, null, leftUuid: Luks)));
    }

    [Fact]
    public void Jobs_for_appeared_disk()
    {
        var jobs = new[]
        {
            Job("pendrive", SyncMode.Mirror, Usb),
            Job("wyłączona", SyncMode.Mirror, Usb, on: false),
            Job("inny dysk", SyncMode.Mirror, Luks),
        };
        Assert.Equal(new[] { "pendrive" }, SyncOnMount.JobsFor(jobs, new[] { Usb.ToLowerInvariant() }).Select(j => j.Name));
        Assert.Empty(SyncOnMount.JobsFor(jobs, Array.Empty<string>()));
    }

    [Fact]
    public void Watch_fires_once_per_connection_and_not_for_disks_present_at_start()
    {
        var w = new MountWatch();
        Assert.Empty(w.Update(new[] { Luks }));                 // stan przy starcie
        Assert.Equal(new[] { Usb }, w.Update(new[] { Luks, Usb })); // podłączony
        Assert.Empty(w.Update(new[] { Luks, Usb }));             // nadal podłączony - bez powtórki
        Assert.Empty(w.Update(new[] { Luks }));                  // odłączony
        Assert.Equal(new[] { Usb }, w.Update(new[] { Usb, Luks })); // ponownie podłączony
    }

    [Fact]
    public void Mounted_uuids_follow_device_links()
    {
        var mounts = MountTable.Parse("""
            /dev/vda2 / btrfs rw 0 0
            /dev/mapper/luks-dane /mnt/dysk btrfs rw 0 0
            /dev/sdb1 /run/media/u/KOPIA\040USB vfat rw 0 0
            gdrive: /home/u/Chmura fuse.rclone rw 0 0
            """.Split('\n'));
        var byUuid = new Dictionary<string, string>
        {
            ["4c81d1af"] = "/dev/vda2",
            [Luks] = "/dev/dm-0",
            [Usb] = "/dev/sdb1",
            ["odlaczony"] = "/dev/sdc1",
        };
        string Real(string p) => p == "/dev/mapper/luks-dane" ? "/dev/dm-0" : p;
        var mounted = SyncOnMount.MountedUuids(mounts, byUuid, Real);
        Assert.Equal(new[] { "4c81d1af", Luks, Usb }.Order(), mounted.Order());
    }

    [Fact]
    public void Option_is_saved_only_when_on()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new SyncJob());
        Assert.DoesNotContain(nameof(SyncJob.RunOnTargetMount), json);
        var back = System.Text.Json.JsonSerializer.Deserialize<SyncJob>(System.Text.Json.JsonSerializer.Serialize(new SyncJob { RunOnTargetMount = true }))!;
        Assert.True(back.RunOnTargetMount);
    }
}
