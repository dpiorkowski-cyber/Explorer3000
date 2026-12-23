using Explorer3000.Models;
using Renci.SshNet;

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

    /// <summary>
    /// Czy pod celem jest zapamiętane hasło - bez zwracania go (lista „Zapisane hasła”). Domyślnie: odczyt
    /// i natychmiastowe odrzucenie; magazyny, które umieją sprawdzić sam wpis, robią to bez pobierania hasła.
    /// </summary>
    bool Exists(string target) => Get(target) != null;

    /// <summary>
    /// Wpisy programu w magazynie (cel i użytkownik, bez haseł) albo null, gdy magazyn nie umie ich wyliczyć.
    /// Służy do znalezienia wpisów, których nie ma już żaden host.
    /// </summary>
    IReadOnlyList<SecretEntry>? List() => null;
}

/// <summary>Wpis w magazynie haseł bez samego hasła.</summary>
public sealed record SecretEntry(string Target, string User);

/// <summary>
/// Pytanie o klucz hosta: nieznany serwer (pierwsze połączenie) albo - gdy <paramref name="Previous"/> nie jest pusty -
/// klucz inny niż zapisany (known_hosts albo program): przeinstalowany serwer albo podsłuch, wymaga wyraźnej zgody.
/// <paramref name="KnownHostsFile"/>: plik, do którego po zgodzie trafi klucz (null = tylko w programie).
/// </summary>
public sealed record HostKeyQuestion(RemoteConnection Connection, string Algorithm, string Sha256,
    IReadOnlyList<string>? Previous = null, string? KnownHostsFile = null, string? Address = null, int? Port = null)
{
    public bool Changed => Previous is { Count: > 0 };

    /// <summary>Adres do pokazania: prawdziwy serwer (po aliasie z ~/.ssh/config) i port.</summary>
    public string Where => $"{Address ?? Connection.Host}:{Port ?? Connection.Port}";
}

/// <summary>
/// Pytanie o certyfikat TLS serwera FTPS, któremu system nie ufa (samopodpisany, wystawiony na inną nazwę, wygasły).
/// <paramref name="Sha256"/> w postaci jak z <c>openssl x509 -noout -fingerprint -sha256</c>.
/// </summary>
public sealed record CertificateQuestion(RemoteConnection Connection, string Sha256, string Subject, string Issuer,
    DateTime NotBefore, DateTime NotAfter, string Problem);

/// <summary>
/// Pytanie o hasło (do konta albo do klucza prywatnego). <paramref name="CanRemember"/> = false: okno bez „Zapamiętaj”
/// (np. jednorazowe połączenie bez wpisu w bazie). <paramref name="OfferBatch"/>: instalacja klucza na wielu hostach -
/// okno pokazuje „Użyj tego samego hasła dla pozostałych hostów w tej partii”.
/// </summary>
/// <paramref name="KeyFile"/>: klucz, o którego hasło chodzi (logowanie automatyczne próbuje kilku); null = klucz połączenia.
public sealed record SecretQuestion(RemoteConnection Connection, bool ForKey, string? Error, bool CanRemember = true, bool OfferBatch = false, string? KeyFile = null)
{
    public string? KeyPath => KeyFile ?? Connection.KeyPath;
}

/// <summary>
/// Odpowiedź: sekret i czy zapamiętać go w magazynie poświadczeń. Null = anulowano.
/// <paramref name="ForBatch"/>: to samo hasło dla pozostałych hostów partii (tylko w pamięci, do końca partii).
/// </summary>
public sealed record SecretAnswer(string Secret, bool Remember, bool ForBatch = false)
{
    public string Secret { get; init; } = SecretMask.Remember(Secret); // wpisane hasło nie trafi do dziennika błędów
}

/// <summary>Klucz hosta różni się od potwierdzonego: możliwy atak (MITM) albo przeinstalowany serwer. Połączenie zablokowane.</summary>
public sealed class HostKeyChangedException(RemoteConnection c, string expected, string actual)
    : Exception(L.T($"Klucz serwera {c.Host} się zmienił.\nOczekiwany: {expected}\nOtrzymany: {actual}\n\n") +
                L.T("To może oznaczać podsłuch połączenia albo przeinstalowany serwer. Połączenie zablokowane. ") +
                // Na telefonie nie ma paska bocznego: menu serwera otwiera przytrzymanie go na liście.
                (OperatingSystem.IsAndroid()
                    ? L.T("Jeśli wiesz, że serwer zmienił klucz, przytrzymaj go na liście „Ten telefon” i wybierz „Zapomnij klucz serwera…”.")
                    : L.T("Jeśli wiesz, że serwer zmienił klucz, usuń stary: prawy klik na hoście w pasku bocznym → „Edytuj…” → „Klucze serwerów…”.")))
{
    public string Expected { get; } = expected;
    public string Actual { get; } = actual;
}

