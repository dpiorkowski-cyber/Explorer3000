using System.Globalization;
using Explorer3000.Models;

namespace Explorer3000.Services.Sync;

/// <summary>Jedna wersja pliku: plik w folderze wersji, ścieżka względna oryginału w parze, data wersji i rozmiar.</summary>
public sealed record SyncVersion(string Path, string Relative, DateTime Stamp, long Size)
{
    /// <summary>Czas modyfikacji zawartości (wersja zachowuje czas oryginału).</summary>
    public DateTime Modified { get; init; }

    /// <summary>Czym różni się wielkością od pliku, który leży tam teraz: „większy o 5 KB”. Pusty, gdy pliku nie ma.</summary>
    public string Against(long? now) => now is not { } size ? "" : Size == size ? L.T("ten sam rozmiar")
        : Size > size ? L.T($"większy o {Fmt.Size(Size - size)}") : L.T($"mniejszy o {Fmt.Size(size - Size)}");
}

/// <summary>Dzień, w którym synchronizacja zastąpiła albo usunęła pliki folderu.</summary>
/// <param name="First">Pierwsza zmiana tego dnia.</param>
/// <param name="Files">Ile różnych plików się zmieniło.</param>
public sealed record SyncChangeDay(DateTime First, int Files)
{
    /// <summary>Minuta tuż przed zmianą, do przywrócenia stanu sprzed niej (pole godziny nie ma sekund, liczy się jej koniec).</summary>
    public DateTime Before => new DateTime(First.Year, First.Month, First.Day, First.Hour, First.Minute, 0, First.Kind).AddMinutes(-1);
}

/// <summary>
/// Jedna pozycja okna „Wersje”: folder wersji zadania i strony par, których wersje w nim leżą. Zwykle jeden folder
/// na stronę pary (<c>.explorer3000-wersje</c> w jej folderze); folder wskazany w zadaniu jest wspólny dla stron,
/// a zadanie ma w nim podfolder (przy kilku parach - z podfolderami par).
/// </summary>
public sealed class SyncVersionStore
{
    public required string Folder { get; init; }

    /// <summary>Dalsze foldery z wersjami tych samych plików (np. zapisane przed podfolderami zadań) - przeglądane razem.</summary>
    public IReadOnlyList<string> Also { get; init; } = [];

    /// <summary>Folder wersji pokazywany w oknie (gdy <see cref="Folder"/> to podfolder zadania w nim).</summary>
    public string? Base { get; init; }

    public string Shown => Base ?? Folder;

    /// <summary>Dopisek w opisie pozycji innej niż zwykła (wersje wspólne, po usuniętym zadaniu).</summary>
    public string? Note { get; init; }

    /// <summary>Gdzie odłożyć bieżący plik przed przywróceniem do podanego folderu (null - <see cref="Folder"/>).</summary>
    public Func<string, string>? Displaced { get; init; }

    /// <summary>Folder strony, której zastąpione i usunięte pliki trafiały do tego folderu wersji (pierwsza pasująca).</summary>
    public required string Root { get; init; }

    /// <summary>Lokalne foldery par używających tego folderu wersji - dozwolone miejsca przywracania.</summary>
    public required IReadOnlyList<string> Targets { get; init; }

    /// <summary>Gdzie domyślnie przywracać (patrz <see cref="SyncVersionsBrowser.Stores"/>).</summary>
    public required string DefaultTarget { get; init; }

    /// <summary>Podfoldery zadań i par, których ta pozycja nie obejmuje (przy przeglądaniu korzenia folderu wersji).</summary>
    public IReadOnlyList<string> Skip { get; init; } = [];

    /// <summary>Opis do listy w oknie: folder strony i folder wersji.</summary>
    public string Label => Note != null ? $"{Root}  ({Note})"
        : PathUtil.SamePath(Shown, Path.Combine(Root, SyncVersions.Name)) ? Root : $"{Root}  ({Shown})";
}

/// <summary>Wszystkie wersje w jednym folderze wersji, po ścieżce względnej oryginału (od najnowszej).</summary>
public sealed class SyncVersionIndex
{
    public SyncVersionIndex(SyncVersionStore store, IEnumerable<SyncVersion> versions)
    {
        Store = store;
        foreach (var g in versions.GroupBy(v => v.Relative, PathUtil.Comparer))
            Files[g.Key] = g.OrderByDescending(v => v.Stamp).ThenByDescending(v => v.Path, StringComparer.Ordinal).ToList();
    }

