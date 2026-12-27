using System.Diagnostics;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Services;

/// <summary>
/// Aktualizacje na Linuksie. Wspólna logika jest w <see cref="Updates"/>; tu zostaje rozpoznanie sposobu instalacji
/// i sama instalacja, zawsze z pliku wydania sprawdzonego SHA-256: pakiet .deb przez pkexec + apt, pakiet RPM przez
/// pkexec + dnf albo zypper, pakiet pacmana zbudowany z archiwum tar.gz (makepkg) przez pkexec + pacman -U,
/// archiwum tar.gz przez podmianę folderu programu (folder roota: ten sam skrypt przez pkexec).
/// </summary>
public static class LinuxUpdates
{
    const string Package = "explorer3000";

    public enum Method
    {
        /// <summary>Pakiet .deb (dpkg -S wskazuje explorer3000).</summary>
        Deb,
        /// <summary>Pakiet pacmana explorer3000-bin (pacman -Qo), z AUR albo z PKGBUILD z Releases - budujemy nowy z tar.gz.</summary>
        Pacman,
        /// <summary>Pakiet RPM (rpm -qf), z Releases albo Fedora COPR - instalujemy plik .rpm przez dnf / zypper.</summary>
        Rpm,
        /// <summary>Rozpakowane tar.gz w folderze, do którego możemy pisać.</summary>
        Tarball,
        /// <summary>Rozpakowane tar.gz w folderze roota (np. /opt przez sudo) - podmiana folderu przez pkexec.</summary>
        TarballSystem,
        /// <summary>Inne (np. program uruchomiony z kompilacji) - tylko strona wydania.</summary>
        Other,
    }

    static Method? _method;

    /// <summary>Sposób instalacji. Bez odpowiedzi menedżera pakietów <see cref="Method.Other"/>, a następne pytanie sprawdza od nowa.</summary>
    public static Method Kind => (_method ??= DetectMethod()) ?? Method.Other;

    /// <summary>Program z pakietu systemowego (.deb, pacman, RPM): /opt/explorer3000 i polecenie /usr/bin/explorer3000.</summary>
    public static bool IsPackageInstall => Kind is Method.Deb or Method.Pacman or Method.Rpm;

