using System.Runtime.InteropServices;
using System.Text;

namespace Explorer3000.Services;

/// <summary>Dysk albo serwer podłączony w środku folderu: ścieżka (jak w tym folderze) i co to jest.</summary>
public sealed record MountedPoint(string Path, string Description);

/// <summary>Przenoszony folder i to, co jest w nim podłączone.</summary>
public sealed record MountedSource(string Source, IReadOnlyList<MountedPoint> Points);

/// <summary>
/// Dyski i serwery podłączone w środku folderów: Linux - tabela montowań, Windows - punkty montowania woluminów
/// w folderach (junction na wolumin; zwykłe junctiony i dowiązania to nie dyski).
/// </summary>
public static class MountedDisks
{
    /// <summary>Najbardziej zewnętrzne punkty montowania ściśle wewnątrz folderu (sam folder się nie liczy).</summary>
    public static List<MountedPoint> Inside(string folder, CancellationToken ct = default)
    {
        if (FsEntry.LinkTarget(folder) != null || !Directory.Exists(folder)) return [];
        var found = OperatingSystem.IsWindows() ? WindowsInside(folder, ct)
            : OperatingSystem.IsLinux() ? LinuxInside(folder) : [];
        var list = new List<MountedPoint>();
        foreach (var point in found.OrderBy(p => p.Path.Length).ThenBy(p => p.Path, StringComparer.Ordinal))
            if (!list.Any(outer => PathUtil.IsSameOrInside(point.Path, outer.Path))) list.Add(point);
        return list;
    }

    /// <summary>Czy folder sam jest punktem montowania (dyskiem).</summary>
    public static bool IsMountPoint(string folder)
    {
        // Windows przed sprawdzeniem dowiązań: podłączony dysk to też junction, tyle że prowadzi do woluminu.
        if (OperatingSystem.IsWindows())
            return Directory.Exists(folder) && WinNative.IsJunction(folder) && new DirectoryInfo(folder).LinkTarget is { } target && IsVolumeTarget(target);
        if (!OperatingSystem.IsLinux() || FsEntry.LinkTarget(folder) != null) return false;
        var real = FsEntry.RealPath(folder);
        return MountTable.Read().Any(m => m.Root == real);
    }

    /// <summary>
    /// Wyjątek, gdy folder jest dyskiem albo ma dysk gdzieś w środku: usuwanie zabrałoby go razem z folderem.
    /// W Windows przegląda całe drzewo, więc poza wątkiem okna.
    /// </summary>
    public static void RefuseDelete(string path, CancellationToken ct = default)
    {
        if ((IsMountPoint(path) ? path : Inside(path, ct).FirstOrDefault()?.Path) is { } mount) throw new MountedInsideException(mount);
    }

    /// <summary>Bieżące punkty montowania (Linux) - do porównania, czy w trakcie operacji pojawił się nowy.</summary>
    internal static HashSet<string> Roots() =>
        OperatingSystem.IsLinux() ? MountTable.Read().Select(m => m.Root).ToHashSet(StringComparer.Ordinal) : new(StringComparer.Ordinal);

    /// <summary>
    /// Punkt montowania, który przybył od <paramref name="before"/> i na którym leży teraz ścieżka; null - nic takiego.
    /// </summary>
    internal static string? Appeared(IReadOnlySet<string> before, string path)
    {
        if (!OperatingSystem.IsLinux()) return null;
        var fresh = MountTable.Read().Where(m => !before.Contains(m.Root)).Select(m => m.Root).ToList();
        if (fresh.Count == 0) return null;
        var real = Real(path);
        return fresh.FirstOrDefault(root => PathUtil.IsSameOrInside(real, root));
    }

