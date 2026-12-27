using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

/// <summary>Błędy znalezione przy klikaniu programu (audyt 2026-12, „klikanie.md”).</summary>
public sealed class ClickingTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("e3k-klik-").FullName;
    readonly string A, B;

    public ClickingTests()
    {
        A = Path.Combine(_root, "A");
        B = Path.Combine(_root, "B");
        Directory.CreateDirectory(Path.Combine(A, "folder"));
        Directory.CreateDirectory(B);
        File.WriteAllText(Path.Combine(A, "folder", "w.txt"), "w folderze");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); }
        catch { }
    }

    /// <summary>
    /// Wklejenie dowiązania do folderu tam, gdzie już leży takie samo: było „link (2)”, „link (3)”… przy każdym
    /// wklejeniu, także po „Pomiń wszystkie” - dowiązanie do folderu nie trafiało do okna konfliktów.
    /// </summary>
    [Theory]
    [InlineData(ConflictChoice.Skip)]
    [InlineData(ConflictChoice.Replace)]
    public void Pasting_a_folder_link_over_the_same_link_is_a_conflict_not_another_copy(ConflictChoice choice)
    {
        if (!OperatingSystem.IsLinux()) return;
        var link = Path.Combine(A, "link");
        Directory.CreateSymbolicLink(link, "folder");
        Directory.CreateDirectory(Path.Combine(B, "folder")); // dowiązanie w celu też prowadzi do folderu
        Directory.CreateSymbolicLink(Path.Combine(B, "link"), "folder");

        var plan = Transfer.Plan(new[] { link }, B, false, default);
        var step = Assert.Single(plan.Steps);
        Assert.True(step.IsConflict);

        step.Choice = choice;
        var res = Transfer.Execute(plan, null, default);

        Assert.Empty(res.Errors);
        Assert.Equal(new[] { "folder", "link" }, Directory.GetFileSystemEntries(B).Select(Path.GetFileName).Order());
        Assert.Equal("folder", new FileInfo(Path.Combine(B, "link")).LinkTarget);
        Assert.Equal("w folderze", File.ReadAllText(Path.Combine(A, "folder", "w.txt")));
    }

    /// <summary>Plik o nazwie zajętej przez dowiązanie do folderu: jak dotąd oba, dowiązanie zostaje.</summary>
    [Fact]
    public void File_over_a_folder_link_keeps_both()
    {
        if (!OperatingSystem.IsLinux()) return;
        var file = Path.Combine(A, "link");
        File.WriteAllText(file, "zwykly plik");
        Directory.CreateSymbolicLink(Path.Combine(B, "link"), Path.Combine(A, "folder"));

        var res = Transfer.Execute(Transfer.Plan(new[] { file }, B, false, default), null, default);

        Assert.Empty(res.Errors);
        Assert.Equal(Path.Combine(A, "folder"), new FileInfo(Path.Combine(B, "link")).LinkTarget);
        Assert.Equal("zwykly plik", File.ReadAllText(Path.Combine(B, "link (2)")));
    }

    /// <summary>
    /// Przerwana kopia folderu pokazywała „Skopiowano 0 elementów (2,5 GB)” (liczone były tylko skończone pozycje
    /// z zaznaczenia), a okno postępu na końcu „2 z 2” po tysiącach plików: wynik niesie też liczbę plików.
    /// </summary>
    [Fact]
    public void Cancelled_copy_reports_how_many_files_made_it()
    {
        var folder = Path.Combine(A, "folder");
        File.WriteAllText(Path.Combine(folder, "x.txt"), "drugi");
        File.WriteAllText(Path.Combine(folder, "y.txt"), "trzeci");
        using var cts = new CancellationTokenSource();
        var plan = Transfer.Plan(new[] { folder }, B, false, default);

        var res = Transfer.Execute(plan, new Stop(cts), cts.Token, Transfer.Measure(plan, default));

        Assert.True(res.Cancelled);
        Assert.Equal(0, res.Done);
        // Na btrfs i XFS drugi plik jest już gotowy, gdy przychodzi przerwanie: klon powstaje od razu.
        Assert.InRange(res.Items, 1, 2);
        Assert.Equal(Directory.GetFiles(B, "*", SearchOption.AllDirectories).Length, res.Items);
        Assert.Equal(3, res.ItemsTotal);
    }

    /// <summary>Przerywa na początku drugiego pliku (zgłoszenie przed kopią pliku jest zawsze).</summary>
    sealed class Stop(CancellationTokenSource cts) : IProgress<Explorer3000.Services.Sync.SyncProgress>
    {
        public void Report(Explorer3000.Services.Sync.SyncProgress p)
        {
            if (p.ItemsDone == 1) cts.Cancel();
        }
    }

    /// <summary>
    /// Kopiowane dowiązanie dostawało czas „teraz”: przy ponownym wklejeniu było „nowsze” od oryginału, a porównanie
    /// folderów i synchronizacja widziały różnicę.
    /// </summary>
    [Fact]
    public void Copied_links_keep_their_own_date()
    {
        if (!OperatingSystem.IsLinux()) return;
        var dir = Path.Combine(A, "folder");
        File.CreateSymbolicLink(Path.Combine(dir, "do-pliku"), "w.txt");
        File.CreateSymbolicLink(Path.Combine(dir, "wiszace"), "nie-ma");
        Directory.CreateSymbolicLink(Path.Combine(A, "do-folderu"), "folder");
        foreach (var link in new[] { Path.Combine(dir, "do-pliku"), Path.Combine(dir, "wiszace"), Path.Combine(A, "do-folderu") })
            System.Diagnostics.Process.Start("touch", new[] { "-h", "-m", "-d", "2020-01-02 03:04:05Z", link }).WaitForExit();
        var target = File.GetLastWriteTimeUtc(Path.Combine(dir, "w.txt"));

        var res = Transfer.Execute(Transfer.Plan(new[] { dir, Path.Combine(A, "do-folderu") }, B, false, default), null, default);

        Assert.Empty(res.Errors);
        var expected = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        Assert.Equal(expected, new FileInfo(Path.Combine(B, "folder", "do-pliku")).LastWriteTimeUtc);
        Assert.Equal(expected, new FileInfo(Path.Combine(B, "folder", "wiszace")).LastWriteTimeUtc);
        Assert.Equal(expected, new FileInfo(Path.Combine(B, "do-folderu")).LastWriteTimeUtc);
        Assert.Equal(target, File.GetLastWriteTimeUtc(Path.Combine(B, "folder", "w.txt"))); // cel dowiązania nietknięty
    }

    /// <summary>
    /// „Spakuj…” i wypakowanie własnej paczki: z tar.gz pliki wychodziły jako 0777 (każdy mógł je zmieniać),
    /// z zip jako 0600 (skrypt tracił prawo wykonania), a tar.gz gubił puste foldery.
    /// </summary>
    [Theory]
    [InlineData(Archives.PackFormat.Zip)]
    [InlineData(Archives.PackFormat.TarGz)]
    public async Task Packed_archive_keeps_permissions_and_empty_folders(Archives.PackFormat format)
    {
        var dir = Path.Combine(A, "paczka");
        var longName = "zażółć " + new string('d', 110) + ".txt";
        Directory.CreateDirectory(Path.Combine(dir, "pusty"));
        File.WriteAllText(Path.Combine(dir, "zwykly.txt"), "zwykly");
        File.WriteAllText(Path.Combine(dir, "skrypt.sh"), "#!/bin/sh\n");
        File.WriteAllText(Path.Combine(dir, longName), "dluga nazwa");
        File.WriteAllBytes(Path.Combine(dir, "puste.dat"), []);
        File.SetLastWriteTime(Path.Combine(dir, "puste.dat"), new DateTime(1970, 1, 2)); // przed zakresem dat zip
        var plain = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
        var exec = plain | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(Path.Combine(dir, "zwykly.txt"), plain);
            File.SetUnixFileMode(Path.Combine(dir, "skrypt.sh"), exec);
        }
        var archive = Path.Combine(B, "p" + (format == Archives.PackFormat.Zip ? ".zip" : ".tar.gz"));

        var warnings = await Archives.PackAsync(new[] { dir }, archive, format, null, default);
        var target = Path.Combine(B, "wynik");
        await Archives.ExtractAsync(new[] { Archives.Combine(archive, "paczka") }, target, null, default);

        Assert.Empty(warnings);
        var result = Path.Combine(target, "paczka");
        Assert.True(Directory.Exists(Path.Combine(result, "pusty")));
        Assert.Equal("zwykly", File.ReadAllText(Path.Combine(result, "zwykly.txt")));
        Assert.Equal("dluga nazwa", File.ReadAllText(Path.Combine(result, longName)));
        Assert.Empty(File.ReadAllBytes(Path.Combine(result, "puste.dat")));
        Assert.Equal(new[] { "pusty", "puste.dat", "skrypt.sh", longName, "zwykly.txt" }.Order(),
            Directory.GetFileSystemEntries(result).Select(Path.GetFileName).Order());
        if (OperatingSystem.IsWindows()) return;
        Assert.Equal(plain, File.GetUnixFileMode(Path.Combine(result, "zwykly.txt")));
        Assert.Equal(exec, File.GetUnixFileMode(Path.Combine(result, "skrypt.sh")));
    }

    /// <summary>Spakowanie i wypakowanie otwierało prywatne pliki i foldery: z 7z plik 600 wracał jako 644, folder 700 jako 755.</summary>
    [Theory]
    [InlineData(Archives.PackFormat.Zip)]
    [InlineData(Archives.PackFormat.TarGz)]
    [InlineData(Archives.PackFormat.SevenZip)]
    public async Task Packed_archive_keeps_private_files_and_folders(Archives.PackFormat format)
    {
        if (OperatingSystem.IsWindows() || format == Archives.PackFormat.SevenZip && !SevenZip.Available) return;
        const UnixFileMode secret = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        const UnixFileMode closed = secret | UnixFileMode.UserExecute;
        var exec = closed | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
        var dir = Path.Combine(A, "paczka");
        Directory.CreateDirectory(Path.Combine(dir, "prywatny", "pusty"));
        File.WriteAllText(Path.Combine(dir, "skrypt.sh"), "#!/bin/sh\n");
        File.WriteAllText(Path.Combine(dir, "prywatny", "klucz"), "tajne");
        File.SetUnixFileMode(Path.Combine(dir, "skrypt.sh"), exec);
        File.SetUnixFileMode(Path.Combine(dir, "prywatny", "klucz"), secret);
        File.SetUnixFileMode(Path.Combine(dir, "prywatny", "pusty"), closed);
        File.SetUnixFileMode(Path.Combine(dir, "prywatny"), closed);
        var archive = Path.Combine(B, "p" + Archives.Extension(format));

        await Archives.PackAsync(new[] { dir }, archive, format, null, default);
        var target = Path.Combine(B, "wynik");
        await Archives.ExtractAsync(new[] { Archives.Combine(archive, "paczka") }, target, null, default);

        var result = Path.Combine(target, "paczka");
        Assert.Equal(exec, File.GetUnixFileMode(Path.Combine(result, "skrypt.sh")));
        Assert.Equal(secret, File.GetUnixFileMode(Path.Combine(result, "prywatny", "klucz")));
        Assert.Equal(closed, File.GetUnixFileMode(Path.Combine(result, "prywatny")));
        Assert.Equal(closed, File.GetUnixFileMode(Path.Combine(result, "prywatny", "pusty")));
    }

    /// <summary>Raz, w trakcie czytania pliku o tej nazwie: kolejność plików w folderze zależy od systemu plików.</summary>
    sealed class While(string file, Action action) : IProgress<SyncProgress>
    {
        bool _done;
        public void Report(SyncProgress value)
        {
            if (_done || Path.GetFileName(value.Current) != file) return;
            _done = true;
            action();
        }
    }

    /// <summary>Plik dopisywany w trakcie pakowania (dziennik): wchodzi tyle, ile było na początku, reszta archiwum jest cała.</summary>
    [Fact]
    public async Task File_growing_while_packed_does_not_break_the_tar()
    {
        var log = Path.Combine(A, "folder", "a.log");
        File.WriteAllBytes(log, new byte[3_000_000]);
        var archive = Path.Combine(B, "p.tar.gz");

        await Archives.PackAsync(new[] { Path.Combine(A, "folder") }, archive, Archives.PackFormat.TarGz,
            new While("a.log", () => { using var f = new FileStream(log, FileMode.Append, FileAccess.Write, FileShare.ReadWrite); f.Write(new byte[500_000]); }), default);
        var target = Path.Combine(B, "wynik");
        await Archives.ExtractAsync(new[] { Archives.Combine(archive, "folder") }, target, null, default);

        Assert.Equal(3_000_000, new FileInfo(Path.Combine(target, "folder", "a.log")).Length);
        Assert.Equal("w folderze", File.ReadAllText(Path.Combine(target, "folder", "w.txt")));
    }

    /// <summary>Plik skrócony w trakcie: rozmiar jest już zapisany w nagłówku, więc błąd zamiast uszkodzonego archiwum.</summary>
    [Fact]
    public async Task File_shrinking_while_packed_is_an_error_and_leaves_no_archive()
    {
        if (OperatingSystem.IsWindows()) return;
        var log = Path.Combine(A, "folder", "a.log");
        File.WriteAllBytes(log, new byte[3_000_000]);
        var archive = Path.Combine(B, "p.tar.gz");

        await Assert.ThrowsAnyAsync<IOException>(() => Archives.PackAsync(new[] { Path.Combine(A, "folder") }, archive, Archives.PackFormat.TarGz,
            new While("a.log", () => { using var f = new FileStream(log, FileMode.Open, FileAccess.Write, FileShare.ReadWrite); f.SetLength(1_000_000); }), default));

        Assert.False(File.Exists(archive));
    }

    /// <summary>
    /// „Zachowaj oba” dla archiwum tar.gz dawało „kopia.tar (2).gz”: nie kończy się na „.tar.gz”, więc program
    /// nie otwierał go już jak folderu i nie proponował wypakowania.
    /// </summary>
    [Theory]
    [InlineData("kopia.tar.gz", "kopia (2).tar.gz")]
    [InlineData("Kopia.TAR.XZ", "Kopia (2).TAR.XZ")]
    [InlineData("kopia.tar.bz2", "kopia (2).tar.bz2")]
    [InlineData("kopia.tar.zst", "kopia (2).tar.zst")]
    [InlineData(".tar.gz", ".tar (2).gz")] // sama „końcówka” to nazwa ukrytego pliku
    public void Keeping_both_compressed_tars_keeps_the_archive_extension(string name, string expected)
    {
        File.WriteAllText(Path.Combine(B, name), "x");

        var free = Path.GetFileName(PathUtil.UniqueName(Path.Combine(B, name), isDirectory: false));

        Assert.Equal(expected, free);
    }
}
