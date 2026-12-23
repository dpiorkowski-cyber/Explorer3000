using System.Collections.Concurrent;
using System.Diagnostics;

namespace Explorer3000.Services;

/// <summary>
/// Ustawienia hosta z <c>~/.ssh/config</c> (i <c>/etc/ssh/ssh_config</c>) według samego ssh: wynik <c>ssh -G</c>,
/// więc działają Include, Match, wzorce i kolejność jak w terminalu. Połączenia plików SFTP biorą stąd prawdziwy
/// adres aliasu, klucze, agenta i pliki known_hosts - tak jak Dolphin albo terminal.
/// </summary>
public sealed class SshConfigInfo
{
    /// <summary>Zapytanie (alias albo adres), dla którego ssh to wyliczył.</summary>
    public string Query { get; init; } = "";
    public string HostName { get; init; } = "";
    public int Port { get; init; } = 22;
    public string User { get; init; } = "";

    /// <summary>Pliki kluczy po rozwinięciu „~” (bez względu na to, czy istnieją).</summary>
    public List<string> IdentityFiles { get; init; } = new();

    /// <summary>Klucze wpisane w konfiguracji (IdentityFile); false = lista domyślna ssh (id_rsa, id_ed25519…).</summary>
    public bool ExplicitIdentities { get; init; }
    public bool IdentitiesOnly { get; init; }

    /// <summary>IdentityAgent: null = SSH_AUTH_SOCK, „none” = bez agenta.</summary>
    public string? IdentityAgent { get; init; }
    public string? HostKeyAlias { get; init; }
    public List<string> UserKnownHostsFiles { get; init; } = new();
    public List<string> GlobalKnownHostsFiles { get; init; } = new();
    public bool HashKnownHosts { get; init; }
    public string? ProxyJump { get; init; }
    public string? ProxyCommand { get; init; }

    /// <summary>Czy konfiguracja coś zmienia dla tego adresu (alias z innym HostName, inny port albo własny klucz).</summary>
    public bool IsConfigured => !string.Equals(HostName, Query, StringComparison.OrdinalIgnoreCase) || Port != 22 || ExplicitIdentities
                                || HostKeyAlias != null || ProxyJump != null || ProxyCommand != null;

    /// <summary>Pierwszy istniejący plik klucza wpisany w konfiguracji (do pola „Plik klucza”); null = brak.</summary>
    public string? ExplicitKey => ExplicitIdentities ? IdentityFiles.FirstOrDefault(File.Exists) : null;

    /// <summary>Połączenie przez inny serwer (ProxyJump / ProxyCommand) - SSH.NET tego nie umie.</summary>
    public string? Proxy => ProxyJump != null ? "ProxyJump " + ProxyJump : ProxyCommand != null ? "ProxyCommand " + ProxyCommand : null;

    /// <summary>Krótki opis do okna: „moja-vm → 10.0.0.5:22, użytkownik jan, klucz id_ed25519”.</summary>
    public string Describe()
    {
        var parts = new List<string> { $"{Query} → {HostName}:{Port}" };
        if (User.Length > 0) parts.Add(L.T($"użytkownik {User}"));
        if (ExplicitKey is { } k) parts.Add(L.T($"klucz {Path.GetFileName(k)}"));
        if (IdentitiesOnly) parts.Add("IdentitiesOnly");
        if (Proxy != null) parts.Add(Proxy);
        return string.Join(", ", parts);
    }
}

public static class SshConfig
{
    static readonly ConcurrentDictionary<string, (DateTime At, SshConfigInfo? Info)> Cache = new();

    /// <summary>
    /// Plik konfiguracji zamiast ~/.ssh/config (jak <c>ssh -F</c>): testy albo zmienna <c>EXPLORER3000_SSH_CONFIG</c>
    /// (testy okien w izolowanym pulpicie - ssh czyta ~/.ssh z passwd, nie z HOME). Null = zwykła konfiguracja.
    /// </summary>
    public static string? ConfigFile { get; set; } = Environment.GetEnvironmentVariable("EXPLORER3000_SSH_CONFIG") is { Length: > 0 } f ? f : null;

