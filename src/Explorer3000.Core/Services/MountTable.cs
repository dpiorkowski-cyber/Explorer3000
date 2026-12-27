namespace Explorer3000.Services;

/// <summary>Wiersz z <c>/proc/mounts</c> (Linux): źródło, punkt montowania, system plików, opcje.</summary>
public sealed record MountLine(string Source, string Root, string FsType, string Options)
{
    public bool IsReadOnly => Options.Split(',').Contains("ro");
}

/// <summary>
/// Tabela montowań Linuksa bez dostępu do systemu (testowalna): odczyt <c>/proc/mounts</c> i wybór punktów, które
/// są osobnymi dyskami. Na btrfs (CachyOS, Fedora, openSUSE) jedna partycja jest zamontowana wiele razy jako
/// podwolumeny (<c>/</c>, <c>/home</c>, <c>/root</c>, <c>/srv</c>, <c>/var/log</c>, <c>/var/cache</c>) - to jeden dysk,
/// więc pokazujemy tylko jego najpłytszy punkt montowania (jak Dolphin i Eksplorator Windows).
/// </summary>
public static class MountTable
{
    public static List<MountLine> Parse(IEnumerable<string> lines)
    {
        var list = new List<MountLine>();
        foreach (var line in lines)
        {
            var f = line.Split(' ');
            if (f.Length < 4) continue;
            list.Add(new MountLine(Unescape(f[0]), Unescape(f[1]), f[2], f[3]));
        }
        return list;
    }

    // Spacje i inne znaki w ścieżkach są zapisane ósemkowo (\040 = spacja, w źródle też \043 = #). Jeden przebieg,
    // żeby rozkodowany ukośnik (\134) nie utworzył kolejnej sekwencji.
    static string Unescape(string s) => !s.Contains('\\') ? s
        : System.Text.RegularExpressions.Regex.Replace(s, @"\\([0-3][0-7]{2})", m => ((char)Convert.ToInt32(m.Groups[1].Value, 8)).ToString());

