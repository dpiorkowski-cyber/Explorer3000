using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Avalonia.Controls;
using Explorer3000.Linux.Ui;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Services;

/// <summary>
/// Uruchamianie metod hosta innych niż SSH i pliki: RDP (Remmina albo xfreerdp), VNC (Remmina, vncviewer, gvncviewer
/// albo inny program), WWW (xdg-open), własny program. Punkt styku dla sekcji „Hosty” (pasek boczny woła tylko te metody).
/// Programy startują bez powłoki, z listą argumentów (<see cref="HostCommand"/>); hasło dla xfreerdp idzie
/// tylko przez standardowe wejście (/from-stdin), nigdy w argumentach.
/// </summary>
public static class HostLaunch
{
    static bool _migrated;

    /// <summary>Ustawienia tego komputera; za pierwszym razem dawne „inny program VNC” przechodzi do własnego rodzaju (z zachowaną zgodą).</summary>
    static HostViewerSettings Settings
    {
        get
        {
            var s = App.Config.HostViewers;
            if (!_migrated)
            {
                _migrated = true;
                if (HostLaunchers.MigrateLegacyVnc(s, ApprovalKey))
                {
                    try { ConfigService.Save(App.Config); }
                    catch { }
                }
            }
            return s;
        }
    }

    /// <summary>Przy starcie: Core czyta własne rodzaje z ustawień (nazwy sposobów, porty), dawne ustawienie VNC przeniesione.</summary>
    public static void Install()
    {
        HostLaunchers.Source = () => App.Config.HostViewers;
        _ = Settings;
    }

    /// <summary>Zapisano „Programy połączeń” (pasek przebudowuje listę hostów: nazwy sposobów, „brak programu”).</summary>
    public static event Action? SettingsChanged;

    /// <summary>Czy ta metoda jest obsługiwana (np. jest program do RDP/VNC).</summary>
    public static bool CanLaunch(HostMethodKind kind) => kind switch
    {
        HostMethodKind.Web => true,
        HostMethodKind.Custom => true,
        HostMethodKind.Rdp => RdpProgram() != null,
        HostMethodKind.Vnc => VncProgram() != null,
        _ => false,
    };

    /// <summary>
    /// Stan sposobu w menu hosta: null = da się uruchomić; inaczej krótki dopisek („brak programu”).
    /// Sposób z dopiskiem zostaje klikalny - kliknięcie wyjaśnia i proponuje „Programy połączeń”.
    /// </summary>
    public static string? MissingNote(HostMethod m)
    {
        if (m.Kind is HostMethodKind.Files or HostMethodKind.Ssh or HostMethodKind.Web or HostMethodKind.Smb) return null;
        var r = HostLaunchers.Resolve(Settings, new HostEntry(), m);
        return r.Source switch
        {
            LaunchSource.MissingLauncher => L.T("brak programu"),
            LaunchSource.Launcher or LaunchSource.SettingsProgram when ResolveProgram(r.Program) == null => L.T("brak programu"),
            LaunchSource.Builtin when !CanLaunch(m.Kind) => L.T("brak programu"),
            _ => null,
        };
    }

    /// <summary>Gotowe szablony własnych rodzajów dla programów w PATH (Remmina, vncviewer, gvncviewer).</summary>
    public static List<LauncherTemplate> DetectTemplates() => HostLaunchers.Detect(SystemProgramProbe.Instance, windows: false);

    /// <summary>Uruchamia metodę (Rdp, Vnc, Web, Custom). Błędy pokazuje sama.</summary>
    public static async Task LaunchAsync(Window? owner, HostEntry host, HostMethod method)
    {
        var w = owner ?? App.Ops.Owner;
        try
        {
            var r = HostLaunchers.Resolve(Settings, host, method);
            switch (r.Source)
            {
                case LaunchSource.MissingLauncher:
                    await OfferSettings(w, HostLaunchers.MissingMessage(method));
                    return;
                case LaunchSource.Launcher:
                case LaunchSource.MethodProgram:
                    await LaunchApprovedAsync(w, host, method, r);
                    return;
            }
            switch (method.Kind)
            {
                case HostMethodKind.Web:
                    var uri = HostCommand.WebUrl(host, method);
                    if (!Desktop.Run("xdg-open", new[] { uri.AbsoluteUri }))
                        throw new HostCommandException(L.T("Nie udało się otworzyć przeglądarki (brak xdg-open?)."));
                    break;
                case HostMethodKind.Rdp:
                    await LaunchRdpAsync(w, host, method);
                    break;
                case HostMethodKind.Vnc:
                    await LaunchVncAsync(w, host, method);
                    break;
                default:
                    await Dialogs.Info(w, "Explorer3000", L.T($"„{method.DisplayName}” nie uruchamia się stąd."));
                    break;
            }
        }
        catch (HostCommandException ex)
        {
            await Dialogs.Info(w, "Explorer3000", $"{host.DisplayName} → {method.DisplayName}:\n\n{ex.Message}");
        }
        catch (Exception ex)
        {
            await Dialogs.Info(w, "Explorer3000", L.T($"Nie udało się uruchomić „{method.DisplayName}” dla {host.DisplayName}:\n\n{ex.Message}"));
        }
    }