/// <summary>Certyfikat FTPS różni się od zapamiętanego: możliwy atak (MITM) albo nowy certyfikat serwera. Połączenie zablokowane.</summary>
public sealed class CertificateChangedException(RemoteConnection c, string expected, string actual)
    : Exception(L.T($"Certyfikat serwera {c.Host} się zmienił.\nOczekiwany: {expected}\nOtrzymany: {actual}\n\n") +
                L.T("To może oznaczać podsłuch połączenia albo nowy certyfikat na serwerze. Połączenie zablokowane. ") +
                (OperatingSystem.IsAndroid()
                    ? L.T("Jeśli wiesz, że serwer dostał nowy certyfikat, przytrzymaj go na liście „Ten telefon” i wybierz „Zapomnij klucz serwera…”.")
                    : L.T("Jeśli wiesz, że serwer dostał nowy certyfikat, usuń stary: prawy klik na hoście w pasku bocznym → „Edytuj…” → „Klucze serwerów…”.")))
{
    public string Expected { get; } = expected;
    public string Actual { get; } = actual;
}

public sealed class RemoteCancelledException() : OperationCanceledException(L.T("Połączenie anulowane."));

/// <summary>Element katalogu zdalnego.</summary>
public sealed record RemoteEntry(string Name, string ServerPath, bool IsDirectory, bool IsLink, long Length, DateTime Modified, int Mode);

/// <summary>
/// Jeden protokół (SFTP, FTP/FTPS, WebDAV): własna pula połączeń i operacje na ścieżkach serwera (część adresu po hoście).
/// Pytania do użytkownika i magazyn sekretów bierze z <see cref="Remote"/>.
/// </summary>
internal interface IRemoteProvider
{
    Task ConnectAsync(RemoteConnection c, CancellationToken ct);
    void Disconnect(RemoteConnection c);
    bool IsConnected(RemoteConnection c);

    /// <summary>Katalog, w którym serwer stawia po zalogowaniu (zwykle domowy).</summary>
    Task<string> HomePathAsync(RemoteConnection c, CancellationToken ct);
    Task<List<RemoteEntry>> ListAsync(RemoteConnection c, string path, CancellationToken ct);
    Task<RemoteEntry?> StatAsync(RemoteConnection c, string path, CancellationToken ct);
    Task<bool> ExistsAsync(RemoteConnection c, string path, CancellationToken ct);
    Task CreateDirectoryAsync(RemoteConnection c, string path, CancellationToken ct);
    Task RenameAsync(RemoteConnection c, string from, string to, CancellationToken ct);

    /// <summary>Dowiązanie symboliczne <paramref name="link"/> do <paramref name="target"/>; z protokołów ma je tylko SFTP.</summary>
    Task CreateLinkAsync(RemoteConnection c, string target, string link, CancellationToken ct) =>
        throw new NotSupportedException(L.T("Skróty na serwerze działają tylko przez SFTP."));

    /// <summary>Plik albo folder z całą zawartością (dowiązań nie zagłębia).</summary>
    Task DeleteAsync(RemoteConnection c, string path, CancellationToken ct);
    Task DownloadAsync(RemoteConnection c, string path, Stream output, IProgress<ulong>? progress, CancellationToken ct);
    Task UploadAsync(RemoteConnection c, Stream input, string path, bool overwrite, IProgress<ulong>? progress, CancellationToken ct);

    /// <summary>Data modyfikacji; serwer bez takiej możliwości - po cichu nic.</summary>
    Task SetModifiedAsync(RemoteConnection c, string path, DateTime modifiedUtc, CancellationToken ct);

    /// <summary>
    /// Czy daty z serwera są dokładne (UTC) i da się je ustawić po wysłaniu pliku - bez tego synchronizacja
    /// porównuje tylko rozmiar (FTP bez MLSD albo MFMT).
    /// </summary>
    Task<bool> PreservesTimesAsync(RemoteConnection c, CancellationToken ct);
}

