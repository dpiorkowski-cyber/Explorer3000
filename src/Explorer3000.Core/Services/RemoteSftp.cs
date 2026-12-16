using System.Collections.Concurrent;
using Explorer3000.Models;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace Explorer3000.Services;

/// <summary>
/// SFTP (SSH.NET): jedna sesja na połączenie (wielokrotnie używana, SSH.NET sam przeplata operacje),
/// weryfikacja klucza hosta przed wysłaniem hasła, hasła z magazynu poświadczeń albo z pytania do użytkownika.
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

    /// <param name="ask">Pytanie o hasło; null = <see cref="Remote.AskSecret"/>.</param>
    internal static SftpClient Connect(RemoteConnection c, CancellationToken ct, Func<SecretQuestion, SecretAnswer?>? ask = null)
    {
        ask ??= Remote.AskSecret;
        // Na porcie inny protokół (np. FTP)? Powiedz od razu, zanim program zapyta o klucz i hasło.
        RemoteProbe.EnsureProtocolAsync(c, ct).GetAwaiter().GetResult();
        // Nowy serwer: najpierw jego klucz (bez logowania), dopiero potem hasło - nie wysyłamy hasła niesprawdzonemu serwerowi.
        if (c.HostKeySha256 == null && ProbeHostKey(c) is { } probed)
        {
            ct.ThrowIfCancellationRequested(); // przerwane w trakcie sondy: bez pytania o klucz
            if (Remote.ConfirmHostKey?.Invoke(new HostKeyQuestion(c, probed.Algorithm, probed.Sha256)) != true)
                throw new RemoteCancelledException();
            c.HostKeyAlgorithm = probed.Algorithm;
            c.HostKeySha256 = probed.Sha256;
            Remote.ConnectionChanged?.Invoke(c);
        }

        var secrets = Remote.Secrets;
        string? error = null;
        bool fromStore = true;
        SecretAnswer? carried = null; // hasło wpisane przed pytaniem o klucz hosta - nie pytaj drugi raz
        for (int attempt = 0; attempt < 5; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            // Sekret: najpierw z magazynu, a po odrzuceniu (albo gdy go brak) - pytanie do użytkownika.
            string? secret = carried?.Secret ?? (fromStore ? secrets?.Get(c.CredentialTarget) : null);
            bool remember = carried?.Remember ?? false;
            carried = null;
            bool needSecret = c.Auth == RemoteAuth.Password || Remote.KeyNeedsPassphrase(c.KeyPath);
            if (needSecret && secret == null)
            {
                var answer = ask?.Invoke(new SecretQuestion(c, c.Auth == RemoteAuth.Key, error));
                if (answer == null) throw new RemoteCancelledException();
                secret = answer.Secret;
                remember = answer.Remember;
            }

            ConnectionInfo info;
            try
            {
                info = BuildInfo(c, secret);
            }
            catch (SshException) when (c.Auth == RemoteAuth.Key && needSecret)
            {
                // Złe hasło do klucza (SSH.NET nie umie odszyfrować pliku): zapomnij zapamiętane i zapytaj.
                if (fromStore && secret != null) secrets?.Delete(c.CredentialTarget);
                fromStore = false;
                error = L.T("Złe hasło do klucza prywatnego. Spróbuj jeszcze raz.");
                continue;
            }
            var client = new SftpClient(info);
            string? changed = null;
            (string Algorithm, string Sha256)? unknown = null;
            // Bez pytań w tym miejscu: SSH.NET czeka na odpowiedź tylko kilkanaście sekund (limit wymiany kluczy).
            // Nieznany klucz: przerwij, zapytaj bez pośpiechu i połącz od nowa.
            client.HostKeyReceived += (_, e) =>
            {
                var fp = "SHA256:" + e.FingerPrintSHA256;
                if (c.HostKeySha256 == null) unknown = (e.HostKeyName, fp);
                else if (!string.Equals(c.HostKeySha256, fp, StringComparison.Ordinal)) changed = fp;
                e.CanTrust = c.HostKeySha256 != null && changed == null;
            };
            try
            {
                client.Connect();
                // Niezapisane hasło nie psuje udanego połączenia (np. brak magazynu kluczy) - zapyta następnym razem.
                if (remember && secret != null)
                {
                    try { secrets?.Set(c.CredentialTarget, c.User, secret); } catch { }
                }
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
                // Zapamiętane hasło przestało pasować: usuwamy je i pytamy.
                if (fromStore && secret != null && secrets?.Get(c.CredentialTarget) != null) secrets.Delete(c.CredentialTarget);
                fromStore = false;
                // Z jakim serwerem rozmawialiśmy (port i jego powitanie): pomyłka portu - np. inny serwer SSH,
                // który nie zna tego konta - widać ją od razu.
                var server = info.ServerVersion is { Length: > 0 } v ? $"{c.Host}:{c.Port}, {v}" : $"{c.Host}:{c.Port}";
                error = c.Auth == RemoteAuth.Key && !needSecret
                    ? L.T($"Serwer odrzucił klucz ({server}): {ex.Message}")
                    : L.T($"Serwer odrzucił hasło ({server}). Spróbuj jeszcze raz.");
                if (!needSecret) throw new InvalidOperationException(error, ex);
            }
            catch (SshConnectionException) when (changed != null)
            {
                client.Dispose();
                throw new HostKeyChangedException(c, c.HostKeySha256!, changed);
            }
            catch (SshConnectionException) when (unknown is { } key)
            {
                client.Dispose();
                ct.ThrowIfCancellationRequested();
                if (Remote.ConfirmHostKey?.Invoke(new HostKeyQuestion(c, key.Algorithm, key.Sha256)) != true)
                    throw new RemoteCancelledException();
                c.HostKeyAlgorithm = key.Algorithm;
                c.HostKeySha256 = key.Sha256;
                Remote.ConnectionChanged?.Invoke(c);
                if (secret != null) carried = new SecretAnswer(secret, remember);
            }
            catch (Exception ex) when (ex is SshConnectionException or SshOperationTimeoutException or System.Net.Sockets.SocketException or IOException)
            {
                client.Dispose();
                ct.ThrowIfCancellationRequested();
                // Błąd sieci albo protokołu: sprawdź, co naprawdę jest na porcie (zamknięty, inna usługa…).
                if (RemoteProbe.ExplainAsync(c, ex, ct).GetAwaiter().GetResult() is { } better) throw better;
                throw;
            }
            catch
            {
                client.Dispose();
                throw;
            }
        }
        throw new InvalidOperationException(error ?? L.T("Nie udało się zalogować."));
    }

    /// <summary>Klucz hosta bez logowania: połączenie przerywane zaraz po wymianie kluczy. Null, gdy się nie udało.</summary>
    static (string Algorithm, string Sha256)? ProbeHostKey(RemoteConnection c)
    {
        (string, string)? key = null;
        var info = new ConnectionInfo(c.Host, c.Port, c.User, new NoneAuthenticationMethod(c.User)) { Timeout = TimeSpan.FromSeconds(20) };
        using var client = new SftpClient(info);
        client.HostKeyReceived += (_, e) =>
        {
            key = (e.HostKeyName, "SHA256:" + e.FingerPrintSHA256);
            e.CanTrust = false;
        };
        try { client.Connect(); } catch when (key != null) { }
        return key;
    }

    static ConnectionInfo BuildInfo(RemoteConnection c, string? secret)
    {
        if (c.Auth == RemoteAuth.Key)
        {
            if (string.IsNullOrEmpty(c.KeyPath) || !File.Exists(c.KeyPath))
                throw new InvalidOperationException(L.T($"Nie ma pliku klucza prywatnego: {c.KeyPath}"));
            var key = string.IsNullOrEmpty(secret) ? new PrivateKeyFile(c.KeyPath) : new PrivateKeyFile(c.KeyPath, secret);
            return new ConnectionInfo(c.Host, c.Port, c.User, new PrivateKeyAuthenticationMethod(c.User, key)) { Timeout = TimeSpan.FromSeconds(20) };
        }
        // Hasło: metodą „password”, a gdy serwer jej nie przyjmuje - „keyboard-interactive” (tak jak klient ssh;
        // np. SFTPGo pozwala wyłączyć „password” dla użytkownika, a wtedy hasło podaje się tylko tą drugą drogą).
        // Odpowiadamy hasłem na pytanie o hasło; inne pytania (np. kod jednorazowy) zostają bez odpowiedzi.
        var keyboard = new KeyboardInteractiveAuthenticationMethod(c.User);
        keyboard.AuthenticationPrompt += (_, e) =>
        {
            foreach (var prompt in e.Prompts)
                if (e.Prompts.Count() == 1 || prompt.Request.Contains("pass", StringComparison.OrdinalIgnoreCase) || prompt.Request.Contains("hasł", StringComparison.OrdinalIgnoreCase)) // i18n: bez tłumaczenia (tekst z serwera)
                    prompt.Response = secret ?? "";
        };
        return new ConnectionInfo(c.Host, c.Port, c.User, new PasswordAuthenticationMethod(c.User, secret ?? ""), keyboard)
        {
            Timeout = TimeSpan.FromSeconds(20),
        };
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
            if (f.Name is "." or "..") continue;
            bool dir = f.IsDirectory;
            if (f.IsSymbolicLink)
            {
                // Dowiązanie: rodzaj wg celu (folder czy plik); zerwane - jak plik.
                try { dir = (await client.GetAttributesAsync(f.FullName, ct).ConfigureAwait(false)).IsDirectory; } catch { }
            }
            list.Add(new RemoteEntry(f.Name, f.FullName, dir, f.IsSymbolicLink, dir ? 0 : f.Length, f.LastWriteTime, ModeOf(f)));
        }
        return list;
    }

    static int ModeOf(Renci.SshNet.Sftp.ISftpFile f)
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
        if (!await client.ExistsAsync(path, ct).ConfigureAwait(false)) return null;
        var f = await client.GetAsync(path, ct).ConfigureAwait(false);
        return new RemoteEntry(f.Name, f.FullName, f.IsDirectory, f.IsSymbolicLink, f.IsDirectory ? 0 : f.Length, f.LastWriteTime, ModeOf(f));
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
        await client.RenameFileAsync(from, to, ct).ConfigureAwait(false);
    }

    public async Task DeleteAsync(RemoteConnection c, string path, CancellationToken ct)
    {
        var client = await ClientAsync(c, ct).ConfigureAwait(false);
        await DeleteTree(client, path, ct).ConfigureAwait(false);
    }

    static async Task DeleteTree(SftpClient client, string path, CancellationToken ct)
    {
        var f = await client.GetAsync(path, ct).ConfigureAwait(false);
        if (!f.IsDirectory || f.IsSymbolicLink)
        {
            await client.DeleteFileAsync(path, ct).ConfigureAwait(false);
            return;
        }
        var children = new List<Renci.SshNet.Sftp.ISftpFile>();
        await foreach (var c in client.ListDirectoryAsync(path, ct).ConfigureAwait(false))
            if (c.Name is not ("." or "..")) children.Add(c);
        foreach (var c in children)
        {
            if (c.IsDirectory && !c.IsSymbolicLink) await DeleteTree(client, c.FullName, ct).ConfigureAwait(false);
            else await client.DeleteFileAsync(c.FullName, ct).ConfigureAwait(false);
        }
        await client.DeleteDirectoryAsync(path, ct).ConfigureAwait(false);
    }

    public async Task DownloadAsync(RemoteConnection c, string path, Stream output, IProgress<ulong>? progress, CancellationToken ct)
    {
        var client = await ClientAsync(c, ct).ConfigureAwait(false);
        await client.DownloadFileAsync(path, output, progress == null ? null : new Progress<DownloadFileProgressReport>(p => progress.Report((ulong)p.TotalBytesDownloaded)), ct).ConfigureAwait(false);
    }

    public async Task UploadAsync(RemoteConnection c, Stream input, string path, bool overwrite, IProgress<ulong>? progress, CancellationToken ct)
    {
        var client = await ClientAsync(c, ct).ConfigureAwait(false);
        await client.UploadFileAsync(input, path, overwrite, progress == null ? null : new Progress<UploadFileProgressReport>(p => progress.Report((ulong)p.TotalBytesUploaded)), ct).ConfigureAwait(false);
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
