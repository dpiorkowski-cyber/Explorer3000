using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Explorer3000.Models;

namespace Explorer3000.Services.Sync;

/// <summary>Kosz systemu. Na Windows Kosz Windows, na Linuksie kosz freedesktop.</summary>
public interface ISyncTrash
{
    /// <summary>Przenosi elementy do kosza. Zwraca błędy (ścieżka → komunikat) dla tych, których się nie dało.</summary>
    IReadOnlyDictionary<string, string> Recycle(IReadOnlyList<string> paths);
}

public enum SyncActionKind
{
    CreateDirLeft,
    CreateDirRight,
    CopyToLeft,
    CopyToRight,
    DeleteLeft,
    DeleteRight,
    /// <summary>Nie da się rozstrzygnąć (np. plik po jednej stronie, folder po drugiej) - pomijane.</summary>
    Conflict,
}

/// <summary>Jedna zmiana. <see cref="Bytes"/>: rozmiar kopiowanego pliku albo usuwanego elementu (folder: suma).</summary>
public sealed record SyncAction(SyncActionKind Kind, string Relative, bool IsDirectory, long Bytes, bool Overwrite, string? Note = null)
{
    /// <summary>Data modyfikacji (UTC) do podglądu: źródła kopii albo usuwanego elementu. Foldery: brak.</summary>
    public DateTime? Modified { get; init; }

    public bool IsDelete => Kind is SyncActionKind.DeleteLeft or SyncActionKind.DeleteRight;
    public bool IsCopy => Kind is SyncActionKind.CopyToLeft or SyncActionKind.CopyToRight;
}

/// <summary>Dlaczego para jest wstrzymana (<see cref="SyncPairPlan.Fatal"/>).</summary>
public enum SyncBlock
{
    None,
    /// <summary>Zwykły błąd (para niepełna, źródło nie istnieje, serwer niedostępny…).</summary>
    Error,
    /// <summary>Zabezpieczenie „pusta strona” (odłączony dysk źródłowy).</summary>
    EmptySide,
    /// <summary>Zabezpieczenie „tożsamość celu” (niezamontowany dysk, inny dysk, brak folderu celu bez okna).</summary>
    TargetIdentity,
    /// <summary>Zabezpieczenie „limit usuwania” (<see cref="SyncJob.MaxDeletePercent"/>).</summary>
    DeleteThreshold,
    /// <summary>Zadanie wrażliwe, a cel to remote rclone bez szyfrowania (<see cref="SyncSensitive"/>). Nie do pominięcia.</summary>
    Sensitive,
}

/// <summary>Zabezpieczenia, które użytkownik świadomie pomija (tylko z okna, nigdy z harmonogramu).</summary>
[Flags]
public enum SyncOverride
{
    None = 0,
    EmptySide = 1,
    TargetIdentity = 2,
    DeleteThreshold = 4,
}

/// <summary>Jak planować: z okna (z podglądem) czy bez okna (harmonogram, kolejka) i które zabezpieczenia pominąć.</summary>
public sealed record SyncPlanOptions(bool Interactive = false, SyncOverride Overrides = SyncOverride.None)
{
    public static readonly SyncPlanOptions Unattended = new();
}

public sealed class SyncPairPlan
{
    public required SyncPair Pair { get; init; }
    public List<SyncAction> Actions { get; } = new();

    /// <summary>Błąd, przez który para nie będzie synchronizowana (np. folder nie istnieje).</summary>
    public string? Fatal { get; set; }

    /// <summary>Rodzaj blokady (gdy <see cref="Fatal"/> nie jest null).</summary>
    public SyncBlock Block { get; set; }

    /// <summary>Zabezpieczenie (nie zwykły błąd): w historii wynik „wstrzymano (zabezpieczenie)”.</summary>
    public bool IsSafetyBlock => Fatal != null && Block is SyncBlock.EmptySide or SyncBlock.TargetIdentity or SyncBlock.DeleteThreshold or SyncBlock.Sensitive;

    /// <summary>Blokada, którą z okna można świadomie pominąć ponowną analizą („Synchronizuj mimo to”).</summary>
    public bool Overridable => Fatal != null && Block is SyncBlock.EmptySide or SyncBlock.TargetIdentity;

    /// <summary>Zmiany wstrzymane limitem usuwania - wracają do <see cref="Actions"/> po „Usuń mimo to”.</summary>
    internal List<SyncAction> Held { get; } = new();

    /// <summary>Ile plików usunęłaby para i ile jest w celu (do limitu usuwania i komunikatu); w obustronnej po stronie, która przekracza limit.</summary>
    public int DeleteFiles { get; set; }
    public int TargetFiles { get; set; }

    /// <summary>Folder celu nie istnieje i zostanie utworzony (z okna): punkt montowania, na którym powstanie.</summary>
    public string? CreatesRootOn { get; set; }

    /// <summary>Uwaga o systemie plików celu (Linux: NTFS / FAT / exFAT) do podglądu; null = bez uwag.</summary>
    public string? FsNote { get; set; }

    /// <summary>Foldery celu, których dysk zapamiętać po udanej synchronizacji (<see cref="SyncTargets.Learn"/>).</summary>
    internal List<string> LearnRoots { get; } = new();

    /// <summary>Opcje planowania (ponowne sprawdzenie celu tuż przed zapisem).</summary>
    internal SyncPlanOptions Options { get; init; } = SyncPlanOptions.Unattended;

    /// <summary>Elementy, których nie udało się odczytać przy skanowaniu.</summary>
    public List<string> ScanErrors { get; } = new();

    /// <summary>Pominięte pliki specjalne (FIFO, gniazda, urządzenia) - pełne ścieżki. Otwarcie FIFO zawiesiłoby kopiowanie.</summary>
    public List<string> Skipped { get; } = new();
    /// <summary>Dowiązania, których rclone nie pokazuje - do raportu (pełne adresy).</summary>
    public List<string> SkippedLinks { get; } = new();

    /// <summary>
    /// Ścieżki względne, o których nic nie wiadomo (nieodczytane) albo których synchronizacja nie rusza (dowiązania,
    /// pliki specjalne) - po którejkolwiek stronie, razem z zawartością.
    /// </summary>
    internal HashSet<string> Blocked { get; } = new(PathUtil.Comparer);

    /// <summary>Z tego - tylko nieodczytane (ich wpisy w stanie obustronnej zostają na później).</summary>
    internal HashSet<string> Unread { get; } = new(PathUtil.Comparer);

    /// <summary>
    /// Co przy analizie leżało w miejscach, które plan zmienia (usuwane foldery z zawartością) - do sprawdzenia tuż
    /// przed zmianą. Brak wpisu: nic tam nie było.
    /// </summary>
    internal Dictionary<string, SyncEngine.Entry> LeftExpected { get; } = new(PathUtil.Comparer);
    internal Dictionary<string, SyncEngine.Entry> RightExpected { get; } = new(PathUtil.Comparer);
    internal bool LeftHadItems { get; set; }
    internal bool RightHadItems { get; set; }
    /// <summary>Dysk, na którym folder pary leżał przy analizie (null: serwer albo folderu jeszcze nie było).</summary>
    internal ulong? LeftDevice { get; set; }
    internal ulong? RightDevice { get; set; }

    /// <summary>
    /// Obustronna: co przy analizie było takie samo po obu stronach (bez zmian do zrobienia). Gdy przed końcem
    /// przebiegu zniknie albo zmieni się po jednej stronie, to ten wpis idzie do stanu - inaczej usunięty w czasie
    /// podglądu plik wracałby przy następnej synchronizacji.
    /// </summary>
    internal Dictionary<string, SyncEngine.Entry> InSync { get; } = new(PathUtil.Comparer);

    /// <summary>
    /// Obustronna: foldery usunięte po drugiej stronie, które zostają, bo mają w sobie coś pomijanego (wykluczone,
    /// dowiązanie, nieodczytane). Ich wpisy w stanie zostają - inaczej następny przebieg uznałby je za nowe i tworzył
    /// z powrotem tam, gdzie je usunięto.
    /// </summary>
    internal HashSet<string> Kept { get; } = new(PathUtil.Comparer);

    /// <summary>Różnica czasu o pełną godzinę nie jest zmianą (FAT/exFAT po zmianie czasu albo opcja zadania).</summary>
    public bool HourShift { get; set; }

    /// <summary>Porównanie tylko po rozmiarze: serwer FTP bez dokładnych dat (MLSD) albo bez możliwości ich ustawienia (MFMT).</summary>
    public bool SizeOnly { get; set; }

    internal SyncEngine.Cmp Compare => new(HourShift, SizeOnly);

    /// <summary>Ile plików policzono przy analizie (obie strony).</summary>
    public long ScannedFiles { get; set; }

    internal string? StateFile { get; init; }
}

public sealed class SyncPlan
{
    public required SyncJob Job { get; init; }
    public List<SyncPairPlan> Pairs { get; } = new();

    public IEnumerable<SyncAction> All => Pairs.SelectMany(p => p.Actions);
    /// <summary>Ile plików policzono przy analizie (wszystkie pary, obie strony) i ile to trwało.</summary>
    public long ScannedFiles { get; set; }
    public TimeSpan ScanTime { get; set; }
    public int Count(Func<SyncAction, bool> f) => All.Count(f);
    public int Copies => Count(a => a.IsCopy && !a.Overwrite);
    public int Overwrites => Count(a => a.IsCopy && a.Overwrite);
    public int Deletes => Count(a => a.IsDelete);
    public int CreatedDirs => Count(a => a.Kind is SyncActionKind.CreateDirLeft or SyncActionKind.CreateDirRight);
    public int Conflicts => Count(a => a.Kind == SyncActionKind.Conflict);
    public long CopyBytes => All.Where(a => a.IsCopy).Sum(a => a.Bytes);
    public bool HasChanges => All.Any(a => a.Kind != SyncActionKind.Conflict);
    public IEnumerable<string> Fatals => Pairs.Where(p => p.Fatal != null).Select(p => p.Fatal!);

    /// <summary>Jest blokada, którą można świadomie pominąć ponowną analizą („pusta strona”, „tożsamość celu”).</summary>
    public bool CanOverride => Pairs.Any(p => p.Overridable);

    /// <summary>Zabezpieczenia do pominięcia przy ponownej analizie (te, które teraz blokują, i te już pominięte).</summary>
    public SyncOverride Overrides(SyncOverride already = SyncOverride.None) => Pairs.Where(p => p.Overridable).Aggregate(already,
        (o, p) => o | (p.Block == SyncBlock.EmptySide ? SyncOverride.EmptySide : SyncOverride.TargetIdentity));

    /// <summary>Jest para wstrzymana limitem usuwania (z okna: „Usuń mimo to” bez ponownej analizy).</summary>
    public bool DeleteLimitHit => Pairs.Any(p => p.Fatal != null && p.Block == SyncBlock.DeleteThreshold);

    /// <summary>Wstrzymane zabezpieczeniem (nie zwykłym błędem) - wynik „wstrzymano (zabezpieczenie)”.</summary>
    public bool SafetyHeld => Pairs.Any(p => p.IsSafetyBlock);

    /// <summary>„Usuń mimo to”: pary wstrzymane limitem usuwania dostają z powrotem swoje zmiany.</summary>
    public void ReleaseDeleteLimit()
    {
        foreach (var p in Pairs.Where(p => p.Fatal != null && p.Block == SyncBlock.DeleteThreshold))
        {
            p.Actions.AddRange(p.Held);
            p.Held.Clear();
            p.Fatal = null;
            p.Block = SyncBlock.None;
        }
    }
}

