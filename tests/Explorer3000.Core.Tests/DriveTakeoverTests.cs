using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

public sealed class DriveTakeoverTests
{
    [Theory]
    [InlineData("ext4", "/run/media/ola/kopie", true)]
    [InlineData("btrfs", "/mnt/dysk", true)]
    [InlineData("xfs", "/media/ola/dysk", true)]
    [InlineData("vfat", "/run/media/ola/PEN DRIVE", false)]   // FAT: właściciel z opcji montowania
    [InlineData("ntfs3", "/run/media/ola/win", false)]
    [InlineData("ext4", "/", false)]
    [InlineData("ext4", "/home", false)]
    [InlineData("ext4", "/mnt", false)]
    [InlineData("ext4", "/run/media/ola", false)]
    [InlineData("ext4", "/run/media/jan/kopie", false)]        // dysk innego użytkownika
    [InlineData("ext4", "/mnt/../etc", false)]
    public void Applies_only_to_data_drives_with_unix_permissions(string fs, string root, bool expected) =>
        Assert.Equal(expected, DriveTakeover.Applies(fs, root, "ola"));

    [Fact]
    public void Finds_the_deepest_mount()
    {
        MountLine[] mounts = [new("/dev/vda2", "/", "btrfs", "rw"), new("/dev/sdb1", "/run/media/ola/kopie", "ext4", "rw"), new("/dev/sdc1", "/run/media/ola/kopie2", "ext4", "rw")];
        Assert.Equal("/run/media/ola/kopie", DriveTakeover.MountOf("/run/media/ola/kopie/a/b.txt", mounts)!.Root);
        Assert.Equal("/run/media/ola/kopie", DriveTakeover.MountOf("/run/media/ola/kopie", mounts)!.Root);
        Assert.Equal("/", DriveTakeover.MountOf("/home/ola", mounts)!.Root);
    }

    [Theory]
    [InlineData("Access to the path '/run/media/ola/kopie/zapis.txt' is denied.", "/run/media/ola/kopie/zapis.txt")]
    [InlineData("Nie udało się skopiować:\nAccess to the path '/run/media/ola/kopie/Nowy folder' is denied.", "/run/media/ola/kopie/Nowy folder")]
    [InlineData("Could not find a part of the path '/x/y'.", null)]
    [InlineData("Access denied", null)]
    public void Extracts_denied_path(string message, string? expected) => Assert.Equal(expected, DriveTakeover.DeniedPathIn(message));
}
