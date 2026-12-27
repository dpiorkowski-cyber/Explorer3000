using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

public sealed class BlockDevicesTests
{
    // Dysk systemowy (EFI + btrfs), drugi dysk z NTFS (Windows: zarezerwowana, odzyskiwanie, dane), LUKS odblokowany
    // i zablokowany, pendrive exFAT, zram.
    const string Json = """
        {"blockdevices":[
          {"name":"zram0","path":"/dev/zram0","fstype":"swap","size":1000,"mountpoints":["[SWAP]"],"type":"disk","rm":false,"hotplug":false},
          {"name":"nvme0n1","path":"/dev/nvme0n1","size":1000,"mountpoints":[null],"type":"disk","model":"Samsung 990","rm":false,"hotplug":false,"children":[
            {"name":"nvme0n1p1","path":"/dev/nvme0n1p1","fstype":"vfat","uuid":"AAAA-BBBB","size":500,"mountpoints":["/boot"],"type":"part","parttype":"c12a7328-f81f-11d2-ba4b-00a0c93ec93b"},
            {"name":"nvme0n1p2","path":"/dev/nvme0n1p2","fstype":"btrfs","uuid":"u-root","size":900,"mountpoints":["/","/home"],"type":"part"}]},
          {"name":"sda","path":"/dev/sda","size":2000,"mountpoints":[null],"type":"disk","model":"WD Blue","children":[
            {"name":"sda1","path":"/dev/sda1","size":16,"mountpoints":[null],"type":"part","parttype":"e3c9e316-0b5c-4db8-817d-f92df00215ae"},
            {"name":"sda2","path":"/dev/sda2","fstype":"ntfs","label":"Windows","uuid":"NTFS1","size":1500,"mountpoints":[null],"type":"part"},
            {"name":"sda3","path":"/dev/sda3","fstype":"ntfs","uuid":"NTFS2","size":600,"mountpoints":[null],"type":"part","parttype":"de94bba4-06d1-4d40-a16a-bfd50179d6ac"}]},
          {"name":"sdb","path":"/dev/sdb","size":1000,"mountpoints":[null],"type":"disk","children":[
            {"name":"sdb1","path":"/dev/sdb1","fstype":"crypto_LUKS","uuid":"luks-open","size":1000,"mountpoints":[null],"type":"part","children":[
              {"name":"dane","path":"/dev/mapper/dane","fstype":"btrfs","label":"Dane","uuid":"u-dane","size":990,"mountpoints":[null],"type":"crypt"}]}]},
          {"name":"sdc","path":"/dev/sdc","size":1000,"mountpoints":[null],"type":"disk","rm":true,"children":[
            {"name":"sdc1","path":"/dev/sdc1","fstype":"crypto_LUKS","uuid":"luks-closed","size":1000,"mountpoints":[null],"type":"part"}]},
          {"name":"sdd","path":"/dev/sdd","size":64,"mountpoints":[null],"type":"disk","hotplug":true,"children":[
            {"name":"sdd1","path":"/dev/sdd1","fstype":"exfat","label":"MÓJ PENDRIVE","uuid":"EX-1","size":64,"mountpoints":[null],"type":"part"}]}
        ]}
        """;

    [Fact]
    public void Lists_only_real_unmounted_partitions()
    {
        var all = BlockDevices.Parse(Json);
        var names = BlockDevices.Unmounted(all).Select(d => d.Name).ToList();
        Assert.Equal(["sda2", "dane", "sdc1", "sdd1"], names);
    }

    [Fact]
    public void Inside_of_an_unlocked_luks()
    {
        var all = BlockDevices.Parse(Json);
        Assert.Equal("dane", BlockDevices.Unlocked(all, "/dev/sdb1")?.Name);
        Assert.Null(BlockDevices.Unlocked(all, "/dev/sdc1"));
        Assert.Null(BlockDevices.Unlocked(all, "/dev/nie-ma"));
    }

