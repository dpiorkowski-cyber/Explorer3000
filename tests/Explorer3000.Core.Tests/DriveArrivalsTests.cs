using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

public sealed class DriveArrivalsTests
{
    static readonly DateTime T0 = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
    const string Usb = "/org/freedesktop/UDisks2/drives/USB_1";

    static UdisksBlock Part(string device, string drive = Usb, bool isInternal = false) => new(device, drive, isInternal);

    [Fact]
    public void Partitions_of_one_disk_share_a_key()
    {
        var a = new DriveArrivals();
        Assert.Null(a.Added("/b/sdb", Part("/dev/sdb"), openable: false, T0)); // cały dysk, sama tablica partycji
        Assert.Equal(Usb, a.Added("/b/sdb1", Part("/dev/sdb1"), openable: true, T0));
        Assert.Equal(Usb, a.Added("/b/sdb2", Part("/dev/sdb2"), openable: true, T0.AddSeconds(1)));
        Assert.Equal(["/dev/sdb1", "/dev/sdb2"], a.Devices(Usb));
    }

    [Fact]
    public void Disk_connected_before_start_is_not_new()
    {
        var a = new DriveArrivals();
        a.AlreadyConnected("/b/sdb1");
        Assert.Null(a.Added("/b/sdb1", Part("/dev/sdb1"), openable: true, T0)); // udisks ruszył od nowa i zgłasza wszystko jeszcze raz
        Assert.Empty(a.Devices(Usb));
        Assert.Null(a.Removed("/b/sdb1", wholeBlock: true));
        Assert.Equal(Usb, a.Added("/b/sdb1", Part("/dev/sdb1"), openable: true, T0.AddMinutes(1))); // wypięty i podłączony znowu
    }

    [Fact]
    public void Internal_disk_is_ignored()
    {
        var a = new DriveArrivals();
        Assert.Null(a.Added("/b/dm_2d0", Part("/dev/dm-0", "/", isInternal: true), openable: true, T0));
        Assert.Null(a.Removed("/b/dm_2d0", wholeBlock: true));
    }

    [Fact]
    public void File_system_found_a_moment_later_counts_but_formatting_does_not()
    {
        var a = new DriveArrivals();
        Assert.Null(a.Added("/b/sdb1", Part("/dev/sdb1"), openable: false, T0));
        Assert.Equal(Usb, a.Added("/b/sdb1", null, openable: true, T0.AddSeconds(3)));

        var b = new DriveArrivals();
        Assert.Null(b.Added("/b/sdb1", Part("/dev/sdb1"), openable: false, T0));
        Assert.Null(b.Added("/b/sdb1", null, openable: true, T0.AddMinutes(5)));
    }

    [Fact]
    public void Reformatting_an_announced_disk_is_not_another_arrival()
    {
        var a = new DriveArrivals();
        Assert.Equal(Usb, a.Added("/b/sdb1", Part("/dev/sdb1"), openable: true, T0));
        Assert.Null(a.Removed("/b/sdb1", wholeBlock: false));
        Assert.Empty(a.Devices(Usb));
        Assert.Null(a.Added("/b/sdb1", null, openable: true, T0.AddMinutes(5)));
        Assert.Equal(["/dev/sdb1"], a.Devices(Usb));
    }

    [Fact]
    public void Disk_is_gone_with_its_last_partition()
    {
        var a = new DriveArrivals();
        a.Added("/b/sdb1", Part("/dev/sdb1"), openable: true, T0);
        a.Added("/b/sdb2", Part("/dev/sdb2"), openable: true, T0);
        Assert.Null(a.Removed("/b/sdb2", wholeBlock: true));
        Assert.Equal(Usb, a.Removed("/b/sdb1", wholeBlock: true));
        Assert.Null(a.Removed("/b/sdb1", wholeBlock: true));
    }

