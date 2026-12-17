using System.Text.Json.Serialization;
using Explorer3000.Services;

namespace Explorer3000.Models;

/// <summary>
/// Protokół połączenia plikowego. WebDav = WebDAV po HTTPS (adresy <c>davs://</c>), WebDavHttp = WebDAV po zwykłym
/// HTTP (<c>dav://</c>, bez szyfrowania - tylko z ostrzeżeniem). <see cref="Smb"/> - tylko Android (klient SMBLibrary):
/// połączenie powstaje w locie ze sposobu <see cref="HostMethodKind.Smb"/> i nie jest zapisywane; desktop otwiera udziały
/// przez system. Nowe wartości zawsze na końcu (zapis w hosts.json).
/// </summary>
public enum RemoteProtocol { Sftp, Ftp, Ftps, WebDav, WebDavHttp, Smb }

public enum RemoteAuth
{
    /// <summary>Hasło (w Menedżerze poświadczeń / Secret Service, nigdy w config.json).</summary>
    Password,

    /// <summary>Klucz prywatny z pliku; hasło do klucza (jeśli jest) w magazynie poświadczeń. Tylko SFTP.</summary>
    Key,

    /// <summary>FTP/FTPS anonimowo: użytkownik „anonymous”, bez pytania o hasło i bez zapisywania czegokolwiek.</summary>
    Anonymous,
}

