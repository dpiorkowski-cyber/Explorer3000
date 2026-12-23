using System.Runtime.Versioning;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Uprawnienia kopii z dysku, który ich nie przechowuje (NTFS, FAT, exFAT), i kopii między dyskami linuksowymi.
/// Prawdziwy NTFS: zamontuj go i podaj pusty folder na nim w E3K_NTFS_DIR, np. (root)
/// <c>ntfs-3g obraz.img /mnt/dysk -o uid=1000,gid=1000,umask=022</c>. Bez E3K_NTFS_DIR te testy nic nie robią.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class CopyModeTests : IDisposable
{
    static readonly string? Ntfs = Environment.GetEnvironmentVariable("E3K_NTFS_DIR") is { Length: > 0 } dir ? dir : null;
    readonly string _root = Directory.CreateTempSubdirectory("e3k-mode-").FullName;

    public void Dispose()
    {
        Directory.Delete(_root, recursive: true);
        if (Ntfs == null) return;
        foreach (var name in new[] { "Zdjęcia", "praca" })
            if (Directory.Exists(Path.Combine(Ntfs, name))) Directory.Delete(Path.Combine(Ntfs, name), recursive: true);
    }

    static UnixFileMode Octal(string s) => (UnixFileMode)Convert.ToInt32(s, 8);
    static string ModeOf(string path) => Convert.ToString((int)File.GetUnixFileMode(path), 8);

    static string Write(string path, string text, string? mode = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        if (mode != null) File.SetUnixFileMode(path, Octal(mode));
        return path;
    }

    static TransferResult Run(string source, string target, bool move, bool replace = false)
    {
        Directory.CreateDirectory(target);
        var plan = Transfer.Plan([source], target, move, CancellationToken.None);
        foreach (var s in plan.Steps.Where(s => s.IsConflict)) s.Choice = replace ? ConflictChoice.Replace : ConflictChoice.Skip;
        return Transfer.Execute(plan, null, CancellationToken.None);
    }

    [Theory]
    [InlineData("755", null, false, "022", "644")]  // montowanie z umask=022: zdjęcie nie jest programem
    [InlineData("755", null, true, "022", "644")]   // program też nie dostaje prawa wykonywania sam z siebie
    [InlineData("777", null, false, "022", "644")]
    [InlineData("777", null, false, "002", "664")]
    [InlineData("700", null, false, "022", "600")]  // dysk tylko dla właściciela: kopia nie jest czytelna dla innych
    [InlineData("555", null, false, "022", "444")]  // „tylko do odczytu” z Windows
    [InlineData("755", "600", false, "022", "600")] // „Zastąp”: uprawnienia zastępowanego pliku
    [InlineData("755", "755", true, "022", "755")]  // skrypt poprawiony na pendrivie wraca na miejsce
    [InlineData("755", "755", false, "022", "644")] // dawna kopia z nadmiarowym prawem
    [InlineData("755", "4755", true, "022", "755")]
    public void File_from_a_disk_without_permissions(string source, string? replaced, bool program, string umask, string expected) =>
        Assert.Equal(Octal(expected), CopyMode.ForFile(Octal(source), replaced == null ? null : Octal(replaced), program, Octal(umask)));

    [Theory]
    [InlineData("755", "022", "755")]
    [InlineData("777", "022", "755")]
    [InlineData("700", "022", "700")]
    [InlineData("555", "022", "755")] // w folderze „tylko do odczytu” z Windows nic nie znaczy
    public void Folder_from_a_disk_without_permissions(string source, string umask, string expected) =>
        Assert.Equal(Octal(expected), CopyMode.ForFolder(Octal(source), Octal(umask)));

    [Theory]
    [InlineData("/mnt/windows/a.jpg", true)]
    [InlineData("/mnt/windows2/a.jpg", false)]
    [InlineData("/media/usb/a", true)]
    [InlineData("/media/karta/a", true)]
    [InlineData("/media/stary/a", true)]
    [InlineData("/home/ola/a", false)]
    [InlineData("/home/ola/nas/a", false)]
    public void Knows_disks_without_permissions(string path, bool lacks)
    {
        // Montowanie przy pierwszym dostępie: w tym samym punkcie najpierw autofs, potem prawdziwy dysk.
        var mounts = new List<MountEntry>
        {
            new("/", "ext4"), new("/home", "btrfs"), new("/mnt/windows", "autofs"), new("/mnt/windows", "ntfs3"),
            new("/media/usb", "vfat"), new("/media/karta", "exfat"), new("/media/stary", "fuseblk"), new("/home/ola/nas", "fuse.sshfs"),
        };
        Assert.Equal(lacks, FileSystems.LacksPermissions(path, mounts));
    }

    [Fact]
    public void Umask_is_read_from_proc()
    {
        if (OperatingSystem.IsWindows()) return;
        var status = Write(Path.Combine(_root, "status"), "Name:\tx\nUmask:\t0077\nState:\tR\n");
        Assert.Equal(Octal("077"), CopyMode.ReadUmask(status));
        Assert.Equal(Octal("022"), CopyMode.ReadUmask(Path.Combine(_root, "brak")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Between_linux_disks_permissions_stay(bool move)
    {
        if (OperatingSystem.IsWindows()) return;
        var target = Path.Combine(_root, "cel");
        // Przeniesienie na inny dysk (tmpfs), żeby nie było samą zmianą nazwy.
        var other = move && Directory.Exists("/dev/shm") ? Directory.CreateTempSubdirectory("e3k-mode-").FullName : null;
        if (other != null)
        {
            Directory.Delete(other);
            other = Path.Combine("/dev/shm", Path.GetFileName(other));
        }
        var source = Path.Combine(other ?? _root, "praca");
        try
        {
            Write(Path.Combine(source, "run.sh"), "#!/bin/sh\n", "755");
            Write(Path.Combine(source, "dane.bin"), "x", "755");
            Write(Path.Combine(source, "klucz"), "x", "600");
            Write(Path.Combine(source, "wspólny"), "x", "666");
            File.SetUnixFileMode(source, Octal("711"));
            var result = Run(source, target, move);
            Assert.Empty(result.Errors);
            Assert.Equal(0, result.LostExecute);
        }
        finally { if (other != null && Directory.Exists(other)) Directory.Delete(other, recursive: true); }
        Assert.Equal("711", ModeOf(Path.Combine(target, "praca")));
        Assert.Equal("755", ModeOf(Path.Combine(target, "praca", "run.sh")));
        Assert.Equal("755", ModeOf(Path.Combine(target, "praca", "dane.bin")));
        Assert.Equal("600", ModeOf(Path.Combine(target, "praca", "klucz")));
        Assert.Equal("666", ModeOf(Path.Combine(target, "praca", "wspólny")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Real_ntfs_gives_ordinary_permissions(bool move)
    {
        if (Ntfs == null) return;
        var source = Path.Combine(Ntfs, "Zdjęcia");
        Write(Path.Combine(source, "a.jpg"), "obraz");
        Write(Path.Combine(source, "2024", "b.jpg"), "obraz");
        Write(Path.Combine(source, "run.sh"), "#!/bin/sh\n");
        Assert.Equal("755", ModeOf(Path.Combine(source, "a.jpg"))); // inaczej test niczego nie sprawdza
        var target = Path.Combine(_root, "cel");
        var result = Run(source, target, move);
        Assert.Empty(result.Errors);
        Assert.Equal(1, result.LostExecute);
        Assert.Equal(!move, Directory.Exists(source));
        var copy = Path.Combine(target, "Zdjęcia");
        foreach (var file in new[] { "a.jpg", "2024/b.jpg", "run.sh" }) Assert.Equal("644", ModeOf(Path.Combine(copy, file)));
        foreach (var folder in new[] { "", "2024" }) Assert.Equal("755", ModeOf(Path.Combine(copy, folder)));
        // Cofnij rozpoznaje własną kopię mimo zmienionych uprawnień.
        var undo = Transfer.Undo(move, result.Completed);
        Assert.Empty(undo.Errors);
        Assert.False(Directory.Exists(copy));
        Assert.True(File.Exists(Path.Combine(source, "2024", "b.jpg")));
    }

    [Fact]
    public void Real_ntfs_replacing_keeps_what_the_target_had()
    {
        if (Ntfs == null) return;
        var source = Path.Combine(Ntfs, "praca");
        var target = Path.Combine(_root, "cel");
        foreach (var (name, text, mode) in new[] { ("run.sh", "#!/bin/sh\n", "755"), ("a.jpg", "obraz", "755"), ("notatki", "x", "600") })
        {
            Write(Path.Combine(source, name), text + "nowe");
            Write(Path.Combine(target, "praca", name), text, mode);
        }
        var result = Run(source, target, move: false, replace: true);
        Assert.Empty(result.Errors);
        Assert.Equal(0, result.LostExecute);
        Assert.Equal("755", ModeOf(Path.Combine(target, "praca", "run.sh")));
        Assert.Equal("644", ModeOf(Path.Combine(target, "praca", "a.jpg")));
        Assert.Equal("600", ModeOf(Path.Combine(target, "praca", "notatki")));
        Assert.EndsWith("nowe", File.ReadAllText(Path.Combine(target, "praca", "run.sh")));
    }
}

/// <summary>To samo w synchronizacji: prawdziwy NTFS w E3K_NTFS_DIR (patrz <see cref="CopyModeTests"/>).</summary>
[Collection("SyncState")]
[SupportedOSPlatform("linux")]
public sealed class CopyModeSyncTests : SyncTestBase
{
    [Fact]
    public void Real_ntfs_sync_keeps_scripts_executable()
    {
        if (Environment.GetEnvironmentVariable("E3K_NTFS_DIR") is not { Length: > 0 } ntfs) return;
        var left = Directory.CreateDirectory(Path.Combine(ntfs, "synchronizacja")).FullName;
        try
        {
            var right = Dir("cel");
            File.WriteAllText(Path.Combine(left, "run.sh"), "#!/bin/sh\necho nowe\n");
            File.WriteAllText(Path.Combine(left, "nowy.txt"), "x");
            var script = Path.Combine(right, "run.sh");
            File.WriteAllText(script, "#!/bin/sh\n");
            File.SetUnixFileMode(script, (UnixFileMode)0x1ED); // 0755
            File.SetLastWriteTimeUtc(script, DateTime.UtcNow.AddDays(-1));
            var result = Run(SyncEngine.Plan(Job(left, right, SyncMode.Update), new SyncPlanOptions(Interactive: true)));
            Assert.True(result.Ok, string.Join("\n", result.Errors));
            Assert.Contains("nowe", File.ReadAllText(script));
            Assert.Equal((UnixFileMode)0x1ED, File.GetUnixFileMode(script));
            Assert.Equal((UnixFileMode)0x1A4, File.GetUnixFileMode(Path.Combine(right, "nowy.txt"))); // 0644
        }
        finally { Directory.Delete(left, recursive: true); }
    }
}
