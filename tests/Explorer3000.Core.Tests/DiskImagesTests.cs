using Explorer3000.Services;
using Xunit;

namespace Explorer3000.Core.Tests;

public class DiskImagesTests
{
    static byte[] Head(int at, params byte[] bytes)
    {
        var head = new byte[0x10048];
        bytes.CopyTo(head, at);
        return head;
    }

    static byte[] Text(string s) => System.Text.Encoding.Latin1.GetBytes(s);

    [Fact]
    public void Raw_images_are_recognised_by_content()
    {
        Assert.Equal(DiskImageKind.Raw, DiskImages.Detect(Head(3, Text("NTFS    "))));
        Assert.Equal(DiskImageKind.Raw, DiskImages.Detect(Head(512, Text("EFI PART"))));
        Assert.Equal(DiskImageKind.Raw, DiskImages.Detect(Head(0x438, 0x53, 0xEF)));
        Assert.Equal(DiskImageKind.Raw, DiskImages.Detect(Head(0x10040, Text("_BHRfS_M"))));
        Assert.Equal(DiskImageKind.Raw, DiskImages.Detect(Head(0, Text("LUKS\u00BA\u00BE"))));
        Assert.Equal(DiskImageKind.NtfsClone, DiskImages.Detect(Head(0, Text("\0ntfsclone-image\u0010\u0001"))));
        Assert.Equal(DiskImageKind.None, DiskImages.Detect(new byte[0x10048]));
        Assert.Equal(DiskImageKind.None, DiskImages.Detect(Text("LUKS")));
        Assert.Equal(DiskImageKind.None, DiskImages.Detect([]));
    }

    [Fact]
    public void Partition_table_needs_sensible_entries()
    {
        var head = Head(446, 0x80, 1, 1, 0, 0x07, 0xFE, 0xFF, 0xFF, 0, 8, 0, 0, 0, 0, 1, 0);
        Assert.Equal(DiskImageKind.None, DiskImages.Detect(head)); // bez znacznika na końcu
        head[510] = 0x55;
        head[511] = 0xAA;
        Assert.Equal(DiskImageKind.Raw, DiskImages.Detect(head));
        head[446] = 0x33; // kod programu, nie tabela
        Assert.Equal(DiskImageKind.None, DiskImages.Detect(head));
        var empty = new byte[1024];
        empty[510] = 0x55;
        empty[511] = 0xAA;
        Assert.Equal(DiskImageKind.None, DiskImages.Detect(empty));
    }