    [Fact]
    public void Removable_and_model_inherited()
    {
        var all = BlockDevices.Parse(Json);
        Assert.True(all.Single(d => d.Name == "sdd1").Removable);
        Assert.Equal("WD Blue", all.Single(d => d.Name == "sda2").Model);
        Assert.True(all.Single(d => d.Name == "sdc1").IsLocked);
        Assert.Equal(["/", "/home"], all.Single(d => d.Name == "nvme0n1p2").MountPoints);
    }

    [Fact]
    public void Locked_disk_is_named_after_its_model()
    {
        // Obudowa USB podaje producenta osobno, dysk SATA wpisuje tam nazwę złącza, a pendrive „USB”.
        var all = BlockDevices.Parse("""
            {"blockdevices":[
              {"name":"sda","path":"/dev/sda","size":1000,"mountpoints":[null],"type":"disk","vendor":"KINGSTON","model":"DT100","tran":"usb","children":[
                {"name":"sda1","path":"/dev/sda1","fstype":"crypto_LUKS","size":1000,"mountpoints":[null],"type":"part"}]},
              {"name":"sdb","path":"/dev/sdb","size":9000,"mountpoints":[null],"type":"disk","vendor":"ATA     ","model":"WD Blue","tran":"sata","children":[
                {"name":"sdb1","path":"/dev/sdb1","fstype":"crypto_LUKS","size":4000,"mountpoints":[null],"type":"part"},
                {"name":"sdb2","path":"/dev/sdb2","fstype":"crypto_LUKS","size":4000,"mountpoints":[null],"type":"part"},
                {"name":"sdb3","path":"/dev/sdb3","fstype":"crypto_LUKS","size":4000,"mountpoints":[null],"type":"part","label":"Kopie"},
                {"name":"sdb4","path":"/dev/sdb4","fstype":"ext4","size":4000,"mountpoints":[null],"type":"part"}]},
              {"name":"sdc","path":"/dev/sdc","fstype":"crypto_LUKS","size":500,"mountpoints":[null],"type":"disk","vendor":" USB","model":" Cruzer Blade","tran":"usb"},
              {"name":"sdd","path":"/dev/sdd","fstype":"crypto_LUKS","size":500,"mountpoints":[null],"type":"disk"}
            ]}
            """);
        var names = BlockDevices.DisplayNames(BlockDevices.Unmounted(all), b => $"{b} B");
        Assert.Equal("KINGSTON DT100 (zaszyfrowany)", names["/dev/sda1"]);
        Assert.Equal("WD Blue (zaszyfrowany, sdb1)", names["/dev/sdb1"]); // dwie takie same: dopiero wtedy nazwa urządzenia
        Assert.Equal("WD Blue (zaszyfrowany, sdb2)", names["/dev/sdb2"]);
        Assert.Equal("Kopie (zaszyfrowany)", names["/dev/sdb3"]);
        Assert.Equal("Dysk 4000 B (sdb4)", names["/dev/sdb4"]);
        Assert.Equal("Cruzer Blade (zaszyfrowany)", names["/dev/sdc"]);
        Assert.Equal("Dysk 500 B (zaszyfrowany)", names["/dev/sdd"]);
        Assert.Equal("KINGSTON DT100", BlockDevices.LockedName(all.Single(d => d.Name == "sda1"), b => $"{b} B"));
    }

    [Fact]
    public void Fstab_lines_per_filesystem()
    {
        var all = BlockDevices.Parse(Json);
        var ntfs = all.Single(d => d.Name == "sda2");
        Assert.Equal("UUID=NTFS1 /mnt/windows ntfs3 uid=1000,gid=1000,umask=022,windows_names,nofail,x-systemd.automount,x-systemd.device-timeout=10s 0 0",
            BlockDevices.FstabLine(ntfs, BlockDevices.SuggestedMountPoint(ntfs), 1000, 1000));
        var dane = all.Single(d => d.Name == "dane");
        Assert.Equal("UUID=u-dane /mnt/moje\\040dane btrfs defaults,noatime,nofail,x-systemd.automount,x-systemd.device-timeout=10s 0 0",
            BlockDevices.FstabLine(dane, "/mnt/moje dane", 1000, 1000));
        Assert.Null(BlockDevices.FstabLine(all.Single(d => d.Name == "sdc1"), "/mnt/x", 1000, 1000)); // zablokowany LUKS
    }

