using System.Diagnostics;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Portal;

namespace Explorer3000.Linux.Services.Portal;

/// <summary>Stan integracji z xdg-desktop-portal, do okna ustawień i <c>--diag</c>.</summary>
public sealed record PortalStatus(
    XdpVersion? Version,
    bool XdpInstalled,
    bool UsesPortalsConf,
    bool Enabled,
    string? EffectiveConf,
    string? ConfValue,
    bool SystemPortalFile,
    bool UserPortalFile,
    bool LegacyPortalFile,
    string? ServiceFile,
    string? ServiceProgram,
    bool ServiceProgramExists,
    bool NeedsSystemPortalFile,
    bool SafeMode)
{
    /// <summary>Wszystko na miejscu: po restarcie xdp okna otwierania i zapisu rysuje Explorer3000.</summary>
    public bool Ready => Enabled && ServiceProgramExists && (UsesPortalsConf
        ? SystemPortalFile || (UserPortalFile && Version?.ReadsUserPortalFiles == true)
        : LegacyPortalFile);
}

/// <summary>
/// Włączanie i wyłączanie Explorer3000 jako backendu FileChooser.
/// Pliki użytkownika piszemy sami; pliki w <c>/usr/share</c> tylko przez <c>pkexec</c> ze stałymi argumentami
/// (źródłem jest plik, który właśnie zapisaliśmy w <c>~/.cache</c>).
/// </summary>
public static class PortalSetup
{
    public const string BackupSuffix = ".explorer3000-kopia";
    public const string SystemPortalDir = "/usr/share/xdg-desktop-portal/portals";
    public const string RestartCommand = "systemctl --user restart xdg-desktop-portal.service";

    static string Home => KnownPaths.Profile;

    static string Env(string name, string fallback)
    {
        var v = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrWhiteSpace(v) ? fallback : v;
    }

    public static string ConfigHome => Env("XDG_CONFIG_HOME", Path.Combine(Home, ".config"));
    public static string DataHome => Env("XDG_DATA_HOME", Path.Combine(Home, ".local/share")); // i18n: bez tłumaczenia (zmienna środowiskowa)
    static string[] ConfigDirs => Env("XDG_CONFIG_DIRS", "/etc/xdg").Split(':', StringSplitOptions.RemoveEmptyEntries);
    static string[] DataDirs => Env("XDG_DATA_DIRS", "/usr/local/share:/usr/share").Split(':', StringSplitOptions.RemoveEmptyEntries); // i18n: bez tłumaczenia (zmienna środowiskowa)

