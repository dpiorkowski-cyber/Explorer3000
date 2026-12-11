namespace Explorer3000.Models;

public enum RemoteProtocol { Sftp, Ftp, Ftps }

public enum RemoteAuth
{
    /// <summary>Hasło (w Menedżerze poświadczeń / Secret Service, nigdy w config.json).</summary>
    Password,

    /// <summary>Klucz prywatny z pliku; hasło do klucza (jeśli jest) w magazynie poświadczeń.</summary>
    Key,
}

/// <summary>
/// Zapisane połączenie z serwerem (SFTP, później FTP/FTPS). W konfiguracji są tylko dane jawne:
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

    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? $"{User}@{Host}" : Name;

    /// <summary>Nazwa wpisu w magazynie poświadczeń (hasło albo hasło do klucza).</summary>
    public string CredentialTarget =>
        $"Explorer3000/{Protocol.ToString().ToLowerInvariant()}/{User}@{Host}:{Port}".ToLowerInvariant();

    /// <summary>Adres korzenia połączenia, np. sftp://user@host:22/</summary>
    public string RootUri => Services.RemotePath.Format(this, "/");

    public RemoteConnection Clone() => (RemoteConnection)MemberwiseClone();
}
