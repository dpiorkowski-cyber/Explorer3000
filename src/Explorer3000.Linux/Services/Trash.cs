using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Services;

/// <summary>
/// Kosz zgodny ze specyfikacją freedesktop.org - ten sam, z którego korzystają Nemo, Nautilus i Dolphin.
/// Dla plików w katalogu domowym: ~/.local/share/Trash, dla innych dysków: $punktMontowania/.Trash-$UID.
/// Każde usunięcie można cofnąć, bo wiemy dokładnie, dokąd plik trafił.
/// </summary>
public static class Trash
{
    public sealed record Entry(string Original, string TrashedPath, string InfoPath);

    static int? _uid;

    static int Uid
    {
        get
        {
            if (_uid is int u) return u;
            try
            {
                foreach (var line in File.ReadLines("/proc/self/status"))
                {
                    if (!line.StartsWith("Uid:")) continue;
                    var parts = line[4..].Split(new[] { '\t', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length > 0 && int.TryParse(parts[0], out var id)) return (_uid = id).Value;
                }
            }
            catch { }
            return (_uid = 1000).Value;
        }
    }

    static string HomeTrash
    {
        get
        {
            var dataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME"); // i18n: bez tłumaczenia
            if (string.IsNullOrEmpty(dataHome)) dataHome = Path.Combine(KnownPaths.Profile, ".local/share");
            return Path.Combine(dataHome, "Trash");
        }
    }

    /// <summary>
    /// Kosz dla ścieżki według specyfikacji: ten sam dysk co katalog domowy - kosz w domu; inny dysk - najpierw
    /// <c>$topdir/.Trash/$uid</c> (przygotowany przez administratora: folder, nie dowiązanie, z bitem „sticky”),
    /// potem <c>$topdir/.Trash-$uid</c>. Gdy w katalogu głównym dysku nie da się niczego utworzyć, rzuca wyjątek
    /// (synchronizacja ma wtedy własny kosz w folderze pary).
    /// </summary>
    static string TrashDirFor(string path)
    {
        var home = KnownPaths.Profile;
        var homeMount = Mounts.MountRootOf(home);
        var pathMount = Mounts.MountRootOf(path);
        if (pathMount == homeMount) return HomeTrash;

        var shared = Path.Combine(pathMount, ".Trash");
        try
        {
            var info = new DirectoryInfo(shared);
            if (info.Exists && info.LinkTarget == null && (info.UnixFileMode & UnixFileMode.StickyBit) != 0)
            {
                var mine = Path.Combine(shared, Uid.ToString());
                Directory.CreateDirectory(mine);
                return mine;
            }
        }
        catch { /* brak prawa zapisu w .Trash - spróbujemy .Trash-UID */ }
        return Path.Combine(pathMount, $".Trash-{Uid}");
    }

    static string EncodePath(string path) =>
        string.Join("/", path.Split('/').Select(Uri.EscapeDataString));

    public static Entry MoveToTrash(string path)
    {
        path = PathUtil.Normalize(path);
        var trash = TrashDirFor(path);
        var files = Path.Combine(trash, "files");
        var info = Path.Combine(trash, "info");
        Directory.CreateDirectory(files);
        Directory.CreateDirectory(info);
        if (!OperatingSystem.IsWindows())
        {
            try { File.SetUnixFileMode(trash, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); } catch { }
        }

        var baseName = Path.GetFileName(path);
        for (int i = 1; i < 10000; i++)
        {
            var name = i == 1 ? baseName : $"{baseName}.{i}";
            var infoPath = Path.Combine(info, name + ".trashinfo");
            var target = Path.Combine(files, name);
            if (PathUtil.Exists(target)) continue;

            // Plik .trashinfo tworzony atomowo rezerwuje nazwę (wymóg specyfikacji).
            FileStream fs;
            try
            {
                fs = new FileStream(infoPath, FileMode.CreateNew, FileAccess.Write);
            }
            catch (IOException)
            {
                continue;
            }
            using (fs)
            using (var w = new StreamWriter(fs))
            {
                w.Write($"[Trash Info]\nPath={EncodePath(path)}\nDeletionDate={DateTime.Now:yyyy-MM-ddTHH:mm:ss}\n");
            }

            try
            {
                PathUtil.Move(path, target);
            }
            catch
            {
                try { File.Delete(infoPath); } catch { }
                throw;
            }
            return new Entry(path, target, infoPath);
        }
        throw new IOException(L.T("Kosz jest przepełniony nazwami tego pliku."));
    }

    public static string Restore(Entry e)
    {
        var dest = PathUtil.Exists(e.Original) ? PathUtil.UniqueName(e.Original, Directory.Exists(e.TrashedPath)) : e.Original;
        var dir = Path.GetDirectoryName(dest);
        if (dir != null) Directory.CreateDirectory(dir);
        PathUtil.Move(e.TrashedPath, dest);
        try { File.Delete(e.InfoPath); } catch { }
        return dest;
    }
}
