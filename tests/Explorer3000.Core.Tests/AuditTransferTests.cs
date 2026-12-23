using System.Diagnostics;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Audyt 2026-12 (pliki): kopiowanie, przenoszenie, konflikty i Cofnij w <see cref="Transfer"/> / <see cref="FileCopy"/>.
/// Testy z opisem błędu pilnują poprawek; te z „W porządku” to zachowania sprawdzone jeszcze przed poprawkami.
/// Drugi system plików do przenoszenia „między dyskami”: <c>/dev/shm</c> (inne urządzenie niż <c>/tmp</c>).
/// </summary>
public sealed class AuditTransferTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("e3k-audyt-").FullName;
    readonly string _other = Path.Combine("/dev/shm", "e3k-audyt-" + Guid.NewGuid().ToString("N")[..8]);
    readonly string A, B;

    public AuditTransferTests()
    {
        A = Path.Combine(_root, "A");
        B = Path.Combine(_root, "B");
        Directory.CreateDirectory(A);
        Directory.CreateDirectory(B);
    }

    public void Dispose()
    {
        foreach (var d in new[] { _root, _other })
        {
            try
            {
                if (!Directory.Exists(d)) continue;
                foreach (var e in Directory.EnumerateFileSystemEntries(d, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
                    try { File.SetUnixFileMode(e, File.GetUnixFileMode(e) | UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); } catch { }
                Directory.Delete(d, true);
            }
            catch { }
        }
    }

    /// <summary>Folder na innym urządzeniu niż <c>/tmp</c>; null, gdy takiego nie ma (wtedy test nic nie sprawdza).</summary>
    string? OtherDevice()
    {
        if (!OperatingSystem.IsLinux() || !Directory.Exists("/dev/shm")) return null;
        Directory.CreateDirectory(_other);
        return Dev(_other) != Dev(_root) ? _other : null;
    }

    static string Dev(string path)
    {
        using var p = Process.Start(new ProcessStartInfo("stat", $"-c %d \"{path}\"") { RedirectStandardOutput = true })!;
        var s = p.StandardOutput.ReadToEnd().Trim();
        p.WaitForExit();
        return s;
    }

    static void Run(string exe, params string[] args)
    {
        var psi = new ProcessStartInfo(exe) { RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, $"{exe}: {p.StandardError.ReadToEnd()}");
    }

    static string Make(string path, string text = "x")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    static TransferResult Exec(IEnumerable<string> sources, string target, bool move, Action<TransferPlan>? choose = null)
    {
        var plan = Transfer.Plan(sources, target, move, default);
        choose?.Invoke(plan);
        return Transfer.Execute(plan, null, default);
    }

    // ------------------------------------------------------------------ utrata danych

    /// <summary>
    /// Przeniesienie pliku do folderu, który jest dowiązaniem do folderu źródłowego na innym dysku (np.
    /// <c>~/Dokumenty-dysk</c> → <c>/mnt/dysk/Dokumenty</c>) to przeniesienie „w to samo miejsce”: nic się nie dzieje.
    /// Test audytu zakładał jeden krok-konflikt; poprawne zachowanie to brak kroków (jak przy zwykłym tym samym
    /// folderze), więc okna konfliktów w ogóle nie ma i nie da się kliknąć „Zastąp”.
    /// </summary>
    [Fact]
    public void Move_onto_the_same_file_reached_through_a_folder_link_must_not_delete_it()
    {
        if (OtherDevice() is not { } other) return;
        var file = Make(Path.Combine(other, "Dokumenty", "umowa.txt"), "jedyny egzemplarz");
        var link = Path.Combine(_root, "Dokumenty-dysk");
        Directory.CreateSymbolicLink(link, Path.Combine(other, "Dokumenty"));

        var res = Exec(new[] { file }, link, move: true, plan => Assert.Empty(plan.Steps));

        Assert.Empty(res.Errors);
        Assert.Equal("jedyny egzemplarz", File.ReadAllText(file));
    }

    /// <summary>To samo przez dowiązanie wyżej w ścieżce, przy kopiowaniu: obok powstaje „(2)”, oryginał zostaje.</summary>
    [Fact]
    public void Copy_into_the_same_folder_reached_through_a_link_keeps_both()
    {
        var file = Make(Path.Combine(A, "pod", "umowa.txt"), "oryginał");
        var link = Path.Combine(_root, "A-link");
        Directory.CreateSymbolicLink(link, A);

        var res = Exec(new[] { file }, Path.Combine(link, "pod"), move: false);

        Assert.Empty(res.Errors);
        Assert.Equal("oryginał", File.ReadAllText(file));
        Assert.Equal(2, Directory.GetFiles(Path.Combine(A, "pod")).Length);
    }

    /// <summary>
    /// Przeniesienie folderu „Zdjęcia” tam, gdzie „Zdjęcia” to dowiązanie do niego samego na innym dysku:
    /// pliki nie mogą zniknąć.
    /// </summary>
    [Fact]
    public void Move_folder_onto_itself_reached_through_a_link_must_not_delete_its_files()
    {
        if (OtherDevice() is not { } other) return;
        var dir = Path.Combine(other, "dysk", "Zdjęcia");
        Make(Path.Combine(dir, "1.jpg"), "a");
        Make(Path.Combine(dir, "2.jpg"), "b");
        var link = Path.Combine(_root, "dysk-link");
        Directory.CreateSymbolicLink(link, Path.Combine(other, "dysk"));

        Exec(new[] { dir }, link, move: true, plan =>
        {
            foreach (var s in plan.Steps.Where(s => s.IsConflict)) s.Choice = ConflictChoice.Replace;
        });

        Assert.True(File.Exists(Path.Combine(dir, "1.jpg")) && File.Exists(Path.Combine(dir, "2.jpg")), "pliki folderu zniknęły po przeniesieniu „na siebie”");
    }

    /// <summary>Scalanie, w którym „folder o tej nazwie” w celu jest dowiązaniem do źródła: błąd, nic nie znika.</summary>
    [Fact]
    public void Move_folder_into_a_folder_where_its_name_is_a_link_to_itself_is_refused()
    {
        var dir = Path.Combine(A, "Zdjęcia");
        Make(Path.Combine(dir, "1.jpg"), "a");
        Directory.CreateSymbolicLink(Path.Combine(B, "Zdjęcia"), dir);

        var res = Exec(new[] { dir }, B, move: true);

        Assert.Single(res.Errors);
        Assert.Equal("a", File.ReadAllText(Path.Combine(dir, "1.jpg")));
    }

    /// <summary>Twarde dowiązanie w celu to ten sam plik: „Zastąp” niczego nie kasuje.</summary>
    [Fact]
    public void Move_onto_a_hard_link_of_itself_is_refused()
    {
        var src = Make(Path.Combine(A, "plik.txt"), "treść");
        var dst = Path.Combine(B, "plik.txt");
        Run("ln", src, dst);

        var res = Exec(new[] { src }, B, move: true, plan =>
        {
            foreach (var s in plan.Steps.Where(s => s.IsConflict)) s.Choice = ConflictChoice.Replace;
        });

        Assert.Single(res.Errors);
        Assert.Equal("treść", File.ReadAllText(src));
        Assert.Equal("treść", File.ReadAllText(dst));
    }

    /// <summary>Dowiązanie przenoszone na plik, na który wskazuje: zastąpienie zostawiłoby dowiązanie do samego siebie.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_link_never_replaces_the_file_it_points_to(bool move)
    {
        var real = Make(Path.Combine(B, "dane.txt"), "jedyny egzemplarz");
        var link = Path.Combine(A, "dane.txt");
        File.CreateSymbolicLink(link, "../B/dane.txt");

        var res = Exec(new[] { link }, B, move, plan =>
        {
            foreach (var s in plan.Steps.Where(s => s.IsConflict)) s.Choice = ConflictChoice.Replace;
        });

        Assert.Single(res.Errors);
        Assert.Null(new FileInfo(real).LinkTarget);
        Assert.Equal("jedyny egzemplarz", File.ReadAllText(real));
    }

    /// <summary>Dwa przenoszone pliki o tej samej nazwie i „Zastąp” dla istniejącego: drugi nie zjada pierwszego.</summary>
    [Fact]
    public void Replace_all_with_two_sources_of_one_name_loses_neither()
    {
        var one = Make(Path.Combine(A, "1", "x.txt"), "pierwszy");
        var two = Make(Path.Combine(A, "2", "x.txt"), "drugi");
        Make(Path.Combine(B, "x.txt"), "stary");

        var res = Exec(new[] { one, two }, B, move: true, plan =>
        {
            foreach (var s in plan.Steps.Where(s => s.IsConflict)) s.Choice = ConflictChoice.Replace;
        });

        Assert.Empty(res.Errors);
        Assert.Equal(new[] { "drugi", "pierwszy" }, Directory.GetFiles(B).Select(File.ReadAllText).OrderBy(x => x));
    }

    /// <summary>Plik, który sam jest źródłem w tej operacji, nie zostaje po drodze zastąpiony.</summary>
    [Fact]
    public void A_source_of_the_same_batch_is_never_replaced()
    {
        var other = Make(Path.Combine(A, "x.txt"), "nowy");
        var inTarget = Make(Path.Combine(B, "x.txt"), "w celu");

        var res = Exec(new[] { other, inTarget }, B, move: false, plan =>
        {
            foreach (var s in plan.Steps.Where(s => s.IsConflict)) s.Choice = ConflictChoice.Replace;
        });

        Assert.Contains("w celu", Directory.GetFiles(B).Select(File.ReadAllText));
    }

    /// <summary>
    /// Cofnij kopiowania kasuje skopiowany folder w całości (<c>Directory.Delete(recursive)</c>), trwale
    /// (bez kosza) i bez sprawdzenia, czy użytkownik czegoś do niego nie dopisał. Stos Cofnij ma 20 pozycji, więc
    /// Ctrl+Z wciśnięte godzinę później usuwa też nową pracę zapisaną w kopii.
    /// </summary>
    [Fact]
    public void Undo_copy_must_not_destroy_files_added_to_the_copied_folder_later()
    {
        Make(Path.Combine(A, "Projekt", "szablon.txt"));
        var res = Exec(new[] { Path.Combine(A, "Projekt") }, B, move: false);
        Assert.Empty(res.Errors);
        var added = Make(Path.Combine(B, "Projekt", "nowa praca.txt"), "godzina pisania");

        Transfer.Undo(false, res.Completed);

        Assert.True(File.Exists(added), "Cofnij kopiowania usunęło plik, którego nie skopiowało (dopisany później do kopii)");
    }

    /// <summary>To samo dla pojedynczego pliku: kopia zmieniona przez użytkownika znika przy Cofnij (trwale).</summary>
    [Fact]
    public void Undo_copy_must_not_destroy_a_copy_the_user_has_edited()
    {
        var src = Make(Path.Combine(A, "szablon.txt"), "szablon");
        var res = Exec(new[] { src }, B, move: false);
        var copy = Path.Combine(B, "szablon.txt");
        File.WriteAllText(copy, "wypełniony dokument");
        File.SetLastWriteTimeUtc(copy, DateTime.UtcNow.AddMinutes(5));

        Transfer.Undo(false, res.Completed);

        Assert.True(File.Exists(copy), "Cofnij kopiowania usunęło kopię zmienioną przez użytkownika (inna treść i data niż oryginał)");
    }

    [Fact]
    public void Undo_copy_reports_what_it_kept_and_redo_only_fills_the_gaps()
    {
        var dir = Path.Combine(A, "Projekt");
        Make(Path.Combine(dir, "a.txt"), "a");
        var edited = Make(Path.Combine(dir, "pod", "b.txt"), "b");
        var res = Exec(new[] { dir }, B, move: false);
        var copy = Path.Combine(B, "Projekt");
        File.WriteAllText(Path.Combine(copy, "pod", "b.txt"), "zmienione");
        Make(Path.Combine(copy, "nowy.txt"), "nowy");
        Make(Path.Combine(copy, "moje", "x.txt"), "x");

        var undo = Transfer.Undo(false, res.Completed);

        Assert.Empty(undo.Errors);
        Assert.Equal(3, undo.Kept);
        Assert.False(File.Exists(Path.Combine(copy, "a.txt")));
        Assert.Equal("zmienione", File.ReadAllText(Path.Combine(copy, "pod", "b.txt")));

        var redo = Transfer.Redo(false, undo.Completed);
        Assert.Empty(redo.Errors);
        Assert.Equal("a", File.ReadAllText(Path.Combine(copy, "a.txt")));
        Assert.Equal("zmienione", File.ReadAllText(Path.Combine(copy, "pod", "b.txt")));
        // Ponowne cofnięcie usuwa tylko to, co dołożyło ponowienie.
        var again = Transfer.Undo(false, redo.Completed);
        Assert.False(File.Exists(Path.Combine(copy, "a.txt")));
        Assert.True(File.Exists(Path.Combine(copy, "nowy.txt")));
        Assert.Equal("b", File.ReadAllText(edited));
    }

    /// <summary>Zmiana z zachowaną datą i rozmiarem (tak robi np. VeraCrypt ze swoim kontenerem) to też zmiana.</summary>
    [Fact]
    public void Undo_copy_keeps_a_copy_changed_with_the_same_size_and_date()
    {
        var src = Make(Path.Combine(A, "sejf.hc"), "0000");
        var res = Exec(new[] { src }, B, move: false);
        var copy = Path.Combine(B, "sejf.hc");
        var mtime = File.GetLastWriteTimeUtc(copy);
        Thread.Sleep(20);
        File.WriteAllText(copy, "1111");
        File.SetLastWriteTimeUtc(copy, mtime);

        var undo = Transfer.Undo(false, res.Completed);

        Assert.Equal(1, undo.Kept);
        Assert.Equal("1111", File.ReadAllText(copy));
    }

    /// <summary>Oryginał skasowany i zastąpiony dowiązaniem do kopii: kopia jest jedynym egzemplarzem.</summary>
    [Fact]
    public void Undo_copy_keeps_the_copy_when_the_original_now_points_at_it()
    {
        var dir = Path.Combine(A, "Zdjęcia");
        Make(Path.Combine(dir, "1.jpg"), "a");
        var res = Exec(new[] { dir }, B, move: false);
        Directory.Delete(dir, true);
        Directory.CreateSymbolicLink(dir, Path.Combine(B, "Zdjęcia"));

        Transfer.Undo(false, res.Completed);

        Assert.Equal("a", File.ReadAllText(Path.Combine(B, "Zdjęcia", "1.jpg")));
    }

    [Fact]
    public void Undo_copy_removes_a_read_only_folder_and_a_link()
    {
        var dir = Path.Combine(A, "tylko-odczyt");
        Make(Path.Combine(dir, "a.txt"), "a");
        File.CreateSymbolicLink(Path.Combine(dir, "l"), "a.txt");
        File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        var res = Exec(new[] { dir }, B, move: false);
        var undo = Transfer.Undo(false, res.Completed);

        Assert.Empty(undo.Errors);
        Assert.Equal(0, undo.Kept);
        Assert.False(Directory.Exists(Path.Combine(B, "tylko-odczyt")));
        Assert.True(File.Exists(Path.Combine(dir, "a.txt")));
    }

    /// <summary>Wypakowane z archiwum (źródło tymczasowe): Cofnij usuwa, choć oryginału już nie ma.</summary>
    [Fact]
    public void Undo_copy_from_a_temporary_source_still_removes_the_copy()
    {
        var src = Make(Path.Combine(A, "tmp", "a.txt"), "a");
        var plan = Transfer.Plan(new[] { src }, B, false, default);
        plan.TemporarySource = true;
        var res = Transfer.Execute(plan, null, default);
        Directory.Delete(Path.Combine(A, "tmp"), true);

        var undo = Transfer.Undo(false, res.Completed);

        Assert.Equal(1, undo.Done);
        Assert.Empty(undo.Completed); // nie ma czego ponawiać
        Assert.False(File.Exists(Path.Combine(B, "a.txt")));
    }

    // ------------------------------------------------------------------ blokada zwykłej operacji

    /// <summary>
    /// Kopia idzie przez plik „nazwa.e3k-part”: 9 znaków więcej. Plik o nazwie dłuższej niż 246 bajtów
    /// (limit systemu to 255; pobrane artykuły i zrzuty stron często go dotykają) nie daje się skopiować ani
    /// przenieść na inny dysk: „File name too long”.
    /// </summary>
    [Fact]
    public void Copy_file_with_a_250_byte_name()
    {
        var name = new string('a', 246) + ".txt"; // 250 bajtów - poprawna nazwa
        var src = Make(Path.Combine(A, name));
        var res = Exec(new[] { src }, B, move: false);
        Assert.True(res.Errors.Count == 0, string.Join("; ", res.Errors));
        Assert.True(File.Exists(Path.Combine(B, name)));
    }

    /// <summary>
    /// Folder z potokiem nazwanym (np. <c>~/.steam/steam.pipe</c>, potoki w <c>~/.config</c>):
    /// <c>FileCopy.Copy</c> otwiera go jak plik i czeka w nieskończoność na piszącego. Przerwanie nie działa, bo wątek
    /// stoi w <c>open()</c>.
    /// </summary>
    [Fact]
    public void Copy_folder_containing_a_fifo_does_not_hang()
    {
        var dir = Path.Combine(A, "steam");
        Make(Path.Combine(dir, "plik.txt"));
        var fifo = Path.Combine(dir, "steam.pipe");
        Run("mkfifo", fifo);

        var task = Task.Run(() => Exec(new[] { dir }, B, move: false));
        bool finished = task.Wait(TimeSpan.FromSeconds(4));
        if (!finished)
        {
            // Zwolnij zablokowany wątek: piszący otwiera potok i od razu go zamyka.
            Run("timeout", "5", "sh", "-c", ": > \"$1\"", "sh", fifo);
            task.Wait(TimeSpan.FromSeconds(10));
        }
        Assert.True(finished, "kopiowanie folderu z potokiem nazwanym (FIFO) zawisło na otwarciu potoku");
        Assert.True(File.Exists(Path.Combine(B, "steam", "plik.txt")));
    }

    /// <summary>
    /// Jeden plik, którego nie da się odczytać, przerywa kopiowanie RESZTY folderu (<c>CopyDirectory</c>
    /// rzuca przy pierwszym błędzie): w celu zostaje część plików, a okno pokazuje jeden błąd z nazwą folderu.
    /// </summary>
    [Fact]
    public void One_unreadable_file_does_not_stop_the_rest_of_the_folder()
    {
        var dir = Path.Combine(A, "Dokumenty");
        var first = Make(Path.Combine(dir, "00-bez-praw.txt"));
        for (int i = 1; i <= 10; i++) Make(Path.Combine(dir, $"{i:00}.txt"));
        var last = Make(Path.Combine(dir, "99-bez-praw.txt"));
        File.SetUnixFileMode(first, UnixFileMode.None);
        File.SetUnixFileMode(last, UnixFileMode.None);

        var res = Exec(new[] { dir }, B, move: false);

        int copied = Directory.Exists(Path.Combine(B, "Dokumenty")) ? Directory.GetFiles(Path.Combine(B, "Dokumenty"), "??.txt").Length : 0;
        Assert.True(copied == 10, $"skopiowano {copied} z 10 czytelnych plików; błędy: {string.Join("; ", res.Errors)}");
    }

    /// <summary>
    /// Wiszące dowiązanie w folderze (częste: <c>node_modules/.bin</c>, pliki blokad przeglądarek,
    /// <c>~/.config/…/SingletonLock</c>) przerywa kopiowanie reszty folderu tak samo jak plik bez praw.
    /// </summary>
    [Fact]
    public void A_dangling_link_does_not_stop_the_rest_of_the_folder()
    {
        var dir = Path.Combine(A, "profil");
        Directory.CreateDirectory(dir);
        File.CreateSymbolicLink(Path.Combine(dir, "00-SingletonLock"), "/nie/ma/takiego-celu");
        for (int i = 1; i <= 10; i++) Make(Path.Combine(dir, $"{i:00}.txt"));
        File.CreateSymbolicLink(Path.Combine(dir, "99-SingletonLock"), "/nie/ma/takiego-celu");

        var res = Exec(new[] { dir }, B, move: false);

        int copied = Directory.Exists(Path.Combine(B, "profil")) ? Directory.GetFiles(Path.Combine(B, "profil"), "??.txt").Length : 0;
        Assert.True(copied == 10, $"skopiowano {copied} z 10 zwykłych plików; błędy: {string.Join("; ", res.Errors)}");
    }

    /// <summary>
    /// Kopiowanie idzie ZA dowiązaniami do folderów. Dowiązanie wskazujące w górę (w prefiksie Wine / Proton
    /// każdy ma <c>dosdevices/z: → /</c>) daje kopię „w kółko” aż do 64 poziomów i błąd „Zbyt głęboka struktura folderów”,
    /// a po drodze zapełnia cel wielokrotnymi kopiami.
    /// </summary>
    [Fact]
    public void Copy_does_not_recurse_through_a_link_pointing_up()
    {
        var dir = Path.Combine(A, "prefiks");
        Make(Path.Combine(dir, "drive_c", "plik.txt"));
        Directory.CreateSymbolicLink(Path.Combine(dir, "z:"), dir); // jak dosdevices/z: -> /

        var res = Exec(new[] { dir }, B, move: false);

        // Dowiązanie zostaje dowiązaniem (jak cp -a). Test audytu sprawdzał „z:/z:/z:” przez Directory.Exists, a to
        // jest prawdą także dla poprawnie skopiowanego dowiązania (idzie za nim) - więc sprawdzamy, czym jest „z:”.
        Assert.Equal(dir, new DirectoryInfo(Path.Combine(B, "prefiks", "z:")).LinkTarget);
        Assert.True(res.Errors.Count == 0, string.Join("; ", res.Errors));
    }

    /// <summary>
    /// „Cel wewnątrz źródła” jest sprawdzany tylko po tekście ścieżki. Cel osiągnięty przez dowiązanie
    /// (np. zakładka / skrót do podfolderu) przechodzi i folder kopiuje się w samego siebie: 64 zagnieżdżone poziomy
    /// śmieci WEWNĄTRZ folderu źródłowego, potem błąd.
    /// </summary>
    [Fact]
    public void Copy_into_own_subfolder_reached_through_a_link_is_refused()
    {
        var dir = Path.Combine(A, "Praca");
        Make(Path.Combine(dir, "raport.txt"));
        Directory.CreateDirectory(Path.Combine(dir, "archiwum"));
        var link = Path.Combine(_root, "skrót-do-archiwum");
        Directory.CreateSymbolicLink(link, Path.Combine(dir, "archiwum"));

        try { Exec(new[] { dir }, link, move: false); }
        catch (InvalidOperationException) { /* poprawnie: odmowa przed zrobieniem czegokolwiek */ }

        Assert.False(Directory.Exists(Path.Combine(dir, "archiwum", "Praca", "archiwum", "Praca")), "folder skopiował się w samego siebie (cel był jego podfolderem przez dowiązanie)");
    }

    /// <summary>
    /// Dwa elementy o tej samej nazwie z różnych folderów w jednej partii (zaznaczone w wynikach
    /// wyszukiwania): plan nie widzi kolizji między nimi, drugi kończy się błędem „już istnieje” zamiast „Zachowaj oba”.
    /// </summary>
    [Fact]
    public void Two_sources_with_the_same_name_both_arrive()
    {
        var one = Make(Path.Combine(A, "2025", "notatki.txt"), "2025");
        var two = Make(Path.Combine(A, "2026", "notatki.txt"), "2026");

        var res = Exec(new[] { one, two }, B, move: false);

        Assert.True(res.Errors.Count == 0, string.Join("; ", res.Errors));
        Assert.Equal(2, Directory.GetFiles(B).Length);
    }

    /// <summary>
    /// Dwa FOLDERY o tej samej nazwie z różnych miejsc w jednej partii kopiowania: drugi jest po cichu
    /// scalany z pierwszym (plan widział wolny cel dla obu), a pierwszy wspólny plik przerywa go błędem w połowie.
    /// </summary>
    [Fact]
    public void Two_source_folders_with_the_same_name_are_not_silently_merged()
    {
        Make(Path.Combine(A, "klient1", "faktury", "styczeń.pdf"), "k1");
        Make(Path.Combine(A, "klient2", "faktury", "luty.pdf"), "k2");

        Exec(new[] { Path.Combine(A, "klient1", "faktury"), Path.Combine(A, "klient2", "faktury") }, B, move: false);

        var merged = Path.Combine(B, "faktury");
        Assert.False(File.Exists(Path.Combine(merged, "styczeń.pdf")) && File.Exists(Path.Combine(merged, "luty.pdf")),
            "faktury dwóch klientów wylądowały w jednym folderze bez pytania");
    }

    // ------------------------------------------------------------------ po cichu inaczej, niż użytkownik chciał

    /// <summary>
    /// Przeniesienie folderu na inny dysk zamienia dowiązania w pełne kopie celu (plik) albo całego
    /// drzewa (folder), po czym usuwa dowiązania ze źródła. Folder po „przeniesieniu” nie jest już tym samym folderem.
    /// </summary>
    [Fact]
    public void Move_across_devices_keeps_links_as_links()
    {
        if (OtherDevice() is not { } other) return;
        var dir = Path.Combine(other, "repo");
        Make(Path.Combine(dir, "dane", "duży.bin"), "dane");
        File.CreateSymbolicLink(Path.Combine(dir, "skrót.bin"), "dane/duży.bin");
        Directory.CreateSymbolicLink(Path.Combine(dir, "skrót-do-danych"), "dane");

        var res = Exec(new[] { dir }, B, move: true);

        Assert.True(res.Errors.Count == 0, string.Join("; ", res.Errors));
        Assert.True(new FileInfo(Path.Combine(B, "repo", "skrót.bin")).LinkTarget == "dane/duży.bin", "dowiązanie do pliku stało się zwykłym plikiem (kopią celu)");
        Assert.True(new DirectoryInfo(Path.Combine(B, "repo", "skrót-do-danych")).LinkTarget == "dane", "dowiązanie do folderu stało się pełną kopią folderu");
    }

    /// <summary>
    /// Przeniesienie folderu na inny dysk gubi uprawnienia FOLDERÓW (pliki je zachowują): prywatny folder
    /// 0700 (np. <c>.ssh</c>, <c>.gnupg</c>, klucze) po przeniesieniu jest czytelny dla wszystkich (0755).
    /// </summary>
    [Fact]
    public void Move_across_devices_keeps_folder_permissions()
    {
        if (OtherDevice() is not { } other) return;
        var dir = Path.Combine(other, "prywatne");
        Make(Path.Combine(dir, "klucz.txt"));
        var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        File.SetUnixFileMode(dir, mode);

        Exec(new[] { dir }, B, move: true);

        Assert.Equal(mode, File.GetUnixFileMode(Path.Combine(B, "prywatne")));
    }

    /// <summary>Kopia pliku od kropki w tym samym folderze: „.bashrc” → „ (2).bashrc” (spacja na początku, plik przestaje być ukryty).</summary>
    [Fact]
    public void Unique_name_for_a_dot_file_stays_a_dot_file()
    {
        var src = Make(Path.Combine(A, ".bashrc"));
        var name = Path.GetFileName(PathUtil.UniqueName(src, isDirectory: false));
        Assert.True(name.StartsWith(".bashrc", StringComparison.Ordinal), $"„{name}”");
    }

    // ------------------------------------------------------------------ silnik kopiowania (poprawki 2026-12)

    /// <summary>
    /// Usunięcie pierwszej nazwy zmienia ctime i-węzła, więc druga wyglądała na „zmienioną po skopiowaniu” i zostawała
    /// w źródle (node_modules z pnpm, migawki kopii zapasowych).
    /// </summary>
    [Fact]
    public void Move_folder_with_hard_linked_files_to_another_disk_leaves_nothing_behind()
    {
        if (OtherDevice() is not { } other) return;
        var first = Make(Path.Combine(A, "f", "a.txt"), "wspólna treść");
        Run("ln", first, Path.Combine(A, "f", "b.txt"));
        Directory.CreateDirectory(Path.Combine(A, "f", "sub"));
        Run("ln", first, Path.Combine(A, "f", "sub", "c.txt"));
        File.SetLastWriteTimeUtc(first, new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc));

        var r = Exec([Path.Combine(A, "f")], other, move: true);

        Assert.Empty(r.Errors);
        Assert.False(Directory.Exists(Path.Combine(A, "f")));
        foreach (var name in new[] { "a.txt", "b.txt", "sub/c.txt" })
            Assert.Equal("wspólna treść", File.ReadAllText(Path.Combine(other, "f", name)));
    }

    sealed class OnProgress(Action<Explorer3000.Services.Sync.SyncProgress> handler) : IProgress<Explorer3000.Services.Sync.SyncProgress>
    {
        public void Report(Explorer3000.Services.Sync.SyncProgress value) => handler(value);
    }

    /// <summary>Folder skopiowany bez jednego pliku to nie „skopiowano 0 elementów” - czego brakuje, mówi lista.</summary>
    [Fact]
    public void A_partially_copied_folder_counts_as_copied_and_lists_what_is_missing()
    {
        var dir = Path.Combine(A, "dane");
        Make(Path.Combine(dir, "dobre.txt"));
        Run("mkfifo", Path.Combine(dir, "potok"));

        var res = Exec(new[] { dir }, B, move: false);

        Assert.Equal(1, res.Done);
        Assert.Contains(res.Errors, e => e.StartsWith("dane/potok: ", StringComparison.Ordinal));
    }

    [Fact]
    public void Partial_move_across_devices_names_the_file_and_keeps_the_whole_source()
    {
        if (OtherDevice() is not { } other) return;
        var dir = Path.Combine(other, "dane");
        for (int i = 0; i < 5; i++) Make(Path.Combine(dir, "pod", $"{i}.txt"), "x");
        File.SetUnixFileMode(Path.Combine(dir, "pod", "2.txt"), UnixFileMode.None);
        Run("mkfifo", Path.Combine(dir, "potok"));

        var res = Exec(new[] { dir }, B, move: true);

        Assert.Equal(0, res.Done);
        Assert.Contains(res.Errors, e => e.StartsWith("dane/pod/2.txt: ", StringComparison.Ordinal));
        Assert.Contains(res.Errors, e => e.StartsWith("dane/potok: ", StringComparison.Ordinal));
        Assert.Equal(5, Directory.GetFiles(Path.Combine(dir, "pod")).Length);
        Assert.Equal(4, Directory.GetFiles(Path.Combine(B, "dane", "pod")).Length);
        Assert.True(Assert.Single(res.Completed).SourceKept);
    }

    [Fact]
    public void A_file_changed_during_a_move_stays_in_the_source()
    {
        if (OtherDevice() is not { } other) return;
        var dir = Path.Combine(other, "dane");
        var log = Make(Path.Combine(dir, "dziennik.log"), "linia 1\n");
        bool once = false;

        var res = Transfer.Execute(Transfer.Plan(new[] { dir }, B, true, default), new OnProgress(p =>
        {
            if (once || p.Current != log) return;
            once = true;
            File.AppendAllText(log, "linia 2\n");
        }), default);

        Assert.True(once);
        Assert.NotEmpty(res.Errors);
        Assert.Equal("linia 1\nlinia 2\n", File.ReadAllText(log));
    }

    [Fact]
    public void A_file_added_to_the_source_during_a_move_is_not_deleted()
    {
        if (OtherDevice() is not { } other) return;
        var dir = Path.Combine(other, "dane");
        var first = Make(Path.Combine(dir, "1.txt"), "1");
        var late = Path.Combine(dir, "nowy.txt");

        var res = Transfer.Execute(Transfer.Plan(new[] { dir }, B, true, default), new OnProgress(p =>
        {
            if (p.Current == first && !File.Exists(late)) File.WriteAllText(late, "dopisany w trakcie");
        }), default);

        Assert.Equal("dopisany w trakcie", File.ReadAllText(late));
        Assert.False(File.Exists(first));
        Assert.NotEmpty(res.Errors);
    }

    [Fact]
    public void A_link_to_a_folder_selected_by_the_user_is_copied_and_moved_as_a_link()
    {
        if (OtherDevice() is not { } other) return;
        var real = Path.GetDirectoryName(Make(Path.Combine(other, "prawdziwy", "p.txt")))!;
        var link = Path.Combine(other, "skrót");
        Directory.CreateSymbolicLink(link, real);

        var copy = Exec(new[] { link }, B, move: false);
        Assert.Empty(copy.Errors);
        Assert.Equal(real, new DirectoryInfo(Path.Combine(B, "skrót")).LinkTarget);

        var moved = Exec(new[] { link }, A, move: true);
        Assert.Empty(moved.Errors);
        Assert.Equal(real, new DirectoryInfo(Path.Combine(A, "skrót")).LinkTarget);
        Assert.False(FsEntry.Exists(link));
        Assert.True(File.Exists(Path.Combine(real, "p.txt")));

        // Cofnięcie przenosi dowiązanie z powrotem, ponowienie - z powrotem do A.
        var undo = Transfer.Undo(true, moved.Completed);
        Assert.Empty(undo.Errors);
        Assert.Equal(real, new DirectoryInfo(link).LinkTarget);
        var redo = Transfer.Redo(true, undo.Completed);
        Assert.Empty(redo.Errors);
        Assert.Equal(real, new DirectoryInfo(Path.Combine(A, "skrót")).LinkTarget);
        Assert.True(File.Exists(Path.Combine(real, "p.txt")));
    }

    [Fact]
    public void Undo_move_across_devices_restores_the_folder()
    {
        if (OtherDevice() is not { } other) return;
        var dir = Path.Combine(other, "repo");
        Make(Path.Combine(dir, "dane", "d.bin"), "dane");
        File.CreateSymbolicLink(Path.Combine(dir, "skrót"), "dane/d.bin");

        var res = Exec(new[] { dir }, B, move: true);
        var undo = Transfer.Undo(true, res.Completed);

        Assert.Empty(undo.Errors);
        Assert.Equal("dane", File.ReadAllText(Path.Combine(dir, "dane", "d.bin")));
        Assert.Equal("dane/d.bin", new FileInfo(Path.Combine(dir, "skrót")).LinkTarget);
        Assert.False(Directory.Exists(Path.Combine(B, "repo")));
    }

    [Fact]
    public void A_link_that_cannot_be_created_is_reported_and_the_source_stays()
    {
        if (OtherDevice() is not { } other || Environment.UserName == "root") return;
        var link = Path.Combine(other, "skrót");
        File.CreateSymbolicLink(link, "cel");
        var locked = Directory.CreateDirectory(Path.Combine(B, "zamknięty")).FullName;
        File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        var res = Exec(new[] { link }, locked, move: true);

        Assert.Single(res.Errors);
        Assert.Empty(res.Completed);
        Assert.Equal("cel", new FileInfo(link).LinkTarget);
    }

    [Fact]
    public void A_special_file_selected_directly_is_reported_without_hanging()
    {
        var fifo = Path.Combine(A, "potok");
        Run("mkfifo", fifo);

        var task = Task.Run(() => Exec(new[] { fifo }, B, move: false));

        Assert.True(task.Wait(TimeSpan.FromSeconds(4)));
        Assert.Single(task.Result.Errors);
        Assert.False(FsEntry.Exists(Path.Combine(B, "potok")));
        Assert.Throws<IOException>(() => FileCopy.Copy(fifo, Path.Combine(B, "x"), _ => { }, default));
    }

    [Theory]
    [InlineData(255, 1)]
    [InlineData(250, 2)] // litery dwubajtowe: limit liczy się w bajtach
    public void A_long_name_can_be_kept_next_to_itself(int bytes, int bytesPerChar)
    {
        var name = new string(bytesPerChar == 1 ? 'a' : 'ż', (bytes - 4) / bytesPerChar) + ".txt";
        var src = Make(Path.Combine(A, name));

        var res = Exec(new[] { src }, A, move: false);

        Assert.True(res.Errors.Count == 0, string.Join("; ", res.Errors));
        Assert.Equal(2, Directory.GetFiles(A).Length);
    }

    /// <summary>Czyjś plik „nazwa.e3k-part” nie jest nadpisywany przy kopiowaniu pliku „nazwa”.</summary>
    [Fact]
    public void Copying_does_not_overwrite_a_file_that_looks_like_the_temporary_one()
    {
        var part = Make(Path.Combine(A, "film.mkv.e3k-part"), "resztka pobierania");
        var film = Make(Path.Combine(A, "film.mkv"), "film");

        var res = Exec(new[] { part, film }, B, move: true);

        Assert.Empty(res.Errors);
        Assert.Equal("resztka pobierania", File.ReadAllText(Path.Combine(B, "film.mkv.e3k-part")));
        Assert.Equal("film", File.ReadAllText(Path.Combine(B, "film.mkv")));
    }

    /// <summary>Dowiązanie do folderu przenoszone tam, gdzie jest plik o tej nazwie: zwykły konflikt, nie wywrócony plan.</summary>
    [Fact]
    public void A_folder_link_conflicting_with_a_file_is_an_ordinary_conflict()
    {
        var folder = Path.GetDirectoryName(Make(Path.Combine(_root, "cel", "p.txt")))!;
        var link = Path.Combine(A, "skrót");
        Directory.CreateSymbolicLink(link, folder);
        var file = Make(Path.Combine(B, "skrót"), "plik");

        var res = Exec(new[] { link }, B, move: true, plan =>
        {
            var step = Assert.Single(plan.Steps);
            if (OperatingSystem.IsWindows())
            {
                Assert.True(step.AutoKeepBoth); // Windows: dowiązanie do folderu jest folderem, dostaje nową nazwę obok pliku
                return;
            }
            Assert.True(step.IsConflict);
            Assert.Equal(ConflictChoice.Skip, step.Choice); // dowiązanie nie zastępuje pliku samo z siebie
        });

        Assert.Equal(OperatingSystem.IsWindows() ? 0 : 1, res.Skipped);
        Assert.Empty(res.Errors);
        Assert.Equal("plik", File.ReadAllText(file));
    }

    /// <summary>Folder, którego zawartość widać, ale nie da się jej odczytać: błąd dla jego elementów, reszta idzie.</summary>
    [Fact]
    public void Merging_a_folder_with_an_unreachable_subfolder_copies_the_rest()
    {
        if (Environment.UserName == "root") return;
        var dir = Path.Combine(A, "dane");
        Make(Path.Combine(dir, "dobre.txt"));
        var half = Path.GetDirectoryName(Make(Path.Combine(dir, "bez-x", "p.txt")))!;
        Directory.CreateDirectory(Path.Combine(B, "dane", "bez-x"));
        File.SetUnixFileMode(half, UnixFileMode.UserRead);
        try
        {
            var res = Exec(new[] { dir }, B, move: false);

            Assert.NotEmpty(res.Errors);
            Assert.True(File.Exists(Path.Combine(B, "dane", "dobre.txt")));
        }
        finally { File.SetUnixFileMode(half, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
    }

    /// <summary>Nazwa z numerem nadana wcześniejszemu elementowi nie blokuje późniejszego, który sam się tak nazywa.</summary>
    [Fact]
    public void A_numbered_name_taken_in_the_same_batch_does_not_fail_a_later_item()
    {
        var one = Make(Path.Combine(A, "1", "x.txt"), "pierwszy");
        var two = Make(Path.Combine(A, "2", "x.txt"), "drugi");
        var three = Make(Path.Combine(A, "3", "x (2).txt"), "trzeci");

        var res = Exec(new[] { one, two, three }, B, move: true);

        Assert.True(res.Errors.Count == 0, string.Join("; ", res.Errors));
        Assert.Equal(new[] { "drugi", "pierwszy", "trzeci" }, Directory.GetFiles(B).Select(File.ReadAllText).OrderBy(x => x));
    }

    // ------------------------------------------------------------------ sprawdzone i w porządku

    /// <summary>W porządku: przeniesienie folderu między urządzeniami przenosi wszystko (także puste foldery i pliki ukryte), źródło znika.</summary>
    [Fact]
    public void Ok_move_across_devices_moves_everything()
    {
        if (OtherDevice() is not { } other) return;
        var dir = Path.Combine(other, "dane");
        Make(Path.Combine(dir, "a.txt"), "a");
        Make(Path.Combine(dir, ".ukryty"), "u");
        Make(Path.Combine(dir, "pod", "głęboko", "b.txt"), "b");
        Directory.CreateDirectory(Path.Combine(dir, "pusty"));
        var mtime = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(Path.Combine(dir, "a.txt"), mtime);
        File.SetUnixFileMode(Path.Combine(dir, "a.txt"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var res = Exec(new[] { dir }, B, move: true);

        Assert.Empty(res.Errors);
        Assert.False(Directory.Exists(dir));
        Assert.Equal("a", File.ReadAllText(Path.Combine(B, "dane", "a.txt")));
        Assert.Equal("u", File.ReadAllText(Path.Combine(B, "dane", ".ukryty")));
        Assert.Equal("b", File.ReadAllText(Path.Combine(B, "dane", "pod", "głęboko", "b.txt")));
        Assert.True(Directory.Exists(Path.Combine(B, "dane", "pusty")));
        Assert.Equal(mtime, File.GetLastWriteTimeUtc(Path.Combine(B, "dane", "a.txt")));
        Assert.True((File.GetUnixFileMode(Path.Combine(B, "dane", "a.txt")) & UnixFileMode.UserExecute) != 0);
    }

    /// <summary>
    /// W porządku: samo wiszące dowiązanie daje się przenieść (w .NET 10 <c>File.Exists</c> zwraca prawdę także dla
    /// dowiązania, które nikąd nie prowadzi, więc <c>Transfer.Plan</c> go nie pomija; przeniesienie to <c>rename</c>).
    /// </summary>
    [Fact]
    public void Ok_a_dangling_link_can_be_moved()
    {
        var link = Path.Combine(A, "skrót-do-odłączonego-dysku");
        File.CreateSymbolicLink(link, "/mnt/odlaczony/plik.txt");
        Assert.True(File.Exists(link)); // zachowanie .NET 10 na Linuksie, na którym opiera się reszta kodu

        var res = Exec(new[] { link }, B, move: true);

        Assert.True(new FileInfo(Path.Combine(B, "skrót-do-odłączonego-dysku")).LinkTarget != null,
            $"dowiązanie nie zostało przeniesione (wykonane kroki: {res.Done}, błędy: {string.Join("; ", res.Errors)})");
    }

    /// <summary>W porządku: błąd w połowie przenoszenia folderu między urządzeniami nie kasuje źródła.</summary>
    [Fact]
    public void Ok_failed_move_across_devices_keeps_the_source()
    {
        if (OtherDevice() is not { } other) return;
        var dir = Path.Combine(other, "dane");
        for (int i = 0; i < 5; i++) Make(Path.Combine(dir, $"{i}.txt"), "x");
        File.SetUnixFileMode(Path.Combine(dir, "2.txt"), UnixFileMode.None);

        var res = Exec(new[] { dir }, B, move: true);

        Assert.NotEmpty(res.Errors);
        Assert.Equal(5, Directory.GetFiles(dir).Length);
    }

    /// <summary>W porządku: usuwanie rekurencyjne .NET nie wchodzi w dowiązania do folderów (kasuje samo dowiązanie).</summary>
    [Fact]
    public void Ok_recursive_delete_does_not_follow_links()
    {
        var outside = Make(Path.Combine(_root, "poza", "ważne.txt"));
        var dir = Path.Combine(A, "do-usunięcia");
        Directory.CreateDirectory(Path.Combine(dir, "pod"));
        Directory.CreateSymbolicLink(Path.Combine(dir, "pod", "link"), Path.Combine(_root, "poza"));

        Directory.Delete(dir, recursive: true);

        Assert.True(File.Exists(outside));
    }

    /// <summary>W porządku: przerwanie w połowie pliku nie zostawia uciętego pliku ani pliku .e3k-part, a zastępowany plik zostaje nietknięty.</summary>
    [Fact]
    public void Ok_cancel_in_the_middle_of_a_file_leaves_the_old_target_intact()
    {
        var src = Path.Combine(A, "duży.bin");
        File.WriteAllBytes(src, new byte[8 << 20]);
        var dst = Make(Path.Combine(B, "duży.bin"), "stara wersja");
        using var cts = new CancellationTokenSource();

        Assert.ThrowsAny<OperationCanceledException>(() => FileCopy.CopySafe(src, dst, overwrite: true, _ => cts.Cancel(), cts.Token));

        Assert.Equal("stara wersja", File.ReadAllText(dst));
        Assert.Empty(Directory.GetFiles(B, "*" + FileCopy.PartSuffix));
    }

    /// <summary>W porządku: konflikt z domyślnym wyborem („pomiń”, gdy cel nie jest starszy) niczego nie nadpisuje i nie usuwa źródła.</summary>
    [Fact]
    public void Ok_move_conflict_skipped_by_default_loses_nothing()
    {
        var src = Make(Path.Combine(A, "plik.txt"), "źródło");
        var dst = Make(Path.Combine(B, "plik.txt"), "cel");
        File.SetLastWriteTimeUtc(src, File.GetLastWriteTimeUtc(dst));

        var res = Exec(new[] { src }, B, move: true);

        Assert.Equal(1, res.Skipped);
        Assert.Equal("źródło", File.ReadAllText(src));
        Assert.Equal("cel", File.ReadAllText(dst));
    }
}