/// <summary>
/// Połączenia z serwerami (SFTP, FTP, FTPS, WebDAV): jedna pula sesji na połączenie, weryfikacja klucza hosta (SSH)
/// albo certyfikatu (FTPS), hasła z magazynu poświadczeń albo z pytania do użytkownika. Pytania (klucz hosta,
/// certyfikat, hasło) są wywoływane z wątku łączenia - aplikacja musi je przekazać do wątku UI i poczekać na odpowiedź.
/// Protokół wybiera <see cref="RemoteConnection.Protocol"/>; reszta aplikacji zna tylko te metody i adresy <see cref="RemotePath"/>.
/// </summary>
public static class Remote
{
    public static ISecretStore? Secrets { get; set; }

    /// <summary>Pierwsze połączenie: czy ufać kluczowi hosta. Brak = nie ufamy.</summary>
    public static Func<HostKeyQuestion, bool>? ConfirmHostKey { get; set; }

    /// <summary>FTPS z certyfikatem, któremu system nie ufa: czy mu zaufać (i zapamiętać odcisk). Brak = nie ufamy.</summary>
    public static Func<CertificateQuestion, bool>? ConfirmCertificate { get; set; }

    /// <summary>Brak zapamiętanego hasła albo odrzucone: zapytaj użytkownika. Null = anulowano.</summary>
    public static Func<SecretQuestion, SecretAnswer?>? AskSecret { get; set; }

    /// <summary>Wołane po potwierdzeniu klucza hosta albo certyfikatu - aplikacja zapisuje konfigurację.</summary>
    public static Action<RemoteConnection>? ConnectionChanged { get; set; }

    /// <summary>Lista zapisanych połączeń (z konfiguracji aplikacji).</summary>
    public static Func<IReadOnlyList<RemoteConnection>>? Connections { get; set; }

    static IRemoteProvider For(RemoteConnection c) => c.Protocol switch
    {
        RemoteProtocol.Sftp => SftpProvider.Instance,
        RemoteProtocol.WebDav or RemoteProtocol.WebDavHttp => WebDavProvider.Instance,
#if ANDROID
        RemoteProtocol.Smb => SmbProvider.Instance,
#else
        RemoteProtocol.Smb => throw new NotSupportedException(L.T("Udziały SMB otwiera system (adres \\\\serwer\\udział albo smb://serwer/udział).")),
#endif
        _ => FtpProvider.Instance,
    };

    /// <summary>Połączenie, do którego należy adres (sftp://user@host:port/..., ftp://, ftps://, davs://, dav://), albo null.</summary>
    public static RemoteConnection? ConnectionFor(string uri) =>
        Connections?.Invoke().FirstOrDefault(c => RemotePath.BelongsTo(uri, c));

    /// <summary>Gotowy klient SFTP dla połączenia SFTP (łączy przy pierwszym użyciu i po zerwaniu).</summary>
    public static Task<SftpClient> ClientAsync(RemoteConnection c, CancellationToken ct = default)
    {
        if (c.Protocol != RemoteProtocol.Sftp) throw new InvalidOperationException(L.T($"To nie jest połączenie SFTP: {c.DisplayName}"));
        return SftpProvider.Instance.ClientAsync(c, ct);
    }

    /// <summary>
    /// Osobna sesja SFTP poza pulą (np. instalacja klucza na wielu hostach): ten sam sprawdzony klucz serwera i magazyn
    /// haseł, ale własne pytanie o hasło (<paramref name="ask"/>; null = <see cref="AskSecret"/>). Zamyka ją wołający.
    /// </summary>
    public static Task<SftpClient> ConnectOnceAsync(RemoteConnection c, Func<SecretQuestion, SecretAnswer?>? ask, CancellationToken ct = default)
    {
        if (c.Protocol != RemoteProtocol.Sftp) throw new InvalidOperationException(L.T($"To nie jest połączenie SFTP: {c.DisplayName}"));
        return Task.Run(() => SftpProvider.Connect(c, ct, ask), ct);
    }

    /// <summary>Łączy (albo sprawdza istniejące połączenie) bez żadnej operacji na plikach.</summary>
    public static Task ConnectAsync(RemoteConnection c, CancellationToken ct = default) => For(c).ConnectAsync(c, ct);

    /// <summary>Zamyka sesje (np. po zmianie ustawień połączenia albo „Rozłącz”).</summary>
    public static void Disconnect(RemoteConnection c)
    {
        // Oba: po edycji połączenia protokół mógł się zmienić, a sesja jest pod tym samym Id.
        SftpProvider.Instance.Disconnect(c);
        FtpProvider.Instance.Disconnect(c);
        WebDavProvider.Instance.Disconnect(c);
#if ANDROID
        SmbProvider.Instance.Disconnect(c);
#endif
    }

