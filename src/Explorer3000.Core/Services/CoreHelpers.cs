using System.IO;

namespace Explorer3000.Services;

public static class Fmt
{
    public static string Size(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        double kb = bytes / 1024.0;
        if (kb < 1024) return $"{Math.Ceiling(kb):N0} KB";
        double mb = kb / 1024.0;
        if (mb < 1024) return $"{mb:N1} MB";
        double gb = mb / 1024.0;
        if (gb < 1024) return $"{gb:N1} GB";
        return $"{gb / 1024.0:N1} TB";
    }

    /// <summary>1 element, 2 elementy, 5 elementów, 22 elementy...</summary>
    public static string Items(int n)
    {
        return L.Pl(n, "element", "elementy", "elementów");
    }

    public static string Count(int n) => $"{n} {Items(n)}";
}

/// <summary>Rodzaje plików po rozszerzeniu, wspólne dla obu systemów.</summary>
public static class FileKinds
{
    /// <summary>Archiwa i obrazy płyt: ikona w innym kolorze niż folder, żeby się nie myliły.</summary>
    public static readonly HashSet<string> Archives = new(StringComparer.OrdinalIgnoreCase)
    {
        ".zip", ".7z", ".rar", ".tar", ".gz", ".tgz", ".xz", ".txz", ".bz2", ".tbz2", ".zst", ".lz", ".lzma", ".cab",
        ".deb", ".rpm", ".iso", ".img", ".appimage",
    };

    public static bool IsArchive(string name) => Archives.Contains(Path.GetExtension(name));
}

/// <summary>Operacje na ścieżkach działające na Windows (bez rozróżniania wielkości liter) i Linuxie (z rozróżnianiem).</summary>
public static class PathUtil
{
    public static readonly StringComparison Cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    public static readonly StringComparer Comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    static readonly char[] Separators = { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar };

    public static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    /// <summary>Pełna ścieżka bez końcowego separatora (poza katalogiem głównym).</summary>
    public static string Normalize(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full) ?? "";
        return full.Length > root.Length ? full.TrimEnd(Separators) : full;
    }

    public static bool SamePath(string? a, string? b)
    {
        if (a == null || b == null) return false;
        var x = a.TrimEnd(Separators);
        var y = b.TrimEnd(Separators);
        return string.Equals(x, y, Cmp);
    }

    public static bool IsSameOrInside(string child, string parent)
    {
        child = Normalize(child);
        parent = Normalize(parent);
        return SamePath(child, parent) ||
               child.StartsWith(parent.TrimEnd(Separators) + Path.DirectorySeparatorChar, Cmp);
    }

    public static bool SameVolume(string a, string b) =>
        string.Equals(Path.GetPathRoot(Path.GetFullPath(a)), Path.GetPathRoot(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Przeciąganie domyślnie kopiuje (jak Eksplorator Windows), gdy coś przechodzi między serwerem a dyskiem
    /// albo między różnymi dyskami / udziałami (np. dysk lokalny → <c>\\IP\udział</c>, na Linuksie → udział z gvfs).
    /// W obrębie jednego dysku domyślnie przenosi.
    /// </summary>
    public static bool DragCopiesByDefault(IEnumerable<string> paths, string target)
    {
        // Z archiwum tylko kopia (archiwa są tylko do odczytu).
        if (paths.Any(Archives.IsInside)) return true;
        // W obrębie jednego serwera (to samo połączenie) przenosi - na serwerze to zwykła zmiana nazwy.
        if (RemotePath.IsRemote(target))
            return !RemotePath.TryParse(target, out var tr)
                || paths.Any(p => !RemotePath.TryParse(p, out var pr) || !string.Equals(pr.Authority, tr.Authority, StringComparison.OrdinalIgnoreCase));
        string? t = null;
        foreach (var p in paths)
        {
            if (RemotePath.IsRemote(p)) return true;
            try
            {
                t ??= VolumeOf(target);
                if (!string.Equals(VolumeOf(p), t, Cmp)) return true;
            }
            catch { return true; }
        }
        return false;
    }

    static (DateTime At, string[] Mounts)? _mounts;

    /// <summary>Wolumin ścieżki: Windows - korzeń (C:\, \\serwer\udział); Linux - punkt montowania, a w gvfs osobny udział.</summary>
    internal static string VolumeOf(string path)
    {
        var full = Path.GetFullPath(path);
        if (OperatingSystem.IsWindows()) return Path.GetPathRoot(full) ?? full;
        // gvfs to jeden punkt montowania dla wszystkich serwerów: udział = pierwszy katalog pod nim.
        int g = full.IndexOf("/gvfs/", StringComparison.Ordinal);
        if (g >= 0)
        {
            int end = full.IndexOf('/', g + 6);
            return end < 0 ? full : full[..end];
        }
        if (_mounts is not { } m || DateTime.UtcNow - m.At > TimeSpan.FromSeconds(10))
        {
            string[] list;
            try { list = DriveInfo.GetDrives().Select(d => d.RootDirectory.FullName.TrimEnd('/')).ToArray(); }
            catch { list = []; }
            _mounts = m = (DateTime.UtcNow, list);
        }
        return m.Mounts.Where(r => full == r || full.StartsWith(r + "/", StringComparison.Ordinal) || r == "")
            .OrderByDescending(r => r.Length).FirstOrDefault() ?? "/";
    }

    /// <summary>"raport.pdf" -> "raport (2).pdf" (lub kolejny wolny numer).</summary>
    public static string UniqueName(string path, bool isDirectory)
    {
        var dir = Path.GetDirectoryName(path)!;
        var file = Path.GetFileName(path);
        var name = isDirectory ? file : Path.GetFileNameWithoutExtension(file);
        var ext = isDirectory ? "" : Path.GetExtension(file);
        for (int i = 2; ; i++)
        {
            var candidate = Path.Combine(dir, $"{name} ({i}){ext}");
            if (!Exists(candidate)) return candidate;
        }
    }

    public static void Move(string src, string dst)
    {
        if (Directory.Exists(src)) Directory.Move(src, dst);
        else File.Move(src, dst);
    }

    public static string DisplayName(string folder)
    {
        if (RemotePath.IsRemote(folder)) return RemotePath.Name(folder);
        var name = Path.GetFileName(folder.TrimEnd(Separators));
        return string.IsNullOrEmpty(name) ? folder : name;
    }
}

/// <summary>Sortowanie "naturalne" jak w eksploratorach: plik2 przed plik10, bez wielkości liter.</summary>
public static class NaturalComparer
{
    public static int Compare(string? a, string? b)
    {
        if (ReferenceEquals(a, b)) return 0;
        if (a == null) return -1;
        if (b == null) return 1;

        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            char ca = a[i], cb = b[j];
            if (char.IsDigit(ca) && char.IsDigit(cb))
            {
                int si = i, sj = j;
                while (si < a.Length && a[si] == '0') si++;
                while (sj < b.Length && b[sj] == '0') sj++;
                int ei = si, ej = sj;
                while (ei < a.Length && char.IsDigit(a[ei])) ei++;
                while (ej < b.Length && char.IsDigit(b[ej])) ej++;
                int lenA = ei - si, lenB = ej - sj;
                if (lenA != lenB) return lenA.CompareTo(lenB);
                for (int k = 0; k < lenA; k++)
                {
                    int d = a[si + k].CompareTo(b[sj + k]);
                    if (d != 0) return d;
                }
                i = ei;
                j = ej;
                continue;
            }
            int c = string.Compare(a, i, b, j, 1, StringComparison.CurrentCultureIgnoreCase);
            if (c != 0) return c;
            i++;
            j++;
        }
        return (a.Length - i).CompareTo(b.Length - j);
    }
}

/// <summary>Teksty do kolumn analizy, wspólne dla obu systemów.</summary>
public static class AnalysisText
{
    public static string ZoneName(int zone) => zone switch
    {
        0 => L.T("Komputer lokalny"),
        1 => L.T("Intranet"),
        2 => L.T("Zaufane"),
        3 => L.T("Internet"),
        4 => L.T("Niezaufane"),
        _ => L.T($"Strefa {zone}"),
    };

    public static string? HostOf(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        return Uri.TryCreate(url, UriKind.Absolute, out var u) && !string.IsNullOrEmpty(u.Host) ? u.Host : null;
    }
}
