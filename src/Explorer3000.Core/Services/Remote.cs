using System.Collections.Concurrent;
using Explorer3000.Models;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace Explorer3000.Services;

/// <summary>
/// Systemowy magazyn sekretów: Menedżer poświadczeń Windows albo Secret Service (GNOME Keyring) na Linuksie.
/// Implementacje są w aplikacjach; Core zna tylko ten interfejs. Sekrety nigdy nie trafiają do config.json.
/// </summary>
public interface ISecretStore
{
    string? Get(string target);
    void Set(string target, string user, string secret);
    void Delete(string target);
}

/// <summary>Pytanie o klucz hosta przy pierwszym połączeniu (odcisk do porównania z serwerem).</summary>
public sealed record HostKeyQuestion(RemoteConnection Connection, string Algorithm, string Sha256);

/// <summary>Pytanie o hasło (do konta albo do klucza prywatnego).</summary>
public sealed record SecretQuestion(RemoteConnection Connection, bool ForKey, string? Error);

/// <summary>Odpowiedź: sekret i czy zapamiętać go w magazynie poświadczeń. Null = anulowano.</summary>
public sealed record SecretAnswer(string Secret, bool Remember);

/// <summary>Klucz hosta różni się od potwierdzonego: możliwy atak (MITM) albo przeinstalowany serwer. Połączenie zablokowane.</summary>
public sealed class HostKeyChangedException(RemoteConnection c, string expected, string actual)
    : Exception($"Klucz serwera {c.Host} się zmienił.\nOczekiwany: {expected}\nOtrzymany: {actual}\n\n" +
                "To może oznaczać podsłuch połączenia albo przeinstalowany serwer. Połączenie zablokowane. " +
                "Jeśli wiesz, że serwer zmienił klucz, usuń zapamiętany klucz w ustawieniach połączenia.")
{
    public string Expected { get; } = expected;
    public string Actual { get; } = actual;
}

public sealed class RemoteCancelledException() : OperationCanceledException("Połączenie anulowane.");

/// <summary>Element katalogu zdalnego.</summary>
public sealed record RemoteEntry(string Name, string ServerPath, bool IsDirectory, bool IsLink, long Length, DateTime Modified, int Mode);

/// <summary>
/// Połączenia z serwerami: jedna sesja SFTP na połączenie (wielokrotnie używana), weryfikacja klucza hosta,
/// hasła z magazynu poświadczeń albo z pytania do użytkownika. Pytania (klucz hosta, hasło) są wywoływane
/// z wątku łączenia - aplikacja musi je przekazać do wątku UI i poczekać na odpowiedź.
/// </summary>
public static class Remote
{
    public static ISecretStore? Secrets { get; set; }

    /// <summary>Pierwsze połączenie: czy ufać kluczowi hosta. Brak = nie ufamy.</summary>
    public static Func<HostKeyQuestion, bool>? ConfirmHostKey { get; set; }

    /// <summary>Brak zapamiętanego hasła albo odrzucone: zapytaj użytkownika. Null = anulowano.</summary>
    public static Func<SecretQuestion, SecretAnswer?>? AskSecret { get; set; }

    /// <summary>Wołane po potwierdzeniu klucza hosta - aplikacja zapisuje konfigurację.</summary>
    public static Action<RemoteConnection>? ConnectionChanged { get; set; }

    /// <summary>Lista zapisanych połączeń (z konfiguracji aplikacji).</summary>
    public static Func<IReadOnlyList<RemoteConnection>>? Connections { get; set; }

    static readonly ConcurrentDictionary<string, SftpClient> Clients = new();
    static readonly ConcurrentDictionary<string, SemaphoreSlim> ConnectLocks = new();

    /// <summary>Połączenie, do którego należy adres (sftp://user@host:port/...), albo null.</summary>
    public static RemoteConnection? ConnectionFor(string uri) =>
        Connections?.Invoke().FirstOrDefault(c => RemotePath.BelongsTo(uri, c));