    public static bool IsConnected(RemoteConnection c) => For(c).IsConnected(c);

    /// <summary>
    /// Czy połączenie zapytałoby o hasło (albo hasło do klucza): nie ma otwartej sesji ani zapamiętanego hasła.
    /// Panele przywracane przy starcie programu wtedy nie łączą się same - czekają na „Połącz”.
    /// </summary>
    public static bool WouldAskSecret(RemoteConnection c)
    {
        if (IsConnected(c)) return false;
        bool need = c.Auth == RemoteAuth.Password
            || c.Auth == RemoteAuth.Key && c.Protocol == RemoteProtocol.Sftp && KeyNeedsPassphrase(c.KeyPath);
        if (!need) return false;
        try { return Secrets?.Exists(c.CredentialTarget) != true; }
        catch { return true; }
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
        ConnectionFor(uri) ?? throw new InvalidOperationException(L.T($"Brak zapisanego połączenia dla {uri}"));

    /// <summary>Ścieżka startowa połączenia (StartPath albo katalog domowy z serwera).</summary>
    public static async Task<string> StartUriAsync(RemoteConnection c, CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(c.StartPath)) return RemotePath.Format(c, c.StartPath);
        return RemotePath.Format(c, await For(c).HomePathAsync(c, ct).ConfigureAwait(false));
    }

    public static Task<List<RemoteEntry>> ListAsync(string uri, CancellationToken ct = default)
    {
        var c = Require(uri);
        return For(c).ListAsync(c, RemotePath.ServerPath(uri), ct);
    }

    public static Task<RemoteEntry?> StatAsync(string uri, CancellationToken ct = default)
    {
        var c = Require(uri);
        return For(c).StatAsync(c, RemotePath.ServerPath(uri), ct);
    }

    public static Task<bool> ExistsAsync(string uri, CancellationToken ct = default)
    {
        var c = Require(uri);
        return For(c).ExistsAsync(c, RemotePath.ServerPath(uri), ct);
    }

    public static Task CreateDirectoryAsync(string uri, CancellationToken ct = default)
    {
        var c = Require(uri);
        return For(c).CreateDirectoryAsync(c, RemotePath.ServerPath(uri), ct);
    }

    public static Task RenameAsync(string fromUri, string toUri, CancellationToken ct = default)
    {
        var c = Require(fromUri);
        return For(c).RenameAsync(c, RemotePath.ServerPath(fromUri), RemotePath.ServerPath(toUri), ct);
    }

    /// <summary>Dowiązanie symboliczne na serwerze (tylko SFTP); oba adresy na tym samym serwerze.</summary>
    public static Task CreateLinkAsync(string targetUri, string linkUri, CancellationToken ct = default)
    {
        var c = Require(linkUri);
        return For(c).CreateLinkAsync(c, RemotePath.ServerPath(targetUri), RemotePath.ServerPath(linkUri), ct);
    }

    /// <summary>Usuwa trwale plik albo folder z całą zawartością (dowiązań nie zagłębia - usuwa samo dowiązanie).</summary>
    public static Task DeleteAsync(string uri, CancellationToken ct = default)
    {
        var c = Require(uri);
        return For(c).DeleteAsync(c, RemotePath.ServerPath(uri), ct);
    }

    public static async Task DownloadAsync(string uri, Stream output, IProgress<ulong>? progress, CancellationToken ct = default)
    {
        var c = Require(uri);
        var p = ThrottledProgress.Wrap(progress);
        using var busy = Busy(c);
        await For(c).DownloadAsync(c, RemotePath.ServerPath(uri), output, p, ct).ConfigureAwait(false);
        p?.Flush();
    }

    /// <summary>
    /// Nieudane wysyłanie, po którym pod docelową nazwą nic się nie zmieniło (plik tymczasowy, odmowa nadpisania) -
    /// nie ma po czym sprzątać i nie ma czego zgłaszać jako niekompletne.
    /// </summary>
    internal static T Untouched<T>(T ex) where T : Exception
    {
        ex.Data[UntouchedMark] = true;
        return ex;
    }

    internal static bool IsUntouched(Exception ex) => ex.Data.Contains(UntouchedMark);

    const string UntouchedMark = "e3k.untouched";

