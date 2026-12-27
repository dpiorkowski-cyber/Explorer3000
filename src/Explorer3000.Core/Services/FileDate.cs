namespace Explorer3000.Services;

/// <summary>
/// Data modyfikacji pliku bez wyjątku. Systemy plików (btrfs, tmpfs, xfs, NTFS) przyjmują daty, których .NET nie zapisze
/// (rok ponad 9999, np. po błędnym rozpakowaniu): zwykły odczyt rzuca wtedy wyjątkiem i jeden taki plik zatrzymywał
/// kopiowanie, pakowanie i porównywanie całego folderu, a w panelu nie było go widać.
/// </summary>
public static class FileDate
{
    /// <summary>
    /// Data przyjmowana za nieprawidłową: stała (dwie takie są równe), stara (przy konflikcie wygrywa plik z prawdziwą)
    /// i do zapisania na każdym dysku (FAT zaczyna się od 1980 r.) - kopia ma ją naprawdę, więc następna synchronizacja
    /// widzi obie strony jako takie same.
    /// </summary>
    public static readonly DateTime Unknown = new(1980, 1, 2, 0, 0, 0, DateTimeKind.Utc);

    public static DateTime Utc(FileSystemInfo f)
    {
        try { return f.LastWriteTimeUtc; }
        catch (ArgumentOutOfRangeException) { return Unknown; }
    }

    /// <summary>Także folder. Jak w .NET: nieistniejący plik daje rok 1601, a nie wyjątek.</summary>
    public static DateTime Utc(string path) => Utc(new FileInfo(path));

    public static DateTime Local(FileSystemInfo f) => Utc(f).ToLocalTime();
    public static DateTime Local(string path) => Utc(path).ToLocalTime();

    /// <summary>Czas z polecenia <c>stat</c> (sekundy od 1970).</summary>
    internal static DateTime FromUnix(long seconds)
    {
        try { return DateTimeOffset.FromUnixTimeSeconds(seconds).LocalDateTime; }
        catch (ArgumentOutOfRangeException) { return Unknown.ToLocalTime(); }
    }

    /// <summary>Data pliku z drzewa zajętości, porównywalna z <see cref="FileStamp.Modified"/>.</summary>
    internal static long TicksOf(DiskFile f) => f.Modified == default ? 0 : f.Modified.ToUniversalTime().Ticks;

    /// <summary>Do pokazania w panelu: nieprawidłowa data to puste pole (<c>default</c>).</summary>
    public static DateTime Shown(FileSystemInfo f) => Shown(() => f.LastWriteTime);
    public static DateTime ShownCreated(FileSystemInfo f) => Shown(() => f.CreationTime);

    /// <summary>Data jako tekst albo „?”.</summary>
    public static string Text(Func<DateTime> read, string format) => Shown(read) is var t && t == default ? "?" : t.ToString(format);

    static DateTime Shown(Func<DateTime> read)
    {
        try { return read(); }
        catch (ArgumentOutOfRangeException) { return default; }
    }
}
