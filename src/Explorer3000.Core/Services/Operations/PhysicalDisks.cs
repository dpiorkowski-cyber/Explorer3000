namespace Explorer3000.Services;

/// <summary>
/// Na jakich dyskach leżą ścieżki i który z nich ogranicza kopiowanie. Dwie operacje na tym samym wolnym dysku razem
/// trwają dłużej niż po kolei, a na dwóch różnych nie przeszkadzają sobie. Partycje, LUKS i LVM to wciąż ten sam dysk.
/// </summary>
public static class PhysicalDisks
{
    /// <summary>Folder z opisem dysków (testy podmieniają).</summary>
    internal const string SysBlock = "/sys/class/block";

    /// <summary>
    /// Dyski, na które trzeba czekać. Gdy jest wśród nich talerzowy, USB albo serwer, to tylko one: szybki dysk w tym
    /// komputerze nadąży za kilkoma wolnymi naraz (dwa pendrive'y zapisują się równocześnie).
    /// </summary>
    public static IReadOnlySet<string> Limiting(IEnumerable<string> paths) =>
        Limiting(paths, OperatingSystem.IsWindows() ? [] : MountTable.Read(), SysBlock);

    /// <summary>Dysk talerzowy, USB albo serwer: czytanie kilku plików naraz tylko go spowalnia.</summary>
    public static bool IsSlow(string path, out IReadOnlySet<string> disks)
    {
        var mounts = OperatingSystem.IsWindows() ? [] : MountTable.Read();
        var found = DisksOf(RootOf(path, mounts), SysBlock).ToList();
        disks = found.Select(d => d.Disk).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return found.Any(d => d.Slow);
    }

    /// <summary>
    /// Dwa różne urządzenia, na pewno: awaria jednego nie zabiera drugiego. Partycje tego samego dysku, obraz dysku
    /// (jego plik może leżeć obok) i dwie litery wbudowanych dysków w Windows to „nie wiadomo”, czyli false.
    /// </summary>
    public static bool AreDifferent(string a, string b) => AreDifferent(a, b, OperatingSystem.IsWindows() ? [] : MountTable.Read(), SysBlock);

    internal static bool AreDifferent(string a, string b, IReadOnlyList<MountLine> mounts, string sysBlock)
    {
        var (first, second) = (RootOf(a, mounts), RootOf(b, mounts));
        if (OperatingSystem.IsWindows())
            return first.Network != second.Network || !string.Equals(first.Source, second.Source, StringComparison.OrdinalIgnoreCase) && IsRemovable(first.Source) != IsRemovable(second.Source);
        if (!Known(first) || !Known(second)) return false;
        var disks = DisksOf(first, sysBlock).Select(d => d.Disk).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var others = DisksOf(second, sysBlock).Select(d => d.Disk).ToList();
        return disks.Count > 0 && others.Count > 0 && !disks.Overlaps(others) && !disks.Concat(others).Any(d => d.StartsWith("loop", StringComparison.Ordinal));

        static bool Known((string Source, bool Network) root) => root.Network || root.Source.StartsWith("/dev/", StringComparison.Ordinal);
    }