    /// <summary>ssh z systemu (Windows: Klient OpenSSH w System32, dalej PATH) albo null.</summary>
    public static string? FindSsh()
    {
        if (OperatingSystem.IsAndroid()) return null;
        if (OperatingSystem.IsWindows())
        {
            var sys = Path.Combine(Environment.SystemDirectory, "OpenSSH", "ssh.exe");
            if (File.Exists(sys)) return sys;
        }
        var exe = OperatingSystem.IsWindows() ? "ssh.exe" : "ssh";
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var p = Path.Combine(dir.Trim('"'), exe);
                if (File.Exists(p)) return p;
            }
            catch
            {
            }
        }
        return !OperatingSystem.IsWindows() && File.Exists("/usr/bin/ssh") ? "/usr/bin/ssh" : null;
    }

    /// <summary>
    /// Ustawienia dla adresu (aliasu) według <c>ssh -G</c>; <paramref name="port"/> i <paramref name="user"/> jak
    /// <c>-p</c> i <c>-l</c> (wpisane w programie wygrywają z konfiguracją, jak w terminalu). Null = brak ssh albo
    /// błąd (np. składni w config). Wynik pamiętany 30 s: okno pyta przy każdym wpisanym znaku.
    /// </summary>
    public static SshConfigInfo? Resolve(string host, int? port = null, string? user = null)
    {
        host = host.Trim();
        if (!CanAsk(host)) return null;
        if (user != null && (user.Length == 0 || user[0] == '-' || user.Any(ch => char.IsControl(ch) || "'`\";&<>|(){}".Contains(ch)))) user = null;
        var key = $"{ConfigFile}|{host}|{port}|{user}";
        if (Cache.TryGetValue(key, out var hit) && DateTime.UtcNow - hit.At < TimeSpan.FromSeconds(30)) return hit.Info;
        var info = Run(host, port, user);
        Cache[key] = (DateTime.UtcNow, info);
        return info;
    }

    /// <summary>
    /// Czy adres wolno podać ssh: nie jako opcja („-oProxyCommand=…”), bez spacji, znaków sterujących i znaków powłoki.
    /// Nowe ssh samo je odrzuca, starsze (np. w Windows) wstawiłoby adres z importu do polecenia „Match exec … %h”.
    /// </summary>
    internal static bool CanAsk(string host) =>
        host.Length > 0 && host[0] != '-' && !host.Any(ch => char.IsWhiteSpace(ch) || char.IsControl(ch) || "'`\"$\\;&<>|(){}".Contains(ch));

    /// <summary>Zapomnij wyniki (np. po zmianie pliku konfiguracji w teście).</summary>
    public static void ClearCache() => Cache.Clear();

    static SshConfigInfo? Run(string host, int? port, string? user)
    {
        var ssh = FindSsh();
        if (ssh == null) return null;
        try
        {
            var psi = new ProcessStartInfo(ssh)
            {
                RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
                UseShellExecute = false, CreateNoWindow = true,
            };
            if (ConfigFile != null)
            {
                psi.ArgumentList.Add("-F");
                psi.ArgumentList.Add(ConfigFile);
            }
            psi.ArgumentList.Add("-G");
            if (port is int p and > 0)
            {
                psi.ArgumentList.Add("-p");
                psi.ArgumentList.Add(p.ToString());
            }
            if (user != null)
            {
                psi.ArgumentList.Add("-l");
                psi.ArgumentList.Add(user);
            }
            psi.ArgumentList.Add("--");
            psi.ArgumentList.Add(host);
            using var proc = Process.Start(psi);
            if (proc == null) return null;
            proc.StandardInput.Close();
            var outTask = proc.StandardOutput.ReadToEndAsync();
            _ = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(5000))
            {
                try { proc.Kill(true); } catch { }
                return null;
            }
            return proc.ExitCode == 0 ? Parse(outTask.GetAwaiter().GetResult(), host) : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Wynik <c>ssh -G</c> („klucz wartość” w wierszu, klucze małymi literami).</summary>
    public static SshConfigInfo Parse(string output, string query)
    {
        var single = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var identities = new List<string>();
        var userKnown = new List<string>();
        var globalKnown = new List<string>();
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            int sp = line.IndexOf(' ');
            if (sp <= 0) continue;
            var k = line[..sp].ToLowerInvariant();
            var v = line[(sp + 1)..].Trim();
            switch (k)
            {
                case "identityfile":
                    identities.Add(v);
                    break;
                case "userknownhostsfile":
                    userKnown.AddRange(SplitFiles(v));
                    break;
                case "globalknownhostsfile":
                    globalKnown.AddRange(SplitFiles(v));
                    break;
                default:
                    single.TryAdd(k, v);
                    break;
            }
        }
        string? Get(string k) => single.TryGetValue(k, out var v) && v.Length > 0 ? v : null;
        string? NotNone(string k) => Get(k) is { } v && !v.Equals("none", StringComparison.OrdinalIgnoreCase) ? v : null;
        bool Yes(string k) => Get(k) is { } v && (v.Equals("yes", StringComparison.OrdinalIgnoreCase) || v.Equals("true", StringComparison.OrdinalIgnoreCase));
        int port = int.TryParse(Get("port"), out var number) && number is > 0 and < 65536 ? number : 22;
        var hostName = Get("hostname") ?? query;
        // IdentityFile ssh -G wypisuje nierozwinięte („%d/.ssh/id_%h”, „${ZMIENNA}/klucz”) - rozwijamy jak ssh przy łączeniu.
        identities = identities.Select(f => Expand(ExpandTokens(f, query, hostName, port, Get("user") ?? ""))).ToList();
        // Bez IdentityFile ssh wypisuje całą listę domyślną (id_rsa, id_ecdsa, id_ed25519…); wpisane w konfiguracji ją zastępują.
        var home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh");
        bool defaults = identities.Any(f => SamePath(f, Path.Combine(home, "id_rsa"))) && identities.Any(f => SamePath(f, Path.Combine(home, "id_ed25519")));
        return new SshConfigInfo
        {
            Query = query,
            HostName = hostName,
            Port = port,
            User = Get("user") ?? "",
            IdentityFiles = identities,
            ExplicitIdentities = identities.Count > 0 && !defaults,
            IdentitiesOnly = Yes("identitiesonly"),
            IdentityAgent = Get("identityagent"),
            HostKeyAlias = NotNone("hostkeyalias"),
            UserKnownHostsFiles = userKnown,
            GlobalKnownHostsFiles = globalKnown,
            HashKnownHosts = Yes("hashknownhosts"),
            ProxyJump = NotNone("proxyjump"),
            ProxyCommand = NotNone("proxycommand"),
        };
    }

    /// <summary>Znaczniki „%…” i zmienne „${…}” z ssh_config(5); nieznane i nieustawione zostają bez zmian.</summary>
    static string ExpandTokens(string value, string query, string hostName, int port, string user) =>
        System.Text.RegularExpressions.Regex.Replace(value, @"\$\{([^}]*)\}|%(.)", m =>
        {
            if (m.Groups[1].Success) return Environment.GetEnvironmentVariable(m.Groups[1].Value) is { Length: > 0 } e ? e : m.Value;
            return m.Groups[2].Value switch
            {
                "%" => "%",
                "d" => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "h" => hostName,
                "n" => query,
                "p" => port.ToString(),
                "r" => user,
                "u" => Environment.UserName,
                "l" => Environment.MachineName,
                "L" => Environment.MachineName.Split('.')[0],
                _ => m.Value,
            };
        });

    /// <summary>
    /// Lista plików z <c>ssh -G</c>. Ścieżek ze spacją ssh nie cytuje: kawałek, który nie zaczyna się jak ścieżka,
    /// należy do poprzedniej (o ile ta sama nie jest istniejącym plikiem).
    /// </summary>
    static IEnumerable<string> SplitFiles(string v)
    {
        static bool Starts(string p) => p.StartsWith('/') || p.StartsWith('~') || p.StartsWith('\\') || p.StartsWith('%') || p.StartsWith("${", StringComparison.Ordinal)
                                        || p.StartsWith("__PROGRAMDATA__", StringComparison.Ordinal) || p.Length > 1 && char.IsAsciiLetter(p[0]) && p[1] == ':';
        var files = new List<string>();
        int spaces = 0;
        foreach (var part in v.Split(' '))
        {
            if (part.Length == 0) { spaces++; continue; }
            if (files.Count > 0 && Starts(files[^1]) && !Starts(part) && !File.Exists(Expand(files[^1])))
                files[^1] += new string(' ', spaces + 1) + part;
            else files.Add(part);
            spaces = 0;
        }
        return files.Where(f => !f.Equals("none", StringComparison.OrdinalIgnoreCase)).Select(Expand);
    }

    /// <summary>„~/…” → katalog domowy (ssh -G nie rozwija go w IdentityFile).</summary>
    public static string Expand(string path)
    {
        path = path.Trim().Trim('"');
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (path == "~") return home;
        if (path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith("~\\", StringComparison.Ordinal)) return Path.Combine(home, path[2..]);
        return path;
    }

    static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>Domyślne pliki known_hosts, gdy ssh nie ma (Android, Windows bez klienta OpenSSH).</summary>
    public static List<string> DefaultUserKnownHosts()
    {
        var ssh = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh");
        return new List<string> { Path.Combine(ssh, "known_hosts"), Path.Combine(ssh, "known_hosts2") };
    }
}
