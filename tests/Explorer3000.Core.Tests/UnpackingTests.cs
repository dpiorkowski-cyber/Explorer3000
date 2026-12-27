using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

/// <summary>Wypakowanie na dysk docelowy: jeden zapis, miejsce sprawdzone wcześniej i porządek także po awarii.</summary>
public sealed class UnpackingTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("e3k-unpack-").FullName;
    readonly long _largeTemp = Archives.LargeTemp;
    readonly string _notes = TempFiles.Notes;

    public UnpackingTests()
    {
        Archives.LargeTemp = 1000;
        TempFiles.Notes = P("notatki");
        Directory.CreateDirectory(P("cel"));
    }

    public void Dispose()
    {
        Archives.LargeTemp = _largeTemp;
        TempFiles.Notes = _notes;
        Directory.Delete(_dir, true);
    }

    string P(params string[] parts) => Path.Combine(parts.Prepend(_dir).ToArray());

    string Zip(params (string Name, string Text)[] files)
    {
        var path = P("paczka.zip");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, text) in files)
        {
            using var w = new StreamWriter(zip.CreateEntry(name).Open());
            w.Write(text);
        }
        return path;
    }

    string[] Notes => Directory.Exists(TempFiles.Notes) ? Directory.GetFiles(TempFiles.Notes) : [];

    [Fact]
    public void Large_archives_unpack_on_the_target_disk()
    {
        string[] items = [Archives.Combine(Zip(("Film/a.mkv", "x"), ("b.txt", "y")), "Film")];
        var (folder, beside) = Archives.NewTemp(items, P("cel"), 1000);
        Assert.True(beside);
        Assert.Equal(P("cel"), Path.GetDirectoryName(folder));
        Assert.StartsWith(".", Path.GetFileName(folder));
        Assert.Single(Notes);
        TempFiles.Delete(folder);
        Assert.False(Directory.Exists(folder));
        Assert.Empty(Notes);

        Assert.False(Archives.NewTemp(items, P("cel"), 999).Beside);
        Assert.False(Archives.NewTemp(items, P("nie ma"), 5000).Beside);
        Assert.Empty(Notes);
    }

    /// <summary>Na CachyOS i Fedorze /tmp to pamięć RAM, a po starszym programie innego użytkownika nie dałoby się tam pisać.</summary>
    [Fact]
    public void Working_files_stay_out_of_tmp()
    {
        if (!OperatingSystem.IsLinux()) return;
        Assert.StartsWith(TempFiles.CacheHome, Archives.TempRoot);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(Archives.TempRoot));
    }

    [Fact]
    public void Names_the_disk_refuses_go_the_usual_way()
    {
        string[] plain = [Archives.Combine(Zip(("a/Dok.txt", "1"), ("a/b.txt", "2")), "a")];
        foreach (var type in new[] { "ext4", "btrfs", "vfat", "exfat", "ntfs3", "fuse.sshfs", "NTFS", null }) Assert.True(Archives.FitsOn(type, plain));
        foreach (var name in new[] { "a/dok.TXT", "a/pytanie?.txt", "a/kropka.", "a/dwu:kropek" })
        {
            File.Delete(P("paczka.zip"));
            string[] odd = [Archives.Combine(Zip(("a/Dok.txt", "1"), (name, "2")), "a")];
            Assert.True(Archives.FitsOn("ext4", odd));
            Assert.False(Archives.FitsOn("exfat", odd), name);
            Assert.False(Archives.FitsOn(null, odd), name);
        }
    }

    static ulong Inode(string path) => FileIdentity.Of(path, follow: false)!.Value.Key.Item2;

    TransferPlan PlanOf(string temp, params string[] names)
    {
        var plan = Transfer.Plan(names.Select(n => Path.Combine(temp, n)).ToList(), P("cel"), false, default, keepLinks: true);
        plan.TemporarySource = plan.TakesSource = true;
        return plan;
    }

    [Fact]
    public async Task Unpacked_files_change_place_instead_of_being_written_twice()
    {
        var archive = Zip(("Zdjęcia/a.jpg", "aaa"), ("Zdjęcia/Lato/b.jpg", "bbbb"), ("czytaj.txt", "cc"));
        var temp = Archives.NewTemp([archive], P("cel"), 1000).Folder;
        await Archives.ExtractAsync([Archives.Combine(archive, "Zdjęcia"), Archives.Combine(archive, "czytaj.txt")], temp, null, default);
        var inode = Inode(Path.Combine(temp, "Zdjęcia", "Lato", "b.jpg"));

        var plan = PlanOf(temp, "Zdjęcia", "czytaj.txt");
        Assert.True(Transfer.IsInstant(plan));
        var size = Transfer.Measure(plan, default);
        var result = Transfer.Execute(plan, null, default, size);
        Assert.Empty(result.Errors);
        Assert.Equal((9L, 3), (result.Bytes, result.Items));
        Assert.Equal(size, new TransferSize(result.Bytes, result.Items));
        Assert.Equal(inode, Inode(P("cel", "Zdjęcia", "Lato", "b.jpg")));
        TempFiles.Delete(temp);
        Assert.Equal(["czytaj.txt", "Zdjęcia"], Directory.GetFileSystemEntries(P("cel")).Select(Path.GetFileName).Order(StringComparer.OrdinalIgnoreCase));

        // Cofnij działa, choć folderu roboczego już nie ma.
        Assert.Empty(Transfer.Undo(false, result.Completed).Errors);
        Assert.Empty(Directory.GetFileSystemEntries(P("cel")));
    }

    [Theory]
    [InlineData(ConflictChoice.Replace, "nowy", null)]
    [InlineData(ConflictChoice.Skip, "stary", null)]
    [InlineData(ConflictChoice.KeepBoth, "stary", "nowy")]
    public async Task Existing_files_are_asked_about(ConflictChoice choice, string there, string? second)
    {
        var archive = Zip(("a.txt", "nowy"));
        File.WriteAllText(P("cel", "a.txt"), "stary");
        var temp = Archives.NewTemp([archive], P("cel"), 1000).Folder;
        await Archives.ExtractAsync([Archives.Combine(archive, "a.txt")], temp, null, default);
        var plan = PlanOf(temp, "a.txt");
        Assert.True(plan.Steps[0].IsConflict);
        plan.Steps[0].Choice = choice;
        Assert.Empty(Transfer.Execute(plan, null, default).Errors);
        Assert.Equal(there, File.ReadAllText(P("cel", "a.txt")));
        Assert.Equal(second, File.Exists(P("cel", "a (2).txt")) ? File.ReadAllText(P("cel", "a (2).txt")) : null);
    }

    /// <summary>Folder z archiwum bez prawa zapisu: pliku nie da się z niego zabrać, więc powstaje kopia.</summary>
    [Fact]
    public void Read_only_folders_from_the_archive_are_copied()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        var temp = TempFiles.Beside(P("cel"), "archiwum");
        Directory.CreateDirectory(Path.Combine(temp, "płyta"));
        File.WriteAllText(Path.Combine(temp, "płyta", "a.txt"), "a");
        const UnixFileMode readOnly = UnixFileMode.UserRead | UnixFileMode.UserExecute;
        File.SetUnixFileMode(Path.Combine(temp, "płyta"), readOnly);
        var result = Transfer.Execute(PlanOf(temp, "płyta"), null, default);
        Assert.Empty(result.Errors);
        Assert.Equal("a", File.ReadAllText(P("cel", "płyta", "a.txt")));
        Assert.Equal(readOnly, File.GetUnixFileMode(P("cel", "płyta")));
        TempFiles.Delete(temp);
        Assert.False(Directory.Exists(temp));
        File.SetUnixFileMode(P("cel", "płyta"), readOnly | UnixFileMode.UserWrite);
    }

    // ---------------------------------------------------------- po awarii

    void Leave(int pid, string path)
    {
        Directory.CreateDirectory(TempFiles.Notes);
        File.WriteAllText(Path.Combine(TempFiles.Notes, Path.GetFileName(path).TrimStart('.') + ".txt"), $"{pid}\n{path}");
    }

    /// <summary>Numer procesu, którego już nie ma.</summary>
    static int Gone()
    {
        using var p = Process.Start(new ProcessStartInfo("dotnet", "--version") { RedirectStandardOutput = true })!;
        p.WaitForExit();
        return p.Id;
    }

    [Fact]
    public void Folders_left_by_a_crash_are_removed_at_the_next_start()
    {
        var left = P("cel", ".e3k-archiwum-0123abcd");
        Directory.CreateDirectory(Path.Combine(left, "Film"));
        File.WriteAllText(Path.Combine(left, "Film", "a.mkv"), "x");
        Leave(Gone(), left);
        TempFiles.CleanUp();
        Assert.False(Directory.Exists(left));
        Assert.Empty(Notes);
    }

    [Fact]
    public void A_running_unpacking_is_left_alone()
    {
        var working = TempFiles.Beside(P("cel"), "archiwum");
        TempFiles.CleanUp();
        Assert.True(Directory.Exists(working));
        Assert.Single(Notes);
    }

    /// <summary>Dysk odłączony w chwili awarii: notatka czeka, aż wróci.</summary>
    [Fact]
    public void A_missing_disk_is_cleaned_later()
    {
        Leave(Gone(), P("pendrive", ".e3k-archiwum-0123abcd"));
        TempFiles.CleanUp();
        Assert.Single(Notes);
        Directory.CreateDirectory(P("pendrive", ".e3k-archiwum-0123abcd"));
        TempFiles.CleanUp();
        Assert.Empty(Directory.GetFileSystemEntries(P("pendrive")));
        Assert.Empty(Notes);
    }

    [Fact]
    public void Only_our_own_folders_are_removed()
    {
        int gone = Gone();
        foreach (var name in new[] { "Dokumenty", ".e3k-archiwum-0123", ".e3k-archiwum-0123abcd.bak", ".e3k-inne-0123abcd" })
        {
            Directory.CreateDirectory(P("cel", name));
            Leave(gone, P("cel", name));
        }
        // Notatka o jednym folderze nie może wskazywać innego.
        Directory.CreateDirectory(P("cel", ".e3k-archiwum-aaaaaaaa"));
        File.WriteAllText(Path.Combine(TempFiles.Notes, "e3k-archiwum-bbbbbbbb.txt"), $"{gone}\n{P("cel", ".e3k-archiwum-aaaaaaaa")}");
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(P("cel", ".e3k-archiwum-cccccccc"), P("cel", "Dokumenty"));
            Leave(gone, P("cel", ".e3k-archiwum-cccccccc"));
        }
        int before = Directory.GetFileSystemEntries(P("cel")).Length;
        TempFiles.CleanUp();
        Assert.Equal(before, Directory.GetFileSystemEntries(P("cel")).Length);
    }

    // ---------------------------------------------------------- słowa

    /// <summary>Kto rozpakowuje archiwum, ma widzieć wypakowywanie, nawet gdy program coś przy tym kopiuje.</summary>
    [Fact]
    public void The_window_speaks_about_the_task()
    {
        var done = new TransferResult(3, 0, []) { Bytes = 3L << 30, Items = 40, ItemsTotal = 40 };
        Assert.Equal("Wypakowywanie", TransferWords.Noun(TransferKind.Extract));
        Assert.StartsWith("Wypakowano 3 elementy (3", TransferWords.Summary(TransferKind.Extract, done));
        Assert.StartsWith("Przywrócono", TransferWords.Summary(TransferKind.Restore, done));
        Assert.StartsWith("Przerwano: wypakowano 2 z 40 plików", TransferWords.Summary(TransferKind.Extract, new TransferResult(0, 0, []) { Cancelled = true, Items = 2, ItemsTotal = 40 }));
        Assert.StartsWith("Skopiowano 3 elementy", TransferWords.Summary(TransferWords.Of(false), done));
        Assert.StartsWith("Przeniesiono 3 elementy", TransferWords.Summary(TransferWords.Of(true), done));

        var undo = TransferUndo.Of(false, [new TransferDone("/a", "/b/a", false, false)], "Zdjęcia");
        Assert.Equal("kopiowanie do „Zdjęcia” (1 element)", undo.Describe());
        Assert.Equal("wypakowanie do „Zdjęcia” (1 element)", (undo with { Work = TransferKind.Extract }).Describe());
    }

    [Fact]
    public void Numbers_follow_the_language_of_the_window()
    {
        var english = CultureInfo.GetCultureInfo("en-US");
        var polish = CultureInfo.GetCultureInfo("pl-PL");
        Assert.Equal("622,0", 622.0.ToString("N1", L.FormatsFor(L.Polish, english)));
        Assert.Null(L.FormatsFor(L.Polish, polish));
        Assert.Null(L.FormatsFor(L.English, polish));
        Assert.Null(L.FormatsFor(L.English, english));
    }

    [Fact]
    public void Progress_shows_where_the_file_will_be_not_the_working_folder()
    {
        var seen = new List<string>();
        var target = P("cel");
        var temp = P("cel", ".e3k-archiwum-0123abcd");
        var progress = Archives.ShowTarget(new Collect(p => seen.Add(p.Target)), temp, target);
        foreach (var t in new[] { Path.Combine(temp, "filmy", "a.mkv"), temp, "" }) progress.Report(new SyncProgress(1, 2, 0, 1, "paczka.zip", t));
        Assert.Equal([P("cel", "filmy", "a.mkv"), target, ""], seen);
    }

    sealed class Collect(Action<SyncProgress> report) : IProgress<SyncProgress>
    {
        public void Report(SyncProgress value) => report(value);
    }
}
