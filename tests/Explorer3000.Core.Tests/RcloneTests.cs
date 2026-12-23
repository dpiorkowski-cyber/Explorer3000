using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

public sealed class RcloneTests
{
    [Fact]
    public void Parses_listremotes_long()
    {
        var r = Rclone.ParseRemotes("gdrive:        drive\nicloud:       iclouddrive\nicloud photos: iclouddrive\nproton:       protondrive\nstary:\n\n");
        Assert.Equal(["gdrive", "icloud", "icloud photos", "proton", "stary"], r.Select(x => x.Name));
        Assert.Equal("protondrive", r[3].Type);
        Assert.Equal("", r[4].Type);
    }

    [Theory]
    [InlineData("/home/u/Proton Sync", "home_u_Proton_Sync")]
    [InlineData("proton:Dokumenty/Faktury", "proton_Dokumenty_Faktury")]
    [InlineData("/home/u/a_b/", "home_u_a_b")]
    public void Canonical_names(string path, string expected) => Assert.Equal(expected, Rclone.Canonical(path));

    // Udawany dysk: /home/u/{Proton Sync, a_b/c, a}; „a_b_c” jest niejednoznaczne, istnieje tylko /home/u/a_b/c.
    static IEnumerable<string> FakeDirs(string dir) => dir switch
    {
        "/" => ["home", "etc"],
        "/home" => ["u"],
        "/home/u" => ["Proton Sync", "a_b", "a"],
        "/home/u/a_b" => ["c"],
        "/home/u/a" => ["x"],
        _ => [],
    };

    [Fact]
    public void Resolves_ambiguous_local_paths_from_disk()
    {
        Assert.Equal("/home/u/Proton Sync", Rclone.ResolveLocal("home_u_Proton_Sync", FakeDirs));
        Assert.Equal("/home/u/a_b/c", Rclone.ResolveLocal("home_u_a_b_c", FakeDirs));
        Assert.Null(Rclone.ResolveLocal("home_u_brak", FakeDirs));
    }

    [Fact]
    public void Finds_bisync_folders_either_side()
    {
        var files = new[]
        {
            "/home/u/.cache/rclone/bisync/home_u_Proton_Sync..proton_Sync.path1.lst",
            "/home/u/.cache/rclone/bisync/home_u_Proton_Sync..proton_Sync.path2.lst",
            "/home/u/.cache/rclone/bisync/gdrive_Zdjecia..home_u_a_b_c.path1.lst",
            "/home/u/.cache/rclone/bisync/inny_X..home_u_a.path1.lst", // zdalna lokalizacja, której już nie ma
        };
        var found = Rclone.ParseBisync(files, ["proton", "gdrive"], FakeDirs);
        Assert.Equal([new BisyncFolder("/home/u/Proton Sync", "proton"), new BisyncFolder("/home/u/a_b/c", "gdrive")], found);
    }

    [Fact]
    public void Mount_point_under_home() => Assert.Equal("/home/u/Chmura/icloud photos", Rclone.MountPoint("/home/u", "icloud photos"));

    [Fact]
    public void Remote_of_rclone_mount()
    {
        Assert.Equal("proton", Rclone.RemoteOfMount(new MountLine("proton:", "/home/u/Chmura/proton", "fuse.rclone", "rw")));
        Assert.Equal("gdrive", Rclone.RemoteOfMount(new MountLine("gdrive:Zdjęcia", "/mnt/z", "fuse.rclone", "rw")));
        Assert.Null(Rclone.RemoteOfMount(new MountLine("ola@nas:/dane", "/home/u/Serwery/NAS", "fuse.sshfs", "rw")));
    }

    [Fact]
    public void Pending_uploads_count_dirty_vfs_metadata()
    {
        var dir = Path.Combine(Path.GetTempPath(), "e3k-vfsmeta-" + Guid.NewGuid().ToString("N"));
        try
        {
            Assert.Equal(0, Rclone.PendingUploads(dir)); // brak folderu
            Directory.CreateDirectory(Path.Combine(dir, "Dokumenty"));
            File.WriteAllText(Path.Combine(dir, "Dokumenty", "a.bin"), "{\n\t\"Size\": 3,\n\t\"Dirty\": true\n}");
            File.WriteAllText(Path.Combine(dir, "Dokumenty", "b.bin"), "{\n\t\"Size\": 3,\n\t\"Dirty\": false\n}");
            File.WriteAllText(Path.Combine(dir, "c.bin"), "{\"Dirty\":true}");
            Assert.Equal(2, Rclone.PendingUploads(dir));
        }
        finally { Directory.Delete(dir, true); }
    }
}
