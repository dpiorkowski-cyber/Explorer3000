using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>Tworzenie skrótów na dysku: dowiązania na Linuksie, pliki .lnk na Windows (też pod Wine).</summary>
public sealed class ShortcutsTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("e3k-skroty-").FullName;
    static bool Windows => OperatingSystem.IsWindows();

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    string P(params string[] parts) => Path.Combine(parts.Prepend(_root).ToArray());

    string Write(string path, string text = "treść")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    static string? TargetOf(string shortcut) => OperatingSystem.IsWindows() ? ShellLink.Target(shortcut) : FsEntry.LinkTarget(shortcut);

    static string Single(ShortcutResult r)
    {
        Assert.Empty(r.Errors);
        return Assert.Single(r.Created);
    }

    [Theory]
    [InlineData("raport.pdf", false, "raport - skrót.pdf", "raport - skrót (2).pdf", "raport.pdf - skrót.lnk")]
    [InlineData("kopia.tar.gz", false, "kopia - skrót.tar.gz", "kopia - skrót (2).tar.gz", "kopia.tar.gz - skrót.lnk")]
    [InlineData(".bashrc", false, ".bashrc - skrót", ".bashrc - skrót (2)", ".bashrc - skrót.lnk")]
    [InlineData("wersja 1.5", true, "wersja 1.5 - skrót", "wersja 1.5 - skrót (2)", "wersja 1.5 - skrót.lnk")]
    public void Names_keep_the_extension_on_linux_and_end_with_lnk_on_windows(string target, bool dir, string first, string second, string lnk)
    {
        Assert.Equal(new[] { target, first, second }, Shortcuts.Names(target, dir, windows: false).Take(3));
        Assert.Equal(lnk, Shortcuts.Names(target, dir, windows: true).First());
    }

    [Fact]
    public void Names_of_a_drive_and_of_the_root_are_valid()
    {
        Assert.Equal("D - skrót.lnk", Shortcuts.Names(@"D:\", true, windows: true).First());
        Assert.Equal("Dysk", Shortcuts.Names("/", true, windows: false).First());
    }

    [Fact]
    public void Long_name_fits_the_limit()
    {
        var name = new string('ż', 120) + ".txt"; // 244 bajty w UTF-8
        var made = Shortcuts.Names(name, false, windows: false).ElementAt(1);
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(made) <= 255);
        Assert.EndsWith(" - skrót.txt", made);
    }

    [Fact]
    public void Shortcut_beside_the_file_leads_to_it()
    {
        var file = Write(P("dokumenty", "raport.txt"));

        var made = Single(Shortcuts.Create(new[] { file }, null));

        Assert.Equal(P("dokumenty", Windows ? "raport.txt - skrót.lnk" : "raport - skrót.txt"), made);
        Assert.Equal(file, TargetOf(made));
        if (!Windows) Assert.Equal("treść", File.ReadAllText(made));
        Assert.NotEqual(made, Single(Shortcuts.Create(new[] { file }, null))); // drugi raz: następna nazwa
        Assert.Equal(file, TargetOf(made));
    }

    [Fact]
    public void Shortcut_to_a_folder_in_another_folder_opens_it()
    {
        Write(P("zdjęcia", "kot.jpg"));
        Directory.CreateDirectory(P("pulpit"));

        var made = Single(Shortcuts.Create(new[] { P("zdjęcia") }, P("pulpit")));

        Assert.Equal(P("pulpit", Windows ? "zdjęcia - skrót.lnk" : "zdjęcia"), made);
        Assert.Equal(P("zdjęcia"), TargetOf(made));
        if (OperatingSystem.IsWindows()) Assert.Equal(P("zdjęcia"), ShellLink.TargetFolder(made));
        else Assert.True(File.Exists(Path.Combine(made, "kot.jpg")));
    }

    [Fact]
    public void Existing_file_is_never_replaced()
    {
        var file = Write(P("a", "plik.txt"), "oryginał");
        var names = Shortcuts.Names("plik.txt", false).Take(3).ToList();
        foreach (var n in names.Take(2)) Write(P("b", n), "cudzy " + n);

        var made = Single(Shortcuts.Create(new[] { file }, P("b")));

        Assert.Equal(P("b", names[2]), made);
        foreach (var n in names.Take(2)) Assert.Equal("cudzy " + n, File.ReadAllText(P("b", n)));
    }

    [Fact]
    public void Two_files_of_the_same_name_get_separate_shortcuts()
    {
        var files = new[] { Write(P("a", "x.txt")), Write(P("b", "x.txt")) };
        Directory.CreateDirectory(P("cel"));

        var r = Shortcuts.Create(files, P("cel"));

        Assert.Empty(r.Errors);
        Assert.Equal(files, r.Created.Select(TargetOf));
    }

    [Fact]
    public void One_missing_file_does_not_stop_the_rest()
    {
        var file = Write(P("jest.txt"));
        var r = Shortcuts.Create(new[] { P("nie ma.txt"), file }, null);
        Assert.Contains("nie ma.txt", Assert.Single(r.Errors));
        Assert.Equal(file, TargetOf(Assert.Single(r.Created)));
    }

    [Fact]
    public void Undo_removes_shortcuts_and_redo_brings_them_back()
    {
        var file = Write(P("plik.txt"));
        Write(P("folder", "w środku.txt"));
        var r = Shortcuts.Create(new[] { file, P("folder") }, null);
        Assert.Equal(2, r.Undoable.Count);

        var (done, errors) = Shortcuts.Undo(r.Undoable);

        Assert.Empty(errors);
        Assert.Equal(2, done.Count);
        Assert.All(r.Created, p => Assert.False(FsEntry.Exists(p)));
        Assert.Equal("treść", File.ReadAllText(file));
        Assert.True(File.Exists(P("folder", "w środku.txt")));

        var again = Shortcuts.Redo(done);
        Assert.Equal(r.Created, again.Created);
        Assert.Equal(new[] { file, P("folder") }, again.Created.Select(TargetOf));
        Assert.Equal(2, Shortcuts.Undo(again.Undoable).Done.Count);
    }

    [Fact]
    public void Undo_and_redo_leave_what_someone_put_in_the_place_of_a_shortcut()
    {
        var file = Write(P("plik.txt"));
        var r = Shortcuts.Create(new[] { file }, null);
        var made = Single(r);
        File.Delete(made);
        Write(made, "cudza praca");

        var (done, errors) = Shortcuts.Undo(r.Undoable);
        var redo = Shortcuts.Redo(r.Undoable);

        Assert.Empty(done);
        Assert.Single(errors);
        Assert.Empty(redo.Created);
        Assert.Single(redo.Errors);
        Assert.Equal("cudza praca", File.ReadAllText(made));
    }

    [Fact]
    public void Deleting_a_shortcut_keeps_the_original()
    {
        Write(P("jedyne", "zdjęcie.jpg"), "JEDYNA KOPIA");
        var permanent = Single(Shortcuts.Create(new[] { P("jedyne") }, null));
        TreeDelete.DeleteForced(permanent);
        Assert.False(FsEntry.Exists(permanent));

        if (OperatingSystem.IsLinux())
        {
            var trash = new FreedesktopTrash { HomeTrash = P("kosz"), MountRoots = () => new[] { "/", _root }, Uid = 1234 };
            var item = trash.MoveToTrash(Single(Shortcuts.Create(new[] { P("jedyne") }, null)));
            Assert.Equal(P("jedyne"), FsEntry.LinkTarget(item.TrashedPath));
            trash.Delete(item);
        }
        Assert.Equal("JEDYNA KOPIA", File.ReadAllText(P("jedyne", "zdjęcie.jpg")));
    }

    [Fact]
    public void Shortcut_still_works_after_it_is_moved()
    {
        if (Windows) return;
        var file = Write(P("a", "plik.txt"));
        var made = Single(Shortcuts.Create(new[] { file }, null));
        Directory.CreateDirectory(P("gdzie", "indziej"));
        PathUtil.Move(made, P("gdzie", "indziej", "s.txt"));
        Assert.Equal("treść", File.ReadAllText(P("gdzie", "indziej", "s.txt")));
    }

    [Fact]
    public void Folder_without_write_permission_gives_an_error()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        var file = Write(P("plik.txt"));
        Directory.CreateDirectory(P("zamknięty"));
        File.SetUnixFileMode(P("zamknięty"), UnixFileMode.UserRead | UnixFileMode.UserExecute);

        var r = Shortcuts.Create(new[] { file }, P("zamknięty"));

        Assert.Empty(r.Created);
        Assert.Contains("nie udało się utworzyć dowiązania", Assert.Single(r.Errors));
    }

    [Fact]
    public void WhyNot_refuses_what_a_shortcut_cannot_do()
    {
        const string sftp = "sftp://jan@nas/dane", other = "sftp://jan@serwer-nas/dane", ftp = "ftp://jan@nas/dane";
        var disk = P("plik.txt");
        using (var zip = System.IO.Compression.ZipFile.Open(P("a.zip"), System.IO.Compression.ZipArchiveMode.Create)) zip.CreateEntry("w.txt");
        var entry = Path.Combine(P("a.zip"), "w.txt");

        Assert.Null(Shortcuts.WhyNot(new[] { disk }, null));
        Assert.Null(Shortcuts.WhyNot(new[] { disk }, _root));
        Assert.Null(Shortcuts.WhyNot(new[] { P("a.zip") }, null)); // samo archiwum to zwykły plik
        Assert.Null(Shortcuts.WhyNot(new[] { sftp + "/a.txt" }, null));
        Assert.Null(Shortcuts.WhyNot(new[] { sftp + "/a.txt" }, sftp + "/b"));

        Assert.NotNull(Shortcuts.WhyNot(new[] { entry }, _root));
        Assert.NotNull(Shortcuts.WhyNot(new[] { disk }, P("a.zip")));
        Assert.NotNull(Shortcuts.WhyNot(new[] { sftp + "/a.txt" }, _root));
        Assert.NotNull(Shortcuts.WhyNot(new[] { disk }, sftp));
        Assert.NotNull(Shortcuts.WhyNot(new[] { sftp + "/a.txt", disk }, null));
        Assert.NotNull(Shortcuts.WhyNot(new[] { other + "/a.txt" }, sftp));
        Assert.NotNull(Shortcuts.WhyNot(new[] { ftp + "/a.txt" }, null));
        Assert.NotNull(Shortcuts.WhyNot(new[] { ftp + "/a.txt" }, ftp));
    }

    [Fact]
    public void Menu_gets_the_new_items_after_paste_and_rename_also_in_an_older_config()
    {
        var old = MenuConfig.CreateDefault();
        old.Entries.RemoveAll(e => e.Id is "createShortcut" or "pasteShortcut");
        old.Normalize();
        var ids = old.Entries.Select(e => e.Id).ToList();
        Assert.Equal(ids.IndexOf("paste") + 1, ids.IndexOf("pasteShortcut"));
        Assert.Equal(ids.IndexOf("rename") + 1, ids.IndexOf("createShortcut"));
    }
}
