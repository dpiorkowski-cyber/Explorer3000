using System.Globalization;
using Explorer3000.Models;

namespace Explorer3000.Services.Sync;

/// <summary>Jedna wersja pliku: plik w folderze wersji, ścieżka względna oryginału w parze, data wersji i rozmiar.</summary>
public sealed record SyncVersion(string Path, string Relative, DateTime Stamp, long Size)
{
    /// <summary>Czas modyfikacji zawartości (wersja zachowuje czas oryginału).</summary>
    public DateTime Modified { get; init; }
}

/// <summary>
/// Folder wersji zadania i strony par, których wersje w nim leżą. Zwykle jeden folder na stronę pary
/// (<c>.explorer3000-wersje</c> w jej folderze); folder wskazany w zadaniu jest wspólny dla wszystkich stron.
/// </summary>
public sealed class SyncVersionStore
{
    public required string Folder { get; init; }

    /// <summary>Folder strony, której zastąpione i usunięte pliki trafiały do tego folderu wersji (pierwsza pasująca).</summary>
    public required string Root { get; init; }

    /// <summary>Lokalne foldery par używających tego folderu wersji - dozwolone miejsca przywracania.</summary>
    public required IReadOnlyList<string> Targets { get; init; }

    /// <summary>Gdzie domyślnie przywracać (patrz <see cref="SyncVersionsBrowser.Stores"/>).</summary>
    public required string DefaultTarget { get; init; }

    /// <summary>Opis do listy w oknie: folder strony i folder wersji.</summary>
    public string Label => PathUtil.SamePath(Folder, Path.Combine(Root, SyncVersions.Name)) ? Root : $"{Root}  ({Folder})";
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
        foreach (var folder in order)
        {
            var (root, targets, pair) = byFolder[folder];
            var left = SyncSide.IsServerPath(pair.Left) ? "" : SyncSide.Normalize(pair.Left);
            var def = oneWay && left.Length > 0 ? left : root;
            stores.Add(new SyncVersionStore { Folder = folder, Root = root, Targets = targets, DefaultTarget = def });
        }
        return stores;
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
        return string.Equals(versionName[(at + suffix.Length)..], Path.GetExtension(original), StringComparison.Ordinal) ? original : null;
    }

    /// <summary>Wszystkie wersje w folderze wersji. Pliki o innych nazwach są pomijane; nieczytelne podfoldery też.</summary>
    public static SyncVersionIndex Scan(SyncVersionStore store, CancellationToken ct = default)
    {
        var list = new List<SyncVersion>();
        if (Directory.Exists(store.Folder))
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 };
            foreach (var path in Directory.EnumerateFiles(store.Folder, "*", options))
            {
                ct.ThrowIfCancellationRequested();
                var name = Path.GetFileName(path);
                if (OriginalName(name) is not { } original || SyncVersions.StampOf(name) is not { } stamp) continue;
                var dir = Path.GetDirectoryName(Path.GetRelativePath(store.Folder, path)) ?? "";
                try
                {
                    var info = new FileInfo(path);
                    list.Add(new SyncVersion(path, Path.Combine(dir, original), stamp, info.Length) { Modified = info.LastWriteTime });
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        return new SyncVersionIndex(store, list);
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
        if (!PathUtil.IsSameOrInside(path, store.Folder) || PathUtil.SamePath(path, store.Folder))
            throw new IOException(L.T($"Wersja spoza folderu wersji: {path}"));
    }

    /// <summary>Ta sama zawartość: rozmiar i czas modyfikacji (z tolerancją 2 s jak w synchronizacji).</summary>
    static bool SameFile(string a, string b)
    {
        var x = new FileInfo(a);
        var y = new FileInfo(b);
        return x.Exists && y.Exists && x.Length == y.Length && (x.LastWriteTimeUtc - y.LastWriteTimeUtc).Duration() <= SyncEngine.TimeTolerance;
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
            var errors = new SyncVersions.Trash(new[] { (target, store.Folder) }, now).Recycle(new[] { dst });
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
        var ext = Path.GetExtension(fileName);
        var stem = ext.Length > 0 ? fileName[..^ext.Length] : fileName;
        return stem + " (" + L.T("wersja") + " " + stamp.ToString("yyyy-MM-dd HHmm", CultureInfo.InvariantCulture) + ")" + ext;
    }

    /// <summary>Kopia przez plik tymczasowy obok celu (przerwana kopia nie zostawia połowy pliku pod właściwą nazwą).</summary>
    static void CopyInto(string source, string dst, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
        var tmp = dst + SyncEngine.TempSuffix;
        try
        {
            FileCopy.Copy(source, tmp, _ => { }, ct);
            File.Move(tmp, dst, overwrite: false);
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
                modified = File.GetLastWriteTime(current);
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
