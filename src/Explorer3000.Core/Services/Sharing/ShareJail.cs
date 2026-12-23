using System.IO.Compression;
using System.Runtime.InteropServices;

namespace Explorer3000.Services.Sharing;

/// <summary>
/// Pliki udostępnionego folderu widziane przez stronę HTTPS, WebDAV i jednorazowe linki: nic poza folderem (nazwy
/// z <c>/ \ \0</c>, na Windows też <c>:</c>, oraz <c>.</c> i <c>..</c> odrzucane, pełna ścieżka sprawdzana), dowiązania i junction ukryte
/// i nieprzechodnie, pliki Hidden+System (desktop.ini) ukryte. Te same zasady co FTPS (<see cref="JailFileSystem"/>).
/// </summary>
sealed class ShareJail
{
    /// <summary>Końcówka plików tymczasowych wysyłania (niewidocznych na liście, sprzątanych po błędzie).</summary>
    public const string UploadSuffix = ".e3k-upload";

    public string Root { get; }

    public ShareJail(string folder) =>
        Root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

    static StringComparison PathCase => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>Folder główny jako katalog (dysk „C:\” z ukośnikiem).</summary>
    string RootDir
    {
        get
        {
            var current = Root.TrimEnd(Path.DirectorySeparatorChar);
            if (OperatingSystem.IsWindows() && current.EndsWith(':')) current += Path.DirectorySeparatorChar;
            return current.Length == 0 ? "/" : current;
        }
    }

    /// <summary>
    /// Plik albo folder pod ścieżką z adresu (już odkodowaną, „/a/b”) - null, gdy nie istnieje, wychodzi poza folder
    /// albo prowadzi przez dowiązanie.
    /// </summary>
    public FileSystemInfo? Resolve(string urlPath)
    {
        var parts = urlPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var current = RootDir;
        FileSystemInfo info = new DirectoryInfo(current);
        foreach (var part in parts)
        {
            if (BadName(part)) return null;
            if (info is not DirectoryInfo) return null;
            var next = Path.Combine(current, part);
            if (!Inside(next)) return null;
            if (Directory.Exists(next)) info = new DirectoryInfo(next);
            else if (File.Exists(next)) info = new FileInfo(next);
            else return null;
            if (!Visible(info)) return null;
            current = next;
        }
        return info;
    }

    /// <summary>
    /// Miejsce na nowy plik / folder (PUT, MKCOL, cel MOVE / COPY): folder nadrzędny musi istnieć i być widoczny,
    /// nazwa poprawna dla systemu plików. Zwraca folder nadrzędny i pełną ścieżkę albo null (zła ścieżka).
    /// <paramref name="parentMissing"/> = ścieżka poprawna, ale brak folderu nadrzędnego (WebDAV: 409).
    /// </summary>
    public (DirectoryInfo Parent, string Full)? ResolveNew(string urlPath, out bool parentMissing)
    {
        parentMissing = false;
        var trimmed = urlPath.TrimEnd('/');
        int slash = trimmed.LastIndexOf('/');
        if (slash < 0) return null;
        var name = trimmed[(slash + 1)..];
        if (!ValidNewName(name)) return null;
        var parent = Resolve(trimmed[..slash]);
        if (parent is not DirectoryInfo dir)
        {
            parentMissing = parent == null && trimmed[..slash].Split('/', StringSplitOptions.RemoveEmptyEntries).All(p => !BadName(p));
            return null;
        }
        var full = Path.Combine(dir.FullName, name);
        if (!Inside(full)) return null;
        // Istniejący, ale niewidoczny (dowiązanie, desktop.ini) - nie wolno go nadpisać.
        FileSystemInfo? existing = Directory.Exists(full) ? new DirectoryInfo(full) : File.Exists(full) ? new FileInfo(full) : null;
        if (existing != null && !Visible(existing)) return null;
        return (dir, full);
    }

