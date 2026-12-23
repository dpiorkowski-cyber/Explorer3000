using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Xml.Linq;
using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>
/// WebDAV (Nextcloud, ownCloud, Synology, Hetzner Storage Box, Apache mod_dav…) na własnym HttpClient, bez dodatkowej
/// biblioteki (decyzja D10 fazy 1.5): PROPFIND (lista, właściwości), GET, PUT, DELETE, MKCOL, MOVE, PROPPATCH (data).
/// Wysyłanie nie idzie wprost pod docelową nazwę - patrz <see cref="UploadAsync"/>.
/// Ścieżka serwera to ścieżka adresu URL (odkodowana; kodujemy ją przy każdym zapytaniu), np. Nextcloud
/// <c>/remote.php/dav/files/jan/Dokumenty</c>.
/// <para>
/// Hasło: po HTTPS Basic wysyłany od razu z każdym zapytaniem (bez dodatkowej rundy 401). Po zwykłym HTTP najpierw Digest
/// (hasło nie idzie jawnym tekstem); Basic po HTTP tylko do serwera w sieci lokalnej (D16, jak zwykły FTP - z ostrzeżeniem
/// w oknie sposobu połączenia), serwer z internetu, który po HTTP chce Basic, dostaje odmowę z wyjaśnieniem.
/// </para>
/// <para>
/// Certyfikat jak przy FTPS: zaufany przez system przechodzi bez pytań, inny - pytanie z odciskiem SHA-256 i zapamiętanie
/// go w połączeniu, zmieniony zapamiętany blokuje połączenie. Pytanie nigdy nie pada wewnątrz wywołania zwrotnego TLS:
/// certyfikat odrzucamy, pytamy bez pośpiechu i wysyłamy zapytanie od nowa. Pierwsze zapytanie (sprawdzenie certyfikatu)
/// idzie bez hasła - pytanie o certyfikat jest przed pytaniem o hasło, a hasło nigdy nie trafia do niesprawdzonego serwera.
/// </para>
/// <para>
/// Daty: WebDAV nie ma jednego sposobu ich ustawiania. Próbujemy (raz na połączenie) kolejno: <c>DAV:lastmodified</c>
/// (Nextcloud, ownCloud), <c>DAV:getlastmodified</c> i <c>Win32LastModifiedTime</c> (IIS, WsgiDAV) i sprawdzamy, czy data
/// naprawdę się zmieniła. Serwer bez żadnego (np. Apache mod_dav) - synchronizacja porównuje wtedy tylko rozmiar.
/// </para>
/// </summary>
internal sealed class WebDavProvider : IRemoteProvider
{
    public static readonly WebDavProvider Instance = new();

    /// <summary>Limit czasu zapytań bez przesyłania treści (lista, właściwości, folder, przeniesienie).</summary>
    static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(60);

    /// <summary>Wynik sprawdzenia certyfikatu w wywołaniu zwrotnym TLS (bez pytań - te dopiero po przerwaniu).</summary>
    sealed class CertCheck
    {
        public volatile CertificateQuestion? Unknown;
        public volatile string? Changed;
    }

    sealed class Session(RemoteConnection c)
    {
        public readonly RemoteConnection Connection = c;
        public readonly SemaphoreSlim Gate = new(1, 1);
        public readonly CertCheck Check = new();
        public HttpClient? Http;
        public AuthenticationHeaderValue? Basic; // HTTPS z hasłem: nagłówek wysyłany od razu
        public string? Secret; // hasło, które zadziałało (tylko w pamięci)
        public volatile bool LoggedIn;
        public bool Closed;
        public int? TimeMode; // sposób ustawiania daty: null = nie sprawdzono, -1 = żaden
        /// <summary>Folder → czy wysyłać przez plik tymczasowy (serwer pozwala w nim przenosić i usuwać).</summary>
        public readonly ConcurrentDictionary<string, bool> MoveWorks = new(StringComparer.Ordinal);
        public string? NextcloudUser; // z „current-user-principal” (stary adres /remote.php/webdav)
    }

    readonly ConcurrentDictionary<string, Session> _sessions = new();

    static bool Https(RemoteConnection c) => c.Protocol == RemoteProtocol.WebDav;

    /// <summary>Hasło, które zadziałało w bieżącej sesji (tylko w pamięci) - dla „Podłącz jako dysk”.</summary>
    internal string? SecretOf(RemoteConnection c) => _sessions.TryGetValue(c.Id, out var s) && s.LoggedIn ? s.Secret : null;

    // =====================================================================
    // Adresy
    // =====================================================================

    static string HostPart(string host) => host.Contains(':') && !host.StartsWith('[') ? "[" + host + "]" : host;