    /// <summary>Opis sposobu instalacji do menu ⚙ → Aktualizacje.</summary>
    public static string InstallKind => Kind switch
    {
        Method.Deb => L.T("pakiet .deb"),
        Method.Pacman => L.T("pakiet pacmana"),
        Method.Rpm => L.T("pakiet RPM"),
        Method.Tarball => "tar.gz",
        Method.TarballSystem => L.T("tar.gz, folder systemowy"),
        _ => L.T("inna instalacja"),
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

    /// <summary>
    /// Null: menedżer pakietów nie odpowiedział. Nie wolno wtedy zgadywać, że to rozpakowane archiwum: aktualizacja
    /// podmieniłaby folder należący do pakietu.
    /// </summary>
    static Method? DetectMethod()
    {
        bool unsure = false;
        string Ask(string program, params string[] args)
        {
            if (Desktop.Which(program) == null) return "";
            var answer = Desktop.Capture(program, args);
            unsure |= answer == null;
            return answer ?? "";
        }
        var exe = ResolvedExe;
        if (exe == null) return Method.Other;
        if (Ask("dpkg", "-S", exe).StartsWith(Package + ":", StringComparison.Ordinal))
            return Method.Deb;
        if (Ask("pacman", "-Qo", exe).Contains(" " + Package, StringComparison.Ordinal))
            return Method.Pacman;
        // rpm bywa też na Debianie / Mincie, ale tam plik należy do dpkg (sprawdzony wyżej) albo do nikogo.
        if (Ask("rpm", "-qf", "--qf", "%{NAME}", exe) == Package)
            return Method.Rpm;
        if (unsure) return null;
        var dir = Path.GetDirectoryName(exe);
        if (dir == null || !TarballInstall.IsLayout(dir)) return Method.Other;
        return CanWrite(dir) && Path.GetDirectoryName(dir) is { } parent && CanWrite(parent) ? Method.Tarball : Method.TarballSystem;
    }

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

    static bool IsRpmAsset(string name) =>
        name.StartsWith(Package + "-", StringComparison.Ordinal) &&
        name.EndsWith(".x86_64.rpm", StringComparison.Ordinal);

    /// <summary>
    /// Plik wydania dla danego sposobu instalacji. Każdy sposób musi coś wskazać: kanał testowy pomija wydania
    /// bez pliku dla tej platformy, więc bez tego pakiet pacmana czy RPM nie widziałby żadnej wersji testowej.
    /// </summary>
    public static Func<string, bool> AssetFor(Method kind) => kind switch
    {
        Method.Deb => IsDebAsset,
        Method.Rpm => IsRpmAsset,
        _ => IsTarballAsset, // tar.gz (też w folderze roota), pakiet pacmana budowany z tar.gz
    };

    /// <summary>Szuka nowszego wydania i wskazuje plik do pobrania dla tego sposobu instalacji.</summary>
    public static Task<UpdateInfo?> CheckAsync(AppConfig cfg, CancellationToken ct = default) =>
        Updates.CheckAsync(AssetFor(Kind), cfg, ct);

    /// <summary>Czy aktualizację można zainstalować przyciskiem - każdy rozpoznany sposób instalacji, gdy są potrzebne programy.</summary>
    public static bool CanInstall(UpdateInfo info) => info.InstallerUrl != null && Kind switch
    {
        Method.Deb => CanUseApt,
        Method.Pacman => CanUsePacman,
        Method.Rpm => RpmTool != null,
        Method.Tarball => true,
        Method.TarballSystem => File.Exists(Pkexec) && File.Exists(Sh),
        _ => false,
    };

    /// <summary>Instalacja poprosi o hasło w systemowym oknie (pkexec).</summary>
    public static bool AsksPassword => Kind is Method.Deb or Method.Pacman or Method.Rpm or Method.TarballSystem;

    /// <summary>Podpowiedź, gdy przycisk instalacji jest niedostępny (brak programu albo nieznana instalacja).</summary>
    public static string? ManualHint(UpdateInfo info) => info.InstallerUrl == null
        ? L.T("To wydanie nie ma pliku dla tego sposobu instalacji - pobierz wersję ze strony wydania.")
        : Kind switch
    {
        Method.Deb => L.T("Instalacja przyciskiem wymaga pkexec (pakiet polkit) i apt. Możesz też pobrać pakiet .deb ze strony wydania."),
        Method.Pacman => L.T("Do instalacji przyciskiem potrzebne są makepkg i fakeroot (grupa base-devel) oraz pkexec. Możesz też pobrać archiwum ze strony wydania."),
        Method.Rpm => L.T("Instalacja przyciskiem wymaga pkexec (pakiet polkit) oraz dnf albo zypper. Możesz też pobrać plik .rpm ze strony wydania."),
        Method.TarballSystem => L.T("Folder programu należy do administratora, a instalacja przyciskiem wymaga pkexec (pakiet polkit). Możesz też pobrać nowe archiwum ze strony wydania."),
        Method.Other => L.T("Program nie jest zainstalowany z pakietu ani archiwum wydania - pobierz wersję ze strony wydania."),
        _ => null,
    };

    /// <summary>
    /// Instaluje pobraną aktualizację zgodnie ze sposobem instalacji. Null przy powodzeniu, inaczej komunikat.
    /// <paramref name="status"/> dostaje opis bieżącego etapu (budowanie pakietu, hasło).
    /// </summary>
    public static async Task<string?> InstallAsync(UpdateInfo info, string downloaded, IProgress<string>? status = null, CancellationToken ct = default)
    {
        // Suma z wydania (bez niej nie ma pobrania); przy instalacji jako root sprawdza ją jeszcze raz skrypt roota.
        if (info.InstallerSha256 is not { } sha) return L.T("Wydanie nie ma sumy SHA-256 pliku instalacyjnego. Aktualizacja przerwana.");
        // Plik pobrany „Przy zamknięciu” mógł leżeć długo - przed pytaniem o hasło sprawdzamy go jeszcze raz.
        try { await Updates.VerifyAsync(downloaded, sha, ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return ChangedFile; }
        return Kind switch
        {
            Method.Deb => await InstallDebAsync(downloaded, sha, info.IsDowngrade, ct).ConfigureAwait(false),
            Method.Pacman => await InstallPacmanAsync(info, downloaded, status, ct).ConfigureAwait(false),
            Method.Rpm => await InstallRpmAsync(downloaded, sha, info.IsDowngrade, ct).ConfigureAwait(false),
            Method.Tarball => await Task.Run(() => TarballInstall.Apply(downloaded, Path.GetDirectoryName(ResolvedExe ?? "")), ct).ConfigureAwait(false),
            Method.TarballSystem => await ApplyTarballAsRootAsync(downloaded, sha, ct).ConfigureAwait(false),
            _ => L.T("Ten sposób instalacji nie aktualizuje się automatycznie."),
        };
    }

    const string Sh = "/bin/sh";

    static string ChangedFile => L.T("Plik zmienił się po pobraniu. Aktualizacja przerwana - spróbuj jeszcze raz.");

    /// <summary>dnf (Fedora, RHEL i pochodne) albo zypper (openSUSE); null, gdy brak któregoś z nich albo pkexec.</summary>
    static string? RpmTool =>
        !File.Exists(Pkexec) ? null : new[] { UpdateCommands.Dnf, UpdateCommands.Zypper }.FirstOrDefault(File.Exists);

    /// <summary>Plik .rpm z wydania przez <c>pkexec dnf install</c> albo <c>pkexec zypper install</c>; dociągają też zależności.</summary>
    static async Task<string?> InstallRpmAsync(string rpm, string sha256, bool downgrade, CancellationToken ct)
    {
        if (RpmTool is not { } tool) return L.T("Nie znaleziono programu dnf ani zypper.");
        var command = UpdateCommands.RpmInstall(tool, Path.GetFullPath(rpm), downgrade);
        return await PkexecAsync(tool, UpdateCommands.Verified(sha256, command), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Folder programu należy do roota: ta sama podmiana co <see cref="ApplyTarball"/>, ale skryptem
    /// <see cref="UpdateCommands.SystemTarballScript"/> przez pkexec. Null przy powodzeniu, inaczej komunikat.
    /// </summary>
    static async Task<string?> ApplyTarballAsRootAsync(string archive, string sha256, CancellationToken ct)
    {
        var appDir = Path.GetDirectoryName(ResolvedExe ?? "");
        if (string.IsNullOrEmpty(appDir)) return L.T("Nie znaleziono folderu programu.");
        var psi = new ProcessStartInfo(Pkexec)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in new[] { Sh, "-c", UpdateCommands.SystemTarballScript.Replace("\r", ""), "sh", Path.GetFullPath(archive), appDir, sha256 }) psi.ArgumentList.Add(a);
        var (code, _, err) = await RunAsync(psi, ct).ConfigureAwait(false);
        return code switch
        {
            0 => null,
            -1 => L.T("Nie udało się uruchomić pkexec."),
            126 => L.T("Anulowano podawanie hasła."),
            127 => L.T("Brak uprawnień do instalacji pakietu."),
            3 => L.T("Archiwum nie zawiera programu w oczekiwanym układzie."),
            4 => L.T("Nie udało się podmienić folderu programu - poprzednia wersja została na miejscu."),
            UpdateCommands.ForeignFilesExit => TarballInstall.ForeignFiles(appDir, "…"),
            UpdateCommands.ChangedFileExit => ChangedFile,
            _ => LastErrorLine(err) is { } line ? L.T($"Podmiana folderu programu nie powiodła się: {line}") : L.T("Podmiana folderu programu nie powiodła się."),
        };
    }

    const string Makepkg = "/usr/bin/makepkg";

    /// <summary>Czy można zbudować pakiet (makepkg + fakeroot) i zainstalować go przez <c>pkexec pacman -U</c>.</summary>
    public static bool CanUsePacman =>
        File.Exists(Pkexec) && File.Exists(UpdateCommands.Pacman) && File.Exists(Makepkg) && Desktop.Which("fakeroot") != null;

    /// <summary>
    /// Pakiet pacmana z pobranego archiwum: PKGBUILD z szablonu (ten sam co dla AUR), makepkg jako zwykły użytkownik
    /// w katalogu tymczasowym, potem <c>pkexec pacman -U</c>. Pacman dalej wie, czyje są pliki w /opt/explorer3000,
    /// i sam dociąga zależności. Null przy powodzeniu, inaczej komunikat.
    /// </summary>
    public static async Task<string?> InstallPacmanAsync(UpdateInfo info, string archive, IProgress<string>? status = null, CancellationToken ct = default)
    {
        var work = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(archive))!, "pacman");
        try
        {
            string template;
            using (var res = typeof(LinuxUpdates).Assembly.GetManifestResourceStream("PKGBUILD.in"))
            {
                if (res == null) return L.T("Brak szablonu PKGBUILD w programie.");
                using var reader = new StreamReader(res);
                template = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
            }

            status?.Report(L.T($"Budowanie pakietu {info.Label}…"));
            var (pkg, error) = await PacmanPackage.BuildAsync(template, PacmanPackage.PkgVer(info.Version, info.Experimental), archive, work, Makepkg, ct).ConfigureAwait(false);
            if (pkg == null) return error;

            status?.Report(L.T($"Instalowanie wersji {info.Label}… (podaj hasło w oknie systemowym)"));
            string sha;
            await using (var fs = File.OpenRead(pkg))
                sha = await Updates.Sha256HexAsync(fs, ct).ConfigureAwait(false);
            return await PkexecAsync(UpdateCommands.Pacman, UpdateCommands.Verified(sha, UpdateCommands.PacmanInstall(pkg)), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ex.Message;
        }
        finally
        {
            try
            {
                if (Directory.Exists(work)) Directory.Delete(work, recursive: true);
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
    static async Task<string?> InstallDebAsync(string debPath, string sha256, bool downgrade, CancellationToken ct)
    {
        if (AptPath is not { } apt) return L.T("Nie znaleziono programu apt.");
        // apt traktuje argument ze '/' jako plik, nie nazwę pakietu
        var command = UpdateCommands.AptInstall(apt, new[] { Path.GetFullPath(debPath) }, downgrade);
        return await PkexecAsync(apt, UpdateCommands.Verified(sha256, command), ct).ConfigureAwait(false);
    }

    /// <summary>Czy można instalować pakiety przez <c>pkexec apt</c> (stałe ścieżki, nie PATH).</summary>
    public static bool CanUseApt => File.Exists(Pkexec) && AptPath != null;

    /// <summary>Czy można instalować pakiety z repozytorium tej dystrybucji (apt, pacman, dnf, zypper) przez <c>pkexec</c>.</summary>
    public static bool CanInstallPackages => File.Exists(Pkexec) && SystemPackages.CanInstall(SystemPackages.Current);

    /// <summary>
    /// Pakiety z repozytorium dystrybucji przez <c>pkexec</c> (<see cref="SystemPackages.InstallCommand"/>). Null przy
    /// powodzeniu, w przeciwnym razie komunikat dla użytkownika.
    /// </summary>
    public static async Task<string?> InstallPackagesAsync(IReadOnlyList<string> packages, CancellationToken ct = default)
    {
        var family = SystemPackages.Current;
        if (SystemPackages.InstallCommand(family, packages) is not { } command)
            return L.F("W tym systemie program nie instaluje pakietów. Zainstaluj: {0}", SystemPackages.Hint(family, string.Join(' ', packages)));
        var program = family == PackageFamily.Pacman ? UpdateCommands.Pacman : command[0]; // pacman uruchamiany przez env
        return await PkexecAsync(program, command, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// <c>pkexec</c> z poleceniem (pełna ścieżka programu jako pierwszy argument). Null przy powodzeniu,
    /// inaczej komunikat; <paramref name="program"/> to instalator (kody wyjścia i nazwa w komunikacie o błędzie).
    /// </summary>
    static async Task<string?> PkexecAsync(string program, IEnumerable<string> command, CancellationToken ct)
    {
        var tool = Path.GetFileName(program);
        var psi = new ProcessStartInfo(Pkexec)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in command) psi.ArgumentList.Add(a);

        var (code, _, err) = await RunAsync(psi, ct).ConfigureAwait(false);
        if (UpdateCommands.Succeeded(program, code)) return null;
        return code switch
        {
            -1 => L.T("Nie udało się uruchomić pkexec."),
            126 => L.T("Anulowano podawanie hasła."),
            127 => L.T("Brak uprawnień do instalacji pakietu."),
            UpdateCommands.ChangedFileExit => ChangedFile,
            // Arch: instalacja (i aktualizacja programu z zależnościami) ze starą bazą pakietów.
            _ when program == UpdateCommands.Pacman && SystemPackages.PacmanOutOfDate(err) =>
                SystemPackages.PacmanOutOfDateMessage + "\n\n" + LastErrorLine(err),
            _ => LastErrorLine(err) is { } line
                ? L.T($"{tool} zakończył się kodem {code}: {line}")
                : L.T($"{tool} zakończył się kodem {code}."),
        };
    }

    /// <summary>Uruchamia proces i czeka na koniec; kod -1, gdy nie wystartował.</summary>
    static async Task<(int Code, string Stdout, string Stderr)> RunAsync(ProcessStartInfo psi, CancellationToken ct)
    {
        using var p = Process.Start(psi);
        if (p == null) return (-1, "", "");
        var stdout = p.StandardOutput.ReadToEndAsync(ct);
        var stderr = p.StandardError.ReadToEndAsync(ct);
        await p.WaitForExitAsync(ct).ConfigureAwait(false);
        return (p.ExitCode, await stdout.ConfigureAwait(false), (await stderr.ConfigureAwait(false)).Trim());
    }

    static string? LastErrorLine(string stderr) =>
        stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
              .LastOrDefault(l => !l.StartsWith("WARNING: apt does not have a stable CLI", StringComparison.Ordinal));

    /// <summary>
    /// Plik programu podmieniono, gdy program działał (aktualizacja systemu w terminalu). .NET dociąga biblioteki z pliku
    /// programu dopiero przy pierwszym użyciu, a w nowym pliku leżą gdzie indziej, więc kolejne funkcje zaczynają padać.
    /// </summary>
    public static bool ReplacedWhileRunning
    {
        get
        {
            try { return new FileInfo("/proc/self/exe").LinkTarget?.EndsWith(" (deleted)", StringComparison.Ordinal) == true; }
            catch { return false; }
        }
    }

    /// <summary>
    /// Zainstalowana właśnie wersja do uruchomienia. Pakiet (.deb, pacman, RPM): polecenie z PATH
    /// (/usr/bin/explorer3000). tar.gz: ten sam plik, który właśnie podmieniliśmy.
    /// </summary>
    public static string? InstalledProgram => IsPackageInstall ? Desktop.Which(Package) ?? Environment.ProcessPath : ResolvedExe;
}
