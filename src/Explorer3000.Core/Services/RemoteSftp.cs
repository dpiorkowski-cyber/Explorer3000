using System.Collections.Concurrent;
using Explorer3000.Models;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Sftp;

namespace Explorer3000.Services;

/// <summary>
/// SFTP (SSH.NET): jedna sesja na połączenie (wielokrotnie używana, SSH.NET sam przeplata operacje),
/// weryfikacja klucza hosta (known_hosts i klucz zapamiętany w programie) przed logowaniem, logowanie jak ssh:
/// ~/.ssh/config, agent SSH, pliki kluczy, hasło (z magazynu poświadczeń albo z pytania do użytkownika).
/// </summary>
internal sealed class SftpProvider : IRemoteProvider
{
    public static readonly SftpProvider Instance = new();

    readonly ConcurrentDictionary<string, SftpClient> _clients = new();
    readonly ConcurrentDictionary<string, SemaphoreSlim> _connectLocks = new();

    /// <summary>Gotowy klient SFTP dla połączenia (łączy przy pierwszym użyciu i po zerwaniu).</summary>
    public async Task<SftpClient> ClientAsync(RemoteConnection c, CancellationToken ct = default)
    {
        if (_clients.TryGetValue(c.Id, out var existing) && existing.IsConnected) return existing;
        var gate = _connectLocks.GetOrAdd(c.Id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_clients.TryGetValue(c.Id, out existing))
            {
                if (existing.IsConnected) return existing;
                _clients.TryRemove(c.Id, out _);
                try { existing.Dispose(); } catch { }
            }
            var client = await Task.Run(() => Connect(c, ct), ct).ConfigureAwait(false);
            _clients[c.Id] = client;
            return client;
        }
        finally
        {
            gate.Release();
        }
    }

    public Task ConnectAsync(RemoteConnection c, CancellationToken ct) => ClientAsync(c, ct);

    public void Disconnect(RemoteConnection c)
    {
        if (_clients.TryRemove(c.Id, out var client))
        {
            try { client.Disconnect(); } catch { }
            client.Dispose();
        }
    }

    public bool IsConnected(RemoteConnection c) => _clients.TryGetValue(c.Id, out var cl) && cl.IsConnected;

    /// <summary>
    /// Dokąd naprawdę łączymy: alias z ~/.ssh/config rozwinięty przez <c>ssh -G</c> (adres, klucze, agent, pliki
    /// known_hosts, HostKeyAlias), a bez ssh (Android, Windows bez klienta OpenSSH) - adres połączenia i domyślne pliki.
    /// </summary>
    internal sealed record SshTarget(string Host, int Port, string User, SshConfigInfo? Config, List<string> UserKnownHosts, List<string> AllKnownHosts, string KnownName)
    {
        public static SshTarget For(RemoteConnection c)
        {
            // Port 22 (domyślny) nie nadpisuje portu z konfiguracji - jak ssh bez -p; inny port wpisany w programie wygrywa.
            var cfg = SshConfig.Resolve(c.Host, c.Port == 22 ? null : c.Port, c.User.Length > 0 ? c.User : null);
            if (cfg?.Proxy is { } proxy)
                throw new InvalidOperationException(L.T($"~/.ssh/config każe łączyć się z {c.Host} przez inny serwer ({proxy}). Połączenia plików programu tego nie obsługują - użyj terminala SSH albo zamontuj folder przez sshfs (menu hosta)."));
            var host = cfg?.HostName is { Length: > 0 } hn ? hn : c.Host;
            var user = c.User.Length > 0 ? c.User : cfg?.User is { Length: > 0 } cu ? cu : Environment.UserName;
            var userFiles = cfg?.UserKnownHostsFiles is { Count: > 0 } uf ? uf : SshConfig.DefaultUserKnownHosts();
            var global = cfg?.GlobalKnownHostsFiles is { Count: > 0 } gf ? gf
                : OperatingSystem.IsWindows() || OperatingSystem.IsAndroid() ? new List<string>() : new List<string> { "/etc/ssh/ssh_known_hosts", "/etc/ssh/ssh_known_hosts2" };
            int port = c.Port == 22 && cfg?.Port is int cp ? cp : c.Port;
            return new SshTarget(host, port, user, cfg, userFiles, userFiles.Concat(global).ToList(), KnownHosts.EntryName(host, port, cfg?.HostKeyAlias));
        }

        /// <summary>Połączenie z prawdziwym adresem (sondy portu i komunikaty o sieci).</summary>
        public RemoteConnection Network(RemoteConnection c)
        {
            if (string.Equals(Host, c.Host, StringComparison.OrdinalIgnoreCase) && Port == c.Port) return c;
            var n = c.Clone();
            n.Host = Host;
            n.Port = Port;
            return n;
        }
    }

    /// <summary>
    /// Ocena klucza serwera: najpierw known_hosts (ten sam, którego używa ssh i Dolphin), potem klucz zapamiętany
    /// w programie. Nigdy nie przyjmuje nieznanego ani zmienionego klucza bez pytania.
    /// </summary>
    internal static (HostKeyVerdict Verdict, List<string> Previous) Evaluate(RemoteConnection c, SshTarget t, byte[] blob, string sha256)
    {
        var r = KnownHosts.Check(t.AllKnownHosts, t.KnownName, blob);
        if (r.Verdict != HostKeyVerdict.Unknown) return (r.Verdict, r.Known);
        if (c.HostKeySha256 == null) return (HostKeyVerdict.Unknown, r.Known);
        return string.Equals(c.HostKeySha256, sha256, StringComparison.Ordinal)
            ? (HostKeyVerdict.Trusted, r.Known)
            : (HostKeyVerdict.Changed, new List<string> { c.HostKeySha256 });
    }

    /// <summary>Pytanie o nieznany albo zmieniony klucz; po zgodzie zapis w programie i w known_hosts użytkownika.</summary>
    static void AskHostKey(RemoteConnection c, SshTarget t, string algorithm, byte[] blob, string sha256, HostKeyVerdict verdict, List<string> previous)
    {
        if (verdict == HostKeyVerdict.Revoked)
            throw new InvalidOperationException(L.T($"Klucz serwera {t.Host} ({sha256}) jest w known_hosts oznaczony jako unieważniony (@revoked). Połączenie zablokowane."));
        bool changed = verdict == HostKeyVerdict.Changed;
        var file = t.UserKnownHosts.FirstOrDefault();
        var q = new HostKeyQuestion(c, algorithm, sha256, changed ? previous : null, file, t.Host, t.Port);
        if (Remote.ConfirmHostKey?.Invoke(q) != true)
        {
            if (changed) throw new HostKeyChangedException(c, previous.FirstOrDefault() ?? "-", sha256);
            throw new RemoteCancelledException();
        }
        Pin(c, algorithm, sha256);
        if (file != null)
        {
            // Klucz w programie już jest; nieudany zapis known_hosts (np. plik tylko do odczytu) nie psuje połączenia.
            try { KnownHosts.Add(file, t.KnownName, blob, t.Config?.HashKnownHosts == true, replace: changed); } catch { }
        }
    }

    static void Pin(RemoteConnection c, string algorithm, string sha256)
    {
        if (c.HostKeySha256 == sha256 && c.HostKeyAlgorithm == algorithm) return;
        c.HostKeyAlgorithm = algorithm;
        c.HostKeySha256 = sha256;
        Remote.ConnectionChanged?.Invoke(c);
    }

    /// <param name="ask">Pytanie o hasło; null = <see cref="Remote.AskSecret"/>.</param>
    internal static SftpClient Connect(RemoteConnection c, CancellationToken ct, Func<SecretQuestion, SecretAnswer?>? ask = null)
    {
        ask ??= Remote.AskSecret;
        var t = SshTarget.For(c);
        var net = t.Network(c);
        // Na porcie inny protokół (np. FTP)? Powiedz od razu, zanim program zapyta o klucz i hasło.
        RemoteProbe.EnsureProtocolAsync(net, ct).GetAwaiter().GetResult();
        // Logowanie, które najpierw pyta o hasło: klucz serwera sprawdzamy przed pytaniem (bez logowania).
        bool asksFirst = c.Auth == RemoteAuth.Password || (c.Auth == RemoteAuth.Key && Remote.KeyNeedsPassphrase(c.KeyPath) && !AgentHasKey(t, c.KeyPath));
        if (asksFirst && ProbeHostKey(net) is { } probed)
        {
            ct.ThrowIfCancellationRequested(); // przerwane w trakcie sondy: bez pytania o klucz
            var (verdict, previous) = Evaluate(c, t, probed.Blob, probed.Sha256);
            if (verdict == HostKeyVerdict.Trusted) Pin(c, probed.Algorithm, probed.Sha256);
            else AskHostKey(c, t, probed.Algorithm, probed.Blob, probed.Sha256, verdict, previous);
        }

        string? keyError = null;
        if (c.Auth is RemoteAuth.Auto or RemoteAuth.Agent or RemoteAuth.Key)
        {
            using var agent = c.Auth == RemoteAuth.Key && !Remote.KeyNeedsPassphrase(c.KeyPath) ? null : SshAgent.TryOpen(t.Config?.IdentityAgent);
            var keys = KeyPlan.Build(c, t, agent);
            string[]? allowed = null;
            if (keys.Sources.Count > 0)
            {
                PrivateKeyAuthenticationMethod? method = null;
                var client = TryConnect(c, t, net, () => Info(t, c, method = new PrivateKeyAuthenticationMethod(t.User, keys.Sources.ToArray())), ct, out var authError);
                if (client != null) return client;
                allowed = method?.AllowedAuthentications;
                keyError = KeyRejected(t, c, authError);
            }
            if (c.Auth == RemoteAuth.Agent)
                throw new InvalidOperationException(agent == null
                    ? SshAgent.NotRunning(OperatingSystem.IsWindows())
                    : keys.Sources.Count == 0 ? L.T("Agent SSH nie ma żadnego klucza (albo żadnego z IdentitiesOnly). Dodaj klucz: ssh-add ~/.ssh/id_ed25519")
                    : keyError!);
            // Klucze z hasłem, których nie ma w agencie: pytanie o hasło do klucza.
            foreach (var file in keys.Encrypted)
            {
                var client = ConnectWithEncryptedKey(c, t, net, file, ask, ct, ref keyError);
                if (client != null) return client;
            }
            if (c.Auth == RemoteAuth.Key)
                throw new InvalidOperationException(keyError ?? L.T($"Serwer odrzucił klucz {Path.GetFileName(c.KeyPath)}."));
            // Automatycznie: na końcu hasło - o ile serwer je przyjmuje (sshd z samymi kluczami odmówi od razu).
            if (allowed is { Length: > 0 } && !allowed.Any(a => a is "password" or "keyboard-interactive"))
                throw new InvalidOperationException((keyError ?? L.T("Nie znaleziono klucza SSH (agent, ~/.ssh).")) + "\n\n" +
                    L.T($"Serwer przyjmuje tylko: {string.Join(", ", allowed)}. Dodaj klucz do agenta (ssh-add) albo wskaż plik klucza w ustawieniach połączenia."));
        }
        return ConnectWithPassword(c, t, net, ask, ct, keyError);
    }

    /// <summary>Czy agent ma klucz z tego pliku (klucz z hasłem odblokowany w agencie - bez pytania o hasło).</summary>
    static bool AgentHasKey(SshTarget t, string? keyPath)
    {
        if (string.IsNullOrEmpty(keyPath) || KeyPlan.PublicBlob(keyPath) is not { } pub) return false;
        using var agent = SshAgent.TryOpen(t.Config?.IdentityAgent);
        try { return agent?.Identities().Any(i => i.Blob.AsSpan().SequenceEqual(pub)) == true; }
        catch { return false; }
    }

    /// <summary>Klucze do próby bez pytań (agent, pliki bez hasła) i pliki z hasłem do zapytania.</summary>
    internal sealed class KeyPlan
    {
        public List<IPrivateKeySource> Sources { get; } = new();
        public List<string> Encrypted { get; } = new();

        /// <summary>Opis kluczy do komunikatów (typ i odcisk albo nazwa pliku).</summary>
        public List<string> Names { get; } = new();

        public static byte[]? PublicBlob(string file)
        {
            try { return SshKeys.ReadPublicKey(file).Blob; }
            catch { return null; }
        }

        static readonly string[] DefaultKeys = { "id_ed25519", "id_ecdsa", "id_rsa" };

        public static KeyPlan Build(RemoteConnection c, SshTarget t, SshAgent? agent)
        {
            var plan = new KeyPlan();
            var files = new List<string>();
            if (c.Auth == RemoteAuth.Key)
            {
                if (string.IsNullOrEmpty(c.KeyPath) || !File.Exists(c.KeyPath))
                    throw new InvalidOperationException(L.T($"Nie ma pliku klucza prywatnego: {c.KeyPath}"));
                files.Add(c.KeyPath);
            }
            else
            {
                if (!string.IsNullOrEmpty(c.KeyPath)) files.Add(c.KeyPath);
                files.AddRange(t.Config?.IdentityFiles ?? DefaultKeys.Select(k => Path.Combine(SshKeys.Folder, k)));
            }
            files = files.Where(File.Exists).Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).ToList();
            var pubs = files.Select(f => (File: f, Blob: PublicBlob(f))).ToList();

            List<AgentIdentity> ids = new();
            if (agent != null)
            {
                try { ids = agent.Identities(); }
                catch { }
            }
            bool Same(byte[]? a, byte[] b) => a != null && a.AsSpan().SequenceEqual(b);
            // Agent: najpierw klucze odpowiadające plikom (kolejność plików), potem pozostałe - chyba że IdentitiesOnly
            // albo logowanie jednym plikiem (wtedy tylko ten klucz, choćby z agenta).
            bool onlyFiles = c.Auth == RemoteAuth.Key || t.Config?.IdentitiesOnly == true;
            var used = new List<byte[]>();
            foreach (var (_, blob) in pubs)
                if (ids.FirstOrDefault(i => Same(blob, i.Blob)) is { } id && !used.Any(u => Same(u, id.Blob)))
                {
                    plan.Add(agent!.KeySource(id), id.KeyType + " " + id.Fingerprint + (id.Comment.Length > 0 ? $" ({id.Comment})" : ""));
                    used.Add(id.Blob);
                }
            if (!onlyFiles)
                foreach (var id in ids.Where(i => !used.Any(u => Same(u, i.Blob))))
                {
                    plan.Add(agent!.KeySource(id), id.KeyType + " " + id.Fingerprint + (id.Comment.Length > 0 ? $" ({id.Comment})" : ""));
                    used.Add(id.Blob);
                }
            if (c.Auth == RemoteAuth.Agent) return plan; // agent: pliki tylko do wyboru kluczy z agenta
            foreach (var (file, blob) in pubs)
            {
                if (blob != null && used.Any(u => Same(u, blob))) continue; // już z agenta
                if (Remote.KeyNeedsPassphrase(file))
                {
                    plan.Encrypted.Add(file);
                    continue;
                }
                try
                {
                    plan.Add(SshAgent.FirstAlgorithm(new PrivateKeyFile(file)), Path.GetFileName(file));
                }
                catch
                {
                    // Format, którego SSH.NET nie czyta (np. PuTTY, klucz FIDO): pomijamy jak ssh nieczytelny plik.
                }
            }
            return plan;
        }

        void Add(IPrivateKeySource source, string name)
        {
            Sources.Add(source);
            Names.Add(name);
        }
    }

    static string KeyRejected(SshTarget t, RemoteConnection c, SshAuthenticationException? ex) =>
        L.T($"Serwer {t.Host}:{t.Port} odrzucił klucze SSH dla użytkownika {t.User}") + (ex != null ? $" ({ex.Message})" : "") + ".";

    static ConnectionInfo Info(SshTarget t, RemoteConnection c, params AuthenticationMethod[] methods) =>
        new(t.Host, t.Port, t.User, methods) { Timeout = TimeSpan.FromSeconds(20) };

    /// <summary>
    /// Jedno logowanie z weryfikacją klucza serwera. Nieznany albo zmieniony klucz: przerwij (SSH.NET czeka na odpowiedź
    /// tylko kilkanaście sekund), zapytaj bez pośpiechu i połącz od nowa. Null = serwer odrzucił logowanie.
    /// </summary>
    static SftpClient? TryConnect(RemoteConnection c, SshTarget t, RemoteConnection net, Func<ConnectionInfo> info, CancellationToken ct,
        out SshAuthenticationException? authError)
    {
        authError = null;
        for (int round = 0; round < 3; round++)
        {
            ct.ThrowIfCancellationRequested();
            var connection = info();
            var client = new SftpClient(connection);
            (string Algorithm, byte[] Blob, string Sha256, HostKeyVerdict Verdict, List<string> Previous)? pending = null;
            (string Algorithm, string Sha256)? trusted = null;
            client.HostKeyReceived += (_, e) =>
            {
                var fp = "SHA256:" + e.FingerPrintSHA256;
                var (verdict, previous) = Evaluate(c, t, e.HostKey, fp);
                if (verdict == HostKeyVerdict.Trusted) trusted = (e.HostKeyName, fp);
                else pending = (e.HostKeyName, e.HostKey, fp, verdict, previous);
                e.CanTrust = verdict == HostKeyVerdict.Trusted;
            };
            try
            {
                client.Connect();
                if (trusted is { } k) Pin(c, k.Algorithm, k.Sha256);
                client.OperationTimeout = TimeSpan.FromSeconds(60);
                var kex = client.ConnectionInfo.CurrentKeyExchangeAlgorithm;
                if (!string.IsNullOrEmpty(kex) && kex != c.KeyExchange)
                {
                    c.KeyExchange = kex;
                    Remote.ConnectionChanged?.Invoke(c);
                }
                return client;
            }
            catch (SshAuthenticationException ex)
            {
                client.Dispose();
                if (trusted is { } k) Pin(c, k.Algorithm, k.Sha256);
                authError = ex;
                LastServerVersion = connection.ServerVersion;
                return null;
            }
            catch (SshConnectionException) when (pending is { } p)
            {
                client.Dispose();
                ct.ThrowIfCancellationRequested();
                AskHostKey(c, t, p.Algorithm, p.Blob, p.Sha256, p.Verdict, p.Previous);
            }
            catch (Exception ex) when (ex is SshConnectionException or SshOperationTimeoutException or System.Net.Sockets.SocketException or IOException)
            {
                client.Dispose();
                ct.ThrowIfCancellationRequested();
                // Błąd sieci albo protokołu: sprawdź, co naprawdę jest na porcie (zamknięty, inna usługa…).
                if (RemoteProbe.ExplainAsync(net, ex, ct).GetAwaiter().GetResult() is { } better) throw better;
                throw;
            }
            catch
            {
                client.Dispose();
                throw;
            }
        }
        throw new InvalidOperationException(L.T("Serwer ciągle pokazuje inny klucz. Połączenie przerwane."));
    }

    [ThreadStatic] static string? LastServerVersion;

    /// <summary>Klucz z pliku zaszyfrowany hasłem: hasło z magazynu (logowanie kluczem) albo pytanie. Null = pomiń.</summary>
    static SftpClient? ConnectWithEncryptedKey(RemoteConnection c, SshTarget t, RemoteConnection net, string file,
        Func<SecretQuestion, SecretAnswer?>? ask, CancellationToken ct, ref string? keyError)
    {
        // Przy logowaniu jednym kluczem hasło może być w magazynie; automatycznie - nie zapisujemy (lepiej ssh-add).
        bool single = c.Auth == RemoteAuth.Key;
        var secrets = Remote.Secrets;
        bool fromStore = single;
        string? error = null;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            string? secret = fromStore ? secrets?.Get(c.CredentialTarget) : null;
            bool remember = false;
            if (secret == null)
            {
                fromStore = false;
                var answer = ask?.Invoke(new SecretQuestion(c, true, error, CanRemember: single, KeyFile: file));
                if (answer == null)
                {
                    if (single) throw new RemoteCancelledException();
                    return null; // automatycznie: następny klucz albo hasło konta
                }
                secret = answer.Secret;
                remember = answer.Remember;
            }
            PrivateKeyFile key;
            try
            {
                key = new PrivateKeyFile(file, secret);
            }
            catch (Exception ex) when (ex is SshException or ArgumentException or InvalidOperationException)
            {
                // Złe hasło do klucza (SSH.NET nie umie odszyfrować pliku): zapomnij zapamiętane i zapytaj.
                if (fromStore) secrets?.Delete(c.CredentialTarget);
                fromStore = false;
                error = L.T("Złe hasło do klucza prywatnego. Spróbuj jeszcze raz.");
                continue;
            }
            var client = TryConnect(c, t, net, () => Info(t, c, new PrivateKeyAuthenticationMethod(t.User, SshAgent.FirstAlgorithm(key))), ct, out var authError);
            if (client != null)
            {
                // Niezapisane hasło nie psuje udanego połączenia (np. brak magazynu kluczy) - zapyta następnym razem.
                if (remember)
                {
                    try { secrets?.Set(c.CredentialTarget, t.User, secret); } catch { }
                }
                return client;
            }
            var server = LastServerVersion is { Length: > 0 } v ? $"{t.Host}:{t.Port}, {v}" : $"{t.Host}:{t.Port}";
            keyError = L.T($"Serwer odrzucił klucz {Path.GetFileName(file)} ({server}): {authError?.Message}");
            return null;
        }
        return null;
    }

    /// <summary>Hasło konta: z magazynu, a po odrzuceniu (albo gdy go brak) - pytanie do użytkownika.</summary>
    static SftpClient ConnectWithPassword(RemoteConnection c, SshTarget t, RemoteConnection net, Func<SecretQuestion, SecretAnswer?>? ask,
        CancellationToken ct, string? keyError)
    {
        var secrets = Remote.Secrets;
        // Pierwsze pytanie mówi, czemu klucze nie wystarczyły (logowanie automatyczne).
        string? error = keyError != null ? keyError + "\n" + L.T("Podaj hasło konta.") : null;
        bool fromStore = true;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            string? secret = fromStore ? secrets?.Get(c.CredentialTarget) : null;
            bool remember = false;
            if (secret == null)
            {
                fromStore = false;
                var answer = ask?.Invoke(new SecretQuestion(c, false, error));
                if (answer == null) throw new RemoteCancelledException();
                secret = answer.Secret;
                remember = answer.Remember;
            }
            var client = TryConnect(c, t, net, () => PasswordInfo(t, c, secret), ct, out _);
            if (client != null)
            {
                if (remember)
                {
                    try { secrets?.Set(c.CredentialTarget, t.User, secret); } catch { }
                }
                return client;
            }
            // Zapamiętane hasło przestało pasować: usuwamy je i pytamy.
            if (fromStore) secrets?.Delete(c.CredentialTarget);
            fromStore = false;
            // Z jakim serwerem rozmawialiśmy (port i jego powitanie): pomyłka portu - np. inny serwer SSH,
            // który nie zna tego konta - widać ją od razu.
            var server = LastServerVersion is { Length: > 0 } v ? $"{t.Host}:{t.Port}, {v}" : $"{t.Host}:{t.Port}";
            error = L.T($"Serwer odrzucił hasło ({server}). Spróbuj jeszcze raz.");
        }
        throw new InvalidOperationException(error ?? L.T("Nie udało się zalogować."));
    }

    /// <summary>Klucz hosta bez logowania: połączenie przerywane zaraz po wymianie kluczy. Null, gdy się nie udało.</summary>
    static (string Algorithm, byte[] Blob, string Sha256)? ProbeHostKey(RemoteConnection c)
    {
        (string, byte[], string)? key = null;
        var info = new ConnectionInfo(c.Host, c.Port, c.User.Length > 0 ? c.User : Environment.UserName, new NoneAuthenticationMethod(c.User.Length > 0 ? c.User : Environment.UserName)) { Timeout = TimeSpan.FromSeconds(20) };
        using var client = new SftpClient(info);
        client.HostKeyReceived += (_, e) =>
        {
            key = (e.HostKeyName, e.HostKey, "SHA256:" + e.FingerPrintSHA256);
            e.CanTrust = false;
        };
        try { client.Connect(); } catch when (key != null) { }
        return key;
    }

    static ConnectionInfo PasswordInfo(SshTarget t, RemoteConnection c, string? secret)
    {
        // Hasło: metodą „password”, a gdy serwer jej nie przyjmuje - „keyboard-interactive” (tak jak klient ssh;
        // np. SFTPGo pozwala wyłączyć „password” dla użytkownika, a wtedy hasło podaje się tylko tą drugą drogą).
        // Odpowiadamy hasłem na pytanie o hasło; inne pytania (np. kod jednorazowy) zostają bez odpowiedzi.
        var keyboard = new KeyboardInteractiveAuthenticationMethod(t.User);
        keyboard.AuthenticationPrompt += (_, e) =>
        {
            foreach (var prompt in e.Prompts)
                if (e.Prompts.Count() == 1 || prompt.Request.Contains("pass", StringComparison.OrdinalIgnoreCase) || prompt.Request.Contains("hasł", StringComparison.OrdinalIgnoreCase)) // i18n: bez tłumaczenia (tekst z serwera)
                    prompt.Response = secret ?? "";
        };
        return Info(t, c, new PasswordAuthenticationMethod(t.User, secret ?? ""), keyboard);
    }

    // =====================================================================
    // Operacje na plikach
    // =====================================================================

    public async Task<string> HomePathAsync(RemoteConnection c, CancellationToken ct)
    {
        var client = await ClientAsync(c, ct).ConfigureAwait(false);
        return client.WorkingDirectory ?? "/";
    }

    public async Task<List<RemoteEntry>> ListAsync(RemoteConnection c, string path, CancellationToken ct)
    {
        var client = await ClientAsync(c, ct).ConfigureAwait(false);
        var list = new List<RemoteEntry>();
        await foreach (var f in client.ListDirectoryAsync(path, ct).ConfigureAwait(false))
        {
            if (f.Name is "." or ".." || f.Name.Contains('/')) continue;
            list.Add(await ToEntryAsync(client, f, ct).ConfigureAwait(false));
        }
        return list;
    }

    /// <summary>Dowiązanie: rodzaj, rozmiar i data z celu (tak je potem pobieramy); zerwane - jak plik.</summary>
    static async Task<RemoteEntry> ToEntryAsync(SftpClient client, ISftpFile f, CancellationToken ct)
    {
        bool dir = f.IsDirectory;
        long length = f.Length;
        var modified = f.LastWriteTime;
        if (f.IsSymbolicLink)
        {
            try
            {
                var target = await client.GetAttributesAsync(f.FullName, ct).ConfigureAwait(false);
                dir = target.IsDirectory;
                length = target.Size;
                modified = target.LastWriteTime;
            }
            catch (SshException) when (client.IsConnected) { }
        }
        return new RemoteEntry(f.Name, f.FullName, dir, f.IsSymbolicLink, dir ? 0 : length, modified, ModeOf(f));
    }

    /// <summary>
    /// Sam wpis pod ścieżką, bez podążania za dowiązaniem; null, gdy go nie ma. SSH.NET przed każdą operacją pyta
    /// serwer o realpath, więc ścieżka dowiązania zamienia się w ścieżkę celu: „usuń skrót” usuwało zawartość folderu,
    /// na który wskazuje, a „zmień nazwę” przenosiło cel. Gdy realpath zmienia ścieżkę, bierzemy wpis z listy folderu
    /// nadrzędnego - jego operacje idą na jego własną ścieżkę, bez rozwijania.
    /// </summary>
    static async Task<ISftpFile?> EntryAsync(SftpClient client, string path, CancellationToken ct)
    {
        try
        {
            var f = await client.GetAsync(path, ct).ConfigureAwait(false);
            if (f.FullName == path) return f;
        }
        catch (SftpPathNotFoundException) { } // także zerwane dowiązanie
        int slash = path.LastIndexOf('/');
        if (slash < 0 || path == "/") return null;
        var name = path[(slash + 1)..];
        try
        {
            await foreach (var f in client.ListDirectoryAsync(slash == 0 ? "/" : path[..slash], ct).ConfigureAwait(false))
                if (f.Name == name) return f;
        }
        catch (SftpPathNotFoundException) { }
        return null;
    }

    static int ModeOf(ISftpFile f)
    {
        int m = 0;
        if (f.OwnerCanRead) m |= 0x100; if (f.OwnerCanWrite) m |= 0x80; if (f.OwnerCanExecute) m |= 0x40;
        if (f.GroupCanRead) m |= 0x20; if (f.GroupCanWrite) m |= 0x10; if (f.GroupCanExecute) m |= 0x8;
        if (f.OthersCanRead) m |= 0x4; if (f.OthersCanWrite) m |= 0x2; if (f.OthersCanExecute) m |= 0x1;
        return m;
    }

    public async Task<RemoteEntry?> StatAsync(RemoteConnection c, string path, CancellationToken ct)
    {
        var client = await ClientAsync(c, ct).ConfigureAwait(false);
        var f = await EntryAsync(client, path, ct).ConfigureAwait(false);
        return f == null ? null : await ToEntryAsync(client, f, ct).ConfigureAwait(false);
    }

    public async Task<bool> ExistsAsync(RemoteConnection c, string path, CancellationToken ct)
    {
        var client = await ClientAsync(c, ct).ConfigureAwait(false);
        return await client.ExistsAsync(path, ct).ConfigureAwait(false);
    }

    public async Task CreateDirectoryAsync(RemoteConnection c, string path, CancellationToken ct)
    {
        var client = await ClientAsync(c, ct).ConfigureAwait(false);
        await client.CreateDirectoryAsync(path, ct).ConfigureAwait(false);
    }

    public async Task RenameAsync(RemoteConnection c, string from, string to, CancellationToken ct)
    {
        var client = await ClientAsync(c, ct).ConfigureAwait(false);
        var f = await EntryAsync(client, from, ct).ConfigureAwait(false) ?? throw new FileNotFoundException(L.T($"Nie ma na serwerze: {from}"));
        await Task.Run(() => f.MoveTo(to), ct).ConfigureAwait(false);
    }

    public async Task CreateLinkAsync(RemoteConnection c, string target, string link, CancellationToken ct)
    {
        var client = await ClientAsync(c, ct).ConfigureAwait(false);
        await Task.Run(() => client.SymbolicLink(target, link), ct).ConfigureAwait(false);
    }

    public async Task DeleteAsync(RemoteConnection c, string path, CancellationToken ct)
    {
        var client = await ClientAsync(c, ct).ConfigureAwait(false);
        var f = await EntryAsync(client, path, ct).ConfigureAwait(false) ?? throw new FileNotFoundException(L.T($"Nie ma na serwerze: {path}"));
        await DeleteTree(client, f, ct).ConfigureAwait(false);
    }

    /// <summary>Wpis z listy ma atrybuty samego wpisu: dowiązanie nie jest folderem, więc znika ono, a nie jego cel.</summary>
    static async Task DeleteTree(SftpClient client, ISftpFile f, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (f.IsDirectory && !f.IsSymbolicLink)
        {
            var children = new List<ISftpFile>();
            await foreach (var child in client.ListDirectoryAsync(f.FullName, ct).ConfigureAwait(false))
                if (child.Name is not ("." or "..")) children.Add(child);
            foreach (var child in children)
                await DeleteTree(client, child, ct).ConfigureAwait(false);
        }
        await f.DeleteAsync(ct).ConfigureAwait(false);
    }

    public async Task DownloadAsync(RemoteConnection c, string path, Stream output, IProgress<ulong>? progress, CancellationToken ct)
    {
        var client = await ClientAsync(c, ct).ConfigureAwait(false);
        await client.DownloadFileAsync(path, output, progress == null ? null : new Progress<DownloadFileProgressReport>(p => progress.Report((ulong)p.TotalBytesDownloaded)), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Plik idzie pod nazwę tymczasową obok celu i dopiero cały dostaje właściwą - zerwane połączenie nie zostawia
    /// połowy pliku ani nie niszczy starej wersji. Wprost (jak dotąd) wysyłamy przez dowiązanie, do cudzego pliku
    /// (zmiana nazwy zmieniłaby właściciela) i gdy serwer albo prawa do folderu nie pozwalają inaczej.
    /// </summary>
    public async Task UploadAsync(RemoteConnection c, Stream input, string path, bool overwrite, IProgress<ulong>? progress, CancellationToken ct)
    {
        var client = await ClientAsync(c, ct).ConfigureAwait(false);
        var report = progress == null ? null : new Progress<UploadFileProgressReport>(p => progress.Report((ulong)p.TotalBytesUploaded));
        long start = input.CanSeek ? input.Position : 0;
        Task Send(string to, bool replace) => client.UploadFileAsync(input, to, replace, report, ct);
        async Task Direct()
        {
            if (input.CanSeek) input.Position = start;
            await Send(path, overwrite).ConfigureAwait(false);
        }
        // Synchronizacja sama wysyła pod nazwę tymczasową i sama zmienia nazwę.
        if (path.EndsWith(Sync.SyncEngine.TempSuffix, StringComparison.OrdinalIgnoreCase))
        {
            await Send(path, overwrite).ConfigureAwait(false);
            return;
        }

        SftpFileAttributes? old = null;
        if (overwrite && await EntryAsync(client, path, ct).ConfigureAwait(false) is { } entry)
        {
            if (entry.IsSymbolicLink || entry.IsDirectory)
            {
                await Direct().ConfigureAwait(false);
                return;
            }
            old = entry.Attributes;
        }

        var part = Remote.PartName(path);
        try
        {
            await Send(part, false).ConfigureAwait(false);
        }
        catch (SftpPermissionDeniedException) when (old != null && input.CanSeek)
        {
            // Nie wolno tworzyć plików w folderze, ale sam plik wolno zapisać.
            await Direct().ConfigureAwait(false);
            return;
        }
        catch (Exception ex)
        {
            await DeletePart(client, part).ConfigureAwait(false);
            Remote.Untouched(ex);
            throw;
        }

        try
        {
            ct.ThrowIfCancellationRequested();
            if (old != null)
            {
                var mine = await client.GetAttributesAsync(part, ct).ConfigureAwait(false);
                if ((mine.UserId != old.UserId || mine.GroupId != old.GroupId) && input.CanSeek)
                {
                    await DeletePart(client, part).ConfigureAwait(false);
                    await Direct().ConfigureAwait(false);
                    return;
                }
                CopyMode(old, mine);
                try { await Task.Run(() => client.SetAttributes(part, mine), ct).ConfigureAwait(false); }
                catch (SshException) when (client.IsConnected) { }
                // Zwykła zmiana nazwy w SFTP nie zastępuje istniejącego pliku - rozszerzenie posix-rename (OpenSSH) tak.
                await Task.Run(() => client.RenameFile(part, path, isPosix: true), ct).ConfigureAwait(false);
            }
            else
            {
                await client.RenameFileAsync(part, path, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is SshException or NotSupportedException && client.IsConnected && !ct.IsCancellationRequested)
        {
            await DeletePart(client, part).ConfigureAwait(false);
            if (!overwrite && await client.ExistsAsync(path, ct).ConfigureAwait(false))
                throw Remote.Untouched(new IOException(L.T($"Plik już istnieje: {path}")));
            if (!input.CanSeek)
            {
                Remote.Untouched(ex);
                throw;
            }
            await Direct().ConfigureAwait(false); // serwer nie pozwala na zmianę nazwy
        }
        catch (Exception ex)
        {
            await DeletePart(client, part).ConfigureAwait(false);
            Remote.Untouched(ex);
            throw;
        }
    }

    static async Task DeletePart(SftpClient client, string part)
    {
        // Po zerwanym połączeniu plik tymczasowy zostaje (pod swoją nazwą); nie łączymy się od nowa tylko po to.
        try { if (client.IsConnected) await client.DeleteFileAsync(part, CancellationToken.None).ConfigureAwait(false); }
        catch (SshException) { }
    }

    static void CopyMode(SftpFileAttributes from, SftpFileAttributes to)
    {
        to.OwnerCanRead = from.OwnerCanRead;
        to.OwnerCanWrite = from.OwnerCanWrite;
        to.OwnerCanExecute = from.OwnerCanExecute;
        to.GroupCanRead = from.GroupCanRead;
        to.GroupCanWrite = from.GroupCanWrite;
        to.GroupCanExecute = from.GroupCanExecute;
        to.OthersCanRead = from.OthersCanRead;
        to.OthersCanWrite = from.OthersCanWrite;
        to.OthersCanExecute = from.OthersCanExecute;
        to.IsUIDBitSet = from.IsUIDBitSet;
        to.IsGroupIDBitSet = from.IsGroupIDBitSet;
        to.IsStickyBitSet = from.IsStickyBitSet;
    }

    public async Task SetModifiedAsync(RemoteConnection c, string path, DateTime modifiedUtc, CancellationToken ct)
    {
        var client = await ClientAsync(c, ct).ConfigureAwait(false);
        var attrs = await client.GetAttributesAsync(path, ct).ConfigureAwait(false);
        attrs.LastWriteTimeUtc = modifiedUtc;
        await Task.Run(() => client.SetAttributes(path, attrs), ct).ConfigureAwait(false);
    }

    public Task<bool> PreservesTimesAsync(RemoteConnection c, CancellationToken ct) => Task.FromResult(true);
}
