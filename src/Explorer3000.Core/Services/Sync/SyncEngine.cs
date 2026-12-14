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

public sealed class SyncPairPlan
{
    public required SyncPair Pair { get; init; }
    public List<SyncAction> Actions { get; } = new();

    /// <summary>Błąd, przez który para nie będzie synchronizowana (np. folder nie istnieje).</summary>
    public string? Fatal { get; set; }

    /// <summary>Błąd z zabezpieczenia „pusta strona” - z panelu można go świadomie pominąć („Synchronizuj mimo to”).</summary>
    public bool Overridable { get; set; }

    /// <summary>Elementy, których nie udało się odczytać przy skanowaniu.</summary>
    public List<string> ScanErrors { get; } = new();

    /// <summary>Pominięte pliki specjalne (FIFO, gniazda, urządzenia) - pełne ścieżki. Otwarcie FIFO zawiesiłoby kopiowanie.</summary>
    public List<string> Skipped { get; } = new();

    /// <summary>Różnica czasu o pełną godzinę nie jest zmianą (FAT/exFAT po zmianie czasu albo opcja zadania).</summary>
    public bool HourShift { get; set; }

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

    /// <summary>Wszystkie blokady to zabezpieczenia „pusta strona”, które można świadomie pominąć.</summary>
    public bool CanOverride => Pairs.Any(p => p.Fatal != null) && Pairs.Where(p => p.Fatal != null).All(p => p.Overridable);
}

public sealed record SyncProgress(long BytesDone, long BytesTotal, int ItemsDone, int ItemsTotal, string Current, string Target = "")
{
    /// <summary>Opis pod tytułem okna: przy kopii skąd i dokąd (dwie linie), przy innych czynnościach sama ścieżka.</summary>
    public string Describe() => Target.Length > 0 ? $"Z:   {Current}\nDo: {Target}" : Current;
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

    public bool Ok => Errors.Count == 0 && !Cancelled;

