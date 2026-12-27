using System.Text;

namespace Explorer3000.Services;

/// <summary>Punkt montowania: ścieżka i typ systemu plików (np. ext4, vfat, exfat, fuseblk, nfs).</summary>
public sealed record MountEntry(string MountPoint, string FsType);

/// <summary>
/// Informacje o systemach plików potrzebne analizie zajętości i synchronizacji: lista montowań (Linux,
/// <c>/proc/self/mountinfo</c>, bez wywołań <c>stat</c> - martwy montaż sieciowy nie zablokuje programu),
/// rozpoznanie FAT/exFAT (czas lokalny, rozdzielczość 2 s) i tego, czy folder rozróżnia wielkość liter.
/// </summary>
public static class FileSystems
{
    /// <summary>Montowania z <c>/proc/self/mountinfo</c>; pusta lista na Windows albo gdy pliku nie ma.</summary>
    public static List<MountEntry> Mounts(string file = "/proc/self/mountinfo")
    {
        var list = new List<MountEntry>();
        if (OperatingSystem.IsWindows()) return list;
        try
        {
            foreach (var line in File.ReadLines(file))
            {
                if (ParseMountInfo(line) is { } m) list.Add(m);
            }
        }
        catch { }
        return list;
    }

    /// <summary>Jeden wiersz mountinfo: „id rodzic maj:min korzeń punkt opcje [pola…] - typ źródło opcje”.</summary>
    public static MountEntry? ParseMountInfo(string line)
    {
        var parts = line.Split(' ');
        int dash = Array.IndexOf(parts, "-");
        if (parts.Length < 5 || dash < 6 || dash + 1 >= parts.Length) return null;
        return new MountEntry(Unescape(parts[4]), parts[dash + 1]);
    }

    /// <summary>Jądro zapisuje spację, tabulator, nową linię i \ jako \ooo (ósemkowo).</summary>
    public static string Unescape(string s)
    {
        if (!s.Contains('\\')) return s;
        var bytes = new List<byte>(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '\\' && IsOctal(s, i + 1))
            {
                bytes.Add((byte)Convert.ToInt32(s.Substring(i + 1, 3), 8));
                i += 3;
            }
            else bytes.AddRange(Encoding.UTF8.GetBytes(s[i].ToString()));
        }
        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    static bool IsOctal(string s, int at) =>
        at + 3 <= s.Length && s[at] is >= '0' and <= '3' && s[at + 1] is >= '0' and <= '7' && s[at + 2] is >= '0' and <= '7';

    /// <summary>Montowanie, na którym leży ścieżka (najdłuższy pasujący punkt).</summary>
    public static MountEntry? MountOf(string path, IReadOnlyList<MountEntry> mounts)
    {
        MountEntry? best = null;
        foreach (var m in mounts)
        {
            if (!IsSameOrUnder(path, m.MountPoint)) continue;
            if (best == null || m.MountPoint.Length >= best.MountPoint.Length) best = m; // późniejsze przesłaniają wcześniejsze
        }
        return best;
    }

    static bool IsSameOrUnder(string path, string dir)
    {
        if (dir == "/") return path.StartsWith('/');
        dir = dir.TrimEnd('/');
        return path.Length >= dir.Length && path.StartsWith(dir, StringComparison.Ordinal) &&
               (path.Length == dir.Length || path[dir.Length] == '/');
    }

    static readonly HashSet<string> FatTypes = new(StringComparer.OrdinalIgnoreCase) { "vfat", "msdos", "fat", "exfat", "umsdos" };

    // „fuseblk” to na Linuksie w praktyce NTFS przez ntfs-3g albo exFAT przez dawny sterownik FUSE.
    static readonly HashSet<string> NtfsTypes = new(StringComparer.OrdinalIgnoreCase) { "ntfs", "ntfs3", "fuseblk", "fuse.ntfs", "fuse.ntfs-3g" };

    /// <summary>
    /// Ścieżka (po rozwinięciu dowiązań) leży na dysku, który nie przechowuje uprawnień Uniksa: NTFS, FAT, exFAT.
    /// To, co system pokazuje przy plikach, wynika tam z opcji montowania.
    /// </summary>
    public static bool LacksPermissions(string realPath, IReadOnlyList<MountEntry> mounts) =>
        MountOf(realPath, mounts) is { } m && (FatTypes.Contains(m.FsType) || NtfsTypes.Contains(m.FsType));

    /// <summary>
    /// Folder leży na FAT/exFAT: czas zapisany w czasie lokalnym, więc po zmianie czasu letniego (albo na komputerze
    /// w innej strefie) wszystkie pliki wyglądają na przesunięte o pełną godzinę.
    /// </summary>
    public static bool IsFat(string path)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var root = Path.GetPathRoot(Path.GetFullPath(path));
                if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\")) return false;
                var format = new DriveInfo(root).DriveFormat;
                return format.StartsWith("FAT", StringComparison.OrdinalIgnoreCase) || format.Equals("exFAT", StringComparison.OrdinalIgnoreCase);
            }
            var m = MountOf(Path.GetFullPath(path), Mounts());
            return m != null && FatTypes.Contains(m.FsType);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>System plików, na którym leży folder („ext4”, „vfat”, na Windows „NTFS”, „FAT32”); null, gdy nie wiadomo.</summary>
    public static string? TypeOf(string folder)
    {
        try
        {
            if (!OperatingSystem.IsWindows()) return MountOf(FsEntry.RealPath(folder), Mounts())?.FsType;
            var root = Path.GetPathRoot(Path.GetFullPath(folder));
            return string.IsNullOrEmpty(root) || root.StartsWith(@"\\") ? null : new DriveInfo(root).DriveFormat;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    /// <summary>
    /// Czy istniejący folder rozróżnia wielkość liter w nazwach: próbny plik z małymi literami w nazwie
    /// i sprawdzenie, czy widać go pod nazwą z wielkimi. Gdy próby nie da się zrobić (brak zapisu) - po typie
    /// systemu plików (FAT/exFAT nie rozróżniają). Na Windows zawsze false.
    /// </summary>
    public static bool IsCaseSensitive(string dir)
    {
        if (OperatingSystem.IsWindows()) return false;
        try
        {
            var probe = Path.Combine(dir, $".e3k-case-{Guid.NewGuid():N}.tmp");
            using (File.Create(probe)) { }
            try
            {
                return !File.Exists(Path.Combine(dir, Path.GetFileName(probe).ToUpperInvariant()));
            }
            finally
            {
                try { File.Delete(probe); } catch { }
            }
        }
        catch
        {
            var m = MountOf(Path.GetFullPath(dir), Mounts());
            return m == null || !FatTypes.Contains(m.FsType);
        }
    }
}
