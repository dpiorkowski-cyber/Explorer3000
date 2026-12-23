using System.Diagnostics;
using System.Globalization;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Kosz freedesktop (Trash 1.0) na folderach tymczasowych: „dom” z koszem domowym i drugi „dysk” podany jako punkt
/// montowania. Zgodność z KDE sprawdza test z <c>kioclient</c> (ta sama warstwa KIO co Dolphin), gdy jest w systemie.
/// </summary>
public sealed class FreedesktopTrashTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "e3k-trash-" + Guid.NewGuid().ToString("N")[..8]);
    string Home => Path.Combine(_dir, "home");
    string Disk => Path.Combine(_dir, "disk");
    string HomeTrash => Path.Combine(Home, ".local/share/Trash");

    public FreedesktopTrashTests()
    {
        Directory.CreateDirectory(Path.Combine(Home, "docs"));
        Directory.CreateDirectory(Path.Combine(Disk, "dane"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    FreedesktopTrash Trash(DateTime? now = null) => new()
    {
        HomeTrash = HomeTrash,
        MountRoots = () => new[] { "/", Home, Disk },
        Uid = 1234,
        Now = () => now ?? new DateTime(2026, 12, 20, 9, 5, 7),
    };

    string Make(string path, string text = "x")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void Home_FileAndInfoAsInSpec()
    {
        var file = Make(Path.Combine(Home, "docs", "zażółć plik.txt"));
        var item = Trash().MoveToTrash(file);

        Assert.False(File.Exists(file));
        Assert.Equal(Path.Combine(HomeTrash, "files", "zażółć plik.txt"), item.TrashedPath);
        var info = File.ReadAllText(Path.Combine(HomeTrash, "info", "zażółć plik.txt.trashinfo"));
        Assert.Equal($"[Trash Info]\nPath={FreedesktopTrash.Encode(file)}\nDeletionDate=2026-12-20T09:05:07\n", info);
        Assert.Contains("za%C5%BC%C3%B3%C5%82%C4%87%20plik.txt", info);
    }

    [Fact]
    public void DeletionDate_IndependentOfCulture()
    {
        var old = CultureInfo.CurrentCulture;
        try
        {
            // Kultura z innym separatorem czasu - format daty w .trashinfo ma być zawsze taki sam.
            var odd = (CultureInfo)CultureInfo.InvariantCulture.Clone();
            odd.DateTimeFormat.TimeSeparator = ".";
            odd.DateTimeFormat.DateSeparator = "/";
            CultureInfo.CurrentCulture = odd;
            var item = Trash().MoveToTrash(Make(Path.Combine(Home, "a.txt")));
            Assert.Contains("DeletionDate=2026-12-20T09:05:07\n", File.ReadAllText(item.InfoPath));
        }
        finally { CultureInfo.CurrentCulture = old; }
    }

    [Fact]
    public void SameName_GetsNumberedAndBothRestore()
    {
        var t = Trash();
        var a = t.MoveToTrash(Make(Path.Combine(Home, "docs", "r.txt"), "1"));
        var b = t.MoveToTrash(Make(Path.Combine(Home, "docs", "r.txt"), "2"));
        Assert.Equal("r.txt", Path.GetFileName(a.TrashedPath));
        Assert.Equal("r.txt.2", Path.GetFileName(b.TrashedPath));

        var list = t.List().OrderBy(i => i.TrashedPath, StringComparer.Ordinal).ToList();
        Assert.Equal(2, list.Count);
        Assert.All(list, i => Assert.Equal(Path.Combine(Home, "docs", "r.txt"), i.OriginalPath));

        Assert.Equal(Path.Combine(Home, "docs", "r.txt"), t.Restore(list[0]));
        // Drugi wraca obok, pod wolną nazwą - nic nie zostaje nadpisane.
        Assert.Equal(Path.Combine(Home, "docs", "r (2).txt"), t.Restore(list[1]));
        Assert.Equal("1", File.ReadAllText(Path.Combine(Home, "docs", "r.txt")));
        Assert.Equal("2", File.ReadAllText(Path.Combine(Home, "docs", "r (2).txt")));
        Assert.Empty(t.List());
        Assert.True(t.IsEmpty());
    }

    [Fact]
    public void OtherDisk_TrashOnThatDisk_RelativePath_RestoresAfterRemount()
    {
        var file = Make(Path.Combine(Disk, "dane", "film.mkv"));
        var item = Trash().MoveToTrash(file);

        var trash = Path.Combine(Disk, ".Trash-1234");
        Assert.Equal(Path.Combine(trash, "files", "film.mkv"), item.TrashedPath);
        Assert.Contains("Path=dane/film.mkv\n", File.ReadAllText(item.InfoPath));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(trash));
        Assert.False(Directory.Exists(HomeTrash));

        // Ten sam dysk zamontowany w innym miejscu: kosz i przywracanie idą za nim.
        var moved = Path.Combine(_dir, "pendrive");
        Directory.Move(Disk, moved);
        var t = new FreedesktopTrash { HomeTrash = HomeTrash, MountRoots = () => new[] { "/", Home, moved }, Uid = 1234 };
        var listed = Assert.Single(t.List());
        Assert.Equal(Path.Combine(moved, "dane", "film.mkv"), listed.OriginalPath);
        Assert.Equal(Path.Combine(moved, "dane", "film.mkv"), t.Restore(listed));
    }

    [Fact]
    public void OtherDisk_AdminSharedTrashWithStickyBit_IsPreferred()
    {
        var shared = Path.Combine(Disk, ".Trash");
        Directory.CreateDirectory(shared);
        File.SetUnixFileMode(shared, (UnixFileMode)0b1_111_111_111); // 1777
        var item = Trash().MoveToTrash(Make(Path.Combine(Disk, "a.txt")));
        Assert.Equal(Path.Combine(shared, "1234", "files", "a.txt"), item.TrashedPath);
        Assert.Single(Trash().List());
    }

    [Fact]
    public void OtherDisk_SharedTrashWithoutStickyBit_Ignored()
    {
        Directory.CreateDirectory(Path.Combine(Disk, ".Trash"));
        var item = Trash().MoveToTrash(Make(Path.Combine(Disk, "a.txt")));
        Assert.StartsWith(Path.Combine(Disk, ".Trash-1234") + "/", item.TrashedPath);
    }

    [Fact]
    public void SymlinkedFolder_UsesTrashOfRealDisk()
    {
        // ~/Dysk -> drugi dysk: plik leży naprawdę na drugim dysku, więc tam jest jego kosz (bez kopiowania do /home).
        var link = Path.Combine(Home, "Dysk");
        Directory.CreateSymbolicLink(link, Path.Combine(Disk, "dane"));
        var file = Make(Path.Combine(link, "duży.iso"));
        var item = Trash().MoveToTrash(file);
        Assert.StartsWith(Path.Combine(Disk, ".Trash-1234", "files") + "/", item.TrashedPath);
        Assert.Contains("Path=dane/du%C5%BCy.iso\n", File.ReadAllText(item.InfoPath));
    }

    [Fact]
    public void Symlink_ItselfGoesToTrash_TargetUntouched()
    {
        var target = Make(Path.Combine(Disk, "dane", "cel.txt"), "cel");
        var link = Path.Combine(Home, "skrót.txt");
        File.CreateSymbolicLink(link, target);
        var item = Trash().MoveToTrash(link);
        Assert.StartsWith(Path.Combine(HomeTrash, "files") + "/", item.TrashedPath);
        Assert.Equal(target, new FileInfo(item.TrashedPath).LinkTarget);
        Assert.Equal("cel", File.ReadAllText(target));

        // Dowiązanie, które nikąd nie prowadzi, też jest elementem kosza.
        File.Delete(target);
        var listed = Assert.Single(Trash().List());
        Assert.Equal(link, listed.OriginalPath);
        Trash().Restore(listed);
        Assert.Equal(target, new FileInfo(link).LinkTarget);
    }

    [Fact]
    public void Folder_ToTrashListDeleteForever_UpdatesDirectorySizes()
    {
        var folder = Path.Combine(Home, "Projekt X");
        Make(Path.Combine(folder, "sub", "a.txt"));
        var t = Trash();
        var item = t.MoveToTrash(folder);
        Assert.True(item.IsDirectory);
        // Pamięć podręczna rozmiarów folderów (zapisuje ją np. KIO) - wpis usuniętego folderu ma zniknąć.
        File.WriteAllText(Path.Combine(HomeTrash, "directorysizes"), "10 1700000000000 Projekt%20X\n20 1700000000000 Inny\n");

        var listed = Assert.Single(t.List());
        Assert.True(listed.IsDirectory);
        t.Delete(listed);
        Assert.False(Directory.Exists(item.TrashedPath));
        Assert.False(File.Exists(item.InfoPath));
        Assert.Equal("20 1700000000000 Inny\n", File.ReadAllText(Path.Combine(HomeTrash, "directorysizes")));
    }

    [Fact]
    public void Restore_RecreatesMissingParentFolders()
    {
        var file = Make(Path.Combine(Home, "a", "b", "c.txt"));
        var t = Trash();
        t.MoveToTrash(file);
        Directory.Delete(Path.Combine(Home, "a"), recursive: true);
        Assert.Equal(file, t.Restore(Assert.Single(t.List())));
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void List_SkipsBrokenEntries_EmptyRemovesEverything()
    {
        var t = Trash();
        t.MoveToTrash(Make(Path.Combine(Home, "ok.txt")));
        t.MoveToTrash(Make(Path.Combine(Disk, "na dysku.txt")));
        var files = Path.Combine(HomeTrash, "files");
        var info = Path.Combine(HomeTrash, "info");
        File.WriteAllText(Path.Combine(info, "bez pliku.trashinfo"), "[Trash Info]\nPath=/x\nDeletionDate=2026-01-01T00:00:00\n");
        File.WriteAllText(Path.Combine(files, "bez opisu"), "x");
        File.WriteAllText(Path.Combine(files, "zły"), "x");
        File.WriteAllText(Path.Combine(info, "zły.trashinfo"), "[Inna sekcja]\nPath=/x\n");
        File.WriteAllText(Path.Combine(files, "względny"), "x");
        File.WriteAllText(Path.Combine(info, "względny.trashinfo"), "[Trash Info]\nPath=docs/względny\n"); // w koszu domowym niedozwolone

        var names = t.List().Select(i => i.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
        Assert.Equal(new[] { "na dysku.txt", "ok.txt" }, names);
        Assert.Equal(new DateTime(2026, 12, 20, 9, 5, 7), t.List().Single(i => i.Name == "ok.txt").DeletedAt);

        Assert.Empty(t.Empty());
        Assert.Empty(Directory.EnumerateFileSystemEntries(files));
        Assert.Empty(Directory.EnumerateFileSystemEntries(info));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(Disk, ".Trash-1234", "files")));
        Assert.True(t.IsEmpty());
    }

    [Fact]
    public void ReadInfo_RejectsDotDotInRelativePath()
    {
        var p = Path.Combine(_dir, "x.trashinfo");
        File.WriteAllText(p, "[Trash Info]\nPath=../etc/passwd\nDeletionDate=2026-01-01T00:00:00\n");
        Assert.Null(FreedesktopTrash.ReadInfo(p, Disk));
        File.WriteAllText(p, "[Trash Info]\nPath=a/b%20c\nDeletionDate=zła\n");
        var r = FreedesktopTrash.ReadInfo(p, Disk);
        Assert.Equal(Path.Combine(Disk, "a", "b c"), r!.Value.Path);
        Assert.Null(r.Value.Deleted);
    }

    // ------------------------------------------------------------------ zgodność z KDE (Dolphin)

    static bool HasKio => File.Exists("/usr/bin/kioclient") && File.Exists("/usr/bin/dbus-run-session");

    (int Code, string Output) Kio(string args)
    {
        var psi = new ProcessStartInfo("/usr/bin/dbus-run-session") { RedirectStandardOutput = true, RedirectStandardError = true };
        psi.ArgumentList.Add("--");
        psi.ArgumentList.Add("sh");
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("kioclient " + args);
        psi.Environment["XDG_DATA_HOME"] = Path.Combine(Home, ".local/share");
        psi.Environment["HOME"] = Home;
        psi.Environment["QT_QPA_PLATFORM"] = "offscreen";
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(60_000)) { p.Kill(true); return (-1, "timeout"); }
        return (p.ExitCode, stdout.Result + stderr.Result);
    }

    [Fact]
    public void Kde_SeesAndRestoresWhatWeTrashed()
    {
        if (!HasKio) return;
        var file = Make(Path.Combine(Home, "docs", "zażółć plik.txt"), "treść");
        Trash(DateTime.Now).MoveToTrash(file);

        var (code, ls) = Kio("ls trash:/");
        Assert.True(code == 0, ls);
        Assert.Contains("zażółć plik.txt", ls);
        var (c2, mv) = Kio($"move 'trash:/0-zażółć plik.txt' 'file://{Path.Combine(Home, "docs")}/zażółć plik.txt'");
        Assert.True(c2 == 0, mv);
        Assert.Equal("treść", File.ReadAllText(file));
        Assert.True(Trash().IsEmpty());
    }

    [Fact]
    public void Kde_WeSeeAndRestoreWhatKdeTrashed()
    {
        if (!HasKio) return;
        var file = Make(Path.Combine(Home, "docs", "z Dolphina.txt"), "kde");
        var (code, output) = Kio($"move 'file://{file}' trash:/");
        Assert.True(code == 0, output);
        Assert.False(File.Exists(file));

        var t = Trash();
        var item = Assert.Single(t.List());
        Assert.Equal(file, item.OriginalPath);
        Assert.NotNull(item.DeletedAt);
        Assert.Equal(file, t.Restore(item));
        Assert.Equal("kde", File.ReadAllText(file));
    }
}