    public string Summary()
    {
        var parts = new List<string>();
        if (Copied > 0) parts.Add($"skopiowano {Copied}");
        if (Overwritten > 0) parts.Add($"zaktualizowano {Overwritten}");
        if (Deleted > 0) parts.Add($"usunięto {Deleted}");
        if (CreatedDirs > 0) parts.Add($"utworzono folderów {CreatedDirs}");
        if (parts.Count == 0) parts.Add("bez zmian");
        if (Bytes > 0) parts.Add(Fmt.Size(Bytes));
        if (Conflicts > 0) parts.Add($"pominięto konfliktów {Conflicts}");
        if (Errors.Count > 0) parts.Add($"błędów {Errors.Count}");
        if (Cancelled) parts.Add("przerwano");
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
    internal static readonly TimeSpan TimeTolerance = TimeSpan.FromSeconds(2);

    public static string StateDir => Path.Combine(ConfigService.Dir, "Sync");

    /// <summary><see cref="HasExcluded"/>: folder zawiera wykluczone elementy, więc nie wolno go usunąć w całości.</summary>
    internal sealed record Entry(bool IsDir, long Size, DateTime Modified, bool HasExcluded = false);

    // =====================================================================
    // Plan
    // =====================================================================

    /// <param name="allowEmptySide">Pomiń zabezpieczenie „pusta strona” (tylko na wyraźne życzenie z panelu, nigdy z harmonogramu).</param>
    /// <param name="progress">Postęp analizy (ile plików i bajtów policzono po każdej stronie), mniej więcej co 200 ms.</param>
    public static SyncPlan Plan(SyncJob job, CancellationToken ct = default, bool allowEmptySide = false, IProgress<SyncScanProgress>? progress = null)
    {
        var plan = new SyncPlan { Job = job };
        var filter = new SyncFilter(job.Excludes);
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
            var pp = PlanPair(job, pair, filter, ct, allowEmptySide, sideProgress);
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
    /// Skan obu stron. Gdy leżą na różnych dyskach (np. SSD i dysk USB), równolegle - analiza trwa tyle, co wolniejszy
    /// dysk, a nie suma obu. Na tym samym dysku po kolei (równoległe czytanie HDD tylko by go spowolniło).
    /// </summary>
    static (Dictionary<string, Entry> L, Dictionary<string, Entry> R) ScanBoth(string left, string? right, SyncFilter filter,
        List<string> errors, CancellationToken ct, Action<ScanCounter, ScanCounter>? report, List<string>? skipped = null)
    {
        var lc = new ScanCounter();
        var rc = new ScanCounter();
        var le = new List<string>();
        var re = new List<string>();
        var ls = new List<string>();
        var rs = new List<string>();
        var empty = new Dictionary<string, Entry>(PathUtil.Comparer);
        Dictionary<string, Entry> L, R;
        bool parallel = right != null && !PathUtil.Comparer.Equals(MountOf(left), MountOf(right));

        if (report == null && !parallel)
        {
            L = Scan(left, filter, le, ct, lc, ls);
            R = right != null ? Scan(right, filter, re, ct, rc, rs) : empty;
        }
        else
        {
            Task<Dictionary<string, Entry>> lt, rt;
            if (parallel)
            {
                lt = Task.Run(() => Scan(left, filter, le, ct, lc, ls));
                rt = Task.Run(() => Scan(right!, filter, re, ct, rc, rs));
            }
            else
            {
                lt = Task.Run(() => Scan(left, filter, le, ct, lc, ls));
                rt = lt.ContinueWith(_ => right != null ? Scan(right, filter, re, ct, rc, rs) : empty, ct,
                    TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
            }
            var both = Task.WhenAll(lt, rt);
            while (!((IAsyncResult)both).AsyncWaitHandle.WaitOne(200)) report?.Invoke(lc, rc);
            if (lt.IsCanceled || rt.IsCanceled) ct.ThrowIfCancellationRequested();
            L = lt.GetAwaiter().GetResult();
            R = rt.GetAwaiter().GetResult();
            report?.Invoke(lc, rc);
        }
        errors.AddRange(le);
        errors.AddRange(re);
        skipped?.AddRange(ls);
        skipped?.AddRange(rs);
        return (L, R);
    }

    /// <summary>Punkt montowania (dysk), na którym leży ścieżka: najdłuższy pasujący korzeń z listy dysków.</summary>
    static string MountOf(string path)
    {
        try
        {
            string best = Path.GetPathRoot(path) ?? "";
            foreach (var d in DriveInfo.GetDrives())
            {
                var n = d.Name;
                if (n.Length > best.Length && PathUtil.IsSameOrInside(path, n)) best = n;
            }
            return best;
        }
        catch
        {
            return Path.GetPathRoot(path) ?? "";
        }
    }

    static SyncPairPlan PlanPair(SyncJob job, SyncPair pair, SyncFilter filter, CancellationToken ct, bool allowEmptySide,
        Action<ScanCounter, ScanCounter>? report)
    {
        var pp = new SyncPairPlan { Pair = pair, StateFile = job.Mode == SyncMode.TwoWay ? StateFileFor(job, pair) : null };
        string left = Full(pair.Left), right = Full(pair.Right);

        if (left.Length == 0 || right.Length == 0)
        {
            pp.Fatal = "Para folderów jest niepełna.";
            return pp;
        }
        if (PathUtil.IsSameOrInside(left, right) || PathUtil.IsSameOrInside(right, left))
        {
            pp.Fatal = $"Foldery leżą jeden w drugim: {left} ↔ {right}";
            return pp;
        }
        if (!Directory.Exists(left))
        {
            pp.Fatal = $"Folder nie istnieje: {left}";
            return pp;
        }
        bool rightExists = Directory.Exists(right);
        if (!rightExists && job.Mode == SyncMode.TwoWay)
        {
            pp.Fatal = $"Folder nie istnieje: {right}";
            return pp;
        }
        if (!rightExists && !CanCreate(right))
        {
            pp.Fatal = $"Nie da się utworzyć folderu docelowego (dysk odłączony?): {right}";
            return pp;
        }

        var (L, R) = ScanBoth(left, rightExists ? right : null, filter, pp.ScanErrors, ct, report, pp.Skipped);
        pp.ScannedFiles = L.Values.Count(e => !e.IsDir) + R.Values.Count(e => !e.IsDir);
        pp.HourShift = job.IgnoreHourShift || FileSystems.IsFat(left) || FileSystems.IsFat(right);

        switch (job.Mode)
        {
            case SyncMode.Mirror:
                if (L.Count == 0 && R.Count > 0 && !allowEmptySide)
                {
                    pp.Fatal = $"Folder źródłowy jest pusty, a cel nie - synchronizacja usunęłaby wszystko z celu (odłączony dysk?). Pominięto: {left}";
                    pp.Overridable = true;
                    return pp;
                }
                PlanOneWay(pp, L, R, mirror: true);
                break;
            case SyncMode.Update:
                PlanOneWay(pp, L, R, mirror: false);
                break;
            case SyncMode.Merge:
                // Obustronna bez stanu: nic nie wygląda na usunięte, więc wszystko, czego brakuje, jest kopiowane.
                // Niczego nie usuwa, więc zabezpieczenie „pusta strona” nie jest potrzebne.
                PlanTwoWay(pp, L, R, new Dictionary<string, Entry>(PathUtil.Comparer));
                break;
            default:
                var db = LoadState(pp.StateFile!);
                if (db.Count > 0 && (L.Count == 0) != (R.Count == 0) && !allowEmptySide)
                {
                    pp.Fatal = $"Folder jest pusty, a przy poprzedniej synchronizacji nie był (odłączony dysk?) - synchronizacja usunęłaby wszystko po drugiej stronie. Pominięto: {(L.Count == 0 ? left : right)}";
                    pp.Overridable = true;
                    return pp;
                }
                PlanTwoWay(pp, L, R, db);
                break;
        }

        if (!OperatingSystem.IsWindows())
        {
            bool twoWay = job.Mode is SyncMode.TwoWay or SyncMode.Merge;
            MarkCaseClashes(pp, L, R, rightCaseInsensitive: !FileSystems.IsCaseSensitive(ExistingDir(right)),
                leftCaseInsensitive: twoWay && !FileSystems.IsCaseSensitive(left));
        }

        // Data do podglądu: kopia/folder - ze źródła, usunięcie - z usuwanego, konflikt - z lewej.
        for (int i = 0; i < pp.Actions.Count; i++)
        {
            var a = pp.Actions[i];
            var side = a.Kind switch
            {
                SyncActionKind.CopyToRight or SyncActionKind.CreateDirRight or SyncActionKind.DeleteLeft => L,
                SyncActionKind.CopyToLeft or SyncActionKind.CreateDirLeft or SyncActionKind.DeleteRight => R,
                _ => L.ContainsKey(a.Relative) ? L : R,
            };
            if (side.TryGetValue(a.Relative, out var e) && e.Modified != default)
                pp.Actions[i] = a with { Modified = e.Modified };
        }
        return pp;
    }

    /// <summary>
    /// Linux: dwie nazwy różniące się tylko wielkością liter (np. „Raport.pdf” i „raport.pdf”) trafiłyby na dysku bez
    /// rozróżniania (FAT/exFAT) do jednego pliku - każda synchronizacja kopiowałaby od nowa. Takie nazwy (z zawartością
    /// folderów) zamiast kopii dostają konflikt z wyjaśnieniem.
    /// </summary>
    static void MarkCaseClashes(SyncPairPlan pp, Dictionary<string, Entry> L, Dictionary<string, Entry> R,
        bool rightCaseInsensitive, bool leftCaseInsensitive)
    {
        var clashes = new HashSet<string>(StringComparer.Ordinal);
        if (rightCaseInsensitive) AddClashes(L, clashes);
        if (leftCaseInsensitive) AddClashes(R, clashes);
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
            var e = L.GetValueOrDefault(c) ?? R.GetValueOrDefault(c);
            pp.Actions.Add(new SyncAction(SyncActionKind.Conflict, c, e?.IsDir ?? false, 0, false,
                "nazwy różnią się tylko wielkością liter, a druga strona jej nie rozróżnia (np. FAT/exFAT) - zmień nazwę jednej z nich"));
        }
    }

    static void AddClashes(Dictionary<string, Entry> side, HashSet<string> clashes)
    {
        foreach (var g in side.Keys.GroupBy(k => k, StringComparer.OrdinalIgnoreCase))
        {
            if (g.Skip(1).Any()) clashes.UnionWith(g);
        }
    }

    /// <summary>Folder albo jego najbliższy istniejący przodek (folder docelowy może jeszcze nie istnieć).</summary>
    static string ExistingDir(string dir)
    {
        for (var d = dir; !string.IsNullOrEmpty(d); d = Path.GetDirectoryName(d))
        {
            if (Directory.Exists(d)) return d;
        }
        return dir;
    }

    static string Full(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        try { return PathUtil.Normalize(Path.GetFullPath(Environment.ExpandEnvironmentVariables(path.Trim()))); }
        catch { return ""; }
    }

    /// <summary>Folder można utworzyć, gdy istnieje któryś z jego przodków poza samym korzeniem dysku - albo korzeń, gdy dysk jest podłączony.</summary>
    static bool CanCreate(string dir)
    {
        var root = Path.GetPathRoot(dir);
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return false;
        return true;
    }

    // ---------------------------------------------------------------------

    static void PlanOneWay(SyncPairPlan pp, Dictionary<string, Entry> L, Dictionary<string, Entry> R, bool mirror)
    {
        string? rightDeletedUnder = null; // folder po prawej usuwany w całości - jego zawartość znika razem z nim
        foreach (var rel in Union(L, R))
        {
            if (rightDeletedUnder != null && !IsUnder(rel, rightDeletedUnder)) rightDeletedUnder = null;

            L.TryGetValue(rel, out var l);
            R.TryGetValue(rel, out var r);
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
                pp.Actions.Add(new SyncAction(SyncActionKind.DeleteRight, rel, r.IsDir, r.IsDir ? SizeUnder(R, rel) : r.Size, false));
                if (r.IsDir) rightDeletedUnder = rel;
            }
            else if (l != null && r != null)
            {
                if (l.IsDir && r.IsDir) continue;
                if (l.IsDir != r.IsDir)
                {
                    if (!mirror || r.HasExcluded)
                    {
                        pp.Actions.Add(new SyncAction(SyncActionKind.Conflict, rel, l.IsDir, 0, false, "plik po jednej stronie, folder po drugiej"));
                        continue;
                    }
                    pp.Actions.Add(new SyncAction(SyncActionKind.DeleteRight, rel, r.IsDir, r.IsDir ? SizeUnder(R, rel) : r.Size, false));
                    if (r.IsDir) rightDeletedUnder = rel;
                    pp.Actions.Add(l.IsDir
                        ? new SyncAction(SyncActionKind.CreateDirRight, rel, true, 0, false)
                        : new SyncAction(SyncActionKind.CopyToRight, rel, false, l.Size, false));
                    continue;
                }
                if (Same(l, r, pp.HourShift)) continue;
                if (mirror || l.Modified > r.Modified + TimeTolerance)
                    pp.Actions.Add(new SyncAction(SyncActionKind.CopyToRight, rel, false, l.Size, true));
            }
        }
    }

    static void PlanTwoWay(SyncPairPlan pp, Dictionary<string, Entry> L, Dictionary<string, Entry> R, Dictionary<string, Entry> db)
    {
        string? skipUnder = null; // folder usuwany w całości - jego zawartość pomijamy
        foreach (var rel in Union(L, R))
        {
            if (skipUnder != null && IsUnder(rel, skipUnder)) continue;
            skipUnder = null;

            L.TryGetValue(rel, out var l);
            R.TryGetValue(rel, out var r);
            db.TryGetValue(rel, out var d);

            if (l != null && r != null)
            {
                if (l.IsDir && r.IsDir) continue;
                if (l.IsDir != r.IsDir)
                {
                    pp.Actions.Add(new SyncAction(SyncActionKind.Conflict, rel, false, 0, false, "plik po jednej stronie, folder po drugiej"));
                    if (l.IsDir || r.IsDir) skipUnder = rel;
                    continue;
                }
                if (Same(l, r, pp.HourShift)) continue;
                bool chL = d == null || !Same(l, d, pp.HourShift);
                bool chR = d == null || !Same(r, d, pp.HourShift);
                bool leftWins = chL && !chR || chL == chR && l.Modified >= r.Modified;
                if (chL && chR && Math.Abs((l.Modified - r.Modified).TotalSeconds) <= TimeTolerance.TotalSeconds)
                {
                    // Ten sam czas, inny rozmiar - nie wiadomo, która wersja jest nowsza.
                    pp.Actions.Add(new SyncAction(SyncActionKind.Conflict, rel, false, 0, false, "zmieniony po obu stronach w tym samym czasie"));
                    continue;
                }
                pp.Actions.Add(leftWins
                    ? new SyncAction(SyncActionKind.CopyToRight, rel, false, l.Size, true, chL && chR ? "zmieniony po obu stronach - wygrywa nowszy" : null)
                    : new SyncAction(SyncActionKind.CopyToLeft, rel, false, r.Size, true, chL && chR ? "zmieniony po obu stronach - wygrywa nowszy" : null));
                continue;
            }

            // Tylko po jednej stronie.
            bool onLeft = l != null;
            var e = (l ?? r)!;
            var side = onLeft ? L : R;
            bool wasSynced = d != null && d.IsDir == e.IsDir;
            bool deletedOnOther = wasSynced && (e.IsDir ? Unchanged(side, db, rel, pp.HourShift) : Same(e, d!, pp.HourShift));

            if (deletedOnOther && e.IsDir && e.HasExcluded)
                continue; // folder z wykluczoną zawartością zostaje; jego niewykluczona zawartość usuwa się pojedynczo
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
                    wasSynced ? "zmieniony po jednej stronie, usunięty po drugiej - zmiana wygrywa" : null));
            }
        }
    }

    /// <summary>Folder i cała jego zawartość wyglądają tak, jak przy ostatniej synchronizacji (nic nowego ani zmienionego).</summary>
    static bool Unchanged(Dictionary<string, Entry> side, Dictionary<string, Entry> db, string dir, bool hourShift)
    {
        foreach (var (rel, e) in side)
        {
            if (!IsUnder(rel, dir)) continue;
            if (!db.TryGetValue(rel, out var d) || d.IsDir != e.IsDir || !e.IsDir && !Same(e, d, hourShift)) return false;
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

    /// <param name="hourShift">Różnica o pełną godzinę (± tolerancja) to ten sam plik: FAT/exFAT trzyma czas lokalny,
    /// więc po zmianie czasu letniego albo na komputerze w innej strefie wszystkie pliki wyglądają na przesunięte.</param>
    static bool Same(Entry a, Entry b, bool hourShift)
    {
        if (a.IsDir != b.IsDir) return false;
        if (a.IsDir) return true;
        if (a.Size != b.Size) return false;
        var diff = (a.Modified - b.Modified).Duration();
        return diff <= TimeTolerance || hourShift && (diff - TimeSpan.FromHours(1)).Duration() <= TimeTolerance;
    }

    // =====================================================================
    // Skanowanie
    // =====================================================================

    static Dictionary<string, Entry> Scan(string root, SyncFilter filter, List<string> errors, CancellationToken ct, ScanCounter? counter = null,
        List<string>? skipped = null)
    {
        var result = new Dictionary<string, Entry>(PathUtil.Comparer);
        var protectedDirs = new HashSet<string>(PathUtil.Comparer);
        var opts = new EnumerationOptions { IgnoreInaccessible = false, AttributesToSkip = 0, RecurseSubdirectories = false, ReturnSpecialDirectories = false };
        var stack = new Stack<(DirectoryInfo Dir, string Rel)>();
        stack.Push((new DirectoryInfo(root), ""));
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (dir, prefix) = stack.Pop();
            if (counter != null) counter.Current = dir.FullName;
            IEnumerable<FileSystemInfo> items;
            try
            {
                items = dir.EnumerateFileSystemInfos("*", opts).ToList();
            }
            catch (Exception ex)
            {
                errors.Add($"{dir.FullName}: {ex.Message}");
                continue;
            }
            foreach (var item in items)
            {
                try
                {
                    // Dowiązania i junctiony pomijamy (jak FFS „Symlinks: Exclude”). Pliki chmurowe (OneDrive, iCloud)
                    // też mają ReparsePoint, ale nie mają celu dowiązania - te kopiujemy.
                    if ((item.Attributes & FileAttributes.ReparsePoint) != 0 && item.LinkTarget != null) continue;
                    if (item.Name.EndsWith(TempSuffix, StringComparison.OrdinalIgnoreCase)) continue;
                    bool isDir = item is DirectoryInfo;
                    // Kosz synchronizacji w folderze pary nie jest częścią synchronizowanych danych.
                    if (isDir && prefix.Length == 0 && item.Name.Equals(SyncBin.Name, StringComparison.OrdinalIgnoreCase)) continue;
                    // FIFO, gniazda i urządzenia (Linux) mają rozmiar 0 - tylko te sprawdzamy stat-em. Otwarcie FIFO
                    // przy kopiowaniu czekałoby w nieskończoność na drugą stronę potoku.
                    if (!isDir && UnixNative.Supported && ((FileInfo)item).Length == 0 &&
                        UnixNative.Stat(item.FullName, follow: false, out var st) && st.IsSpecial)
                    {
                        skipped?.Add(item.FullName);
                        continue;
                    }
                    var rel = prefix.Length == 0 ? item.Name : prefix + Path.DirectorySeparatorChar + item.Name;
                    if (filter.IsExcluded(rel, isDir))
                    {
                        if (prefix.Length > 0) protectedDirs.Add(prefix);
                        continue;
                    }
                    if (isDir)
                    {
                        result[rel] = new Entry(true, 0, default);
                        stack.Push(((DirectoryInfo)item, rel));
                    }
                    else
                    {
                        var fi = (FileInfo)item;
                        result[rel] = new Entry(false, fi.Length, fi.LastWriteTimeUtc);
                        counter?.Add(fi.Length);
                    }
                }
                catch (Exception ex)
                {
                    errors.Add($"{item.FullName}: {ex.Message}");
                }
            }
        }

        // Folder z wykluczoną zawartością (i każdy jego przodek) jest chroniony przed usunięciem w całości.
        foreach (var dir in protectedDirs)
        {
            for (var d = dir; d.Length > 0; d = Path.GetDirectoryName(d) ?? "")
            {
                if (!result.TryGetValue(d, out var e) || e.HasExcluded) break;
                result[d] = e with { HasExcluded = true };
            }
        }
        return result;
    }

    // =====================================================================
    // Wykonanie
    // =====================================================================

    /// <summary>Wykonuje plan. Błędy pojedynczych plików nie przerywają reszty.</summary>
    public static SyncResult Execute(SyncPlan plan, ISyncTrash trash, IProgress<SyncProgress>? progress = null, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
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

        foreach (var fatal in plan.Fatals) Fail("Wstrzymano", "", fatal, fatal);

        try
        {
            foreach (var pp in plan.Pairs)
            {
                if (pp.Fatal != null) continue;
                result.Conflicts += pp.Actions.Count(a => a.Kind == SyncActionKind.Conflict);
                foreach (var se in pp.ScanErrors) Fail("Odczyt", "", se, "Odczyt: " + se);

                foreach (var s in pp.Skipped) Log("Pominięto (plik specjalny: FIFO, gniazdo lub urządzenie)", s);

                string left = Full(pp.Pair.Left), right = Full(pp.Pair.Right);
                string RootOf(SyncAction a, bool target) =>
                    (a.Kind is SyncActionKind.CopyToRight or SyncActionKind.CreateDirRight or SyncActionKind.DeleteRight) == target ? right : left;
                string PathOf(SyncAction a, bool target) => Path.Combine(RootOf(a, target), a.Relative);
                // PathOf(a, true): miejsce, które zmieniamy; PathOf(a, false): źródło kopii.

                // Kosz systemu odmówił (np. dysk bez prawa zapisu w katalogu głównym): kosz synchronizacji w folderze pary.
                var binRoots = new HashSet<string>(PathUtil.Comparer);
                string? ToBin(SyncAction a, string trashError, out string? error)
                {
                    var root = RootOf(a, true);
                    try
                    {
                        var moved = SyncBin.Move(root, a.Relative);
                        binRoots.Add(root);
                        error = null;
                        return moved;
                    }
                    catch (Exception ex)
                    {
                        error = $"{trashError}; kosz synchronizacji ({SyncBin.Name}): {ex.Message}";
                        return null;
                    }
                }

                if (pp.Actions.Any(a => a.Kind is SyncActionKind.CopyToRight or SyncActionKind.CreateDirRight))
                    Directory.CreateDirectory(right);

                // 1. Usunięcia (do kosza, partiami).
                var deletes = pp.Actions.Where(a => a.IsDelete).ToList();
                foreach (var chunk in deletes.Chunk(200))
                {
                    ct.ThrowIfCancellationRequested();
                    var paths = chunk.Select(a => PathOf(a, true)).ToList();
                    current = paths[0];
                    target = "";
                    Report(true);
                    var errs = trash.Recycle(paths);
                    foreach (var (a, p) in chunk.Zip(paths))
                    {
                        if (errs.TryGetValue(p, out var msg))
                        {
                            if (ToBin(a, msg, out var binError) == null)
                            {
                                Fail("Usuwanie", p, binError!, $"Usuwanie {p}: {binError}");
                                continue;
                            }
                            result.Deleted++;
                            Log((a.IsDirectory ? "Usunięto folder" : "Usunięto") + $" (do {SyncBin.Name} - kosz systemu odmówił)", p, a.Bytes);
                        }
                        else
                        {
                            result.Deleted++;
                            Log(a.IsDirectory ? "Usunięto folder (do kosza)" : "Usunięto (do kosza)", p, a.Bytes);
                        }
                    }
                    itemsDone += chunk.Length;
                }

                // 2. Foldery.
                foreach (var a in pp.Actions.Where(a => a.Kind is SyncActionKind.CreateDirLeft or SyncActionKind.CreateDirRight))
                {
                    ct.ThrowIfCancellationRequested();
                    var dst = PathOf(a, true);
                    try
                    {
                        Directory.CreateDirectory(dst);
                        result.CreatedDirs++;
                        Log("Utworzono folder", dst);
                    }
                    catch (Exception ex)
                    {
                        Fail("Tworzenie folderu", dst, ex.Message, $"Folder {dst}: {ex.Message}");
                    }
                    itemsDone++;
                    Report();
                }

                // 3. Kopie: najpierw do pliku tymczasowego obok celu, potem stara wersja do kosza
                //    (partiami - kosz Windows jest wolny przy pojedynczych plikach) i podmiana.
                var pending = new List<(SyncAction A, string Dst, string Tmp)>();
                void Flush()
                {
                    if (pending.Count == 0) return;
                    var old = pending.Where(p => p.A.Overwrite && File.Exists(p.Dst)).Select(p => p.Dst).ToList();
                    var errs = old.Count > 0 ? trash.Recycle(old) : new Dictionary<string, string>();
                    foreach (var (a, dst, tmp) in pending)
                    {
                        if (errs.TryGetValue(dst, out var msg) && ToBin(a, msg, out var binError) == null)
                        {
                            TryDelete(tmp);
                            Fail("Aktualizacja", dst, "nie udało się przenieść starej wersji do kosza: " + binError,
                                $"Nie udało się przenieść starej wersji do kosza: {dst}: {binError}");
                            continue;
                        }
                        try
                        {
                            File.Move(tmp, dst, overwrite: true);
                            if (a.Overwrite) result.Overwritten++;
                            else result.Copied++;
                            result.Bytes += a.Bytes;
                            Log(a.Overwrite ? "Zaktualizowano" : "Skopiowano", dst, a.Bytes);
                        }
                        catch (Exception ex)
                        {
                            TryDelete(tmp);
                            Fail("Kopiowanie", dst, ex.Message, $"Kopiowanie {dst}: {ex.Message}");
                        }
                    }
                    pending.Clear();
                }

                try
                {
                    foreach (var a in pp.Actions.Where(a => a.IsCopy))
                    {
                        ct.ThrowIfCancellationRequested();
                        var src = PathOf(a, false);
                        var dst = PathOf(a, true);
                        var tmp = dst + TempSuffix;
                        current = src;
                        target = dst;
                        Report(true);
                        long before = bytesDone;
                        try
                        {
                            var dir = Path.GetDirectoryName(dst);
                            if (dir != null) Directory.CreateDirectory(dir);
                            CopyFile(src, tmp, n =>
                            {
                                bytesDone = before + n;
                                Report();
                            }, ct);
                            pending.Add((a, dst, tmp));
                        }
                        catch (OperationCanceledException)
                        {
                            TryDelete(tmp);
                            throw;
                        }
                        catch (Exception ex)
                        {
                            TryDelete(tmp);
                            Fail("Kopiowanie", src, ex.Message, $"Kopiowanie {src}: {ex.Message}");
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

                foreach (var root in binRoots) SyncBin.Clean(root);
                if (pp.StateFile != null) SaveState(pp.StateFile, left, right, new SyncFilter(plan.Job.Excludes), pp.HourShift, ct);
            }
        }
        catch (OperationCanceledException)
        {
            result.Cancelled = true;
            Log("Przerwano", "");
        }

        current = target = "";
        Report(true);
        result.Duration = sw.Elapsed;
        return result;
    }

    /// <summary>Od tej wielkości plik na Windows idzie bez pamięci podręcznej systemu (<see cref="UnbufferedCopy"/>).</summary>
    public const long UnbufferedThreshold = 64L * 1024 * 1024;
    /// <summary>Co ile bajtów zwykłe kopiowanie wymusza zapis na dysk (ogranicza dane czekające w pamięci).</summary>
    const long FlushEvery = 64L * 1024 * 1024;

    /// <summary>
    /// Kopia pliku. Duże pliki na Windows: <c>CopyFileEx</c> bez buforowania (jak Eksplorator i <c>robocopy /J</c>).
    /// Zwykły zapis przez pamięć podręczną przy szybkim źródle i wolnym celu (np. dysk USB) zapełnia pamięć
    /// danymi czekającymi na zapis: system co chwilę wstrzymuje kopiowanie (prędkość „falami”), a wypychane
    /// z pamięci programy trafiają do pliku stronicowania i przycina się cały komputer.
    /// </summary>
    static void CopyFile(string src, string dst, Action<long> onBytes, CancellationToken ct)
    {
        var info = new FileInfo(src);
        if (OperatingSystem.IsWindows() && info.Length >= UnbufferedThreshold)
        {
            if (UnbufferedCopy.TryCopy(src, dst, onBytes, ct)) return; // czasy i atrybuty kopiuje sam system
            TryDelete(dst); // np. plik otwarty przez inny program albo cel bez obsługi - zwykła kopia niżej
        }
        // FileShare.ReadWrite: da się skopiować plik otwarty przez inny program (np. w AppData), jeśli ten na to pozwala.
        using (var input = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan))
        using (var output = new FileStream(dst, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
        {
            if (info.Length > 0) output.SetLength(info.Length);
            var buffer = new byte[1 << 20];
            long total = 0, flushed = 0;
            int n;
            while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                output.Write(buffer, 0, n);
                total += n;
                // Duży plik: zapis na dysk co 64 MB, żeby w pamięci nie rosła kolejka danych do zapisu.
                if (total - flushed >= FlushEvery)
                {
                    output.Flush(flushToDisk: true);
                    flushed = total;
                }
                onBytes(total);
            }
            if (output.Length != total) output.SetLength(total);
        }
        File.SetLastWriteTimeUtc(dst, info.LastWriteTimeUtc);
        if (!OperatingSystem.IsWindows())
        {
            try { File.SetUnixFileMode(dst, File.GetUnixFileMode(src)); } catch { }
        }
        else
        {
            var keep = info.Attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReadOnly);
            if (keep != 0)
            {
                try { File.SetAttributes(dst, keep | FileAttributes.Archive); } catch { }
            }
        }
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

    sealed record StateRow(string P, bool D, long S, long T);

    static Dictionary<string, Entry> LoadState(string file)
    {
        var db = new Dictionary<string, Entry>(PathUtil.Comparer);
        try
        {
            if (!File.Exists(file)) return db;
            var rows = JsonSerializer.Deserialize<List<StateRow>>(File.ReadAllText(file));
            foreach (var r in rows ?? new())
                db[r.P.Replace('/', Path.DirectorySeparatorChar)] = new Entry(r.D, r.S, new DateTime(r.T, DateTimeKind.Utc));
        }
        catch { }
        return db;
    }

    /// <summary>Zapisuje to, co po synchronizacji jest takie samo po obu stronach (ponowny odczyt obu folderów).</summary>
    static void SaveState(string file, string left, string right, SyncFilter filter, bool hourShift, CancellationToken ct)
    {
        var (L, R) = ScanBoth(left, right, filter, new List<string>(), ct, null);
        var rows = new List<StateRow>();
        foreach (var (rel, l) in L)
        {
            if (R.TryGetValue(rel, out var r) && Same(l, r, hourShift))
                rows.Add(new StateRow(rel.Replace(Path.DirectorySeparatorChar, '/'), l.IsDir, l.Size, l.Modified.Ticks));
        }
        Directory.CreateDirectory(StateDir);
        var tmp = file + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(rows));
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