    /// <summary>
    /// Punkty montowania, które są tylko kolejnym widokiem dysku pokazanego już wyżej: to samo urządzenie
    /// (<c>/dev/…</c>, także <c>/dev/mapper/…</c> dla LUKS) zamontowane w kilku miejscach - zostaje najpłytszy
    /// (najkrótsza ścieżka, przy remisie pierwszy). Źródła spoza <c>/dev</c> (sieć, FUSE, rclone) nie są łączone.
    /// </summary>
    public static HashSet<string> Duplicates(IEnumerable<MountLine> entries)
    {
        var hidden = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in entries.Where(e => e.Source.StartsWith("/dev/", StringComparison.Ordinal))
                     .GroupBy(e => e.Source, StringComparer.Ordinal))
        {
            var keep = group.OrderBy(e => e.Root == "/" ? 0 : 1).ThenBy(e => e.Root.Count(c => c == '/'))
                .ThenBy(e => e.Root.Length).First();
            foreach (var e in group)
                if (!ReferenceEquals(e, keep) && e.Root != keep.Root) hidden.Add(e.Root);
        }
        return hidden;
    }

    /// <summary>
    /// Udział sieciowy albo FUSE po typie z tabeli montowań: sekcja „Sieć”, a odczyt może wisieć, gdy druga strona nie
    /// odpowiada. Bez „fuseblk” (NTFS przez ntfs-3g): to dysk w tym komputerze. Oceny .NET (<see cref="DriveInfo.DriveType"/>,
    /// <see cref="DriveInfo.DriveFormat"/>) tu nie używamy: „fuseblk” uznaje za sieć, a przy dysku ze spacją
    /// w nazwie podaje typ folderu nadrzędnego (dla /run/media jest to tmpfs).
    /// </summary>
    public static bool IsNetwork(string fsType) => fsType != "fuseblk" &&
        (fsType.StartsWith("fuse", StringComparison.Ordinal) ||
         fsType is "nfs" or "nfs4" or "cifs" or "smb3" or "smbfs" or "rclone" or "9p" or "ceph" or "afs" or "davfs" or "glusterfs");

    /// <summary>
    /// Punkty montowania (Windows: litery dysków). Zamiast <see cref="DriveInfo.GetDrives"/>: na Linuksie .NET 10 podaje
    /// tam nazwy w zapisie ósemkowym (<c>/run/media/ola/MÓJ\040DYSK</c>), więc dysk ze spacją w nazwie nie istnieje.
    /// </summary>
    public static IReadOnlyList<string> Roots()
    {
        var table = OperatingSystem.IsWindows() ? [] : Read();
        return table.Count > 0
            ? table.Select(e => e.Root).Distinct(StringComparer.Ordinal).ToList()
            : DriveInfo.GetDrives().Select(d => d.Name).ToList();
    }

    /// <summary>
    /// Punkt montowania dysku, na którym ma leżeć <paramref name="path"/>, a który teraz nie jest zamontowany; null, gdy
    /// jest albo nie wiadomo o żadnym. Liczą się wpisy z fstab i foldery dysków wymiennych (<c>/run/media/ola/DYSK</c>,
    /// <c>/media/DYSK</c>): zapis w takim miejscu trafiłby na dysk systemowy.
    /// </summary>
    /// <param name="inUse">Folder dysku wymiennego istnieje i coś w nim jest: zwykły folder, a nie pusty punkt montowania.</param>
    public static string? NotMounted(string path, IEnumerable<string> fstab, IEnumerable<string> mounted, Func<string, bool>? inUse = null)
    {
        var full = Path.TrimEndingDirectorySeparator(path);
        bool Under(string root) => root == "/" || full == root || full.StartsWith(root + "/", StringComparison.Ordinal);
        var there = mounted.Where(Under).OrderByDescending(r => r.Length).FirstOrDefault() ?? "/";
        // Punkt głębszy niż to, co jest zamontowane na tej ścieżce.
        bool Missing(string root) => Under(root) && root.Length > there.Length;
        var entry = Parse(fstab.Where(l => !l.TrimStart().StartsWith('#')).Select(l => string.Join(' ', l.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries))))
            .Select(e => Path.TrimEndingDirectorySeparator(e.Root))
            .Where(r => r.StartsWith('/') && Missing(r)).OrderByDescending(r => r.Length).FirstOrDefault();
        if (entry != null) return entry;
        var f = full.Split('/'); // "", "run", "media", "ola", "DYSK"
        var removable = f is ["", "run", "media", _, _, ..] ? string.Join('/', f[..5]) : f is ["", "media", _, ..] ? string.Join('/', f[..3]) : null;
        // /media/ola/DYSK (Debian, Ubuntu): wystarczy, że zamontowane jest coś poniżej /media.
        return removable != null && !there.StartsWith("/media/", StringComparison.Ordinal) && Missing(removable) && inUse?.Invoke(removable) != true ? removable : null;
    }

    /// <summary>To samo dla tego komputera (poza Linuksem zawsze null).</summary>
    public static string? NotMounted(string path)
    {
        if (!OperatingSystem.IsLinux() || !Path.IsPathFullyQualified(path) || Read() is not { Count: > 0 } table) return null;
        string[] fstab;
        try { fstab = File.ReadAllLines("/etc/fstab"); }
        catch { fstab = []; }
        return NotMounted(path, fstab, table.Select(e => e.Root), folder =>
        {
            try { return Directory.EnumerateFileSystemEntries(folder).Any(); }
            catch { return false; }
        });
    }

    /// <summary>Wpisy z <c>/proc/mounts</c> albo pusta lista (inny system, brak dostępu).</summary>
    public static List<MountLine> Read()
    {
        try { return Parse(File.ReadLines("/proc/mounts")); }
        catch { return []; }
    }
}
