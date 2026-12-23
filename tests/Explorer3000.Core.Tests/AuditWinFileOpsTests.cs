using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Audyt 2026-12 (część Windows, logika w Core wołana z <c>Operations.cs</c> / <c>MenuActions.cs</c> / <c>DuplicatesDialog.cs</c>).
/// Testy pilnują poprawek błędów znalezionych w tym audycie (oznaczenia W-1…W-9).
/// </summary>
public sealed class AuditWinUndoTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("e3k-audwin-undo-").FullName;
    readonly string A, B;

    public AuditWinUndoTests()
    {
        A = Directory.CreateDirectory(Path.Combine(_root, "A")).FullName;
        B = Directory.CreateDirectory(Path.Combine(_root, "B")).FullName;
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    static TransferResult Copy(string source, string target) =>
        Transfer.Execute(Transfer.Plan(new[] { source }, target, isMove: false, default), null, default);

    /// <summary>
    /// W-1: Ctrl+Z po skopiowaniu folderu kasuje kopię trwale (<c>Directory.Delete(recursive)</c>, bez Kosza) razem
    /// z plikami, które użytkownik dopisał do kopii PO kopiowaniu. Stos cofania nie ma limitu czasu.
    /// </summary>
    [Fact]
    public void Cofniecie_kopiowania_folderu_nie_kasuje_plikow_dodanych_po_kopii()
    {
        var projekt = Directory.CreateDirectory(Path.Combine(A, "Projekt")).FullName;
        File.WriteAllText(Path.Combine(projekt, "stary.txt"), "stary");
        var res = Copy(projekt, B);
        Assert.Single(res.Completed);

        // Użytkownik pracuje w kopii: nowy plik, którego nie ma nigdzie indziej.
        var nowy = Path.Combine(B, "Projekt", "caly-dzien-pracy.txt");
        File.WriteAllText(nowy, "tego nie ma w oryginale");

        Transfer.Undo(wasMove: false, res.Completed);

        Assert.True(File.Exists(nowy), "Cofnięcie kopiowania usunęło trwale plik utworzony w kopii po kopiowaniu.");
    }

    /// <summary>W-1: to samo dla pojedynczego pliku - kopia zmieniona po kopiowaniu znika bez śladu.</summary>
    [Fact]
    public void Cofniecie_kopiowania_pliku_nie_kasuje_kopii_zmienionej_po_kopii()
    {
        var src = Path.Combine(A, "raport.txt");
        File.WriteAllText(src, "wersja 1");
        var res = Copy(src, B);
        Assert.Single(res.Completed);

        var kopia = Path.Combine(B, "raport.txt");
        File.WriteAllText(kopia, "wersja 2 - poprawki tylko w kopii");
        File.SetLastWriteTimeUtc(kopia, DateTime.UtcNow.AddMinutes(5));

        Transfer.Undo(wasMove: false, res.Completed);

        Assert.True(File.Exists(kopia), "Cofnięcie kopiowania usunęło trwale kopię, którą użytkownik zmienił po kopiowaniu.");
    }
}

/// <summary>
/// W-2: Windows odkłada usunięte elementy na 60 s do ukrytego folderu <c>.e3000-kosz</c> obok (DeleteService).
/// Panel i synchronizacja go pomijają, ale pakowanie i kopiowanie folderu - nie: „usunięty” plik trafia do archiwum
/// i do kopii, a w kopii zostaje na zawsze (panel programu nigdy tego folderu nie pokazuje).
/// </summary>
public sealed class AuditWinDeleteStagingTests : IDisposable
{
    /// <summary>Ta sama nazwa co <c>DeleteService.StagingName</c> (projekt Windows) i wzorzec w <c>SyncJob</c>.</summary>
    const string Staging = ".e3000-kosz";

    readonly string _root = Directory.CreateTempSubdirectory("e3k-audwin-kosz-").FullName;
    readonly string _folder;

