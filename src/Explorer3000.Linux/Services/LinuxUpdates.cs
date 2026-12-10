using System.Diagnostics;
using Explorer3000.Services;

namespace Explorer3000.Linux.Services;

/// <summary>
/// Aktualizacje na Linuksie. Wspólna logika jest w <see cref="Updates"/>; tu zostaje rozpoznanie sposobu instalacji
/// i instalacja pakietu .deb przez pkexec + apt. Wersje z tar.gz i AUR dostają tylko powiadomienie ze stroną wydania.
/// </summary>
public static class LinuxUpdates
{
    const string Package = "explorer3000";

    static readonly Lazy<bool> _isDeb = new(DetectDeb);

    /// <summary>Program pochodzi z pakietu .deb: plik wykonywalny należy do pakietu explorer3000 (dpkg -S).</summary>
    public static bool IsDebInstall => _isDeb.Value;

    /// <summary>Opis sposobu instalacji do menu ⚙ → Aktualizacje.</summary>
    public static string InstallKind => IsDebInstall ? "pakiet .deb" : "tar.gz / AUR";

    static bool DetectDeb()
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe) || Desktop.Which("dpkg") == null) return false;
        try
        {
            exe = new FileInfo(exe).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? exe;
        }
        catch { }
        var owner = Desktop.Capture("dpkg", "-S", exe);
        return owner != null && owner.StartsWith(Package + ":", StringComparison.Ordinal);
    }

    static bool IsDebAsset(string name) =>
        name.StartsWith(Package + "_", StringComparison.Ordinal) &&
        name.EndsWith("_amd64.deb", StringComparison.Ordinal);

    /// <summary>Szuka nowszego wydania; dla instalacji z .deb wskazuje pakiet do pobrania.</summary>
    public static Task<UpdateInfo?> CheckAsync(CancellationToken ct = default) =>
        Updates.CheckAsync(IsDebInstall ? IsDebAsset : _ => false, ct);

    /// <summary>Automatyczna instalacja jest możliwa tylko dla .deb, gdy wydanie zawiera pakiet, a system ma pkexec i apt.</summary>
    public static bool CanInstall(UpdateInfo info) =>
        IsDebInstall && info.InstallerUrl != null && File.Exists(Pkexec) && AptPath != null;

    // Stałe ścieżki systemowe, nie PATH: program uruchamiany jako root nie może pochodzić z katalogu,
    // do którego użytkownik może pisać (np. ~/.local/bin). Na Mincie /usr/local/bin/apt to nakładka Minta.
    const string Pkexec = "/usr/bin/pkexec";
    static string? AptPath => new[] { "/usr/bin/apt", "/usr/bin/apt-get" }.FirstOrDefault(File.Exists);

    /// <summary>
    /// Instaluje pobrany pakiet: pkexec pokazuje systemowe okno hasła, apt doinstaluje ewentualne zależności.
    /// Zwraca null przy powodzeniu albo komunikat błędu.
    /// </summary>
    public static async Task<string?> InstallDebAsync(string debPath, CancellationToken ct = default) =>
        // apt traktuje argument ze '/' jako plik, nie nazwę pakietu
        await AptInstallAsync(new[] { Path.GetFullPath(debPath) }, ct).ConfigureAwait(false);

    /// <summary>Czy można instalować pakiety przez <c>pkexec apt</c> (stałe ścieżki, nie PATH).</summary>
    public static bool CanUseApt => File.Exists(Pkexec) && AptPath != null;

    /// <summary>
    /// <c>pkexec apt install -y …</c>: pakiety z repozytoriów albo pliki .deb. Null przy powodzeniu,
    /// w przeciwnym razie komunikat dla użytkownika.
    /// </summary>
    public static async Task<string?> AptInstallAsync(IEnumerable<string> packagesOrDebs, CancellationToken ct = default)
    {
        var apt = AptPath;
        if (apt == null) return "Nie znaleziono programu apt.";

        var psi = new ProcessStartInfo(Pkexec)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add(apt);
        psi.ArgumentList.Add("install");
        psi.ArgumentList.Add("-y");
        foreach (var item in packagesOrDebs) psi.ArgumentList.Add(item);

        using var p = Process.Start(psi);
        if (p == null) return "Nie udało się uruchomić pkexec.";
        var stdout = p.StandardOutput.ReadToEndAsync(ct);
        var stderr = p.StandardError.ReadToEndAsync(ct);
        await p.WaitForExitAsync(ct).ConfigureAwait(false);
        await stdout.ConfigureAwait(false);
        var err = (await stderr.ConfigureAwait(false)).Trim();

        return p.ExitCode switch
        {
            0 => null,
            126 => "Anulowano podawanie hasła.",
            127 => "Brak uprawnień do instalacji pakietu.",
            _ => "apt zakończył się kodem " + p.ExitCode + (LastErrorLine(err) is { } line ? ": " + line : "."),
        };
    }

    static string? LastErrorLine(string stderr) =>
        stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
              .LastOrDefault(l => !l.StartsWith("WARNING: apt does not have a stable CLI", StringComparison.Ordinal));

    /// <summary>
    /// Uruchamia nową wersję, gdy obecny proces się zakończy (inaczej nowa instancja oddałaby ścieżkę
    /// staremu oknu i od razu wyszła). Wywołujący zamyka potem aplikację.
    /// </summary>
    public static bool ScheduleRestart()
    {
        var exe = Desktop.Which(Package) ?? Environment.ProcessPath;
        if (exe == null) return false;
        return Desktop.Run("sh", new[]
        {
            "-c",
            "while kill -0 \"$1\" 2>/dev/null; do sleep 0.2; done; exec \"$2\"",
            "sh",
            Environment.ProcessId.ToString(),
            exe,
        });
    }
}