    public SyncVersionStore Store { get; }

    /// <summary>Ścieżka względna oryginału → wersje od najnowszej.</summary>
    public Dictionary<string, List<SyncVersion>> Files { get; } = new(PathUtil.Comparer);

    public int Count => Files.Values.Sum(v => v.Count);
    public long Bytes => Files.Values.Sum(v => v.Sum(x => x.Size));

    /// <summary>Pliki z wersjami w folderze <paramref name="folder"/> (ścieżka względna, "" = cała para) i jego podfolderach.</summary>
    public IEnumerable<string> FilesUnder(string folder) =>
        Files.Keys.Where(rel => SyncVersionsBrowser.IsUnder(rel, folder)).OrderBy(r => r, StringComparer.CurrentCultureIgnoreCase);

    /// <summary>Wszystkie wersje w folderze i podfolderach, od najnowszej.</summary>
    public IEnumerable<SyncVersion> VersionsUnder(string folder) =>
        FilesUnder(folder).SelectMany(r => Files[r]).OrderByDescending(v => v.Stamp).ThenBy(v => v.Relative, StringComparer.CurrentCultureIgnoreCase);

    /// <summary>Dni, w których coś się w folderze zmieniło, od najnowszego.</summary>
    public IReadOnlyList<SyncChangeDay> Changes(string folder) =>
        VersionsUnder(folder).GroupBy(v => v.Stamp.Date).OrderByDescending(g => g.Key)
            .Select(g => new SyncChangeDay(g.Min(v => v.Stamp), g.Select(v => v.Relative).Distinct(PathUtil.Comparer).Count())).ToList();

    /// <summary>Foldery pasujące do filtra i te, w których leżą ("" = cała para).</summary>
    public IEnumerable<string> Folders(string? text) =>
        Files.Keys.Select(k => Path.GetDirectoryName(k) ?? "").Distinct(PathUtil.Comparer)
            .Where(f => string.IsNullOrWhiteSpace(text) || f.Contains(text.Trim(), StringComparison.CurrentCultureIgnoreCase));

    /// <summary>Pliki pasujące do filtra (fragment ścieżki względnej, bez rozróżniania wielkości liter).</summary>
    public IEnumerable<string> Filter(string? text) =>
        string.IsNullOrWhiteSpace(text) ? Files.Keys : Files.Keys.Where(k => k.Contains(text.Trim(), StringComparison.CurrentCultureIgnoreCase));
}

/// <summary>Co zrobi przywrócenie stanu folderu z jednym plikiem.</summary>
public enum SyncRestoreKind
{
    /// <summary>Plik zostanie przywrócony (ze swojej wersji albo z bieżącego pliku strony z wersjami).</summary>
    Restore,
    /// <summary>W miejscu przywracania już jest ta zawartość.</summary>
    Same,
    /// <summary>Plik powstał po wybranej chwili - zostaje bez zmian.</summary>
    NotYet,
}

/// <summary>Jeden plik w podglądzie przywracania stanu folderu. <see cref="Source"/>: wersja albo bieżący plik.</summary>
public sealed record SyncRestoreItem(string Relative, SyncRestoreKind Kind, string? Source, SyncVersion? Version);

/// <summary>Podgląd przywracania stanu folderu na chwilę <see cref="At"/>.</summary>
public sealed class SyncFolderRestorePlan
{
    public required SyncVersionStore Store { get; init; }
    public required string Folder { get; init; }
    public required string Target { get; init; }
    public required DateTime At { get; init; }
    public List<SyncRestoreItem> Items { get; } = new();

    public int ToRestore => Items.Count(i => i.Kind == SyncRestoreKind.Restore);
    public int Same => Items.Count(i => i.Kind == SyncRestoreKind.Same);
    public int NotYet => Items.Count(i => i.Kind == SyncRestoreKind.NotYet);
}

