namespace Explorer3000.Services.Sync;

/// <summary>Ile miejsca potrzebuje synchronizacja na jednym dysku i ile jest wolne. Null = chmura albo serwer tego nie podaje.</summary>
public sealed record SyncRoom(string Folder, long Need, long? Free)
{
    /// <summary>Dysk chmury bez podanego rozmiaru zgłasza się jako pusty dysk 1 PB (rclone, sieciowe FUSE).</summary>
    const long Pretended = 1L << 50;

    public bool Short => Free is { } free && Need > free;

    /// <summary>„Potrzeba 842 MB, wolne 212 GB”.</summary>
    public string Text => Free is not { } free ? L.T($"Potrzeba {Fmt.Size(Need)}, wolne: nie wiadomo")
        : Short ? L.T($"Za mało miejsca: potrzeba {Fmt.Size(Need)}, wolne {Fmt.Size(free)}")
        : L.T($"Potrzeba {Fmt.Size(Need)}, wolne {Fmt.Size(free)}");

    /// <summary>
    /// Dyski, na które coś trafi, najpierw ten, na którym zostanie najmniej. Zastępowane pliki liczą się w całości, bo stare
    /// wersje zostają obok nowych (kosz albo folder wersji). Czyta dyski, także sieciowe: poza wątkiem okna.
    /// </summary>
    public static List<SyncRoom> Of(SyncPlan plan) => Of(plan, FreeOn, DiskOf);

    internal static List<SyncRoom> Of(SyncPlan plan, Func<string, long?> free, Func<string, string> disk)
    {
        var sides = plan.Pairs.Where(p => p.Fatal == null).SelectMany(p => new[]
        {
            (Folder: p.Pair.Right, Need: p.Actions.Where(a => a.Kind == SyncActionKind.CopyToRight).Sum(a => a.Bytes)),
            (Folder: p.Pair.Left, Need: p.Actions.Where(a => a.Kind == SyncActionKind.CopyToLeft).Sum(a => a.Bytes)),
        });
        return sides.Where(s => s.Need > 0)
            .GroupBy(s => disk(s.Folder))
            .Select(g => new SyncRoom(g.First().Folder, g.Sum(s => s.Need), free(g.First().Folder)))
            .OrderBy(r => r.Free is { } f ? f - r.Need : long.MaxValue)
            .ToList();
    }

    /// <summary>Folder celu może jeszcze nie istnieć: liczy się najbliższy, który jest.</summary>
    static string Existing(string folder)
    {
        while (!Directory.Exists(folder) && Path.GetDirectoryName(folder) is { Length: > 0 } parent) folder = parent;
        return folder;
    }

    static string DiskOf(string folder)
    {
        folder = Existing(folder);
        try { return FileIdentity.Of(folder, follow: true) is { } id ? id.Volume.ToString() : Path.GetPathRoot(folder) ?? folder; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return folder; }
    }

    static long? FreeOn(string folder)
    {
        try
        {
            var drive = new DriveInfo(Existing(folder));
            return drive.TotalSize is <= 0 or >= Pretended ? null : drive.AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException) { return null; }
    }
}
