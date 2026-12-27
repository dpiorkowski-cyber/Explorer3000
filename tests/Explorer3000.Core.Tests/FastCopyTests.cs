using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Kopiowanie na Linuksie: puste miejsca w plikach, etykiety i ACL, klon na btrfs i XFS.
/// Klon sprawdza się na folderze z E3K_CLONE_DIR (btrfs albo XFS), a bez niej obok programu testów, jeśli leży na takim
/// dysku. Dysk bez dodatkowych atrybutów (ramfs) podaje E3K_NOXATTR_DIR, patrz tools/test-fs.sh. Bez nich te testy nic nie robią.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class FastCopyTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("e3k-fast-").FullName;
    readonly List<string> _also = new();

    public void Dispose()
    {
        Directory.Delete(_root, recursive: true);
        foreach (var dir in _also) Directory.Delete(dir, recursive: true);
    }

    string In(params string[] parts) => Path.Combine([_root, .. parts]);

    static byte[] Hash(string path)
    {
        using var s = File.OpenRead(path);
        return SHA256.HashData(s);
    }

    static long Allocated(string path)
    {
        Assert.True(UnixNative.Stat(path, follow: true, out var st));
        return st.Blocks * 512;
    }

    /// <summary>Plik z danymi tylko w podanych miejscach; reszta to puste miejsca.</summary>
    static void Sparse(string path, long length, params (long At, int Size)[] data)
    {
        using var f = new FileStream(path, FileMode.CreateNew);
        f.SetLength(length);
        foreach (var (at, size) in data)
        {
            f.Position = at;
            f.Write(RandomNumberGenerator.GetBytes(size));
        }
    }

    static void Tag(string path, string value, string name = "user.xdg.tags") =>
        Assert.True(UnixAttributes.WriteUser(path, [new UnixAttribute(name, System.Text.Encoding.UTF8.GetBytes(value))]));

    static string? TagOf(string path, string name = "user.xdg.tags") =>
        UnixAttributes.Read(path).FirstOrDefault(a => a.Name == name) is { } a ? System.Text.Encoding.UTF8.GetString(a.Value) : null;

    /// <summary>Właściciel rw, użytkownik 1234 rw, grupa właściciela nic, górna granica rw, inni nic.</summary>
    static UnixAttribute Acl(string name = "system.posix_acl_access")
    {
        var bytes = new List<byte>(BitConverter.GetBytes(2));
        foreach (var (tag, perm, id) in new (ushort, ushort, uint)[] { (1, 6, uint.MaxValue), (2, 6, 1234), (4, 0, uint.MaxValue), (0x10, 6, uint.MaxValue), (0x20, 0, uint.MaxValue) })
            bytes.AddRange([.. BitConverter.GetBytes(tag), .. BitConverter.GetBytes(perm), .. BitConverter.GetBytes(id)]);
        return new UnixAttribute(name, [.. bytes]);
    }

    static TransferResult Run(string source, string target, bool move)
    {
        Directory.CreateDirectory(target);
        return Transfer.Execute(Transfer.Plan([source], target, move, default), null, default);
    }

    [Fact]
    public void Empty_space_stays_empty_in_the_copy()
    {
        if (OperatingSystem.IsWindows()) return; // atrybuty i puste miejsca tylko w Linuksie
        const long mb = 1 << 20;
        Sparse(In("obraz.img"), 64 * mb, (0, 4096), (20 * mb, 300_000), (40 * mb + 5, 1 << 20));
        if (Allocated(In("obraz.img")) > 8 * mb) return; // dysk testów nie zna pustych miejsc

        var seen = new List<long>();
        FileCopy.CopySafe(In("obraz.img"), In("kopia.img"), overwrite: false, seen.Add, default);

        Assert.Equal(64 * mb, new FileInfo(In("kopia.img")).Length);
        Assert.Equal(Hash(In("obraz.img")), Hash(In("kopia.img")));
        Assert.True(Allocated(In("kopia.img")) < 8 * mb, $"kopia zajmuje {Allocated(In("kopia.img"))} B");
        Assert.Equal(64 * mb, seen[^1]);
        Assert.Equal(seen.Order(), seen);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 1)]
    [InlineData(5_000_000, 0)]          // samo puste miejsce
    [InlineData(5_000_000, 1)]          // dane na samym końcu
    [InlineData(4096, 4096)]
    [InlineData(1 << 20, (1 << 20) + 7)]
    public void Any_layout_copies_byte_for_byte(long hole, int data)
    {
        Sparse(In("a"), hole + data, (hole, data));
        FileCopy.CopySafe(In("a"), In("b"), overwrite: false, _ => { }, default);
        Assert.Equal(hole + data, new FileInfo(In("b")).Length);
        Assert.Equal(Hash(In("a")), Hash(In("b")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Tags_go_with_files_and_folders(bool readOnly)
    {
        if (OperatingSystem.IsWindows()) return; // atrybuty i puste miejsca tylko w Linuksie
        Directory.CreateDirectory(In("z", "folder"));
        File.WriteAllText(In("z", "folder", "zdjęcie.jpg"), "x");
        Tag(In("z", "folder", "zdjęcie.jpg"), "wakacje,Zażółć");
        Tag(In("z", "folder"), "ważne");
        if (readOnly) File.SetUnixFileMode(In("z", "folder", "zdjęcie.jpg"), UnixFileMode.UserRead);

        var result = Run(In("z", "folder"), In("do"), move: false);

        Assert.Empty(result.Errors);
        Assert.Equal(0, result.LostAttributes);
        Assert.Equal("wakacje,Zażółć", TagOf(In("do", "folder", "zdjęcie.jpg")));
        Assert.Equal("ważne", TagOf(In("do", "folder")));
        Assert.Equal(File.GetUnixFileMode(In("z", "folder", "zdjęcie.jpg")), File.GetUnixFileMode(In("do", "folder", "zdjęcie.jpg")));
        Assert.Equal(File.GetLastWriteTimeUtc(In("z", "folder", "zdjęcie.jpg")), File.GetLastWriteTimeUtc(In("do", "folder", "zdjęcie.jpg")));
    }

    [Fact]
    public void Access_lists_go_with_the_file()
    {
        if (OperatingSystem.IsWindows()) return; // atrybuty i puste miejsca tylko w Linuksie
        File.WriteAllText(In("a"), "x");
        if (!UnixAttributes.WriteAcl(In("a"), [Acl()])) return; // dysk testów bez ACL
        FileCopy.CopySafe(In("a"), In("b"), overwrite: false, _ => { }, default);
        Assert.Equal(Acl().Value, UnixAttributes.Read(In("b")).Single().Value);
        Assert.Equal(File.GetUnixFileMode(In("a")), File.GetUnixFileMode(In("b")));
    }

    [Fact]
    public void Default_access_list_of_a_folder_does_not_leak_into_the_copied_files()
    {
        if (OperatingSystem.IsWindows()) return; // atrybuty i puste miejsca tylko w Linuksie
        Directory.CreateDirectory(In("z", "folder"));
        File.WriteAllText(In("z", "folder", "plik"), "x"); // powstał przed nadaniem listy, więc jej nie ma
        if (!UnixAttributes.WriteAcl(In("z", "folder"), [Acl("system.posix_acl_default")])) return;
        Run(In("z", "folder"), In("do"), move: false);
        Assert.Equal("system.posix_acl_default", UnixAttributes.Read(In("do", "folder")).Single().Name);
        Assert.Empty(UnixAttributes.Read(In("do", "folder", "plik")));
    }

    [Fact]
    public void Undo_gives_a_merged_folder_its_tag_back()
    {
        if (OperatingSystem.IsWindows()) return; // atrybuty i puste miejsca tylko w Linuksie
        Directory.CreateDirectory(In("z", "folder"));
        Directory.CreateDirectory(In("do", "folder"));
        File.WriteAllText(In("z", "folder", "plik"), "x");
        Tag(In("z", "folder"), "ważne");

        var result = Run(In("z", "folder"), In("do"), move: true);
        Assert.False(Directory.Exists(In("z", "folder")));
        Transfer.Undo(true, result.Completed);

        Assert.Equal("ważne", TagOf(In("z", "folder")));
        Assert.True(File.Exists(In("z", "folder", "plik")));
    }

    [Fact]
    public void Disk_without_attributes_is_reported_once_and_never_opens_the_file_wider()
    {
        if (Environment.GetEnvironmentVariable("E3K_NOXATTR_DIR") is not { Length: > 0 } disk) return;
        var target = Path.Combine(disk, "bez-atrybutow");
        _also.Add(target);
        Directory.CreateDirectory(In("folder"));
        File.WriteAllText(In("folder", "z etykietą"), "x");
        File.WriteAllText(In("folder", "zwykły"), "x");
        File.WriteAllText(In("folder", "tajne"), "x");
        Tag(In("folder", "z etykietą"), "ważne");
        Tag(In("folder"), "ważne");
        int expected = 2;
        // Lista dostępu: „grupa” we wspólnych uprawnieniach (rw) to tylko górna granica, naprawdę grupa nie ma nic.
        bool acl = UnixAttributes.WriteAcl(In("folder", "tajne"), [Acl()]);
        if (acl) expected++;

        var result = Run(In("folder"), target, move: false);

        Assert.Empty(result.Errors);
        Assert.Equal(expected, result.LostAttributes);
        if (acl) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(target, "folder", "tajne")));
    }

    [Fact]
    public void Clone_is_used_for_copying()
    {
        if (CloneDisk.Create() is not { } dir) return;
        _also.Add(dir);
        string At(string name) => Path.Combine(dir, name);
        Directory.CreateDirectory(At("źródło"));
        var original = Path.Combine(At("źródło"), "film.mkv");
        File.WriteAllBytes(original, RandomNumberGenerator.GetBytes(3_000_001));
        Tag(original, "ważne");

        var copied = Run(original, At("kopia"), move: false);

        Assert.Empty(copied.Errors);
        Assert.Equal(3_000_001, copied.Bytes);
        var clone = Path.Combine(At("kopia"), "film.mkv");
        Assert.True(CloneDisk.Shared(clone));
        Assert.Equal(Hash(original), Hash(clone));
        Assert.Equal("ważne", TagOf(clone));
        // Zmiana klonu nie rusza oryginału.
        var before = Hash(original);
        using (var f = File.OpenWrite(clone)) f.Write("inne"u8);
        Assert.Equal(before, Hash(original));
    }
}