/// <summary>
/// Przeglądanie i przywracanie wersji zadania (okno „Wersje”).
///
/// Znaczenie daty wersji: wersja z datą S to zawartość, która była w folderze PRZED S - synchronizacja o S ją
/// zastąpiła albo usunęła i przeniosła do folderu wersji. Dlatego stan pliku na chwilę T to najwcześniejsza
/// wersja z datą późniejszą niż T, a gdy takiej nie ma - bieżący plik. Zawartość zmieniona po T (czas modyfikacji
/// późniejszy niż T; wersje zachowują czas oryginału) w chwili T jeszcze nie istniała: taki plik zostaje bez zmian.
/// Pliki, których w chwili T nie było, a są teraz, nie są usuwane (przywracanie niczego nie kasuje).
///
/// Przywracanie nigdy nie nadpisuje po cichu: bieżący plik o innej zawartości najpierw trafia do folderu wersji
/// jako nowa wersja (z dzisiejszą datą), a wersja zostaje w folderze wersji (jest kopiowana, nie przenoszona).
/// Zapis wyłącznie w folderach stron pary i w folderze wersji; ścieżki z „..” są odrzucane.
/// Bieżący plik odłożony przy przywracaniu trafia zawsze do własnych wersji zadania.
/// </summary>
public static class SyncVersionsBrowser
{
    /// <summary>
    /// Foldery wersji zadania (tylko lokalne strony par). Domyślne miejsce przywracania: w lustrzanej i „Uaktualnij”
    /// lewy folder (źródło), bo plik przywrócony w celu następna synchronizacja i tak zastąpi; w obustronnej
    /// i scalaniu - strona, z której pochodzą wersje (synchronizacja przeniesie plik na drugą stronę).
    /// <paramref name="remote"/>: strony na serwerze (tam wersje trafiają do kosza synchronizacji).
    /// </summary>
    public static List<SyncVersionStore> Stores(SyncJob job, out List<string> remote)
    {
        remote = new();
        var stores = new List<SyncVersionStore>();
        var byFolder = new Dictionary<string, (string Root, List<string> Targets, SyncPair Pair)>(PathUtil.Comparer);
        var order = new List<string>();
        // Strona z wersjami: w lustrzanej i „Uaktualnij” zmienia się tylko prawa - ją sprawdzamy jako pierwszą.
        bool oneWay = job.Mode is SyncMode.Mirror or SyncMode.Update;
        foreach (var pair in job.Pairs)
        {
            var sides = oneWay ? new[] { pair.Right, pair.Left } : new[] { pair.Left, pair.Right };
            foreach (var side in sides)
            {
                if (string.IsNullOrWhiteSpace(side)) continue;
                if (SyncSide.IsServerPath(side))
                {
                    remote.Add(side);
                    continue;
                }
                var root = SyncSide.Normalize(side);
                if (root.Length == 0) continue;
                var folder = SyncVersions.FolderFor(job, root);
                if (!byFolder.TryGetValue(folder, out var entry))
                {
                    entry = (root, new List<string>(), pair);
                    byFolder[folder] = entry;
                    order.Add(folder);
                }
                foreach (var s in new[] { pair.Left, pair.Right })
                {
                    if (SyncSide.IsServerPath(s)) continue;
                    var r = SyncSide.Normalize(s);
                    if (r.Length > 0 && !entry.Targets.Contains(r, PathUtil.Comparer)) entry.Targets.Add(r);
                }
            }
        }
        var jobs = ConfigService.Peek()?.SyncJobs; // z folderu wersji może korzystać także inne zadanie
        bool custom = !string.IsNullOrWhiteSpace(job.VersioningFolder);
        foreach (var folder in order)
        {
            var (root, targets, pair) = byFolder[folder];
            SyncVersionStore Store(string at, SyncPair of, IReadOnlyList<string> also, IReadOnlyList<string> skip, string? note = null, Func<string, string>? displaced = null)
            {
                var left = SyncSide.IsServerPath(of.Left) ? "" : SyncSide.Normalize(of.Left);
                var side = SyncSide.IsServerPath(of.Right) || !oneWay && left.Length > 0 ? left : SyncSide.Normalize(of.Right);
                if (side.Length == 0) side = root;
                return new SyncVersionStore
                {
                    Folder = at, Also = also, Base = folder, Root = side, Targets = targets,
                    DefaultTarget = oneWay && left.Length > 0 ? left : side, Skip = skip, Note = note, Displaced = displaced,
                };
            }

            var others = jobs == null ? null : SyncVersions.Sharing(job, folder, jobs);
            bool shared = others == null || others.Count > 0; // nieznane: cudzych nie mieszamy z własnymi
            var subs = SyncVersions.SubFolders(folder);
            var jobDirs = subs.Where(SyncVersions.IsJobFolder).ToList();
            var mine = SyncVersions.JobFolders(job, folder);
            var primary = SyncVersions.UsesJobFolder(job, folder, jobs) ? SyncVersions.JobFolder(job, folder) : folder;

            // Wskazany folder: każda para osobno. Domyślny: jedna pozycja na stronę.
            var pairs = custom
                ? job.Pairs.Where(p => new[] { p.Left, p.Right }.Any(x => !string.IsNullOrWhiteSpace(x) && !SyncSide.IsServerPath(x)))
                    .DistinctBy(p => SyncVersions.PairFolderName(job, p)).ToList()
                : new List<SyncPair> { pair };
            bool multi = custom && job.Pairs.Count >= 2;
            string Own(SyncPair p) => multi ? Path.Combine(primary, SyncVersions.PairFolderName(job, p)) : primary;

            var pairNames = custom ? job.Pairs.Select(p => SyncVersions.PairFolderName(job, p)).ToHashSet(PathUtil.Comparer) : new(PathUtil.Comparer);
            var theirPairs = custom && others != null
                ? others.SelectMany(o => o.Pairs.Select(p => SyncVersions.PairFolderName(o, p))).ToHashSet(PathUtil.Comparer)
                : new(PathUtil.Comparer);
            // Korzeń folderu wersji bez podfolderów zadań i par (te mają własne pozycje albo należą do kogoś innego).
            var skip = jobDirs.Concat(subs.Where(d => pairNames.Contains(Path.GetFileName(d)) || theirPairs.Contains(Path.GetFileName(d)))).ToList();
            // Jedna para, która kiedyś miała podfolder (zadanie miało ich kilka): przeglądany osobno, ze ścieżkami bez niego.
            if (custom && !multi)
                skip.AddRange(mine.Select(d => Path.Combine(d, SyncVersions.PairFolderName(job, pairs[0]))));
            bool loose = !PathUtil.SamePath(primary, folder) && HasVersions(folder, skip);

            var extra = new List<SyncVersionStore>();
            foreach (var p in pairs)
            {
                var name = SyncVersions.PairFolderName(job, p);
                var also = new List<string>();
                foreach (var dir in mine)
                {
                    var at = multi ? Path.Combine(dir, name) : dir;
                    if (!PathUtil.SamePath(at, Own(p)) && Directory.Exists(at)) also.Add(at);
                    // Zadanie miało kiedyś kilka par.
                    if (custom && !multi && Directory.Exists(Path.Combine(dir, name))) also.Add(Path.Combine(dir, name));
                }
                var old = Path.Combine(folder, name);
                if (custom && !PathUtil.SamePath(old, Own(p)) && Directory.Exists(old))
                {
                    if (others is { } known && !known.Any(o => o.Pairs.Any(q => PathUtil.Comparer.Equals(SyncVersions.PairFolderName(o, q), name))))
                        also.Add(old);
                    else
                        extra.Add(Store(old, p, [], [], L.T($"wersje sprzed podziału na zadania: {old}"), _ => Own(p)));
                }
                if (loose && !multi && !shared) also.Add(folder);
                stores.Add(Store(Own(p), p, also, skip));
            }
            if (loose && (multi || shared))
                extra.Add(Store(folder, pair, [], skip, L.T($"wersje sprzed podziału na zadania: {folder}"),
                    target => Own(job.Pairs.FirstOrDefault(q => new[] { q.Left, q.Right }.Any(s => !SyncSide.IsServerPath(s) && PathUtil.SamePath(SyncSide.Normalize(s), target))) ?? pair)));
            // Zadanie miało kiedyś jedną parę: te wersje leżą wprost w jego podfolderze.
            var inPairs = pairNames.Select(n => Path.Combine(primary, n)).ToList();
            if (multi && HasVersions(primary, inPairs))
                extra.Add(Store(primary, pair, [], inPairs, L.T($"wersje sprzed dodania kolejnej pary: {primary}")));
            stores.AddRange(extra);

            // Po usuniętym zadaniu, które pilnowało tych samych folderów.
            if (jobs == null) continue;
            foreach (var dir in jobDirs)
            {
                if (SyncVersions.Predecessor(dir, job, jobs) is not { } rules) continue;
                var note = L.T($"po usuniętym zadaniu „{rules.Name}”: {dir}");
                var seen = new HashSet<string>(PathUtil.Comparer);
                foreach (var p in pairs)
                {
                    var sub = Path.Combine(dir, SyncVersions.PairFolderName(job, p));
                    var at = Directory.Exists(sub) ? sub : dir;
                    if (seen.Add(at)) stores.Add(Store(at, p, [], [], note, _ => Own(p)));
                }
            }
        }
        // Na początek pozycje, w których coś jest (kolejność między nimi bez zmian).
        return stores.OrderByDescending(s => s.Also.Count > 0 || HasVersions(s.Folder, s.Skip)).ToList();
    }

