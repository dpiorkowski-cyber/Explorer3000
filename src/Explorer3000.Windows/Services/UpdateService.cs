using System.Diagnostics;
using System.IO;

namespace Explorer3000.Services;

/// <summary>
/// Aktualizacje na Windows: wspólna logika (sprawdzenie, pobranie z kontrolą SHA-256) jest w <see cref="Updates"/>,
/// tu zostaje wybór instalatora Inno Setup i uruchomienie go w trybie cichym.
/// </summary>
public static class UpdateService
{
    public const string ReleasesUrl = Updates.ReleasesUrl;

    public static Version CurrentVersion => Updates.CurrentVersion;

    /// <summary>Zainstalowane instalatorem (obok exe leży deinstalator Inno Setup), a nie wersja przenośna.</summary>
    public static bool IsInstalled => File.Exists(Path.Combine(AppContext.BaseDirectory, "unins000.exe"));

    static bool IsInstaller(string name) =>
        name.StartsWith("Explorer3000-Setup-", StringComparison.OrdinalIgnoreCase) &&
        name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

    /// <summary>Zwraca informację o nowszej wersji albo null, gdy zainstalowana jest aktualna.</summary>
    public static Task<UpdateInfo?> CheckAsync(bool experimental, CancellationToken ct = default) => Updates.CheckAsync(IsInstaller, experimental, ct);

    /// <summary>Pobiera instalator do %TEMP%\Explorer3000-update i sprawdza sumę SHA-256.</summary>
    public static Task<string> DownloadAsync(UpdateInfo info, IProgress<double>? progress, CancellationToken ct = default) =>
        Updates.DownloadAsync(info, progress, ct);

    /// <summary>
    /// Uruchamia instalator w trybie cichym; po instalacji uruchomi on nową wersję (/RESTARTAPP=1).
    /// Wywołujący powinien zaraz potem zamknąć aplikację.
    /// </summary>
    public static void RunInstaller(string installerPath, bool downgrade = false)
    {
        // Instalacja "dla wszystkich" (Program Files) wymaga admina - Inno sam poprosi o UAC przy /ALLUSERS.
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        bool allUsers = AppContext.BaseDirectory.StartsWith(programFiles, StringComparison.OrdinalIgnoreCase);

        // Powrót na starszą wersję: bez /SUPPRESSMSGBOXES, żeby ewentualne pytanie instalatora było widać.
        var args = $"/SILENT /SP- {(downgrade ? "" : "/SUPPRESSMSGBOXES ")}/NORESTART /CLOSEAPPLICATIONS /RESTARTAPP=1 {(allUsers ? "/ALLUSERS" : "/CURRENTUSER")}";
        Process.Start(new ProcessStartInfo(installerPath, args) { UseShellExecute = true });
    }

    public static void OpenReleasePage(string? url = null) =>
        Process.Start(new ProcessStartInfo(url ?? ReleasesUrl) { UseShellExecute = true });
}