public sealed record SyncProgress(long BytesDone, long BytesTotal, int ItemsDone, int ItemsTotal, string Current, string Target = "")
{
    /// <summary>Opis pod tytułem okna: przy kopii skąd i dokąd (dwie linie), przy innych czynnościach sama ścieżka.</summary>
    public string Describe() => Target.Length > 0 ? L.T($"Z:   {Current}\nDo: {Target}") : Current;
}

/// <summary>Postęp analizy: para <see cref="Pair"/> z <see cref="Pairs"/>, ile plików i bajtów policzono po każdej stronie.</summary>
public sealed record SyncScanProgress(int Pair, int Pairs, long LeftFiles, long LeftBytes, long RightFiles, long RightBytes, string Current)
{
    /// <summary>Pliki policzone dotąd we wszystkich parach (obie strony) - do porównania z poprzednim skanem.</summary>
    public long TotalFiles { get; init; }
}

/// <summary>Jedna wykonana operacja do dziennika (raport i log). <see cref="Error"/>: komunikat, gdy się nie udała.</summary>
public sealed record SyncLogItem(DateTime Time, string Action, string Path, long Bytes = 0, string? Error = null);

public sealed class SyncResult
{
    public DateTime Started { get; set; } = DateTime.Now;
    /// <summary>Dziennik: co po kolei zrobiono (jak „Dziennik” w FreeFileSync).</summary>
    public List<SyncLogItem> Log { get; } = new();
    public int Copied { get; set; }
    public int Overwritten { get; set; }
    public int Deleted { get; set; }
    public int CreatedDirs { get; set; }
    public int Conflicts { get; set; }
    public long Bytes { get; set; }
    public List<string> Errors { get; } = new();
    public bool Cancelled { get; set; }
    public TimeSpan Duration { get; set; }

    /// <summary>
    /// Ile par wstrzymały zabezpieczenia (pusta strona, tożsamość celu, limit usuwania). Komunikaty są też w
    /// <see cref="Errors"/>, więc <see cref="Ok"/> jest wtedy false.
    /// </summary>
    public int SafetyBlocks => SafetyMessages.Count;

    /// <summary>Komunikaty zabezpieczeń, które wstrzymały pary (do powiadomienia).</summary>
    public List<string> SafetyMessages { get; } = new();

    /// <summary>Kopia nie ruszyła, bo brakuje tego programu (okno proponuje instalację).</summary>
    public string? MissingProgram { get; set; }

    public bool Ok => Errors.Count == 0 && !Cancelled;

    /// <summary>Wynik jednym zdaniem do okna: „Gotowe: …”, „Przerwano: …”.</summary>
    public string Headline() =>
        (Cancelled ? L.T("Przerwano: ") : Ok ? L.T("Gotowe: ") : SafetyBlocks > 0 ? L.T("Wstrzymano (zabezpieczenie): ") : L.T("Zakończono z błędami: "))
        + Summary(sayCancelled: false);

    public string Summary() => Summary(sayCancelled: true);

    string Summary(bool sayCancelled)
    {
        var parts = new List<string>();
        if (Copied > 0) parts.Add(L.T($"skopiowano {Copied} {L.Pl(Copied, "plik", "pliki", "plików")}"));
        if (Overwritten > 0) parts.Add(L.T($"zaktualizowano {Overwritten} {L.Pl(Overwritten, "plik", "pliki", "plików")}"));
        if (Deleted > 0) parts.Add(L.T($"usunięto {Deleted}"));
        if (CreatedDirs > 0) parts.Add(L.T($"utworzono folderów {CreatedDirs}"));
        if (parts.Count == 0) parts.Add(L.T("bez zmian"));
        if (Bytes > 0) parts.Add(Fmt.Size(Bytes));
        if (Conflicts > 0) parts.Add(L.T($"pominięto konfliktów {Conflicts}"));
        if (SafetyBlocks > 0) parts.Add(L.T($"wstrzymano par (zabezpieczenie): {SafetyBlocks}"));
        int errors = Errors.Count - SafetyBlocks;
        if (errors > 0) parts.Add(L.T($"błędów {errors}"));
        if (Cancelled && sayCancelled) parts.Add(L.T("przerwano"));
        return string.Join(", ", parts);
    }
}

/// <summary>
/// Synchronizacja folderów, wspólna dla Windows i Linuksa. Porównanie jak w FreeFileSync „czas i rozmiar”
/// (z tolerancją 2 s na FAT/exFAT). Usuwane i nadpisywane pliki trafiają do kosza.
///
/// Obustronna pamięta stan po ostatniej synchronizacji (baza w katalogu danych programu), żeby odróżnić
/// „usunięty po jednej stronie” od „nowy po drugiej”. Zmiana wygrywa z usunięciem. Gdy plik zmienił się
/// po obu stronach, wygrywa nowszy, a starszy trafia do kosza.
///
/// Zabezpieczenia: para nie jest synchronizowana, gdy folder źródłowy nie istnieje, gdy jedna strona jest
/// nagle pusta, a poprzednio nie była (odłączony dysk), albo gdy foldery leżą jeden w drugim.
/// </summary>
public static class SyncEngine
{
    public const string TempSuffix = ".e3sync.tmp";

