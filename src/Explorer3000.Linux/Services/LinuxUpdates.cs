using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using Explorer3000.Services;

namespace Explorer3000.Linux.Services;

/// <summary>
/// Aktualizacje na Linuksie. Wspólna logika jest w <see cref="Updates"/>; tu zostaje rozpoznanie sposobu instalacji
/// i sama instalacja: pakiet .deb przez pkexec + apt, archiwum tar.gz przez podmianę folderu programu.
/// Wersje z AUR i RPM (Fedora COPR) dostają powiadomienie - aktualizuje je menedżer pakietów.
/// </summary>
public static class LinuxUpdates
{
    const string Package = "explorer3000";

    public enum Method
    {
        /// <summary>Pakiet .deb (dpkg -S wskazuje explorer3000).</summary>
        Deb,
        /// <summary>Pakiet z AUR (pacman -Qo) - aktualizuje yay/paru, nie my.</summary>
        Pacman,
        /// <summary>Pakiet RPM (rpm -qf), np. z Fedora COPR - aktualizuje dnf, nie my.</summary>
        Rpm,
        /// <summary>Rozpakowane tar.gz w folderze, do którego możemy pisać.</summary>
        Tarball,
        /// <summary>Inne (np. tar.gz rozpakowany przez roota) - tylko strona wydania.</summary>
        Other,
    }

    static readonly Lazy<Method> _method = new(DetectMethod);

    public static Method Kind => _method.Value;
    public static bool IsDebInstall => Kind == Method.Deb;

    /// <summary>Opis sposobu instalacji do menu ⚙ → Aktualizacje.</summary>
    public static string InstallKind => Kind switch
    {
        Method.Deb => L.T("pakiet .deb"),
        Method.Pacman => L.T("pakiet AUR"),
        Method.Rpm => L.T("pakiet RPM"),
        Method.Tarball => "tar.gz",
        _ => L.T("tar.gz, folder tylko do odczytu"),
    };

