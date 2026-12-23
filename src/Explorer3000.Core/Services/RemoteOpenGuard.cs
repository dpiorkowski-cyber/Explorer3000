namespace Explorer3000.Services;

/// <summary>
/// Zabezpieczenie przed otwarciem dużego pliku z serwera dwuklikiem. Otwarcie oznacza pobranie całego pliku
/// do folderu tymczasowego (np. archiwum 7 GB, żeby 7-Zip pokazał jego zawartość), więc od pewnego rozmiaru
/// pytamy, mówimy dokąd trafi plik i sprawdzamy, czy na dysku jest miejsce.
/// </summary>
public static class RemoteOpenGuard
{
    /// <summary>Od tego rozmiaru pytamy przed pobraniem (100 MB).</summary>
    public const long AskAbove = 100L * 1024 * 1024;

    /// <summary>Zapas wolnego miejsca ponad rozmiar pliku (1 GB), żeby nie zapchać dysku systemowego do zera.</summary>
    const long Reserve = 1024L * 1024 * 1024;

    /// <summary>Komunikat o braku miejsca na dysku folderu tymczasowego; null, gdy miejsca wystarczy (albo nie wiadomo).</summary>
    public static string? NotEnoughSpace(string tempRoot, string name, long size)
    {
        try
        {
            // Linux: folder tymczasowy bywa osobnym systemem plików (/tmp w pamięci) - liczy się miejsce tam, nie na „/”.
            var at = Path.GetFullPath(tempRoot);
            if (OperatingSystem.IsWindows()) at = Path.GetPathRoot(at);
            else while (at != null && !Directory.Exists(at)) at = Path.GetDirectoryName(at);
            if (string.IsNullOrEmpty(at)) return null;
            var drive = new DriveInfo(at);
            var free = drive.AvailableFreeSpace;
            if (free >= size + Math.Min(Reserve, drive.TotalSize / 10)) return null;
            return L.T($"Za mało miejsca, żeby otworzyć „{PathUtil.Printable(name)}” ({Fmt.Size(size)}).\n\n") +
                   L.T($"Plik trzeba najpierw pobrać do folderu tymczasowego:\n{tempRoot}\n") +
                   L.T($"Wolne miejsce na tym dysku: {Fmt.Size(free)}.\n\n") +
                   L.T("Skopiuj plik do drugiego panelu na dysk z wolnym miejscem i otwórz go stamtąd.");
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Pytanie przed pobraniem dużego pliku do otwarcia.</summary>
    public static string Question(string tempRoot, string name, long size) =>
        $"„{PathUtil.Printable(name)}” ma {Fmt.Size(size)}.\n\n" +
        L.T("Żeby otworzyć plik z serwera, program musi go najpierw w całości pobrać do folderu tymczasowego:\n") +
        $"{tempRoot}\n\n" +
        L.T("Przy dużym pliku to potrwa i zajmie miejsce na dysku. Jeśli chcesz mieć ten plik u siebie, lepiej skopiuj go do drugiego panelu (F5).\n\n") +
        L.T("Pobrać i otworzyć?");
}

/// <summary>
/// Stan pliku na serwerze z chwili pobrania (albo ostatniego wysłania) kopii do edycji: przed odesłaniem zmian
/// sprawdzamy, czy w międzyczasie ktoś go nie zmienił.
/// </summary>
public sealed record RemoteStamp(long Length, DateTime Modified)
{
    /// <summary>Podmienia kopię z serwera na świeżo pobraną, wstrzymując na ten czas strażnika zmian.</summary>
    public static void ReplaceCopy(FileSystemWatcher? watcher, string part, string local)
    {
        if (watcher != null) watcher.EnableRaisingEvents = false;
        // Kopia bywa zajęta przez program, w którym ją otwarto: strażnik musi działać dalej także po błędzie.
        try { File.Move(part, local, overwrite: true); }
        finally
        {
            if (watcher != null) watcher.EnableRaisingEvents = true;
        }
    }

    public static RemoteStamp? Of(RemoteEntry? e) => e == null ? null : new RemoteStamp(e.Length, e.Modified);

    /// <summary>
    /// Czy plik na serwerze jest inny niż <paramref name="known"/> (zmieniony albo usunięty). Gdy nie ma z czym porównać
    /// albo nie da się sprawdzić - false: kłopot z serwerem pokaże samo wysyłanie.
    /// </summary>
    public static async Task<bool> ChangedAsync(string uri, RemoteStamp? known, CancellationToken ct = default)
    {
        if (known == null) return false;
        try { return Of(await Remote.StatAsync(uri, ct).ConfigureAwait(false)) != known; }
        catch (Exception ex) when (ex is not OperationCanceledException) { return false; }
    }
}
