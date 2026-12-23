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

/// <summary>Przyczyna nieudanego podłączenia sshfs (<see cref="SshfsMount.Diagnose"/>).</summary>
public enum SshfsFailure { Other, HostKey, Auth, Network, NoPath }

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

    /// <summary>Źródło montowania („użytkownik@serwer:folder” albo „profil:folder”) - tak pokazuje je tabela montowań.</summary>
    public static string Source(RemoteConnection c, string remotePath, SshfsTrust trust, string? sshConfigAlias)
    {
        var host = trust == SshfsTrust.SshConfig && sshConfigAlias != null ? sshConfigAlias : c.Host;
        var user = trust == SshfsTrust.SshConfig || string.IsNullOrEmpty(c.User) ? "" : c.User + "@";
        return $"{user}{host}:{remotePath}";
    }

    /// <summary>
    /// Punkt montowania dla tego źródła. Gdy pod nazwą hosta wisi dysk innego serwera albo konta (dwa hosty o tej
    /// samej nazwie), następny z numerem - inaczej „Podłącz” otwierało cudzy serwer, a przy zerwanym go odłączało.
    /// </summary>
    public static string MountPointFor(string home, RemoteConnection c, string source, IReadOnlyList<MountLine> mounts)
    {
        var first = MountPoint(home, c);
        var path = first;
        for (int i = 2; mounts.LastOrDefault(m => m.Root == path) is { } taken && taken.Source != source; i++) path = $"{first} ({i})";
        return path;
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
        if ((c.Auth == RemoteAuth.Key && string.IsNullOrEmpty(c.KeyPath)) || (!string.IsNullOrEmpty(c.KeyPath) && c.KeyPath.Any(char.IsControl)))
            return L.T("Ścieżka klucza dla sshfs nie może być pusta ani zawierać znaków nowej linii.");
        return null;
    }

    /// <summary>
    /// Ścieżka jako wartość opcji: dla ssh w cudzysłowie (spacja dzieliłaby ją na dwie) i z „%%” (znaczniki), dla
    /// sshfs przecinek i „\” poprzedzone „\” (przecinek rozdziela opcje).
    /// </summary>
    static string PathValue(string? path)
    {
        var v = (path ?? "").Replace("%", "%%");
        if (v.Any(ch => ch is ' ' or '"' or '\'' or '\\' or '#')) v = "\"" + v.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        return v.Replace("\\", "\\\\").Replace(",", "\\,");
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
    /// <param name="keyboardInteractive">Hasło przez keyboard-interactive zamiast „password” - tylko gdy serwer nie
    /// oferuje „password” (<see cref="NeedsKeyboardInteractive"/>).</param>
    public static List<string> Arguments(RemoteConnection c, string remotePath, string mountPoint, SshfsTrust trust, string? sshConfigAlias, string? knownHosts, string? sshLog = null, bool keyboardInteractive = false)
    {
        var args = new List<string> { Source(c, remotePath, trust, sshConfigAlias), mountPoint };
        var o = new List<string>
        {
            "reconnect", "ServerAliveInterval=15", "ServerAliveCountMax=3", "idmap=user",
            "StrictHostKeyChecking=yes", "UpdateHostKeys=no",
        };
        if (trust == SshfsTrust.Pinned)
        {
            o.Add($"UserKnownHostsFile={PathValue(knownHosts)}");
            o.Add("GlobalKnownHostsFile=/dev/null");
            if (c.Port != 22) o.Add($"port={c.Port}");
        }
        if (c.Auth == RemoteAuth.Key && trust == SshfsTrust.Pinned)
        {
            o.Add($"IdentityFile={PathValue(c.KeyPath)}");
            o.Add("IdentitiesOnly=yes");
        }
        // Automatycznie z własnym kluczem: ten klucz najpierw, a agent i ~/.ssh jak zwykle w ssh.
        else if (c.Auth == RemoteAuth.Auto && !string.IsNullOrEmpty(c.KeyPath) && trust == SshfsTrust.Pinned) o.Add($"IdentityFile={PathValue(c.KeyPath)}");
        // Jedna próba hasła: ssh domyślnie pyta do 3 razy i próbuje dwóch metod (keyboard-interactive, potem password),
        // a każda zła próba liczy się w pam_faillock serwera (Arch / CachyOS: 3 błędy = konto zablokowane na 10 minut).
        // Jedna metoda naraz - listy metod z przecinkiem nie da się przekazać w opcjach sshfs.
        if (c.Auth == RemoteAuth.Password)
        {
            o.Add("password_stdin");
            o.Add("NumberOfPasswordPrompts=1");
            o.Add(keyboardInteractive ? "PreferredAuthentications=keyboard-interactive" : "PreferredAuthentications=password");
        }
        else o.Add("BatchMode=yes"); // klucz: bez pytań (hasło klucza - ssh-agent)
        // sshfs w tle gubi komunikaty ssh (zostaje samo „read: Connection reset by peer”) - ssh zapisuje je do pliku.
        if (UsableLogPath(sshLog)) o.Add($"ssh_command=ssh -E {sshLog}");
        args.Add("-o");
        args.Add(string.Join(",", o));
        return args;
    }

    /// <summary>Plik dziennika ssh nadaje się do <c>ssh_command</c> (sshfs dzieli go po spacjach, a opcje po przecinkach).</summary>
    public static bool UsableLogPath(string? path) =>
        !string.IsNullOrEmpty(path) && path.StartsWith('/') && !path.Any(ch => ch is ' ' or ',' or '\\' or '\'' or '"' || char.IsControl(ch));

    /// <summary>
    /// Serwer odrzucił logowanie hasłem, bo nie oferuje metody „password”, tylko „keyboard-interactive” (lista metod
    /// w odmowie ssh: <c>Permission denied (publickey,keyboard-interactive).</c>) - wtedy jedna ponowna próba tą metodą.
    /// </summary>
    public static bool NeedsKeyboardInteractive(string? log)
    {
        var m = System.Text.RegularExpressions.Regex.Match(log ?? "", @"Permission denied \(([^)]*)\)");
        if (!m.Success) return false;
        var methods = m.Groups[1].Value.Split(',', StringSplitOptions.TrimEntries);
        return methods.Contains("keyboard-interactive") && !methods.Contains("password");
    }

    /// <summary>Przyczyna nieudanego <c>sshfs</c> rozpoznana w dzienniku ssh (<c>ssh -E</c>) albo w jego wyjściu błędów.</summary>
    public static SshfsFailure Diagnose(string? text)
    {
        text ??= "";
        if (text.Contains("Host key verification failed", StringComparison.OrdinalIgnoreCase)
            || text.Contains("REMOTE HOST IDENTIFICATION HAS CHANGED", StringComparison.OrdinalIgnoreCase))
            return SshfsFailure.HostKey;
        if (text.Contains("Permission denied", StringComparison.OrdinalIgnoreCase)) return SshfsFailure.Auth;
        if (text.Contains("Could not resolve hostname", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Connection refused", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Connection timed out", StringComparison.OrdinalIgnoreCase)
            || text.Contains("No route to host", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Network is unreachable", StringComparison.OrdinalIgnoreCase))
            return SshfsFailure.Network;
        if (text.Contains("No such file or directory", StringComparison.OrdinalIgnoreCase)) return SshfsFailure.NoPath;
        return SshfsFailure.Other;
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