    /// <summary>Plik programu po rozwiązaniu dowiązań (np. /usr/bin/explorer3000 -> /opt/explorer3000/explorer3000).</summary>
    static string? ResolvedExe
    {
        get
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return null;
            try
            {
                return new FileInfo(exe).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? exe;
            }
            catch
            {
                return exe;
            }
        }
    }

    static Method DetectMethod()
    {
        var exe = ResolvedExe;
        if (exe == null) return Method.Other;
        if (Desktop.Which("dpkg") != null && Desktop.Capture("dpkg", "-S", exe) is { } owner && owner.StartsWith(Package + ":", StringComparison.Ordinal))
            return Method.Deb;
        if (Desktop.Which("pacman") != null && Desktop.Capture("pacman", "-Qo", exe) is { } pkg && pkg.Contains(" " + Package, StringComparison.Ordinal))
            return Method.Pacman;
        // rpm bywa też na Debianie / Mincie, ale tam plik należy do dpkg (sprawdzony wyżej) albo do nikogo.
        if (Desktop.Which("rpm") != null && Desktop.Capture("rpm", "-qf", "--qf", "%{NAME}", exe) == Package)
            return Method.Rpm;
        var dir = Path.GetDirectoryName(exe);
        return dir != null && IsTarballLayout(dir) && CanWrite(dir) && Path.GetDirectoryName(dir) is { } parent && CanWrite(parent)
            ? Method.Tarball
            : Method.Other;
    }

    /// <summary>Folder z archiwum tar.gz: program, licencja i plik .desktop (tak jak pakuje build-linux.sh).</summary>
    static bool IsTarballLayout(string dir) =>
        File.Exists(Path.Combine(dir, Package)) && File.Exists(Path.Combine(dir, "LICENSE")) && File.Exists(Path.Combine(dir, Package + ".desktop"));

    static bool CanWrite(string dir)
    {
        try
        {
            var probe = Path.Combine(dir, $".explorer3000-write-test-{Environment.ProcessId}");
            File.WriteAllBytes(probe, Array.Empty<byte>());
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    static bool IsDebAsset(string name) =>
        name.StartsWith(Package + "_", StringComparison.Ordinal) &&
        name.EndsWith("_amd64.deb", StringComparison.Ordinal);

    static bool IsTarballAsset(string name) =>
        name.StartsWith("Explorer3000-", StringComparison.Ordinal) &&
        name.EndsWith("-linux-x64.tar.gz", StringComparison.Ordinal);

    /// <summary>Szuka nowszego wydania i wskazuje plik do pobrania dla tego sposobu instalacji.</summary>
    public static Task<UpdateInfo?> CheckAsync(bool experimental, CancellationToken ct = default) =>
        Updates.CheckAsync(Kind switch
        {
            Method.Deb => IsDebAsset,
            Method.Tarball => IsTarballAsset,
            _ => _ => false,
        }, experimental, ct);

    /// <summary>Czy aktualizację można zainstalować przyciskiem (pakiet .deb albo podmiana folderu tar.gz).</summary>
    public static bool CanInstall(UpdateInfo info) => info.InstallerUrl != null && Kind switch
    {
        Method.Deb => CanUseApt,
        Method.Tarball => true,
        _ => false,
    };

    /// <summary>Podpowiedź, gdy aktualizacji nie instalujemy sami.</summary>
    public static string? ManualHint => Kind switch
    {
        Method.Pacman => L.T("Zaktualizuj przez menedżer pakietów, np. yay -Syu albo paru -Syu."),
        Method.Rpm => L.T("Zaktualizuj przez menedżer pakietów: sudo dnf upgrade explorer3000."),
        Method.Other => L.T("Folder programu jest tylko do odczytu - pobierz nowe archiwum ze strony wydania."),
        _ => null,
    };

    /// <summary>
    /// Instaluje pobraną aktualizację zgodnie ze sposobem instalacji. Null przy powodzeniu, inaczej komunikat.
    /// </summary>
    public static async Task<string?> InstallAsync(string downloaded, bool downgrade = false, CancellationToken ct = default) => Kind switch
    {
        Method.Deb => await InstallDebAsync(downloaded, downgrade, ct).ConfigureAwait(false),
        Method.Tarball => await Task.Run(() => ApplyTarball(downloaded), ct).ConfigureAwait(false),
        _ => L.T("Ten sposób instalacji nie aktualizuje się automatycznie."),
    };

    /// <summary>
    /// Podmienia folder programu na zawartość nowego archiwum: rozpakowanie obok (ten sam dysk), sprawdzenie,
    /// zamiana nazw folderów, usunięcie starego. Działający program można przenieść i usunąć - Linux trzyma
    /// otwarty plik do końca procesu. Przy błędzie zamiany stary folder wraca na miejsce.
    /// </summary>
    public static string? ApplyTarball(string archive, string? appDir = null)
    {
        appDir ??= Path.GetDirectoryName(ResolvedExe ?? "");
        if (string.IsNullOrEmpty(appDir) || Path.GetDirectoryName(appDir) is not { } parent) return L.T("Nie znaleziono folderu programu.");
        var name = Path.GetFileName(appDir);
        var staging = Path.Combine(parent, $".{name}-update");
        var old = Path.Combine(parent, $".{name}-old");
        try
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
            if (Directory.Exists(old)) Directory.Delete(old, recursive: true);
            Directory.CreateDirectory(staging);
            using (var file = File.OpenRead(archive))
            using (var gz = new GZipStream(file, CompressionMode.Decompress))
                TarFile.ExtractToDirectory(gz, staging, overwriteFiles: false); // wpisy spoza folderu rzucają wyjątek

            var fresh = Path.Combine(staging, Package);
            var freshExe = Path.Combine(fresh, Package);
            if (!File.Exists(freshExe) || !IsTarballLayout(fresh)) return L.T("Archiwum nie zawiera programu w oczekiwanym układzie.");
            // Prawa wykonywania z archiwum; na wszelki wypadek ustawiamy je jawnie.
            File.SetUnixFileMode(freshExe, File.GetUnixFileMode(freshExe) | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);

            Directory.Move(appDir, old);
            try
            {
                Directory.Move(fresh, appDir);
            }
            catch
            {
                Directory.Move(old, appDir);
                throw;
            }
            try { Directory.Delete(old, recursive: true); } catch { }
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
        finally
        {
            try
            {
                if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
            }
            catch { }
        }
    }

    // Stałe ścieżki systemowe, nie PATH: program uruchamiany jako root nie może pochodzić z katalogu,
    // do którego użytkownik może pisać (np. ~/.local/bin). Na Mincie /usr/local/bin/apt to nakładka Minta.
    const string Pkexec = "/usr/bin/pkexec";
    static string? AptPath => new[] { "/usr/bin/apt", "/usr/bin/apt-get" }.FirstOrDefault(File.Exists);

    /// <summary>
    /// Instaluje pobrany pakiet: pkexec pokazuje systemowe okno hasła, apt doinstaluje ewentualne zależności.
    /// Zwraca null przy powodzeniu albo komunikat błędu.
    /// </summary>
    public static async Task<string?> InstallDebAsync(string debPath, bool downgrade = false, CancellationToken ct = default) =>
        // apt traktuje argument ze '/' jako plik, nie nazwę pakietu
        await AptInstallAsync(new[] { Path.GetFullPath(debPath) }, ct, allowDowngrades: downgrade).ConfigureAwait(false);

    /// <summary>Czy można instalować pakiety przez <c>pkexec apt</c> (stałe ścieżki, nie PATH).</summary>
    public static bool CanUseApt => File.Exists(Pkexec) && AptPath != null;

    /// <summary>
    /// <c>pkexec apt install -y …</c>: pakiety z repozytoriów albo pliki .deb. Null przy powodzeniu,
    /// w przeciwnym razie komunikat dla użytkownika.
    /// </summary>
    public static async Task<string?> AptInstallAsync(IEnumerable<string> packagesOrDebs, CancellationToken ct = default, bool allowDowngrades = false)
    {
        var apt = AptPath;
        if (apt == null) return L.T("Nie znaleziono programu apt.");

        var psi = new ProcessStartInfo(Pkexec)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add(apt);
        psi.ArgumentList.Add("install");
        psi.ArgumentList.Add("-y");
        if (allowDowngrades) psi.ArgumentList.Add("--allow-downgrades"); // powrót z wersji testowej na starsze wydanie pełne
        foreach (var item in packagesOrDebs) psi.ArgumentList.Add(item);

        using var p = Process.Start(psi);
        if (p == null) return L.T("Nie udało się uruchomić pkexec.");
        var stdout = p.StandardOutput.ReadToEndAsync(ct);
        var stderr = p.StandardError.ReadToEndAsync(ct);
        await p.WaitForExitAsync(ct).ConfigureAwait(false);
        await stdout.ConfigureAwait(false);
        var err = (await stderr.ConfigureAwait(false)).Trim();

        return p.ExitCode switch
        {
            0 => null,
            126 => L.T("Anulowano podawanie hasła."),
            127 => L.T("Brak uprawnień do instalacji pakietu."),
            _ => LastErrorLine(err) is { } line
                ? L.T($"apt zakończył się kodem {p.ExitCode}: {line}")
                : L.T($"apt zakończył się kodem {p.ExitCode}."),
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
        // .deb: polecenie z PATH (/usr/bin/explorer3000). tar.gz: ten sam plik, który właśnie podmieniliśmy.
        var exe = Kind == Method.Deb ? Desktop.Which(Package) ?? Environment.ProcessPath : ResolvedExe;
        if (exe == null) return false;
        return Desktop.Run("sh", new[]
        {
            "-c",
            "while kill -0 \"$1\" 2>/dev/null; do sleep 0.2; done; exec \"$2\"", // i18n: bez tłumaczenia (skrypt sh)
            "sh",
            Environment.ProcessId.ToString(),
            exe,
        });
    }
}
