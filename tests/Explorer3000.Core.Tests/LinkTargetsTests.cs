using System.Runtime.Versioning;
using System.Security.Cryptography;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Folder z dowiązaniami symbolicznymi: żadna operacja nie rusza plików, do których prowadzą. Dawny błąd usuwał przez
/// takie dowiązanie pliki spoza folderu, więc każda operacja, która coś kasuje albo przenosi, ma tu swój przypadek.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class LinkTargetsTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("e3k-cele").FullName;
    /// <summary>Inny system plików niż /tmp: tu przeniesienie to kopia i usunięcie oryginału.</summary>
    readonly string _otherDisk = Path.Combine("/dev/shm", "e3k-cele-" + Guid.NewGuid().ToString("N")[..8]);
    readonly string _targets, _before = "";

    public LinkTargetsTests()
    {
        _targets = Path.Combine(_dir, "poza");
        if (!OperatingSystem.IsLinux()) return;
        Write(Path.Combine(_targets, "ważny.txt"), "jedyny egzemplarz");
        Write(Path.Combine(_targets, "zdjęcia", "a.jpg"), "a");
        Write(Path.Combine(_targets, "zdjęcia", "2020", "b.jpg"), "b");
        File.SetUnixFileMode(Path.Combine(_targets, "zdjęcia", "a.jpg"), UnixFileMode.UserRead);
        Directory.CreateDirectory(_otherDisk);
        _before = Fingerprint();
    }

    public void Dispose()
    {
        foreach (var d in new[] { _dir, _otherDisk })
            try { Directory.Delete(d, recursive: true); } catch { }
    }

    static void Write(string file, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }

    /// <summary>Nazwy, prawa, daty i treść wszystkiego, na co wskazują dowiązania.</summary>
    string Fingerprint() => string.Join("\n", Directory.EnumerateFileSystemEntries(_targets, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
        .Select(e => $"{e}|{File.GetUnixFileMode(e)}|{File.GetLastWriteTimeUtc(e).Ticks}|{(File.Exists(e) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(e))) : "folder")}"));

    void TargetsUntouched() => Assert.Equal(_before, Fingerprint());

    /// <summary>Folder z dowiązaniem do pliku, do folderu i drugim takim głębiej.</summary>
    string Work(string? root = null)
    {
        var work = Path.Combine(root ?? _dir, "praca");
        Write(Path.Combine(work, "zwykły.txt"), "zwykły");
        Write(Path.Combine(work, "sub", "inny.txt"), "inny");
        File.CreateSymbolicLink(Path.Combine(work, "skrót-plik"), Path.Combine(_targets, "ważny.txt"));
        Directory.CreateSymbolicLink(Path.Combine(work, "skrót-folder"), Path.Combine(_targets, "zdjęcia"));
        Directory.CreateSymbolicLink(Path.Combine(work, "sub", "skrót-głębiej"), Path.Combine(_targets, "zdjęcia"));
        return work;
    }

    static TransferResult Run(string source, string target, bool move)
    {
        Directory.CreateDirectory(target);
        var result = Transfer.Execute(Transfer.Plan([source], target, move, default), null, default);
        Assert.Empty(result.Errors);
        return result;
    }

    static bool IsLink(string path) => new FileInfo(path).LinkTarget != null;

    [Fact]
    public void Deleting_for_good()
    {
        if (!OperatingSystem.IsLinux()) return;
        var work = Work();
        TreeDelete.DeleteForced(work);
        Assert.False(Directory.Exists(work));
        TargetsUntouched();

        work = Work();
        File.SetUnixFileMode(Path.Combine(work, "sub"), UnixFileMode.UserRead | UnixFileMode.UserExecute); // droga z nadawaniem praw
        TreeDelete.DeleteForced(work);
        Assert.False(Directory.Exists(work));
        TargetsUntouched();

        work = Work();
        foreach (var link in new[] { "skrót-plik", "skrót-folder" })
        {
            TreeDelete.DeleteForced(Path.Combine(work, link));
            Assert.False(IsLink(Path.Combine(work, link)));
        }
        TargetsUntouched();
    }

    [Fact]
    public void Trash()
    {
        if (!OperatingSystem.IsLinux()) return;
        FreedesktopTrash trash = new() { HomeTrash = Path.Combine(_dir, "home", "Trash"), MountRoots = () => ["/"], Uid = 1234 };
        var work = Work();
        trash.Restore(trash.MoveToTrash(work));
        Assert.True(IsLink(Path.Combine(work, "skrót-folder")));
        TargetsUntouched();
        trash.Delete(trash.MoveToTrash(work));
        TargetsUntouched();
        trash.MoveToTrash(Work());
        Assert.Empty(trash.Empty());
        Assert.True(trash.IsEmpty());
        TargetsUntouched();
    }

    [Fact]
    public void Copying_moving_and_undo()
    {
        if (!OperatingSystem.IsLinux()) return;
        var work = Work();
        foreach (var (target, move) in new[] { (Path.Combine(_dir, "cel"), false), (Path.Combine(_dir, "cel"), true), (_otherDisk, false), (_otherDisk, true) })
        {
            var done = Run(work, target, move);
            Assert.Equal(!move, Directory.Exists(work));
            Assert.True(IsLink(Path.Combine(target, "praca", "skrót-folder")));
            TargetsUntouched();
            Assert.Empty(Transfer.Undo(move, done.Completed).Errors);
            Assert.True(IsLink(Path.Combine(work, "skrót-folder")));
            Assert.False(Directory.Exists(Path.Combine(target, "praca")));
            TargetsUntouched();
        }
    }

    [Fact]
    public void Interrupted_move_to_another_disk()
    {
        if (!OperatingSystem.IsLinux()) return;
        var work = Work();
        using var stop = new CancellationTokenSource();
        int step = 0;
        var result = Transfer.Execute(Transfer.Plan([work], _otherDisk, true, default), null, stop.Token, null, () => { if (++step == 3) stop.Cancel(); });
        Assert.True(result.Cancelled);
        TargetsUntouched();
    }

    [Theory]
    [InlineData(Archives.PackFormat.Zip, false)]
    [InlineData(Archives.PackFormat.Zip, true)]
    [InlineData(Archives.PackFormat.TarGz, false)]
    [InlineData(Archives.PackFormat.TarGz, true)]
    public async Task Packing_unpacking_and_cleaning_up(Archives.PackFormat format, bool keepLinks)
    {
        if (!OperatingSystem.IsLinux()) return;
        var work = Work();
        var archive = Path.Combine(_dir, "a" + Archives.Extension(format));
        await Archives.PackAsync([work], archive, format, null, default, keepLinks);
        TargetsUntouched();
        var output = Path.Combine(_dir, "wypakowane");
        await Archives.ExtractAsync(Archives.ListItems(archive, showHidden: true).Select(i => i.FullPath).ToList(), output, null, default);
        Assert.False(Path.Exists(Path.Combine(output, "praca", "skrót-folder"))); // prowadzi poza archiwum, więc nie powstaje
        TreeDelete.DeleteForced(output);
        TargetsUntouched();
    }
}
