using Explorer3000.Models;
using Renci.SshNet;

namespace Explorer3000.Services;

/// <summary>Jak zweryfikować klucz serwera przy sshfs (D27).</summary>
public enum SshfsTrust
{
    /// <summary>Profil z <c>~/.ssh/config</c>: systemowy <c>known_hosts</c> i konfiguracja ssh (nazwa profilu jako adres).</summary>
    SshConfig,
    /// <summary>Host z bazy programu: zapamiętany w programie klucz serwera wpisany do prywatnego <c>known_hosts</c>.</summary>
    Pinned,
}

/// <summary>
/// „Podłącz jako dysk (sshfs)” dla hostów SFTP (brief „SFTP przez system”, D27). Czysta logika: sprawdzenie pól,
/// wiersz <c>known_hosts</c>, argumenty <c>sshfs</c>. Zawsze <c>StrictHostKeyChecking=yes</c> - nieznany albo
/// zmieniony klucz kończy się odmową, nigdy cichym przyjęciem. Hasło tylko przez standardowe wejście
/// (<c>password_stdin</c>), nigdy w argumentach ani w plikach.
/// </summary>
public static class SshfsMount
{
    /// <summary>Folder z punktami montowania: <c>~/Serwery/&lt;nazwa&gt;</c> (stała nazwa, niezależna od języka).</summary>
    public static string MountRoot(string home) => Path.Combine(home, "Serwery"); // i18n: bez tłumaczenia (nazwa folderu)

    public static string MountPoint(string home, RemoteConnection c)
    {
        var name = new string(c.DisplayName.Select(ch => ch is '/' or '\0' || char.IsControl(ch) ? '_' : ch).ToArray()).Trim();
        if (name.Length == 0 || name is "." or "..") name = "serwer";
        return Path.Combine(MountRoot(home), name);
    }

    /// <summary>Pole, które ssh / sshfs mógłby wziąć za opcję albo rozbić na dwa argumenty. Null = w porządku.</summary>
    public static string? Validate(RemoteConnection c, string remotePath)
    {
        static bool Bad(string? s) => s != null && (s.StartsWith('-') || s.Any(ch => char.IsControl(ch) || ch == ' '));
        if (string.IsNullOrWhiteSpace(c.Host) || Bad(c.Host) || c.Host.Contains('@') || c.Host.Contains(':') && !c.Host.Contains('['))
            return L.T("Adres serwera dla sshfs nie może zaczynać się od „-” ani zawierać spacji, „@” ani znaków nowej linii.");
        if (Bad(c.User) || (c.User ?? "").Contains('@') || (c.User ?? "").Contains(':'))
            return L.T("Nazwa użytkownika dla sshfs nie może zaczynać się od „-” ani zawierać spacji, „@”, „:” ani znaków nowej linii.");
        if (c.Port is < 1 or > 65535) return L.T("Niepoprawny port.");
        if (remotePath.Any(char.IsControl)) return L.T("Ścieżka na serwerze nie może zawierać znaków nowej linii.");
        if (c.Auth == RemoteAuth.Key && (string.IsNullOrEmpty(c.KeyPath) || c.KeyPath.Any(char.IsControl) || c.KeyPath.Contains(',')))
            return L.T("Ścieżka klucza dla sshfs nie może być pusta ani zawierać przecinka i znaków nowej linii.");
        return null;
    }

    /// <summary>Nazwa hosta w <c>known_hosts</c>: <c>host</c> dla portu 22, inaczej <c>[host]:port</c>.</summary>
    public static string KnownHostsName(string host, int port) => port == 22 ? host : $"[{host}]:{port}";