    public AuditWinDeleteStagingTests()
    {
        _folder = Directory.CreateDirectory(Path.Combine(_root, "Dokumenty")).FullName;
        File.WriteAllText(Path.Combine(_folder, "zostaje.txt"), "zostaje");
        // Stan po Delete na „tajne.txt” w ciągu pierwszych 60 s (DeleteService.Stage).
        var staging = Directory.CreateDirectory(Path.Combine(_folder, Staging)).FullName;
        File.WriteAllText(Path.Combine(staging, "1a2b3c4d_tajne.txt"), "usunięte przez użytkownika");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    [Fact]
    public async Task Spakuj_nie_pakuje_elementow_odlozonych_do_usuniecia()
    {
        var zip = Path.Combine(_root, "Dokumenty.zip");
        await Archives.PackAsync(new[] { _folder }, zip, Archives.PackFormat.Zip, null, default);

        var wSrodku = Archives.ListItems(Archives.Combine(zip, "Dokumenty"), showHidden: true).Select(i => i.Name).ToList();
        Assert.Contains("zostaje.txt", wSrodku);
        Assert.DoesNotContain(Staging, wSrodku);
    }

    [Fact]
    public void Kopia_folderu_nie_zabiera_elementow_odlozonych_do_usuniecia()
    {
        var cel = Directory.CreateDirectory(Path.Combine(_root, "Cel")).FullName;
        var res = Transfer.Execute(Transfer.Plan(new[] { _folder }, cel, isMove: false, default), null, default);
        Assert.Empty(res.Errors);

        Assert.True(File.Exists(Path.Combine(cel, "Dokumenty", "zostaje.txt")));
        Assert.False(Directory.Exists(Path.Combine(cel, "Dokumenty", Staging)),
            "Kopia folderu zawiera ukryty folder z plikami, które użytkownik przed chwilą usunął.");
    }
}

public sealed class AuditWinPackTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("e3k-audwin-pack-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    /// <summary>
    /// W-6: „Spakuj…” na wynikach wyszukiwania (pliki z różnych podfolderów): każdy plik trafia do archiwum pod samą
    /// nazwą, więc dwa „readme.txt” dają dwa wpisy o tej samej nazwie. Po wypakowaniu zostaje jeden - bez błędu.
    /// </summary>
    [Theory]
    [InlineData(Archives.PackFormat.Zip)]
    [InlineData(Archives.PackFormat.TarGz)]
    public async Task Spakuj_dwa_pliki_o_tej_samej_nazwie_z_roznych_folderow_nie_gubi_zadnego(Archives.PackFormat format)
    {
        var a = Directory.CreateDirectory(Path.Combine(_root, "a")).FullName;
        var b = Directory.CreateDirectory(Path.Combine(_root, "b")).FullName;
        File.WriteAllText(Path.Combine(a, "readme.txt"), "pierwszy");
        File.WriteAllText(Path.Combine(b, "readme.txt"), "drugi");
        var arch = Path.Combine(_root, "wyniki" + Archives.Extension(format));

        try
        {
            await Archives.PackAsync(new[] { Path.Combine(a, "readme.txt"), Path.Combine(b, "readme.txt") }, arch, format, null, default);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ArgumentException)
        {
            return; // jasna odmowa zamiast cichej utraty też jest poprawnym zachowaniem
        }

        var outDir = Path.Combine(_root, "out");
        var top = Archives.ListItems(arch, showHidden: true).Select(i => i.FullPath).ToList();
        await Archives.ExtractAsync(top, outDir, null, default);
        var tresci = Directory.EnumerateFiles(outDir, "*", SearchOption.AllDirectories).Select(File.ReadAllText).OrderBy(x => x).ToList();
        Assert.Equal(new[] { "drugi", "pierwszy" }, tresci);
    }
}

public sealed class AuditPackContentTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("e3k-audwin-pack2-").FullName;

