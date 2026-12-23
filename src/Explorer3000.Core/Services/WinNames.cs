namespace Explorer3000.Services;

/// <summary>
/// Nazwy z kropką albo spacją na końcu (powstają w WSL, na Linuksie, na udziale). NTFS je ma, ale Windows obcina to
/// zakończenie w każdej zwykłej ścieżce: „proba.” z listy folderu znaczy dla wszystkich operacji „proba”. Usunięcie,
/// przeniesienie albo zmiana nazwy jednego pliku dotykała więc drugiego (synchronizacja lustrzana kasowała właściwy
/// folder). Takich elementów program nie rusza i mówi dlaczego - Eksplorator też ich nie obsługuje.
/// </summary>
public static class WinNames
{
    /// <summary>Czy Windows pod tą ścieżką zobaczy inny element. Ścieżki <c>\\?\</c> przechodzą bez zmian.</summary>
    public static bool Misread(string path) => OperatingSystem.IsWindows() && EndsBadly(path);

    /// <summary>Sama reguła (bez systemu), do testów.</summary>
    internal static bool EndsBadly(string path)
    {
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal) || RemotePath.IsRemote(path)) return false;
        foreach (var part in path.Split('\\', '/'))
            if (part.Length > 0 && part is not ("." or "..") && part[^1] is '.' or ' ') return true;
        return false;
    }

    public static string Refusal(string path) =>
        L.T($"{Path.GetFileName(path.TrimEnd('\\', '/'))}: nazwa (albo nazwa folderu wyżej) kończy się kropką lub spacją, a Windows bierze ją za inny plik - pominięto. Zmień ją w systemie, w którym powstała (Linux, WSL).");

    /// <summary>Wyjątek zamiast operacji na innym pliku niż wskazany.</summary>
    public static void Check(string path)
    {
        if (Misread(path)) throw new IOException(Refusal(path));
    }
}
