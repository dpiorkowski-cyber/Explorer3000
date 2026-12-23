using System.Diagnostics;
using System.IO;
using Explorer3000.Models;
using Microsoft.Win32;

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
    public static Task<UpdateInfo?> CheckAsync(AppConfig cfg, CancellationToken ct = default) => Updates.CheckAsync(IsInstaller, cfg, ct);

    /// <summary>Pobiera instalator do %TEMP%\Explorer3000-update i sprawdza sumę SHA-256.</summary>
    public static Task<string> DownloadAsync(UpdateInfo info, IProgress<double>? progress, CancellationToken ct = default) =>
        Updates.DownloadAsync(info, progress, ct);

    /// <summary>
    /// Uruchamia instalator w trybie cichym; po instalacji uruchomi on nową wersję (/RESTARTAPP=1), chyba że
    /// <paramref name="restartApp"/> = false (instalacja przy zamknięciu programu). Wywołujący zaraz potem zamyka
    /// aplikację - instalator czeka na nią (/CLOSEAPPLICATIONS). Suma jest sprawdzana jeszcze raz: plik pobrany
    /// „Przy zamknięciu” mógł leżeć w %TEMP% całe dni.
    /// </summary>
    public static void RunInstaller(string installerPath, string? sha256, bool downgrade = false, bool restartApp = true)
    {
        Updates.Verify(installerPath, sha256);

        // Instalacja "dla wszystkich" wymaga admina - Inno sam poprosi o UAC przy /ALLUSERS.
        bool allUsers = InstallScope.AllUsers(AppContext.BaseDirectory, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            [MachineInstallLocation(RegistryView.Registry64), MachineInstallLocation(RegistryView.Registry32)]);

        // Powrót na starszą wersję: bez /SUPPRESSMSGBOXES, żeby ewentualne pytanie instalatora było widać.
        var args = $"/SILENT /SP- {(downgrade ? "" : "/SUPPRESSMSGBOXES ")}/NORESTART /CLOSEAPPLICATIONS /RESTARTAPP={(restartApp ? 1 : 0)} {(allUsers ? "/ALLUSERS" : "/CURRENTUSER")}";
        Process.Start(new ProcessStartInfo(installerPath, args) { UseShellExecute = true });
    }

    static string? MachineInstallLocation(RegistryView view)
    {
        try
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var key = hklm.OpenSubKey(InstallScope.UninstallKey);
            return key?.GetValue("InstallLocation") as string;
        }
        catch { return null; }
    }

    public static void OpenReleasePage(string? url = null) =>
        Process.Start(new ProcessStartInfo(url ?? ReleasesUrl) { UseShellExecute = true });
}