    [Fact]
    public void Other_files_with_these_extensions_open_as_before()
    {
        var dir = Directory.CreateTempSubdirectory("e3k-img").FullName;
        try
        {
            var photo = Path.Combine(dir, "zdjecie.RAW");
            File.WriteAllBytes(photo, Text("II*\0\0\0\0\0"));
            Assert.Equal(DiskImageKind.None, DiskImages.Detect(photo));
            var disk = Path.Combine(dir, "Dysk.IMG");
            File.WriteAllBytes(disk, Head(3, Text("NTFS    ")));
            Assert.Equal(DiskImageKind.Raw, DiskImages.Detect(disk));
            File.Move(disk, disk + ".bak");
            Assert.Equal(DiskImageKind.None, DiskImages.Detect(disk + ".bak"));
            Assert.Equal(DiskImageKind.None, DiskImages.Detect(disk)); // zniknął
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Volumes_of_a_disk_and_of_a_single_partition()
    {
        var all = BlockDevices.Parse("""
            {"blockdevices":[
              {"name":"loop0","path":"/dev/loop0","size":1000,"type":"loop","fstype":null,"children":[
                {"name":"loop0p1","path":"/dev/loop0p1","size":100,"type":"part","fstype":"vfat","parttype":"c12a7328-f81f-11d2-ba4b-00a0c93ec93b"},
                {"name":"loop0p2","path":"/dev/loop0p2","size":500,"type":"part","fstype":"ntfs","label":"Windows"},
                {"name":"loop0p3","path":"/dev/loop0p3","size":300,"type":"part","fstype":"crypto_LUKS","children":[
                  {"name":"dane","path":"/dev/mapper/dane","size":299,"type":"crypt","fstype":"ext4"}]}]},
              {"name":"loop1","path":"/dev/loop1","size":700,"type":"loop","fstype":"ntfs","label":"Dane"},
              {"name":"loop2","path":"/dev/loop2","size":700,"type":"loop","fstype":"squashfs"}]}
            """);
        Assert.Equal(["/dev/loop0p2", "/dev/mapper/dane"], DiskImages.Volumes(all, "/dev/loop0").Select(d => d.Path));
        Assert.Equal(["/dev/loop1"], DiskImages.Volumes(all, "/dev/loop1").Select(d => d.Path));
        Assert.Empty(DiskImages.Volumes(all, "/dev/loop2"));
        Assert.Empty(DiskImages.Volumes(all, "/dev/loop9"));
    }

    [Fact]
    public void Image_already_attached_is_found_by_its_file()
    {
        var dir = Directory.CreateTempSubdirectory("e3k-loop").FullName;
        try
        {
            var image = Path.Combine(dir, "dysk.img");
            File.WriteAllText(image, "");
            foreach (var (loop, file) in new[] { ("loop0", image + " (deleted)\n"), ("loop1", image + "\n"), ("loop2", "/inny.img\n") })
            {
                Directory.CreateDirectory(Path.Combine(dir, "sys", loop, "loop"));
                File.WriteAllText(Path.Combine(dir, "sys", loop, "loop", "backing_file"), file);
            }
            Directory.CreateDirectory(Path.Combine(dir, "sys", "loop3")); // wolny
            Assert.Equal(["/dev/loop1"], DiskImages.LoopsOf(image, Path.Combine(dir, "sys")));
            Assert.Empty(DiskImages.LoopsOf(image, Path.Combine(dir, "brak")));
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>Otwarty obraz wyglądał w „Miejscach” jak prawdziwy dysk o tej samej nazwie i nie dało się go odłączyć.</summary>
    [Fact]
    public void Device_from_an_image_leads_to_its_file()
    {
        if (OperatingSystem.IsWindows()) return;
        var sys = Directory.CreateTempSubdirectory("e3k-loop").FullName;
        try
        {
            void Loop(string name, string file)
            {
                Directory.CreateDirectory(Path.Combine(sys, name, "loop"));
                File.WriteAllText(Path.Combine(sys, name, "loop", "backing_file"), file + "\n");
            }
            Loop("loop90", "/mnt/dysk/stary dysk.img");
            Loop("loop91", "/mnt/dysk/usunięty.img (deleted)");
            Directory.CreateDirectory(Path.Combine(sys, "loop92"));                       // wolny
            Directory.CreateDirectory(Path.Combine(sys, "dm-90", "slaves", "loop90p3"));  // LUKS w obrazie
            Directory.CreateDirectory(Path.Combine(sys, "dm-91", "slaves", "sdz1"));      // LUKS na prawdziwym dysku

            Assert.Equal("/mnt/dysk/stary dysk.img", DiskImages.FileOf("/dev/loop90", sys));
            Assert.Equal("/mnt/dysk/stary dysk.img", DiskImages.FileOf("/dev/loop90p2", sys));
            Assert.Equal("/mnt/dysk/stary dysk.img", DiskImages.FileOf("/dev/dm-90", sys));
            Assert.Equal("/mnt/dysk/usunięty.img", DiskImages.FileOf("/dev/loop91", sys));
            foreach (var other in new[] { "/dev/loop92", "/dev/loop93", "/dev/dm-91", "/dev/dm-92", "/dev/sdz1", "nas:/dane", "" })
                Assert.Null(DiskImages.FileOf(other, sys));
        }
        finally { Directory.Delete(sys, true); }
        Assert.Equal("KINGSTON (obraz dysku, tylko do odczytu)", DiskImages.MountedName("KINGSTON", readOnly: true));
        Assert.Equal("KINGSTON (obraz dysku)", DiskImages.MountedName("KINGSTON", readOnly: false));
    }
}
