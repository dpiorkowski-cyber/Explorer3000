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
        if (n == 1) return "element";
        int last = n % 10, lastTwo = n % 100;
        return last is >= 2 and <= 4 && lastTwo is < 12 or > 14 ? "elementy" : "elementów";
    }

    public static string Count(int n) => $"{n} {Items(n)}";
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
        0 => "Komputer lokalny",
        1 => "Intranet",
        2 => "Zaufane",
        3 => "Internet",
        4 => "Niezaufane",
        _ => $"Strefa {zone}",
    };

    public static string? HostOf(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        return Uri.TryCreate(url, UriKind.Absolute, out var u) && !string.IsNullOrEmpty(u.Host) ? u.Host : null;
    }
}
