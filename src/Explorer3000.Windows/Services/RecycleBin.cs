using System.IO;
using System.Security.Principal;
using System.Text;

namespace Explorer3000.Services;

/// <summary>
/// Przywracanie z Kosza Windows (Ctrl+Z po tym, jak usunięte pliki trafiły już do Kosza). Kosz trzyma dla
/// każdego elementu parę: <c>$Ixxxxxx</c> (pierwotna ścieżka, rozmiar, czas usunięcia) i <c>$Rxxxxxx</c>
/// (sam plik albo folder), w <c>X:\$Recycle.Bin\&lt;SID użytkownika&gt;</c>. Przywrócenie to przeniesienie
/// <c>$R</c> na pierwotne miejsce i usunięcie <c>$I</c> - to samo robi „Przywróć” w Koszu.
/// </summary>
public static class RecycleBin
{
    /// <summary>Wpis Kosza: pierwotna ścieżka, czas usunięcia i pliki $I / $R.</summary>
    public sealed record Entry(string OriginalPath, DateTime DeletedUtc, string InfoFile, string DataFile);

    /// <summary>
    /// Przywraca elementy usunięte po <paramref name="sinceUtc"/>. Każdy element szukany jest po jednej z jego
    /// możliwych ścieżek (pierwotna albo tymczasowa, jeśli w Koszu wylądował spod niej). Zwraca ścieżki,
    /// pod którymi elementy wróciły, i błędy.
    /// </summary>
    public static (List<string> Restored, List<string> Errors) Restore(IReadOnlyList<(string Original, string Alternative)> items, DateTime sinceUtc)
    {
        var restored = new List<string>();
        var errors = new List<string>();
        var since = sinceUtc.AddSeconds(-5);
        var byRoot = items.GroupBy(i => Path.GetPathRoot(i.Original) ?? "", StringComparer.OrdinalIgnoreCase);
        foreach (var group in byRoot)
        {
            List<Entry> entries;
            try
            {
                entries = Entries(group.Key).Where(e => e.DeletedUtc >= since).ToList();
            }
            catch (Exception ex)
            {
                foreach (var i in group) errors.Add(L.T($"{Path.GetFileName(i.Original)}: nie można odczytać Kosza ({ex.Message})"));
                continue;
            }
            foreach (var item in group)
            {
                var name = Path.GetFileName(item.Original);
                // Najnowszy pasujący wpis: ten sam plik mógł być usuwany kilka razy.
                var entry = entries
                    .Where(e => PathUtil.SamePath(e.OriginalPath, item.Original) || PathUtil.SamePath(e.OriginalPath, item.Alternative))
                    .OrderByDescending(e => e.DeletedUtc)
                    .FirstOrDefault();
                if (entry == null)
                {
                    errors.Add(L.T($"{name}: nie ma go w Koszu (mógł zostać opróżniony)"));
                    continue;
                }
                try
                {
                    var dest = PathUtil.Exists(item.Original)
                        ? PathUtil.UniqueName(item.Original, Directory.Exists(entry.DataFile))
                        : item.Original;
                    if (Path.GetDirectoryName(dest) is { } parent) Directory.CreateDirectory(parent);
                    PathUtil.Move(entry.DataFile, dest);
                    try { File.Delete(entry.InfoFile); } catch { }
                    entries.Remove(entry);
                    restored.Add(dest);
                }
                catch (Exception ex)
                {
                    errors.Add($"{name}: {ex.Message}");
                }
            }
        }
        return (restored, errors);
    }

    /// <summary>Wpisy Kosza bieżącego użytkownika na dysku o podanym katalogu głównym (np. „C:\”).</summary>
    /// <param name="sinceUtc">Tylko nowsze: pozostałych nie trzeba otwierać, a pełny Kosz ma ich tysiące.</param>
    public static IEnumerable<Entry> Entries(string root, DateTime sinceUtc = default)
    {
        var sid = WindowsIdentity.GetCurrent().User?.Value;
        if (sid == null || root.Length == 0) yield break;
        var dir = Path.Combine(root, "$Recycle.Bin", sid);
        if (!Directory.Exists(dir)) yield break;
        // Pliki Kosza są ukryte i systemowe - domyślne wyliczanie by je pominęło.
        var opts = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = true };
        foreach (var file in new DirectoryInfo(dir).EnumerateFiles("$I*", opts))
        {
            if (file.LastWriteTimeUtc < sinceUtc) continue;
            var info = file.FullName;
            var data = Path.Combine(dir, "$R" + Path.GetFileName(info)[2..]);
            if (!PathUtil.Exists(data)) continue;
            Entry? e = null;
            try { e = Parse(File.ReadAllBytes(info), info, data); } catch { }
            if (e != null) yield return e;
        }
    }

    /// <summary>
    /// Format $I: wersja (Int64), rozmiar (Int64), czas usunięcia (FILETIME), potem ścieżka w UTF-16:
    /// wersja 1 (Vista-8.1) stałe 260 znaków, wersja 2 (Windows 10+) długość (Int32) i tyle znaków z zerem na końcu.
    /// </summary>
    public static Entry? Parse(byte[] b, string infoFile, string dataFile)
    {
        if (b.Length < 24) return null;
        long version = BitConverter.ToInt64(b, 0);
        var deleted = DateTime.FromFileTimeUtc(BitConverter.ToInt64(b, 16));
        string path;
        if (version == 2 && b.Length >= 28)
        {
            int chars = BitConverter.ToInt32(b, 24);
            int bytes = Math.Min(chars * 2, b.Length - 28);
            path = Encoding.Unicode.GetString(b, 28, bytes);
        }
        else if (version == 1)
        {
            path = Encoding.Unicode.GetString(b, 24, Math.Min(520, b.Length - 24));
        }
        else return null;
        int zero = path.IndexOf('\0');
        if (zero >= 0) path = path[..zero];
        return path.Length == 0 ? null : new Entry(path, deleted, infoFile, dataFile);
    }
}