    internal static IReadOnlySet<string> Limiting(IEnumerable<string> paths, IReadOnlyList<MountLine> mounts, string sysBlock)
    {
        var all = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        // Połączenie z menedżera hostów i dysk sieciowy z tego samego serwera to jedno łącze.
        foreach (var uri in paths.Where(RemotePath.IsRemote))
            if (RemotePath.TryParse(uri, out var remote)) all[ServerOf(remote.Host)] = true;
        foreach (var root in paths.Where(p => !RemotePath.IsRemote(p)).Select(p => RootOf(p, mounts)).Distinct())
            foreach (var (disk, slow) in DisksOf(root, sysBlock)) all[disk] = slow;
        var slowOnes = all.Where(d => d.Value).Select(d => d.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return slowOnes.Count > 0 ? slowOnes : all.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Czy kopia z tych folderów do <paramref name="target"/> będzie klonem (<see cref="UnixCopy.TryClone"/>), gotowym
    /// w chwilę: wszystko na jednym btrfs albo XFS, także w różnych podwoluminach.
    /// </summary>
    public static bool CanClone(IEnumerable<string> folders, string target)
    {
        if (!UnixCopy.Supported) return false;
        var mounts = MountTable.Read();
        return MountOf(target, mounts) is { FsType: "btrfs" or "xfs" or "bcachefs" } to
               && folders.All(f => MountOf(f, mounts) is { } from && from.Source == to.Source && from.FsType == to.FsType);
    }

    static MountLine? MountOf(string path, IReadOnlyList<MountLine> mounts)
    {
        var real = RealExisting(path);
        MountLine? best = null;
        foreach (var m in mounts)
        {
            if (!PathUtil.IsSameOrInside(real, m.Root)) continue;
            if (best == null || m.Root.Length >= best.Root.Length) best = m; // późniejsze przesłaniają wcześniejsze
        }
        return best;
    }

    /// <summary>Źródło montowania (Linux) albo litera dysku (Windows).</summary>
    static (string Source, bool Network) RootOf(string path, IReadOnlyList<MountLine> mounts)
    {
        if (OperatingSystem.IsWindows())
        {
            var root = Path.GetPathRoot(path) ?? path;
            return (root, root.StartsWith(@"\\", StringComparison.Ordinal));
        }
        return MountOf(path, mounts) is { } mount ? (mount.Source, MountTable.IsNetwork(mount.FsType)) : ("", false);
    }

    /// <summary>Ścieżka po dowiązaniach; gdy celu jeszcze nie ma, rozwija to, co istnieje.</summary>
    static string RealExisting(string path)
    {
        for (var p = path; p != null; p = Path.GetDirectoryName(p))
            if (Directory.Exists(p) || File.Exists(p)) return Path.Join(FsEntry.RealPath(p), path[p.Length..]);
        return path;
    }

    static IEnumerable<(string Disk, bool Slow)> DisksOf((string Source, bool Network) root, string sysBlock)
    {
        if (root.Network) return [(ServerOf(root.Source), true)];
        if (OperatingSystem.IsWindows()) return [(root.Source, IsRemovable(root.Source))];
        if (!root.Source.StartsWith("/dev/", StringComparison.Ordinal)) return [(root.Source, false)]; // np. tmpfs
        var found = new Dictionary<string, bool>();
        Collect(Path.GetFileName(FsEntry.RealPath(root.Source)), sysBlock, found, 0);
        return found.Select(d => (d.Key, d.Value));
    }

    static void Collect(string name, string sysBlock, Dictionary<string, bool> found, int depth)
    {
        var dir = Path.Combine(sysBlock, name);
        try
        {
            var slaves = Path.Combine(dir, "slaves"); // LUKS, LVM, RAID: dyski pod spodem
            if (depth < 8 && Directory.Exists(slaves) && Directory.GetFileSystemEntries(slaves) is { Length: > 0 } below)
            {
                foreach (var b in below) Collect(Path.GetFileName(b), sysBlock, found, depth + 1);
                return;
            }
            var real = Directory.Exists(dir) ? FsEntry.RealPath(dir) : dir;
            if (File.Exists(Path.Combine(dir, "partition"))) real = Path.GetDirectoryName(real)!;
            bool spins = Read(Path.Combine(real, "queue", "rotational")) == "1";
            found[Path.GetFileName(real)] = spins || real.Contains("/usb", StringComparison.Ordinal) || Read(Path.Combine(real, "removable")) == "1";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            found[name] = false;
        }
    }

    static string? Read(string file)
    {
        try { return File.Exists(file) ? File.ReadAllText(file).Trim() : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    static bool IsRemovable(string root)
    {
        try { return new DriveInfo(root).DriveType is DriveType.Removable or DriveType.Network; }
        catch (Exception ex) when (ex is IOException or ArgumentException) { return false; }
    }

    /// <summary>„nas:/filmy”, „//nas/filmy” i „jan@nas:/dane” to jeden serwer: liczy się łącze do niego.</summary>
    static string ServerOf(string source)
    {
        var s = source.Replace('\\', '/').TrimStart('/');
        int end = s.IndexOfAny([':', '/']);
        if (end > 0) s = s[..end];
        return "server:" + s[(s.LastIndexOf('@') + 1)..].ToLowerInvariant();
    }
}