    /// <summary>Pełny adres URL ścieżki serwera; każdy człon zakodowany (spacje, polskie znaki, #, %).</summary>
    internal static Uri UrlOf(RemoteConnection c, string path, bool collection = false)
    {
        var parts = RemotePath.Clean(path).Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.EscapeDataString);
        var p = "/" + string.Join('/', parts);
        if (collection && !p.EndsWith('/')) p += "/";
        return new Uri($"{(Https(c) ? "https" : "http")}://{HostPart(c.Host)}:{c.Port}{p}");
    }

    /// <summary>Ścieżka z <c>href</c> odpowiedzi (adres pełny albo bezwzględny, zakodowany) - odkodowana i znormalizowana.</summary>
    internal static string PathOfHref(string href)
    {
        href = href.Trim();
        if (Uri.TryCreate(href, UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https")) href = u.AbsolutePath;
        string decoded;
        try { decoded = Uri.UnescapeDataString(href); }
        catch { decoded = href; }
        return RemotePath.Clean(decoded);
    }

    static string Join(string dir, string name) => RemotePath.Clean(dir.TrimEnd('/') + "/" + name);

    // =====================================================================
    // Sesja, certyfikat, logowanie
    // =====================================================================

    HttpClient CreateClient(Session s, ICredentials? digest)
    {
        var c = s.Connection;
        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(20),
            AllowAutoRedirect = false, // przekierowania sami (z hasłem tylko na ten sam serwer)
            AutomaticDecompression = DecompressionMethods.None,
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(1),
            MaxConnectionsPerServer = 4,
            UseCookies = false,
            Credentials = digest,
            PreAuthenticate = digest != null,
        };
        if (Https(c))
        {
            handler.SslOptions = new SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = (_, cert, chain, errors) => Validate(s, cert, chain, errors),
            };
        }
        return new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
    }

    static bool Validate(Session s, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors)
    {
        var c = s.Connection;
        if (certificate == null) return false;
        using var cert = new X509Certificate2(certificate);
        var fp = FtpProvider.Fingerprint(cert);
        if (c.CertificateSha256 != null)
        {
            bool same = string.Equals(c.CertificateSha256, fp, StringComparison.OrdinalIgnoreCase);
            if (!same) s.Check.Changed = fp;
            return same;
        }
        if (errors == SslPolicyErrors.None) return true;
        s.Check.Unknown = new CertificateQuestion(c, fp, cert.Subject, cert.Issuer, cert.NotBefore, cert.NotAfter, FtpProvider.Problem(errors, chain));
        return false;
    }

    void AskCertificate(RemoteConnection c, CertificateQuestion q)
    {
        if (Remote.ConfirmCertificate?.Invoke(q) != true) throw new RemoteCancelledException();
        c.CertificateSha256 = q.Sha256;
        Remote.ConnectionChanged?.Invoke(c);
    }

    Session SessionOf(RemoteConnection c)
    {
        var s = _sessions.GetOrAdd(c.Id, _ => new Session(c));
        // Edycja hosta podmienia obiekt połączenia (to samo Id): sesja ze starym - od nowa.
        if (!ReferenceEquals(s.Connection, c) && !s.LoggedIn)
        {
            var fresh = new Session(c);
            if (_sessions.TryUpdate(c.Id, fresh, s)) s = fresh;
        }
        return s;
    }

    /// <summary>Zalogowana sesja: przy pierwszym użyciu sprawdzenie certyfikatu, hasło (z pamięci, magazynu albo pytania) i próba.</summary>
    async Task<Session> ReadyAsync(RemoteConnection c, string path, CancellationToken ct)
    {
        var s = SessionOf(c);
        if (s.LoggedIn && s.Http != null) return s;
        await s.Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (s.LoggedIn && s.Http != null) return s;
            await LoginAsync(s, path, ct).ConfigureAwait(false);
            return s;
        }
        finally
        {
            s.Gate.Release();
        }
    }

    /// <summary>
    /// Zapytanie z obsługą certyfikatu (pytanie i powtórzenie), przekierowań na ten sam serwer i błędów sieci.
    /// <paramref name="make"/> tworzy zapytanie od nowa przy każdej próbie (treść PUT przewija się sama).
    /// </summary>
    async Task<HttpResponseMessage> SendRawAsync(Session s, HttpClient http, Func<Uri, HttpRequestMessage> make, Uri url, bool withAuth,
        HttpCompletionOption option, bool timeout, CancellationToken ct)
    {
        var c = s.Connection;
        for (int attempt = 0; ; attempt++)
        {
            s.Check.Unknown = null;
            s.Check.Changed = null;
            using var req = make(url);
            if (withAuth && s.Basic != null) req.Headers.Authorization = s.Basic;
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            if (timeout) limit.CancelAfter(RequestTimeout);
            HttpResponseMessage resp;
            try
            {
                resp = await http.SendAsync(req, option, limit.Token).ConfigureAwait(false);
            }
            catch (Exception) when (s.Check.Changed is { } changed)
            {
                throw new CertificateChangedException(c, c.CertificateSha256 ?? "", changed);
            }
            catch (Exception) when (s.Check.Unknown is { } q && attempt < 2)
            {
                AskCertificate(c, q);
                continue;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException ex)
            {
                throw new IOException(L.T($"Serwer {c.Host} nie odpowiada (minął limit czasu)."), ex);
            }
            catch (HttpRequestException ex)
            {
                throw new IOException(L.T($"Brak połączenia z serwerem {c.Host}:{c.Port}: {ex.Message}"), ex);
            }
            // Przekierowanie (np. folder bez końcowego ukośnika) - tylko na ten sam serwer, bo idzie z hasłem.
            if ((int)resp.StatusCode is 301 or 302 or 307 or 308 && resp.Headers.Location is { } loc && attempt < 3)
            {
                var next = loc.IsAbsoluteUri ? loc : new Uri(url, loc);
                // Sam dopisany ukośnik, ale pod inną nazwą serwera (np. ServerName w Apache): ta sama ścieżka u nas.
                if (next.AbsolutePath == url.AbsolutePath + "/") next = new Uri(url, url.AbsolutePath + "/");
                if (next.Scheme == url.Scheme && string.Equals(next.Host, url.Host, StringComparison.OrdinalIgnoreCase) && next.Port == url.Port)
                {
                    resp.Dispose();
                    url = next;
                    continue;
                }
            }
            return resp;
        }
    }

    async Task LoginAsync(Session s, string path, CancellationToken ct)
    {
        var c = s.Connection;
        if (s.Closed) throw new RemoteCancelledException();
        var probePath = !string.IsNullOrWhiteSpace(c.StartPath) ? c.StartPath : path;
        var url = UrlOf(c, probePath);

        // 1. Bez hasła: certyfikat (pytanie przed pytaniem o hasło) i jakie logowanie serwer proponuje.
        HttpStatusCode first;
        string[] schemes;
        using (var bare = CreateClient(s, null))
        {
            HttpResponseMessage r;
            try
            {
                r = await SendRawAsync(s, bare, u => Propfind(u, 0), url, withAuth: false, HttpCompletionOption.ResponseHeadersRead, timeout: true, ct).ConfigureAwait(false);
            }
            catch (IOException ex)
            {
                // Błąd sieci: sprawdź, co naprawdę jest na porcie (zamknięty, inna usługa…).
                if (await RemoteProbe.ExplainAsync(c, ex, ct).ConfigureAwait(false) is { } better) throw better;
                throw;
            }
            using (r)
            {
                first = r.StatusCode;
                schemes = r.Headers.WwwAuthenticate.Select(h => h.Scheme).ToArray();
            }
        }

        bool anonymous = c.Auth == RemoteAuth.Anonymous;
        bool needsLogin = first == HttpStatusCode.Unauthorized;
        if (anonymous || !needsLogin)
        {
            // Serwer nie chce hasła (folder publiczny) albo logowanie anonimowe.
            if (anonymous && needsLogin)
                throw new InvalidOperationException(L.T($"Serwer {c.Host} wymaga logowania - nie pozwala wejść anonimowo."));
            s.Basic = null;
            s.Http?.Dispose();
            s.Http = CreateClient(s, null);
            s.LoggedIn = true;
            return;
        }
        bool digest = schemes.Any(x => x.Equals("Digest", StringComparison.OrdinalIgnoreCase));
        bool basic = schemes.Any(x => x.Equals("Basic", StringComparison.OrdinalIgnoreCase));
        if (schemes.Length == 0) basic = true; // 401 bez wyzwania: zwyczajowo Basic
        // Basic po zwykłym HTTP (hasło jawnym tekstem) tylko w sieci lokalnej (D16), i tylko gdy serwer nie umie Digest.
        bool plainBasic = !Https(c) && !digest && basic && await WebDavHints.IsLanHostAsync(c.Host, ct).ConfigureAwait(false);
        if (!Https(c) && !digest && !plainBasic)
            throw new InvalidOperationException(
                L.T($"Serwer {c.Host} po zwykłym HTTP przyjmuje hasło tylko jawnym tekstem (Basic), a nie jest w sieci lokalnej - program nie wyśle tak hasła przez internet.") + "\n\n" +
                L.T("Użyj WebDAV po HTTPS (szyfrowane) albo włącz na serwerze logowanie Digest."));
        if (Https(c) && !basic && !digest && schemes.Length > 0)
            throw new InvalidOperationException(L.T($"Serwer {c.Host} chce logowania, którego program nie obsługuje: {string.Join(", ", schemes)}."));

        // 2. Hasło: z pamięci sesji, z magazynu, a po odrzuceniu - pytanie (jak przy FTP).
        var secrets = Remote.Secrets;
        string? error = null;
        bool fromStore = true;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            var secret = s.Secret ?? (fromStore ? secrets?.Get(c.CredentialTarget) : null);
            bool remember = false;
            if (secret == null)
            {
                var answer = Remote.AskSecret?.Invoke(new SecretQuestion(c, false, error));
                if (answer == null) throw new RemoteCancelledException();
                secret = answer.Secret;
                remember = answer.Remember;
            }
            var cred = new NetworkCredential(c.User, secret);
            HttpClient http;
            if ((Https(c) && basic) || plainBasic)
            {
                s.Basic = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{c.User}:{secret}")));
                http = CreateClient(s, null);
            }
            else
            {
                // Digest liczy .NET (wyzwanie serwera, nonce); Basic po HTTP tylko powyżej (sieć lokalna) - cache ma tylko Digest.
                s.Basic = null;
                var cache = new CredentialCache { { new Uri(url.GetLeftPart(UriPartial.Authority)), "Digest", cred } };
                http = CreateClient(s, cache);
            }
            HttpStatusCode status;
            try
            {
                using var r = await SendRawAsync(s, http, u => Propfind(u, 0), url, withAuth: true, HttpCompletionOption.ResponseHeadersRead, timeout: true, ct).ConfigureAwait(false);
                status = r.StatusCode;
            }
            catch
            {
                http.Dispose();
                throw;
            }
            if (status == HttpStatusCode.Unauthorized)
            {
                http.Dispose();
                // Zapamiętane hasło przestało pasować: usuwamy je i pytamy.
                if (s.Secret == secret) s.Secret = null;
                else if (fromStore && secrets?.Get(c.CredentialTarget) != null) secrets.Delete(c.CredentialTarget);
                fromStore = false;
                error = L.T($"Serwer odrzucił hasło ({c.Host}:{c.Port}). Spróbuj jeszcze raz.");
                continue;
            }
            // Inne odpowiedzi (np. 404 dla nieistniejącego folderu) oznaczają, że hasło przeszło - folder oceni operacja.
            if (remember)
            {
                try { secrets?.Set(c.CredentialTarget, c.User, secret); } catch { }
            }
            s.Secret = secret;
            s.Http?.Dispose();
            s.Http = http;
            s.LoggedIn = true;
            return;
        }
        throw new InvalidOperationException(error ?? L.T("Nie udało się zalogować."));
    }

    /// <summary>Zapytanie w zalogowanej sesji. 401 w trakcie (np. zmienione hasło) zamyka sesję - kolejna operacja zaloguje od nowa.</summary>
    async Task<HttpResponseMessage> SendAsync(RemoteConnection c, string path, Func<Uri, HttpRequestMessage> make, Uri url, CancellationToken ct,
        HttpCompletionOption option = HttpCompletionOption.ResponseContentRead, bool timeout = true)
    {
        var s = await ReadyAsync(c, path, ct).ConfigureAwait(false);
        var http = s.Http ?? throw new RemoteCancelledException();
        HttpResponseMessage resp;
        try
        {
            resp = await SendRawAsync(s, http, make, url, withAuth: true, option, timeout, ct).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            throw new RemoteCancelledException(); // rozłączono w trakcie
        }
        if (resp.StatusCode == HttpStatusCode.Unauthorized)
        {
            s.LoggedIn = false;
            s.Secret = null;
        }
        return resp;
    }

    static HttpRequestMessage Propfind(Uri url, int depth)
    {
        var req = new HttpRequestMessage(new HttpMethod("PROPFIND"), url)
        {
            Content = new StringContent(PropfindBody, Encoding.UTF8, "application/xml"),
        };
        req.Headers.Add("Depth", depth.ToString(CultureInfo.InvariantCulture));
        return req;
    }

    const string PropfindBody = "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
        "<d:propfind xmlns:d=\"DAV:\"><d:prop><d:resourcetype/><d:getcontentlength/><d:getlastmodified/></d:prop></d:propfind>";

    /// <summary>Błąd HTTP po polsku (zrozumiały komunikat zamiast samego kodu).</summary>
    static Exception Error(RemoteConnection c, HttpResponseMessage r, string path) => Error(c, (int)r.StatusCode, r.ReasonPhrase, path);

    static Exception Error(RemoteConnection c, int status, string? reason, string path) => status switch
    {
        401 => new UnauthorizedAccessException(L.T($"Serwer {c.Host} odrzucił logowanie (401). Sprawdź użytkownika i hasło.")),
        403 => new UnauthorizedAccessException(L.T($"Brak uprawnień do {path} na serwerze (403).")),
        404 => new FileNotFoundException(L.T($"Nie ma na serwerze: {path}")),
        405 => new IOException(L.T($"Serwer nie pozwala na tę operację: {path} (405). Sprawdź, czy ścieżka wskazuje folder WebDAV.")),
        409 => new IOException(L.T($"Nie ma folderu nadrzędnego dla {path} (409).")),
        412 => new IOException(L.T($"Już istnieje na serwerze: {path}")),
        413 => new IOException(L.T($"Plik jest za duży dla serwera: {path} (413).")),
        423 => new IOException(L.T($"Plik jest zablokowany na serwerze (423), np. otwarty przez kogoś innego: {path}")),
        507 => new IOException(L.T($"Brak miejsca na serwerze {c.Host} (507).")),
        _ => new IOException(L.T($"Serwer {c.Host} zwrócił błąd {status} {reason}: {path}")),
    };

    // =====================================================================
    // IRemoteProvider
    // =====================================================================

    public async Task ConnectAsync(RemoteConnection c, CancellationToken ct) =>
        await ReadyAsync(c, string.IsNullOrWhiteSpace(c.StartPath) ? "/" : c.StartPath, ct).ConfigureAwait(false);

    public void Disconnect(RemoteConnection c)
    {
        if (!_sessions.TryRemove(c.Id, out var s)) return;
        s.Closed = true;
        s.LoggedIn = false;
        s.Secret = null;
        s.Basic = null;
        try { s.Http?.Dispose(); } catch { }
    }

    public bool IsConnected(RemoteConnection c) => _sessions.TryGetValue(c.Id, out var s) && s.LoggedIn;

    /// <summary>WebDAV nie ma katalogu domowego: korzeń serwera (folder startowy hosta ustawia ścieżkę, np. Nextcloud).</summary>
    public Task<string> HomePathAsync(RemoteConnection c, CancellationToken ct) => Task.FromResult("/");

    /// <summary>Wpisy odpowiedzi PROPFIND (ścieżka odkodowana, folder, rozmiar, data UTC).</summary>
    /// <param name="Sized">Serwer podał rozmiar (bez tego <paramref name="Length"/> = 0 niczego nie znaczy).</param>
    internal sealed record DavItem(string Path, bool IsDirectory, long Length, DateTime ModifiedUtc, bool Sized = true);

    internal static List<DavItem> ParseMultistatus(Stream xml)
    {
        XNamespace d = "DAV:";
        var doc = XDocument.Load(xml);
        var list = new List<DavItem>();
        foreach (var resp in doc.Descendants(d + "response"))
        {
            var href = resp.Element(d + "href")?.Value;
            if (string.IsNullOrWhiteSpace(href)) continue;
            // Właściwości z propstat o statusie 200 (inne - np. 404 dla brakującej właściwości - pomijamy).
            var props = resp.Elements(d + "propstat")
                .Where(ps => ps.Element(d + "status")?.Value is not { } st || st.Contains(" 200", StringComparison.Ordinal))
                .SelectMany(ps => ps.Elements(d + "prop").Elements()).ToList();
            bool dir = props.Where(p => p.Name == d + "resourcetype").Any(p => p.Element(d + "collection") != null);
            long len = 0;
            bool sized = props.FirstOrDefault(p => p.Name == d + "getcontentlength") is { } l
                         && long.TryParse(l.Value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out len);
            var modified = DateTime.MinValue;
            if (props.FirstOrDefault(p => p.Name == d + "getlastmodified") is { } m
                && DateTimeOffset.TryParse(m.Value.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto))
                modified = dto.UtcDateTime;
            list.Add(new DavItem(PathOfHref(href), dir, dir ? 0 : Math.Max(0, len), modified, sized));
        }
        return list;
    }

    static DateTime Local(DateTime utc) =>
        utc == DateTime.MinValue ? DateTime.MinValue : DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime();

    static string NotWebDav(RemoteConnection c, string path) =>
        L.T($"Pod adresem {UrlOf(c, path)} serwer nie odpowiada jak WebDAV. Sprawdź ścieżkę w hoście (np. Nextcloud: /remote.php/dav/files/użytkownik).");

    /// <summary>PROPFIND i odczyt multistatus; 404 = null.</summary>
    async Task<List<DavItem>?> PropfindAsync(RemoteConnection c, string path, int depth, CancellationToken ct)
    {
        path = RemotePath.Clean(path);
        using var r = await SendAsync(c, path, u => Propfind(u, depth), UrlOf(c, path, collection: depth > 0), ct, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        if (r.StatusCode == HttpStatusCode.NotFound) return null;
        if ((int)r.StatusCode != 207)
        {
            if (r.StatusCode == HttpStatusCode.OK) throw new IOException(NotWebDav(c, path)); // zwykła strona WWW zamiast WebDAV
            throw Error(c, r, path);
        }
        await using var body = await r.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        try
        {
            // XDocument.Load czyta synchronicznie: najpierw całość do pamięci (bez blokowania wątku na sieci).
            using var mem = new MemoryStream();
            await body.CopyToAsync(mem, ct).ConfigureAwait(false);
            mem.Position = 0;
            return ParseMultistatus(mem);
        }
        catch (System.Xml.XmlException)
        {
            throw new IOException(NotWebDav(c, path));
        }
    }

    public async Task<List<RemoteEntry>> ListAsync(RemoteConnection c, string path, CancellationToken ct)
    {
        path = RemotePath.Clean(path);
        var items = await PropfindAsync(c, path, 1, ct).ConfigureAwait(false)
                    ?? throw new FileNotFoundException(L.T($"Nie ma na serwerze: {path}"));
        var self = items.FirstOrDefault(i => string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase));
        if (self != null && !self.IsDirectory) throw new IOException(L.T($"To nie jest folder: {path}"));
        var list = new List<RemoteEntry>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var i in items)
        {
            if (string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase) || i.Path == "/") continue;
            var name = i.Path[(i.Path.LastIndexOf('/') + 1)..];
            if (name.Length == 0 || !seen.Add(name)) continue;
            list.Add(new RemoteEntry(name, Join(path, name), i.IsDirectory, false, i.Length, Local(i.ModifiedUtc), 0));
        }
        return list;
    }

    public async Task<RemoteEntry?> StatAsync(RemoteConnection c, string path, CancellationToken ct)
    {
        path = RemotePath.Clean(path);
        var items = await PropfindAsync(c, path, 0, ct).ConfigureAwait(false);
        if (items == null || items.Count == 0) return null;
        var i = items.FirstOrDefault(x => string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase)) ?? items[0];
        var name = path == "/" ? "/" : path[(path.LastIndexOf('/') + 1)..];
        return new RemoteEntry(name, path, i.IsDirectory || path == "/", false, i.Length, Local(i.ModifiedUtc), 0);
    }

    public async Task<bool> ExistsAsync(RemoteConnection c, string path, CancellationToken ct) =>
        await StatAsync(c, path, ct).ConfigureAwait(false) != null;

    public async Task CreateDirectoryAsync(RemoteConnection c, string path, CancellationToken ct)
    {
        path = RemotePath.Clean(path);
        using var r = await SendAsync(c, path, u => new HttpRequestMessage(new HttpMethod("MKCOL"), u), UrlOf(c, path, collection: true), ct).ConfigureAwait(false);
        if (r.IsSuccessStatusCode) return;
        // 405 przy MKCOL: pod tą nazwą już coś jest.
        if (r.StatusCode == HttpStatusCode.MethodNotAllowed) throw new IOException(L.T($"Folder już istnieje: {path}"));
        throw Error(c, r, path);
    }

    public async Task RenameAsync(RemoteConnection c, string from, string to, CancellationToken ct)
    {
        from = RemotePath.Clean(from);
        to = RemotePath.Clean(to);
        // Folder: adresy z ukośnikiem na końcu (część serwerów inaczej przekierowuje albo odmawia).
        var e = await StatAsync(c, from, ct).ConfigureAwait(false) ?? throw new FileNotFoundException(L.T($"Nie ma na serwerze: {from}"));
        var dest = UrlOf(c, to, e.IsDirectory);
        using var r = await SendAsync(c, from, u =>
        {
            var req = new HttpRequestMessage(new HttpMethod("MOVE"), u);
            req.Headers.Add("Destination", dest.AbsoluteUri);
            req.Headers.Add("Overwrite", "F"); // jak SFTP: zmiana nazwy nie nadpisuje istniejącego
            return req;
        }, UrlOf(c, from, e.IsDirectory), ct).ConfigureAwait(false);
        // 207: folder przeniesiony tylko częściowo - to błąd, choć kod jest z zakresu „udane”.
        if ((int)r.StatusCode == 207) throw new IOException(L.T($"Nie udało się przenieść wszystkiego: {from}"));
        if (r.IsSuccessStatusCode) return;
        if (r.StatusCode == HttpStatusCode.PreconditionFailed) throw new IOException(L.T($"Już istnieje na serwerze: {to}"));
        throw Error(c, r, from);
    }

    /// <summary>DELETE usuwa folder razem z zawartością (RFC 4918) - jedno zapytanie.</summary>
    public async Task DeleteAsync(RemoteConnection c, string path, CancellationToken ct)
    {
        path = RemotePath.Clean(path);
        if (path == "/") throw new IOException(L.T("Nie można usunąć korzenia serwera."));
        var e = await StatAsync(c, path, ct).ConfigureAwait(false) ?? throw new FileNotFoundException(L.T($"Nie ma na serwerze: {path}"));
        using var r = await SendAsync(c, path, u => new HttpRequestMessage(HttpMethod.Delete, u), UrlOf(c, path, e.IsDirectory), ct).ConfigureAwait(false);
        // 207 przy DELETE: części nie udało się usunąć (np. brak uprawnień do pliku w środku). Sprawdzane przed
        // IsSuccessStatusCode, bo 207 też się w nim mieści.
        if ((int)r.StatusCode == 207) throw new IOException(L.T($"Nie udało się usunąć wszystkiego: {path}"));
        if (r.IsSuccessStatusCode) return;
        throw Error(c, r, path);
    }

    public async Task DownloadAsync(RemoteConnection c, string path, Stream output, IProgress<ulong>? progress, CancellationToken ct)
    {
        path = RemotePath.Clean(path);
        using var r = await SendAsync(c, path, u => new HttpRequestMessage(HttpMethod.Get, u), UrlOf(c, path), ct,
            HttpCompletionOption.ResponseHeadersRead, timeout: false).ConfigureAwait(false);
        if (r.StatusCode != HttpStatusCode.OK) throw Error(c, r, path);
        await using var body = await r.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var buffer = new byte[128 * 1024];
        ulong total = 0;
        try
        {
            int n;
            while ((n = await ReadWithIdleLimit(body, buffer, ct).ConfigureAwait(false)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                total += (ulong)n;
                progress?.Report(total);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException && !ct.IsCancellationRequested)
        {
            throw new IOException(L.T($"Pobieranie {path} przerwane: {ex.Message}"), ex);
        }
        long? expected = r.Content.Headers.ContentLength;
        // Bez długości i bez „chunked” końcem jest zamknięcie połączenia: urwane wygląda jak całe - pytamy o rozmiar.
        if (expected == null && r.Headers.TransferEncodingChunked != true
            && (await PropfindAsync(c, path, 0, ct).ConfigureAwait(false))?.FirstOrDefault() is { Sized: true } item && (ulong)item.Length > total)
            expected = item.Length;
        if (expected is long all && (ulong)all != total)
            throw new IOException(L.T($"Pobieranie {path} przerwane: {total} z {all} B."));
    }

    /// <summary>Odczyt z limitem bezczynności (serwer, który przestał wysyłać, nie zawiesza kopiowania na zawsze).</summary>
    static async Task<int> ReadWithIdleLimit(Stream s, byte[] buffer, CancellationToken ct)
    {
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
        idle.CancelAfter(RequestTimeout);
        try
        {
            return await s.ReadAsync(buffer, idle.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new IOException(L.T("serwer przestał wysyłać dane (minął limit czasu)"));
        }
    }

    /// <summary>Treść PUT z pliku: strumieniowo, z postępem; przy powtórzeniu (np. po pytaniu o certyfikat) od początku.</summary>
    /// <param name="_start">Skąd zaczyna się treść: stała dla wszystkich prób tego wysłania (przekierowanie,
    /// pytanie o certyfikat) - ponowione zapytanie bierze nową treść, gdy strumień jest już przeczytany.</param>
    /// <param name="_length">Długość kawałka; null = do końca strumienia.</param>
    /// <param name="done">Bajty wysłane we wcześniejszych kawałkach (postęp).</param>
    sealed class UploadContent(Stream input, long _start, IProgress<ulong>? progress, long? _length = null, long done = 0) : HttpContent
    {
        public long Sent { get; private set; }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken ct)
        {
            if (input.CanSeek && input.Position != _start) input.Position = _start;
            var buffer = new byte[128 * 1024];
            long total = 0;
            int n;
            while ((_length is not { } all || total < all)
                   && (n = await input.ReadAsync(_length is { } l ? buffer.AsMemory(0, (int)Math.Min(buffer.Length, l - total)) : buffer, ct).ConfigureAwait(false)) > 0)
            {
                await stream.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                total += n;
                Sent = total;
                progress?.Report((ulong)(done + total));
            }
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override bool TryComputeLength(out long length)
        {
            // Z długością (nie „chunked”): część serwerów (nginx, starsze NAS-y) nie przyjmuje PUT bez Content-Length.
            if (_length != null || input.CanSeek)
            {
                length = _length ?? Math.Max(0, input.Length - _start);
                return true;
            }
            length = 0;
            return false;
        }
    }

    // =====================================================================
    // Wysyłanie
    // =====================================================================

    /// <summary>Limit przeniesienia po wysłaniu: serwer na zdalnym magazynie potrafi wtedy długo kopiować.</summary>
    static readonly TimeSpan MoveTimeout = TimeSpan.FromMinutes(30);

    /// <summary>
    /// Nie wprost pod docelową nazwę: część serwerów (Nextcloud, rclone serve…) zapisuje urwany PUT i niszczy tym
    /// poprzednią wersję. Plik idzie pod nazwę tymczasową obok celu i po sprawdzeniu rozmiaru dostaje właściwą (MOVE);
    /// do Nextcloud i ownCloud kawałkami (<see cref="NextcloudUploadAsync"/>). Wprost tylko tam, gdzie serwer nie pozwala
    /// przenosić albo usuwać (np. skrzynka „tylko wysyłanie”).
    /// </summary>
    public async Task UploadAsync(RemoteConnection c, Stream input, string path, bool overwrite, IProgress<ulong>? progress, CancellationToken ct)
    {
        path = RemotePath.Clean(path);
        var old = await StatAsync(c, path, ct).ConfigureAwait(false);
        if (old != null && !overwrite) throw Remote.Untouched(new IOException(L.T($"Plik już istnieje: {path}")));
        // MOVE z zastąpieniem usunąłby folder razem z zawartością.
        if (old is { IsDirectory: true }) throw Remote.Untouched(new IOException(L.T($"Pod tą nazwą jest folder: {path}")));
        long start = input.CanSeek ? input.Position : 0;
        // Synchronizacja sama wysyła pod nazwę tymczasową i sama zmienia nazwę.
        if (!path.EndsWith(Sync.SyncEngine.TempSuffix, StringComparison.OrdinalIgnoreCase))
        {
            if (input.CanSeek && await NextcloudUploadAsync(c, input, start, path, overwrite, progress, ct).ConfigureAwait(false)) return;
            if (await CanMoveAsync(c, path, ct).ConfigureAwait(false))
            {
                await UploadViaPartAsync(c, input, start, path, old != null, overwrite, progress, ct).ConfigureAwait(false);
                return;
            }
        }
        await UploadDirectAsync(c, input, start, path, overwrite, progress, ct).ConfigureAwait(false);
    }

    async Task<(int Status, string? Reason, long Sent)> PutAsync(RemoteConnection c, string path, Stream input, long start,
        bool onlyNew, IProgress<ulong>? progress, CancellationToken ct)
    {
        UploadContent? content = null;
        using var r = await SendAsync(c, path, u =>
        {
            var req = new HttpRequestMessage(HttpMethod.Put, u) { Content = content = new UploadContent(input, start, progress) };
            req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            if (onlyNew) req.Headers.IfNoneMatch.Add(EntityTagHeaderValue.Any); // serwer sam odmówi, gdy plik w międzyczasie powstał
            return req;
        }, UrlOf(c, path), ct, timeout: false).ConfigureAwait(false);
        return ((int)r.StatusCode, r.ReasonPhrase, content?.Sent ?? 0);
    }

    static bool Ok(int status) => status is >= 200 and < 300 and not 207;

    async Task UploadDirectAsync(RemoteConnection c, Stream input, long start, string path, bool overwrite, IProgress<ulong>? progress, CancellationToken ct)
    {
        var (status, reason, _) = await PutAsync(c, path, input, start, onlyNew: !overwrite, progress, ct).ConfigureAwait(false);
        if (status is >= 200 and < 300) return;
        if (status == 412) throw Remote.Untouched(new IOException(L.T($"Plik już istnieje: {path}")));
        throw Error(c, status, reason, path);
    }

    async Task UploadViaPartAsync(RemoteConnection c, Stream input, long start, string path, bool exists, bool overwrite,
        IProgress<ulong>? progress, CancellationToken ct)
    {
        var part = Remote.PartName(path);
        long expected = input.CanSeek ? input.Length - start : -1;
        int status;
        string? reason;
        DavItem? written = null;
        try
        {
            (status, reason, var sent) = await PutAsync(c, part, input, start, onlyNew: false, progress, ct).ConfigureAwait(false);
            if (expected < 0) expected = sent;
            if (Ok(status)) written = (await PropfindAsync(c, part, 0, ct).ConfigureAwait(false))?.FirstOrDefault();
            if (written is { Sized: true } && written.Length < expected)
                throw new IOException(L.T($"Serwer zapisał tylko {written.Length} z {expected} B: {path}"));
            ct.ThrowIfCancellationRequested();
        }
        catch (Exception ex)
        {
            await DeletePartAsync(c, part, interrupted: true).ConfigureAwait(false);
            Remote.Untouched(ex); // docelowego pliku nie dotknęliśmy
            throw;
        }
        if (written == null)
        {
            // Serwer nie utworzył pliku tymczasowego (nie wolno tworzyć w folderze, zabroniona nazwa), a sam cel bywa do
            // zapisania: wprost. Przy braku miejsca czy za dużym pliku starej wersji nie ruszamy.
            await DeletePartAsync(c, part).ConfigureAwait(false);
            if (!input.CanSeek || !(Ok(status) || status is 400 or 403 or 404 or 405 or 415 or 501))
                throw Remote.Untouched(Error(c, status, reason, path));
            input.Position = start;
            await UploadDirectAsync(c, input, start, path, overwrite, progress, ct).ConfigureAwait(false);
            return;
        }

        bool direct = false;
        try
        {
            (status, reason) = await MoveAsync(c, part, path, replace: exists).ConfigureAwait(false);
            if (status == 412 && !exists && overwrite && await StatAsync(c, path, ct).ConfigureAwait(false) is { IsDirectory: false })
            {
                exists = true; // pojawił się w międzyczasie, a zastąpić wolno
                (status, reason) = await MoveAsync(c, part, path, replace: true).ConfigureAwait(false);
            }
            if (Ok(status)) return;

            // Co naprawdę jest na serwerze: odpowiedź mogła się zgubić, a część serwerów najpierw usuwa cel.
            var left = await StatAsync(c, part, CancellationToken.None).ConfigureAwait(false);
            var target = await StatAsync(c, path, CancellationToken.None).ConfigureAwait(false);
            if (left == null && target is { IsDirectory: false } && target.Length == expected) return;
            var name = part[(part.LastIndexOf('/') + 1)..];
            if (exists && target == null && left != null)
            {
                if (Ok((await MoveAsync(c, part, path, replace: false).ConfigureAwait(false)).Status)) return;
                throw new IOException(L.T($"Serwer usunął poprzednią wersję, ale nie nadał nazwy nowej. Nowy plik jest w tym samym folderze jako {name} - zmień mu nazwę: {path}"));
            }
            // Bez odpowiedzi nie wiadomo, czy serwer jeszcze przenosi - niczego mu nie zabieramy.
            if (status == 0) throw new IOException(L.T($"Serwer nie potwierdził nadania nazwy. Sprawdź plik na serwerze (nowa wersja może być jako {name}): {path}"));
            await DeletePartAsync(c, part).ConfigureAwait(false);
            if (status == 412) throw new IOException(L.T($"Plik już istnieje: {path}"));
            if (!input.CanSeek || status is not (400 or 403 or 405 or 501 or 502)) throw Error(c, status, reason, path);
            // Serwer w ogóle nie przenosi (np. MOVE zablokowane albo zły adres za pośrednikiem HTTPS): jak dawniej, wprost.
            SessionOf(c).MoveWorks[FolderOf(path)] = false;
            direct = true;
        }
        catch (Exception ex)
        {
            Remote.Untouched(ex);
            throw;
        }
        if (!direct) return;
        input.Position = start;
        await UploadDirectAsync(c, input, start, path, overwrite, progress, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// MOVE po wysłaniu; status 0 = brak odpowiedzi. Bez przerywania: plik jest już cały na serwerze, a przerwane
    /// przeniesienie zostawiałoby nie wiadomo co.
    /// </summary>
    async Task<(int Status, string? Reason)> MoveAsync(RemoteConnection c, string from, string to, bool replace, params (string Name, string Value)[] headers)
    {
        using var limit = new CancellationTokenSource(MoveTimeout);
        var dest = UrlOf(c, to).AbsoluteUri;
        try
        {
            using var r = await SendAsync(c, from, u =>
            {
                var req = new HttpRequestMessage(new HttpMethod("MOVE"), u);
                req.Headers.Add("Destination", dest);
                req.Headers.Add("Overwrite", replace ? "T" : "F");
                foreach (var (name, value) in headers) req.Headers.Add(name, value);
                return req;
            }, UrlOf(c, from), limit.Token, timeout: false).ConfigureAwait(false);
            return ((int)r.StatusCode, r.ReasonPhrase);
        }
        catch (Exception ex) when (ex is IOException || ex is OperationCanceledException and not RemoteCancelledException)
        {
            return (0, null);
        }
    }

    static string FolderOf(string path) => RemotePath.Clean(path[..(path.LastIndexOf('/') + 1)]);

    /// <summary>
    /// Czy w folderze pliku da się wysłać przez plik tymczasowy: potrzebne MOVE i (na wypadek błędu) DELETE. Skrzynka
    /// „tylko wysyłanie” nie ma żadnego - plik tymczasowy zostałby tam na zawsze. Sprawdzane bez tworzenia czegokolwiek
    /// (na nazwie, której nie ma), raz na folder i sesję.
    /// </summary>
    async Task<bool> CanMoveAsync(RemoteConnection c, string path, CancellationToken ct)
    {
        await ReadyAsync(c, path, ct).ConfigureAwait(false);
        var s = SessionOf(c);
        var folder = FolderOf(path);
        if (s.MoveWorks.TryGetValue(folder, out var known)) return known;
        var missing = Remote.PartName(path);
        var other = UrlOf(c, Remote.PartName(path)).AbsoluteUri;
        int status;
        using (var r = await SendAsync(c, missing, u =>
        {
            var req = new HttpRequestMessage(new HttpMethod("MOVE"), u);
            req.Headers.Add("Destination", other);
            req.Headers.Add("Overwrite", "F");
            return req;
        }, UrlOf(c, missing), ct).ConfigureAwait(false))
            status = (int)r.StatusCode;
        bool works = status is not (405 or 501);
        if (status == 403)
        {
            // rclone serve (golang) tak odpowiada też na brak źródła: rozstrzyga DELETE (404 = wolno).
            using var r = await SendAsync(c, missing, u => new HttpRequestMessage(HttpMethod.Delete, u), UrlOf(c, missing), ct).ConfigureAwait(false);
            works = r.StatusCode == HttpStatusCode.NotFound;
        }
        if (status is 403 or 404 or 405 or 501) s.MoveWorks[folder] = works; // inna odpowiedź nic nie rozstrzyga
        return works;
    }

    /// <summary>Sprzątanie pliku tymczasowego: tylko w otwartej sesji (nie logujemy się po to), także po przerwaniu.</summary>
    /// <param name="interrupted">PUT urwano, a serwer może go jeszcze kończyć (rclone zakłada wtedy plik po usunięciu):
    /// po chwili sprawdzamy i usuwamy ponownie.</param>
    async Task DeletePartAsync(RemoteConnection c, string part, bool interrupted = false)
    {
        try
        {
            for (int attempt = 0; attempt < 3 && IsConnected(c); attempt++)
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                using (await SendAsync(c, part, u => new HttpRequestMessage(HttpMethod.Delete, u), UrlOf(c, part), limit.Token).ConfigureAwait(false)) { }
                if (!interrupted) return;
                await Task.Delay(1000, CancellationToken.None).ConfigureAwait(false);
                if (await StatAsync(c, part, limit.Token).ConfigureAwait(false) == null) return;
            }
        }
        catch (Exception)
        {
            // sprzątanie nie może przykryć właściwego błędu; plik zostaje pod swoją nazwą „….e3k-part”
        }
    }

    // ---------------------------------------------------------------- Nextcloud / ownCloud

    /// <summary>Kawałek wysyłania do Nextcloud (serwer wymaga co najmniej 5 MB i najwyżej 10 000 kawałków).</summary>
    internal static long NextcloudChunk = 50L << 20;

    /// <summary>
    /// Adres plików Nextcloud / ownCloud: korzeń DAV, użytkownik (null = stary adres <c>webdav</c>) i ścieżka w plikach.
    /// </summary>
    internal static (string Dav, string? User, string File)? NextcloudPath(string path)
    {
        int i = path.IndexOf("/remote.php/", StringComparison.Ordinal);
        if (i < 0) return null;
        var dav = path[..i] + "/remote.php/dav";
        var rest = path[(i + "/remote.php/".Length)..].Split('/');
        if (rest is ["dav", "files", var user, _, ..]) return (dav, user, string.Join('/', rest[3..]));
        if (rest is ["webdav", _, ..]) return (dav, null, string.Join('/', rest[1..]));
        return null;
    }

    async Task<string?> PrincipalAsync(RemoteConnection c, string dav, CancellationToken ct)
    {
        const string body = "<?xml version=\"1.0\" encoding=\"utf-8\"?><d:propfind xmlns:d=\"DAV:\"><d:prop><d:current-user-principal/></d:prop></d:propfind>";
        var s = SessionOf(c);
        if (s.NextcloudUser != null) return s.NextcloudUser;
        using var r = await SendAsync(c, dav, u =>
        {
            var req = new HttpRequestMessage(new HttpMethod("PROPFIND"), u) { Content = new StringContent(body, Encoding.UTF8, "application/xml") };
            req.Headers.Add("Depth", "0");
            return req;
        }, UrlOf(c, dav, collection: true), ct).ConfigureAwait(false);
        if ((int)r.StatusCode != 207) return null;
        try
        {
            XNamespace d = "DAV:";
            var href = XDocument.Parse(await r.Content.ReadAsStringAsync(ct).ConfigureAwait(false))
                .Descendants(d + "current-user-principal").Elements(d + "href").FirstOrDefault()?.Value;
            var user = href == null ? null : PathOfHref(href).Split('/').Last();
            return s.NextcloudUser = string.IsNullOrEmpty(user) ? null : user;
        }
        catch (System.Xml.XmlException)
        {
            return null;
        }
    }

    /// <summary>
    /// Wysyłanie kawałkami (<c>/remote.php/dav/uploads</c>): serwer składa całość dopiero na końcu i sprawdza rozmiar,
    /// a plik zachowuje wersje i udostępnienia (zwykły PUT zapisuje urwaną treść, MOVE na istniejący plik je gubi).
    /// False: to nie Nextcloud albo nie umie kawałków - zwykła droga.
    /// </summary>
    async Task<bool> NextcloudUploadAsync(RemoteConnection c, Stream input, long start, string path, bool overwrite,
        IProgress<ulong>? progress, CancellationToken ct)
    {
        if (NextcloudPath(path) is not { } nc) return false;
        var user = nc.User ?? await PrincipalAsync(c, nc.Dav, ct).ConfigureAwait(false);
        if (user == null) return false;
        var target = $"{nc.Dav}/files/{user}/{nc.File}";
        var dest = UrlOf(c, target).AbsoluteUri;
        var dir = $"{nc.Dav}/uploads/{user}/e3k-{Guid.NewGuid():N}";
        long total = input.Length - start;
        var length = total.ToString(CultureInfo.InvariantCulture);
        using (var r = await SendAsync(c, dir, u =>
        {
            var req = new HttpRequestMessage(new HttpMethod("MKCOL"), u);
            req.Headers.Add("Destination", dest);
            return req;
        }, UrlOf(c, dir), ct).ConfigureAwait(false))
            if (r.StatusCode != HttpStatusCode.Created) return false;

        bool unknown = false;
        try
        {
            long chunk = Math.Max(NextcloudChunk, (total + 9_998) / 9_999), sent = 0;
            int number = 0;
            do
            {
                var piece = $"{dir}/{++number:D5}";
                long size = Math.Min(chunk, total - sent), before = sent;
                using var r = await SendAsync(c, piece, u =>
                {
                    var req = new HttpRequestMessage(HttpMethod.Put, u) { Content = new UploadContent(input, start + before, progress, size, before) };
                    req.Headers.Add("Destination", dest);
                    req.Headers.Add("OC-Total-Length", length);
                    return req;
                }, UrlOf(c, piece), ct, timeout: false).ConfigureAwait(false);
                if (!r.IsSuccessStatusCode) throw Error(c, r, path);
                sent += size;
            }
            while (sent < total);
            ct.ThrowIfCancellationRequested();
            var (status, reason) = await MoveAsync(c, dir + "/.file", target, overwrite, ("OC-Total-Length", length)).ConfigureAwait(false);
            if (Ok(status)) return true;
            if (status == 412) throw new IOException(L.T($"Plik już istnieje: {path}"));
            if (status != 0) throw Error(c, status, reason, path);
            unknown = true; // serwer może jeszcze składać plik - folderu z kawałkami nie ruszamy (sam go posprząta)
            throw new IOException(L.T($"Serwer nie potwierdził złożenia pliku. Sprawdź go na serwerze: {path}"));
        }
        catch (Exception ex)
        {
            if (!unknown) await DeletePartAsync(c, dir).ConfigureAwait(false);
            Remote.Untouched(ex);
            throw;
        }
    }

    // =====================================================================
    // Daty
    // =====================================================================

    /// <summary>Sposoby ustawiania daty modyfikacji (PROPPATCH); kolejność prób.</summary>
    static readonly Func<DateTime, string>[] TimeProps =
    [
        // Nextcloud / ownCloud (sabre FilesPlugin): sekundy od 1970.
        t => $"<d:lastmodified>{new DateTimeOffset(t).ToUnixTimeSeconds()}</d:lastmodified>",
        // Serwery, które pozwalają zmienić getlastmodified wprost.
        t => $"<d:getlastmodified>{t.ToString("R", CultureInfo.InvariantCulture)}</d:getlastmodified>",
        // IIS i WsgiDAV (klient WebDAV Windows). i18n: bez tłumaczenia (XML do serwera)
        t => $"<z:Win32LastModifiedTime xmlns:z=\"urn:schemas-microsoft-com:\">{t.ToString("R", CultureInfo.InvariantCulture)}</z:Win32LastModifiedTime>",
    ];

    /// <summary>PROPPATCH jednej właściwości daty; true, gdy serwer ją przyjął (200 w propstat).</summary>
    async Task<bool> PatchTimeAsync(RemoteConnection c, string path, bool dir, int mode, DateTime utc, CancellationToken ct)
    {
        var body = "<?xml version=\"1.0\" encoding=\"utf-8\"?><d:propertyupdate xmlns:d=\"DAV:\"><d:set><d:prop>" +
                   TimeProps[mode](DateTime.SpecifyKind(utc, DateTimeKind.Utc)) + "</d:prop></d:set></d:propertyupdate>";
        using var r = await SendAsync(c, path, u => new HttpRequestMessage(new HttpMethod("PROPPATCH"), u)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/xml"),
        }, UrlOf(c, path, dir), ct).ConfigureAwait(false);
        if (r.StatusCode == HttpStatusCode.OK || r.StatusCode == HttpStatusCode.NoContent) return true;
        if ((int)r.StatusCode != 207) return false;
        var text = await r.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        try
        {
            XNamespace d = "DAV:";
            var statuses = XDocument.Parse(text).Descendants(d + "propstat").Select(ps => ps.Element(d + "status")?.Value ?? "").ToList();
            return statuses.Count > 0 && statuses.All(st => st.Contains(" 200", StringComparison.Ordinal));
        }
        catch (System.Xml.XmlException)
        {
            return false;
        }
    }

    /// <summary>Czy data na serwerze to (prawie) ta, którą ustawiliśmy - przyjęcie właściwości nie znaczy, że zmieniła się data pliku.</summary>
    async Task<bool> HasTimeAsync(RemoteConnection c, string path, DateTime utc, CancellationToken ct)
    {
        var e = await StatAsync(c, path, ct).ConfigureAwait(false);
        return e != null && e.Modified != DateTime.MinValue && Math.Abs((e.Modified.ToUniversalTime() - utc).TotalSeconds) <= 2;
    }

    /// <summary>
    /// Ustawia datę kolejnymi sposobami, aż któryś naprawdę ją zmieni, i zapamiętuje go dla połączenia
    /// (żaden = -1). Sprawdzone już połączenie używa od razu zapamiętanego sposobu.
    /// </summary>
    async Task<bool> SetTimeAsync(RemoteConnection c, string path, bool dir, DateTime utc, CancellationToken ct)
    {
        var s = SessionOf(c);
        if (s.TimeMode is int known)
            return known >= 0 && await PatchTimeAsync(c, path, dir, known, utc, ct).ConfigureAwait(false);
        for (int mode = 0; mode < TimeProps.Length; mode++)
        {
            if (!await PatchTimeAsync(c, path, dir, mode, utc, ct).ConfigureAwait(false)) continue;
            if (!await HasTimeAsync(c, path, utc, ct).ConfigureAwait(false)) continue; // przyjęta jako zwykła właściwość, data bez zmian
            s.TimeMode = mode;
            return true;
        }
        s.TimeMode = -1;
        return false;
    }

    public async Task SetModifiedAsync(RemoteConnection c, string path, DateTime modifiedUtc, CancellationToken ct)
    {
        path = RemotePath.Clean(path);
        if (SessionOf(c).TimeMode == -1) return; // serwer bez ustawiania dat - po cichu nic (jak FTP bez MFMT)
        var e = await StatAsync(c, path, ct).ConfigureAwait(false);
        if (e == null) return;
        // Serwer, który umie daty, a tej nie przyjął (np. plik zablokowany): błąd, żeby synchronizacja mogła to powiedzieć.
        if (!await SetTimeAsync(c, path, e.IsDirectory, modifiedUtc.ToUniversalTime(), ct).ConfigureAwait(false) && SessionOf(c).TimeMode >= 0)
            throw new IOException(L.T($"Serwer nie przyjął daty: {path}"));
    }

    /// <summary>
    /// Czy da się ustawiać daty: raz na połączenie próba na folderze <paramref name="path"/> (albo najbliższym istniejącym
    /// nadrzędnym) - data cofnięta o godzinę, sprawdzona i przywrócona.
    /// </summary>
    public async Task<bool> PreservesTimesAsync(RemoteConnection c, string path, CancellationToken ct)
    {
        var s = SessionOf(c);
        if (s.TimeMode is int known) return known >= 0;
        var p = RemotePath.Clean(path);
        RemoteEntry? e = null;
        for (int up = 0; up < 20; up++)
        {
            e = await StatAsync(c, p, ct).ConfigureAwait(false);
            if (e != null || p == "/") break;
            int i = p.LastIndexOf('/');
            p = i <= 0 ? "/" : p[..i];
        }
        if (e == null || e.Modified == DateTime.MinValue) return false; // bez daty nie ma czego porównać (TimeMode zostaje nieznany)
        var original = DateTime.SpecifyKind(e.Modified.ToUniversalTime(), DateTimeKind.Utc);
        var test = original.AddHours(-1);
        bool ok = await SetTimeAsync(c, p, e.IsDirectory, test, ct).ConfigureAwait(false);
        if (ok)
        {
            try { await PatchTimeAsync(c, p, e.IsDirectory, s.TimeMode!.Value, original, ct).ConfigureAwait(false); } catch { }
        }
        return ok;
    }

    public Task<bool> PreservesTimesAsync(RemoteConnection c, CancellationToken ct) =>
        PreservesTimesAsync(c, string.IsNullOrWhiteSpace(c.StartPath) ? "/" : c.StartPath, ct);
}

/// <summary>Teksty i pomocnicze funkcje okien sposobu połączenia WebDAV (wspólne dla Windows i Linuksa).</summary>
public static class WebDavHints
{
    /// <summary>Gdzie wpisać ścieżkę WebDAV popularnych serwerów.</summary>
    public static string PathHint => L.T("WebDAV: ścieżkę na serwerze wpisz w „Folder startowy” - Nextcloud i ownCloud: /remote.php/dav/files/użytkownik, Synology: /home albo nazwa folderu współdzielonego, Hetzner Storage Box: puste. Można wkleić cały adres https://….");

    /// <summary>
    /// Czy serwer jest w sieci lokalnej: wszystkie adresy, na które wskazuje nazwa, są prywatne / link-local / pętlą
    /// (<see cref="Sharing.LanFilter.IsLocal(System.Net.IPAddress?)"/>). Nazwa, której nie da się rozwiązać - nie.
    /// </summary>
    public static async Task<bool> IsLanHostAsync(string host, CancellationToken ct = default)
    {
        try
        {
            var addresses = System.Net.IPAddress.TryParse(host.Trim('[', ']'), out var ip)
                ? new[] { ip }
                : await System.Net.Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);
            return addresses.Length > 0 && addresses.All(a => Sharing.LanFilter.IsLocal(a));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>Ostrzeżenie przy WebDAV po zwykłym HTTP.</summary>
    public static string HttpWarning => L.T("WebDAV po HTTP bez szyfrowania: pliki idą przez sieć jawnym tekstem i każdy po drodze może je odczytać. Hasło program wyśle logowaniem Digest, a gdy serwer go nie umie - jawnym tekstem, ale tylko do serwera w sieci lokalnej (jak zwykły FTP). Jeśli serwer to umie, wybierz WebDAV (HTTPS).");

    /// <summary>
    /// Folder startowy z pola okna: dla WebDAV wklejony cały adres (<c>https://serwer/remote.php/dav/files/jan/</c>)
    /// zamienia się na samą ścieżkę (odkodowaną); inne protokoły i zwykła ścieżka - bez zmian (przycięte).
    /// </summary>
    public static string StartPath(RemoteProtocol protocol, string? text)
    {
        var t = (text ?? "").Trim();
        if (!RemoteConnection.IsWebDav(protocol)) return t;
        if (TypedAddress.FromHttp(t) != null && Uri.TryCreate(t, UriKind.Absolute, out var u))
        {
            var path = WebDavProvider.PathOfHref(u.AbsolutePath);
            return path == "/" ? "" : path;
        }
        return t;
    }
}
