using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

public sealed class MountTableTests
{
    // Wycinek /proc/mounts z CachyOS (btrfs z podwolumenami, LUKS na drugim dysku, rclone, pendrive ze spacją).
    const string CachyOs = """
        /dev/vda2 / btrfs rw,noatime,compress=zstd:3,ssd,subvolid=256,subvol=/@ 0 0
        /dev/vda2 /home btrfs rw,noatime,subvolid=257,subvol=/@home 0 0
        /dev/vda2 /root btrfs rw,noatime,subvolid=258,subvol=/@root 0 0
        /dev/vda2 /srv btrfs rw,noatime,subvolid=259,subvol=/@srv 0 0
        /dev/vda2 /var/cache btrfs rw,noatime,subvolid=260,subvol=/@cache 0 0
        /dev/vda2 /var/log btrfs rw,noatime,subvolid=261,subvol=/@log 0 0
        /dev/vda1 /boot vfat rw,relatime 0 0
        /dev/mapper/dane /mnt/dysk btrfs rw,noatime,subvol=/ 0 0
        /dev/mapper/dane /mnt/dysk/kopie btrfs rw,noatime,subvol=/@kopie 0 0
        gdrive: /home/u/Chmura/gdrive fuse.rclone rw,nosuid,nodev 0 0
        proton: /home/u/Chmura/proton fuse.rclone rw,nosuid,nodev 0 0
        /dev/sdb1 /run/media/u/MÓJ\040PENDRIVE vfat rw 0 0
        tmpfs /tmp tmpfs rw 0 0
        """;

    [Fact]
    public void Parse_unescapes_spaces()
    {
        var m = MountTable.Parse(CachyOs.Split('\n'));
        Assert.Contains(m, e => e.Root == "/run/media/u/MÓJ PENDRIVE" && e.FsType == "vfat");
        Assert.Contains(m, e => e.Source == "gdrive:" && e.FsType == "fuse.rclone");
    }

    [Fact]
    public void Btrfs_subvolumes_of_one_disk_are_hidden()
    {
        var hidden = MountTable.Duplicates(MountTable.Parse(CachyOs.Split('\n')));
        Assert.Equal(new[] { "/home", "/mnt/dysk/kopie", "/root", "/srv", "/var/cache", "/var/log" }, hidden.Order(StringComparer.Ordinal));
        Assert.DoesNotContain("/", hidden);
        Assert.DoesNotContain("/mnt/dysk", hidden);
    }

    // Dysk NTFS przez ntfs-3g („fuseblk”) to nie udział: po zamontowaniu przeskakiwał do „Sieć”.
    [Theory]
    [InlineData("fuseblk", false)]
    [InlineData("ntfs3", false)]
    [InlineData("exfat", false)]
    [InlineData("btrfs", false)]
    [InlineData("fuse.sshfs", true)]
    [InlineData("fuse.rclone", true)]
    [InlineData("cifs", true)]
    [InlineData("nfs4", true)]
    [InlineData("davfs", true)]
    public void Local_disk_is_not_a_network_share(string fsType, bool network) =>
        Assert.Equal(network, MountTable.IsNetwork(fsType));

    // Nazwa ze spacją jest w /proc/mounts zapisana jako \040; .NET 10 podaje ją tak samo w DriveInfo.GetDrives().
    [Fact]
    public void Roots_are_real_paths()
    {
        var roots = MountTable.Roots();
        Assert.NotEmpty(roots);
        Assert.DoesNotContain(roots, r => r.Contains(@"\040", StringComparison.Ordinal));
        if (OperatingSystem.IsLinux()) Assert.Contains("/", roots);
    }

    [Fact]
    public void Non_device_sources_are_never_merged()
    {
        var hidden = MountTable.Duplicates(MountTable.Parse(CachyOs.Split('\n')));
        Assert.DoesNotContain("/home/u/Chmura/gdrive", hidden);
        Assert.DoesNotContain("/home/u/Chmura/proton", hidden);
    }
}