    public void Dispose()
    {
        try
        {
            if (!OperatingSystem.IsWindows())
                foreach (var d in Directory.EnumerateDirectories(_root, "zamkniety", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
                    File.SetUnixFileMode(d, (UnixFileMode)0b111_000_000);
        }
        catch { }
        try { Directory.Delete(_root, true); } catch { }
    }

    string Make(string relative, string text)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    async Task<List<string>> Unpacked(string archive)
    {
        var outDir = Path.Combine(_root, "out-" + Guid.NewGuid().ToString("N")[..6]);
        await Archives.ExtractAsync(Archives.ListItems(archive, showHidden: true).Select(i => i.FullPath).ToList(), outDir, null, default);
        return Directory.EnumerateFiles(outDir, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 })
            .Select(f => Path.GetRelativePath(outDir, f).Replace('\\', '/') + "=" + File.ReadAllText(f)).OrderBy(x => x, StringComparer.Ordinal).ToList();
    }

    public static TheoryData<Archives.PackFormat> Formats()
    {
        var data = new TheoryData<Archives.PackFormat> { Archives.PackFormat.Zip, Archives.PackFormat.TarGz };
        if (SevenZip.Available) data.Add(Archives.PackFormat.SevenZip);
        return data;
    }

    /// <summary>Dwa foldery i dwa pliki o tych samych nazwach z różnych miejsc, także z już zajętą nazwą „(2)”.</summary>
    [Theory]
    [MemberData(nameof(Formats))]
    public async Task Same_names_from_different_folders_all_arrive(Archives.PackFormat format)
    {
        var n = OperatingSystem.IsWindows() ? "@[x]!" : "@[x]*"; // „*” w nazwie pliku Windows odrzuca
        var one = Path.GetDirectoryName(Make("k1/faktury/a.txt", "1"))!;
        var two = Path.GetDirectoryName(Make("k2/faktury/a.txt", "2"))!;
        var first = Make($"k1/{n}.txt", "p1");
        var second = Make($"k2/{n}.txt", "p2");
        var taken = Make($"k3/{n} (2).txt", "p3");
        var arch = Path.Combine(_root, "w" + Archives.Extension(format));

        var warnings = await Archives.PackAsync(new[] { one, two, first, second, taken }, arch, format, null, default);

        Assert.Empty(warnings);
        Assert.Equal(new[] { $"{n} (2).txt=p3", $"{n} (3).txt=p2", $"{n}.txt=p1", "faktury (2)/a.txt=2", "faktury/a.txt=1" }, await Unpacked(arch));
    }

    /// <summary>Dowiązanie w kółko, potok i odłożone do usunięcia zostają poza archiwum; nic nie wisi.</summary>
    [Theory]
    [MemberData(nameof(Formats))]
    public async Task Links_pipes_and_deleted_items_are_left_out(Archives.PackFormat format)
    {
        if (OperatingSystem.IsWindows()) return;
        var dir = Path.GetDirectoryName(Make("dir/a.txt", "a"))!;
        Make("dir/.e3000-kosz/1_usuniete.txt", "usunięte");
        Directory.CreateSymbolicLink(Path.Combine(dir, "w-gore"), _root);
        File.CreateSymbolicLink(Path.Combine(dir, "wisi"), "/nie/ma");
        using (var p = System.Diagnostics.Process.Start("mkfifo", Path.Combine(dir, "potok"))) p.WaitForExit();
        var arch = Path.Combine(_root, "w" + Archives.Extension(format));

        var task = Archives.PackAsync(new[] { dir }, arch, format, null, default);
        Assert.Same(task, await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(20))));
        var warnings = await task;

        Assert.Equal(new[] { "dir/a.txt=a" }, await Unpacked(arch));
        Assert.Contains(warnings, w => w.StartsWith("dir/potok: ", StringComparison.Ordinal));
    }

    /// <summary>Nieczytelny folder nie znika z archiwum po cichu.</summary>
    [Theory]
    [MemberData(nameof(Formats))]
    public async Task An_unreadable_folder_is_reported(Archives.PackFormat format)
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        var dir = Path.GetDirectoryName(Make("dir/a.txt", "a"))!;
        var locked = Path.GetDirectoryName(Make("dir/zamkniety/b.txt", "b"))!;
        File.SetUnixFileMode(locked, UnixFileMode.None);
        var arch = Path.Combine(_root, "w" + Archives.Extension(format));

        var warnings = await Archives.PackAsync(new[] { dir }, arch, format, null, default);

        Assert.Contains(warnings, w => w.Contains("zamkniety"));
    }
}

public sealed class AuditWinDuplicatesTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("e3k-audwin-dup-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    /// <summary>
    /// W-5: ten sam plik widziany przez dwie ścieżki (Windows: junction / dowiązanie do folderu / dysk SUBST wybrany
    /// jako drugi folder startowy; tu dowiązanie symboliczne) jest pokazywany jako para duplikatów. Zaznaczenie
    /// „kopii” i „Usuń” kasuje jedyny egzemplarz. D18 rozpoznaje tylko twarde dowiązania (liczba nazw &gt; 1).
    /// </summary>
    [Fact]
    public async Task Ten_sam_plik_przez_dwie_sciezki_to_nie_duplikat()
    {
        var dane = Directory.CreateDirectory(Path.Combine(_root, "Dane")).FullName;
        File.WriteAllBytes(Path.Combine(dane, "film.bin"), Enumerable.Range(0, 4096).Select(i => (byte)(i * 7)).ToArray());
        var skrot = Path.Combine(_root, "Skrot-do-Dane");
        Directory.CreateSymbolicLink(skrot, dane);

        var groups = await new DuplicateFinder(new[] { dane, skrot }).RunAsync();

        Assert.Empty(groups);
    }
}

public sealed class AuditDuplicateSafetyTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("e3k-audwin-dup2-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    static byte[] Content() => Enumerable.Range(0, 4096).Select(i => (byte)(i * 7)).ToArray();

    /// <summary>Gdy jest też prawdziwa kopia, plik widziany dwa razy liczy się raz, pod ścieżką bez dowiązań.</summary>
    [Fact]
    public async Task Ten_sam_plik_dwa_razy_i_kopia_to_dwie_pozycje()
    {
        var dane = Directory.CreateDirectory(Path.Combine(_root, "Dane")).FullName;
        File.WriteAllBytes(Path.Combine(dane, "film.bin"), Content());
        var kopie = Directory.CreateDirectory(Path.Combine(_root, "Kopie")).FullName;
        File.WriteAllBytes(Path.Combine(kopie, "film.bin"), Content());
        var skrot = Path.Combine(_root, "Aaa-skrot");
        Directory.CreateSymbolicLink(skrot, dane);

        var group = Assert.Single(await new DuplicateFinder(new[] { skrot, dane, kopie }).RunAsync());

        Assert.Equal(new[] { Path.Combine(dane, "film.bin"), Path.Combine(kopie, "film.bin") }, group.Files.Select(f => f.Path).OrderBy(p => p));
    }

    /// <summary>Po wyszukaniu „kopia” stała się tym samym plikiem co zostawiany: nie wolno jej usunąć.</summary>
    [Fact]
    public async Task Usuwanie_pomija_kopie_ktora_stala_sie_tym_samym_plikiem()
    {
        var a = Directory.CreateDirectory(Path.Combine(_root, "a")).FullName;
        var b = Directory.CreateDirectory(Path.Combine(_root, "b")).FullName;
        File.WriteAllBytes(Path.Combine(a, "x.bin"), Content());
        File.WriteAllBytes(Path.Combine(b, "x.bin"), Content());
        var groups = await new DuplicateFinder(new[] { a, b }).RunAsync();
        DuplicateFinder.Mark(groups, DuplicateKeep.InFolder, a);
        Directory.Delete(b, true);
        Directory.CreateSymbolicLink(b, a);

        var plan = DuplicateFinder.PlanDelete(groups);

        Assert.Empty(plan.Files);
        Assert.Equal(1, plan.GroupsKeptMissing);
    }

    /// <summary>Próbka (ostatnia obrona, gdy identyfikatory kłamią) rozpoznaje ten sam folder i nie zostawia śladu.</summary>
    [Fact]
    public void Probka_folderu_rozpoznaje_ten_sam_folder()
    {
        var a = Directory.CreateDirectory(Path.Combine(_root, "a")).FullName;
        var b = Directory.CreateDirectory(Path.Combine(_root, "b")).FullName;
        var link = Path.Combine(_root, "a-inaczej");
        Directory.CreateSymbolicLink(link, a);

        Assert.True(FsEntry.SameFolderByProbe(a, link));
        Assert.False(FsEntry.SameFolderByProbe(a, b));
        Assert.Empty(Directory.GetFiles(a));
        Assert.Empty(Directory.GetFiles(b));
    }

    [Fact]
    public async Task Elementy_odlozone_do_usuniecia_to_nie_duplikaty()
    {
        File.WriteAllBytes(Path.Combine(_root, "x.bin"), Content());
        var staging = Directory.CreateDirectory(Path.Combine(_root, ".e3000-kosz")).FullName;
        File.WriteAllBytes(Path.Combine(staging, "1_x.bin"), Content());

        Assert.Empty(await new DuplicateFinder(new[] { _root }, new DuplicateOptions { SkipHidden = false }).RunAsync());
    }
}