    /// <summary>Gotowy klient SFTP dla połączenia (łączy przy pierwszym użyciu i po zerwaniu).</summary>
    public static async Task<SftpClient> ClientAsync(RemoteConnection c, CancellationToken ct = default)
    {
        if (Clients.TryGetValue(c.Id, out var existing) && existing.IsConnected) return existing;
        var gate = ConnectLocks.GetOrAdd(c.Id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Clients.TryGetValue(c.Id, out existing))
            {
                if (existing.IsConnected) return existing;
                Clients.TryRemove(c.Id, out _);
                try { existing.Dispose(); } catch { }
            }
            var client = await Task.Run(() => Connect(c, ct), ct).ConfigureAwait(false);
            Clients[c.Id] = client;
            return client;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Zamyka sesję (np. po zmianie ustawień połączenia albo „Rozłącz”).</summary>
    public static void Disconnect(RemoteConnection c)
    {
        if (Clients.TryRemove(c.Id, out var client))
        {
            try { client.Disconnect(); } catch { }
            client.Dispose();
        }
    }

    public static bool IsConnected(RemoteConnection c) => Clients.TryGetValue(c.Id, out var cl) && cl.IsConnected;

    static SftpClient Connect(RemoteConnection c, CancellationToken ct)
    {
        // Nowy serwer: najpierw jego klucz (bez logowania), dopiero potem hasło - nie wysyłamy hasła niesprawdzonemu serwerowi.
        if (c.HostKeySha256 == null && ProbeHostKey(c) is { } probed)
        {
            if (ConfirmHostKey?.Invoke(new HostKeyQuestion(c, probed.Algorithm, probed.Sha256)) != true)
                throw new RemoteCancelledException();
            c.HostKeyAlgorithm = probed.Algorithm;
            c.HostKeySha256 = probed.Sha256;
            ConnectionChanged?.Invoke(c);
        }

        string? error = null;
        bool fromStore = true;
        SecretAnswer? carried = null; // hasło wpisane przed pytaniem o klucz hosta - nie pytaj drugi raz
        for (int attempt = 0; attempt < 5; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            // Sekret: najpierw z magazynu, a po odrzuceniu (albo gdy go brak) - pytanie do użytkownika.
            string? secret = carried?.Secret ?? (fromStore ? Secrets?.Get(c.CredentialTarget) : null);
            bool remember = carried?.Remember ?? false;
            carried = null;
            bool needSecret = c.Auth == RemoteAuth.Password || KeyNeedsPassphrase(c.KeyPath);
            if (needSecret && secret == null)
            {
                var answer = AskSecret?.Invoke(new SecretQuestion(c, c.Auth == RemoteAuth.Key, error));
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
                if (fromStore && secret != null) Secrets?.Delete(c.CredentialTarget);
                fromStore = false;
                error = "Złe hasło do klucza prywatnego. Spróbuj jeszcze raz.";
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
                    try { Secrets?.Set(c.CredentialTarget, c.User, secret); } catch { }
                }
                client.OperationTimeout = TimeSpan.FromSeconds(60);
                return client;
            }
            catch (SshAuthenticationException ex)
            {
                client.Dispose();
                // Zapamiętane hasło przestało pasować: usuwamy je i pytamy.
                if (fromStore && secret != null && Secrets?.Get(c.CredentialTarget) != null) Secrets.Delete(c.CredentialTarget);
                fromStore = false;
                error = c.Auth == RemoteAuth.Key && !needSecret
                    ? "Serwer odrzucił klucz: " + ex.Message
                    : "Serwer odrzucił hasło. Spróbuj jeszcze raz.";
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
                if (ConfirmHostKey?.Invoke(new HostKeyQuestion(c, key.Algorithm, key.Sha256)) != true)
                    throw new RemoteCancelledException();
                c.HostKeyAlgorithm = key.Algorithm;
                c.HostKeySha256 = key.Sha256;
                ConnectionChanged?.Invoke(c);
                if (secret != null) carried = new SecretAnswer(secret, remember);
            }
            catch
            {
                client.Dispose();
                throw;
            }
        }
        throw new InvalidOperationException(error ?? "Nie udało się zalogować.");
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
        AuthenticationMethod method;
        if (c.Auth == RemoteAuth.Key)
        {
            if (string.IsNullOrEmpty(c.KeyPath) || !File.Exists(c.KeyPath))
                throw new InvalidOperationException("Nie ma pliku klucza prywatnego: " + c.KeyPath);
            var key = string.IsNullOrEmpty(secret) ? new PrivateKeyFile(c.KeyPath) : new PrivateKeyFile(c.KeyPath, secret);
            method = new PrivateKeyAuthenticationMethod(c.User, key);
        }
        else
        {
            method = new PasswordAuthenticationMethod(c.User, secret ?? "");
        }
        return new ConnectionInfo(c.Host, c.Port, c.User, method) { Timeout = TimeSpan.FromSeconds(20) };
    }

    /// <summary>Czy plik klucza jest zaszyfrowany hasłem (nagłówek PEM albo format OpenSSH z szyfrowaniem).</summary>
    public static bool KeyNeedsPassphrase(string? keyPath)
    {
        if (string.IsNullOrEmpty(keyPath) || !File.Exists(keyPath)) return false;
        try
        {
            var text = File.ReadAllText(keyPath);
            if (text.Contains("ENCRYPTED", StringComparison.Ordinal)) return true; // PEM: Proc-Type: 4,ENCRYPTED / ENCRYPTED PRIVATE KEY
            if (!text.Contains("BEGIN OPENSSH PRIVATE KEY", StringComparison.Ordinal)) return false;
            var b64 = string.Concat(text.Split('\n').Where(l => !l.StartsWith("-----")).Select(l => l.Trim()));
            var bytes = Convert.FromBase64String(b64);
            // "openssh-key-v1\0" + string ciphername: "none" = bez hasła.
            int off = 15;
            int len = (bytes[off] << 24) | (bytes[off + 1] << 16) | (bytes[off + 2] << 8) | bytes[off + 3];
            var cipher = System.Text.Encoding.ASCII.GetString(bytes, off + 4, len);
            return cipher != "none";
        }
        catch
        {
            return false;
        }
    }

