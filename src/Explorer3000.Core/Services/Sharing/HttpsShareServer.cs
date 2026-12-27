using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Explorer3000.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;

namespace Explorer3000.Services.Sharing;

/// <summary>
/// Wbudowana strona HTTPS dla telefonów i telewizorów (Kestrel): lista plików, pobieranie (z zakresami - przewijanie
/// filmów), folder jako zip, wysyłanie przy udostępnieniu z zapisem. Zabezpieczenia:
/// <list type="bullet">
/// <item>tylko sieć lokalna (<see cref="LanFilter"/>), tylko HTTPS (zwykłe HTTP na tym porcie nie działa);</item>
/// <item>logowanie hasłem albo kluczem z kodu QR (<see cref="Key"/>, losowy, ważny do zatrzymania), sesja w ciasteczku
/// <c>Secure; HttpOnly; SameSite=Lax</c> (formularze dodatkowo tylko z tej strony), opóźnienie i blokada adresu po złych próbach (<see cref="LoginGuard"/>);</item>
/// <item>nic poza folderem: nazwy z <c>\ : \0</c>, <c>.</c> i <c>..</c> odrzucane, pełna ścieżka sprawdzana, dowiązania
/// i junction ukryte;</item>
/// <item>pliki ze strony nie wykonują skryptów w jej imieniu (CSP <c>sandbox</c>, HTML / SVG tylko do pobrania).</item>
/// </list>
/// Pod <c>/dav/</c> ten sam folder jako WebDAV (dysk sieciowy, <c>HttpsShareServer.Dav.cs</c>); „skrzynka”
/// (<see cref="SharedFolder.DropBox"/>) = tylko formularz wysyłania; kod dla telewizora (<see cref="NewTvCode"/>).
/// </summary>
public sealed partial class HttpsShareServer : IAsyncDisposable
{
    const string Assets = "/_/";
    /// <summary>Certyfikat do pobrania: <c>/_/certyfikat.cer</c>.</summary>
    public const string CertificateAsset = "certyfikat.cer";
    static readonly TimeSpan SessionTime = TimeSpan.FromHours(12);
    static readonly TimeSpan ActiveTime = TimeSpan.FromMinutes(5);
    static readonly FileExtensionContentTypeProvider Types = new();

    readonly SharedFolder _share;
    readonly string? _password;
    readonly X509Certificate2 _cert;
    readonly string _root;
    readonly ShareJail _jail;
    internal ShareJail Jail => _jail;
    readonly string _cookie;
    readonly ConcurrentDictionary<string, DateTime> _sessions = new();
    readonly ConcurrentDictionary<IPAddress, DateTime> _seen = new();
    readonly ConcurrentDictionary<IPAddress, byte> _rejected = new();
    WebApplication? _app;

    public ShareLog Log { get; }
    public LoginGuard Guard { get; } = new();

    /// <summary>Klucz z kodu QR (logowanie bez wpisywania hasła), nowy przy każdym uruchomieniu.</summary>
    public string Key { get; } = SharePasswords.Generate(20);

    /// <param name="password">Hasło logowania (z magazynu); przy logowaniu gościa nieużywane.</param>
    public HttpsShareServer(SharedFolder share, string? password, X509Certificate2 cert, ShareLog? log = null)
    {
        _share = share.Clone();
        _password = password;
        _cert = cert;
        _jail = new ShareJail(share.Path);
        _root = _jail.Root;
        _cookie = "e3k" + share.EffectivePort; // ciasteczka nie rozróżniają portów - dwie strony na jednym komputerze
        Log = log ?? new ShareLog();
    }

    public bool IsRunning => _app != null;

    /// <summary>Urządzenia, które odezwały się w ostatnich 5 minutach (HTTP nie ma stałego połączenia).</summary>
    public int ActiveConnections
    {
        get
        {
            var since = DateTime.UtcNow - ActiveTime;
            return _seen.Count(kv => kv.Value > since);
        }
    }

