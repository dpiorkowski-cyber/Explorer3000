using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

public sealed class DriveEjectTests
{
    const string Json = """
        {"blockdevices":[
          {"name":"sda","path":"/dev/sda","size":2000,"mountpoints":[null],"type":"disk","model":"WD Blue","rm":false,"hotplug":true,"tran":"sata","children":[
            {"name":"sda1","path":"/dev/sda1","fstype":"ext4","label":"Dane","size":2000,"mountpoints":["/mnt/dysk"],"type":"part","hotplug":true}]},
          {"name":"sdb","path":"/dev/sdb","size":1000,"mountpoints":[null],"type":"disk","model":"Elements 25A3 ","rm":false,"hotplug":false,"tran":"usb","children":[
            {"name":"sdb1","path":"/dev/sdb1","fstype":"crypto_LUKS","label":"Sejf","size":600,"mountpoints":[null],"type":"part","children":[
              {"name":"kopie","path":"/dev/mapper/kopie","fstype":"btrfs","label":"Kopie","size":590,"mountpoints":["/mnt/kopie","/mnt/kopie/migawki"],"type":"crypt"}]},
            {"name":"sdb2","path":"/dev/sdb2","fstype":"exfat","label":"FILMY","size":400,"mountpoints":["/run/media/jan/FILMY"],"type":"part"},
            {"name":"sdb3","path":"/dev/sdb3","fstype":"crypto_LUKS","size":10,"mountpoints":[null],"type":"part"}]},
          {"name":"sdc","path":"/dev/sdc","size":64,"mountpoints":[null],"type":"disk","rm":true,"tran":"usb","children":[
            {"name":"sdc1","path":"/dev/sdc1","fstype":"exfat","label":"MÓJ PENDRIVE","size":64,"mountpoints":[null],"type":"part"}]},
          {"name":"sdd","path":"/dev/sdd","size":64,"mountpoints":[null],"type":"disk","rm":true,"tran":"usb","children":[
            {"name":"sdd1","path":"/dev/sdd1","fstype":"ext4","size":60,"mountpoints":["/"],"type":"part"},
            {"name":"sdd2","path":"/dev/sdd2","fstype":"exfat","size":4,"mountpoints":["/run/media/jan/X"],"type":"part"}]},
          {"name":"sr0","path":"/dev/sr0","fstype":"iso9660","label":"PŁYTA","size":64,"mountpoints":["/run/media/jan/PŁYTA"],"type":"rom","rm":true,"tran":"usb"},
          {"name":"sde","path":"/dev/sde","fstype":"vfat","size":64,"mountpoints":["/run/media/jan/1234"],"type":"disk","model":"Flash Disk","rm":true,"tran":"usb"}
        ]}
        """;

    static readonly IReadOnlyList<BlockDevice> All = BlockDevices.Parse(Json);
    static DriveEject? For(string device) => DriveEject.For(All, device, s => $"{s} B");

    [Theory]
    [InlineData("/dev/mapper/kopie")] // wnętrze zaszyfrowanej partycji
    [InlineData("/dev/sdb2")]
    [InlineData("/dev/sdb3")]         // zamknięta
    [InlineData("/dev/sdb")]
    public void Whole_disk_from_the_inside_out(string device)
    {
        var plan = For(device)!;
        Assert.Equal("/dev/sdb", plan.Disk);
        Assert.Equal(["/dev/sdb2", "/dev/mapper/kopie"], plan.Mounted.Select(d => d.Path));
        Assert.Equal(["/dev/sdb1"], plan.Unlocked.Select(d => d.Path)); // sdb3 jest już zamknięta
        Assert.Equal("Elements 25A3", plan.Name); // kilka partycji: nazwa dysku, nie jednej z nich
    }

    [Fact]
    public void Disk_with_nothing_mounted_can_be_removed_too()
    {
        var plan = For("/dev/sdc1")!;
        Assert.Equal("MÓJ PENDRIVE", plan.Name);
        Assert.Empty(plan.Mounted);
        Assert.Empty(plan.Unlocked);
        Assert.Equal("Flash Disk", For("/dev/sde")!.Name); // bez partycji i bez etykiety
    }

    [Theory]
    [InlineData("/dev/sda1")] // dysk wewnętrzny, choć SATA podaje „hotplug”
    [InlineData("/dev/sdd2")] // system działa z tego pendrive'a
    [InlineData("/dev/sr0")]
    [InlineData("/dev/sdz1")]
    public void Not_offered(string device) => Assert.Null(For(device));