    /// <summary>
    /// Plik tymczasowy obok celu (ścieżka albo adres): nazwa celu z końcówką, a gdy to nie mieści się w 255 bajtach
    /// (limit nazwy), początek nazwy i jej skrót.
    /// </summary>
    internal static string TempFor(string target)
    {
        int cut = target.LastIndexOfAny(['/', Path.DirectorySeparatorChar]) + 1;
        var name = target[cut..];
        if (Encoding.UTF8.GetByteCount(name) + TempSuffix.Length <= 255) return target + TempSuffix;
        var tail = "~" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name)))[..8] + TempSuffix;
        int left = 255 - tail.Length;
        var head = new StringBuilder();
        foreach (var rune in name.EnumerateRunes())
        {
            if ((left -= rune.Utf8SequenceLength) < 0) break;
            head.Append(rune.ToString());
        }
        return target[..cut] + head + tail;
    }
    internal static readonly TimeSpan TimeTolerance = TimeSpan.FromSeconds(2);

    public static string StateDir => Path.Combine(ConfigService.Dir, "Sync");

    /// <summary>
    /// <see cref="HasExcluded"/>: folder zawiera wykluczone elementy, więc nie wolno go usunąć w całości.
    /// <see cref="OneSided"/> (tylko w stanie obustronnej): folder usunięty po jednej stronie, który po drugiej został.
    /// </summary>
    internal sealed record Entry(bool IsDir, long Size, DateTime Modified, bool HasExcluded = false, bool OneSided = false);

    // =====================================================================
    // Plan
    // =====================================================================

    /// <summary>Plan bez okna (harmonogram): brakującego folderu celu nie tworzy, zabezpieczeń nie pomija (poza „pustą stroną” na życzenie).</summary>
    /// <param name="allowEmptySide">Pomiń zabezpieczenie „pusta strona” (tylko na wyraźne życzenie z panelu, nigdy z harmonogramu).</param>
    /// <param name="progress">Postęp analizy (ile plików i bajtów policzono po każdej stronie), mniej więcej co 200 ms.</param>
    public static SyncPlan Plan(SyncJob job, CancellationToken ct = default, bool allowEmptySide = false, IProgress<SyncScanProgress>? progress = null) =>
        Plan(job, new SyncPlanOptions(false, allowEmptySide ? SyncOverride.EmptySide : SyncOverride.None), ct, progress);

    /// <param name="options">Z okna czy bez okna i które zabezpieczenia świadomie pominąć.</param>
    /// <param name="progress">Postęp analizy (ile plików i bajtów policzono po każdej stronie), mniej więcej co 200 ms.</param>
    public static SyncPlan Plan(SyncJob job, SyncPlanOptions options, CancellationToken ct = default, IProgress<SyncScanProgress>? progress = null)
    {
        var plan = new SyncPlan { Job = job };
        var filter = SyncFilter.For(job);
        var learned = SyncTargets.LoadLearned(job.Id);
        var sw = Stopwatch.StartNew();
        long before = 0;
        for (int i = 0; i < job.Pairs.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var pair = job.Pairs[i];
            int number = i + 1;
            long prev = before;
            var sideProgress = new Action<ScanCounter, ScanCounter>((l, r) =>
                progress?.Report(new SyncScanProgress(number, job.Pairs.Count, l.Files, l.Bytes, r.Files, r.Bytes, r.Current ?? l.Current ?? "")
                    { TotalFiles = prev + l.Files + r.Files }));
            var pp = PlanPair(job, pair, filter, ct, options, learned, sideProgress);
            plan.Pairs.Add(pp);
            before += pp.ScannedFiles;
        }
        plan.ScannedFiles = before;
        plan.ScanTime = sw.Elapsed;
        return plan;
    }

    /// <summary>Licznik skanu jednej strony (czytany z innego wątku do raportu postępu).</summary>
    internal sealed class ScanCounter
    {
        long _files, _bytes;
        public long Files => Interlocked.Read(ref _files);
        public long Bytes => Interlocked.Read(ref _bytes);
        public volatile string? Current;
        public void Add(long bytes)
        {
            Interlocked.Increment(ref _files);
            Interlocked.Add(ref _bytes, bytes);
        }
    }

    /// <summary>
    /// Tożsamość folderu: dysk i i-węzeł (Windows: numer seryjny woluminu i numer pliku). (0, 0) - folder jest, ale
    /// system nie podaje tożsamości. Null - nie ma go.
    /// </summary>
    internal static (ulong Dev, ulong Ino)? FolderId(string folder)
    {
        if (OperatingSystem.IsWindows())
        {
            if (!Directory.Exists(folder)) return null;
            try { return WinFileId.Get(folder, follow: true) is { } w ? (w.Volume, w.IndexHigh << 32 | w.IndexLow) : (0, 0); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (0, 0); }
        }
        if (!UnixNative.Supported) return Directory.Exists(folder) ? (0, 0) : null;
        return UnixNative.Stat(folder, follow: true, out var st) ? (st.Dev, st.Ino) : null;
    }

    /// <summary>
    /// Czy pod tą ścieżką jest teraz inny dysk niż był (pendrive pod tą samą literą, pusty punkt montowania) albo nic.
    /// Nieznana tożsamość niczego nie przesądza.
    /// </summary>
    internal static bool OtherDevice((ulong Dev, ulong Ino)? now, ulong was) => now is not { } n || n != (0, 0) && was != 0 && n.Dev != was;

    static bool Gone(string folder, (ulong Dev, ulong Ino) was)
    {
        if (FolderId(folder) is not { } now || OtherDevice(now, was.Dev)) return true;
        if (now == (0, 0) || was == (0, 0)) return false;
        // Ten sam dysk, inny numer: podmieniony pusty folder. Niepusty zostaje - część systemów FUSE zmienia numery.
        try { return now.Ino != was.Ino && !Directory.EnumerateFileSystemEntries(folder).Any(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
    }

    /// <summary>
    /// Błąd, jaki daje dysk wyrwany z gniazda, zanim system odłączy jego punkt montowania (Linux): EIO, ENXIO, ENODEV,
    /// EROFS. Pojedynczy uszkodzony sektor daje to samo EIO, więc o odłączeniu rozstrzyga dopiero <see cref="Gone"/>.
    /// </summary>
    internal static bool DiskFailure(Exception ex) =>
        !OperatingSystem.IsWindows() && ex is IOException && ex.HResult is 5 or 6 or 19 or 30;

    internal static string UnsafeName(string folder, string name) =>
        L.T($"{folder}: nazwy „{name}” nie da się zapisać na tym komputerze - pominięto");

    /// <summary>
    /// Skan obu stron. Gdy leżą na różnych dyskach (np. SSD i dysk USB), równolegle - analiza trwa tyle, co wolniejszy
    /// dysk, a nie suma obu. Na tym samym dysku po kolei (równoległe czytanie HDD tylko by go spowolniło).
    /// </summary>
    static (Dictionary<string, Entry> L, Dictionary<string, Entry> R) ScanBoth(SyncSide left, SyncSide? right, SyncFilter filter,
        SyncScanNotes leftNotes, SyncScanNotes rightNotes, CancellationToken ct, Action<ScanCounter, ScanCounter>? report)
    {
        var lc = new ScanCounter();
        var rc = new ScanCounter();
        var empty = new Dictionary<string, Entry>(PathUtil.Comparer);
        Dictionary<string, Entry> L, R;
        bool parallel = right != null && !PathUtil.Comparer.Equals(left.ScanKey, right.ScanKey);

        if (report == null && !parallel)
        {
            L = left.Scan(filter, leftNotes, ct, lc);
            R = right != null ? right.Scan(filter, rightNotes, ct, rc) : empty;
        }
        else
        {
            Task<Dictionary<string, Entry>> lt, rt;
            if (parallel)
            {
                lt = Task.Run(() => left.Scan(filter, leftNotes, ct, lc));
                rt = Task.Run(() => right!.Scan(filter, rightNotes, ct, rc));
            }
            else
            {
                lt = Task.Run(() => left.Scan(filter, leftNotes, ct, lc));
                rt = lt.ContinueWith(_ => right != null ? right.Scan(filter, rightNotes, ct, rc) : empty, ct,
                    TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
            }
            var both = Task.WhenAll(lt, rt);
            while (!((IAsyncResult)both).AsyncWaitHandle.WaitOne(200)) report?.Invoke(lc, rc);
            if (lt.IsCanceled || rt.IsCanceled) ct.ThrowIfCancellationRequested();
            L = lt.GetAwaiter().GetResult();
            R = rt.GetAwaiter().GetResult();
            report?.Invoke(lc, rc);
        }
        return (L, R);
    }

    /// <summary>Czy ścieżka albo któryś z folderów nad nią jest w zbiorze.</summary>
    static bool IsAtOrUnder(HashSet<string> set, string relative)
    {
        for (var d = relative; d.Length > 0; d = Path.GetDirectoryName(d) ?? "")
            if (set.Contains(d)) return true;
        return false;
    }

    /// <summary>Folder z nieruszaną zawartością (i każdy jego przodek) nie może zostać usunięty w całości - po żadnej stronie.</summary>
    static void ProtectAncestors(Dictionary<string, Entry> items, HashSet<string> blocked)
    {
        foreach (var path in blocked)
        {
            for (var d = Path.GetDirectoryName(path) ?? ""; d.Length > 0; d = Path.GetDirectoryName(d) ?? "")
                if (items.TryGetValue(d, out var e) && !e.HasExcluded) items[d] = e with { HasExcluded = true };
        }
    }

    /// <summary>
    /// Czego nie udało się odczytać albo czego nie synchronizujemy, o tym plan nic nie wie: żadnych zmian pod taką
    /// ścieżką po żadnej stronie. Gdy po drugiej stronie coś jest w miejscu dowiązania, dostaje konflikt z wyjaśnieniem.
    /// </summary>
    static void DropBlocked(SyncPairPlan pp, SyncScanNotes leftNotes, SyncScanNotes rightNotes,
        Dictionary<string, Entry> leftItems, Dictionary<string, Entry> rightItems)
    {
        if (pp.Blocked.Count == 0) return;
        pp.Actions.RemoveAll(a => IsAtOrUnder(pp.Blocked, a.Relative));
        var unread = new HashSet<string>(leftNotes.Unread, PathUtil.Comparer);
        unread.UnionWith(rightNotes.Unread);
        foreach (var link in leftNotes.Links.Union(rightNotes.Links, PathUtil.Comparer).Order(StringComparer.Ordinal))
        {
            if (IsAtOrUnder(unread, link)) continue;
            if ((leftItems.GetValueOrDefault(link) ?? rightItems.GetValueOrDefault(link)) is not { } other) continue;
            pp.Actions.Add(new SyncAction(SyncActionKind.Conflict, link, other.IsDir, 0, false,
                L.T("po jednej stronie dowiązanie albo plik specjalny - nie jest synchronizowane, po drugiej stronie nic się nie zmienia")));
        }
    }

    /// <summary>
    /// Pod nazwą, pod którą coś miałoby powstać, leży po tamtej stronie coś pomijanego przez filtry, a innego rodzaju
    /// (wykluczony folder w miejscu pliku, pominięty plik albo dowiązanie w miejscu folderu): nie da się tego zrobić,
    /// więc konflikt zamiast błędu w każdym przebiegu.
    /// </summary>
    static void DropHiddenClashes(SyncPairPlan pp, SyncScanNotes leftNotes, SyncScanNotes rightNotes)
    {
        SyncScanNotes? Target(SyncAction a) => a.Kind switch
        {
            SyncActionKind.CopyToRight or SyncActionKind.CreateDirRight => rightNotes,
            SyncActionKind.CopyToLeft or SyncActionKind.CreateDirLeft => leftNotes,
            _ => null,
        };
        // Folder, który po tamtej stronie już jest (tylko filtr go nie widzi), nie jest „tworzony” w każdym przebiegu.
        pp.Actions.RemoveAll(a => !a.IsCopy && Target(a) is { } t && t.HiddenDirs.Contains(a.Relative));
        var found = pp.Actions.Where(a => Target(a) is { } t &&
            (t.HiddenFiles.Contains(a.Relative) || a.IsCopy && t.HiddenDirs.Contains(a.Relative))).ToList();
        if (found.Count == 0) return;
        var clashes = found.Select(a => a.Relative).ToHashSet(PathUtil.Comparer);
        pp.Actions.RemoveAll(a => IsAtOrUnder(clashes, a.Relative));
        foreach (var a in found.Where(a => !IsAtOrUnder(clashes, Path.GetDirectoryName(a.Relative) ?? "")))
            pp.Actions.Add(new SyncAction(SyncActionKind.Conflict, a.Relative, a.IsDirectory, 0, false,
                L.T("po drugiej stronie pod tą nazwą jest coś pomijanego przez filtry zadania (folder zamiast pliku albo odwrotnie) - nie jest kopiowane")));
    }

    /// <summary>Zdalne rclone do sprawdzenia zadania wrażliwego; bez rclone - pusta lista (remote nieznany = wstrzymanie).</summary>
    internal static Func<IReadOnlyList<RcloneRemote>> SensitiveRemotes = () =>
    {
        try { return RcloneCli.Remotes(); }
        catch { return []; }
    };

    /// <summary>Komunikat błędu połączenia z serwerem (bez powtórzeń „Połączenie nie powiodło się: …”).</summary>
    static string Reason(Exception ex) => (ex is AggregateException { InnerException: { } inner } ? inner : ex).Message;

    static SyncPairPlan PlanPair(SyncJob job, SyncPair pair, SyncFilter filter, CancellationToken ct, SyncPlanOptions options,
        Dictionary<string, VolumeInfo> learned, Action<ScanCounter, ScanCounter>? report)
    {
        var pp = new SyncPairPlan { Pair = pair, StateFile = job.Mode == SyncMode.TwoWay ? StateFileFor(job, pair) : null, Options = options };
        bool allowEmptySide = options.Overrides.HasFlag(SyncOverride.EmptySide);
        string left = Full(pair.Left), right = Full(pair.Right);

        if (left.Length == 0 || right.Length == 0)
        {
            pp.Fatal = L.T("Para folderów jest niepełna.");
            pp.Block = SyncBlock.Error;
            return pp;
        }
        SyncSide ls = SyncSide.For(left, ct, job), rs = SyncSide.For(right, ct, job);
        if (pair.Snapshot is { } snapshot && ls is LocalSide) ls = new LocalSide(left) { Snapshot = snapshot };
        if (SyncSide.Nested(ls, rs))
        {
            pp.Fatal = L.T($"Foldery leżą jeden w drugim: {left} ↔ {right}");
            pp.Block = SyncBlock.Error;
            return pp;
        }

        // Dane wrażliwe tylko do zaszyfrowanej chmury - przed jakimkolwiek połączeniem.
        if (SyncSensitive.Problem(job, pair, () => SensitiveRemotes(), () => OperatingSystem.IsLinux() ? MountTable.Read() : []) is { } leak)
        {
            pp.Fatal = leak;
            pp.Block = SyncBlock.Sensitive;
            return pp;
        }

        // Tożsamość celu - przed czymkolwiek innym, nic nie tworzy i nic nie zapisuje.
        if (CheckTargets(job, pair, ls, rs, options, learned) is { } blocked)
        {
            pp.Fatal = blocked;
            pp.Block = SyncBlock.TargetIdentity;
            return pp;
        }

        Dictionary<string, Entry> leftItems, rightItems;
        // Lewa to zawsze źródło; prawa bywa nim tylko w obustronnej i scalaniu.
        SyncScanNotes leftNotes = new() { ForLocal = !rs.IsRemote };
        SyncScanNotes rightNotes = new() { ForLocal = !ls.IsRemote && job.Mode is SyncMode.TwoWay or SyncMode.Merge };
        try
        {
            if (!ls.Exists())
            {
                pp.Fatal = L.T($"Folder nie istnieje: {left}");
                pp.Block = SyncBlock.Error;
                return pp;
            }
            bool rightExists = rs.Exists();
            if (!rightExists && job.Mode == SyncMode.TwoWay)
            {
                pp.Fatal = L.T($"Folder nie istnieje: {right}");
                pp.Block = SyncBlock.Error;
                return pp;
            }
            if (!rightExists && !rs.CanCreate())
            {
                pp.Fatal = L.T($"Nie da się utworzyć folderu docelowego (dysk odłączony?): {right}");
                pp.Block = SyncBlock.Error;
                return pp;
            }
            if (!rightExists && !rs.IsRemote)
                pp.CreatesRootOn = SyncTargets.Volumes.Probe(SyncTargets.ExistingDir(right))?.Mount ?? Path.GetPathRoot(right);

            if (OperatingSystem.IsLinux() && !rs.IsRemote)
                pp.FsNote = SyncFsLimits.Note(SyncTargets.Volumes.Probe(SyncTargets.ExistingDir(right))?.FsType);
            (leftItems, rightItems) = ScanBoth(ls, rightExists ? rs : null, filter, leftNotes, rightNotes, ct, report);
            pp.HourShift = job.IgnoreHourShift || ls.IsFat || rs.IsFat;
            // Serwer FTP bez MLSD/MFMT: daty niedokładne i nie da się ich ustawić - porównujemy tylko rozmiar.
            pp.SizeOnly = !ls.PreservesTimes || !rs.PreservesTimes;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ls.IsRemote || rs.IsRemote)
        {
            // Serwer niedostępny, brak zapamiętanego hasła w harmonogramie, niezaufany klucz…: para wstrzymana.
            pp.Fatal = L.T($"Nie udało się połączyć z serwerem ({(ls.IsRemote ? left : right)}): {Reason(ex)}");
            pp.Block = SyncBlock.Error;
            return pp;
        }
        catch (Exception ex)
        {
            pp.Fatal = L.T($"Nie udało się odczytać folderu pary: {Reason(ex)}");
            pp.Block = SyncBlock.Error;
            return pp;
        }
        foreach (var notes in new[] { leftNotes, rightNotes })
        {
            pp.ScanErrors.AddRange(notes.Errors);
            pp.Skipped.AddRange(notes.Skipped);
            pp.SkippedLinks.AddRange(notes.SkippedLinks);
            pp.Unread.UnionWith(notes.Unread);
            pp.Blocked.UnionWith(notes.Unread);
            pp.Blocked.UnionWith(notes.Links);
        }
        ProtectAncestors(leftItems, pp.Blocked);
        ProtectAncestors(rightItems, pp.Blocked);
        pp.ScannedFiles = leftItems.Values.Count(e => !e.IsDir) + rightItems.Values.Count(e => !e.IsDir);

        switch (job.Mode)
        {
            case SyncMode.Mirror:
                if (leftItems.Count == 0 && rightItems.Count > 0 && !allowEmptySide)
                {
                    pp.Fatal = L.T($"Folder źródłowy jest pusty, a cel nie - synchronizacja usunęłaby wszystko z celu (odłączony dysk?). Pominięto: {left}");
                    pp.Block = SyncBlock.EmptySide;
                    return pp;
                }
                PlanOneWay(pp, leftItems, rightItems, mirror: true);
                break;
            case SyncMode.Update:
                PlanOneWay(pp, leftItems, rightItems, mirror: false);
                break;
            case SyncMode.Merge:
                // Obustronna bez stanu: nic nie wygląda na usunięte, więc wszystko, czego brakuje, jest kopiowane.
                // Niczego nie usuwa, więc zabezpieczenie „pusta strona” nie jest potrzebne.
                PlanTwoWay(pp, leftItems, rightItems, new Dictionary<string, Entry>(PathUtil.Comparer));
                break;
            default:
                var db = LoadState(pp.StateFile!);
                // Wpisy pod dowiązaniem albo ścieżką nieodczytaną i tak są nietykalne - gdy innych nie ma, nic nie zginie.
                // Folder, który na „pustej” stronie nadal jest, tylko „uwzględnij” nic z niego nie bierze, też nie zniknął.
                var emptyNotes = leftItems.Count == 0 ? leftNotes : rightNotes;
                if (db.Any(r => !r.Value.OneSided && !IsAtOrUnder(pp.Blocked, r.Key) && !emptyNotes.HiddenDirs.Contains(r.Key))
                    && (leftItems.Count == 0) != (rightItems.Count == 0) && !allowEmptySide)
                {
                    pp.Fatal = L.T($"Folder jest pusty, a przy poprzedniej synchronizacji nie był (odłączony dysk?) - synchronizacja usunęłaby wszystko po drugiej stronie. Pominięto: {(leftItems.Count == 0 ? left : right)}");
                    pp.Block = SyncBlock.EmptySide;
                    return pp;
                }
                PlanTwoWay(pp, leftItems, rightItems, db);
                break;
        }
        DropBlocked(pp, leftNotes, rightNotes, leftItems, rightItems);
        DropHiddenClashes(pp, leftNotes, rightNotes);

        if (!OperatingSystem.IsWindows())
        {
            bool twoWay = job.Mode is SyncMode.TwoWay or SyncMode.Merge;
            MarkCaseClashes(pp, leftItems, rightItems, rightCaseInsensitive: rs.CaseInsensitive,
                leftCaseInsensitive: twoWay && ls.CaseInsensitive);
        }

        pp.LeftDevice = ls.IsRemote ? null : FolderId(ls.Root)?.Dev;
        pp.RightDevice = rs.IsRemote ? null : FolderId(rs.Root)?.Dev;
        pp.LeftHadItems = leftItems.Count > 0;
        pp.RightHadItems = rightItems.Count > 0;
        Remember(pp, leftItems, rightItems);

        // Data do podglądu: kopia/folder - ze źródła, usunięcie - z usuwanego, konflikt - z lewej.
        for (int i = 0; i < pp.Actions.Count; i++)
        {
            var a = pp.Actions[i];
            var side = a.Kind switch
            {
                SyncActionKind.CopyToRight or SyncActionKind.CreateDirRight or SyncActionKind.DeleteLeft => leftItems,
                SyncActionKind.CopyToLeft or SyncActionKind.CreateDirLeft or SyncActionKind.DeleteRight => rightItems,
                _ => leftItems.ContainsKey(a.Relative) ? leftItems : rightItems,
            };
            if (side.TryGetValue(a.Relative, out var e) && e.Modified != default)
                pp.Actions[i] = a with { Modified = e.Modified };
        }

        // Dysk celów zapamiętujemy tylko po synchronizacji do niepustego celu (pusty punkt montowania niepodłączonego
        // dysku nie może zostać „wyuczony” jako właściwy cel) albo po świadomym pominięciu zabezpieczenia.
        foreach (var (side, items, isRight) in new[] { (ls, leftItems, false), (rs, rightItems, true) })
        {
            if (side.IsRemote || !SyncTargets.IsGuarded(job.Mode, isRight)) continue;
            if (items.Count > 0 || options.Overrides.HasFlag(SyncOverride.TargetIdentity)) pp.LearnRoots.Add(side.Root);
        }

        ApplyDeleteLimit(job, pp, leftItems, rightItems, options);
        return pp;
    }

    /// <summary>Zapamiętuje stan miejsc, które plan zmienia (<see cref="SyncPairPlan.LeftExpected"/>).</summary>
    static void Remember(SyncPairPlan pp, Dictionary<string, Entry> leftItems, Dictionary<string, Entry> rightItems)
    {
        var deletedLeft = new HashSet<string>(PathUtil.Comparer);
        var deletedRight = new HashSet<string>(PathUtil.Comparer);
        foreach (var a in pp.Actions.Where(a => a.Kind != SyncActionKind.Conflict))
        {
            bool toRight = a.Kind is SyncActionKind.CopyToRight or SyncActionKind.CreateDirRight or SyncActionKind.DeleteRight;
            var (items, expected) = toRight ? (rightItems, pp.RightExpected) : (leftItems, pp.LeftExpected);
            if (items.TryGetValue(a.Relative, out var e)) expected[a.Relative] = e;
            if (a.IsDelete && a.IsDirectory) (toRight ? deletedRight : deletedLeft).Add(a.Relative);
        }
        foreach (var (items, expected, deleted) in new[] { (leftItems, pp.LeftExpected, deletedLeft), (rightItems, pp.RightExpected, deletedRight) })
        {
            if (deleted.Count == 0) continue;
            foreach (var (rel, e) in items)
                if (IsAtOrUnder(deleted, rel)) expected[rel] = e;
        }
    }

    /// <summary>Sprawdza tożsamość obu stron-celów pary (<see cref="SyncTargets.Check"/>). Null = w porządku.</summary>
    static string? CheckTargets(SyncJob job, SyncPair pair, SyncSide ls, SyncSide rs, SyncPlanOptions options, Dictionary<string, VolumeInfo>? learned)
    {
        if (options.Overrides.HasFlag(SyncOverride.TargetIdentity)) return null;
        foreach (var (side, isRight) in new[] { (rs, true), (ls, false) })
        {
            if (side.IsRemote || !SyncTargets.IsGuarded(job.Mode, isRight)) continue;
            // Lewa strona obustronnej / scalania musi istnieć (sprawdza to dalej zwykły warunek źródła).
            if (!isRight && !Directory.Exists(side.Root) && SyncTargets.Recorded(pair, false)?.Marker == null) continue;
            var learnedVol = learned != null && learned.TryGetValue(side.Root, out var v) ? v : null;
            if (SyncTargets.Check(side.Root, SyncTargets.Recorded(pair, isRight), learnedVol, options.Interactive) is { } msg) return msg;
        }
        return null;
    }

    /// <summary>
    /// Limit usuwania (<see cref="SyncJob.MaxDeletePercent"/>): liczone są pliki (usuwany folder = wszystkie pliki
    /// w nim) usuwane z celu względem plików w celu. W obustronnej każda strona osobno: liczone razem 300 z 1000 plików
    /// skasowanych po jednej stronie to 300 z 1700, czyli 17,6%, i przechodziło przy limicie 20%. Obie strony razem
    /// sprawdzane są nadal, bo dwa małe foldery (każdy poniżej <see cref="SyncJob.DeleteLimitMinFiles"/>) dają łącznie
    /// tyle, że limit ma sens. Przekroczony limit wstrzymuje parę, a jej zmiany czekają w <see cref="SyncPairPlan.Held"/>
    /// na „Usuń mimo to”.
    /// </summary>
    static void ApplyDeleteLimit(SyncJob job, SyncPairPlan pp, Dictionary<string, Entry> leftItems, Dictionary<string, Entry> rightItems, SyncPlanOptions options)
    {
        bool leftGuarded = SyncTargets.IsGuarded(job.Mode, false);
        int leftFiles = leftGuarded ? leftItems.Values.Count(e => !e.IsDir) : 0, rightFiles = rightItems.Values.Count(e => !e.IsDir);
        int leftDeleted = 0, rightDeleted = 0;
        foreach (var a in pp.Actions.Where(a => a.IsDelete))
        {
            bool right = a.Kind == SyncActionKind.DeleteRight;
            int n = a.IsDirectory ? FilesUnder(right ? rightItems : leftItems, a.Relative) : 1;
            if (right) rightDeleted += n; else leftDeleted += n;
        }
        bool leftOver = DeleteLimitExceeded(job.MaxDeletePercent, leftDeleted, leftFiles);
        bool rightOver = DeleteLimitExceeded(job.MaxDeletePercent, rightDeleted, rightFiles);
        // Do komunikatu strona, która przekracza limit (jej procent jest powodem), a gdy obie albo żadna z osobna - razem.
        bool oneSide = leftGuarded && leftOver != rightOver;
        int deleted = pp.DeleteFiles = oneSide ? (leftOver ? leftDeleted : rightDeleted) : leftDeleted + rightDeleted;
        int target = pp.TargetFiles = oneSide ? (leftOver ? leftFiles : rightFiles) : leftFiles + rightFiles;
        if (!DeleteLimitExceeded(job.MaxDeletePercent, deleted, target) || options.Overrides.HasFlag(SyncOverride.DeleteThreshold)) return;
        double pct = 100.0 * deleted / target;
        pp.Fatal = oneSide
            ? L.T($"Synchronizacja usunęłaby {deleted} z {target} plików w „{(leftOver ? pp.Pair.Left : pp.Pair.Right)}” ({pct:0.#}%), a limit zadania to {job.MaxDeletePercent}% (np. pliki usunięte przez pomyłkę albo zaszyfrowane). Pominięto: {pp.Pair.Left} {SyncRunner.PairArrow(job.Mode)} {pp.Pair.Right}")
            : L.T($"Synchronizacja usunęłaby {deleted} z {target} plików w celu ({pct:0.#}%), a limit zadania to {job.MaxDeletePercent}% (np. pliki usunięte przez pomyłkę albo zaszyfrowane). Pominięto: {pp.Pair.Left} {SyncRunner.PairArrow(job.Mode)} {pp.Pair.Right}");
        pp.Block = SyncBlock.DeleteThreshold;
        pp.Held.AddRange(pp.Actions);
        pp.Actions.Clear();
    }

    /// <summary>Czy usunięcie <paramref name="deleted"/> z <paramref name="targetFiles"/> plików przekracza limit (0 = bez limitu; mały cel - bez sprawdzania).</summary>
    public static bool DeleteLimitExceeded(int maxPercent, int deleted, int targetFiles) =>
        maxPercent > 0 && targetFiles >= SyncJob.DeleteLimitMinFiles && deleted * 100L > (long)maxPercent * targetFiles;

    static int FilesUnder(Dictionary<string, Entry> items, string dir)
    {
        var prefix = dir + Path.DirectorySeparatorChar;
        return items.Count(kv => !kv.Value.IsDir && kv.Key.StartsWith(prefix, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
    }

    /// <summary>
    /// Linux: dwie nazwy różniące się tylko wielkością liter (np. „Raport.pdf” i „raport.pdf”) trafiłyby na dysku bez
    /// rozróżniania (FAT/exFAT) do jednego pliku - każda synchronizacja kopiowałaby od nowa. Takie nazwy (z zawartością
    /// folderów) zamiast kopii dostają konflikt z wyjaśnieniem.
    /// </summary>
    static void MarkCaseClashes(SyncPairPlan pp, Dictionary<string, Entry> leftItems, Dictionary<string, Entry> rightItems,
        bool rightCaseInsensitive, bool leftCaseInsensitive)
    {
        var clashes = new HashSet<string>(StringComparer.Ordinal);
        if (rightCaseInsensitive)
        {
            AddClashes(leftItems, clashes);
            AddCrossClashes(pp, rightItems, toRight: true, clashes);
        }
        if (leftCaseInsensitive)
        {
            AddClashes(rightItems, clashes);
            AddCrossClashes(pp, leftItems, toRight: false, clashes);
        }
        if (clashes.Count == 0) return;

        bool Hit(string rel) => clashes.Any(c => rel.Equals(c, StringComparison.OrdinalIgnoreCase) ||
            rel.Length > c.Length && rel.StartsWith(c, StringComparison.OrdinalIgnoreCase) && rel[c.Length] == Path.DirectorySeparatorChar);
        pp.Actions.RemoveAll(a => Hit(a.Relative));
        foreach (var c in clashes.Order(StringComparer.Ordinal))
        {
            // Konflikt tylko dla najwyższego poziomu (zawartość folderu z kolizją i tak jest pominięta).
            bool nested = clashes.Any(o => !ReferenceEquals(o, c) && c.Length > o.Length &&
                c.StartsWith(o, StringComparison.OrdinalIgnoreCase) && c[o.Length] == Path.DirectorySeparatorChar);
            if (nested) continue;
            var e = leftItems.GetValueOrDefault(c) ?? rightItems.GetValueOrDefault(c);
            pp.Actions.Add(new SyncAction(SyncActionKind.Conflict, c, e?.IsDir ?? false, 0, false,
                L.T("nazwy różnią się tylko wielkością liter, a druga strona jej nie rozróżnia (np. FAT/exFAT) - zmień nazwę jednej z nich")));
        }
    }

    /// <summary>
    /// Ta sama nazwa inną wielkością liter po drugiej stronie („Foto.jpg” i „foto.jpg”): kopia trafiłaby w tamten
    /// plik. Nie dotyczy lustra ani zwykłej zmiany wielkości liter - tam stara nazwa jest wcześniej usuwana.
    /// </summary>
    static void AddCrossClashes(SyncPairPlan pp, Dictionary<string, Entry> target, bool toRight, HashSet<string> clashes)
    {
        var there = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var k in target.Keys) there[k] = k;
        var deleted = pp.Actions.Where(a => a.Kind == (toRight ? SyncActionKind.DeleteRight : SyncActionKind.DeleteLeft))
            .Select(a => a.Relative).ToHashSet(StringComparer.Ordinal);
        foreach (var a in pp.Actions)
        {
            if (a.Kind != (toRight ? SyncActionKind.CopyToRight : SyncActionKind.CopyToLeft)
                && a.Kind != (toRight ? SyncActionKind.CreateDirRight : SyncActionKind.CreateDirLeft)) continue;
            if (!there.TryGetValue(a.Relative, out var other) || other == a.Relative || deleted.Contains(other)) continue;
            clashes.Add(a.Relative);
            clashes.Add(other);
        }
    }

    static void AddClashes(Dictionary<string, Entry> side, HashSet<string> clashes)
    {
        foreach (var g in side.Keys.GroupBy(k => k, StringComparer.OrdinalIgnoreCase))
        {
            if (g.Skip(1).Any()) clashes.UnionWith(g);
        }
    }

    /// <summary>Element pary: ścieżka względna (z separatorem systemu) w folderze na dysku albo na serwerze.</summary>
    public static string PathIn(string root, string relative) =>
        RclonePath.IsRclone(root) ? RclonePath.Combine(root, relative)
        : RemotePath.IsRemote(root.Trim())
            ? RemotePath.Combine(root.Trim(), relative.Replace(Path.DirectorySeparatorChar, '/'))
            : Path.Combine(root, relative);

    /// <summary>Folder (ścieżka albo adres serwera) w jednej postaci; pusty, gdy niepoprawny.</summary>
    static string Full(string path) => SyncSide.Normalize(path);

    // ---------------------------------------------------------------------

    static void PlanOneWay(SyncPairPlan pp, Dictionary<string, Entry> leftItems, Dictionary<string, Entry> rightItems, bool mirror)
    {
        string? rightDeletedUnder = null; // folder po prawej usuwany w całości - jego zawartość znika razem z nim
        string? blockedByFile = null;     // folder po lewej, a po prawej pod tą nazwą zostaje plik - nie ma dokąd kopiować
        foreach (var rel in Union(leftItems, rightItems))
        {
            if (blockedByFile != null && IsUnder(rel, blockedByFile)) continue;
            if (rightDeletedUnder != null && !IsUnder(rel, rightDeletedUnder)) rightDeletedUnder = null;

            leftItems.TryGetValue(rel, out var l);
            rightItems.TryGetValue(rel, out var r);
            if (rightDeletedUnder != null) r = null;
            if (l == null && r == null) continue;

            if (l != null && r == null)
            {
                pp.Actions.Add(l.IsDir
                    ? new SyncAction(SyncActionKind.CreateDirRight, rel, true, 0, false)
                    : new SyncAction(SyncActionKind.CopyToRight, rel, false, l.Size, false));
            }
            else if (l == null && r != null)
            {
                if (!mirror) continue;
                if (r.HasExcluded) continue; // folder zostaje (ma wykluczoną zawartość), usuwamy tylko to, co w nim niewykluczone
                pp.Actions.Add(new SyncAction(SyncActionKind.DeleteRight, rel, r.IsDir, r.IsDir ? SizeUnder(rightItems, rel) : r.Size, false));
                if (r.IsDir) rightDeletedUnder = rel;
            }
            else if (l != null && r != null)
            {
                if (l.IsDir && r.IsDir) continue;
                if (l.IsDir != r.IsDir)
                {
                    if (!mirror || r.HasExcluded)
                    {
                        pp.Actions.Add(new SyncAction(SyncActionKind.Conflict, rel, l.IsDir, 0, false, L.T("plik po jednej stronie, folder po drugiej")));
                        if (l.IsDir) blockedByFile = rel;
                        continue;
                    }
                    pp.Actions.Add(new SyncAction(SyncActionKind.DeleteRight, rel, r.IsDir, r.IsDir ? SizeUnder(rightItems, rel) : r.Size, false));
                    if (r.IsDir) rightDeletedUnder = rel;
                    pp.Actions.Add(l.IsDir
                        ? new SyncAction(SyncActionKind.CreateDirRight, rel, true, 0, false)
                        : new SyncAction(SyncActionKind.CopyToRight, rel, false, l.Size, false));
                    continue;
                }
                if (Same(l, r, pp.Compare)) continue;
                if (mirror || l.Modified > r.Modified + TimeTolerance)
                    pp.Actions.Add(new SyncAction(SyncActionKind.CopyToRight, rel, false, l.Size, true));
            }
        }
    }

    static void PlanTwoWay(SyncPairPlan pp, Dictionary<string, Entry> leftItems, Dictionary<string, Entry> rightItems, Dictionary<string, Entry> db)
    {
        string? skipUnder = null; // folder usuwany w całości - jego zawartość pomijamy
        foreach (var rel in Union(leftItems, rightItems))
        {
            if (skipUnder != null && IsUnder(rel, skipUnder)) continue;
            skipUnder = null;

            leftItems.TryGetValue(rel, out var l);
            rightItems.TryGetValue(rel, out var r);
            db.TryGetValue(rel, out var d);

            if (l != null && r != null)
            {
                if (l.IsDir != r.IsDir)
                {
                    pp.Actions.Add(new SyncAction(SyncActionKind.Conflict, rel, false, 0, false, L.T("plik po jednej stronie, folder po drugiej")));
                    if (l.IsDir || r.IsDir) skipUnder = rel;
                    continue;
                }
                if (Same(l, r, pp.Compare))
                {
                    pp.InSync[rel] = l;
                    continue;
                }
                bool chL = d == null || !Same(l, d, pp.Compare);
                bool chR = d == null || !Same(r, d, pp.Compare);
                bool leftWins = chL && !chR || chL == chR && l.Modified >= r.Modified;
                if (chL && chR && Math.Abs((l.Modified - r.Modified).TotalSeconds) <= TimeTolerance.TotalSeconds)
                {
                    // Ten sam czas, inny rozmiar - nie wiadomo, która wersja jest nowsza.
                    pp.Actions.Add(new SyncAction(SyncActionKind.Conflict, rel, false, 0, false, L.T("zmieniony po obu stronach w tym samym czasie")));
                    continue;
                }
                pp.Actions.Add(leftWins
                    ? new SyncAction(SyncActionKind.CopyToRight, rel, false, l.Size, true, chL && chR ? L.T("zmieniony po obu stronach - wygrywa nowszy") : null)
                    : new SyncAction(SyncActionKind.CopyToLeft, rel, false, r.Size, true, chL && chR ? L.T("zmieniony po obu stronach - wygrywa nowszy") : null));
                continue;
            }

            // Tylko po jednej stronie.
            bool onLeft = l != null;
            var e = (l ?? r)!;
            var side = onLeft ? leftItems : rightItems;
            bool wasSynced = d != null && d.IsDir == e.IsDir;
            bool deletedOnOther = wasSynced && (e.IsDir ? Unchanged(side, db, rel, pp.Compare) : Same(e, d!, pp.Compare));

            if (deletedOnOther && e.IsDir && e.HasExcluded)
            {
                // Folder z wykluczoną zawartością zostaje; jego niewykluczona zawartość usuwa się pojedynczo.
                // Pod dowiązaniem albo nieodczytanym folderem po drugiej stronie nie wiadomo, czy coś usunięto.
                if (!IsAtOrUnder(pp.Blocked, rel)) pp.Kept.Add(rel);
                continue;
            }
            if (deletedOnOther)
            {
                pp.Actions.Add(new SyncAction(onLeft ? SyncActionKind.DeleteLeft : SyncActionKind.DeleteRight, rel, e.IsDir,
                    e.IsDir ? SizeUnder(side, rel) : e.Size, false));
                if (e.IsDir) skipUnder = rel;
            }
            else if (e.IsDir)
            {
                pp.Actions.Add(new SyncAction(onLeft ? SyncActionKind.CreateDirRight : SyncActionKind.CreateDirLeft, rel, true, 0, false));
            }
            else
            {
                pp.Actions.Add(new SyncAction(onLeft ? SyncActionKind.CopyToRight : SyncActionKind.CopyToLeft, rel, false, e.Size, false,
                    wasSynced ? L.T("zmieniony po jednej stronie, usunięty po drugiej - zmiana wygrywa") : null));
            }
        }
    }

    /// <summary>Folder i cała jego zawartość wyglądają tak, jak przy ostatniej synchronizacji (nic nowego ani zmienionego).</summary>
    static bool Unchanged(Dictionary<string, Entry> side, Dictionary<string, Entry> db, string dir, Cmp cmp)
    {
        foreach (var (rel, e) in side)
        {
            if (!IsUnder(rel, dir)) continue;
            if (!db.TryGetValue(rel, out var d) || d.IsDir != e.IsDir || !e.IsDir && !Same(e, d, cmp)) return false;
        }
        return true;
    }

    static long SizeUnder(Dictionary<string, Entry> side, string dir) =>
        side.Where(kv => !kv.Value.IsDir && IsUnder(kv.Key, dir)).Sum(kv => kv.Value.Size);

    static bool IsUnder(string rel, string dir) =>
        rel.Length > dir.Length && rel.StartsWith(dir, PathUtil.Cmp) && rel[dir.Length] == Path.DirectorySeparatorChar;

    /// <summary>Wszystkie ścieżki obu stron, rodzic zawsze przed swoją zawartością.</summary>
    static List<string> Union(Dictionary<string, Entry> a, Dictionary<string, Entry> b)
    {
        var set = new HashSet<string>(a.Keys, PathUtil.Comparer);
        set.UnionWith(b.Keys);
        var list = set.ToList();
        // Porównanie po segmentach: "a/b" zaraz po "a", przed "a b".
        list.Sort((x, y) => string.Compare(x.Replace(Path.DirectorySeparatorChar, '\0'), y.Replace(Path.DirectorySeparatorChar, '\0'), PathUtil.Cmp));
        return list;
    }

    /// <param name="cmp">HourShift: różnica o pełną godzinę (± tolerancja) to ten sam plik - FAT/exFAT trzyma czas lokalny,
    /// więc po zmianie czasu letniego albo na komputerze w innej strefie wszystkie pliki wyglądają na przesunięte.
    /// SizeOnly: daty się nie liczą (serwer bez dokładnych dat).</param>
    static bool Same(Entry a, Entry b, Cmp cmp)
    {
        if (a.IsDir != b.IsDir) return false;
        if (a.IsDir) return true;
        if (a.Size != b.Size) return false;
        if (cmp.SizeOnly) return true;
        var diff = (a.Modified - b.Modified).Duration();
        return diff <= TimeTolerance || cmp.HourShift && (diff - TimeSpan.FromHours(1)).Duration() <= TimeTolerance;
    }

    /// <summary>Sposób porównania plików w parze (<see cref="SyncPairPlan.HourShift"/>, <see cref="SyncPairPlan.SizeOnly"/>).</summary>
    internal readonly record struct Cmp(bool HourShift, bool SizeOnly);

    /// <summary>Folder z wykluczoną zawartością (i każdy jego przodek) jest chroniony przed usunięciem w całości.</summary>
    internal static void MarkProtected(Dictionary<string, Entry> result, HashSet<string> protectedDirs)
    {
        foreach (var dir in protectedDirs)
        {
            for (var d = dir; d.Length > 0; d = Path.GetDirectoryName(d) ?? "")
            {
                if (!result.TryGetValue(d, out var e) || e.HasExcluded) break;
                result[d] = e with { HasExcluded = true };
            }
        }
    }

    // =====================================================================
    // Wykonanie
    // =====================================================================

    /// <summary>Wykonuje plan. Błędy pojedynczych plików nie przerywają reszty.</summary>
    public static SyncResult Execute(SyncPlan plan, ISyncTrash trash, IProgress<SyncProgress>? progress = null, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var runStamp = DateTime.Now; // jedna data wersji dla całego uruchomienia
        // Inne zadania decydują, czy w domyślnym folderze wersji to zadanie ma własny podfolder.
        var configured = plan.Job.Versioning ? ConfigService.Peek()?.SyncJobs : null;
        var result = new SyncResult();
        var all = plan.All.Where(a => a.Kind != SyncActionKind.Conflict).ToList();
        long bytesTotal = all.Where(a => a.IsCopy).Sum(a => a.Bytes);
        int itemsTotal = all.Count;
        long bytesDone = 0;
        int itemsDone = 0;
        string current = "", target = "";
        var lastReport = Stopwatch.StartNew();

        void Report(bool force = false)
        {
            if (progress == null || !force && lastReport.ElapsedMilliseconds < 100) return;
            lastReport.Restart();
            progress.Report(new SyncProgress(bytesDone, bytesTotal, itemsDone, itemsTotal, current, target));
        }

        void Log(string action, string path, long bytes = 0) => result.Log.Add(new SyncLogItem(DateTime.Now, action, path, bytes));
        void Fail(string action, string path, string message, string error)
        {
            result.Errors.Add(error);
            result.Log.Add(new SyncLogItem(DateTime.Now, action, path, 0, message));
        }

        foreach (var pp in plan.Pairs.Where(p => p.Fatal != null))
        {
            if (pp.IsSafetyBlock)
            {
                result.SafetyMessages.Add(pp.Fatal!);
                Fail(L.T("Wstrzymano (zabezpieczenie)"), "", pp.Fatal!, pp.Fatal!);
            }
            else Fail(L.T("Wstrzymano"), "", pp.Fatal!, pp.Fatal!);
        }

        // Stan obustronnej sprzed zmiany rodzaju zadania opisywałby nieaktualny świat (i mógłby po powrocie usuwać).
        if (plan.Job.Mode != SyncMode.TwoWay && plan.Pairs.Any(p => p.Fatal == null)) ForgetState(plan.Job);

        try
        {
            foreach (var pp in plan.Pairs)
            {
                if (pp.Fatal != null) continue;
                result.Conflicts += pp.Actions.Count(a => a.Kind == SyncActionKind.Conflict);
                foreach (var se in pp.ScanErrors)
                    Fail(L.T("Odczyt"), "", se, L.T($"Odczyt: {se} (nic pod tą ścieżką nie zostało usunięte ani zastąpione)"));

                foreach (var s in pp.Skipped) Log(L.T("Pominięto (plik specjalny: FIFO, gniazdo lub urządzenie)"), s);
                foreach (var s in pp.SkippedLinks) Log(L.T("Uwaga: pominięte dowiązanie (rclone go nie przechodzi)"), s);

                string left = Full(pp.Pair.Left), right = Full(pp.Pair.Right);
                SyncSide ls = SyncSide.For(left, ct, plan.Job), rs = SyncSide.For(right, ct, plan.Job);

                // Cel mógł zniknąć między analizą a wykonaniem (odmontowany dysk w czasie podglądu): jeszcze raz,
                // tuż przed pierwszym zapisem.
                if (CheckTargets(plan.Job, pp.Pair, ls, rs, pp.Options, SyncTargets.LoadLearned(plan.Job.Id)) is { } gone)
                {
                    result.SafetyMessages.Add(gone);
                    Fail(L.T("Wstrzymano (zabezpieczenie)"), "", gone, gone);
                    continue;
                }
                var done = new HashSet<string>(PathUtil.Comparer); // wykonane zmiany (do stanu obustronnej)
                bool stateSaved = false;
                var recheck = new SyncRecheck(pp, ls, rs, ct, SyncFilter.For(plan.Job));
                try
                {
                    if (pp.Actions.Any(a => a.Kind != SyncActionKind.Conflict) && recheck.Roots() is { } vanished)
                    {
                        result.SafetyMessages.Add(vanished);
                        Fail(L.T("Wstrzymano (zabezpieczenie)"), "", vanished, vanished);
                        continue;
                    }
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    Fail(L.T("Wstrzymano"), "", Reason(ex), L.T($"Nie udało się sprawdzić folderów pary przed synchronizacją: {Reason(ex)}"));
                    continue;
                }
                int errorsBefore = result.Errors.Count;
                static bool ToRight(SyncAction a) =>
                    a.Kind is SyncActionKind.CopyToRight or SyncActionKind.CreateDirRight or SyncActionKind.DeleteRight;
                SyncSide SideOf(SyncAction a, bool target) => ToRight(a) == target ? rs : ls;
                string PathOf(SyncAction a, bool target) => SideOf(a, target).PathOf(a.Relative);
                // PathOf(a, true): miejsce, które zmieniamy; PathOf(a, false): źródło kopii.

                try
                {
                // Ponowne sprawdzenie przed zmianą; nieudane sprawdzenie też znaczy „zostaje”.
                string? Checked(Func<SyncAction, string?> check, SyncAction a)
                {
                    try { return check(a); }
                    catch (Exception ex) when (ex is not OperationCanceledException) { return L.T($"nie udało się sprawdzić przed zmianą: {Reason(ex)}"); }
                }
                bool MayDelete(SyncAction a)
                {
                    if (FolderLost()) return false;
                    var why = Checked(recheck.Delete, a);
                    if (why == null) return true;
                    if (why.Length == 0) done.Add(a.Relative); // już tego nie ma
                    else Fail(L.T("Usuwanie"), PathOf(a, true), why, L.T($"Usuwanie {PathOf(a, true)}: {why}"));
                    return false;
                }
                bool MayWrite(SyncAction a, string action)
                {
                    if (FolderLost()) return false;
                    if (Checked(recheck.Write, a) is not { } why) return true;
                    Fail(action, PathOf(a, true), why, $"{action} {PathOf(a, true)}: {why}");
                    return false;
                }

                // Wersjonowanie: usuwane i zastępowane pliki na dysku do folderu wersji zamiast do kosza systemu
                // (na serwerze bez zmian - kosz synchronizacji w folderze pary).
                var versionSides = new[] { ls, rs }.Where(s => !s.IsRemote)
                    .Select(s => (s.Root, SyncVersions.FolderFor(plan.Job, pp.Pair, s.Root, configured))).ToList();
                var versions = plan.Job.Versioning ? new SyncVersions.Trash(versionSides, runStamp) : null;
                ISyncTrash pairTrash = versions ?? trash;

                // Kosz systemu odmówił (np. dysk bez prawa zapisu w katalogu głównym): kosz synchronizacji w folderze pary.
                var binRoots = new HashSet<string>(PathUtil.Comparer);
                var remoteBins = new HashSet<IServerSide>();
                string? ToBin(SyncAction a, string trashError, out string? error)
                {
                    var root = SideOf(a, true).Root;
                    try
                    {
                        var moved = SyncBin.Move(root, a.Relative);
                        binRoots.Add(root);
                        error = null;
                        return moved;
                    }
                    catch (Exception ex)
                    {
                        error = L.T($"{trashError}; kosz synchronizacji ({SyncBin.Name}): {ex.Message}");
                        return null;
                    }
                }

                try
                {
                    if (pp.Actions.Any(a => a.Kind is SyncActionKind.CopyToRight or SyncActionKind.CreateDirRight))
                        rs.EnsureRoot();
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    Fail(L.T("Tworzenie folderu"), right, Reason(ex), L.T($"Folder {right}: {Reason(ex)}"));
                    continue;
                }

                // Tożsamość folderów przed zmianami: odłączony dysk zostawia pod punktem montowania pusty folder dysku
                // systemowego, a tworzenie folderów „po drodze” odbudowałoby w nim całe drzewo (albo przeniosło tam wersje).
                var watched = new[] { ls, rs }.Where(s => !s.IsRemote).Select(s => s.Root).ToList();
                if (versions != null && !string.IsNullOrWhiteSpace(plan.Job.VersioningFolder)) watched.Add(SyncSide.Normalize(plan.Job.VersioningFolder));
                var ids = watched.Select(f => (Folder: f, Id: FolderId(f))).Where(x => x.Id != null).ToList();
                string? lost = null;
                bool FolderLost()
                {
                    if (lost != null) return true;
                    foreach (var (folder, id) in ids)
                    {
                        if (!Gone(folder, id!.Value)) continue;
                        lost = L.T($"Folder {folder} zniknął w trakcie synchronizacji (odłączony dysk?) - przerwano tę parę.");
                        result.SafetyMessages.Add(lost);
                        Fail(L.T("Wstrzymano (zabezpieczenie)"), folder, lost, lost);
                        return true;
                    }
                    return false;
                }
                // Przez ułamek sekundy po wyrwaniu dysku każdy zapis kończy się błędem, a folder nadal „jest”: bez tego
                // reszta plików zdążyłaby dostać po niezrozumiałym błędzie. Raz na parę, bo uszkodzony plik to nie odłączenie.
                bool waited = false;
                void AfterFailure(Exception ex)
                {
                    if (waited || !DiskFailure(ex)) return;
                    waited = true;
                    for (int i = 0; i < 20 && !ct.IsCancellationRequested && !FolderLost(); i++) Thread.Sleep(100);
                }

                // 1. Usunięcia. Na serwerze do kosza synchronizacji w folderze pary (.explorer3000-kosz/<dzień>).
                var deletes = pp.Actions.Where(a => a.IsDelete).ToList();
                foreach (var a in deletes.Where(a => SideOf(a, true).IsRemote))
                {
                    ct.ThrowIfCancellationRequested();
                    var side = (IServerSide)SideOf(a, true);
                    var p = SideOf(a, true).PathOf(a.Relative);
                    current = p;
                    target = "";
                    Report(true);
                    if (!MayDelete(a))
                    {
                        itemsDone++;
                        continue;
                    }
                    try
                    {
                        side.MoveToBin(a.Relative, ct);
                        done.Add(a.Relative);
                        recheck.Removed(a);
                        remoteBins.Add(side);
                        result.Deleted++;
                        Log(a.IsDirectory ? L.F("Usunięto folder (do {0})", SyncBin.Name) : L.F("Usunięto (do {0})", SyncBin.Name), p, a.Bytes);
                    }
                    catch (Exception ex) when (!ct.IsCancellationRequested)
                    {
                        Fail(L.T("Usuwanie"), p, Reason(ex), L.T($"Usuwanie {p}: {Reason(ex)}"));
                    }
                    itemsDone++;
                }

                // Na dysku do kosza systemu, partiami.
                foreach (var chunk in deletes.Where(a => !SideOf(a, true).IsRemote).Chunk(200))
                {
                    ct.ThrowIfCancellationRequested();
                    var still = chunk.Where(MayDelete).ToList();
                    itemsDone += chunk.Length;
                    if (still.Count == 0) continue;
                    var paths = still.Select(a => PathOf(a, true)).ToList();
                    current = paths[0];
                    target = "";
                    Report(true);
                    if (FolderLost()) continue;
                    var errs = Recycle(pairTrash, paths);
                    foreach (var (a, p) in still.Zip(paths))
                    {
                        if (errs.TryGetValue(p, out var msg) && versions != null)
                        {
                            Fail(L.T("Usuwanie"), p, msg, L.T($"Usuwanie {p}: {msg}"));
                            continue;
                        }
                        if (versions != null)
                        {
                            done.Add(a.Relative);
                            result.Deleted++;
                            Log(a.IsDirectory ? L.T("Usunięto folder (do folderu wersji)") : L.T("Usunięto (do folderu wersji)"), p, a.Bytes);
                        }
                        else if (errs.TryGetValue(p, out msg))
                        {
                            if (ToBin(a, msg, out var binError) == null)
                            {
                                Fail(L.T("Usuwanie"), p, binError!, L.T($"Usuwanie {p}: {binError}"));
                                continue;
                            }
                            done.Add(a.Relative);
                            result.Deleted++;
                            Log(a.IsDirectory ? L.F("Usunięto folder (do {0} - kosz systemu odmówił)", SyncBin.Name) : L.F("Usunięto (do {0} - kosz systemu odmówił)", SyncBin.Name), p, a.Bytes);
                        }
                        else
                        {
                            done.Add(a.Relative);
                            result.Deleted++;
                            Log(a.IsDirectory ? L.T("Usunięto folder (do kosza)") : L.T("Usunięto (do kosza)"), p, a.Bytes);
                        }
                    }
                }

                // 2. Foldery.
                foreach (var a in pp.Actions.Where(a => a.Kind is SyncActionKind.CreateDirLeft or SyncActionKind.CreateDirRight))
                {
                    ct.ThrowIfCancellationRequested();
                    var dst = PathOf(a, true);
                    if (FolderLost())
                    {
                        itemsDone++;
                        continue;
                    }
                    if (Checked(recheck.CreateDirectory, a) is { } why)
                    {
                        Fail(L.T("Tworzenie folderu"), dst, why, L.T($"Folder {dst}: {why}"));
                        itemsDone++;
                        continue;
                    }
                    try
                    {
                        var side = SideOf(a, true);
                        // Ktoś utworzył go tam od analizy (np. sam przeniósł folder): to nie jest zmiana wykonana przez
                        // ten przebieg - wpis w stanie kazałby go potem usunąć, gdy po drugiej stronie już go nie ma.
                        if (side.IsRemote || !Directory.Exists(dst))
                        {
                            side.CreateDirectory(a.Relative, ct);
                            done.Add(a.Relative);
                            result.CreatedDirs++;
                            Log(L.T("Utworzono folder"), dst);
                        }
                    }
                    catch (Exception ex) when (!ct.IsCancellationRequested)
                    {
                        Fail(L.T("Tworzenie folderu"), dst, Reason(ex), L.T($"Folder {dst}: {Reason(ex)}"));
                        AfterFailure(ex);
                    }
                    itemsDone++;
                    Report();
                }

                // 3. Kopie na dysk: najpierw do pliku tymczasowego obok celu, potem stara wersja do kosza
                //    (partiami - kosz Windows jest wolny przy pojedynczych plikach) i podmiana.
                //    Kopie na serwer: wysłanie pod nazwę tymczasową, stara wersja do kosza na serwerze, zmiana nazwy.
                var pending = new List<(SyncAction A, string Dst, string Tmp)>();
                void Flush()
                {
                    // Kopie czekają na podmianę partiami, więc stan celu jeszcze raz tuż przed nią.
                    pending.RemoveAll(p =>
                    {
                        if (MayWrite(p.A, p.A.Overwrite ? L.T("Aktualizacja") : L.T("Kopiowanie"))) return false;
                        TryDelete(p.Tmp);
                        return true;
                    });
                    if (pending.Count == 0) return;
                    var old = pending.Where(p => p.A.Overwrite && File.Exists(p.Dst)).Select(p => p.Dst).ToList();
                    var errs = old.Count > 0 ? Recycle(pairTrash, old) : new Dictionary<string, string>();
                    foreach (var (a, dst, tmp) in pending)
                    {
                        if (lost != null)
                        {
                            TryDelete(tmp);
                            continue;
                        }
                        string? binError = null;
                        if (errs.TryGetValue(dst, out var msg) && (versions != null ? (binError = msg) != null : ToBin(a, msg, out binError) == null))
                        {
                            TryDelete(tmp);
                            Fail(L.T("Aktualizacja"), dst, L.T($"nie udało się przenieść starej wersji do kosza: {binError}"),
                                L.T($"Nie udało się przenieść starej wersji do kosza: {dst}: {binError}"));
                            continue;
                        }
                        try
                        {
                            // Stara wersja jest już w koszu; cokolwiek teraz tam leży, nie jest tym, co plan miał zastąpić.
                            PathUtil.Move(tmp, dst);
                            Copied(a, dst);
                        }
                        catch (Exception ex)
                        {
                            TryDelete(tmp);
                            Fail(L.T("Kopiowanie"), dst, ex.Message, L.T($"Kopiowanie {dst}: {ex.Message}"));
                            AfterFailure(ex);
                        }
                    }
                    pending.Clear();
                }

                var verify = new List<SyncVerification.Copy>(); // do weryfikacji po kopiach (4.8)
                void Copied(SyncAction a, string dst)
                {
                    done.Add(a.Relative);
                    if (plan.Job.Verify != SyncVerify.Off) verify.Add(new(SideOf(a, false).PathOf(a.Relative), dst, SideOf(a, false).IsRemote, SideOf(a, true).IsRemote));
                    if (a.Overwrite) result.Overwritten++;
                    else result.Copied++;
                    result.Bytes += a.Bytes;
                    Log(a.Overwrite ? L.T("Zaktualizowano") : L.T("Skopiowano"), dst, a.Bytes);
                }

                try
                {
                    foreach (var a in pp.Actions.Where(a => a.IsCopy))
                    {
                        ct.ThrowIfCancellationRequested();
                        var srcSide = SideOf(a, false);
                        var dstSide = SideOf(a, true);
                        var src = srcSide.PathOf(a.Relative);
                        var dst = dstSide.PathOf(a.Relative);
                        current = src;
                        target = dst;
                        Report(true);
                        if (!MayWrite(a, a.Overwrite ? L.T("Aktualizacja") : L.T("Kopiowanie")))
                        {
                            bytesDone += a.Bytes;
                            itemsDone++;
                            continue;
                        }
                        long before = bytesDone;
                        void Progress(long n)
                        {
                            bytesDone = before + n;
                            Report();
                        }

                        if (dstSide is IServerSide server)
                        {
                            string? temp = null;
                            try
                            {
                                var local = src;
                                bool twoHops = srcSide is IServerSide;
                                if (srcSide is IServerSide from)
                                {
                                    // Serwer → serwer: przez plik tymczasowy na dysku.
                                    temp = Path.Combine(TempFiles.Cache("przesylanie"), $"e3sync-{Guid.NewGuid():N}{TempSuffix}"); // i18n: bez tłumaczenia (nazwa folderu)
                                    Directory.CreateDirectory(Path.GetDirectoryName(temp)!);
                                    from.Download(a.Relative, temp, n => Progress(n / 2), ct);
                                    local = temp;
                                }
                                long half = twoHops ? a.Bytes / 2 : 0;
                                if (server.Upload(local, a.Relative, a.Modified, n => Progress(half + (twoHops ? n / 2 : n)), ct))
                                    remoteBins.Add(server);
                                Copied(a, dst);
                                foreach (var (_, why) in server.DateProblems)
                                    if (!pp.SizeOnly) Log(L.T("Uwaga: nie ustawiono daty - plik będzie kopiowany przy każdej synchronizacji"), $"{dst} ({why})");
                                server.DateProblems.Clear();
                            }
                            catch (Exception ex) when (!ct.IsCancellationRequested)
                            {
                                Fail(L.T("Kopiowanie"), src, Reason(ex), L.T($"Kopiowanie {src}: {Reason(ex)}"));
                            }
                            finally
                            {
                                if (temp != null) TryDelete(temp);
                            }
                        }
                        else
                        {
                            var tmp = TempFor(dst);
                            try
                            {
                                var dir = Path.GetDirectoryName(dst);
                                if (dir != null) Directory.CreateDirectory(dir);
                                if (srcSide is IServerSide from)
                                {
                                    from.Download(a.Relative, tmp, Progress, ct);
                                    if (a.Modified is { } m && m != default) File.SetLastWriteTimeUtc(tmp, m);
                                }
                                else
                                {
                                    FileCopy.Copy(src, tmp, Progress, ct, a.Overwrite ? dst : null);
                                }
                                pending.Add((a, dst, tmp));
                            }
                            catch (OperationCanceledException) when (ct.IsCancellationRequested)
                            {
                                TryDelete(tmp);
                                throw;
                            }
                            catch (Exception ex)
                            {
                                TryDelete(tmp);
                                Fail(L.T("Kopiowanie"), src, Reason(ex), L.T($"Kopiowanie {src}: {Reason(ex)}"));
                                AfterFailure(ex);
                            }
                        }
                        bytesDone = before + a.Bytes;
                        itemsDone++;
                        if (pending.Count >= 100) Flush();
                    }
                }
                finally
                {
                    Flush(); // gotowe kopie lądują na miejscu także po przerwaniu
                }
                SyncVerification.AfterCopy(plan.Job, verify, result, p =>
                {
                    current = L.T($"Weryfikacja: {p}");
                    target = "";
                    Report(true);
                }, ct);

                foreach (var root in binRoots) SyncBin.Clean(root);
                if (plan.Job.Versioning)
                {
                    var jobs = ConfigService.Peek()?.SyncJobs; // z folderu wersji może korzystać także inne zadanie
                    foreach (var folder in versionSides.Select(s => SyncVersions.FolderFor(plan.Job, s.Root)).Distinct(PathUtil.Comparer))
                        foreach (var message in SyncVersions.Retain(plan.Job, folder, jobs, runStamp))
                            Log(message, folder);
                }
                foreach (var bin in remoteBins) bin.CleanBin();
                if (result.Errors.Count == errorsBefore && pp.LearnRoots.Count > 0) SyncTargets.Learn(plan.Job.Id, pp.LearnRoots);
                // Po zniknięciu folderu skan nie opisuje tego, co zsynchronizowano - wystarczy zapis wykonanych zmian (niżej).
                if (pp.StateFile != null && lost == null)
                {
                    try
                    {
                        stateSaved = SaveState(pp, ls, rs, SyncFilter.For(plan.Job), done, ct);
                    }
                    catch (Exception ex) when (!ct.IsCancellationRequested)
                    {
                        // Np. zerwane połączenie z serwerem: poprzedni stan z dopisanymi wykonanymi zmianami (niżej).
                        Fail(L.T("Zapis stanu"), "", Reason(ex), L.T($"Nie udało się zapisać stanu synchronizacji: {Reason(ex)}"));
                    }
                }
                }
                finally
                {
                    // Przerwanie, błąd albo zniknięta strona: stan sprzed przebiegu plus to, co na pewno zrobiono.
                    if (!stateSaved && pp.StateFile != null && done.Count > 0)
                    {
                        try { UpdateState(pp, done); }
                        catch (Exception ex) { Fail(L.T("Zapis stanu"), "", ex.Message, L.T($"Nie udało się zapisać stanu synchronizacji: {ex.Message}")); }
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            result.Cancelled = true;
            Log(L.T("Przerwano"), "");
        }

        current = target = "";
        if (!result.Ok)
        {
            // W trakcie licznik obejmuje też pominięte. Na koniec to, co naprawdę zrobiono: po odłączeniu dysku okno
            // pokazywało pełne paski „4001 z 4001” obok „skopiowano 300”.
            bytesDone = Math.Min(bytesDone, result.Bytes);
            itemsDone = Math.Min(itemsDone, result.Copied + result.Overwritten + result.Deleted + result.CreatedDirs);
        }
        Report(true);
        result.Duration = sw.Elapsed;
        return result;
    }

    /// <summary>Od tej wielkości plik na Windows idzie bez pamięci podręcznej systemu (<see cref="FileCopy"/>).</summary>
    public const long UnbufferedThreshold = FileCopy.UnbufferedThreshold;

    /// <summary>Kosz, który zamiast zwrócić błędy rzuca wyjątek, nie może przerwać przebiegu i zgubić dziennika.</summary>
    static IReadOnlyDictionary<string, string> Recycle(ISyncTrash trash, List<string> paths)
    {
        try { return trash.Recycle(paths); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return paths.ToDictionary(p => p, _ => ex.Message); }
    }

    static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
            }
        }
        catch { }
    }

    // =====================================================================
    // Stan synchronizacji obustronnej
    // =====================================================================

    /// <summary>Plik stanu zależy od zadania i ścieżek pary: zmiana folderów zaczyna od zera.</summary>
    static string StateFileFor(SyncJob job, SyncPair pair)
    {
        var key = Full(pair.Left) + "\n" + Full(pair.Right);
        if (OperatingSystem.IsWindows()) key = key.ToUpperInvariant();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..12].ToLowerInvariant();
        return Path.Combine(StateDir, $"{job.Id}-{hash}.state.json");
    }

    sealed record StateRow(string P, bool D, long S, long T,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool K = false);

    static Dictionary<string, Entry> LoadState(string file)
    {
        var db = new Dictionary<string, Entry>(PathUtil.Comparer);
        try
        {
            if (!File.Exists(file)) return db;
            var rows = JsonSerializer.Deserialize<List<StateRow>>(File.ReadAllText(file));
            foreach (var r in rows ?? new())
                db[r.P.Replace('/', Path.DirectorySeparatorChar)] = new Entry(r.D, r.S, new DateTime(r.T, DateTimeKind.Utc), OneSided: r.K);
        }
        catch { }
        return db;
    }

    /// <summary>
    /// Stan po synchronizacji: to, co jest takie samo po obu stronach (ponowny odczyt obu folderów). Poprzednie wpisy
    /// zostają dla tego, czego nie odczytano, i dla zmian, które się nie wykonały - inaczej następny przebieg uznałby
    /// np. nieusunięty plik za nowy i przywrócił go po drugiej stronie. False: jedna strona nagle opustoszała
    /// (odłączony dysk), więc odczytu nie bierzemy za stan.
    /// </summary>
    static bool SaveState(SyncPairPlan pp, SyncSide left, SyncSide right, SyncFilter filter, IReadOnlySet<string> done, CancellationToken ct)
    {
        SyncScanNotes leftNotes = new() { ForLocal = !right.IsRemote }, rightNotes = new() { ForLocal = !left.IsRemote };
        var (L, R) = ScanBoth(left, right, filter, leftNotes, rightNotes, ct, null);
        var old = LoadState(pp.StateFile!);
        // Zniknęła strona, na której coś było przy analizie. Pusta już wtedy (potwierdzone w oknie) to nie zniknięcie.
        bool vanished = pp.LeftHadItems && L.Count == 0 && R.Count > 0 || pp.RightHadItems && R.Count == 0 && L.Count > 0;
        if (vanished && old.Values.Any(e => !e.OneSided)) return false;
        var rows = new Dictionary<string, Entry>(PathUtil.Comparer);
        foreach (var (rel, l) in L)
        {
            if (R.TryGetValue(rel, out var r) && Same(l, r, pp.Compare)) rows[rel] = l;
        }
        var keep = new HashSet<string>(pp.Unread, PathUtil.Comparer);
        keep.UnionWith(leftNotes.Unread);
        keep.UnionWith(rightNotes.Unread);
        keep.UnionWith(pp.Actions.Where(a => a.Kind != SyncActionKind.Conflict && !done.Contains(a.Relative)).Select(a => a.Relative));
        // Zmienione albo usunięte po jednej stronie dopiero po analizie: zsynchronizowane było to, co widziała analiza.
        var links = new HashSet<string>(leftNotes.Links, PathUtil.Comparer);
        links.UnionWith(rightNotes.Links);
        foreach (var (rel, was) in pp.InSync)
        {
            if (!rows.ContainsKey(rel) && (L.ContainsKey(rel) || R.ContainsKey(rel)) && !IsAtOrUnder(links, rel)) rows[rel] = was;
        }
        foreach (var rel in pp.Kept)
        {
            if (!rows.ContainsKey(rel) && (L.ContainsKey(rel) || R.ContainsKey(rel)) && old.TryGetValue(rel, out var was))
                rows[rel] = was with { OneSided = true };
        }
        // Zrobione jest zsynchronizowane, także gdy po jednej stronie już to zmieniono albo usunięto (długi przebieg)
        // i gdy po przebiegu nie da się tego odczytać (chwilowy błąd) - tak samo zapisuje UpdateState po przerwaniu.
        var unread = new HashSet<string>(leftNotes.Unread, PathUtil.Comparer);
        unread.UnionWith(rightNotes.Unread);
        foreach (var a in pp.Actions.Where(a => a.Kind != SyncActionKind.Conflict && !a.IsDelete && done.Contains(a.Relative)))
        {
            var rel = a.Relative;
            if (!rows.ContainsKey(rel) && (IsAtOrUnder(unread, rel) || (L.ContainsKey(rel) || R.ContainsKey(rel)) && !IsAtOrUnder(links, rel)))
                rows[rel] = Written(a);
        }
        foreach (var (rel, was) in old)
        {
            if (!rows.ContainsKey(rel) && IsAtOrUnder(keep, rel)) rows[rel] = was;
        }
        WriteState(pp.StateFile!, rows);
        return true;
    }

    /// <summary>Wpis stanu dla wykonanej kopii albo utworzonego folderu (bez czytania z dysku).</summary>
    static Entry Written(SyncAction a) => a.IsCopy ? new Entry(false, a.Bytes, a.Modified ?? default) : new Entry(true, 0, default);

    /// <summary>Stan sprzed przebiegu z naniesionymi wykonanymi zmianami (bez czytania folderów).</summary>
    static void UpdateState(SyncPairPlan pp, IReadOnlySet<string> done)
    {
        var rows = LoadState(pp.StateFile!);
        foreach (var (rel, was) in pp.InSync) rows[rel] = was;
        var deleted = new HashSet<string>(PathUtil.Comparer);
        foreach (var a in pp.Actions.Where(a => a.Kind != SyncActionKind.Conflict && done.Contains(a.Relative)))
        {
            if (a.IsDelete) deleted.Add(a.Relative);
            else rows[a.Relative] = Written(a);
        }
        foreach (var rel in rows.Keys.Where(k => IsAtOrUnder(deleted, k)).ToList()) rows.Remove(rel);
        foreach (var rel in pp.Kept)
            if (rows.TryGetValue(rel, out var was)) rows[rel] = was with { OneSided = true };
        WriteState(pp.StateFile!, rows);
    }

    static void WriteState(string file, Dictionary<string, Entry> rows)
    {
        Directory.CreateDirectory(StateDir);
        var tmp = file + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(rows.Select(r =>
            new StateRow(r.Key.Replace(Path.DirectorySeparatorChar, '/'), r.Value.IsDir, r.Value.Size, r.Value.Modified.Ticks, r.Value.OneSided)).ToList()));
        File.Move(tmp, file, overwrite: true);
    }

    /// <summary>Usuwa pliki stanu zadania (przy usunięciu zadania).</summary>
    public static void ForgetState(SyncJob job)
    {
        try
        {
            if (!Directory.Exists(StateDir)) return;
            foreach (var f in Directory.EnumerateFiles(StateDir, job.Id + "-*.state.json")) TryDelete(f);
        }
        catch { }
    }
}