    /// <summary>Nazwa nowego pliku: bez znaków niedozwolonych w systemie plików, na Windows bez kropki / spacji na końcu.</summary>
    public static bool ValidNewName(string name)
    {
        if (BadName(name) || name.Length > 255) return false;
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Any(ch => ch < ' ')) return false;
        if (OperatingSystem.IsWindows() && (name.IndexOfAny(new[] { '*', '?', '"', '<', '>', '|' }) >= 0 || name.EndsWith('.') || name.EndsWith(' '))) return false;
        return !name.EndsWith(UploadSuffix, StringComparison.OrdinalIgnoreCase);
    }

    public static bool BadName(string? n) => JailFileSystem.BadName(n);

    public bool Inside(string full)
    {
        try
        {
            var f = Path.GetFullPath(full).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return f.StartsWith(Root, PathCase);
        }
        catch
        {
            return false;
        }
    }

    public bool IsRoot(FileSystemInfo i) =>
        string.Equals(Path.GetFullPath(i.FullName).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, Root, PathCase);

    [DllImport("libc", SetLastError = true)]
    static extern int statx(int dirfd, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, uint mask, byte[] buf);

    /// <summary>
    /// <c>statx</c> bez chodzenia za dowiązaniem (Linux, Android; układ struktury stały): tryb pod 28, i-węzeł pod 32,
    /// urządzenie pod 136 i 140. Null = inny system albo nie ma wpisu.
    /// </summary>
    static byte[]? Stat(string path)
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsAndroid()) return null;
        try
        {
            var buf = new byte[256];
            // AT_FDCWD, AT_SYMLINK_NOFOLLOW, STATX_TYPE | STATX_INO
            return statx(-100, path, 0x100, 0x101, buf) == 0 ? buf : null;
        }
        catch (Exception e) when (e is EntryPointNotFoundException or DllNotFoundException)
        {
            return null; // starsza biblioteka C bez statx
        }
    }

    /// <summary>
    /// Potok, gniazdo albo urządzenie: to nie plik - otwarcie potoku, do którego nikt nie pisze, wisi bez końca, a .NET
    /// nie odróżnia go od zwykłego pliku.
    /// </summary>
    public static bool Special(string path) =>
        Stat(path) is { } s && (BitConverter.ToUInt16(s, 28) & 0xF000) is not (0x8000 or 0x4000 or 0xA000); // plik, folder, dowiązanie

    /// <summary>Urządzenie i i-węzeł wpisu; null = nieznane.</summary>
    public static (ulong Device, ulong Node)? Identity(string path) =>
        Stat(path) is { } s
            ? ((ulong)BitConverter.ToUInt32(s, 136) << 32 | BitConverter.ToUInt32(s, 140), BitConverter.ToUInt64(s, 32))
            : null;

    /// <summary>
    /// Czy obie ścieżki to ten sam wpis: identyczne albo różne tylko wielkością liter na Windows i na dyskach, które jej
    /// nie rozróżniają (exFAT, NTFS, CIFS pod Linuksem).
    /// </summary>
    public static bool SameEntry(string a, string b)
    {
        if (!string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return false;
        if (a == b || OperatingSystem.IsWindows()) return true;
        if (Identity(a) is not { } id || Identity(b) != id) return false;
        // Dwa twarde dowiązania różniące się wielkością liter to dwa wpisy - oba widać wtedy w folderze.
        var names = new DirectoryInfo(Path.GetDirectoryName(b)!).EnumerateFileSystemInfos().Select(e => e.Name).ToHashSet(StringComparer.Ordinal);
        return !(names.Contains(Path.GetFileName(a)) && names.Contains(Path.GetFileName(b)));
    }

    /// <summary>Czy <paramref name="folder"/> to któryś z folderów, w których (choćby głębiej) leży <paramref name="path"/>.</summary>
    public bool Holds(string folder, string path)
    {
        for (var p = Path.GetDirectoryName(path); p != null && Inside(p); p = Path.GetDirectoryName(p))
            if (SameEntry(p, folder)) return true;
        return false;
    }

    public static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    public static void Rename(string from, string to)
    {
        if (Directory.Exists(from)) Directory.Move(from, to);
        else File.Move(from, to);
    }

    /// <summary>Usunięcie pliku albo folderu z zawartością (dowiązania w środku usuwane jako dowiązania).</summary>
    public static void Delete(string path) => TreeDelete.Delete(path);

    /// <summary>
    /// Przeniesienie albo kopia w obrębie udostępnienia, z zastąpieniem <paramref name="dest"/>. To, co było pod celem,
    /// ginie dopiero po udanej operacji (po nieudanej wraca), a pod nazwą docelową nie zostaje połowa kopii.
    /// Zwraca false, gdy sprzątnięcie starego celu się nie udało (został obok pod wolną nazwą).
    /// </summary>
    public bool Replace(FileSystemInfo src, string dest, bool move, bool recursive)
    {
        var from = Path.GetFullPath(src.FullName).TrimEnd(Path.DirectorySeparatorChar);
        var parent = Path.GetDirectoryName(dest)!;
        string? old = null;
        if (Exists(dest))
        {
            old = TempUploadPath(parent);
            Rename(dest, old);
        }
        var temp = TempUploadPath(parent);
        try
        {
            if (move) Rename(from, dest);
            else
            {
                if (src is DirectoryInfo d) CopyFolder(d, temp, recursive);
                else File.Copy(from, temp);
                Rename(temp, dest);
            }
        }
        catch
        {
            try { if (Exists(temp)) Delete(temp); } catch { }
            // .NET przenosi plik jako nowa nazwa + skasowanie starej: po nieudanym kasowaniu zostają obie.
            try { if (move && File.Exists(dest) && Identity(dest) is { } id && Identity(from) == id) File.Delete(dest); } catch { }
            if (old != null) Rename(old, Exists(dest) ? FreeName(parent, Path.GetFileName(dest)) : dest);
            throw;
        }
        if (old == null) return true;
        try
        {
            Delete(old);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Rename(old, FreeName(parent, Path.GetFileName(dest)));
            return false;
        }
    }

    /// <summary>
    /// Bez dowiązań i junction (mogłyby prowadzić poza folder), bez potoków i urządzeń i bez plików systemowych
    /// Windows (desktop.ini).
    /// </summary>
    public static bool Visible(FileSystemInfo i)
    {
        try
        {
            if (i.LinkTarget != null) return false;
            if (i is FileInfo && Special(i.FullName)) return false;
            var a = i.Attributes;
            return !(a.HasFlag(FileAttributes.Hidden) && a.HasFlag(FileAttributes.System));
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Zawartość folderu do pokazania (bez dowiązań, plików systemowych i plików tymczasowych wysyłania).</summary>
    public IEnumerable<FileSystemInfo> Entries(DirectoryInfo dir)
    {
        FileSystemInfo[] all;
        try { all = dir.GetFileSystemInfos(); }
        catch { return Array.Empty<FileSystemInfo>(); }
        return all.Where(e => Visible(e) && !BadName(e.Name) && Inside(e.FullName)
            && !e.Name.EndsWith(UploadSuffix, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Ścieżka względna do dziennika („sub/plik.txt”).</summary>
    public string Relative(string full) => full.Length >= Root.Length ? full[Root.Length..].Replace('\\', '/') : full;

    /// <summary>Ścieżka w adresie („/sub/plik.txt”, foldery z ukośnikiem na końcu) - do odpowiedzi WebDAV.</summary>
    public string UrlPath(FileSystemInfo i)
    {
        if (IsRoot(i)) return "/";
        var rel = Relative(Path.GetFullPath(i.FullName).TrimEnd(Path.DirectorySeparatorChar));
        return "/" + rel + (i is DirectoryInfo ? "/" : "");
    }

    /// <summary>Plik tymczasowy wysyłania w folderze docelowym (ukryty na liście; podmiana po zapisaniu całości).</summary>
    public static string TempUploadPath(string dir) =>
        Path.Combine(dir, "." + Guid.NewGuid().ToString("N")[..8] + UploadSuffix);

    /// <summary>Wolna nazwa: istniejącego pliku nie nadpisujemy - „zdjęcie (2).jpg”.</summary>
    public static string FreeName(string dir, string name)
    {
        var path = Path.Combine(dir, name);
        if (!File.Exists(path) && !Directory.Exists(path)) return path;
        var stem = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        for (int i = 2; ; i++)
        {
            path = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!File.Exists(path) && !Directory.Exists(path)) return path;
        }
    }

    /// <summary>
    /// Zapisany plik tymczasowy pod wolną nazwą, bez nadpisywania także przy równoczesnych żądaniach. File.Move bez
    /// nadpisywania na Linuksie najpierw sprawdza, a potem zmienia nazwę (dwa żądania trafiały w tę samą i jeden plik
    /// ginął), więc nazwę rezerwujemy pustym plikiem - CreateNew jest niepodzielne.
    /// </summary>
    public static string MoveToFreeName(string temp, string dir, string name)
    {
        for (int i = 0; ; i++)
        {
            var path = FreeName(dir, name);
            try { new FileStream(path, FileMode.CreateNew, FileAccess.Write).Dispose(); }
            catch (IOException) when (i < 1000 && Exists(path)) { continue; }
            try { File.Move(temp, path, overwrite: true); }
            catch
            {
                File.Delete(path);
                throw;
            }
            return path;
        }
    }

    /// <summary>Otwarcie pliku do zipa (testy podstawiają plik z błędem odczytu).</summary>
    internal Func<string, Stream> OpenForZip { get; set; } =
        path => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    /// <summary>
    /// Folder do zipa (strumieniowo): puste foldery też, bez dowiązań; pliki, których nie da się czytać, pomijane.
    /// Błąd w połowie pliku to wyjątek - wołający nie domyka wtedy archiwum.
    /// </summary>
    public void AddFolder(ZipArchive zip, DirectoryInfo dir, string prefix, CancellationToken ct)
    {
        var entries = Entries(dir).ToList();
        if (entries.Count == 0 && prefix.Length > 0) zip.CreateEntry(prefix);
        var buffer = new byte[81920];
        foreach (var e in entries)
        {
            ct.ThrowIfCancellationRequested();
            if (e is DirectoryInfo d)
            {
                AddFolder(zip, d, prefix + d.Name + "/", ct);
                continue;
            }
            Stream? src = null;
            int n;
            try
            {
                src = OpenForZip(e.FullName);
                n = src.Read(buffer, 0, buffer.Length); // zanim powstanie wpis: zablokowany plik nie zostawia pustego
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                src?.Dispose();
                continue; // zablokowany albo bez dostępu - pomijamy
            }
            using (src)
            {
                var entry = zip.CreateEntry(prefix + e.Name, Compressible(e.Name) ? CompressionLevel.Fastest : CompressionLevel.NoCompression);
                try { entry.LastWriteTime = FileDate.Local(e); } catch { }
                using var dst = entry.Open();
                for (; n > 0; n = src.Read(buffer, 0, buffer.Length))
                {
                    ct.ThrowIfCancellationRequested(); // przerwane pobieranie dużego pliku nie czyta go do końca
                    dst.Write(buffer, 0, n);
                }
            }
        }
    }

    /// <summary>Zdjęcia, filmy, muzyka i archiwa są już skompresowane - pakowanie ich tylko zabiera czas.</summary>
    static bool Compressible(string name) =>
        !(Path.GetExtension(name).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".gif" or ".webp" or ".heic" or ".mp4" or ".mkv"
            or ".mov" or ".avi" or ".webm" or ".mp3" or ".m4a" or ".aac" or ".ogg" or ".opus" or ".flac" or ".zip" or ".7z" or ".rar"
            or ".gz" or ".xz" or ".bz2" or ".zst" or ".docx" or ".xlsx" or ".pptx" or ".pdf");

    /// <summary>Kopia folderu (WebDAV COPY): tylko widoczne wpisy, bez przechodzenia przez dowiązania.</summary>
    public void CopyFolder(DirectoryInfo src, string dst, bool recursive)
    {
        Directory.CreateDirectory(dst);
        if (!recursive) return;
        foreach (var e in Entries(src))
        {
            var target = Path.Combine(dst, e.Name);
            if (e is DirectoryInfo d) CopyFolder(d, target, true);
            else File.Copy(e.FullName, target, overwrite: false);
        }
    }
}
