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
            var root = Path.GetPathRoot(Path.GetFullPath(tempRoot));
            if (string.IsNullOrEmpty(root)) return null;
            var free = new DriveInfo(root).AvailableFreeSpace;
            if (free >= size + Reserve) return null;
            return L.T($"Za mało miejsca, żeby otworzyć „{name}” ({Fmt.Size(size)}).\n\n") +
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
        $"„{name}” ma {Fmt.Size(size)}.\n\n" +
        L.T("Żeby otworzyć plik z serwera, program musi go najpierw w całości pobrać do folderu tymczasowego:\n") +
        $"{tempRoot}\n\n" +
        L.T("Przy dużym pliku to potrwa i zajmie miejsce na dysku. Jeśli chcesz mieć ten plik u siebie, lepiej skopiuj go do drugiego panelu (F5).\n\n") +
        L.T("Pobrać i otworzyć?");
}
