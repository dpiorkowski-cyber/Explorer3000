using System.Text;
using System.Text.Json;
using Explorer3000.Models;

namespace Explorer3000.Services.Sync;

/// <summary>Wynik ostatniego uruchomienia zadania - osobny plik, żeby uruchomienie z harmonogramu nie nadpisywało konfiguracji.</summary>
public sealed class SyncStatus
{
    public DateTime LastRunUtc { get; set; }
    public bool Ok { get; set; }
    public string Summary { get; set; } = "";
    public bool Scheduled { get; set; }

    /// <summary>Ostatnie uruchomienie ręczne (z panelu) i automatyczne (z harmonogramu) - osobno, do Panelu synchronizacji.</summary>
    public DateTime? LastManualUtc { get; set; }
    public bool? LastManualOk { get; set; }
    public DateTime? LastScheduledUtc { get; set; }
    public bool? LastScheduledOk { get; set; }

    /// <summary>Kod wyniku ostatniego uruchomienia (<see cref="SyncReport.StatusWord"/>); null w statusie sprzed 1.5.</summary>
    public string? Outcome { get; set; }

    /// <summary>Ostatnie udane uruchomienie (wynik „OK”, ręczne albo z harmonogramu); null w statusie sprzed 1.5.</summary>
    public DateTime? LastSuccessUtc { get; set; }

    /// <summary>
    /// Status po nowym uruchomieniu. Data drugiego rodzaju uruchomień (ręczne / z harmonogramu) przechodzi
    /// z poprzedniego statusu; status sprzed tego podziału zna tylko ostatnie uruchomienie i jego rodzaj.
    /// </summary>
    public static SyncStatus Next(SyncStatus? prev, DateTime nowUtc, bool ok, string summary, bool scheduled, string? outcome = null)
    {
        DateTime? prevManual = prev?.LastManualUtc ?? (prev is { Scheduled: false, LastManualUtc: null, LastScheduledUtc: null } ? prev.LastRunUtc : null);
        bool? prevManualOk = prev?.LastManualOk ?? (prev is { Scheduled: false, LastManualUtc: null, LastScheduledUtc: null } ? prev.Ok : null);
        DateTime? prevAuto = prev?.LastScheduledUtc ?? (prev is { Scheduled: true, LastManualUtc: null, LastScheduledUtc: null } ? prev.LastRunUtc : null);
        bool? prevAutoOk = prev?.LastScheduledOk ?? (prev is { Scheduled: true, LastManualUtc: null, LastScheduledUtc: null } ? prev.Ok : null);
        return new SyncStatus
        {
            LastRunUtc = nowUtc,
            Ok = ok,
            Summary = summary,
            Scheduled = scheduled,
            Outcome = outcome,
            LastManualUtc = scheduled ? prevManual : nowUtc,
            LastManualOk = scheduled ? prevManualOk : ok,
            LastScheduledUtc = scheduled ? nowUtc : prevAuto,
            LastScheduledOk = scheduled ? ok : prevAutoOk,
            LastSuccessUtc = ok && outcome is null or "OK" ? nowUtc : SyncFreshness.LastSuccessUtc(prev),
        };
    }
}

/// <summary>
/// Uruchomienie zadania: blokada (to samo zadanie nie biegnie dwa razy naraz, np. z harmonogramu i z panelu),
/// plan, wykonanie, status i log. Wspólne dla panelu i trybu bez okna (<c>--sync &lt;id&gt;</c>).
/// </summary>
public static class SyncRunner
{
    public const string Flag = "--sync";

    static string StatusFile(SyncJob job) => Path.Combine(SyncEngine.StateDir, job.Id + ".status.json");
    /// <summary>Log zadania w Markdownie, najnowsze uruchomienie na górze.</summary>
    public static string LogFile(SyncJob job) => Path.Combine(SyncEngine.StateDir, job.Id + ".md");
    /// <summary>Log tekstowy sprzed 1.1 - przy pierwszym zapisie przenoszony na koniec logu <c>.md</c>.</summary>
    static string LegacyLogFile(SyncJob job) => Path.Combine(SyncEngine.StateDir, job.Id + ".log");
    static string LockFile(SyncJob job) => Path.Combine(SyncEngine.StateDir, job.Id + ".lock");
    static string ScanFile(SyncJob job) => Path.Combine(SyncEngine.StateDir, job.Id + ".scan.json");

    /// <summary>Ostatnia analiza: ile plików i ile trwała - przy następnej pasek analizy pokazuje procent i czas do końca.</summary>
    public sealed record ScanStats(long Files, double Seconds);