    /// <summary>Uruchamia serwer na wszystkich kartach (0.0.0.0), port z udostępnienia. Zajęty port = <see cref="ShareException"/>.</summary>
    public async Task StartAsync(IPAddress? bind = null)
    {
        if (_app != null) return;
        if (!Directory.Exists(_root)) throw new ShareException(L.T($"Folder nie istnieje: {_root}"));
        if (_share.Login == ShareLogin.Password && (string.IsNullOrEmpty(_share.User) || string.IsNullOrEmpty(_password)))
            throw new ShareException(L.T("Brak użytkownika albo hasła udostępnienia."));
        int port = _share.EffectivePort;
        bind ??= IPAddress.Any;
        FtpsShareServer.EnsurePortFree(bind, port);

        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            Args = Array.Empty<string>(),
            ContentRootPath = AppContext.BaseDirectory,
            EnvironmentName = "Production",
        });
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new ShareLogProvider(Log));
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.AddServerHeader = false;
            k.Limits.MaxRequestBodySize = null; // wysyłanie dużych plików; logowanie ma własny limit
            k.Limits.MaxConcurrentConnections = 64;
            var limit = new AddressLimit(32, Log); // połowa puli
            k.Listen(bind, port, l => LimitPerAddress(l, limit).UseHttps(_cert));
        });
        var app = builder.Build();
        app.Run(HandleAsync);
        try
        {
            await app.StartAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await app.DisposeAsync().ConfigureAwait(false);
            throw new ShareException(L.T($"Serwer HTTPS nie wystartował na porcie {port}: {ex.Message}"));
        }
        _app = app;
        Log.Add(ShareEventKind.Started, null, L.T($"Uruchomiono stronę HTTPS na porcie {port}."));
    }

    /// <summary>Limit połączeń na adres, przed TLS - bezczynne połączenia też się liczą.</summary>
    internal static ListenOptions LimitPerAddress(ListenOptions options, AddressLimit limit)
    {
        options.Use(next => async connection =>
        {
            if ((connection.RemoteEndPoint as IPEndPoint)?.Address is not { } ip) { await next(connection).ConfigureAwait(false); return; }
            if (!limit.TryEnter(ip)) { connection.Abort(); return; }
            try { await next(connection).ConfigureAwait(false); }
            finally { limit.Leave(ip); }
        });
        return options;
    }

    public async Task StopAsync()
    {
        var app = _app;
        _app = null;
        if (app == null) return;
        try { using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3)); await app.StopAsync(cts.Token).ConfigureAwait(false); } catch { }
        try { await app.DisposeAsync().ConfigureAwait(false); } catch { }
        _sessions.Clear();
        lock (_tvLock) _tvCode = null;
        Log.Add(ShareEventKind.Stopped, null, L.T("Zatrzymano."));
    }

    public ValueTask DisposeAsync() => new(StopAsync());

    // ---------------------------------------------------------------- żądania

    async Task HandleAsync(HttpContext c)
    {
        var ip = c.Connection.RemoteIpAddress;
        var h = c.Response.Headers;
        h["X-Content-Type-Options"] = "nosniff";
        // Klucz z kodu QR nie wycieka do innych stron. Nie „no-referrer”: wtedy przeglądarka wysyła formularze z Origin: null
        // i logowanie było odrzucane jako formularz z obcej strony (telefon pobierał pusty plik „login”).
        h["Referrer-Policy"] = "same-origin";
        h["X-Frame-Options"] = "DENY";

        if (!LanFilter.IsLocal(ip))
        {
            if (ip != null && _rejected.TryAdd(ip, 0))
                Log.Add(ShareEventKind.Rejected, ip, L.T("Odrzucono połączenie spoza sieci lokalnej."));
            c.Response.StatusCode = 403;
            return;
        }
        ip = Norm(ip!);
        if (_seen.TryGetValue(ip, out var last) == false || DateTime.UtcNow - last > ActiveTime)
            Log.Add(ShareEventKind.Connected, ip, L.T("Połączenie."));
        _seen[ip] = DateTime.UtcNow;

        var path = c.Request.Path.Value ?? "/";
        // WebDAV (dysk sieciowy): osobna ścieżka, logowanie Basic zamiast ciasteczka.
        if (path == DavPrefix || path.StartsWith(DavPrefix + "/", StringComparison.Ordinal))
        {
            await DavAsync(c, ip, path[DavPrefix.Length..]).ConfigureAwait(false);
            return;
        }
        // Klient WebDAV Windows pyta najpierw o główny adres serwera (OPTIONS / PROPFIND „/”).
        if (DavProbe(c, path))
        {
            await DavRootProbeAsync(c, ip).ConfigureAwait(false);
            return;
        }
        if (path.StartsWith(Assets, StringComparison.Ordinal))
        {
            await AssetAsync(c, ip, path[Assets.Length..]).ConfigureAwait(false);
            return;
        }
        if (path == "/favicon.ico") { c.Response.StatusCode = 404; return; }

        if (c.Request.Query.TryGetValue("k", out var key) && _share.Login == ShareLogin.Password)
        {
            if (Guard.IsBlocked(ip)) { await PageAsync(c, 429, L.T("Zablokowano"), BlockedText()).ConfigureAwait(false); return; }
            if (SharePasswords.Matches(Key, key.ToString()))
            {
                Guard.Succeeded(ip);
                Log.Add(ShareEventKind.LoggedIn, ip, L.T("Zalogowano kodem QR."));
                StartSession(c);
                Redirect(c, path);
                return;
            }
            await FailedAsync(ip, L.T("Nieudane logowanie: zły klucz z kodu QR")).ConfigureAwait(false);
            await LoginPageAsync(c, path, L.T("Ten kod QR jest nieaktualny - udostępnienie uruchomiono od nowa. Zaloguj się hasłem albo zeskanuj nowy kod.")).ConfigureAwait(false);
            return;
        }
        if (!Authorized(c))
        {
            Redirect(c, Assets + "login", "?r=" + Uri.EscapeDataString(path));
            return;
        }

        if (_share.DropBox)
        {
            await DropBoxAsync(c, ip, path).ConfigureAwait(false);
            return;
        }

        var target = Resolve(path);
        if (target == null) { await PageAsync(c, 404, L.T("Nie znaleziono"), L.T("Nie ma takiego pliku ani folderu.")).ConfigureAwait(false); return; }

        if (HttpMethods.IsPost(c.Request.Method))
        {
            if (target is DirectoryInfo up) await UploadAsync(c, ip, up, path).ConfigureAwait(false);
            else await PageAsync(c, 405, L.T("Błąd"), L.T("Nieobsługiwane żądanie.")).ConfigureAwait(false);
            return;
        }
        if (!HttpMethods.IsGet(c.Request.Method) && !HttpMethods.IsHead(c.Request.Method)) { await PageAsync(c, 405, L.T("Błąd"), L.T("Nieobsługiwane żądanie.")).ConfigureAwait(false); return; }

        if (target is DirectoryInfo dir)
        {
            if (!path.EndsWith('/')) { Redirect(c, path + "/"); return; }
            if (c.Request.Query.ContainsKey("zip")) await ZipAsync(c, ip, dir).ConfigureAwait(false);
            else await ListAsync(c, dir, path).ConfigureAwait(false);
        }
        else
        {
            await FileAsync(c, ip, (FileInfo)target).ConfigureAwait(false);
        }
    }

    async Task AssetAsync(HttpContext c, IPAddress ip, string name)
    {
        switch (name)
        {
            case "style.css":
                c.Response.ContentType = "text/css; charset=utf-8";
                c.Response.Headers.CacheControl = "private, max-age=3600";
                await c.Response.WriteAsync(SharePage.Css).ConfigureAwait(false);
                return;
            case "tv.css":
                c.Response.ContentType = "text/css; charset=utf-8";
                c.Response.Headers.CacheControl = "private, max-age=3600";
                await c.Response.WriteAsync(TvPage.Css).ConfigureAwait(false);
                return;
            case CertificateAsset:
                // Sam certyfikat (część publiczna - i tak wysyłana przy każdym połączeniu TLS): do zainstalowania na
                // komputerze, który podłącza folder jako dysk Windows (klient WebDAV Windows wymaga zaufanego certyfikatu).
                c.Response.ContentType = "application/pkix-cert";
                c.Response.Headers.ContentDisposition = "attachment; filename=\"Explorer3000-" + Ascii(Environment.MachineName) + ".cer\"";
                await c.Response.Body.WriteAsync(_cert.Export(X509ContentType.Cert)).ConfigureAwait(false);
                return;
            case "login" when _share.Login == ShareLogin.Guest:
                Redirect(c, "/");
                return;
            case "login" when HttpMethods.IsPost(c.Request.Method):
                await LoginAsync(c, ip).ConfigureAwait(false);
                return;
            case "login":
                await LoginPageAsync(c, SafeReturn(c.Request.Query["r"]), null).ConfigureAwait(false);
                return;
            case "logout" when HttpMethods.IsPost(c.Request.Method) && SameOrigin(c):
                if (c.Request.Cookies.TryGetValue(_cookie, out var token)) _sessions.TryRemove(token, out _);
                c.Response.Cookies.Delete(_cookie, CookieOptions());
                Redirect(c, _share.Login == ShareLogin.Guest ? "/" : Assets + "login");
                return;
            default:
                c.Response.StatusCode = 404;
                return;
        }
    }

    async Task LoginAsync(HttpContext c, IPAddress ip)
    {
        var size = c.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (size is { IsReadOnly: false }) size.MaxRequestBodySize = 16 * 1024;
        if (!SameOrigin(c) || !c.Request.HasFormContentType) { await PageAsync(c, 400, L.T("Błąd"), ForeignForm()).ConfigureAwait(false); return; }
        var form = await c.Request.ReadFormAsync().ConfigureAwait(false);
        string back = SafeReturn(form["r"]);
        if (Guard.IsBlocked(ip)) { await PageAsync(c, 429, L.T("Zablokowano"), BlockedText()).ConfigureAwait(false); return; }
        // Telewizor: sam kod z okna szczegółów (6 cyfr, jednorazowy). Zły kod liczy się jak złe hasło.
        if (form.ContainsKey("code"))
        {
            if (TryTvCode(form["code"].ToString()))
            {
                Guard.Succeeded(ip);
                Log.Add(ShareEventKind.LoggedIn, ip, L.T("Zalogowano kodem dla telewizora."));
                TvByDefault(StartSession(c)); // kod jest dla telewizora: od razu duże kafelki
                Redirect(c, back);
                return;
            }
            await FailedAsync(ip, L.T("Nieudane logowanie: zły albo nieważny kod dla telewizora")).ConfigureAwait(false);
            await LoginPageAsync(c, back, Guard.IsBlocked(ip) ? BlockedText() : L.T("Zły albo nieważny kod. Kod jest jednorazowy i działa 10 minut - poproś o nowy w oknie udostępnienia na komputerze.")).ConfigureAwait(false);
            return;
        }
        string user = form["user"].ToString().Trim();
        // Nazwa bez rozróżniania wielkości liter (telefon lubi zaczynać od wielkiej), hasło dokładnie.
        bool ok = string.Equals(user, _share.User, StringComparison.OrdinalIgnoreCase) & SharePasswords.Matches(_password, form["password"].ToString());
        if (!ok)
        {
            await FailedAsync(ip, L.T($"Nieudane logowanie: {user}")).ConfigureAwait(false);
            await LoginPageAsync(c, back, Guard.IsBlocked(ip) ? BlockedText() : L.T("Zła nazwa użytkownika albo hasło.")).ConfigureAwait(false);
            return;
        }
        Guard.Succeeded(ip);
        Log.Add(ShareEventKind.LoggedIn, ip, L.T($"Zalogowano: {user}"));
        StartSession(c);
        Redirect(c, back);
    }

    async Task FailedAsync(IPAddress ip, string text)
    {
        var (delay, blocked) = Guard.Failed(ip);
        Log.Add(ShareEventKind.LoginFailed, ip, text);
        if (blocked) Log.Add(ShareEventKind.Blocked, ip, L.T($"Adres zablokowany na {(int)LoginGuard.BlockTime.TotalMinutes} min po zbyt wielu nieudanych logowaniach."));
        await Task.Delay(delay).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------- kod dla telewizora

    readonly object _tvLock = new();
    string? _tvCode;
    DateTime _tvUntil;
    int _tvFailures;

    /// <summary>Czas ważności kodu dla telewizora (10 minut; testy skracają).</summary>
    public TimeSpan TvCodeLifetime { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>Po tylu złych kodach (z dowolnych adresów) bieżący kod przestaje działać - zgadywanie z wielu urządzeń.</summary>
    public const int TvCodeMaxFailures = 10;

    /// <summary>
    /// Nowy kod logowania dla telewizora: 6 cyfr, jednorazowy, ważny <see cref="TvCodeLifetime"/>; poprzedni przestaje
    /// działać. Tylko przy logowaniu hasłem (gość loguje się bez niczego).
    /// </summary>
    public (string Code, DateTime UntilUtc) NewTvCode()
    {
        if (_share.Login != ShareLogin.Password) throw new ShareException(L.T("Kod dla telewizora jest potrzebny tylko przy logowaniu hasłem."));
        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        lock (_tvLock)
        {
            _tvCode = code;
            _tvUntil = DateTime.UtcNow + TvCodeLifetime;
            _tvFailures = 0;
            Log.Add(ShareEventKind.Started, null, L.T("Utworzono kod dla telewizora (ważny 10 minut, jednorazowy)."));
            return (code, _tvUntil);
        }
    }

    /// <summary>Sprawdza i zużywa kod (spacje i myślniki pomijane). Porównanie w stałym czasie.</summary>
    bool TryTvCode(string given)
    {
        var digits = new string(given.Where(ch => ch is not (' ' or '-')).ToArray());
        lock (_tvLock)
        {
            if (_tvCode == null) return false;
            if (DateTime.UtcNow >= _tvUntil) { _tvCode = null; return false; }
            if (SharePasswords.Matches(_tvCode, digits))
            {
                _tvCode = null; // jednorazowy
                return true;
            }
            if (++_tvFailures >= TvCodeMaxFailures)
            {
                _tvCode = null;
                Log.Add(ShareEventKind.Blocked, null, L.T("Kod dla telewizora unieważniony po zbyt wielu złych próbach."));
            }
            return false;
        }
    }

    static string ForeignForm() =>
        L.T("Formularz nie pochodzi z tej strony. Otwórz stronę od nowa i spróbuj jeszcze raz.");

    static string BlockedText() =>
        L.T($"Zbyt wiele nieudanych prób - spróbuj ponownie za {(int)LoginGuard.BlockTime.TotalMinutes} minut.");

    // ---------------------------------------------------------------- sesja

    bool Authorized(HttpContext c)
    {
        if (_share.Login == ShareLogin.Guest) return true;
        if (!c.Request.Cookies.TryGetValue(_cookie, out var token) || string.IsNullOrEmpty(token)) return false;
        if (!_sessions.TryGetValue(token, out var until)) return false;
        if (until > DateTime.UtcNow) return true;
        _sessions.TryRemove(token, out _);
        return false;
    }

    string StartSession(HttpContext c)
    {
        var now = DateTime.UtcNow;
        foreach (var old in _sessions.Where(kv => kv.Value <= now).Select(kv => kv.Key).ToList()) _sessions.TryRemove(old, out _);
        if (_sessions.Count > 500) _sessions.Clear(); // zabezpieczenie pamięci; wszyscy zalogują się ponownie
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        _sessions[token] = now + SessionTime;
        var o = CookieOptions();
        o.MaxAge = SessionTime;
        c.Response.Cookies.Append(_cookie, token, o);
        return token;
    }

    /// <summary>
    /// SameSite=Lax, nie Strict: przy Strict telefon po powrocie (Wstecz) ze strony pliku z CSP sandbox albo po wejściu
    /// z aplikacji skanera nie wysyłał ciasteczka - wylogowanie. Formularze (POST) i tak sprawdza <see cref="SameOrigin"/>.
    /// </summary>
    static CookieOptions CookieOptions() => new() { Secure = true, HttpOnly = true, SameSite = Microsoft.AspNetCore.Http.SameSiteMode.Lax, Path = "/" };

    /// <summary>Formularze tylko z tej strony (ciasteczko SameSite=Lax nie wystarcza: chroni POST z obcych stron, ale to drugi zamek).</summary>
    static bool SameOrigin(HttpContext c)
    {
        var origin = c.Request.Headers.Origin.ToString();
        // Sec-Fetch-Site ustawia sama przeglądarka (strona nie może go podrobić) - pewniejszy niż Origin, który przy
        // niektórych ustawieniach prywatności bywa „null” także dla formularza z tej samej strony.
        var site = c.Request.Headers["Sec-Fetch-Site"].ToString();
        if (site.Length > 0) return site is "same-origin" or "none";
        if (string.IsNullOrEmpty(origin) || origin == "null") return string.IsNullOrEmpty(origin);
        return Uri.TryCreate(origin, UriKind.Absolute, out var o)
            && string.Equals(o.Authority, c.Request.Host.Value, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Powrót po zalogowaniu tylko do ścieżki na tej stronie (bez <c>//host</c>).</summary>
    internal static string SafeReturn(string? r) =>
        !string.IsNullOrEmpty(r) && r[0] == '/' && !r.StartsWith("//", StringComparison.Ordinal) && !r.Contains('\\')
        && !r.StartsWith(Assets, StringComparison.Ordinal) && r.All(ch => ch >= ' ') ? r : "/";

    /// <param name="path">Odkodowana ścieżka na tym serwerze - „?” i „#” to w niej zwykłe znaki nazwy.</param>
    /// <param name="query">Gotowe (zakodowane) zapytanie z „?”.</param>
    static void Redirect(HttpContext c, string path, string query = "")
    {
        c.Response.StatusCode = 303;
        // Jeden ukośnik na początku: „//nazwa” to dla przeglądarki inny serwer.
        c.Response.Headers.Location = EscapePath("/" + path.TrimStart('/')) + query;
    }

    /// <summary>Ścieżka w adresie (nazwy z polskimi znakami i spacjami zakodowane).</summary>
    static string EscapePath(string path) => string.Join("/", path.Split('/').Select(Uri.EscapeDataString));

    // ---------------------------------------------------------------- pliki

    /// <summary>
    /// Plik albo folder pod ścieżką z adresu - null, gdy nie istnieje, wychodzi poza folder albo prowadzi przez
    /// dowiązanie. Ścieżka jest już odkodowana przez Kestrel.
    /// </summary>
    internal FileSystemInfo? Resolve(string urlPath) => _jail.Resolve(urlPath);

    IEnumerable<FileSystemInfo> Entries(DirectoryInfo dir) => _jail.Entries(dir);

    /// <summary>
    /// Sortowanie listy: „?sort=name|date|size” (z „-desc” / „-asc” na odwrócenie) zapamiętane w ciasteczku, więc obowiązuje
    /// w podfolderach i w podglądzie ‹ ›. Nieznana wartość = nazwa.
    /// </summary>
    string SortOf(HttpContext c)
    {
        var cookie = _cookie + "s";
        if (c.Request.Query.TryGetValue("sort", out var q) && SharePage.SortModes.Contains(q.ToString()))
        {
            var o = CookieOptions();
            o.MaxAge = TimeSpan.FromDays(365);
            c.Response.Cookies.Append(cookie, q.ToString(), o);
            return q.ToString();
        }
        return c.Request.Cookies.TryGetValue(cookie, out var v) && SharePage.SortModes.Contains(v ?? "") ? v! : "name";
    }

    async Task ListAsync(HttpContext c, DirectoryInfo dir, string urlPath)
    {
        if (IsTv(c))
        {
            await TvListAsync(c, dir, urlPath).ConfigureAwait(false);
            return;
        }
        var sort = SortOf(c);
        var entries = SharePage.Sort(Entries(dir), sort);
        int uploaded = int.TryParse(c.Request.Query["ok"], out var n) ? n : -1;
        var html = SharePage.Listing(_share, urlPath, entries, uploaded, c.Request.Query["err"].ToString(), sort);
        await HtmlAsync(c, 200, html).ConfigureAwait(false);
    }

    async Task FileAsync(HttpContext c, IPAddress ip, FileInfo file)
    {
        if (c.Request.Query.ContainsKey("thumb"))
        {
            await ThumbAsync(c, ip, file).ConfigureAwait(false);
            return;
        }
        // „?view”: strona podglądu (zdjęcie / film / muzyka) z ‹ › po plikach tego rodzaju w folderze.
        if (c.Request.Query.ContainsKey("view") && SharePage.MediaKind(file.Name) is { } kind && file.Directory is { } folder)
        {
            var path = c.Request.Path.Value ?? "/";
            var folderUrl = EscapePath(path[..(path.LastIndexOf('/') + 1)]);
            if (IsTv(c))
            {
                await TvViewAsync(c, file, folder, folderUrl).ConfigureAwait(false);
                return;
            }
            var media = SharePage.Sort(Entries(folder).OfType<FileInfo>()
                .Where(f => SharePage.MediaKind(f.Name) != null), SortOf(c))
                .Select(f => f.Name).ToList();
            int i = media.FindIndex(n => n == file.Name);
            var nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
            var html = SharePage.Viewer(_share, folderUrl, file.Name, kind,
                i > 0 ? media[i - 1] : null, i >= 0 && i + 1 < media.Count ? media[i + 1] : null, Math.Max(0, i), media.Count, nonce);
            await HtmlAsync(c, 200, html,
                $"default-src 'none'; style-src 'self'; img-src 'self'; media-src 'self'; script-src 'nonce-{nonce}'; form-action 'self'; frame-ancestors 'none'; base-uri 'none'").ConfigureAwait(false);
            return;
        }
        await SendFileAsync(c, ip, file, log: true).ConfigureAwait(false);
    }

    /// <summary>Sam plik: do pokazania w przeglądarce albo do pobrania, z zakresami (przewijanie filmów).</summary>
    async Task SendFileAsync(HttpContext c, IPAddress ip, FileInfo file, bool log)
    {
        var (type, inline) = ContentType(file.Name);
        bool download = !inline || c.Request.Query.ContainsKey("dl");
        // Plik otwarty w przeglądarce nie może wykonać skryptu jako ta strona (np. wysłać pliku do udostępnienia).
        if (type != "application/pdf") c.Response.Headers.ContentSecurityPolicy = "sandbox";
        var range = c.Request.Headers.Range.ToString();
        if (log && HttpMethods.IsGet(c.Request.Method) && (range.Length == 0 || range.StartsWith("bytes=0-", StringComparison.Ordinal)))
            Log.Add(ShareEventKind.Transfer, ip, L.T($"Pobieranie: {Relative(file.FullName)}"));
        await Results.File(file.FullName, type, download ? file.Name : null, SharePage.Written(file) ?? DateTime.UnixEpoch, enableRangeProcessing: true)
            .ExecuteAsync(c).ConfigureAwait(false);
    }

    /// <summary>Typ pliku i czy pokazać go w przeglądarce (zdjęcia, filmy, muzyka, PDF, tekst) zamiast pobierać.</summary>
    internal static (string Type, bool Inline) ContentType(string name)
    {
        if (!Types.TryGetContentType(name, out var type)) return ("application/octet-stream", false);
        bool inline = type is "application/pdf" or "text/plain"
            || (type.StartsWith("image/", StringComparison.Ordinal) && type != "image/svg+xml")
            || type.StartsWith("video/", StringComparison.Ordinal)
            || type.StartsWith("audio/", StringComparison.Ordinal);
        if (!inline) return ("application/octet-stream", false); // HTML, SVG, skrypty: tylko do pobrania
        return (type == "text/plain" ? "text/plain; charset=utf-8" : type, true);
    }

    string Relative(string full) => _jail.Relative(full);

    async Task ZipAsync(HttpContext c, IPAddress ip, DirectoryInfo dir)
    {
        string name = (dir.FullName.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar == _root ? _share.Name : dir.Name) + ".zip";
        c.Response.ContentType = "application/zip";
        c.Response.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment") { FileNameStar = name, FileName = Ascii(name) }.ToString();
        if (HttpMethods.IsHead(c.Request.Method)) return;
        Log.Add(ShareEventKind.Transfer, ip, L.T($"Pobieranie folderu jako zip: {(Relative(dir.FullName) is { Length: > 0 } r ? r : "/")}"));
        if (await SendZipAsync(c, _jail, dir).ConfigureAwait(false) is { } error)
            Log.Add(ShareEventKind.Error, ip, L.T($"Pobieranie folderu przerwane: {error.Message}"));
    }

    /// <summary>
    /// Zip folderu prosto do odpowiedzi. Gdy coś pójdzie źle w trakcie, połączenie jest zrywane - domknięte archiwum
    /// bez części plików wyglądałoby na całe. Zwraca błąd do dziennika (null = całość albo przerwał klient).
    /// </summary>
    internal static async Task<Exception?> SendZipAsync(HttpContext c, ShareJail jail, DirectoryInfo dir)
    {
        // ZipArchive pisze synchronicznie; strumień odpowiedzi nie ma przewijania - zip z deskryptorami danych.
        var sync = c.Features.Get<IHttpBodyControlFeature>();
        if (sync != null) sync.AllowSynchronousIO = true;
        try
        {
            await Task.Run(() =>
            {
                var zip = new ZipArchive(c.Response.Body, ZipArchiveMode.Create, leaveOpen: true);
                jail.AddFolder(zip, dir, "", c.RequestAborted);
                zip.Dispose(); // spis plików na końcu - tylko gdy są wszystkie
            }, c.RequestAborted).ConfigureAwait(false);
            return null;
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or UnauthorizedAccessException)
        {
            bool gone = c.RequestAborted.IsCancellationRequested; // telefon przerwał pobieranie
            c.Abort();
            return gone ? null : ex;
        }
    }

    internal static string Ascii(string s)
    {
        var sb = new StringBuilder();
        foreach (var ch in s.Normalize(NormalizationForm.FormD))
            if (ch < 128 && ch >= ' ' && ch != '"' && ch != '\\') sb.Append(ch);
            else if (ch is 'ł') sb.Append('l');
            else if (ch is 'Ł') sb.Append('L');
        return sb.Length > 0 ? sb.ToString() : "download.zip";
    }

    async Task UploadAsync(HttpContext c, IPAddress ip, DirectoryInfo dir, string urlPath)
    {
        if (!urlPath.EndsWith('/')) urlPath += "/";
        if (!_share.Writable && !_share.DropBox) { await PageAsync(c, 403, L.T("Błąd"), L.T("To udostępnienie jest tylko do odczytu.")).ConfigureAwait(false); return; }
        if (!SameOrigin(c)) { await PageAsync(c, 403, L.T("Błąd"), ForeignForm()).ConfigureAwait(false); return; }
        var boundary = HeaderUtilities.RemoveQuotes(MediaTypeHeaderValue.TryParse(c.Request.ContentType, out var mt) ? mt.Boundary : default).Value;
        if (string.IsNullOrEmpty(boundary) || !c.Request.ContentType!.StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase))
        {
            await PageAsync(c, 400, L.T("Błąd"), L.T("Nieobsługiwane żądanie.")).ConfigureAwait(false);
            return;
        }
        int count = 0;
        string? error = null;
        var reader = new MultipartReader(boundary, c.Request.Body);
        try
        {
            MultipartSection? section;
            while ((section = await reader.ReadNextSectionAsync(c.RequestAborted).ConfigureAwait(false)) != null)
            {
                if (!ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var cd) || !cd.IsFileDisposition()) continue;
                var raw = (cd.FileNameStar.HasValue ? cd.FileNameStar.Value : HeaderUtilities.RemoveQuotes(cd.FileName).Value) ?? "";
                var name = CleanName(raw);
                if (name == null) continue; // pusty wybór pliku albo zła nazwa
                string final;
                var temp = ShareJail.TempUploadPath(dir.FullName);
                try
                {
                    await using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
                        await section.Body.CopyToAsync(fs, c.RequestAborted).ConfigureAwait(false);
                    final = ShareJail.MoveToFreeName(temp, dir.FullName, name);
                }
                catch
                {
                    try { File.Delete(temp); } catch { }
                    throw;
                }
                count++;
                Log.Add(ShareEventKind.Transfer, ip, L.T($"Wysłano: {Relative(final)}"));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or OperationCanceledException)
        {
            error = UploadError(ex); // bez komunikatu systemu: zawiera ścieżki na dysku
            Log.Add(ShareEventKind.Error, ip, L.T($"Wysyłanie nieudane: {ex.Message}"));
        }
        if (c.RequestAborted.IsCancellationRequested) return;
        Redirect(c, urlPath, "?ok=" + count + (error != null ? "&err=" + Uri.EscapeDataString(error) : ""));
    }

    /// <summary>Sama nazwa pliku z formularza (bez ścieżki), bez znaków niedozwolonych w systemie plików.</summary>
    internal static string? CleanName(string raw)
    {
        var name = raw.Replace('\\', '/');
        name = name[(name.LastIndexOf('/') + 1)..].Trim();
        var bad = Path.GetInvalidFileNameChars().Concat(new[] { ':', '*', '?', '"', '<', '>', '|' }).ToHashSet();
        name = new string(name.Select(ch => bad.Contains(ch) || ch < ' ' ? '_' : ch).ToArray()).TrimEnd('.', ' ');
        return JailFileSystem.BadName(name) ? null : Shorten(name);
    }

    /// <summary>
    /// Skrócenie zbyt długiej nazwy z zachowaniem rozszerzenia: Windows liczy znaki, Linux bajty UTF-8 (255, tu z zapasem
    /// na dopisek „ (2)”).
    /// </summary>
    static string Shorten(string name)
    {
        const int maxBytes = 240;
        if (name.Length <= 200 && Encoding.UTF8.GetByteCount(name) <= maxBytes) return name;
        var ext = Path.GetExtension(name);
        var stem = name[..^ext.Length];
        ext = ext[..Math.Min(20, ext.Length)];
        if (name.Length > 200 && stem.Length > 150) stem = stem[..150];
        while (stem.Length > 0 && (Encoding.UTF8.GetByteCount(stem) + Encoding.UTF8.GetByteCount(ext) > maxBytes || char.IsHighSurrogate(stem[^1])))
            stem = stem[..^1];
        return stem + ext;
    }

    internal static bool DiskFull(Exception ex) =>
        ex is IOException && (OperatingSystem.IsWindows() ? (ex.HResult & 0xFFFF) is 39 or 112 : ex.HResult is 28 or 122); // ENOSPC, EDQUOT

    /// <summary>Powód nieudanego wysyłania do pokazania klientowi.</summary>
    static string UploadError(Exception ex) => ex switch
    {
        OperationCanceledException => L.T("Wysyłanie przerwane."),
        UnauthorizedAccessException => L.T("Brak uprawnień do zapisu w tym folderze."),
        _ when DiskFull(ex) => L.T("Brak miejsca na dysku."),
        _ => L.T("Nie udało się zapisać pliku."),
    };

    /// <summary>Wolna nazwa: istniejącego pliku nie nadpisujemy - „zdjęcie (2).jpg”.</summary>
    internal static string FreeName(string dir, string name) => ShareJail.FreeName(dir, name);

    /// <summary>
    /// „Skrzynka”: tylko formularz wysyłania do folderu głównego. Bez listy, pobierania, zipa i podfolderów - inni
    /// nie widzą, co już jest w folderze. Wysłany plik nie nadpisuje istniejącego (dopisek „(2)”).
    /// </summary>
    async Task DropBoxAsync(HttpContext c, IPAddress ip, string path)
    {
        if (path != "/")
        {
            await PageAsync(c, 403, L.T("Skrzynka"), L.T("To jest skrzynka - można tylko wysyłać pliki, bez przeglądania folderu.")).ConfigureAwait(false);
            return;
        }
        if (HttpMethods.IsPost(c.Request.Method))
        {
            await UploadAsync(c, ip, new DirectoryInfo(_root), path).ConfigureAwait(false);
            return;
        }
        if (!HttpMethods.IsGet(c.Request.Method) && !HttpMethods.IsHead(c.Request.Method)) { await PageAsync(c, 405, L.T("Błąd"), L.T("Nieobsługiwane żądanie.")).ConfigureAwait(false); return; }
        int uploaded = int.TryParse(c.Request.Query["ok"], out var n) ? n : -1;
        await HtmlAsync(c, 200, SharePage.DropBox(_share, uploaded, c.Request.Query["err"].ToString())).ConfigureAwait(false);
    }
    // ---------------------------------------------------------------- strony

    Task LoginPageAsync(HttpContext c, string back, string? error) =>
        HtmlAsync(c, error == null ? 200 : 401, SharePage.Login(_share, back, error));

    Task PageAsync(HttpContext c, int status, string title, string text) =>
        HtmlAsync(c, status, SharePage.Message(_share, title, text));

    static async Task HtmlAsync(HttpContext c, int status, string html, string? csp = null)
    {
        c.Response.StatusCode = status;
        c.Response.ContentType = "text/html; charset=utf-8";
        c.Response.Headers.CacheControl = "no-store";
        c.Response.Headers.ContentSecurityPolicy = csp ??
            "default-src 'none'; style-src 'self'; img-src 'self'; form-action 'self'; frame-ancestors 'none'; base-uri 'none'";
        if (HttpMethods.IsHead(c.Request.Method)) return;
        await c.Response.WriteAsync(html).ConfigureAwait(false);
    }

    static IPAddress Norm(IPAddress ip) => ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip;
}
