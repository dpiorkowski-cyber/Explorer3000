using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

public sealed class SyncFsLimitsTests
{
    [Fact]
    public void Findmnt_reads_fs_type()
    {
        var v = SystemVolumeProbe.ParseFindmnt("UUID=\"A1B2\" TARGET=\"/run/media/ja/Kopia\" FSTYPE=\"ntfs3\"");
        Assert.Equal("ntfs3", v!.FsType);
        Assert.Null(SystemVolumeProbe.ParseFindmnt("UUID=\"x\" TARGET=\"/\"")!.FsType);
    }

    [Theory]
    [InlineData("ntfs3", true)]
    [InlineData("fuseblk", true)]
    [InlineData("exfat", true)]
    [InlineData("vfat", true)]
    [InlineData("btrfs", false)]
    [InlineData("ext4", false)]
    [InlineData(null, false)]
    public void Notes_only_for_limited_filesystems(string? fs, bool note) => Assert.Equal(note, SyncFsLimits.Note(fs) != null);
}
