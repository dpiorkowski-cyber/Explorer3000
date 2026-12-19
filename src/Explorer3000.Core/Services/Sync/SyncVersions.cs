using System.Globalization;
using System.Text.RegularExpressions;
using Explorer3000.Models;

namespace Explorer3000.Services.Sync;

/// <summary>
/// Wersjonowanie zamiast kosza (jak FFS „Versioning”, styl „Time stamp [File]”): usuwany albo zastępowany plik
/// trafia do folderu wersji pod tą samą ścieżką względną, z datą i godziną w nazwie, np.
/// <c>Raporty\plan.xlsx 2026-12-17 153012.xlsx</c> - wszystkie wersje pliku leżą obok siebie. Usuwany folder:
/// każdy jego plik osobno. Folder wersji: wskazany w zadaniu albo <c>.explorer3000-wersje</c> w folderze pary
/// (skan go pomija). Wersje starsze niż <see cref="SyncJob.VersionKeepDays"/> dni są usuwane po synchronizacji.
/// </summary>
public static class SyncVersions
{
    public const string Name = ".explorer3000-wersje";
    const string StampFormat = "yyyy-MM-dd HHmmss";

    // „nazwa.ext 2026-12-17 153012.ext” albo „nazwa 2026-12-17 153012” (bez rozszerzenia)
    static readonly Regex Stamped = new(@" (\d{4}-\d{2}-\d{2} \d{6})(\.[^.]*)?$", RegexOptions.CultureInvariant);

    /// <summary>Foldery programu w korzeniu pary, których synchronizacja nie dotyka (kosz i wersje).</summary>
    public static bool IsServiceFolder(string name) =>
        name.Equals(SyncBin.Name, StringComparison.OrdinalIgnoreCase) || name.Equals(Name, StringComparison.OrdinalIgnoreCase);

    /// <summary>Nazwa wersji: pełna nazwa pliku, data i godzina, rozszerzenie jeszcze raz (otwiera się tym samym programem).</summary>
    public static string VersionName(string fileName, DateTime stamp)
    {
        var ext = Path.GetExtension(fileName);
        return $"{fileName} {stamp.ToString(StampFormat, CultureInfo.InvariantCulture)}{ext}";
    }

