using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using Explorer3000.Dialogs;
using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>
/// Uruchamianie metod hosta innych niż SSH i pliki: RDP (mstsc), VNC (TightVNC albo inna przeglądarka), WWW, własny program.
/// Punkt styku dla sekcji „Hosty” (pasek boczny woła tylko te metody). Programy startują bez powłoki,
/// z listą argumentów (<see cref="HostCommand"/>); hasła nigdy nie trafiają do argumentów.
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

    public static string MstscPath => Path.Combine(Environment.SystemDirectory, "mstsc.exe");

    public const string TightVncDownload = "https://www.tightvnc.com/download.php";

    /// <summary>Czy ta metoda jest obsługiwana (np. jest program do RDP/VNC).</summary>
    public static bool CanLaunch(HostMethodKind kind) => kind switch
    {
        HostMethodKind.Web => true,
        HostMethodKind.Custom => true,
        HostMethodKind.Rdp => File.Exists(MstscPath),
        HostMethodKind.Vnc => VncViewerPath() != null,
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

    /// <summary>Uruchamia metodę (Rdp, Vnc, Web, Custom). Błędy pokazuje sama.</summary>
    public static async Task LaunchAsync(Window? owner, HostEntry host, HostMethod method)
    {
        try
        {
            var r = HostLaunchers.Resolve(Settings, host, method);
            switch (r.Source)
            {
                case LaunchSource.MissingLauncher:
                    OfferSettings(owner, HostLaunchers.MissingMessage(method));
                    return;
                case LaunchSource.Launcher:
                case LaunchSource.MethodProgram:
                    LaunchApproved(owner, host, method, r);
                    return;
            }
            switch (method.Kind)
            {
                case HostMethodKind.Web:
                    var uri = HostCommand.WebUrl(host, method);
                    using (Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })) { }
                    break;
                case HostMethodKind.Rdp:
                    await LaunchRdpAsync(owner, host, method);
                    break;
                case HostMethodKind.Vnc:
                    LaunchVnc(owner, host, method);
                    break;
                default:
                    Warn(owner, L.T($"„{method.DisplayName}” nie uruchamia się stąd."));
                    break;
            }
        }
        catch (HostCommandException ex)
        {
            Warn(owner, $"{host.DisplayName} → {method.DisplayName}:\n\n{ex.Message}");
        }
        catch (Exception ex)
        {
            Warn(owner, L.T($"Nie udało się uruchomić „{method.DisplayName}” dla {host.DisplayName}:\n\n{ex.Message}"));
        }
    }

    /// <summary>Ustawienia programów do RDP / VNC (ścieżki, wybór przeglądarki VNC).</summary>
    public static bool ShowSettings(Window? owner)
    {
        var dlg = new HostViewersDialog(Settings);
        if (owner != null) dlg.Owner = owner;
        if (dlg.ShowDialog() != true) return false;
        App.Config.HostViewers = dlg.Result;
        ConfigService.Save(App.Config);
        SettingsChanged?.Invoke();
        return true;
    }

    /// <summary>Zapisano „Programy połączeń” (pasek przebudowuje listę hostów: nazwy sposobów, „brak programu”).</summary>
    public static event Action? SettingsChanged;

    /// <summary>Zapomina hasło RDP hosta: w magazynie programu i poświadczenie TERMSRV/host dla mstsc.</summary>
    public static void ForgetRdpPassword(HostEntry host, HostMethod method)
    {
        try { Remote.Secrets?.Delete(host.SecretTarget(method)); } catch { }
        try { RdpCredential.Delete(HostCommand.RdpCredentialTarget(HostCommand.Target(host, method))); } catch { }
    }

    // ---------------------------------------------------------- wykrywanie programów

    public static string? FindTightVnc()
    {
        if (Settings.TightVncPath is { } own && File.Exists(own)) return own;
        return HostTools.FirstExisting(HostTools.TightVncCandidates(Environment.GetEnvironmentVariable), File.Exists);
    }

    /// <summary>Gotowe szablony własnych rodzajów dla programów zainstalowanych tutaj (TightVNC, RealVNC, UltraVNC, TigerVNC, PuTTY, WinSCP).</summary>
    public static List<LauncherTemplate> DetectTemplates() =>
        HostLaunchers.Detect(SystemProgramProbe.Instance, windows: true, App.Config.HostViewers.TightVncPath);

    /// <summary>Program po nazwie (PATH, bez bieżącego folderu) albo pełnej ścieżce; zmienne %…% rozwinięte.</summary>
    public static string? ResolveProgram(string program) =>
        HostTools.Resolve(Environment.ExpandEnvironmentVariables(program.Trim()), Environment.GetEnvironmentVariable("PATH"), windows: true, File.Exists);

    static string? VncViewerPath() => Settings.VncMode switch
    {
        HostViewerSettings.Launcher => Settings.FindLauncher(Settings.VncLauncherId) is { } l ? ResolveProgram(l.Program) : null,
        HostViewerSettings.Custom => Settings.VncProgram is { } p ? ResolveProgram(p) : null,
        _ => FindTightVnc(),
    };

    // ---------------------------------------------------------- RDP

    /// <summary>Hosty, dla których w tej sesji wybrano „niech pyta Pulpit zdalny” (bez ponownego pytania).</summary>
    static readonly HashSet<string> RdpDeclined = new(StringComparer.OrdinalIgnoreCase);

    static async Task LaunchRdpAsync(Window? owner, HostEntry host, HostMethod method)
    {
        var t = HostCommand.Target(host, method);
        if (!File.Exists(MstscPath)) throw new HostCommandException(L.T("Nie znaleziono Pulpitu zdalnego (mstsc.exe) w folderze systemowym."));
        var cmd = HostCommand.Mstsc(MstscPath, t);
        if (t.User.Length > 0)
        {
            var target = host.SecretTarget(method);
            var termsrv = HostCommand.RdpCredentialTarget(t);
            string? password = await Task.Run(() =>
            {
                try { return Remote.Secrets?.Get(target); }
                catch { return null; }
            });
            if (password == null && !RdpDeclined.Contains(target) && !RdpCredential.Exists(termsrv))
            {
                var dlg = new RdpPasswordDialog(t);
                if (owner != null) dlg.Owner = owner;
                if (dlg.ShowDialog() != true) return;
                if (dlg.Remember && dlg.Password.Length > 0)
                {
                    password = dlg.Password;
                    try { Remote.Secrets?.Set(target, t.User, password); }
                    catch (Exception ex) { Warn(owner, L.T($"Hasło nie zostało zapamiętane w programie:\n{ex.Message}")); }
                }
                else
                {
                    RdpDeclined.Add(target);
                }
            }
            // Hasło dla mstsc tylko przez Menedżera poświadczeń (TERMSRV/host), nigdy w linii poleceń (cmdkey /pass: widać w liście procesów).
            if (password != null)
            {
                try { RdpCredential.Write(termsrv, t.User, password); }
                catch { } // bez poświadczenia mstsc po prostu zapyta o hasło
            }
        }
        Start(cmd);
    }

    // ---------------------------------------------------------- VNC

    static void LaunchVnc(Window? owner, HostEntry host, HostMethod method)
    {
        var t = HostCommand.Target(host, method);
        LaunchCommand cmd;
        if (Settings.VncMode == HostViewerSettings.Custom)
        {
            var program = Settings.VncProgram;
            var resolved = program != null ? ResolveProgram(program) : null;
            if (resolved == null)
            {
                OfferSettings(owner, program == null
                    ? L.T("Nie wskazano programu VNC.")
                    : L.T($"Nie znaleziono programu VNC „{program}”."));
                return;
            }
            cmd = HostCommand.Custom(resolved, Settings.VncArguments, t);
        }
        else
        {
            var tight = FindTightVnc();
            if (tight == null)
            {
                OfferSettings(owner, L.F("Nie znaleziono TightVNC Viewer (tvnviewer.exe w Program Files).\n\nPobierz go z {0} (wystarczy „TightVNC Viewer”, bez serwera) albo wskaż inny program VNC.", TightVncDownload));
                return;
            }
            cmd = HostCommand.VncViewer(tight, t);
        }
        Start(cmd);
    }

    static void OfferSettings(Window? owner, string message)
    {
        var answer = owner != null
            ? MessageBox.Show(owner, message + "\n\n" + L.T("Otworzyć „Programy połączeń”?"), "Explorer3000", MessageBoxButton.YesNo, MessageBoxImage.Information)
            : MessageBox.Show(message + "\n\n" + L.T("Otworzyć „Programy połączeń”?"), "Explorer3000", MessageBoxButton.YesNo, MessageBoxImage.Information);
        if (answer == MessageBoxResult.Yes) ShowSettings(owner);
    }

    // ---------------------------------------------------------- program z bazy hostów (zatwierdzany)

    static byte[]? _approvalKey;

    /// <summary>Klucz zatwierdzeń tego komputera (plik w folderze konfiguracji; bez pliku - tylko na czas sesji).</summary>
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
    static void LaunchApproved(Window? owner, HostEntry host, HostMethod method, LaunchResolution r)
    {
        var t = HostLaunchers.Target(host, method, r);
        HostLaunchers.Command(r, t, r.Program); // walidacja nazwy i wartości, zanim szukamy programu
        var resolved = ResolveProgram(r.Program);
        if (resolved == null)
        {
            if (r.Launcher != null)
            {
                OfferSettings(owner, L.T($"Nie znaleziono programu „{r.Program}” (rodzaj połączenia „{r.Launcher.Name}”)."));
                return;
            }
            throw new HostCommandException(L.T($"Nie znaleziono programu „{r.Program}”."));
        }
        // Na pełnej ścieżce: „run” znalezione jako run.bat też podlega zasadom dla .bat/.cmd.
        var cmd = HostLaunchers.Command(r, t, resolved);
        if (!HostLaunchers.IsApproved(ApprovalKey, r, method))
        {
            var dlg = new CommandApprovalDialog(host, method, cmd, r.Template, r.Launcher?.Name);
            if (owner != null) dlg.Owner = owner;
            if (dlg.ShowDialog() != true) return;
            var hash = HostLaunchers.ApprovalHash(ApprovalKey, r, method);
            if (r.Launcher != null) SaveLauncherApproval(r.Launcher, hash);
            else SaveApproval(host, method, hash);
        }
        Start(cmd);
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

    static void Start(LaunchCommand cmd)
    {
        var psi = new ProcessStartInfo(cmd.Program)
        {
            UseShellExecute = false,
            WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        };
        foreach (var a in cmd.Arguments) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi);
    }

    static void Warn(Window? owner, string message)
    {
        if (owner != null) MessageBox.Show(owner, message, "Explorer3000", MessageBoxButton.OK, MessageBoxImage.Warning);
        else if (App.Ops != null) App.Ops.Warn(message);
        else MessageBox.Show(message, "Explorer3000", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}

/// <summary>
/// Poświadczenie domenowe TERMSRV/host dla Pulpitu zdalnego (CredWrite, typ CRED_TYPE_DOMAIN_PASSWORD).
/// Trwałość „sesja logowania”: znika po wylogowaniu; program zapisuje je przed każdym połączeniem z hasła w swoim magazynie.
/// </summary>
static class RdpCredential
{
    const int CRED_TYPE_DOMAIN_PASSWORD = 2;
    const int CRED_PERSIST_SESSION = 1;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct CREDENTIAL
    {
        public int Flags;
        public int Type;
        public string TargetName;
        public string? Comment;
        public long LastWritten;
        public int CredentialBlobSize;
        public IntPtr CredentialBlob;
        public int Persist;
        public int AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string? UserName;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredWriteW(ref CREDENTIAL cred, int flags);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredReadW(string target, int type, int flags, out IntPtr cred);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredDeleteW(string target, int type, int flags);

    [DllImport("advapi32.dll")]
    static extern void CredFree(IntPtr buffer);

    public static bool Exists(string target)
    {
        if (!CredReadW(target, CRED_TYPE_DOMAIN_PASSWORD, 0, out var ptr)) return false;
        CredFree(ptr);
        return true;
    }

    public static void Write(string target, string user, string password)
    {
        var bytes = Encoding.Unicode.GetBytes(password);
        var blob = Marshal.AllocHGlobal(Math.Max(1, bytes.Length));
        try
        {
            Marshal.Copy(bytes, 0, blob, bytes.Length);
            var c = new CREDENTIAL
            {
                Type = CRED_TYPE_DOMAIN_PASSWORD,
                TargetName = target,
                Comment = L.T("Explorer3000: Pulpit zdalny"),
                CredentialBlobSize = bytes.Length,
                CredentialBlob = blob,
                Persist = CRED_PERSIST_SESSION,
                UserName = user,
            };
            if (!CredWriteW(ref c, 0)) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }
        finally
        {
            for (int i = 0; i < bytes.Length; i++) Marshal.WriteByte(blob, i, 0);
            Marshal.FreeHGlobal(blob);
            Array.Clear(bytes);
        }
    }

    public static void Delete(string target) => CredDeleteW(target, CRED_TYPE_DOMAIN_PASSWORD, 0);
}