    [Fact]
    public void Open_image_can_be_detached_like_a_disk()
    {
        var all = BlockDevices.Parse("""
            {"blockdevices":[
              {"name":"loop0","path":"/dev/loop0","size":700,"type":"loop","fstype":"ntfs","label":"KINGSTON","mountpoints":["/run/media/jan/KINGSTON"]},
              {"name":"loop1","path":"/dev/loop1","size":1000,"type":"loop","fstype":null,"mountpoints":[null],"children":[
                {"name":"loop1p1","path":"/dev/loop1p1","size":500,"type":"part","fstype":"ntfs","label":"Windows","mountpoints":[null]},
                {"name":"loop1p2","path":"/dev/loop1p2","size":300,"type":"part","fstype":"crypto_LUKS","mountpoints":[null],"children":[
                  {"name":"dane","path":"/dev/mapper/dane","size":299,"type":"crypt","fstype":"ext4","label":"Dane","mountpoints":["/run/media/jan/Dane"]}]}]},
              {"name":"loop2","path":"/dev/loop2","size":700,"type":"loop","fstype":"squashfs","mountpoints":["/snap/core/1"]},
              {"name":"loop3","path":"/dev/loop3","size":700,"type":"loop","fstype":"ext4","mountpoints":["/"]}]}
            """);
        DriveEject? Plan(string device) => DriveEject.For(all, device, s => $"{s} B");

        var one = Plan("/dev/loop0")!;
        Assert.True(one.Image);
        Assert.Equal("KINGSTON", one.Name);
        Assert.Equal(["/dev/loop0"], one.Mounted.Select(d => d.Path));

        var two = Plan("/run/media/jan/Dane")!; // jądro podaje czasem inną nazwę niż lsblk, wtedy wskazuje punkt montowania
        Assert.True(two.Image);
        Assert.Equal("/dev/loop1", two.Disk);
        Assert.Equal(["/dev/mapper/dane"], two.Mounted.Select(d => d.Path));
        Assert.Equal(["/dev/loop1p2"], two.Unlocked.Select(d => d.Path));

        Assert.Null(Plan("/dev/loop2")); // paczka snap
        Assert.Null(Plan("/dev/loop3")); // system uruchomiony z obrazu
        Assert.False(For("/dev/sdb2")!.Image);

        // Druga partycja otwartego obrazu też nie udaje dysku.
        Assert.Equal("Windows (loop1p1, obraz dysku)", BlockDevices.DisplayName(all.Single(d => d.Path == "/dev/loop1p1"), s => $"{s} B"));
    }

    [Theory]
    [InlineData(true, new string[0], true)]
    [InlineData(true, new[] { "thumb" }, true)]
    [InlineData(false, new string[0], false)]
    [InlineData(true, new[] { "flash_sd", "flash_sdhc" }, false)] // zgasłby cały czytnik kart
    [InlineData(true, new[] { "optical_cd" }, false)]
    public void Power_is_cut_only_for_real_disks(bool can, string[] media, bool expected) => Assert.Equal(expected, DriveEject.PowersOff(can, media));

    [Fact]
    public void Programs_that_hold_the_disk()
    {
        if (OperatingSystem.IsWindows()) return;
        var proc = Directory.CreateTempSubdirectory("e3k-proc-").FullName;
        try
        {
            void Process(int pid, string name, string cwd, params string[] files)
            {
                var dir = Directory.CreateDirectory(Path.Combine(proc, pid.ToString(), "fd")).Parent!.FullName;
                File.WriteAllText(Path.Combine(dir, "comm"), name + "\n");
                File.CreateSymbolicLink(Path.Combine(dir, "cwd"), cwd);
                for (int i = 0; i < files.Length; i++) File.CreateSymbolicLink(Path.Combine(dir, "fd", i.ToString()), files[i]);
            }
            Process(10, "mpv", "/home/jan", "/dev/null", "/mnt/kopie/film.mkv");
            Process(11, "fish", "/mnt/kopie");
            Process(12, "kate", "/home/jan", "/mnt/kopie2/plik"); // podobna nazwa, inny dysk
            Process(13, "usunięty", "/home/jan", "/mnt/kopie/plik (deleted)");
            Directory.CreateDirectory(Path.Combine(proc, "sys"));

            Assert.Equal([(10, "mpv"), (11, "fish"), (13, "usunięty")], MountUsers.Find(["/mnt/kopie", "/mnt/inny"], proc).Order());
            Assert.Empty(MountUsers.Find([], proc));
        }
        finally { Directory.Delete(proc, recursive: true); }
    }

    /// <summary>Odłączanie w trakcie kopiowania radziło „zamknij pliki w tych programach”, choć dysk zajmował sam Explorer.</summary>
    [Fact]
    public void Reason_says_what_to_do()
    {
        const int self = 5;
        Assert.Null(MountUsers.Reason("KINGSTON", [], [], self));

        var working = MountUsers.Reason("KINGSTON", ["Kopiowanie: „a.zip” → KINGSTON"], [(self, "Explorer3000"), (7, "mpv")], self)!;
        Assert.Contains("Kopiowanie: „a.zip” → KINGSTON", working);
        Assert.Contains("Poczekaj", working);
        Assert.DoesNotContain("Zamknij", working);

        var others = MountUsers.Reason("KINGSTON", [], [(self, "Explorer3000"), (7, "mpv"), (8, "mpv"), (9, "fish")], self)!;
        Assert.Contains("używa teraz: mpv, fish.", others);

        Assert.Contains("podgląd", MountUsers.Reason("KINGSTON", [], [(self, "Explorer3000")], self));
    }
}
