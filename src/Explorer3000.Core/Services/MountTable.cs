namespace Explorer3000.Services;

/// <summary>Wiersz z <c>/proc/mounts</c> (Linux): źródło, punkt montowania, system plików, opcje.</summary>
public sealed record MountLine(string Source, string Root, string FsType, string Options);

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

    // Spacje i inne znaki w ścieżkach są zapisane ósemkowo (\040 = spacja).
    static string Unescape(string s) =>
        s.Replace("\\040", " ").Replace("\\011", "\t").Replace("\\012", "\n").Replace("\\134", "\\");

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

    /// <summary>Wpisy z <c>/proc/mounts</c> albo pusta lista (inny system, brak dostępu).</summary>
    public static List<MountLine> Read()
    {
        try { return Parse(File.ReadLines("/proc/mounts")); }
        catch { return []; }
    }
}
