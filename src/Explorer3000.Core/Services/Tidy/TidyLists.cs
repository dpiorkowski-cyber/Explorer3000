namespace Explorer3000.Services;

/// <summary>Gotowe listy sum, które mogą dotyczyć porządkowanego folderu: jego własne i te obok obrazu dysku, z którego pochodzi.</summary>
public static class TidyLists
{
    public static IReadOnlyList<string> Near(string source, string sys = "/sys/block") => Near(source, MountTable.Read(), sys);

    internal static IReadOnlyList<string> Near(string source, IReadOnlyList<MountLine> mounts, string sys)
    {
        source = PathUtil.Normalize(source);
        var folders = new List<string> { source };
        var mount = mounts.Where(m => PathUtil.IsSameOrInside(source, m.Root)).MaxBy(m => m.Root.Length);
        if (mount != null && BackingFile(mount.Source, sys) is { } image && Path.GetDirectoryName(image) is { } beside) folders.Add(beside);

        var lists = new List<string>();
        foreach (var folder in folders.Distinct(PathUtil.Comparer))
        {
            try { lists.AddRange(Directory.EnumerateFiles(folder).Where(f => IsSha256(Path.GetFileName(f)))); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        lists.Sort(PathUtil.Comparer);
        return lists;
    }

    static bool IsSha256(string name) => Checksums.IsList(name) && name.Contains("sha256", StringComparison.OrdinalIgnoreCase);

    /// <summary>Plik, z którego jest urządzenie loop albo jego partycja (<c>/dev/loop0p2</c>).</summary>
    static string? BackingFile(string device, string sys)
    {
        const string prefix = "/dev/loop";
        if (!device.StartsWith(prefix, StringComparison.Ordinal)) return null;
        var number = string.Concat(device[prefix.Length..].TakeWhile(char.IsAsciiDigit));
        if (number.Length == 0) return null;
        try
        {
            var path = File.ReadAllText(Path.Combine(sys, "loop" + number, "loop", "backing_file")).TrimEnd('\n');
            return File.Exists(path) ? path : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}