    /// <summary>Czy w folderze (poza pominiętymi podfolderami) jest choć jedna wersja.</summary>
    static bool HasVersions(string folder, IReadOnlyList<string> skip)
    {
        try
        {
            if (!Directory.Exists(folder)) return false;
            var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 };
            var folders = new Stack<DirectoryInfo>();
            folders.Push(new DirectoryInfo(folder));
            while (folders.Count > 0)
                foreach (var item in folders.Pop().EnumerateFileSystemInfos("*", options))
                {
                    if (SyncVersions.IsLink(item)) continue;
                    if (item is DirectoryInfo sub)
                    {
                        if (!skip.Contains(sub.FullName, PathUtil.Comparer)) folders.Push(sub);
                    }
                    else if (OriginalName(item.Name) != null) return true;
                }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return false;
    }

    /// <summary>
    /// Ścieżka względna oryginału z nazwy wersji (<c>plan.xlsx 2026-12-17 153012.xlsx</c> → <c>plan.xlsx</c>);
    /// null, gdy to nie jest wersja.
    /// </summary>
    public static string? OriginalName(string versionName)
    {
        if (SyncVersions.StampOf(versionName) is not { } stamp) return null;
        var suffix = " " + stamp.ToString("yyyy-MM-dd HHmmss", CultureInfo.InvariantCulture);
        int at = versionName.LastIndexOf(suffix, StringComparison.Ordinal);
        if (at <= 0) return null;
        var original = versionName[..at];
        // Rozszerzenie po dacie musi być rozszerzeniem oryginału (tak nazywa wersje SyncVersions.VersionName).
        return string.Equals(versionName[(at + suffix.Length)..], SyncVersions.Suffix(original), StringComparison.Ordinal) ? original : null;
    }