    public static ScanStats? LoadScanStats(SyncJob job)
    {
        try
        {
            var f = ScanFile(job);
            return File.Exists(f) ? JsonSerializer.Deserialize<ScanStats>(File.ReadAllText(f)) : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Zapamiętuje wynik analizy, o ile objęła wszystkie pary (wstrzymana para dałaby zaniżoną liczbę).</summary>
    public static void SaveScanStats(SyncJob job, SyncPlan plan)
    {
        if (plan.Pairs.Any(p => p.Fatal != null) || plan.ScannedFiles == 0) return;
        try
        {
            Directory.CreateDirectory(SyncEngine.StateDir);
            File.WriteAllText(ScanFile(job), JsonSerializer.Serialize(new ScanStats(plan.ScannedFiles, plan.ScanTime.TotalSeconds)));
        }
        catch { }
    }

    /// <summary>
    /// Postęp analizy względem poprzedniej: ułamek (najwyżej 0,99 - liczba plików mogła urosnąć) i szacowany czas
    /// do końca (od 3 s analizy). Null, gdy nie ma poprzedniej analizy.
    /// </summary>
    public static (double Fraction, TimeSpan? Remaining)? ScanEstimate(ScanStats? last, long filesSoFar, TimeSpan elapsed)
    {
        if (last == null || last.Files <= 0) return null;
        double f = Math.Clamp((double)filesSoFar / last.Files, 0, 0.99);
        TimeSpan? rem = null;
        if (elapsed.TotalSeconds >= 3 && f > 0.01)
            rem = TimeSpan.FromSeconds(Math.Ceiling(elapsed.TotalSeconds * (1 - f) / f));
        return (f, rem);
    }

    /// <summary>Blokada zadania; null, gdy zadanie już trwa (w tym albo innym procesie).</summary>
    public static IDisposable? TryLock(SyncJob job)
    {
        try
        {
            Directory.CreateDirectory(SyncEngine.StateDir);
            return new FileStream(LockFile(job), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>
    /// Zapis wyniku okna edycji. Zadanie rozpoznawane po identyfikatorze (obiekt na liście mógł zostać podmieniony).
    /// False = zadanie usunięto w czasie edycji i nic nie zapisano; dodać je z powrotem można z <paramref name="isNew"/>.
    /// </summary>
    public static bool Store(IList<SyncJob> jobs, SyncJob result, bool isNew)
    {
        int i = 0;
        while (i < jobs.Count && !jobs[i].Id.Equals(result.Id, StringComparison.OrdinalIgnoreCase)) i++;
        if (i < jobs.Count) jobs[i] = result;
        else if (isNew) jobs.Add(result);
        else return false;
        return true;
    }

    public static SyncStatus? LoadStatus(SyncJob job)
    {
        try
        {
            var f = StatusFile(job);
            return File.Exists(f) ? JsonSerializer.Deserialize<SyncStatus>(File.ReadAllText(f)) : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Zapisuje status, dopisuje raport na górę logu (log przycinany całymi uruchomieniami do ok. 1 MB)
    /// i dodaje uruchomienie do historii synchronizacji z pełnym raportem w osobnym pliku.
    /// </summary>
    public static SyncHistoryEntry Record(SyncJob job, SyncResult result, bool scheduled)
    {
        // Stan przed historią: okna obserwują plik historii (także z przebiegu harmonogramu) i od razu czytają stan.
        try
        {
            Directory.CreateDirectory(SyncEngine.StateDir);
            var status = SyncStatus.Next(LoadStatus(job), DateTime.UtcNow, result.Ok, result.Summary(), scheduled, SyncReport.StatusWord(result));
            File.WriteAllText(StatusFile(job), JsonSerializer.Serialize(status));
        }
        catch { } // brak statusu nie zmienia wyniku synchronizacji
        var entry = SyncHistory.Add(job, result, scheduled, SyncReport.Markdown(job, result, scheduled, SyncHistory.ReportEntries));
        try
        {
            var log = LogFile(job);
            var existing = File.Exists(log) ? File.ReadAllText(log) : null;
            var legacy = LegacyLogFile(job);
            if (File.Exists(legacy))
            {
                existing = (existing ?? "").TrimEnd() + "\n\n" + SyncReport.LegacySection(File.ReadAllText(legacy));
            }
            var run = SyncReport.Markdown(job, result, scheduled, SyncReport.LogEntriesInFile);
            File.WriteAllText(log, SyncReport.PrependRun(job, existing, run), new UTF8Encoding(false));
            if (File.Exists(legacy)) File.Delete(legacy);
        }
        catch { }
        return entry;
    }

    /// <summary>Log do obejrzenia (Markdown) albo null, gdy zadanie jeszcze nie biegło.</summary>
    public static string? ReadLog(SyncJob job)
    {
        try
        {
            if (File.Exists(LogFile(job))) return File.ReadAllText(LogFile(job));
            if (File.Exists(LegacyLogFile(job))) return SyncReport.LegacySection(File.ReadAllText(LegacyLogFile(job)));
        }
        catch { }
        return null;
    }

    public static bool HasLog(SyncJob job) => File.Exists(LogFile(job)) || File.Exists(LegacyLogFile(job));

    /// <summary>Pełne uruchomienie bez podglądu (harmonogram). Zwraca null, gdy zadanie już trwa.</summary>
    public static SyncResult? RunUnattended(SyncJob job, ISyncTrash trash, CancellationToken ct = default)
    {
        using var lk = TryLock(job);
        if (lk == null) return null;
        SyncResult result;
        if (job.IsFolders && SyncFreshness.NeedsFirstPreview(LoadStatus(job)))
        {
            // 4.3: pierwszy przebieg tylko z okna, z listą zmian - harmonogram czeka (wynik „wstrzymano”).
            result = new SyncResult();
            result.SafetyMessages.Add(SyncFreshness.FirstPreviewMessage);
            result.Errors.Add(SyncFreshness.FirstPreviewMessage);
            result.Log.Add(new SyncLogItem(DateTime.Now, L.T("Wstrzymano (zabezpieczenie)"), "", 0, SyncFreshness.FirstPreviewMessage));
            Record(job, result, scheduled: true);
            return result;
        }
        // D35: polecenie „przed” (np. zatrzymanie usługi, zrzut bazy) - błąd wstrzymuje przebieg, bez „po”.
        var hookLog = new List<SyncLogItem>();
        if (SyncHooks.RunBefore(job, hookLog, ct) is { } held)
        {
            Record(job, held, scheduled: true);
            return held;
        }
        BtrfsSourceSnapshot? snap = null;
        try
        {
            if (!job.IsFolders) result = SyncBackups.Run(job, ct, scheduled: true); // E5-E7: kopie innego rodzaju
            else
            {
                var run = job;
                if (job.SnapshotSource) (snap, run) = BtrfsSourceSnapshot.Take(job, ct); // E5: spójne źródło
                var plan = SyncEngine.Plan(run, SyncPlanOptions.Unattended, ct);
                SaveScanStats(job, plan);
                result = SyncEngine.Execute(plan, trash, null, ct);
            }
        }
        catch (OperationCanceledException)
        {
            result = new SyncResult { Cancelled = true };
        }
        catch (Exception ex)
        {
            result = new SyncResult();
            result.Errors.Add(ex.Message);
        }
        if (snap?.Release() is { } leftover) result.Errors.Add(leftover);
        SyncHooks.RunAfter(job, result, hookLog);
        Record(job, result, scheduled: true);
        return result;
    }

    /// <summary>Usuwa wszystko, co program zapisał o zadaniu (stan, status, log) - przy usunięciu zadania.</summary>
    public static void Forget(SyncJob job)
    {
        SyncEngine.ForgetState(job);
        SyncTargets.ForgetLearned(job.Id);
        foreach (var f in new[] { StatusFile(job), LogFile(job), LegacyLogFile(job), ScanFile(job), ResticBackup.KnownFile(job), AppBackup.StateFile(job) })
        {
            try { if (File.Exists(f)) File.Delete(f); } catch { }
        }
    }

    public static string ModeName(SyncMode mode) => mode switch
    {
        SyncMode.TwoWay => L.T("obustronna"),
        SyncMode.Mirror => L.T("lustrzana"),
        SyncMode.Merge => L.T("scalanie"),
        _ => L.T("uaktualnij"),
    };

    /// <summary>Kolejność trybów w kreatorze.</summary>
    public static readonly SyncMode[] Modes = { SyncMode.Mirror, SyncMode.TwoWay, SyncMode.Merge, SyncMode.Update };

    /// <summary>Opis pod tytułem okna: tryb i pary folderów ze strzałką trybu (obustronna w obie strony).</summary>
    public static string PairsText(SyncJob job) =>
        $"{ModeName(job.Mode)}: " + string.Join(", ", job.Pairs.Select(p => $"{p.Left} {PairArrow(job.Mode)} {p.Right}"));

    public static string ModeGlyph(SyncMode mode) => mode switch
    {
        SyncMode.TwoWay => "⇄",
        SyncMode.Merge => "⇉",
        SyncMode.Update => "↗",
        _ => "→",
    };

    /// <summary>Strzałka między folderami pary w podpowiedziach: ⇄ gdy pliki płyną w obie strony, inaczej →.</summary>
    public static string PairArrow(SyncMode mode) => mode is SyncMode.TwoWay or SyncMode.Merge ? "⇄" : "→";

    public static string ModeTitle(SyncMode mode) => mode switch
    {
        SyncMode.TwoWay => L.T("Obustronna"),
        SyncMode.Merge => L.T("Scalanie"),
        SyncMode.Update => L.T("Uaktualnij"),
        _ => L.T("Lustrzana"),
    } + "  " + ModeGlyph(mode);

    /// <summary>Nagłówek zwiniętej sekcji „Filtry” w oknie zadania, np. „8 wykluczeń · uwzględnij: wszystko”.</summary>
    public static string FiltersSummary(int excludes, int includes) =>
        (excludes == 0 ? L.T("bez wykluczeń") : L.T($"wykluczenia: {excludes}")) + " · " +
        (includes == 0 ? L.T("uwzględnij: wszystko") : L.T($"uwzględnij: {includes}"));

    /// <summary>Nagłówek zwiniętej sekcji „Usuwanie i porównanie”, np. „do kosza” albo „do folderu wersji, 30 dni”.</summary>
    /// <param name="gfs">Opis retencji „dzienne / tygodniowe / miesięczne”, gdy wybrana (zamiast liczby dni).</param>
    public static string OptionsSummary(bool versioning, string keepDays, bool hourShift, string? maxDeletePercent = null, string? gfs = null)
    {
        var s = !versioning ? L.T("usunięte i zastąpione do kosza")
            : gfs != null ? L.T($"do folderu wersji, {gfs}")
            : keepDays.Trim() == "0" ? L.T("do folderu wersji, bez limitu")
            : L.T($"do folderu wersji, {keepDays.Trim()} dni");
        if (maxDeletePercent != null)
            s += " · " + (maxDeletePercent.Trim() == "0" ? L.T("bez limitu usuwania") : L.T($"limit usuwania {maxDeletePercent.Trim()}%"));
        return hourShift ? s + " · " + L.T("godzina różnicy = ten sam plik") : s;
    }

    /// <summary>Limit rozmiaru wersji z pola okna zadania: GB (kropka albo przecinek) → MB. Null = niepoprawny.</summary>
    public static long? ParseVersionsGb(string? text)
    {
        var t = (text ?? "").Trim().Replace(',', '.');
        if (t.Length == 0) return 0;
        return double.TryParse(t, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var gb) && gb >= 0 && gb < 1e7
            ? (long)Math.Round(gb * 1024) : null;
    }

    /// <summary>Limit usuwania z pola okna zadania: liczba 0-100. Null = niepoprawna.</summary>
    public static int? ParseDeletePercent(string? text) =>
        int.TryParse((text ?? "").Trim().TrimEnd('%').Trim(), out var v) && v is >= 0 and <= 100 ? v : null;

    /// <summary>Pytanie o oznaczenie folderów celu (po pierwszej udanej synchronizacji z okna).</summary>
    public static string MarkQuestion(IEnumerable<string> roots) =>
        L.T("Oznaczyć folder docelowy jako cel tego zadania?") + "\n\n" + string.Join("\n", roots.Select(r => "• " + r)) + "\n\n" +
        L.F("W folderze powstanie mały plik {0} (identyfikator, nazwa zadania i data - bez haseł). Przed każdą synchronizacją program sprawdzi, czy znacznik jest na miejscu. Gdy dysk nie jest podłączony albo zamontowany (a w jego miejscu jest pusty folder na dysku systemowym) albo podłączono inny dysk, synchronizacja zostanie wstrzymana, zamiast kopiować wszystko w złe miejsce i zapychać dysk systemowy.", SyncTargets.MarkerName); // L.F: stała w $"" dałaby napis bez klucza

    public static string ModeDescription(SyncMode mode) => mode switch
    {
        SyncMode.TwoWay => L.T("Zmiany z obu stron trafiają na drugą stronę. Usunięcie po jednej stronie usuwa plik po drugiej. Gdy plik zmienił się po obu stronach, wygrywa nowszy."),
        SyncMode.Mirror => L.T("Prawy folder staje się dokładną kopią lewego. Pliki, których nie ma po lewej, są usuwane z prawego."),
        SyncMode.Merge => L.T("Oba foldery dostają pliki z drugiej strony, których im brakuje. Gdy plik różni się po obu stronach, wygrywa nowszy. Nic nie jest usuwane: plik skasowany po jednej stronie wraca z drugiej."),
        _ => L.T("Nowe i nowsze pliki z lewego folderu trafiają do prawego. Nic nie jest usuwane."),
    };

    /// <summary>„Pokaż folder” z panelu: ścieżka z separatorem na końcu (= sam folder, bez zaznaczania).</summary>
    public static string FolderTarget(string folder) =>
        RemotePath.IsRemote(folder.Trim())
            ? folder.Trim().TrimEnd('/') + "/"
            : folder.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

    /// <summary>Folder na dysku musi istnieć; folder na serwerze sprawdzi dopiero panel (bez łączenia przy menu).</summary>
    public static bool CanShowFolder(string folder) =>
        RclonePath.IsRclone(folder) ? false // panel plików nie przegląda remote rclone (zamontuj go w „Chmura”)
        : RemotePath.IsRemote(folder.Trim()) ? RemotePath.TryParse(folder.Trim(), out _) : Directory.Exists(folder);

    /// <summary>
    /// Sprawdzenie par z okna zadania: pełne ścieżki albo adresy serwera, foldery nie leżą jeden w drugim, lewy folder
    /// na dysku istnieje (na serwerze sprawdza dopiero analiza - bez łączenia przy zapisie). Null = w porządku.
    /// </summary>
    public static string? PairsError(IReadOnlyList<SyncPair> pairs, string fullPathHint)
    {
        static bool Valid(string p) => RclonePath.IsRclone(p) || (RemotePath.IsRemote(p) ? RemotePath.TryParse(p, out _) : Path.IsPathFullyQualified(p));
        if (pairs.Count == 0) return L.T("Podaj co najmniej jedną parę folderów.");
        if (pairs.Any(p => p.Left.Length == 0 || p.Right.Length == 0)) return L.T("Każda para potrzebuje lewego i prawego folderu.");
        if (pairs.Any(p => !Valid(p.Left) || !Valid(p.Right))) return fullPathHint;
        if (pairs.Any(p => SyncSide.Nested(SyncSide.For(p.Left), SyncSide.For(p.Right)))) return L.T("Foldery w parze nie mogą leżeć jeden w drugim.");
        var missing = pairs.FirstOrDefault(p => !SyncSide.IsServerPath(p.Left) && !Directory.Exists(p.Left));
        return missing != null ? L.T("Lewy folder nie istnieje: ") + missing.Left : null;
    }

    /// <summary>
    /// Nowe zadanie dla folderu z menu „Dodaj do synchronizacji”: lustrzana kopia do podfolderu o tej samej
    /// nazwie w pierwszym domyślnym katalogu (np. Dokumenty → D:\BACKUP\Dokumenty).
    /// </summary>
    public static SyncJob NewJobFor(string folder, IReadOnlyList<string> targets)
    {
        var name = FolderName(folder);
        var job = new SyncJob { Name = name, Mode = SyncMode.Mirror, Excludes = SyncJob.DefaultExcludes() };
        job.Pairs.Add(new SyncPair { Left = folder, Right = targets.Count > 0 ? TargetFor(folder, targets[0]) : "" });
        return job;
    }

    /// <summary>Podfolder w katalogu kopii nazwany jak folder źródłowy.</summary>
    public static string TargetFor(string folder, string targetRoot) => SyncEngine.PathIn(targetRoot, FolderName(folder));

    /// <summary>Nazwa folderu; dla korzenia dysku litera („D:\” → „D”), dla katalogu głównego serwera nazwa serwera.</summary>
    public static string FolderName(string folder)
    {
        if (RemotePath.TryParse(folder.Trim(), out var rp))
        {
            var n = rp.Path.TrimEnd('/');
            n = n[(n.LastIndexOf('/') + 1)..];
            return n.Length > 0 ? n : rp.Host;
        }
        // Na Linuksie „\\” to zwykły znak nazwy: „raporty\\” nie może dostać celu „raporty” (cudzej kopii).
        var trimmed = folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var name = Path.GetFileName(trimmed);
        if (name.Length == 0) name = trimmed.TrimEnd(':');
        return name.Length == 0 ? L.T("kopia") : name;
    }

    /// <summary>Id zadania z linii poleceń: <c>--sync abc123</c>.</summary>
    public static string? JobIdFromArgs(IReadOnlyList<string> args)
    {
        for (int i = 0; i < args.Count - 1; i++)
            if (args[i].Equals(Flag, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
        return null;
    }
}