/// <summary>
/// Zapisane połączenie z serwerem (SFTP, FTP, FTPS). W konfiguracji są tylko dane jawne:
/// hasła i hasła do kluczy trzyma systemowy magazyn poświadczeń pod <see cref="CredentialTarget"/>.
/// </summary>
public sealed class RemoteConnection
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public RemoteProtocol Protocol { get; set; } = RemoteProtocol.Sftp;
    public string Host { get; set; } = "";
    public int Port { get; set; } = 22;
    public string User { get; set; } = "";
    public RemoteAuth Auth { get; set; } = RemoteAuth.Password;

    /// <summary>Plik klucza prywatnego (OpenSSH, PuTTY .ppk nieobsługiwany) dla <see cref="RemoteAuth.Key"/>.</summary>
    public string? KeyPath { get; set; }

    /// <summary>Folder otwierany po połączeniu, np. "/mnt/tank/dane"; puste = katalog domowy.</summary>
    public string StartPath { get; set; } = "";

    /// <summary>Potwierdzony klucz hosta: algorytm i odcisk SHA256 (jak w ssh: "SHA256:..."). Zmiana blokuje połączenie.</summary>
    public string? HostKeyAlgorithm { get; set; }
    public string? HostKeySha256 { get; set; }

    /// <summary>
    /// FTPS: odcisk SHA256 certyfikatu, któremu użytkownik zaufał mimo braku zaufania systemu (np. samopodpisany),
    /// jak z <c>openssl x509 -fingerprint -sha256</c>. Inny certyfikat blokuje połączenie. Certyfikatów zaufanych
    /// przez system nie zapamiętujemy (odnawiają się co kilka miesięcy).
    /// </summary>
    public string? CertificateSha256 { get; set; }

    /// <summary>
    /// SFTP: algorytm wymiany kluczy z ostatniego udanego połączenia, np. "mlkem768x25519-sha256".
    /// Pokazywany w podpowiedzi, żeby było widać, czy ruch jest chroniony przed „nagraj teraz, odszyfruj później”.
    /// </summary>
    public string? KeyExchange { get; set; }

    /// <summary>Hybrydowa wymiana kluczy odporna na komputery kwantowe (ML-KEM albo NTRU Prime razem z X25519).</summary>
    public static bool IsPostQuantum(string keyExchange) =>
        keyExchange.Contains("mlkem", StringComparison.OrdinalIgnoreCase)
        || keyExchange.Contains("sntrup", StringComparison.OrdinalIgnoreCase);

    /// <summary>Jedno zdanie o ostatniej wymianie kluczy; null, gdy jeszcze nie było połączenia (albo to nie SFTP).</summary>
    [JsonIgnore]
    public string? KeyExchangeSummary => Protocol != RemoteProtocol.Sftp || string.IsNullOrEmpty(KeyExchange) ? null
        : IsPostQuantum(KeyExchange)
            ? L.T($"Ostatnie połączenie: postkwantowe ({KeyExchange})")
            : L.T($"Ostatnie połączenie: klasyczne ({KeyExchange}) - serwer nie ma wymiany postkwantowej (OpenSSH 9.0+)");

    /// <summary>FTPS niejawne (TLS od razu, zwykle port 990) zamiast jawnego (AUTH TLS na porcie 21).</summary>
    public bool FtpsImplicit { get; set; }

    /// <summary>Domyślny port protokołu: 22 (SFTP), 21 (FTP, FTPS jawne), 990 (FTPS niejawne), 443 / 80 (WebDAV).</summary>
    public static int DefaultPort(RemoteProtocol protocol, bool implicitTls) => protocol switch
    {
        RemoteProtocol.Sftp => 22,
        RemoteProtocol.Smb => 445,
        RemoteProtocol.Ftps when implicitTls => 990,
        RemoteProtocol.WebDav => 443,
        RemoteProtocol.WebDavHttp => 80,
        _ => 21,
    };

    /// <summary>WebDAV (HTTPS albo HTTP).</summary>
    public static bool IsWebDav(RemoteProtocol p) => p is RemoteProtocol.WebDav or RemoteProtocol.WebDavHttp;

    /// <summary>Protokół z certyfikatem TLS potwierdzanym odciskiem (FTPS, WebDAV po HTTPS).</summary>
    public static bool UsesCertificate(RemoteProtocol p) => p is RemoteProtocol.Ftps or RemoteProtocol.WebDav;

    [JsonIgnore]
    public string ProtocolName => ProtocolNameOf(Protocol);

    public static string ProtocolNameOf(RemoteProtocol p) => p switch
    {
        RemoteProtocol.Ftp => "FTP",
        RemoteProtocol.Ftps => "FTPS",
        RemoteProtocol.Smb => "SMB",
        RemoteProtocol.WebDav => "WebDAV",
        RemoteProtocol.WebDavHttp => "WebDAV/HTTP",
        _ => "SFTP",
    };

    /// <summary>Podpowiedź do wiersza w pasku bocznym: adres i rodzaj połączenia.</summary>
    public string Describe() =>
        RemotePath.Format(this, string.IsNullOrEmpty(StartPath) ? "/" : StartPath) + "\n" + Protocol switch
        {
            RemoteProtocol.Ftps => FtpsImplicit ? L.T("Połączenie FTPS (szyfrowane, TLS niejawne)") : L.T("Połączenie FTPS (szyfrowane TLS)"),
            RemoteProtocol.Ftp => L.T("Połączenie FTP - bez szyfrowania"),
            RemoteProtocol.Smb => L.T("Udział sieciowy (SMB)"),
            RemoteProtocol.WebDav => L.T("Połączenie WebDAV (szyfrowane HTTPS)"),
            RemoteProtocol.WebDavHttp => L.T("Połączenie WebDAV po HTTP - bez szyfrowania"),
            _ => L.T("Połączenie SFTP (SSH)"),
        } + (Auth == RemoteAuth.Anonymous ? ", anonimowo" : "")
        + (KeyExchangeSummary is { } kex ? "\n" + kex : "");

    [JsonIgnore] // pola wyliczane - nie do hosts.json, config.json ani eksportu
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? $"{User}@{Host}" : Name;

    /// <summary>Nazwa wpisu w magazynie poświadczeń (hasło albo hasło do klucza).</summary>
    [JsonIgnore]
    public string CredentialTarget =>
        $"Explorer3000/{Protocol.ToString().ToLowerInvariant()}/{User}@{Host}:{Port}".ToLowerInvariant();

    /// <summary>Adres korzenia połączenia, np. sftp://user@host:22/</summary>
    [JsonIgnore]
    public string RootUri => Services.RemotePath.Format(this, "/");

    public RemoteConnection Clone() => (RemoteConnection)MemberwiseClone();
}