    public static IReadOnlyList<string> Desktops => PortalsConf.Desktops(Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP"));

    public static string UserConfDir => Path.Combine(ConfigHome, PortalsConf.Subdir);
    public static string UserServiceFile => Path.Combine(DataHome, "dbus-1/services", PortalFiles.ServiceFileName);
    public static string UserPortalFile => Path.Combine(DataHome, "xdg-desktop-portal/portals", PortalFiles.PortalFileName);
    public static string SystemPortalFile => Path.Combine(SystemPortalDir, PortalFiles.PortalFileName);
    public static string LegacyPortalFile => Path.Combine(SystemPortalDir, PortalFiles.LegacyPortalFileName);

    static string? Read(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path) : null; }
        catch { return null; }
    }

    // ------------------------------------------------------------------ rozpoznanie

    static XdpVersion? _version;
    static bool _versionKnown;

    /// <summary>Wersja xdg-desktop-portal: z menedżera pakietów, a gdy go nie ma, z <c>--version</c>.</summary>
    public static XdpVersion? Version
    {
        get
        {
            if (_versionKnown) return _version;
            _versionKnown = true;
            if (Desktop.Which("dpkg-query") != null)
                _version = XdpVersion.Parse(Desktop.Capture("dpkg-query", "-W", "-f=${Version}", "xdg-desktop-portal"));
            if (_version == null && Desktop.Which("pacman") != null)
                _version = XdpVersion.Parse(Desktop.Capture("pacman", "-Q", "xdg-desktop-portal")?.Split(' ').Skip(1).FirstOrDefault());
            if (_version == null && Desktop.Which("rpm") != null)
                _version = XdpVersion.Parse(Desktop.Capture("rpm", "-q", "--qf", "%{VERSION}", "xdg-desktop-portal"));
            if (_version == null)
                foreach (var exe in new[] { "/usr/libexec/xdg-desktop-portal", "/usr/lib/xdg-desktop-portal", "/usr/lib/xdg-desktop-portal/xdg-desktop-portal" })
                    if (File.Exists(exe) && XdpVersion.Parse(Desktop.Capture(exe, "--version")) is { } v)
                    {
                        _version = v;
                        break;
                    }
            return _version;
        }
    }

    static bool XdpInstalled => Version != null || File.Exists("/usr/libexec/xdg-desktop-portal") || File.Exists("/usr/lib/xdg-desktop-portal") || Directory.Exists(SystemPortalDir);

    /// <summary>Czy działa <c>portals.conf</c> (1.17+). Bez znanej wersji: gdy gdziekolwiek jest jakiś <c>*portals.conf</c> (pakiety 1.17+ je mają).</summary>
    static bool UsesPortalsConf
    {
        get
        {
            if (Version is { } v) return v.SupportsPortalsConf;
            foreach (var dir in SearchDirs)
            {
                try
                {
                    if (Directory.Exists(dir) && Directory.EnumerateFiles(dir, "*portals.conf").Any()) return true;
                }
                catch
                {
                    // katalog bez dostępu
                }
            }
            return false;
        }
    }

    static IReadOnlyList<string> SearchDirs => PortalsConf.SearchDirs(ConfigHome, ConfigDirs, DataHome, DataDirs);

    /// <summary>Plik usługi D-Bus, którego użyje szyna: najpierw użytkownika, potem katalogi systemowe.</summary>
    static string? EffectiveServiceFile()
    {
        foreach (var dir in new[] { DataHome }.Concat(DataDirs))
        {
            var p = Path.Combine(dir, "dbus-1/services", PortalFiles.ServiceFileName);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    public static PortalStatus Status()
    {
        var version = Version;
        bool usesConf = UsesPortalsConf;
        var eff = PortalsConf.FindEffective(SearchDirs, Desktops, Read);
        bool legacy = File.Exists(LegacyPortalFile);
        bool enabled = usesConf ? eff is { } e && PortalsConf.IsEnabled(e.Text) : legacy;
        var service = EffectiveServiceFile();
        var program = service != null ? PortalFiles.ExecProgram(Read(service) ?? "") : null;
        bool systemPortal = File.Exists(SystemPortalFile);
        bool userPortal = File.Exists(UserPortalFile);
        return new PortalStatus(
            version,
            XdpInstalled,
            usesConf,
            enabled,
            eff?.Path,
            eff is { } x ? PortalsConf.GetValue(x.Text) : null,
            systemPortal,
            userPortal,
            legacy,
            service,
            program,
            program != null && File.Exists(program),
            usesConf ? !systemPortal && version?.ReadsUserPortalFiles != true : !legacy,
            PortalState.Load().SafeMode(DateTime.UtcNow));
    }

    /// <summary>Opis stanu po polsku (okno ustawień, <c>--diag</c>).</summary>
    public static IEnumerable<string> Describe(PortalStatus s)
    {
        yield return $"xdg-desktop-portal: {(s.Version?.ToString() ?? (s.XdpInstalled ? L.T("wersja nieznana") : L.T("nie znaleziono")))}" +
                     (s.UsesPortalsConf ? L.T(" (wybór przez portals.conf)") : L.T(" (bez portals.conf: wybór przez UseIn)"));
        yield return L.T("Okno otwierania i zapisu: ") + (s.Ready ? "Explorer3000" : s.Enabled ? L.T("Explorer3000 (czegoś brakuje, niżej)") : L.T("systemowe"));
        if (s.EffectiveConf != null)
            yield return L.T($"Obowiązujący plik: {s.EffectiveConf}") + (s.ConfValue != null ? $"  ({PortalsConf.Key}={s.ConfValue})" : "");
        yield return L.T("Plik portalu: ") + (s.SystemPortalFile ? SystemPortalFile : s.UserPortalFile ? UserPortalFile + (s.Version?.ReadsUserPortalFiles == true ? "" : L.T(" (ta wersja xdp go nie czyta)")) : L.T("brak")) +
                     (s.LegacyPortalFile ? $"; {LegacyPortalFile}" : "");
        yield return L.T("Usługa D-Bus: ") + (s.ServiceFile == null ? L.T("brak") : $"{s.ServiceFile} → {s.ServiceProgram ?? "?"}" + (s.ServiceProgramExists ? "" : L.T(" (program nie istnieje)")));
        if (s.SafeMode) yield return L.T("Tryb bezpieczny: dwie awarie okna w ciągu doby, używane jest okno systemowe.");
    }

    // ------------------------------------------------------------------ włączanie / wyłączanie

    /// <summary>
    /// Włącza Explorer3000 dla okien otwierania i zapisu w plikach użytkownika. Zwraca listę zmian.
    /// Pliku w <c>/usr/share</c> nie rusza: gdy jest potrzebny, <see cref="PortalStatus.NeedsSystemPortalFile"/> = true
    /// i trzeba wywołać <see cref="InstallSystemPortalFileAsync"/>.
    /// </summary>
    public static List<string> Enable()
    {
        var done = new List<string>();
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException(L.T("Nie znam ścieżki programu."));

        // 1. Usługa D-Bus: z pakietu, jeśli wskazuje istniejący program; inaczej nasza w ~/.local/share/dbus-1/services.
        var service = EffectiveServiceFile();
        var program = service != null ? PortalFiles.ExecProgram(Read(service) ?? "") : null;
        bool userService = service == UserServiceFile;
        if (service == null || program == null || !File.Exists(program) || (userService && program != exe && PortalFiles.IsOurs(Read(service) ?? "")))
        {
            WriteFile(UserServiceFile, PortalFiles.Service(exe));
            done.Add(L.T("Usługa D-Bus: ") + UserServiceFile);
        }

        if (UsesPortalsConf)
        {
            // 2. Plik .portal użytkownika (czyta go dopiero xdp 1.20.1+). Starsze potrzebują pliku systemowego.
            if (!File.Exists(SystemPortalFile) && Version?.ReadsUserPortalFiles == true)
            {
                WriteFile(UserPortalFile, PortalFiles.Portal());
                done.Add(L.T("Plik portalu: ") + UserPortalFile);
            }

            // 3. Wpis w portals.conf.
            var eff = PortalsConf.FindEffective(SearchDirs, Desktops, Read);
            if (eff is { } e && IsUserConf(e.Path))
            {
                if (!PortalsConf.IsEnabled(e.Text)) Backup(e.Path);
                WriteFile(e.Path, PortalsConf.Enable(e.Text));
                done.Add(L.T($"Zmieniony plik: {e.Path} (kopia: {e.Path + BackupSuffix})"));
            }
            else
            {
                var name = Desktops.Count > 0 ? Desktops[0] + "-portals.conf" : "portals.conf";
                var target = Path.Combine(UserConfDir, name);
                if (File.Exists(target)) Backup(target);
                // Kopia z dawnego włączenia: „wyłącz” przywróciłby z niej ustawienia, które użytkownik sam usunął.
                else if (File.Exists(target + BackupSuffix)) File.Move(target + BackupSuffix, target + BackupSuffix + "-poprzednia", overwrite: true);
                WriteFile(target, PortalsConf.CreateFrom(eff?.Text, eff?.Path));
                done.Add(eff != null ? L.T($"Nowy plik: {target} (kopia ustawień z {eff.Value.Path})") : L.T($"Nowy plik: {target}"));
            }
        }

        var state = PortalState.Load();
        state.ResetCrashes();
        state.Save();
        return done;
    }

    /// <summary>Cofa <see cref="Enable"/> w plikach użytkownika. Plik systemowy dla starego xdp usuwa <see cref="RemoveLegacyPortalFileAsync"/>.</summary>
    public static List<string> Disable()
    {
        var done = new List<string>();
        foreach (var name in PortalsConf.FileNames(Desktops).Distinct())
        {
            var path = Path.Combine(UserConfDir, name);
            var text = Read(path);
            if (text == null || !(PortalsConf.IsEnabled(text) || PortalsConf.IsCreatedByUs(text))) continue;
            var restored = PortalsConf.Disable(text);
            var backup = path + BackupSuffix;
            if (restored == null)
            {
                // Plik był nasz. Jeśli zastąpił plik użytkownika, wraca kopia.
                if (File.Exists(backup))
                {
                    WriteFile(path, File.ReadAllText(backup));
                    File.Delete(backup);
                    done.Add(L.T("Przywrócony plik: ") + path);
                }
                else
                {
                    File.Delete(path);
                    done.Add(L.T("Usunięty plik: ") + path);
                }
            }
            else
            {
                WriteFile(path, restored);
                done.Add(L.T("Przywrócony wpis w: ") + path);
            }
        }
        foreach (var path in new[] { UserServiceFile, UserPortalFile })
        {
            var text = Read(path);
            if (text != null && PortalFiles.IsOurs(text))
            {
                File.Delete(path);
                done.Add(L.T("Usunięty plik: ") + path);
            }
        }
        return done;
    }

    static bool IsUserConf(string path) => path.StartsWith(UserConfDir.TrimEnd('/') + "/", StringComparison.Ordinal);

    static void Backup(string path)
    {
        if (File.Exists(path)) File.Copy(path, path + BackupSuffix, overwrite: true);
    }

    static void WriteFile(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // Dowiązanie (ustawienia trzymane w osobnym repozytorium) zostaje, zmienia się plik, na który wskazuje.
        path = SafeFile.Target(path);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, text);
        File.Move(tmp, path, overwrite: true);
    }

    // ------------------------------------------------------------------ pkexec i restart

    /// <summary>Instaluje plik <c>.portal</c> w <c>/usr/share</c> (xdp &lt; 1.20.1 nie czyta katalogu użytkownika).</summary>
    public static Task<(bool Ok, string Message)> InstallSystemPortalFileAsync()
    {
        if (UsesPortalsConf) return PkexecInstallAsync(PortalFiles.Portal(), SystemPortalFile);
        // xdp < 1.17 (Mint 21): bez portals.conf, wybór przez UseIn z bieżącym pulpitem.
        var desktops = (Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "")
            .Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        if (desktops.Count == 0) return Task.FromResult((false, L.T("Nie znam nazwy pulpitu (XDG_CURRENT_DESKTOP).")));
        return PkexecInstallAsync(PortalFiles.Portal(desktops), LegacyPortalFile);
    }

    public static Task<(bool Ok, string Message)> RemoveLegacyPortalFileAsync() =>
        RunAsync("pkexec", ["/bin/rm", "-f", LegacyPortalFile]);

    static Task<(bool Ok, string Message)> PkexecInstallAsync(string content, string target) =>
        RunAsync("pkexec", PortalFiles.RootWrite(target), content);

    /// <summary>Restart xdg-desktop-portal (backend wybierany jest tylko przy jego starcie).</summary>
    public static Task<(bool Ok, string Message)> RestartPortalAsync() =>
        RunAsync("systemctl", ["--user", "restart", "xdg-desktop-portal.service"]);

    static async Task<(bool Ok, string Message)> RunAsync(string program, string[] args, string? input = null)
    {
        try
        {
            var psi = new ProcessStartInfo(program) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true, RedirectStandardInput = input != null };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p == null) return (false, L.T($"Nie udało się uruchomić {program}"));
            if (input != null)
            {
                await p.StandardInput.WriteAsync(input);
                p.StandardInput.Close();
            }
            var err = p.StandardError.ReadToEndAsync();
            await p.StandardOutput.ReadToEndAsync();
            await p.WaitForExitAsync();
            var e = (await err).Trim();
            // pkexec: 126 = odmowa / anulowane okno hasła, 127 = brak uprawnień.
            return p.ExitCode == 0 ? (true, "") : (false, e.Length > 0 ? e : L.T($"{program}: kod {p.ExitCode}"));
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }
}
