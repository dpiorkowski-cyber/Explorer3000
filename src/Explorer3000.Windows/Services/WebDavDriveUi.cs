using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Windows;
using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>
/// „Podłącz jako dysk” na Windows (D24): host WebDAV jako dysk sieciowy przez systemową usługę WebClient
/// (jak „Mapuj dysk sieciowy”). Certyfikat, któremu zaufano tylko w programie, trzeba najpierw dodać do zaufanych
/// certyfikatów konta (Windows pokazuje własne ostrzeżenie), bo WebClient łączy się tylko z zaufanym.
/// Dysk jest tymczasowy (do wylogowania) i bez zapisanego hasła.
/// </summary>
public static class WebDavDriveUi
{
    public static async Task MountAsync(RemoteConnection c, Window? owner, Action<string> navigate)
    {
        WebDavDriveInfo info;
        try
        {
            App.Ops.Status(L.T($"Łączenie z {c.DisplayName}…"));
            info = await WebDavDrive.PrepareAsync(c);
        }
        catch (RemoteCancelledException)
        {
            return;
        }
        catch (Exception ex)
        {
            App.Ops.Warn(L.T($"Nie można połączyć z {c.Host}.\n{ex.Message}"));
            return;
        }

        if (info.PinnedCertificate is { } cert)
        {
            using (cert)
            {
                if (!WebDavDrive.MatchesHost(cert, c.Host))
                {
                    var names = string.Join(", ", WebDavDrive.CertificateNames(cert));
                    App.Ops.Warn(L.T($"Certyfikat serwera jest wystawiony na: {names}, a host łączy się z adresem {c.Host}. Windows nie podłączy takiego dysku.") + "\n\n" +
                        L.T("Zmień adres hosta na jedną z tych nazw (np. nazwę komputera z udostępnieniem Explorer3000) i spróbuj ponownie."));
                    return;
                }
                if (!TrustedByWindows(cert))
                {
                    var answer = MessageBox.Show(owner ?? Application.Current.MainWindow,
                        L.T($"Windows podłącza dysk WebDAV tylko z serwerem, którego certyfikatowi ufa system. Certyfikat {c.Host} jest zaufany tylko w Explorer3000.") + "\n\n" +
                        L.T($"Dodać go do zaufanych certyfikatów Twojego konta Windows? Odcisk SHA-256:\n{c.CertificateSha256}") + "\n\n" +
                        L.T("Windows wyświetli ostrzeżenie zabezpieczeń - potwierdź je przyciskiem „Tak”. Certyfikat usuniesz w certmgr.msc → Zaufane główne urzędy certyfikacji.") +
                        (WebDavDrive.CanSignCertificates(cert)
                            ? "\n\n" + L.T("UWAGA: to certyfikat urzędu (CA). Po dodaniu ktoś, kto ma jego klucz (np. administrator serwera), może wystawić certyfikat dowolnej strony, któremu zaufa Twój Windows i przeglądarka.")
                            : ""),
                        L.T("Podłącz jako dysk"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
                    if (answer != MessageBoxResult.Yes) return;
                    try
                    {
                        using var store = new X509Store(StoreName.Root, StoreLocation.CurrentUser);
                        store.Open(OpenFlags.ReadWrite);
                        store.Add(cert);
                    }
                    catch (Exception ex)
                    {
                        App.Ops.Warn(L.T($"Certyfikat nie został dodany do zaufanych - dysk nie zostanie podłączony.\n{ex.Message}"));
                        return;
                    }
                }
            }
        }

        App.Ops.Status(L.T($"Podłączanie {c.DisplayName} jako dysku…"));
        var remote = UncOf(info);
        var (code, drive) = await Task.Run(() => Connect(remote, info.User, info.Secret));
        if (code != 0)
        {
            App.Ops.Warn(L.T($"Windows nie podłączył dysku {remote}.\n{new Win32Exception(code).Message} (kod {code})") + "\n\n" + Hint(code, c));
            return;
        }
        App.Ops.Status(L.T($"Podłączono {c.DisplayName} jako dysk {drive}. Windows pobiera tą drogą pliki do 50 MB - większe kopiuj przez host w Explorer3000."));
        navigate(drive + "\\");
    }

    static bool TrustedByWindows(X509Certificate2 cert)
    {
        using var chain = new X509Chain();
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        try { return chain.Build(cert); }
        catch { return false; }
    }

    /// <summary>Adres UNC usługi WebClient: \\host@SSL@port\ścieżka (folder główny serwera = DavWWWRoot).</summary>
    internal static string UncOf(WebDavDriveInfo info)
    {
        var u = info.Url;
        bool ssl = u.Scheme == Uri.UriSchemeHttps;
        var host = u.IdnHost;
        var server = host + (ssl ? "@SSL" : "") + (u.IsDefaultPort ? "" : "@" + u.Port);
        var segments = u.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString).ToList();
        if (segments.Count == 0) segments.Add("DavWWWRoot");
        return @"\\" + server + @"\" + string.Join(@"\", segments);
    }

    static string Hint(int code, RemoteConnection c) => code switch
    {
        1244 or 5 => L.T("Windows nie ufa certyfikatowi serwera albo odrzucił logowanie. Po zwykłym HTTP Windows domyślnie nie wysyła hasła jawnym tekstem."),
        1326 or 86 or 2202 => L.T("Serwer odrzucił użytkownika albo hasło."),
        53 or 67 => L.T($"Windows nie znalazł serwera {c.Host}. Sprawdź, czy działa usługa WebClient (services.msc) i czy adres jest nazwą z certyfikatu."),
        85 => L.T("Brak wolnej litery dysku."),
        _ => L.T("Explorer3000 łączy się z tym serwerem także bez dysku: kliknij host w pasku bocznym."),
    };

    // =====================================================================
    // mpr.dll
    // =====================================================================

    const int RESOURCETYPE_DISK = 1;
    const int CONNECT_TEMPORARY = 0x4;
    const int CONNECT_REDIRECT = 0x80;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    sealed class NetResource
    {
        public int Scope;
        public int Type;
        public int DisplayType;
        public int Usage;
        public string? LocalName;
        public string? RemoteName;
        public string? Comment;
        public string? Provider;
    }

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    static extern int WNetUseConnection(IntPtr owner, NetResource resource, string? password, string? user, int flags,
        StringBuilder accessName, ref int bufferSize, out int result);

    /// <summary>Podłączenie na pierwszej wolnej literze; hasło idzie wywołaniem API (nie linią poleceń).</summary>
    static (int Code, string Drive) Connect(string remote, string? user, string? password)
    {
        var res = new NetResource { Type = RESOURCETYPE_DISK, RemoteName = remote };
        var access = new StringBuilder(260);
        int size = access.Capacity;
        int code = WNetUseConnection(IntPtr.Zero, res, password, user, CONNECT_TEMPORARY | CONNECT_REDIRECT, access, ref size, out _);
        return (code, access.ToString().TrimEnd('\\'));
    }
}
