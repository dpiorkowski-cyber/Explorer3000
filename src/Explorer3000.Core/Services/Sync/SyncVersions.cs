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
        if (RemotePath.IsRemote(folder)) return L.T("Folder wersji musi być na dysku (na serwerze wersje trafiają do kosza synchronizacji w folderze pary).");
        if (!Path.IsPathFullyQualified(Environment.ExpandEnvironmentVariables(folder))) return L.T("Folder wersji: podaj pełną ścieżkę.");
        var norm = SyncSide.Normalize(folder);
        foreach (var p in job.Pairs)
        {
            foreach (var side in new[] { p.Left, p.Right })
            {
                if (RemotePath.IsRemote(side)) continue;
                var root = SyncSide.Normalize(side);
                if (root.Length > 0 && (PathUtil.IsSameOrInside(norm, root) || PathUtil.IsSameOrInside(root, norm)))
                    return L.T($"Folder wersji nie może leżeć w synchronizowanym folderze ({side}) ani go zawierać - zostaw pole puste (wersje w {Name} w folderze pary) albo wybierz inny folder.");
            }
        }
        return null;
    }

    /// <summary>Usuwa wersje starsze niż <paramref name="keepDays"/> dni (0 = nic) i puste foldery. Błędy pomija.</summary>
    public static void Clean(string folder, int keepDays, bool removeEmptyRoot, DateTime? now = null)
    {
        if (keepDays <= 0) return;
        try
        {
            if (!Directory.Exists(folder)) return;
            var limit = (now ?? DateTime.Now).AddDays(-keepDays);
            foreach (var f in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            {
                if (StampOf(Path.GetFileName(f)) is { } t && t < limit)
                {
                    try { File.Delete(f); } catch { }
                }
            }
            RemoveEmpty(folder, removeEmptyRoot);
        }
        catch { }
    }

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