    /// <summary>Ustawienia programów do RDP / VNC (ścieżki, wybór przeglądarki VNC).</summary>
    public static async Task<bool> ShowSettingsAsync(Window? owner)
    {
        var result = await HostLaunchDialogs.ViewerSettings(owner ?? App.Ops.Owner, Settings);
        if (result == null) return false;
        App.Config.HostViewers = result;
        ConfigService.Save(App.Config);
        SettingsChanged?.Invoke();
        return true;
    }

    // ---------------------------------------------------------- wykrywanie programów

    static IEnumerable<string> MultiarchLibDirs()
    {
        try { return Directory.GetDirectories("/usr/lib", "*-linux-gnu"); }
        catch { return Array.Empty<string>(); }
    }

    /// <summary>Remmina z wtyczką protokołu („rdp” albo „vnc”); null = brak.</summary>
    public static string? Remmina(string protocol) =>
        Desktop.Which("remmina") is { } p && HostTools.RemminaHasPlugin(protocol, HostTools.RemminaPluginDirs(MultiarchLibDirs()), Directory.Exists, File.Exists)
            ? p : null;

    public static string? FreeRdp => Desktop.Which("xfreerdp3") ?? Desktop.Which("xfreerdp");

    /// <summary>Program po nazwie (PATH) albo ścieżce; „~/” = katalog domowy.</summary>
    public static string? ResolveProgram(string program)
    {
        program = program.Trim();
        if (program.StartsWith("~/")) program = Path.Combine(KnownPaths.Profile, program[2..]);
        return HostTools.Resolve(program, Environment.GetEnvironmentVariable("PATH"), windows: false, File.Exists);
    }

    /// <summary>Program do RDP według ustawień: (ścieżka, czy Remmina).</summary>
    static (string Path, bool IsRemmina)? RdpProgram()
    {
        var mode = Settings.RdpLinux;
        if (mode != HostViewerSettings.FreeRdp && Remmina("rdp") is { } r) return (r, true);
        if (mode != HostViewerSettings.Remmina && FreeRdp is { } f) return (f, false);
        return null;
    }

    static string? VncProgram() => Settings.VncMode switch
    {
        HostViewerSettings.Launcher => Settings.FindLauncher(Settings.VncLauncherId) is { } l ? ResolveProgram(l.Program) : null,
        HostViewerSettings.Custom => Settings.VncProgram is { } p ? ResolveProgram(p) : null,
        _ => Remmina("vnc") ?? Desktop.Which("vncviewer") ?? Desktop.Which("gvncviewer"),
    };

