using System.Globalization;

namespace Explorer3000.Services;

/// <summary>Pliki usunięte przy jednym wykonaniu planu.</summary>
public sealed record TidyBatch(string Path, DateTime When, int Files, long Size);

/// <summary>
/// Kwarantanna: usuwane w Porządkach pliki trafiają do folderu w porządkowanym miejscu, na tym samym dysku, więc od razu
/// i bez kopiowania. Znikają dopiero, gdy użytkownik sam ją opróżni. Ścieżki pod nią zostają takie, jakie były.
/// </summary>
public static class TidyQuarantine
{
    /// <summary>Nazwa na dysku, taka sama w każdym języku: po niej program ją poznaje.</summary>
    public const string FolderName = "Kwarantanna Explorer3000";
    const string DateFormat = "yyyy-MM-dd HH.mm.ss";

    public static string FolderIn(string root) => Path.Combine(root, FolderName);

    internal static string NewBatch(string root, DateTime now)
    {
        var path = Path.Combine(FolderIn(root), now.ToString(DateFormat, CultureInfo.InvariantCulture));
        return FsEntry.Exists(path) ? PathUtil.UniqueName(path, true) : path;
    }

    /// <summary>Kwarantanna nie jest tym, co się porządkuje.</summary>
    internal static void Hide(DiskNode root)
    {
        if (root.Children.FirstOrDefault(c => c.Name == FolderName) is { } folder) DiskUsageScanner.Remove(folder);
    }

    /// <summary>Wszystko, co czeka w kwarantannie, od najnowszego.</summary>
    public static async Task<IReadOnlyList<TidyBatch>> FindAsync(string root, CancellationToken ct)
    {
        var folder = FolderIn(root);
        if (!Directory.Exists(folder)) return [];
        var measured = await DiskUsageScanner.MeasureAsync(folder, ct).ConfigureAwait(false);
        return measured.Children.Where(c => c.Files > 0)
            .Select(c => new TidyBatch(c.FullPath, DateTime.TryParseExact(c.Name.Length > DateFormat.Length ? c.Name[..DateFormat.Length] : c.Name, DateFormat,
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var when) ? when : c.LatestWrite, c.Files, c.Size))
            .OrderByDescending(b => b.When).ToList();
    }

    /// <summary>Elementy do przeniesienia z powrotem do porządkowanego folderu.</summary>
    public static IReadOnlyList<string> Contents(TidyBatch batch) =>
        Directory.EnumerateFileSystemEntries(batch.Path, "*", new EnumerationOptions { AttributesToSkip = 0 }).ToList();

    /// <summary>Usuwa puste foldery po przywróceniu albo opróżnieniu.</summary>
    public static void RemoveEmpty(string root)
    {
        var folder = FolderIn(root);
        if (!Directory.Exists(folder)) return;
        try
        {
            foreach (var batch in Directory.GetDirectories(folder))
                if (!Directory.EnumerateFileSystemEntries(batch).Any()) Directory.Delete(batch);
            if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