    /// <summary>
    /// Nazwa pliku tymczasowego obok celu (wysyłanie przez SFTP, FTP i WebDAV): dopiero cały plik dostaje właściwą nazwę.
    /// Przy długich nazwach sama losowa, żeby zmieścić się w limicie serwera.
    /// </summary>
    internal static string PartName(string path)
    {
        var random = Guid.NewGuid().ToString("N")[..8];
        int slash = path.LastIndexOf('/');
        return System.Text.Encoding.UTF8.GetByteCount(path[(slash + 1)..]) > 125 // 143 to najniższy limit nazw (eCryptfs)
            ? path[..(slash + 1)] + ".e3k-" + random + FileCopy.PartSuffix
            : path + "." + random + FileCopy.PartSuffix;
    }

    public static async Task UploadAsync(Stream input, string uri, bool overwrite, IProgress<ulong>? progress, CancellationToken ct = default)
    {
        var c = Require(uri);
        var p = ThrottledProgress.Wrap(progress);
        using var busy = Busy(c);
        await For(c).UploadAsync(c, input, RemotePath.ServerPath(uri), overwrite, p, ct).ConfigureAwait(false);
        p?.Flush();
    }

    // Trwające przesyłanie plików (na połączenie): automatyczna blokada bazy hostów nie przerywa kopiowania.
    static readonly Dictionary<string, int> _busy = new();

    /// <summary>Czy trwa jakiekolwiek pobieranie albo wysyłanie.</summary>
    public static bool AnyTransferRunning
    {
        get { lock (_busy) return _busy.Count > 0; }
    }

    /// <summary>Czy przez to połączenie idzie teraz pobieranie albo wysyłanie.</summary>
    public static bool IsBusy(RemoteConnection c)
    {
        lock (_busy) return _busy.ContainsKey(c.Id);
    }

    static IDisposable Busy(RemoteConnection c)
    {
        lock (_busy) _busy[c.Id] = _busy.GetValueOrDefault(c.Id) + 1;
        return new BusyMark(c.Id);
    }

    sealed class BusyMark(string id) : IDisposable
    {
        int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 1) return;
            lock (_busy)
            {
                if (_busy.GetValueOrDefault(id) <= 1) _busy.Remove(id);
                else _busy[id]--;
            }
        }
    }

    /// <summary>
    /// Postęp najwyżej 10 razy na sekundę. Biblioteki zgłaszają go po każdym kawałku (32 KB), a każde zgłoszenie
    /// idzie do wątku UI: przy pliku 7 GB to setki tysięcy odświeżeń i zablokowane okno. Wartość jest narastająca,
    /// więc pominięte zgłoszenia nic nie gubią; ostatnią wysyła <see cref="Flush"/>.
    /// </summary>
    sealed class ThrottledProgress(IProgress<ulong> inner) : IProgress<ulong>
    {
        readonly object _lock = new();
        long _lastTick;
        bool _started; // pierwsze zgłoszenie zawsze przechodzi (bez odejmowania od wartości granicznej)
        ulong _value;
        bool _pending;

        public static ThrottledProgress? Wrap(IProgress<ulong>? p) => p == null ? null : new ThrottledProgress(p);

        public void Report(ulong value)
        {
            lock (_lock)
            {
                _value = value;
                long now = Environment.TickCount64;
                if (_started && now - _lastTick < 100)
                {
                    _pending = true;
                    return;
                }
                _started = true;
                _lastTick = now;
                _pending = false;
            }
            inner.Report(value);
        }

        public void Flush()
        {
            ulong v;
            lock (_lock)
            {
                if (!_pending) return;
                _pending = false;
                v = _value;
            }
            inner.Report(v);
        }
    }

    public static Task SetModifiedAsync(string uri, DateTime modifiedUtc, CancellationToken ct = default)
    {
        var c = Require(uri);
        return For(c).SetModifiedAsync(c, RemotePath.ServerPath(uri), modifiedUtc, ct);
    }

    /// <summary>
    /// Czy serwer podaje dokładne daty i pozwala je ustawić (SFTP tak; FTP tylko z MLSD i MFMT; WebDAV - gdy próba
    /// zmiany daty folderu <paramref name="uri"/> się uda, np. Nextcloud).
    /// </summary>
    public static Task<bool> PreservesTimesAsync(string uri, CancellationToken ct = default)
    {
        var c = Require(uri);
        if (For(c) is WebDavProvider dav) return dav.PreservesTimesAsync(c, RemotePath.ServerPath(uri), ct);
        return For(c).PreservesTimesAsync(c, ct);
    }
}