    /// <summary>Punkt montowania gdzieś pod <paramref name="folder"/>, na którym leży ścieżka; null - ścieżka nie jest na takim dysku.</summary>
    internal static string? Below(string folder, string path)
    {
        if (!OperatingSystem.IsLinux())
        {
            if (!OperatingSystem.IsWindows()) return null;
            for (var p = path; p != null && !PathUtil.SamePath(p, folder) && PathUtil.IsSameOrInside(p, folder); p = System.IO.Path.GetDirectoryName(p))
                if (Directory.Exists(p) && IsMountPoint(p)) return p;
            return null;
        }
        var top = FsEntry.RealPath(folder);
        var real = Real(path);
        return MountTable.Read().Select(m => m.Root)
            .FirstOrDefault(root => root != top && PathUtil.IsSameOrInside(root, top) && PathUtil.IsSameOrInside(real, root));
    }

    /// <summary>Rozwinięte foldery po drodze; samego elementu (np. dowiązania) nie śledzi.</summary>
    static string Real(string path) => System.IO.Path.GetDirectoryName(path) is { } parent
        ? System.IO.Path.Combine(FsEntry.RealPath(parent), System.IO.Path.GetFileName(path))
        : path;

    static IEnumerable<MountedPoint> LinuxInside(string folder)
    {
        var real = FsEntry.RealPath(folder);
        var inside = real == "/" ? "/" : real + "/";
        foreach (var m in MountTable.Read())
            if (m.Root.StartsWith(inside, StringComparison.Ordinal))
                yield return new MountedPoint(System.IO.Path.Combine(folder, m.Root[inside.Length..]), Describe(m.Source, m.FsType));
    }

    /// <summary>Np. „jan@nas:/dane, sshfs” albo „/dev/sdb1, exfat”.</summary>
    internal static string Describe(string source, string fsType)
    {
        var type = fsType.StartsWith("fuse.", StringComparison.Ordinal) ? fsType[5..] : fsType;
        return source.Length == 0 || source == "none" || source == type ? type : $"{PathUtil.Printable(source)}, {type}";
    }

    /// <summary>Cel junctiona to wolumin (dysk podłączony w folderze), nie zwykły folder.</summary>
    internal static bool IsVolumeTarget(string target)
    {
        if (target.StartsWith(@"\??\", StringComparison.Ordinal) || target.StartsWith(@"\\?\", StringComparison.Ordinal)) target = target[4..];
        return target.StartsWith("Volume{", StringComparison.OrdinalIgnoreCase)
            || target.StartsWith(@"GLOBALROOT\Device\", StringComparison.OrdinalIgnoreCase)
            || target.StartsWith(@"\Device\", StringComparison.OrdinalIgnoreCase);
    }

    static IEnumerable<MountedPoint> WindowsInside(string folder, CancellationToken ct)
    {
        var options = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = true };
        var found = new List<MountedPoint>();
        var stack = new Stack<string>();
        stack.Push(folder);
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                foreach (var dir in new DirectoryInfo(stack.Pop()).EnumerateDirectories("*", options))
                {
                    if ((dir.Attributes & FileAttributes.ReparsePoint) == 0 || dir.LinkTarget is not { } target) stack.Push(dir.FullName);
                    else if (OperatingSystem.IsWindows() && WinNative.IsJunction(dir.FullName) && IsVolumeTarget(target)) found.Add(new MountedPoint(dir.FullName, VolumeName(dir.FullName)));
                    // Inne junctiony i dowiązania: nie wchodzimy.
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return found;
    }

    /// <summary>Etykieta i system plików woluminu, np. „Kopie, NTFS”.</summary>
    static string VolumeName(string mountPoint)
    {
        try
        {
            var label = new StringBuilder(261);
            var system = new StringBuilder(261);
            if (GetVolumeInformationW(mountPoint.TrimEnd('\\') + "\\", label, label.Capacity, out _, out _, out _, system, system.Capacity))
                return label.Length > 0 ? $"{PathUtil.Printable(label.ToString())}, {system}" : system.ToString();
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
        return L.T("dysk");
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool GetVolumeInformationW(string root, StringBuilder label, int labelSize, out uint serial, out uint maxName,
        out uint flags, StringBuilder system, int systemSize);
}
