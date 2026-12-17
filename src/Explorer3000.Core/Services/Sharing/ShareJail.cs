using System.IO.Compression;

namespace Explorer3000.Services.Sharing;

/// <summary>
/// Pliki udostępnionego folderu widziane przez stronę HTTPS, WebDAV i jednorazowe linki: nic poza folderem (nazwy
/// z <c>/ \ : \0</c>, <c>.</c> i <c>..</c> odrzucane, pełna ścieżka sprawdzana), dowiązania i junction ukryte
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

    /// <summary>Bez dowiązań i junction (mogłyby prowadzić poza folder) i bez plików systemowych Windows (desktop.ini).</summary>
    public static bool Visible(FileSystemInfo i)
    {
        try
        {
            if (i.LinkTarget != null) return false;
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

    /// <summary>Folder do zipa (strumieniowo): puste foldery też, bez dowiązań; pliki zablokowane pomijane.</summary>
    public void AddFolder(ZipArchive zip, DirectoryInfo dir, string prefix, CancellationToken ct)
    {
        var entries = Entries(dir).ToList();
        if (entries.Count == 0 && prefix.Length > 0) zip.CreateEntry(prefix);
        foreach (var e in entries)
        {
            ct.ThrowIfCancellationRequested();
            if (e is DirectoryInfo d)
            {
                AddFolder(zip, d, prefix + d.Name + "/", ct);
                continue;
            }
            FileStream src;
            try { src = new FileStream(e.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }
            catch { continue; } // zablokowany albo bez dostępu - pomijamy
            using (src)
            {
                var entry = zip.CreateEntry(prefix + e.Name, Compressible(e.Name) ? CompressionLevel.Fastest : CompressionLevel.NoCompression);
                try { entry.LastWriteTime = e.LastWriteTime; } catch { }
                using var dst = entry.Open();
                src.CopyTo(dst);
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