    /// <summary>Data wersji z nazwy pliku (null - to nie jest wersja).</summary>
    public static DateTime? StampOf(string fileName)
    {
        var m = Stamped.Match(fileName);
        if (!m.Success) return null;
        return DateTime.TryParseExact(m.Groups[1].Value, StampFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : null;
    }

    /// <summary>Folder wersji dla strony pary (folder z zadania albo <see cref="Name"/> w folderze pary).</summary>
    public static string FolderFor(SyncJob job, string sideRoot) =>
        string.IsNullOrWhiteSpace(job.VersioningFolder) ? Path.Combine(sideRoot, Name) : SyncSide.Normalize(job.VersioningFolder);

    /// <summary>Błąd ustawień wersjonowania (do okna zadania) albo null.</summary>
    public static string? Problem(SyncJob job)
    {
        if (!job.Versioning || string.IsNullOrWhiteSpace(job.VersioningFolder)) return null;
        var folder = job.VersioningFolder.Trim();
        if (SyncSide.IsServerPath(folder)) return L.T("Folder wersji musi być na dysku (na serwerze wersje trafiają do kosza synchronizacji w folderze pary).");
        if (!Path.IsPathFullyQualified(Environment.ExpandEnvironmentVariables(folder))) return L.T("Folder wersji: podaj pełną ścieżkę.");
        var norm = SyncSide.Normalize(folder);
        foreach (var p in job.Pairs)
        {
            foreach (var side in new[] { p.Left, p.Right })
            {
                if (SyncSide.IsServerPath(side)) continue;
                var root = SyncSide.Normalize(side);
                if (root.Length > 0 && (PathUtil.IsSameOrInside(norm, root) || PathUtil.IsSameOrInside(root, norm)))
                    return L.T($"Folder wersji nie może leżeć w synchronizowanym folderze ({side}) ani go zawierać - zostaw pole puste (wersje w {Name} w folderze pary) albo wybierz inny folder.");
            }
        }
        return null;
    }

/// <summary>Wersja w folderze wersji: plik, z którego powstała (ścieżka względna bez daty), data, rozmiar.</summary>
    public readonly record struct Entry(string Path, string Key, DateTime Stamp, long Size);

    /// <summary>Plik, z którego powstała wersja: ścieżka względna bez „ 2026-12-17 153012.ext” (null - to nie wersja).</summary>
    public static string? KeyOf(string relativePath)
    {
        var name = System.IO.Path.GetFileName(relativePath);
        var m = Stamped.Match(name);
        if (!m.Success) return null;
        var dir = System.IO.Path.GetDirectoryName(relativePath) ?? "";
        return System.IO.Path.Combine(dir, name[..m.Index]);
    }

    /// <summary>
    /// Wersje do usunięcia według zasad zadania (czysta logika, testowana):
    /// liczba dni albo „7 dziennych / 4 tygodniowe / 6 miesięcznych” (dla każdego pliku osobno: najnowsza wersja
    /// z każdego dnia, tygodnia, miesiąca w oknie), potem limit rozmiaru - najstarsze wersje z całego folderu.
    /// </summary>
    public static List<string> ToDelete(IReadOnlyList<Entry> versions, SyncJob job, DateTime now)
    {
        var delete = new HashSet<string>(StringComparer.Ordinal);
        if (job.VersionGfs)
        {
            var today = now.Date;
            static DateTime WeekStart(DateTime d) => d.Date.AddDays(-(((int)d.DayOfWeek + 6) % 7)); // poniedziałek
            var dayFrom = today.AddDays(-(job.VersionKeepDaily - 1));
            var weekFrom = WeekStart(today).AddDays(-7 * (job.VersionKeepWeekly - 1));
            var monthFrom = new DateTime(today.Year, today.Month, 1).AddMonths(-(job.VersionKeepMonthly - 1));
            foreach (var file in versions.GroupBy(v => v.Key, StringComparer.Ordinal))
            {
                var keep = new HashSet<string>(StringComparer.Ordinal);
                void KeepNewestPer<TKey>(DateTime from, int count, Func<DateTime, TKey> period)
                {
                    if (count <= 0) return;
                    foreach (var g in file.Where(v => v.Stamp >= from).GroupBy(v => period(v.Stamp)))
                        keep.Add(g.MaxBy(v => v.Stamp).Path);
                }
                KeepNewestPer(dayFrom, job.VersionKeepDaily, t => t.Date);
                KeepNewestPer(weekFrom, job.VersionKeepWeekly, WeekStart);
                KeepNewestPer(monthFrom, job.VersionKeepMonthly, t => (t.Year, t.Month));
                foreach (var v in file) if (!keep.Contains(v.Path)) delete.Add(v.Path);
            }
        }
        else if (job.VersionKeepDays > 0)
        {
            var limit = now.AddDays(-job.VersionKeepDays);
            foreach (var v in versions) if (v.Stamp < limit) delete.Add(v.Path);
        }
        if (job.VersionMaxMB > 0)
        {
            long max = job.VersionMaxMB * 1024 * 1024;
            var left = versions.Where(v => !delete.Contains(v.Path)).OrderBy(v => v.Stamp).ToList();
            long total = left.Sum(v => v.Size);
            foreach (var v in left)
            {
                if (total <= max) break;
                delete.Add(v.Path);
                total -= v.Size;
            }
        }
        return versions.Where(v => delete.Contains(v.Path)).Select(v => v.Path).ToList();
    }

    /// <summary>Wersje z folderu (rekurencyjnie; pliki bez daty w nazwie pominięte).</summary>
    public static List<Entry> List(string folder)
    {
        var list = new List<Entry>();
        if (!Directory.Exists(folder)) return list;
        foreach (var f in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            var rel = System.IO.Path.GetRelativePath(folder, f);
            if (StampOf(System.IO.Path.GetFileName(f)) is not { } t || KeyOf(rel) is not { } key) continue;
            long size = 0;
            try { size = new FileInfo(f).Length; } catch { }
            list.Add(new Entry(f, key, t, size));
        }
        return list;
    }

    /// <summary>Retencja wersji według zadania i usunięcie pustych folderów. Błędy pomija.</summary>
    public static void Clean(string folder, SyncJob job, bool removeEmptyRoot, DateTime? now = null)
    {
        if (!job.VersionGfs && job.VersionKeepDays <= 0 && job.VersionMaxMB <= 0) return;
        try
        {
            if (!Directory.Exists(folder)) return;
            foreach (var f in ToDelete(List(folder), job, now ?? DateTime.Now))
            {
                try { File.Delete(f); } catch { }
            }
            RemoveEmpty(folder, removeEmptyRoot);
        }
        catch { }
    }

    /// <summary>Usuwa wersje starsze niż <paramref name="keepDays"/> dni (0 = nic) i puste foldery. Błędy pomija.</summary>
    public static void Clean(string folder, int keepDays, bool removeEmptyRoot, DateTime? now = null) =>
        Clean(folder, new SyncJob { VersionKeepDays = keepDays }, removeEmptyRoot, now);

    static void RemoveEmpty(string dir, bool self)
    {
        foreach (var sub in Directory.EnumerateDirectories(dir).ToList())
        {
            try { RemoveEmpty(sub, true); } catch { }
        }
        if (self && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
    }

    /// <summary>
    /// „Kosz” wersji dla jednej pary: przenosi pliki do folderu wersji. Ścieżki spoza stron pary (nie powinno się
    /// zdarzyć) zwraca jako błąd. Te same godziny dla całego uruchomienia - pliki z jednej synchronizacji mają jedną datę.
    /// </summary>
    public sealed class Trash(IReadOnlyList<(string Root, string Folder)> sides, DateTime stamp) : ISyncTrash
    {
        public HashSet<string> Used { get; } = new(PathUtil.Comparer);

        public IReadOnlyDictionary<string, string> Recycle(IReadOnlyList<string> paths)
        {
            var errors = new Dictionary<string, string>(PathUtil.Comparer);
            foreach (var path in paths)
            {
                try
                {
                    var (root, folder) = sides.FirstOrDefault(s => PathUtil.IsSameOrInside(path, s.Root) && !PathUtil.SamePath(path, s.Root));
                    if (root == null) throw new IOException(L.T("ścieżka spoza folderów pary"));
                    var rel = Path.GetRelativePath(root, path);
                    if (Directory.Exists(path) && !File.Exists(path)) MoveDirectory(path, folder, rel);
                    else MoveFile(path, folder, rel);
                    Used.Add(folder);
                }
                catch (Exception ex)
                {
                    errors[path] = ex.Message;
                }
            }
            return errors;
        }

        void MoveFile(string path, string folder, string rel)
        {
            var dir = Path.Combine(folder, Path.GetDirectoryName(rel) ?? "");
            Directory.CreateDirectory(dir);
            var target = Path.Combine(dir, VersionName(Path.GetFileName(rel), stamp));
            for (int i = 2; File.Exists(target); i++)
                target = Path.Combine(dir, VersionName(Path.GetFileNameWithoutExtension(rel) + $" ({i})" + Path.GetExtension(rel), stamp));
            File.Move(path, target); // także na inny dysk (kopia i usunięcie)
        }

        /// <summary>Folder: każdy plik jako wersja, potem pusty folder usunięty (zostaje, gdy któregoś pliku nie dało się przenieść).</summary>
        void MoveDirectory(string path, string folder, string rel)
        {
            var failed = new List<string>();
            foreach (var f in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).ToList())
            {
                try { MoveFile(f, folder, Path.Combine(rel, Path.GetRelativePath(path, f))); }
                catch (Exception ex) { failed.Add($"{f}: {ex.Message}"); }
            }
            if (failed.Count > 0) throw new IOException(string.Join("; ", failed.Take(3)));
            Directory.Delete(path, recursive: true);
        }
    }
}