    /// <summary>Wszystkie wersje w folderze wersji. Pliki o innych nazwach są pomijane; nieczytelne podfoldery też.</summary>
    public static SyncVersionIndex Scan(SyncVersionStore store, CancellationToken ct = default)
    {
        var list = new List<SyncVersion>();
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 };
        foreach (var root in store.Also.Prepend(store.Folder).Distinct(PathUtil.Comparer))
        {
            if (!Directory.Exists(root)) continue;
            var folders = new Stack<DirectoryInfo>();
            folders.Push(new DirectoryInfo(root));
            var files = new List<string>();
            while (folders.Count > 0) // bez wchodzenia w dowiązania
            {
                ct.ThrowIfCancellationRequested();
                foreach (var item in folders.Pop().EnumerateFileSystemInfos("*", options))
                {
                    if (SyncVersions.IsLink(item)) continue;
                    if (item is DirectoryInfo sub && !store.Skip.Contains(sub.FullName, PathUtil.Comparer)) folders.Push(sub);
                    else if (item is DirectoryInfo) continue;
                    else files.Add(item.FullName);
                }
            }
            foreach (var path in files)
            {
                ct.ThrowIfCancellationRequested();
                if (Read(root, path) is { } version) list.Add(version);
            }
        }
        return new SyncVersionIndex(store, list);
    }

    /// <summary>Wersja z pliku w folderze wersji; null, gdy to nie wersja albo nie da się jej odczytać.</summary>
    static SyncVersion? Read(string root, string path)
    {
        var name = Path.GetFileName(path);
        if (OriginalName(name) is not { } original || SyncVersions.StampOf(name) is not { } stamp) return null;
        var dir = Path.GetDirectoryName(Path.GetRelativePath(root, path)) ?? "";
        try
        {
            var info = new FileInfo(path);
            return new SyncVersion(path, SyncVersions.Join(dir, original), stamp, info.Length) { Modified = FileDate.Local(info) };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Wersje jednego pliku, bez przeglądania całego folderu wersji.</summary>
    public static List<SyncVersion> Of(SyncVersionStore store, string relative, CancellationToken ct = default)
    {
        var list = new List<SyncVersion>();
        if (!SafeRelative(relative)) return list;
        var (dir, name) = (Path.GetDirectoryName(relative) ?? "", Path.GetFileName(relative));
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var root in store.Also.Prepend(store.Folder).Distinct(PathUtil.Comparer))
            foreach (var folder in new[] { Path.Combine(root, dir), Path.Combine(root, dir, SyncVersions.VersionPlace(name, default).Folder) }.Distinct(PathUtil.Comparer))
            {
                ct.ThrowIfCancellationRequested();
                if (!Directory.Exists(folder)) continue;
                foreach (var path in Directory.EnumerateFiles(folder, "*", options))
                    if (Read(root, path) is { } version && PathUtil.Comparer.Equals(version.Relative, relative)) list.Add(version);
            }
        return list;
    }

    /// <summary>Czy plik (ścieżka względna) leży w folderze (ścieżka względna, "" = cała para).</summary>
    public static bool IsUnder(string relative, string folder)
    {
        if (folder.Length == 0) return true;
        var f = folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return relative.StartsWith(f + Path.DirectorySeparatorChar, PathUtil.Cmp);
    }

    /// <summary>
    /// Ścieżka względna bezpieczna do połączenia z folderem pary: nie pusta (chyba że <paramref name="allowEmpty"/>),
    /// nie bezwzględna, bez „..” i „.”.
    /// </summary>
    public static bool SafeRelative(string relative, bool allowEmpty = false)
    {
        if (relative.Length == 0) return allowEmpty;
        if (Path.IsPathRooted(relative) || relative.Contains('\0')) return false;
        foreach (var part in relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            if (part is "" or "." or "..") return false;
        return true;
    }

    /// <summary>Pełna ścieżka w <paramref name="root"/>; wyjątek, gdy ścieżka względna wychodziłaby poza folder.</summary>
    internal static string Inside(string root, string relative)
    {
        if (!SafeRelative(relative)) throw new IOException(L.T($"Niepoprawna ścieżka: {relative}"));
        var full = Path.GetFullPath(Path.Combine(root, relative));
        if (!PathUtil.IsSameOrInside(full, root) || PathUtil.SamePath(full, root)) throw new IOException(L.T($"Ścieżka poza folderem: {relative}"));
        return full;
    }

    static void CheckTarget(SyncVersionStore store, string target)
    {
        if (!store.Targets.Any(t => PathUtil.SamePath(t, target)))
            throw new IOException(L.T($"Folder {target} nie należy do pary tego folderu wersji."));
    }

    static void CheckVersion(SyncVersionStore store, string path)
    {
        if (!store.Also.Prepend(store.Folder).Any(f => PathUtil.IsSameOrInside(path, f) && !PathUtil.SamePath(path, f)))
            throw new IOException(L.T($"Wersja spoza folderu wersji: {path}"));
    }

    /// <summary>Ta sama zawartość: rozmiar i czas modyfikacji (z tolerancją 2 s jak w synchronizacji).</summary>
    static bool SameFile(string a, string b)
    {
        var x = new FileInfo(a);
        var y = new FileInfo(b);
        return x.Exists && y.Exists && x.Length == y.Length && (FileDate.Utc(x) - FileDate.Utc(y)).Duration() <= SyncEngine.TimeTolerance;
    }

    /// <summary>
    /// Przywraca wersję w miejsce oryginału w <paramref name="target"/> (folder strony pary). Bieżący plik o innej
    /// zawartości najpierw trafia do folderu wersji jako nowa wersja (data <paramref name="now"/>). Zwraca ścieżkę
    /// przywróconego pliku albo null, gdy na miejscu już była ta zawartość.
    /// </summary>
    public static string? Restore(SyncVersionStore store, SyncVersion version, string target, DateTime? now = null, CancellationToken ct = default) =>
        RestoreFile(store, version.Path, version.Relative, target, now ?? DateTime.Now, checkVersion: true, ct);

    static string? RestoreFile(SyncVersionStore store, string source, string relative, string target, DateTime now, bool checkVersion, CancellationToken ct)
    {
        CheckTarget(store, target);
        if (checkVersion) CheckVersion(store, source);
        var dst = Inside(target, relative);
        if (Directory.Exists(dst)) throw new IOException(L.T($"W miejscu pliku jest folder: {dst}"));
        if (File.Exists(dst))
        {
            if (SameFile(source, dst)) return null;
            var errors = new SyncVersions.Trash(new[] { (target, store.Displaced?.Invoke(target) ?? store.Folder) }, now).Recycle(new[] { dst });
            if (errors.Count > 0) throw new IOException(L.T($"Nie udało się przenieść bieżącego pliku do folderu wersji: {errors.Values.First()}"));
        }
        CopyInto(source, dst, ct);
        return dst;
    }

    /// <summary>
    /// Przywraca wersję jako kopię obok oryginału: <c>plan (wersja 2026-12-17 1530).xlsx</c> (z „ (2)”, gdy zajęte).
    /// Niczego nie nadpisuje. Zwraca ścieżkę kopii.
    /// </summary>
    public static string RestoreAsCopy(SyncVersionStore store, SyncVersion version, string target, CancellationToken ct = default)
    {
        CheckTarget(store, target);
        CheckVersion(store, version.Path);
        var original = Inside(target, version.Relative);
        var dir = Path.GetDirectoryName(original)!;
        var name = CopyName(Path.GetFileName(original), version.Stamp);
        var dst = Path.Combine(dir, name);
        for (int i = 2; File.Exists(dst) || Directory.Exists(dst); i++)
            dst = Path.Combine(dir, Path.GetFileNameWithoutExtension(name) + $" ({i})" + Path.GetExtension(name));
        CopyInto(version.Path, dst, ct);
        return dst;
    }

    /// <summary>Nazwa kopii wersji: <c>plan (wersja 2026-12-17 1530).xlsx</c>.</summary>
    public static string CopyName(string fileName, DateTime stamp)
    {
        var ext = SyncVersions.Suffix(fileName);
        var stem = fileName[..^ext.Length];
        var tail = " (" + L.T("wersja") + " " + stamp.ToString("yyyy-MM-dd HHmm", CultureInfo.InvariantCulture) + ")" + ext;
        // Długa nazwa: skracamy początek, żeby kopia się zmieściła (z zapasem na „ (2)”).
        while (stem.Length > 1 && SyncVersions.NameLength(stem + tail) > 250)
            stem = stem[..^(char.IsLowSurrogate(stem[^1]) ? 2 : 1)];
        return stem + tail;
    }

    /// <summary>Kopia przez plik tymczasowy obok celu (przerwana kopia nie zostawia połowy pliku pod właściwą nazwą).</summary>
    static void CopyInto(string source, string dst, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
        // Losowa nazwa: dwa przywracania do tego samego pliku nie mogą pisać do jednego pliku tymczasowego.
        var tmp = Path.Combine(Path.GetDirectoryName(dst)!, ".e3k-" + Guid.NewGuid().ToString("N")[..12] + SyncEngine.TempSuffix);
        try
        {
            FileCopy.Copy(source, tmp, _ => { }, ct);
            PathUtil.Move(tmp, dst); // nie zastąpi pliku, który pojawił się w trakcie
        }
        catch
        {
            try { File.Delete(tmp); } catch { }
            throw;
        }
    }

    /// <summary>
    /// Wersja, która w chwili <paramref name="at"/> była bieżącą zawartością pliku: najwcześniejsza wersja z datą
    /// późniejszą niż <paramref name="at"/>. Null - stan z tej chwili to bieżący plik (o ile w ogóle był).
    /// </summary>
    public static SyncVersion? VersionAt(IEnumerable<SyncVersion> versions, DateTime at) =>
        versions.Where(v => v.Stamp > at).OrderBy(v => v.Stamp).ThenBy(v => v.Path, StringComparer.Ordinal).FirstOrDefault();

    /// <summary>
    /// Podgląd przywrócenia stanu folderu <paramref name="folder"/> (ścieżka względna, "" = cała para) na chwilę
    /// <paramref name="at"/> do <paramref name="target"/>. Bierze pliki z wersjami i bieżące pliki strony z wersjami.
    /// </summary>
    public static SyncFolderRestorePlan PlanFolder(SyncVersionIndex index, string folder, DateTime at, string target, CancellationToken ct = default)
    {
        var store = index.Store;
        CheckTarget(store, target);
        if (!SafeRelative(folder, allowEmpty: true)) throw new IOException(L.T($"Niepoprawna ścieżka: {folder}"));
        var plan = new SyncFolderRestorePlan { Store = store, Folder = folder, Target = target, At = at };
        var rels = new SortedSet<string>(index.FilesUnder(folder), PathUtil.Comparer);
        foreach (var rel in CurrentFiles(store.Root, folder, ct)) rels.Add(rel);
        foreach (var rel in rels)
        {
            ct.ThrowIfCancellationRequested();
            var version = index.Files.TryGetValue(rel, out var list) ? VersionAt(list, at) : null;
            string? source = version?.Path;
            DateTime? modified = version?.Modified;
            if (version == null)
            {
                var current = Path.Combine(store.Root, rel);
                if (!File.Exists(current))
                {
                    plan.Items.Add(new SyncRestoreItem(rel, SyncRestoreKind.NotYet, null, null));
                    continue;
                }
                source = current;
                modified = FileDate.Local(current);
            }
            if (modified > at)
            {
                plan.Items.Add(new SyncRestoreItem(rel, SyncRestoreKind.NotYet, source, version));
                continue;
            }
            var dst = Path.Combine(target, rel);
            bool same = PathUtil.SamePath(Path.GetFullPath(dst), Path.GetFullPath(source!)) || File.Exists(dst) && SameFile(source!, dst);
            plan.Items.Add(new SyncRestoreItem(rel, same ? SyncRestoreKind.Same : SyncRestoreKind.Restore, source, version));
        }
        return plan;
    }

    /// <summary>Bieżące pliki strony w folderze (bez folderów programu, znaczników i plików tymczasowych synchronizacji).</summary>
    static IEnumerable<string> CurrentFiles(string root, string folder, CancellationToken ct)
    {
        var start = folder.Length == 0 ? root : Path.Combine(root, folder);
        if (!Directory.Exists(start)) yield break;
        var stack = new Stack<string>();
        stack.Push(start);
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var dir = stack.Pop();
            string[] files, dirs;
            try
            {
                files = Directory.GetFiles(dir);
                dirs = Directory.GetDirectories(dir);
            }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }
            foreach (var f in files)
            {
                var name = Path.GetFileName(f);
                if (name.EndsWith(SyncEngine.TempSuffix, StringComparison.Ordinal) || name.Equals(SyncTargets.MarkerName, StringComparison.OrdinalIgnoreCase)) continue;
                yield return Path.GetRelativePath(root, f);
            }
            foreach (var d in dirs)
            {
                if (SyncVersions.IsServiceFolder(Path.GetFileName(d))) continue;
                if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0) continue; // dowiązania do folderów: nie wchodzimy
                stack.Push(d);
            }
        }
    }

    /// <summary>Wynik przywracania stanu folderu.</summary>
    public sealed record FolderRestoreResult(int Restored, List<string> Errors);

    /// <summary>Wykonuje podgląd: każdy plik „do przywrócenia” jak <see cref="Restore"/>. Błędy pojedynczych plików nie przerywają reszty.</summary>
    public static FolderRestoreResult RestoreFolder(SyncFolderRestorePlan plan, DateTime? now = null, IProgress<(int Done, int Total, string Current)>? progress = null, CancellationToken ct = default)
    {
        var stamp = now ?? DateTime.Now;
        var items = plan.Items.Where(i => i.Kind == SyncRestoreKind.Restore).ToList();
        var errors = new List<string>();
        int done = 0, restored = 0;
        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report((done, items.Count, item.Relative));
            try
            {
                // Źródło: wersja (w folderze wersji) albo bieżący plik strony z wersjami (w jej folderze).
                if (item.Version == null && !PathUtil.IsSameOrInside(item.Source!, plan.Store.Root))
                    throw new IOException(L.T("plik spoza folderu pary"));
                if (RestoreFile(plan.Store, item.Source!, item.Relative, plan.Target, stamp, checkVersion: item.Version != null, ct) != null) restored++;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                errors.Add($"{item.Relative}: {ex.Message}");
            }
            done++;
        }
        progress?.Report((done, items.Count, ""));
        return new FolderRestoreResult(restored, errors);
    }
}