/// <summary>Synchronizacja ma mieć własne dane, a nie klon: uszkodzone miejsce na dysku zepsułoby oba pliki naraz.</summary>
[Collection("SyncState")]
[SupportedOSPlatform("linux")]
public sealed class FastCopySyncTests : SyncTestBase
{
    [Fact]
    public void Sync_makes_a_full_copy_even_where_a_clone_is_possible()
    {
        if (CloneDisk.Create() is not { } dir) return;
        try
        {
            var left = Directory.CreateDirectory(Path.Combine(dir, "źródło")).FullName;
            var right = Directory.CreateDirectory(Path.Combine(dir, "cel")).FullName;
            File.WriteAllBytes(Path.Combine(left, "film.mkv"), RandomNumberGenerator.GetBytes(3_000_001));
            Assert.True(UnixAttributes.WriteUser(Path.Combine(left, "film.mkv"), [new UnixAttribute("user.xdg.tags", "ważne"u8.ToArray())]));

            var result = Run(SyncEngine.Plan(Job(left, right, SyncMode.Update), new SyncPlanOptions(Interactive: true)));

            Assert.True(result.Ok, string.Join("\n", result.Errors));
            var copy = Path.Combine(right, "film.mkv");
            Assert.False(CloneDisk.Shared(copy));
            Assert.Equal(File.ReadAllBytes(Path.Combine(left, "film.mkv")), File.ReadAllBytes(copy));
            Assert.Equal("ważne"u8.ToArray(), UnixAttributes.Read(copy).Single().Value);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}

/// <summary>Dysk, na którym da się klonować: btrfs albo XFS.</summary>
[SupportedOSPlatform("linux")]
static class CloneDisk
{
    /// <summary>Folder na dysku z klonowaniem albo null.</summary>
    public static string? Create()
    {
        var given = Environment.GetEnvironmentVariable("E3K_CLONE_DIR");
        var parent = given is { Length: > 0 } ? given : AppContext.BaseDirectory;
        var dir = Path.Combine(parent, "e3k-klon-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        bool works;
        using (var a = new FileStream(Path.Combine(dir, "a"), FileMode.CreateNew, FileAccess.ReadWrite))
        using (var b = new FileStream(Path.Combine(dir, "b"), FileMode.CreateNew))
        {
            a.Write(new byte[8192]);
            a.Flush(true);
            works = UnixCopy.TryClone(a.SafeFileHandle, b.SafeFileHandle);
        }
        if (works) return dir;
        Directory.Delete(dir, recursive: true);
        Assert.True(given is null or "", "E3K_CLONE_DIR nie leży na btrfs ani XFS");
        return null;
    }

    /// <summary>Czy plik dzieli dane z innym (filefrag oznacza takie kawałki słowem „shared”).</summary>
    public static bool Shared(string path)
    {
        using var p = Process.Start(new ProcessStartInfo("filefrag", ["-s", "-v", path]) { RedirectStandardOutput = true, Environment = { ["LC_ALL"] = "C" } })!;
        var text = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0 && text.Contains("extent"), text);
        return text.Contains("shared");
    }
}