public sealed class AuditWinLongNameTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("e3k-audwin-long-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    /// <summary>
    /// W-9: plik o nazwie 247-255 znaków (dozwolona na NTFS i ext4 / btrfs) nie daje się skopiować ani przenieść na
    /// inny dysk: kopia idzie przez „nazwa.e3k-part” (9 znaków więcej), co przekracza limit nazwy.
    /// </summary>
    [Fact]
    public void Kopia_pliku_o_nazwie_250_znakow_dziala()
    {
        var a = Directory.CreateDirectory(Path.Combine(_root, "A")).FullName;
        var b = Directory.CreateDirectory(Path.Combine(_root, "B")).FullName;
        var name = new string('n', 246) + ".txt"; // 250 znaków, limit systemu plików to 255
        File.WriteAllText(Path.Combine(a, name), "dane");

        var res = Transfer.Execute(Transfer.Plan(new[] { Path.Combine(a, name) }, b, isMove: false, default), null, default);

        Assert.Empty(res.Errors);
        Assert.True(File.Exists(Path.Combine(b, name)));
    }
}

/// <summary>
/// W-3 / W-4: kopiowanie folderu wchodzi w dowiązania do folderów (Windows: junction, dowiązanie symboliczne) jak
/// w zwykłe podfoldery i przerywa cały folder na pierwszym podfolderze bez dostępu. Na Windows „Dokumenty” mają
/// ukryte junction „Moja muzyka / Moje obrazy / Moje wideo” z odmową listowania - kopia Dokumentów kończy się błędem
/// w połowie. Tu te same mechanizmy na Linuksie: dowiązanie symboliczne i folder bez prawa odczytu.
/// </summary>
public sealed class AuditWinFolderLinkTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("e3k-audwin-link-").FullName;
    readonly string A, B;

    public AuditWinFolderLinkTests()
    {
        A = Directory.CreateDirectory(Path.Combine(_root, "A")).FullName;
        B = Directory.CreateDirectory(Path.Combine(_root, "B")).FullName;
    }

    public void Dispose()
    {
        try
        {
            if (!OperatingSystem.IsWindows()) // na Windows takie szukanie wchodzi w dowiązanie „petla” bez końca
                foreach (var d in Directory.EnumerateDirectories(_root, "zamkniety", SearchOption.AllDirectories))
                    File.SetUnixFileMode(d, (UnixFileMode)0b111_000_000);
        }
        catch { }
        try { Directory.Delete(_root, true); } catch { }
    }

    [Fact]
    public void Kopia_folderu_z_dowiazaniem_do_folderu_nadrzednego_nie_zapetla_sie()
    {
        File.WriteAllText(Path.Combine(A, "dane.txt"), "dane");
        Directory.CreateSymbolicLink(Path.Combine(A, "petla"), A);

        var res = Transfer.Execute(Transfer.Plan(new[] { A }, B, isMove: false, default), null, default);

        // Linux kopiuje samo dowiązanie. Windows kopiuje zawartość folderów za dowiązaniami, więc to jedno pomija z uwagą.
        if (OperatingSystem.IsWindows()) Assert.Contains("w kółko", Assert.Single(res.Errors));
        else Assert.Empty(res.Errors);
        int kopie = Directory.EnumerateFiles(Path.Combine(B, "A"), "dane.txt", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }).Count();
        Assert.Equal(1, kopie);
    }

    [Fact]
    public void Kopia_folderu_z_podfolderem_bez_dostepu_kopiuje_reszte()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return; // prawa uniksowe; root czyta wszystko
        for (int i = 0; i < 10; i++) File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(A, $"przed{i:00}")).FullName, "p.txt"), "p");
        var zamkniety = Directory.CreateDirectory(Path.Combine(A, "zamkniety")).FullName;
        for (int i = 0; i < 10; i++) File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(A, $"po{i:00}")).FullName, "p.txt"), "p");
        File.SetUnixFileMode(zamkniety, UnixFileMode.None);

        var res = Transfer.Execute(Transfer.Plan(new[] { A }, B, isMove: false, default), null, default);

        // Błąd o niedostępnym podfolderze jest na miejscu, ale pozostałe 20 podfolderów ma się skopiować.
        int skopiowane = Directory.EnumerateFiles(Path.Combine(B, "A"), "p.txt", SearchOption.AllDirectories).Count();
        Assert.Equal(20, skopiowane);
        Assert.Contains(res.Errors, e => e.Contains("zamkniety"));
    }
}