    [Fact]
    public void Drive_unknown_to_udisks_is_its_own_disk()
    {
        var a = new DriveArrivals();
        Assert.Equal("/b/x1", a.Added("/b/x1", Part("/dev/x1", "/"), openable: true, T0));
        Assert.Equal("/b/x2", a.Added("/b/x2", Part("/dev/x2", "/"), openable: true, T0));
        Assert.Equal(["/dev/x1"], a.Devices("/b/x1"));
    }

    // ------------------------------------------------------------------ treść

    static BlockDevice Dev(string name, string? fs, string? label = null, string? mount = null, string type = "part", string? partType = null, string? model = "Pendrive X") =>
        new("/dev/" + name, name, label, fs, 1000, null, mount == null ? [] : [mount], true, type, model, null, partType);

    static DriveNotice? Notice(IReadOnlyList<BlockDevice> all, params string[] devices) => DriveNotice.For(all, devices, n => n + " B");

    [Fact]
    public void One_partition()
    {
        var n = Notice([Dev("sdb", null, type: "disk"), Dev("sdb1", "exfat", "FOTO")], "/dev/sdb1")!;
        Assert.Equal("Podłączono dysk „FOTO”", n.Title);
        Assert.Equal("1000 B · exfat", n.Body);
        Assert.Equal([new DriveNoticeAction("/dev/sdb1", "Zamontuj i otwórz")], n.Actions);
        Assert.Equal("/dev/sdb1", n.Click);
        Assert.Equal("Podłączono dysk „Pendrive X”", Notice([Dev("sdb1", "exfat")], "/dev/sdb1")!.Title);
        Assert.Equal("Podłączono dysk", Notice([Dev("sdb1", "exfat", model: null)], "/dev/sdb1")!.Title);
    }

    [Fact]
    public void Button_says_what_it_does()
    {
        Assert.Equal("Otwórz", Notice([Dev("sdb1", "exfat", mount: "/media/x")], "/dev/sdb1")!.Actions[0].Label);
        var locked = Dev("sdb1", "crypto_LUKS", "Kopie");
        Assert.Equal("Odblokuj i otwórz", Notice([locked], "/dev/sdb1")!.Actions[0].Label);
        Assert.Equal("Odblokuj i otwórz", Notice([locked, Dev("wnetrze", "btrfs", type: "crypt")], "/dev/sdb1")!.Actions[0].Label);
        Assert.Equal("Otwórz", Notice([locked, Dev("wnetrze", "btrfs", mount: "/mnt/dysk", type: "crypt")], "/dev/sdb1")!.Actions[0].Label);
    }

    [Fact]
    public void Technical_partitions_do_not_count()
    {
        var efi = Dev("sdb2", "vfat", "VTOYEFI", partType: "0xef");
        Assert.Equal("Podłączono dysk „Ventoy”", Notice([Dev("sdb1", "exfat", "Ventoy"), efi], "/dev/sdb1", "/dev/sdb2")!.Title);
        Assert.Null(Notice([efi], "/dev/sdb2"));
        Assert.Null(Notice([Dev("sdb1", "exfat")], "/dev/sdc1")); // odłączony, zanim zdążyliśmy zapytać
    }

    [Fact]
    public void Several_partitions()
    {
        BlockDevice[] all = [Dev("sdb1", "exfat", "A"), Dev("sdb2", "ext4", "B"), Dev("sdb3", "ext4"), Dev("sdb4", "ext4", "D")];
        var n = Notice(all, "/dev/sdb1", "/dev/sdb2", "/dev/sdb3")!;
        Assert.Equal("Podłączono dysk „Pendrive X”", n.Title);
        Assert.Equal("A · 1000 B\nB · 1000 B\nsdb3 · 1000 B", n.Body);
        Assert.Equal(["Otwórz „A”", "Otwórz „B”", "Otwórz „sdb3”"], n.Actions.Select(x => x.Label));
        Assert.Null(n.Click);
        Assert.Equal([new DriveNoticeAction(null, "Pokaż dyski")], Notice(all, all.Select(d => d.Path).ToArray())!.Actions);
    }
}
