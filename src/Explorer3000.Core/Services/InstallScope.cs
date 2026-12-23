namespace Explorer3000.Services;

/// <summary>Instalacja Windows „dla wszystkich” czy „tylko dla mnie” - aktualizacja musi trafić w to samo miejsce.</summary>
public static class InstallScope
{
    /// <summary>Klucz deinstalacji instalatora Inno Setup (AppId z <c>installer/Explorer3000.iss</c>).</summary>
    public const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{54B1CC9C-C5A4-4368-AFC2-55FEA986179B}_is1";

    /// <summary>
    /// Dla wszystkich: program leży w Program Files albo w folderze wpisanym w HKLM przez instalator (instalację
    /// dla wszystkich można wskazać gdziekolwiek, np. D:\Programy).
    /// </summary>
    /// <param name="machineInstallLocations">InstallLocation z HKLM (widok 64- i 32-bitowy), null = brak wpisu.</param>
    public static bool AllUsers(string appDirectory, string programFiles, IEnumerable<string?> machineInstallLocations)
    {
        static string Normalize(string dir) => dir.Trim().Replace('/', '\\').TrimEnd('\\') + "\\";
        var app = Normalize(appDirectory);
        if (programFiles.Length > 0 && app.StartsWith(Normalize(programFiles), StringComparison.OrdinalIgnoreCase)) return true;
        return machineInstallLocations.Any(l => !string.IsNullOrWhiteSpace(l) && app.Equals(Normalize(l), StringComparison.OrdinalIgnoreCase));
    }
}
