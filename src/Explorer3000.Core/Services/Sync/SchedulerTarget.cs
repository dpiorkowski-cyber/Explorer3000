using System.Text.RegularExpressions;

namespace Explorer3000.Services.Sync;

/// <summary>
/// Który plik programu mają uruchamiać zadania synchronizacji z harmonogramu (Harmonogram zadań Windows,
/// timery systemd, cron, autostart). Wcześniej był to zawsze plik, z którego zapisano zadanie - także wersja
/// testowa z folderu tymczasowego, po której usunięciu zadania przestawały działać bez żadnego komunikatu.
/// Zasada: zainstalowany program, chyba że ten uruchomiony jest od niego nowszy (wersja testowa nowej funkcji
/// synchronizacji ma działać też z harmonogramu). Brak instalacji = bieżący plik.
/// </summary>
public static partial class SchedulerTarget
{
    /// <summary>Plik, który mają uruchamiać zadania.</summary>
    /// <param name="current">Bieżący proces.</param>
    /// <param name="currentVersion">Wersja bieżącego procesu.</param>
    /// <param name="installed">Zainstalowany program (null = brak instalacji).</param>
    /// <param name="installedVersion">Jego wersja (null = nieznana - wtedy wygrywa instalacja).</param>
    /// <param name="exists">Sprawdzenie istnienia pliku (testy podmieniają).</param>
    public static string Choose(string current, Version? currentVersion, string? installed, Version? installedVersion, Func<string, bool>? exists = null)
    {
        exists ??= File.Exists;
        if (string.IsNullOrEmpty(installed) || !exists(installed)) return current;
        if (SamePath(current, installed)) return installed;
        if (currentVersion != null && installedVersion != null && Normalize(currentVersion) > Normalize(installedVersion)) return current;
        return installed;
    }

    /// <summary>
    /// Czy zadanie trzeba zapisać od nowa: uruchamia inny plik niż <paramref name="target"/> albo plik, którego już nie ma.
    /// <paramref name="taskExe"/> null = zadania nie ma w systemie (a w configu ma terminy).
    /// </summary>
    public static bool NeedsRetarget(string? taskExe, string target) =>
        string.IsNullOrWhiteSpace(taskExe) || !SamePath(taskExe.Trim().Trim('"'), target);

    /// <summary>Wersja z tekstu pakietu („1.3.0~experimental.3+local.9”, „1.3.0-1”, „1.2.1”): pierwsze liczby z kropkami.</summary>
    public static Version? ParseVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var m = VersionPattern().Match(text);
        return m.Success && Version.TryParse(m.Value, out var v) ? v : null;
    }

    static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));

    static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    [GeneratedRegex(@"\d+(\.\d+){1,3}")]
    private static partial Regex VersionPattern();
}
