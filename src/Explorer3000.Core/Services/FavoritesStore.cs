using System.IO;
using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>Skąd panel ulubionych otworzy plik.</summary>
public enum FavoriteSource
{
    /// <summary>Oryginał istnieje.</summary>
    Original,
    /// <summary>Oryginał zniknął, jest kopia zapasowa.</summary>
    Backup,
    /// <summary>Ani oryginału, ani kopii.</summary>
    Missing,
}

/// <summary>
/// Logika panelu ulubionych, wspólna dla Windows i Linuksa: przypinanie plików, kopie zapasowe
/// („Zachowaj kopię”) w katalogu danych programu i wybór, co otworzyć, gdy oryginał zniknie.
/// </summary>
public static class FavoritesStore
{
    /// <summary>Większych plików nie kopiujemy (panel jest na skrypty i dokumenty, nie na obrazy dysków).</summary>
    public const long MaxCopyBytes = 512L * 1024 * 1024;

    /// <summary>Kopie zapasowe: %APPDATA%\Explorer3000\Ulubione albo ~/.config/Explorer3000/Ulubione.</summary>
    public static string CopiesDir => Path.Combine(ConfigService.Dir, "Ulubione"); // i18n: bez tłumaczenia (nazwa folderu)

    public static FavoriteFile? Find(AppConfig cfg, string path) =>
        cfg.Favorites.FirstOrDefault(f => PathUtil.SamePath(f.Path, path));

    public static bool IsFavorite(AppConfig cfg, string path) => Find(cfg, path) != null;

    /// <summary>Napis o pliku, którego nie dodano, bo już jest: razem z grupą, bo bywa zwinięta.</summary>
    public static string AlreadyThere(FavoriteFile fav) => fav.Group.Length == 0
        ? L.T($"„{DisplayName(fav)}” już jest w ulubionych")
        : L.T($"„{DisplayName(fav)}” już jest w ulubionych, w grupie „{fav.Group.Replace("/", " › ")}”");

    /// <summary>Przypina plik (foldery przypina się na pasku bocznym). Zwraca false, gdy to nie plik albo już jest.</summary>
    public static bool Add(AppConfig cfg, string path)
    {
        if (!File.Exists(path) || IsFavorite(cfg, path)) return false;
        cfg.Favorites.Add(new FavoriteFile { Path = PathUtil.Normalize(path) });
        return true;
    }

    /// <summary>Odpina plik i usuwa jego kopię zapasową (oryginał zostaje nietknięty).</summary>
    public static void Remove(AppConfig cfg, FavoriteFile fav)
    {
        DeleteCopy(fav);
        cfg.Favorites.Remove(fav);
    }

    public static bool Move(AppConfig cfg, int from, int to)
    {
        if (from < 0 || from >= cfg.Favorites.Count || to < 0 || to >= cfg.Favorites.Count || from == to) return false;
        var item = cfg.Favorites[from];
        cfg.Favorites.RemoveAt(from);
        cfg.Favorites.Insert(to, item);
        return true;
    }

    public static string DisplayName(FavoriteFile fav) =>
        string.IsNullOrWhiteSpace(fav.Name) ? Path.GetFileName(fav.Path.TrimEnd('/', '\\')) : fav.Name!;

    /// <summary>Ścieżka kopii; null, gdy jej nie ma. Nazwa ze ścieżką (zmieniony albo cudzy config.json) się nie liczy -
    /// program usuwa i nadpisuje tylko pliki w swoim folderze kopii.</summary>
    public static string? CopyPath(FavoriteFile fav) =>
        fav.CopyFile is not { Length: > 0 } name || name is "." or ".." || Path.GetFileName(name) != name ? null : Path.Combine(CopiesDir, name);

    public static FavoriteSource SourceOf(FavoriteFile fav)
    {
        if (File.Exists(fav.Path)) return FavoriteSource.Original;
        return CopyPath(fav) is { } copy && File.Exists(copy) ? FavoriteSource.Backup : FavoriteSource.Missing;
    }

    /// <summary>Plik do otwarcia: oryginał, a gdy zniknął - kopia. Null, gdy nie ma żadnego.</summary>
    public static string? Resolve(FavoriteFile fav, out FavoriteSource source)
    {
        source = SourceOf(fav);
        return source switch
        {
            FavoriteSource.Original => fav.Path,
            FavoriteSource.Backup => CopyPath(fav),
            _ => null,
        };
    }

    /// <summary>Włącza / wyłącza kopię zapasową. Włączenie od razu kopiuje plik (wyjątek, gdy się nie da).</summary>
    public static void SetKeepCopy(FavoriteFile fav, bool keep)
    {
        if (!keep)
        {
            DeleteCopy(fav);
            fav.KeepCopy = false;
            return;
        }
        if (!File.Exists(fav.Path)) throw new FileNotFoundException(L.T("Oryginał nie istnieje, nie ma z czego zrobić kopii."), fav.Path);
        fav.KeepCopy = true;
        try
        {
            SyncCopy(fav, force: true);
        }
        catch
        {
            fav.KeepCopy = false;
            throw;
        }
    }

    /// <summary>
    /// Odświeża kopię, gdy oryginał się zmienił. Zwraca true, gdy skopiowano. Gdy oryginału nie ma,
    /// kopia zostaje taka, jaka była - to jest właśnie kopia zapasowa.
    /// </summary>
    public static bool SyncCopy(FavoriteFile fav, bool force = false)
    {
        if (!fav.KeepCopy) return false;
        var info = new FileInfo(fav.Path);
        if (!info.Exists) return false;
        if (info.Length > MaxCopyBytes)
            throw new IOException(L.T($"Plik jest za duży na kopię zapasową (limit {MaxCopyBytes / 1024 / 1024} MB)."));

        var modified = FileDate.Utc(info);
        var copy = CopyPath(fav);
        if (!force && copy != null && File.Exists(copy) && fav.CopiedFromUtc == modified) return false;

        Directory.CreateDirectory(CopiesDir);
        if (copy == null)
        {
            // Krótki identyfikator + oryginalna nazwa: kopia otwiera się tym samym programem co oryginał.
            fav.CopyFile = Guid.NewGuid().ToString("N")[..8] + "-" + info.Name;
            copy = CopyPath(fav)!;
        }
        var part = copy + ".part";
        File.Copy(info.FullName, part, overwrite: true); // na Linuksie zachowuje też prawa wykonywania
        FileCopy.MoveOver(part, copy);
        fav.CopiedFromUtc = modified;
        return true;
    }

    /// <summary>Odświeża kopie wszystkich ulubionych z „Zachowaj kopię”. Błędy pojedynczych plików pomija.</summary>
    public static int SyncAll(AppConfig cfg)
    {
        int n = 0;
        foreach (var fav in cfg.Favorites.ToList())
        {
            try
            {
                if (SyncCopy(fav)) n++;
            }
            catch { }
        }
        return n;
    }

    static void DeleteCopy(FavoriteFile fav)
    {
        if (CopyPath(fav) is { } copy)
        {
            try { File.Delete(copy); } catch { }
        }
        fav.CopyFile = null;
        fav.CopiedFromUtc = null;
    }
}