    [Fact]
    public void Suggested_mount_point_is_safe()
    {
        var all = BlockDevices.Parse(Json);
        Assert.Equal("/mnt/moj-pendrive", BlockDevices.SuggestedMountPoint(all.Single(d => d.Name == "sdd1")));
        Assert.Equal("/mnt/dysk-luksclos", BlockDevices.SuggestedMountPoint(all.Single(d => d.Name == "sdc1")));
        Assert.True(BlockDevices.IsSafeMountPoint("/mnt/dysk"));
        Assert.False(BlockDevices.IsSafeMountPoint("/mnt/../etc"));
        Assert.False(BlockDevices.IsSafeMountPoint("/etc/x"));
        Assert.False(BlockDevices.IsSafeMountPoint("/mnt/a\nb"));
    }

    [Fact]
    public void Disk_unknown_to_udisks_yet_is_worth_retrying()
    {
        Assert.True(BlockDevices.IsNotReadyYet("Error looking up object for device /dev/sdd1\n"));
        Assert.False(BlockDevices.IsNotReadyYet("Error mounting /dev/sdd1: GDBus.Error:org.freedesktop.UDisks2.Error.AlreadyMounted: Device /dev/sdd1 is already mounted at `/run/media/u/D'.\n"));
        Assert.False(BlockDevices.IsNotReadyYet("Error mounting /dev/sdd1: GDBus.Error:org.freedesktop.UDisks2.Error.NotAuthorized: Not authorized to perform operation\n"));
    }

    [Theory]
    [InlineData("/dev/sdb1", "ntfsclone|--force|/dev/disk/by-id/usb-Dysk-part1", "ntfsclone")]
    [InlineData("/dev/sdb1", "/usr/bin/dd|if=/dev/sdb|of=/tmp/a", "dd")]
    [InlineData("/dev/nvme0n1p2", "dd|if=/dev/nvme0n1", "dd")]
    [InlineData("/dev/sdb12", "dd|if=/dev/sdb1", null)]
    [InlineData("/dev/sdc1", "dd|if=/dev/sdb", null)]
    [InlineData("/dev/sdb1", "udisksctl|mount|-b|/dev/sdb1", null)]
    [InlineData("/dev/sdb1", "/usr/sbin/mount.ntfs-3g|/dev/sdb1|/media/u/D", null)]
    [InlineData("/dev/sdb1", "xterm|-e|sh|-c|\"$@\"|sh|udisksctl|unlock|-b|/dev/sdb", null)]
    [InlineData("/dev/sdb1", "sudo|dd|if=/dev/sdb", "sudo")]
    [InlineData("/dev/sdb1", "cat|/kopie/dev/sdb1", null)]
    [InlineData("/dev/sdb1", "/dev/sdb1", null)]
    public void UsedBy_FindsProgramReadingTheDrive(string device, string command, string? expected) =>
        Assert.Equal(expected, BlockDevices.UsedBy(device, [command.Split('|')],
            p => p == "/dev/disk/by-id/usb-Dysk-part1" ? "/dev/sdb1" : p));

    [Fact]
    public void Detects_fstab_conflicts()
    {
        var dane = BlockDevices.Parse(Json).Single(d => d.Name == "dane");
        const string fstab = "# UUID=u-dane /mnt/x btrfs defaults 0 0\nUUID=u-root / btrfs subvol=/@ 0 0\n/dev/sdz1 /mnt/dysk ext4 defaults 0 2\n";
        Assert.Null(BlockDevices.FstabConflict(fstab, dane, "/mnt/inne"));
        Assert.NotNull(BlockDevices.FstabConflict(fstab, dane, "/mnt/dysk"));
        Assert.NotNull(BlockDevices.FstabConflict(fstab + "UUID=u-dane /srv/d btrfs defaults 0 0\n", dane, "/mnt/inne"));
    }
}