    /// <summary>Główna wersja FreeRDP: xfreerdp3 = 3, xfreerdp - z „/version” (domyślnie 2).</summary>
    static async Task<int> FreeRdpMajorAsync(string path)
    {
        if (Path.GetFileName(path) == "xfreerdp3") return 3;
        return await Task.Run(() =>
        {
            try
            {
                var psi = new ProcessStartInfo(path) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
                psi.ArgumentList.Add("/version");
                using var p = Process.Start(psi);
                if (p == null) return 2;
                var outTask = p.StandardOutput.ReadToEndAsync();
                var errTask = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(3000))
                {
                    try { p.Kill(); } catch { }
                    return 2;
                }
                return HostCommand.ParseFreeRdpMajor(outTask.Result + "\n" + errTask.Result) ?? 2;
            }
            catch
            {
                return 2;
            }
        });
    }

    // ---------------------------------------------------------- RDP

    /// <summary>Polecenie instalacji FreeRDP (Debian i Ubuntu: nazwa pakietu zależy od wydania).</summary>
    internal static string FreeRdpHint => SystemPackages.Current == PackageFamily.Apt
        ? L.T("sudo apt install freerdp2-x11 lub freerdp3-x11")
        : SystemPackages.Hint(SystemPackages.FreeRdp);

    static async Task LaunchRdpAsync(Window owner, HostEntry host, HostMethod method)
    {
        var t = HostCommand.Target(host, method);
        var mode = Settings.RdpLinux;
        string? remmina = mode != HostViewerSettings.FreeRdp ? Remmina("rdp") : null;
        if (remmina != null)
        {
            // Remmina sama pyta o hasło (i może je zapamiętać u siebie).
            Start(HostCommand.Remmina(remmina, "rdp", t), null);
            return;
        }
        string? freerdp = mode != HostViewerSettings.Remmina ? FreeRdp : null;
        if (freerdp == null)
        {
            var remminaHint = SystemPackages.Hint(SystemPackages.RemminaRdp);
            var freerdpHint = FreeRdpHint;
            await OfferSettings(owner, mode == HostViewerSettings.Remmina
                ? L.T($"Nie znaleziono Remminy z obsługą RDP. Zainstaluj: {remminaHint}")
                : L.T($"Nie znaleziono programu do RDP. Zainstaluj Remminę ({remminaHint}) albo FreeRDP ({freerdpHint})."));
            return;
        }

        var cmd = HostCommand.FreeRdp(freerdp, t, await FreeRdpMajorAsync(freerdp));
        var target = host.SecretTarget(method);
        string? password = await Task.Run(() =>
        {
            try { return Remote.Secrets?.Get(target); }
            catch { return null; }
        });
        if (password == null)
        {
            var answer = await HostLaunchDialogs.AskRdpPassword(owner, t, SecretToolStore.Available);
            if (answer == null) return;
            password = answer.Value.Password;
            if (answer.Value.Remember)
            {
                var pw = password;
                var error = await Task.Run(() =>
                {
                    try
                    {
                        Remote.Secrets?.Set(target, t.User, pw);
                        return null;
                    }
                    catch (Exception ex) { return ex.Message; }
                });
                if (error != null) await Dialogs.Info(owner, "Explorer3000", L.T($"Hasło nie zostało zapamiętane:\n{error}"));
            }
        }
        Start(cmd, password, owner);
    }

    // ---------------------------------------------------------- VNC

    static async Task LaunchVncAsync(Window owner, HostEntry host, HostMethod method)
    {
        var t = HostCommand.Target(host, method);
        if (Settings.VncMode == HostViewerSettings.Custom)
        {
            var program = Settings.VncProgram;
            var resolved = program != null ? ResolveProgram(program) : null;
            if (resolved == null)
            {
                await OfferSettings(owner, program == null ? L.T("Nie wskazano programu VNC.") : L.T($"Nie znaleziono programu VNC „{program}”."));
                return;
            }
            Start(HostCommand.Custom(resolved, Settings.VncArguments, t), null);
            return;
        }
        if (Remmina("vnc") is { } remmina) Start(HostCommand.Remmina(remmina, "vnc", t), null);
        else if (Desktop.Which("vncviewer") is { } viewer) Start(HostCommand.VncViewer(viewer, t), null);
        else if (Desktop.Which("gvncviewer") is { } gvnc) Start(HostCommand.GVncViewer(gvnc, t), null);
        else
            await OfferSettings(owner, L.T($"Nie znaleziono przeglądarki VNC. Zainstaluj Remminę ({SystemPackages.Hint(SystemPackages.RemminaVnc)}) albo TigerVNC ({SystemPackages.Hint(SystemPackages.TigerVnc)})."));
    }

    static async Task OfferSettings(Window owner, string message)
    {
        if (await Dialogs.Confirm(owner, "Explorer3000", message + "\n\n" + L.T("Otworzyć „Programy połączeń”?"), L.T("Otwórz"), L.T("Zamknij")))
            await ShowSettingsAsync(owner);
    }

    // ---------------------------------------------------------- program z bazy hostów (zatwierdzany)

    static byte[]? _approvalKey;

    /// <summary>Klucz zatwierdzeń tego komputera (plik 600 w folderze konfiguracji; bez pliku - tylko na czas sesji).</summary>
    static byte[] ApprovalKey => _approvalKey ??= LaunchApproval.LoadOrCreateKey(ConfigService.Dir) ?? RandomNumberGenerator.GetBytes(32);

    /// <summary>Unieważnia wszystkie zatwierdzone polecenia (nowy klucz): każde zapyta ponownie.</summary>
    public static void ResetApprovals()
    {
        try { File.Delete(Path.Combine(ConfigService.Dir, LaunchApproval.KeyFileName)); } catch { }
        _approvalKey = null;
    }

    /// <summary>
    /// Program spoza wbudowanych: własny rodzaj (zgoda w rodzaju, ustawienia tego komputera) albo program zapisany
    /// w sposobie (zgoda w sposobie). Pierwsze uruchomienie i każda zmiana programu albo argumentów pytają.
    /// </summary>
    static async Task LaunchApprovedAsync(Window owner, HostEntry host, HostMethod method, LaunchResolution r)
    {
        var t = HostLaunchers.Target(host, method, r);
        HostLaunchers.Command(r, t, r.Program); // walidacja nazwy i wartości, zanim szukamy programu
        var resolved = ResolveProgram(r.Program);
        if (resolved == null)
        {
            if (r.Launcher != null)
            {
                await OfferSettings(owner, L.T($"Nie znaleziono programu „{r.Program}” (rodzaj połączenia „{r.Launcher.Name}”)."));
                return;
            }
            throw new HostCommandException(L.T($"Nie znaleziono programu „{r.Program}”."));
        }
        var cmd = HostLaunchers.Command(r, t, resolved);
        if (!HostLaunchers.IsApproved(ApprovalKey, r, method))
        {
            if (!await HostLaunchDialogs.ApproveCommand(owner, host, method, cmd, r.Template, r.Launcher?.Name)) return;
            var hash = HostLaunchers.ApprovalHash(ApprovalKey, r, method);
            if (r.Launcher != null) SaveLauncherApproval(r.Launcher, hash);
            else SaveApproval(host, method, hash);
        }
        Start(cmd, null);
    }

    /// <summary>Zgoda dla własnego rodzaju: w ustawieniach tego komputera (config.json), nie w bazie hostów.</summary>
    static void SaveLauncherApproval(HostLauncher launcher, string hash)
    {
        launcher.ApprovedCommandHash = hash;
        try { ConfigService.Save(App.Config); }
        catch { } // zgoda działa do końca sesji
    }

    static void SaveApproval(HostEntry host, HostMethod method, string hash)
    {
        method.ApprovedCommandHash = hash;
        try
        {
            var store = App.Hosts;
            if (store == null || store.IsLocked) return;
            var live = store.Database.Hosts.FirstOrDefault(h => h.Id == host.Id)?.Methods.FirstOrDefault(m => m.Id == method.Id);
            if (live == null) return;
            live.ApprovedCommandHash = hash;
            store.Save();
        }
        catch
        {
            // Zapis się nie udał: zatwierdzenie działa do końca sesji (obiekt metody), potem zapyta ponownie.
        }
    }

    // ---------------------------------------------------------- uruchamianie

    /// <summary>
    /// Start bez powłoki. Z hasłem (xfreerdp): hasło i nowa linia na standardowe wejście, wejście zamknięte;
    /// jeśli program szybko skończy się błędem (złe hasło, zmieniony certyfikat), pokazujemy koniec jego komunikatów.
    /// </summary>
    static void Start(LaunchCommand cmd, string? password, Window? owner = null)
    {
        var psi = new ProcessStartInfo(cmd.Program)
        {
            UseShellExecute = false,
            WorkingDirectory = KnownPaths.Profile,
        };
        foreach (var a in cmd.Arguments) psi.ArgumentList.Add(a);
        bool stdin = cmd.PasswordOnStdin;
        if (stdin)
        {
            psi.RedirectStandardInput = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.StandardInputEncoding = new UTF8Encoding(false);
        }
        var p = Process.Start(psi) ?? throw new HostCommandException(L.T($"Nie udało się uruchomić {Path.GetFileName(cmd.Program)}."));
        if (!stdin)
        {
            p.Dispose();
            return;
        }
        var tail = new Queue<string>();
        void Collect(string? line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            lock (tail)
            {
                tail.Enqueue(line);
                while (tail.Count > 12) tail.Dequeue();
            }
        }
        p.OutputDataReceived += (_, e) => Collect(e.Data);
        p.ErrorDataReceived += (_, e) => Collect(e.Data);
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        try
        {
            p.StandardInput.Write((password ?? "") + "\n");
            p.StandardInput.Close();
        }
        catch
        {
            // program skończył się, zanim przeczytał hasło - zobaczymy to po kodzie wyjścia
        }
        var started = DateTime.UtcNow;
        var name = Path.GetFileName(cmd.Program);
        _ = Task.Run(async () =>
        {
            using (p)
            {
                await p.WaitForExitAsync();
                if (p.ExitCode == 0 || DateTime.UtcNow - started > TimeSpan.FromSeconds(20)) return;
                string text;
                lock (tail) text = string.Join("\n", tail);
                var message = L.T($"{name} zakończył się błędem (kod {p.ExitCode}). Najczęściej: złe hasło, serwer niedostępny albo zmieniony certyfikat serwera (FreeRDP pamięta certyfikat po pierwszym połączeniu).\n\n{text}");
                Avalonia.Threading.Dispatcher.UIThread.Post(async () => await Dialogs.Info(owner ?? App.Ops.Owner, "Explorer3000", message));
            }
        });
    }
}