    // =====================================================================
    // Operacje na plikach
    // =====================================================================

    static RemoteConnection Require(string uri) =>
        ConnectionFor(uri) ?? throw new InvalidOperationException("Brak zapisanego połączenia dla " + uri);

    /// <summary>Ścieżka startowa połączenia (StartPath albo katalog domowy z serwera).</summary>
    public static async Task<string> StartUriAsync(RemoteConnection c, CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(c.StartPath)) return RemotePath.Format(c, c.StartPath);
        var client = await ClientAsync(c, ct).ConfigureAwait(false);
        return RemotePath.Format(c, client.WorkingDirectory ?? "/");
    }

    public static async Task<List<RemoteEntry>> ListAsync(string uri, CancellationToken ct = default)
    {
        var c = Require(uri);
        var client = await ClientAsync(c, ct).ConfigureAwait(false);
        var list = new List<RemoteEntry>();
        await foreach (var f in client.ListDirectoryAsync(RemotePath.ServerPath(uri), ct).ConfigureAwait(false))
        {
            if (f.Name is "." or "..") continue;
            bool dir = f.IsDirectory;
            if (f.IsSymbolicLink)
            {
                // Dowiązanie: rodzaj wg celu (folder czy plik); zerwane - jak plik.
                try { dir = (await client.GetAttributesAsync(f.FullName, ct).ConfigureAwait(false)).IsDirectory; } catch { }
            }
            list.Add(new RemoteEntry(f.Name, f.FullName, dir, f.IsSymbolicLink, dir ? 0 : f.Length, f.LastWriteTime, (int)ModeOf(f)));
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

    public static async Task<RemoteEntry?> StatAsync(string uri, CancellationToken ct = default)
    {
        var c = Require(uri);
        var client = await ClientAsync(c, ct).ConfigureAwait(false);
        var path = RemotePath.ServerPath(uri);
        if (!await client.ExistsAsync(path, ct).ConfigureAwait(false)) return null;
        var f = await client.GetAsync(path, ct).ConfigureAwait(false);
        return new RemoteEntry(f.Name, f.FullName, f.IsDirectory, f.IsSymbolicLink, f.IsDirectory ? 0 : f.Length, f.LastWriteTime, ModeOf(f));
    }

    public static async Task<bool> ExistsAsync(string uri, CancellationToken ct = default)
    {
        var client = await ClientAsync(Require(uri), ct).ConfigureAwait(false);
        return await client.ExistsAsync(RemotePath.ServerPath(uri), ct).ConfigureAwait(false);
    }

    public static async Task CreateDirectoryAsync(string uri, CancellationToken ct = default)
    {
        var client = await ClientAsync(Require(uri), ct).ConfigureAwait(false);
        await client.CreateDirectoryAsync(RemotePath.ServerPath(uri), ct).ConfigureAwait(false);
    }

    public static async Task RenameAsync(string fromUri, string toUri, CancellationToken ct = default)
    {
        var client = await ClientAsync(Require(fromUri), ct).ConfigureAwait(false);
        await client.RenameFileAsync(RemotePath.ServerPath(fromUri), RemotePath.ServerPath(toUri), ct).ConfigureAwait(false);
    }

    /// <summary>Usuwa trwale plik albo folder z całą zawartością (dowiązań nie zagłębia - usuwa samo dowiązanie).</summary>
    public static async Task DeleteAsync(string uri, CancellationToken ct = default)
    {
        var client = await ClientAsync(Require(uri), ct).ConfigureAwait(false);
        await DeleteTree(client, RemotePath.ServerPath(uri), ct).ConfigureAwait(false);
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

    public static async Task DownloadAsync(string uri, Stream output, IProgress<ulong>? progress, CancellationToken ct = default)
    {
        var client = await ClientAsync(Require(uri), ct).ConfigureAwait(false);
        await client.DownloadFileAsync(RemotePath.ServerPath(uri), output, progress == null ? null : new Progress<DownloadFileProgressReport>(p => progress.Report((ulong)p.TotalBytesDownloaded)), ct).ConfigureAwait(false);
    }

    public static async Task UploadAsync(Stream input, string uri, bool overwrite, IProgress<ulong>? progress, CancellationToken ct = default)
    {
        var client = await ClientAsync(Require(uri), ct).ConfigureAwait(false);
        await client.UploadFileAsync(input, RemotePath.ServerPath(uri), overwrite, progress == null ? null : new Progress<UploadFileProgressReport>(p => progress.Report((ulong)p.TotalBytesUploaded)), ct).ConfigureAwait(false);
    }

    public static async Task SetModifiedAsync(string uri, DateTime modifiedUtc, CancellationToken ct = default)
    {
        var client = await ClientAsync(Require(uri), ct).ConfigureAwait(false);
        var path = RemotePath.ServerPath(uri);
        var attrs = await client.GetAttributesAsync(path, ct).ConfigureAwait(false);
        attrs.LastWriteTimeUtc = modifiedUtc;
        await Task.Run(() => client.SetAttributes(path, attrs), ct).ConfigureAwait(false);
    }
}