    /// <summary>
    /// Prywatny <c>known_hosts</c> z jednym wierszem dla hosta (stare wiersze tego hosta zastąpione, inne zostają).
    /// </summary>
    public static string UpdateKnownHosts(string? existing, string host, int port, string algorithm, byte[] keyBlob)
    {
        var name = KnownHostsName(host, port);
        var lines = (existing ?? "").Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0)
            .Where(l => l.Split(' ', 2)[0] != name).ToList();
        lines.Add($"{name} {KeyType(keyBlob) ?? algorithm} {Convert.ToBase64String(keyBlob)}");
        return string.Join("\n", lines) + "\n";
    }

    /// <summary>
    /// Typ klucza z samego klucza (pierwsze pole: długość i nazwa, np. „ssh-rsa”) - SSH.NET podaje algorytm podpisu
    /// („rsa-sha2-512”), a known_hosts potrzebuje typu klucza.
    /// </summary>
    public static string? KeyType(byte[] blob)
    {
        if (blob.Length < 4) return null;
        int len = (blob[0] << 24) | (blob[1] << 16) | (blob[2] << 8) | blob[3];
        if (len <= 0 || len > 64 || 4 + len > blob.Length) return null;
        var type = System.Text.Encoding.ASCII.GetString(blob, 4, len);
        return type.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '@' or '.') ? type : null;
    }

    /// <summary>Odcisk w formacie ssh (<c>SHA256:…</c> bez „=”) z surowego klucza serwera.</summary>
    public static string Fingerprint(byte[] keyBlob) =>
        "SHA256:" + Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(keyBlob)).TrimEnd('=');

    /// <summary>
    /// Argumenty <c>sshfs</c> (bez programu): źródło, punkt montowania, opcje. <paramref name="knownHosts"/> tylko dla
    /// <see cref="SshfsTrust.Pinned"/>. Odłączenie sieci: <c>reconnect</c> i <c>ServerAlive*</c>; przy zamknięciu
    /// programu dysk zostaje (sshfs działa w tle, niezależnie od Explorer3000).
    /// </summary>
    public static List<string> Arguments(RemoteConnection c, string remotePath, string mountPoint, SshfsTrust trust, string? sshConfigAlias, string? knownHosts)
    {
        var host = trust == SshfsTrust.SshConfig && sshConfigAlias != null ? sshConfigAlias : c.Host;
        var user = trust == SshfsTrust.SshConfig || string.IsNullOrEmpty(c.User) ? "" : c.User + "@";
        var args = new List<string> { $"{user}{host}:{remotePath}", mountPoint };
        var o = new List<string>
        {
            "reconnect", "ServerAliveInterval=15", "ServerAliveCountMax=3", "idmap=user",
            "StrictHostKeyChecking=yes", "UpdateHostKeys=no",
        };
        if (trust == SshfsTrust.Pinned)
        {
            o.Add($"UserKnownHostsFile={knownHosts}");
            o.Add("GlobalKnownHostsFile=/dev/null");
            if (c.Port != 22) o.Add($"port={c.Port}");
        }
        if (c.Auth == RemoteAuth.Key && trust == SshfsTrust.Pinned)
        {
            o.Add($"IdentityFile={c.KeyPath}");
            o.Add("IdentitiesOnly=yes");
        }
        if (c.Auth == RemoteAuth.Password) o.Add("password_stdin");
        else o.Add("BatchMode=yes"); // klucz: bez pytań (hasło klucza - ssh-agent)
        args.Add("-o");
        args.Add(string.Join(",", o));
        return args;
    }

    /// <summary>Profil z ~/.ssh/config o nazwie hosta albo nazwie połączenia (dokładna, bez wzorców *, ?).</summary>
    public static string? SshConfigAlias(RemoteConnection c, IEnumerable<string> aliases)
    {
        var set = aliases.Where(a => !a.Contains('*') && !a.Contains('?') && !a.StartsWith('!')).ToHashSet(StringComparer.Ordinal);
        if (set.Contains(c.Name)) return c.Name;
        return set.Contains(c.Host) ? c.Host : null;
    }

    /// <summary>
    /// Klucz serwera (algorytm i surowy klucz) przez SSH.NET bez logowania - do prywatnego <c>known_hosts</c>. Zgodność
    /// z zapamiętanym odciskiem sprawdza wołający (<see cref="Fingerprint"/>).
    /// </summary>
    public static (string Algorithm, byte[] Key)? FetchHostKey(RemoteConnection c)
    {
        (string, byte[])? key = null;
        var info = new ConnectionInfo(c.Host, c.Port, string.IsNullOrEmpty(c.User) ? "user" : c.User,
            new NoneAuthenticationMethod(string.IsNullOrEmpty(c.User) ? "user" : c.User)) { Timeout = TimeSpan.FromSeconds(20) };
        using var client = new SftpClient(info);
        client.HostKeyReceived += (_, e) =>
        {
            key = (e.HostKeyName, e.HostKey);
            e.CanTrust = false;
        };
        try { client.Connect(); } catch when (key != null) { }
        return key;
    }
}
