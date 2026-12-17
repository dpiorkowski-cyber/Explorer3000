using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Explorer3000.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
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
/// </summary>
public sealed class HttpsShareServer : IAsyncDisposable
{
    const string Assets = "/_/";
    static readonly TimeSpan SessionTime = TimeSpan.FromHours(12);
    static readonly TimeSpan ActiveTime = TimeSpan.FromMinutes(5);
    static readonly FileExtensionContentTypeProvider Types = new();

    readonly SharedFolder _share;
    readonly string? _password;
    readonly X509Certificate2 _cert;
    readonly string _root;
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
        _root = Path.GetFullPath(share.Path).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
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
            k.Listen(bind, port, l => l.UseHttps(_cert));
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

    public async Task StopAsync()
    {
        var app = _app;
        _app = null;
        if (app == null) return;
        try { using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3)); await app.StopAsync(cts.Token).ConfigureAwait(false); } catch { }
        try { await app.DisposeAsync().ConfigureAwait(false); } catch { }
        _sessions.Clear();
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
            Redirect(c, Assets + "login?r=" + Uri.EscapeDataString(path));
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

    void StartSession(HttpContext c)
    {
        var now = DateTime.UtcNow;
        foreach (var old in _sessions.Where(kv => kv.Value <= now).Select(kv => kv.Key).ToList()) _sessions.TryRemove(old, out _);
        if (_sessions.Count > 500) _sessions.Clear(); // zabezpieczenie pamięci; wszyscy zalogują się ponownie
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        _sessions[token] = now + SessionTime;
        var o = CookieOptions();
        o.MaxAge = SessionTime;
        c.Response.Cookies.Append(_cookie, token, o);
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

    static void Redirect(HttpContext c, string location)
    {
        c.Response.StatusCode = 303;
        c.Response.Headers.Location = EscapePath(location);
    }

    /// <summary>Ścieżka do nagłówka Location (nazwy z polskimi znakami i spacjami zakodowane).</summary>
    static string EscapePath(string location)
    {
        int q = location.IndexOf('?');
        var path = q < 0 ? location : location[..q];
        var query = q < 0 ? "" : location[q..];
        return string.Join("/", path.Split('/').Select(Uri.EscapeDataString)) + query;
    }

    // ---------------------------------------------------------------- pliki

    /// <summary>
    /// Plik albo folder pod ścieżką z adresu - null, gdy nie istnieje, wychodzi poza folder albo prowadzi przez
    /// dowiązanie. Ścieżka jest już odkodowana przez Kestrel.
    /// </summary>
    internal FileSystemInfo? Resolve(string urlPath)
    {
        var parts = urlPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var current = _root.TrimEnd(Path.DirectorySeparatorChar);
        if (OperatingSystem.IsWindows() && current.EndsWith(':')) current += Path.DirectorySeparatorChar; // dysk C:\
        FileSystemInfo info = new DirectoryInfo(current);
        foreach (var part in parts)
        {
            if (JailFileSystem.BadName(part) || part.Contains('/')) return null;
            if (info is not DirectoryInfo) return null;
            var next = Path.Combine(current, part);
            if (!Inside(next)) return null;
            if (Directory.Exists(next)) info = new DirectoryInfo(next);
            else if (File.Exists(next)) info = new FileInfo(next);
            else return null;
            if (!Visible(info)) return null;
            current = next;
        }
        return info;
    }

    bool Inside(string full)
    {
        try
        {
            var f = Path.GetFullPath(full).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return f.StartsWith(_root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Bez dowiązań i junction (mogłyby prowadzić poza folder) i bez plików systemowych Windows (desktop.ini).</summary>
    static bool Visible(FileSystemInfo i)
    {
        try
        {
            if (i.LinkTarget != null) return false;
            var a = i.Attributes;
            return !(a.HasFlag(FileAttributes.Hidden) && a.HasFlag(FileAttributes.System));
        }
        catch
        {
            return false;
        }
    }

    IEnumerable<FileSystemInfo> Entries(DirectoryInfo dir)
    {
        FileSystemInfo[] all;
        try { all = dir.GetFileSystemInfos(); }
        catch { return Array.Empty<FileSystemInfo>(); }
        return all.Where(e => Visible(e) && !JailFileSystem.BadName(e.Name) && Inside(e.FullName));
    }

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
        var sort = SortOf(c);
        var entries = SharePage.Sort(Entries(dir), sort);
        int uploaded = int.TryParse(c.Request.Query["ok"], out var n) ? n : -1;
        var html = SharePage.Listing(_share, urlPath, entries, uploaded, c.Request.Query["err"].ToString(), sort);
        await HtmlAsync(c, 200, html).ConfigureAwait(false);
    }

    async Task FileAsync(HttpContext c, IPAddress ip, FileInfo file)
    {
        // „?view”: strona podglądu (zdjęcie / film / muzyka) z ‹ › po plikach tego rodzaju w folderze.
        if (c.Request.Query.ContainsKey("view") && SharePage.MediaKind(file.Name) is { } kind && file.Directory is { } folder)
        {
            var media = SharePage.Sort(Entries(folder).OfType<FileInfo>()
                .Where(f => SharePage.MediaKind(f.Name) != null), SortOf(c))
                .Select(f => f.Name).ToList();
            int i = media.FindIndex(n => n == file.Name);
            var path = c.Request.Path.Value ?? "/";
            var folderUrl = EscapePath(path[..(path.LastIndexOf('/') + 1)]);
            var nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
            var html = SharePage.Viewer(_share, folderUrl, file.Name, kind,
                i > 0 ? media[i - 1] : null, i >= 0 && i + 1 < media.Count ? media[i + 1] : null, Math.Max(0, i), media.Count, nonce);
            await HtmlAsync(c, 200, html,
                $"default-src 'none'; style-src 'self'; img-src 'self'; media-src 'self'; script-src 'nonce-{nonce}'; form-action 'self'; frame-ancestors 'none'; base-uri 'none'").ConfigureAwait(false);
            return;
        }
        var (type, inline) = ContentType(file.Name);
        bool download = !inline || c.Request.Query.ContainsKey("dl");
        // Plik otwarty w przeglądarce nie może wykonać skryptu jako ta strona (np. wysłać pliku do udostępnienia).
        if (type != "application/pdf") c.Response.Headers.ContentSecurityPolicy = "sandbox";
        var range = c.Request.Headers.Range.ToString();
        if (HttpMethods.IsGet(c.Request.Method) && (range.Length == 0 || range.StartsWith("bytes=0-", StringComparison.Ordinal)))
            Log.Add(ShareEventKind.Transfer, ip, L.T($"Pobieranie: {Relative(file.FullName)}"));
        await Results.File(file.FullName, type, download ? file.Name : null, file.LastWriteTimeUtc, enableRangeProcessing: true)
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

    string Relative(string full) => full.Length >= _root.Length ? full[_root.Length..].Replace('\\', '/') : full;

    async Task ZipAsync(HttpContext c, IPAddress ip, DirectoryInfo dir)
    {
        string name = (dir.FullName.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar == _root ? _share.Name : dir.Name) + ".zip";
        c.Response.ContentType = "application/zip";
        c.Response.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment") { FileNameStar = name, FileName = Ascii(name) }.ToString();
        if (HttpMethods.IsHead(c.Request.Method)) return;
        Log.Add(ShareEventKind.Transfer, ip, L.T($"Pobieranie folderu jako zip: {(Relative(dir.FullName) is { Length: > 0 } r ? r : "/")}"));
        // ZipArchive pisze synchronicznie; strumień odpowiedzi nie ma przewijania - zip z deskryptorami danych.
        var sync = c.Features.Get<IHttpBodyControlFeature>();
        if (sync != null) sync.AllowSynchronousIO = true;
        try
        {
            await Task.Run(() =>
            {
                using var zip = new ZipArchive(c.Response.Body, ZipArchiveMode.Create, leaveOpen: true);
                AddFolder(zip, dir, "", c.RequestAborted);
            }, c.RequestAborted).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException)
        {
            // telefon przerwał pobieranie
        }
    }

    void AddFolder(ZipArchive zip, DirectoryInfo dir, string prefix, CancellationToken ct)
    {
        var entries = Entries(dir).ToList();
        if (entries.Count == 0 && prefix.Length > 0) zip.CreateEntry(prefix);
        foreach (var e in entries)
        {
            ct.ThrowIfCancellationRequested();
            if (e is DirectoryInfo d)
            {
                AddFolder(zip, d, prefix + d.Name + "/", ct);
                continue;
            }
            FileStream src;
            try { src = new FileStream(e.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }
            catch { continue; } // zablokowany albo bez dostępu - pomijamy
            using (src)
            {
                var entry = zip.CreateEntry(prefix + e.Name, Compressible(e.Name) ? CompressionLevel.Fastest : CompressionLevel.NoCompression);
                try { entry.LastWriteTime = e.LastWriteTime; } catch { }
                using var dst = entry.Open();
                src.CopyTo(dst);
            }
        }
    }

    /// <summary>Zdjęcia, filmy, muzyka i archiwa są już skompresowane - pakowanie ich tylko zabiera czas.</summary>
    static bool Compressible(string name) =>
        !(Path.GetExtension(name).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".gif" or ".webp" or ".heic" or ".mp4" or ".mkv"
            or ".mov" or ".avi" or ".webm" or ".mp3" or ".m4a" or ".aac" or ".ogg" or ".opus" or ".flac" or ".zip" or ".7z" or ".rar"
            or ".gz" or ".xz" or ".bz2" or ".zst" or ".docx" or ".xlsx" or ".pptx" or ".pdf");

    static string Ascii(string s)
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
        if (!_share.Writable) { await PageAsync(c, 403, L.T("Błąd"), L.T("To udostępnienie jest tylko do odczytu.")).ConfigureAwait(false); return; }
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
                var final = FreeName(dir.FullName, name);
                var temp = Path.Combine(dir.FullName, "." + Guid.NewGuid().ToString("N")[..8] + ".e3k-upload");
                try
                {
                    await using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
                        await section.Body.CopyToAsync(fs, c.RequestAborted).ConfigureAwait(false);
                    final = FreeName(dir.FullName, name); // w międzyczasie ktoś mógł zapisać plik o tej nazwie
                    File.Move(temp, final);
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
            error = ex is OperationCanceledException ? L.T("Wysyłanie przerwane.") : ex.Message;
            Log.Add(ShareEventKind.Error, ip, L.T($"Wysyłanie nieudane: {ex.Message}"));
        }
        if (c.RequestAborted.IsCancellationRequested) return;
        Redirect(c, urlPath + "?ok=" + count + (error != null ? "&err=" + Uri.EscapeDataString(error) : ""));
    }

    /// <summary>Sama nazwa pliku z formularza (bez ścieżki), bez znaków niedozwolonych w systemie plików.</summary>
    internal static string? CleanName(string raw)
    {
        var name = raw.Replace('\\', '/');
        name = name[(name.LastIndexOf('/') + 1)..].Trim();
        var bad = Path.GetInvalidFileNameChars().Concat(new[] { ':', '*', '?', '"', '<', '>', '|' }).ToHashSet();
        name = new string(name.Select(ch => bad.Contains(ch) || ch < ' ' ? '_' : ch).ToArray()).TrimEnd('.', ' ');
        if (name.Length > 200) name = name[..150] + Path.GetExtension(name)[..Math.Min(20, Path.GetExtension(name).Length)];
        return JailFileSystem.BadName(name) ? null : name;
    }

    /// <summary>Wolna nazwa: istniejącego pliku nie nadpisujemy - „zdjęcie (2).jpg”.</summary>
    internal static string FreeName(string dir, string name)
    {
        var path = Path.Combine(dir, name);
        if (!File.Exists(path) && !Directory.Exists(path)) return path;
        var stem = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        for (int i = 2; ; i++)
        {
            path = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!File.Exists(path) && !Directory.Exists(path)) return path;
        }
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
