using System.Collections.Concurrent;
using System.Net;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using Explorer3000.Models;
using Microsoft.AspNetCore.Http;

namespace Explorer3000.Services.Sharing;

/// <summary>
/// WebDAV pod <c>/dav/</c> (ten sam port, certyfikat, hasło, prawa, blokada adresu i dziennik co strona): folder jako
/// dysk sieciowy - Windows „Mapuj dysk sieciowy”, Linux <c>davs://</c>, macOS „Połącz z serwerem”, aplikacje na iPhone.
/// <list type="bullet">
/// <item>logowanie Basic (tylko po TLS) użytkownikiem i hasłem udostępnienia; zły login liczy się w <see cref="LoginGuard"/>;
/// gość bez logowania i zawsze bez zapisu;</item>
/// <item>PROPFIND tylko Depth 0 / 1 (<c>infinity</c> = 403), GET / HEAD z zakresami, PUT strumieniowo przez plik tymczasowy,
/// DELETE, MKCOL, MOVE / COPY tylko w obrębie udostępnienia, LOCK / UNLOCK udawane (token bez blokady), PROPPATCH bez zmian;</item>
/// <item>„skrzynka”: tylko wysyłanie - PUT / MKCOL, lista pokazuje wyłącznie to, co wysłał ten sam adres, GET 403, plik
/// o zajętej nazwie trafia pod „nazwa (2)” (kolejne żądania tego klienta o tę nazwę idą do jego pliku).</item>
/// </list>
/// </summary>
public sealed partial class HttpsShareServer
{
    /// <summary>Ścieżka WebDAV na serwerze strony (adres do „Mapuj dysk sieciowy”: <c>https://komputer:port/dav</c>).</summary>
    public const string DavPrefix = "/dav";
    const string DavAllow = "OPTIONS, PROPFIND, PROPPATCH, GET, HEAD, PUT, DELETE, MKCOL, MOVE, COPY, LOCK, UNLOCK";
    const int DavMaxXml = 64 * 1024;
    static readonly TimeSpan DropOwnTime = TimeSpan.FromHours(24);
    static readonly StringComparer PathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    readonly ConcurrentDictionary<IPAddress, byte> _davLogged = new();
    /// <summary>Skrzynka: pliki i foldery wysłane przez dany adres (tylko je ten adres widzi i może nadpisać).</summary>
    readonly ConcurrentDictionary<string, (IPAddress Ip, DateTime At)> _dropOwn = new(PathComparer);
    /// <summary>Skrzynka: nazwa zajęta przez cudzy plik → „nazwa (2)” dla tego klienta (klucz: adres|ścieżka).</summary>
    readonly ConcurrentDictionary<string, string> _dropAlias = new(PathComparer);

    bool DavCanWrite => _share.Writable || _share.DropBox;

    static void DavHeaders(HttpContext c)
    {
        c.Response.Headers["DAV"] = "1, 2";
        c.Response.Headers["MS-Author-Via"] = "DAV";
        c.Response.Headers.Allow = DavAllow;
    }

    /// <summary>OPTIONS na dowolnej ścieżce albo PROPFIND na „/” - klient WebDAV Windows sprawdza tak serwer przed folderem.</summary>
    static bool DavProbe(HttpContext c, string path) =>
        HttpMethods.IsOptions(c.Request.Method) || (c.Request.Method == "PROPFIND" && path == "/");

    async Task DavRootProbeAsync(HttpContext c, IPAddress ip)
    {
        DavHeaders(c);
        if (HttpMethods.IsOptions(c.Request.Method))
        {
            c.Response.StatusCode = 200;
            return;
        }
        if (!await DavAuthAsync(c, ip).ConfigureAwait(false)) return;
        await DrainAsync(c).ConfigureAwait(false);
        // Sam korzeń serwera: kolekcja z jednym podfolderem „dav”.
        var b = MultistatusStart();
        var now = DateTime.UtcNow;
        AppendCollection(b, "/", "/", now);
        if (c.Request.Headers["Depth"].ToString() == "1") AppendCollection(b, DavPrefix + "/", "dav", now);
        await MultistatusEndAsync(c, b).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------- logowanie

    /// <summary>Basic po TLS; brak nagłówka = 401 bez liczenia próby (klienci pytają najpierw bez hasła).</summary>
    async Task<bool> DavAuthAsync(HttpContext c, IPAddress ip)
    {
        if (_share.Login == ShareLogin.Guest) return true;
        if (Guard.IsBlocked(ip))
        {
            c.Response.StatusCode = 403;
            return false;
        }
        var auth = c.Request.Headers.Authorization.ToString();
        if (!auth.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
        {
            Challenge(c);
            return false;
        }
        string user = "", pass = "";
        try
        {
            var raw = Encoding.UTF8.GetString(Convert.FromBase64String(auth[6..].Trim()));
            int colon = raw.IndexOf(':');
            if (colon >= 0)
            {
                user = raw[..colon];
                pass = raw[(colon + 1)..];
            }
        }
        catch (FormatException) { }
        // Windows bywa, że dokleja nazwę komputera / domeny: „KOMPUTER\jan”.
        user = user[(user.LastIndexOf('\\') + 1)..].Trim();
        bool ok = string.Equals(user, _share.User, StringComparison.OrdinalIgnoreCase) & SharePasswords.Matches(_password, pass);
        if (!ok)
        {
            await FailedAsync(ip, L.T($"Nieudane logowanie (WebDAV): {user}")).ConfigureAwait(false);
            if (Guard.IsBlocked(ip)) c.Response.StatusCode = 403;
            else Challenge(c);
            return false;
        }
        Guard.Succeeded(ip);
        if (_davLogged.TryAdd(ip, 0)) Log.Add(ShareEventKind.LoggedIn, ip, L.T($"Zalogowano (WebDAV): {user}"));
        return true;
    }

    static void Challenge(HttpContext c)
    {
        c.Response.StatusCode = 401;
        c.Response.Headers.WWWAuthenticate = "Basic realm=\"Explorer3000\", charset=\"UTF-8\"";
    }

    // ---------------------------------------------------------------- rozdzielanie metod

    async Task DavAsync(HttpContext c, IPAddress ip, string rel)
    {
        if (rel.Length == 0) rel = "/";
        DavHeaders(c);
        c.Response.Headers.CacheControl = "no-store";
        var method = c.Request.Method.ToUpperInvariant();
        if (method == "OPTIONS")
        {
            c.Response.StatusCode = 200;
            return;
        }
        if (!await DavAuthAsync(c, ip).ConfigureAwait(false)) return;
        try
        {
            switch (method)
            {
                case "PROPFIND": await PropfindAsync(c, ip, rel).ConfigureAwait(false); break;
                case "GET":
                case "HEAD": await DavGetAsync(c, ip, rel).ConfigureAwait(false); break;
                case "PUT": await PutAsync(c, ip, rel).ConfigureAwait(false); break;
                case "DELETE": DavDelete(c, ip, rel); break;
                case "MKCOL": Mkcol(c, ip, rel); break;
                case "MOVE":
                case "COPY": MoveOrCopy(c, ip, rel, move: method == "MOVE"); break;
                case "LOCK": await LockAsync(c, ip, rel).ConfigureAwait(false); break;
                case "UNLOCK": c.Response.StatusCode = DavFind(rel, ip) != null ? 204 : 404; break;
                case "PROPPATCH": await ProppatchAsync(c, ip, rel).ConfigureAwait(false); break;
                default: c.Response.StatusCode = 405; break;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Add(ShareEventKind.Error, ip, L.T($"WebDAV {method} {rel}: {ex.Message}"));
            if (!c.Response.HasStarted)
                c.Response.StatusCode = ex is BadHttpRequestException bad ? bad.StatusCode : ex is UnauthorizedAccessException ? 403 : DiskFull(ex) ? 507 : 409;
        }
        catch (OperationCanceledException)
        {
            // klient przerwał
        }
    }

    // ---------------------------------------------------------------- skrzynka

    bool Own(string full, IPAddress ip) =>
        _dropOwn.TryGetValue(full, out var o) && o.Ip.Equals(ip) && DateTime.UtcNow - o.At < DropOwnTime;

    void MarkOwn(string full, IPAddress ip) => _dropOwn[full] = (ip, DateTime.UtcNow);

    string DropAliasKey(IPAddress ip, string full) => ip + "|" + full;

    /// <summary>Ścieżka po zamianie nazwy zajętej przez cudzy plik („nazwa (2)” tego klienta).</summary>
    string DropActual(IPAddress ip, string full) => _dropAlias.TryGetValue(DropAliasKey(ip, full), out var a) ? a : full;

    /// <summary>
    /// Skrzynka: foldery po drodze podmienione tak jak ostatnia nazwa (<see cref="DropActual"/>) - klient dalej mówi
    /// „zdjęcia/…”, a pisze do swojego „zdjęcia (2)”.
    /// </summary>
    string DropParents(IPAddress ip, string rel)
    {
        if (!_share.DropBox) return rel;
        var parts = rel.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var real = _root.TrimEnd(Path.DirectorySeparatorChar);
        for (int i = 0; i < parts.Length - 1; i++)
        {
            if (ShareJail.BadName(parts[i])) return rel; // odrzuci ResolveNew
            real = DropActual(ip, Path.Combine(real, parts[i]));
            parts[i] = Path.GetFileName(real);
        }
        return "/" + string.Join("/", parts);
    }

    /// <summary>Czy w skrzynce ten adres widzi wpis: folder główny albo coś, co sam wysłał.</summary>
    bool DropVisible(FileSystemInfo i, IPAddress ip) => _jail.IsRoot(i) || Own(Path.GetFullPath(i.FullName).TrimEnd(Path.DirectorySeparatorChar), ip);

    /// <summary>
    /// Istniejący wpis pod ścieżką WebDAV z uwzględnieniem skrzynki (null = brak albo niewidoczny dla tego adresu).
    /// </summary>
    FileSystemInfo? DavFind(string rel, IPAddress ip)
    {
        if (!_share.DropBox) return Resolve(rel);
        var spot = _jail.ResolveNew(DropParents(ip, rel), out _);
        if (spot == null) return rel.Trim('/').Length == 0 ? new DirectoryInfo(_root) : null;
        var actual = DropActual(ip, spot.Value.Full);
        FileSystemInfo? info = Directory.Exists(actual) ? new DirectoryInfo(actual) : File.Exists(actual) ? new FileInfo(actual) : null;
        return info != null && DropVisible(spot.Value.Parent, ip) && DropVisible(info, ip) ? info : null;
    }

    // ---------------------------------------------------------------- PROPFIND

    async Task PropfindAsync(HttpContext c, IPAddress ip, string rel)
    {
        var depth = c.Request.Headers["Depth"].ToString().Trim();
        if (depth.Equals("infinity", StringComparison.OrdinalIgnoreCase))
        {
            // Całe drzewo w jednej odpowiedzi - na dużym folderze to sposób na obciążenie komputera.
            c.Response.StatusCode = 403;
            c.Response.ContentType = "application/xml; charset=utf-8";
            await c.Response.WriteAsync("<?xml version=\"1.0\" encoding=\"utf-8\"?><D:error xmlns:D=\"DAV:\"><D:propfind-finite-depth/></D:error>").ConfigureAwait(false);
            return;
        }
        await DrainAsync(c).ConfigureAwait(false);
        var target = DavFind(rel, ip);
        if (target == null) { c.Response.StatusCode = 404; return; }
        var b = MultistatusStart();
        var self = _share.DropBox && !_jail.IsRoot(target) ? DavHref(rel, target is DirectoryInfo) : null;
        AppendProps(b, target, self);
        if (depth != "0" && target is DirectoryInfo dir)
            foreach (var e in Entries(dir))
                // Skrzynka: adresy dzieci pod ścieżką, o którą klient pytał (folder mógł dostać „(2)”).
                if (!_share.DropBox || DropVisible(e, ip))
                    AppendProps(b, e, _share.DropBox ? DavHref(rel.TrimEnd('/') + "/" + e.Name, e is DirectoryInfo) : null);
        await MultistatusEndAsync(c, b).ConfigureAwait(false);
    }

    static StringBuilder MultistatusStart() =>
        new StringBuilder(4096).Append("<?xml version=\"1.0\" encoding=\"utf-8\"?><D:multistatus xmlns:D=\"DAV:\">");

    static async Task MultistatusEndAsync(HttpContext c, StringBuilder b)
    {
        b.Append("</D:multistatus>");
        c.Response.StatusCode = 207;
        c.Response.ContentType = "application/xml; charset=utf-8";
        if (HttpMethods.IsHead(c.Request.Method)) return;
        await c.Response.WriteAsync(b.ToString()).ConfigureAwait(false);
    }

    /// <summary>Adres wpisu w odpowiedzi: każdy człon zakodowany (polskie znaki, spacje), folder z „/” na końcu.</summary>
    static string DavHref(string urlPath, bool folder)
    {
        var parts = urlPath.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.EscapeDataString);
        var path = DavPrefix + "/" + string.Join("/", parts);
        if (folder && !path.EndsWith('/')) path += "/";
        return path;
    }

    static string X(string s)
    {
        // Znaki niedozwolone w XML (sterujące, U+FFFF w nazwie) psułyby całą odpowiedź; pary zastępcze (emoji) zostają.
        var clean = new string(s.Select(ch => XmlConvert.IsXmlChar(ch) || char.IsSurrogate(ch) ? ch : '?').ToArray());
        return SecurityElement.Escape(clean) ?? "";
    }

    const string LockProps =
        "<D:supportedlock><D:lockentry><D:lockscope><D:exclusive/></D:lockscope><D:locktype><D:write/></D:locktype></D:lockentry>"
        + "<D:lockentry><D:lockscope><D:shared/></D:lockscope><D:locktype><D:write/></D:locktype></D:lockentry></D:supportedlock><D:lockdiscovery/>";

    static void AppendCollection(StringBuilder b, string href, string name, DateTime time)
    {
        b.Append("<D:response><D:href>").Append(X(href)).Append("</D:href><D:propstat><D:prop>");
        b.Append("<D:displayname>").Append(X(name)).Append("</D:displayname><D:resourcetype><D:collection/></D:resourcetype>");
        b.Append("<D:creationdate>").Append(time.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'")).Append("</D:creationdate>");
        b.Append("<D:getlastmodified>").Append(time.ToString("R")).Append("</D:getlastmodified>");
        b.Append("</D:prop><D:status>HTTP/1.1 200 OK</D:status></D:propstat></D:response>");
    }

    void AppendProps(StringBuilder b, FileSystemInfo i, string? href)
    {
        bool dir = i is DirectoryInfo;
        DateTime created, modified;
        long length = 0;
        try
        {
            created = i.CreationTimeUtc;
            modified = FileDate.Utc(i);
            if (i is FileInfo f) length = f.Length;
        }
        catch
        {
            return; // usunięty w międzyczasie albo bez dostępu
        }
        href ??= DavHref(_jail.UrlPath(i), dir);
        var name = _jail.IsRoot(i) ? _share.Name : i.Name;
        b.Append("<D:response><D:href>").Append(X(href)).Append("</D:href><D:propstat><D:prop>");
        b.Append("<D:displayname>").Append(X(name)).Append("</D:displayname>");
        b.Append("<D:creationdate>").Append(created.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'")).Append("</D:creationdate>");
        b.Append("<D:getlastmodified>").Append(modified.ToString("R")).Append("</D:getlastmodified>");
        if (dir) b.Append("<D:resourcetype><D:collection/></D:resourcetype>");
        else
        {
            b.Append("<D:resourcetype/><D:getcontentlength>").Append(length).Append("</D:getcontentlength>");
            b.Append("<D:getcontenttype>").Append(X(Types.TryGetContentType(i.Name, out var t) ? t : "application/octet-stream")).Append("</D:getcontenttype>");
        }
        b.Append("<D:getetag>\"").Append(modified.Ticks.ToString("x")).Append('-').Append(length.ToString("x")).Append("\"</D:getetag>");
        b.Append(LockProps);
        b.Append("</D:prop><D:status>HTTP/1.1 200 OK</D:status></D:propstat></D:response>");
    }

    /// <summary>413 (Kestrel bierze kod z wyjątku, także poza obsługą błędów WebDAV).</summary>
    static BadHttpRequestException TooLarge() => new("Request body too large.", StatusCodes.Status413PayloadTooLarge);

    /// <summary>Treść żądania, której nie potrzebujemy (PROPFIND: zawsze wszystkie właściwości) - z limitem.</summary>
    static async Task DrainAsync(HttpContext c)
    {
        var buf = new byte[8192];
        long total = 0;
        int n;
        while ((n = await c.Request.Body.ReadAsync(buf, c.RequestAborted).ConfigureAwait(false)) > 0)
            if ((total += n) > DavMaxXml) throw TooLarge();
    }

    static async Task<XmlDocument?> ReadXmlAsync(HttpContext c)
    {
        using var ms = new MemoryStream();
        var buf = new byte[8192];
        int n;
        while ((n = await c.Request.Body.ReadAsync(buf, c.RequestAborted).ConfigureAwait(false)) > 0)
        {
            if (ms.Length + n > DavMaxXml) throw TooLarge();
            ms.Write(buf, 0, n);
        }
        if (ms.Length == 0) return null;
        ms.Position = 0;
        try
        {
            // Bez DTD i zewnętrznych encji (XXE).
            using var reader = XmlReader.Create(ms, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            var doc = new XmlDocument { XmlResolver = null };
            doc.Load(reader);
            return doc;
        }
        catch (XmlException)
        {
            return null;
        }
    }

    // ---------------------------------------------------------------- GET / HEAD

    async Task DavGetAsync(HttpContext c, IPAddress ip, string rel)
    {
        // Skrzynka: bez pobierania; HEAD tylko własnego pliku (Windows sprawdza nim plik zaraz po wysłaniu).
        if (_share.DropBox)
        {
            if (HttpMethods.IsHead(c.Request.Method) && DavFind(rel, ip) is FileInfo own)
            {
                c.Response.ContentLength = own.Length;
                c.Response.Headers.LastModified = (SharePage.Written(own) ?? DateTime.UnixEpoch).ToString("R");
                c.Response.StatusCode = 200;
            }
            else c.Response.StatusCode = 403;
            return;
        }
        var target = Resolve(rel);
        if (target == null) { c.Response.StatusCode = 404; return; }
        if (target is DirectoryInfo)
        {
            await PageAsync(c, 200, L.T("Dysk sieciowy (WebDAV)"), L.T("To jest adres dysku sieciowego (WebDAV) - podłącz go w menedżerze plików („Mapuj dysk sieciowy” w Windows, davs:// w Linuksie). Strona w przeglądarce jest pod adresem bez /dav.")).ConfigureAwait(false);
            return;
        }
        var file = (FileInfo)target;
        c.Response.Headers.ContentSecurityPolicy = "sandbox";
        var range = c.Request.Headers.Range.ToString();
        if (HttpMethods.IsGet(c.Request.Method) && (range.Length == 0 || range.StartsWith("bytes=0-", StringComparison.Ordinal)))
            Log.Add(ShareEventKind.Transfer, ip, L.T($"Pobieranie (WebDAV): {Relative(file.FullName)}"));
        var (type, _) = ContentType(file.Name);
        await Results.File(file.FullName, type, null, SharePage.Written(file) ?? DateTime.UnixEpoch, enableRangeProcessing: true).ExecuteAsync(c).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------- PUT

    async Task PutAsync(HttpContext c, IPAddress ip, string rel)
    {
        if (!DavCanWrite) { c.Response.StatusCode = 403; return; }
        if (c.Request.Headers.ContainsKey("Content-Range")) { c.Response.StatusCode = 400; return; } // częściowy PUT nieobsługiwany
        var spot = _jail.ResolveNew(DropParents(ip, rel), out bool parentMissing);
        if (spot == null) { c.Response.StatusCode = parentMissing ? 409 : 403; return; }
        var (parent, full) = spot.Value;
        if (_share.DropBox && !DropVisible(parent, ip)) { c.Response.StatusCode = 409; return; }
        var final = _share.DropBox ? DropActual(ip, full) : full;
        // Skrzynka: cudzy folder o tej nazwie jak cudzy plik - odpowiedź nie zdradza, że coś tu jest.
        if (Directory.Exists(final) && (!_share.DropBox || Own(final, ip))) { c.Response.StatusCode = 405; return; }
        bool existed = File.Exists(final);
        if (_share.DropBox && ShareJail.Exists(final) && !Own(final, ip))
        {
            // Cudzy plik o tej nazwie: nie nadpisujemy - „nazwa (2)”, a ten klient dalej pisze do swojego.
            final = ShareJail.FreeName(parent.FullName, Path.GetFileName(full));
            _dropAlias[DropAliasKey(ip, full)] = final;
            existed = false;
        }
        var temp = ShareJail.TempUploadPath(parent.FullName);
        long written;
        try
        {
            await using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
            {
                await c.Request.Body.CopyToAsync(fs, c.RequestAborted).ConfigureAwait(false);
                written = fs.Length;
            }
            if (existed && !OperatingSystem.IsWindows())
            {
                // Zastąpiony plik zachowuje prawa (wykonywalny, tylko właściciel); dyski bez praw uniksowych pomijamy.
                try { File.SetUnixFileMode(temp, File.GetUnixFileMode(final)); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            if (_share.DropBox && !existed)
            {
                // W międzyczasie ktoś mógł zapisać plik o tej nazwie - cudzego nie nadpisujemy.
                var wanted = final;
                final = ShareJail.MoveToFreeName(temp, parent.FullName, Path.GetFileName(final));
                if (final != wanted) _dropAlias[DropAliasKey(ip, full)] = final;
            }
            else File.Move(temp, final, overwrite: true); // PUT zastępuje
        }
        catch
        {
            try { File.Delete(temp); } catch { }
            throw;
        }
        if (_share.DropBox) MarkOwn(final, ip);
        // Windows najpierw zakłada pusty plik, potem wysyła treść - do dziennika tylko treść.
        if (written > 0) Log.Add(ShareEventKind.Transfer, ip, L.T($"Wysłano (WebDAV): {Relative(final)}"));
        c.Response.StatusCode = existed ? 204 : 201;
    }

    // ---------------------------------------------------------------- DELETE / MKCOL / MOVE / COPY

    void DavDelete(HttpContext c, IPAddress ip, string rel)
    {
        if (!_share.Writable) { c.Response.StatusCode = 403; return; }
        var target = Resolve(rel);
        if (target == null) { c.Response.StatusCode = 404; return; }
        if (_jail.IsRoot(target)) { c.Response.StatusCode = 403; return; }
        ShareJail.Delete(target.FullName); // dowiązania w środku usuwane jako dowiązania; podłączony dysk = odmowa (409)
        Log.Add(ShareEventKind.Transfer, ip, L.T($"Usunięto (WebDAV): {Relative(target.FullName)}"));
        c.Response.StatusCode = 204;
    }

    void Mkcol(HttpContext c, IPAddress ip, string rel)
    {
        if (!DavCanWrite) { c.Response.StatusCode = 403; return; }
        if (c.Request.ContentLength > 0 || c.Request.Headers.ContainsKey("Transfer-Encoding")) { c.Response.StatusCode = 415; return; }
        var spot = _jail.ResolveNew(DropParents(ip, rel), out bool parentMissing);
        if (spot == null) { c.Response.StatusCode = parentMissing ? 409 : 403; return; }
        var (parent, full) = spot.Value;
        if (_share.DropBox && !DropVisible(parent, ip)) { c.Response.StatusCode = 409; return; }
        var final = _share.DropBox ? DropActual(ip, full) : full;
        if (ShareJail.Exists(final))
        {
            if (!_share.DropBox || Own(final, ip)) { c.Response.StatusCode = 405; return; }
            // Skrzynka, cudzy wpis o tej nazwie: folder „nazwa (2)” tego klienta.
            final = ShareJail.FreeName(parent.FullName, Path.GetFileName(full));
            _dropAlias[DropAliasKey(ip, full)] = final;
        }
        Directory.CreateDirectory(final);
        if (_share.DropBox) MarkOwn(final, ip);
        Log.Add(ShareEventKind.Transfer, ip, L.T($"Nowy folder (WebDAV): {Relative(final)}"));
        c.Response.StatusCode = 201;
    }

    void MoveOrCopy(HttpContext c, IPAddress ip, string rel, bool move)
    {
        if (!_share.Writable) { c.Response.StatusCode = 403; return; }
        var src = Resolve(rel);
        if (src == null) { c.Response.StatusCode = 404; return; }
        if (_jail.IsRoot(src)) { c.Response.StatusCode = 403; return; }
        var destRel = DavDestination(c, out int error);
        if (destRel == null) { c.Response.StatusCode = error; return; }
        var spot = _jail.ResolveNew(destRel, out bool parentMissing);
        if (spot == null) { c.Response.StatusCode = parentMissing ? 409 : 403; return; }
        var dest = spot.Value.Full;
        var srcFull = Path.GetFullPath(src.FullName).TrimEnd(Path.DirectorySeparatorChar);
        if (ShareJail.SameEntry(srcFull, dest))
        {
            // Zmiana samej wielkości liter (Windows, dyski bez jej rozróżniania): cel „istnieje”, ale to ten sam plik.
            if (!move || srcFull == dest) { c.Response.StatusCode = 403; return; }
            var temp = ShareJail.TempUploadPath(Path.GetDirectoryName(srcFull)!);
            ShareJail.Rename(srcFull, temp);
            try { ShareJail.Rename(temp, dest); }
            catch
            {
                ShareJail.Rename(temp, srcFull);
                throw;
            }
            Log.Add(ShareEventKind.Transfer, ip, L.T($"Przeniesiono (WebDAV): {Relative(srcFull)} → {Relative(dest)}"));
            c.Response.StatusCode = 201;
            return;
        }
        // Folder do swojego podfolderu; cel będący folderem, w którym leży źródło (zastąpienie go skasowałoby też źródło).
        if (src is DirectoryInfo && _jail.Holds(srcFull, dest) || _jail.Holds(dest, srcFull)) { c.Response.StatusCode = 403; return; }
        bool exists = ShareJail.Exists(dest);
        bool overwrite = !c.Request.Headers["Overwrite"].ToString().Trim().Equals("F", StringComparison.OrdinalIgnoreCase);
        if (exists && !overwrite) { c.Response.StatusCode = 412; return; }
        // Wysyłanie przez plik tymczasowy („….e3k-part” i MOVE): zastępowany plik zachowuje prawa, jak przy PUT wprost.
        if (move && !OperatingSystem.IsWindows() && src is FileInfo && srcFull.EndsWith(FileCopy.PartSuffix, StringComparison.OrdinalIgnoreCase) && File.Exists(dest))
        {
            try { File.SetUnixFileMode(srcFull, File.GetUnixFileMode(dest)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        if (!_jail.Replace(src, dest, move, recursive: c.Request.Headers["Depth"].ToString().Trim() != "0"))
            Log.Add(ShareEventKind.Error, ip, L.T($"Nie udało się usunąć w całości poprzedniego: {Relative(dest)}"));
        Log.Add(ShareEventKind.Transfer, ip, move
            ? L.T($"Przeniesiono (WebDAV): {Relative(srcFull)} → {Relative(dest)}")
            : L.T($"Skopiowano (WebDAV): {Relative(srcFull)} → {Relative(dest)}"));
        c.Response.StatusCode = exists ? 204 : 201;
    }

    /// <summary>
    /// Cel MOVE / COPY z nagłówka Destination: ten sam serwer, ścieżka pod <c>/dav/</c>; odkodowana (człony z „..”,
    /// „\” i „:” odrzuca potem <see cref="ShareJail"/>). Null + kod błędu: 400 zły nagłówek, 502 inny serwer.
    /// </summary>
    internal static string? DavDestination(HttpContext c, out int error)
    {
        error = 400;
        var d = c.Request.Headers["Destination"].ToString().Trim();
        if (d.Length == 0) return null;
        string path;
        if (d.StartsWith('/')) path = d;
        else if (Uri.TryCreate(d, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp))
        {
            if (!string.Equals(u.Authority, c.Request.Host.Value, StringComparison.OrdinalIgnoreCase)
                && !(u.Port == c.Request.Host.Port && string.Equals(u.Host, c.Request.Host.Host, StringComparison.OrdinalIgnoreCase)))
            {
                error = 502;
                return null;
            }
            path = u.AbsolutePath;
        }
        else return null;
        int q = path.IndexOfAny(new[] { '?', '#' });
        if (q >= 0) path = path[..q];
        string decoded;
        try { decoded = Uri.UnescapeDataString(path); }
        catch { return null; }
        if (!(decoded == DavPrefix || decoded.StartsWith(DavPrefix + "/", StringComparison.Ordinal)))
        {
            error = 403;
            return null;
        }
        var rel = decoded[DavPrefix.Length..];
        if (rel.Split('/', StringSplitOptions.RemoveEmptyEntries).Any(ShareJail.BadName)) { error = 403; return null; }
        return rel.Length == 0 ? "/" : rel;
    }

    // ---------------------------------------------------------------- LOCK / PROPPATCH (udawane)

    static readonly Regex LockTokenIf = new(@"<(opaquelocktoken:[^>]+)>", RegexOptions.Compiled);

    /// <summary>
    /// Udawana blokada (jak proste serwery): token i poprawna odpowiedź dla Windows / macOS / Office, bez faktycznego
    /// blokowania. LOCK na nieistniejącym pliku zakłada pusty plik (RFC 4918).
    /// </summary>
    async Task LockAsync(HttpContext c, IPAddress ip, string rel)
    {
        if (!DavCanWrite) { c.Response.StatusCode = 403; return; }
        var doc = await ReadXmlAsync(c).ConfigureAwait(false);
        var target = DavFind(rel, ip);
        bool created = false;
        if (target == null)
        {
            var spot = _jail.ResolveNew(DropParents(ip, rel), out bool parentMissing);
            if (spot == null) { c.Response.StatusCode = parentMissing ? 409 : 403; return; }
            var (parent, full) = spot.Value;
            if (_share.DropBox && !DropVisible(parent, ip)) { c.Response.StatusCode = 409; return; }
            var path = _share.DropBox ? DropActual(ip, full) : full;
            if (File.Exists(path) || Directory.Exists(path))
            {
                // Istnieje, ale ten adres go nie widzi (skrzynka) - pusty plik pod wolną nazwą.
                path = ShareJail.FreeName(parent.FullName, Path.GetFileName(full));
                _dropAlias[DropAliasKey(ip, full)] = path;
            }
            await using (new FileStream(path, FileMode.CreateNew, FileAccess.Write)) { }
            if (_share.DropBox) MarkOwn(path, ip);
            created = true;
        }
        string token;
        string owner = "";
        if (doc == null)
        {
            // Odświeżenie blokady: token z nagłówka If.
            var m = LockTokenIf.Match(c.Request.Headers["If"].ToString());
            token = m.Success ? m.Groups[1].Value : "opaquelocktoken:" + Guid.NewGuid();
        }
        else
        {
            token = "opaquelocktoken:" + Guid.NewGuid();
            var ns = new XmlNamespaceManager(doc.NameTable);
            ns.AddNamespace("D", "DAV:");
            owner = doc.SelectSingleNode("//D:owner", ns)?.InnerXml ?? "";
        }
        var timeout = c.Request.Headers["Timeout"].ToString();
        var t = Regex.Match(timeout, @"Second-(\d{1,9})");
        var seconds = t.Success ? Math.Min(3600, long.Parse(t.Groups[1].Value)) : 3600;
        var href = DavHref(rel, target is DirectoryInfo);
        var b = new StringBuilder("<?xml version=\"1.0\" encoding=\"utf-8\"?><D:prop xmlns:D=\"DAV:\"><D:lockdiscovery><D:activelock>");
        b.Append("<D:locktype><D:write/></D:locktype><D:lockscope><D:exclusive/></D:lockscope><D:depth>0</D:depth>");
        if (owner.Length > 0) b.Append("<D:owner>").Append(owner).Append("</D:owner>");
        b.Append("<D:timeout>Second-").Append(seconds).Append("</D:timeout>");
        b.Append("<D:locktoken><D:href>").Append(X(token)).Append("</D:href></D:locktoken>");
        b.Append("<D:lockroot><D:href>").Append(X(href)).Append("</D:href></D:lockroot>");
        b.Append("</D:activelock></D:lockdiscovery></D:prop>");
        c.Response.StatusCode = created ? 201 : 200;
        c.Response.Headers["Lock-Token"] = "<" + token + ">";
        c.Response.ContentType = "application/xml; charset=utf-8";
        await c.Response.WriteAsync(b.ToString()).ConfigureAwait(false);
    }

    /// <summary>Zmiana właściwości (np. czasy plików Windows) - odpowiedź „zrobione” bez zmian na dysku.</summary>
    async Task ProppatchAsync(HttpContext c, IPAddress ip, string rel)
    {
        if (!DavCanWrite) { c.Response.StatusCode = 403; return; }
        var doc = await ReadXmlAsync(c).ConfigureAwait(false);
        var target = DavFind(rel, ip);
        if (target == null) { c.Response.StatusCode = 404; return; }
        var b = MultistatusStart();
        b.Append("<D:response><D:href>").Append(X(DavHref(rel, target is DirectoryInfo))).Append("</D:href>");
        var props = new List<XmlElement>();
        if (doc != null)
        {
            var ns = new XmlNamespaceManager(doc.NameTable);
            ns.AddNamespace("D", "DAV:");
            foreach (XmlNode n in doc.SelectNodes("//D:set/D:prop/* | //D:remove/D:prop/*", ns)!)
                if (n is XmlElement e) props.Add(e);
        }
        b.Append("<D:propstat><D:prop>");
        foreach (var e in props)
            b.Append('<').Append(e.Prefix.Length > 0 ? e.Prefix + ":" + e.LocalName : e.LocalName)
             .Append(e.NamespaceURI.Length > 0 ? " xmlns" + (e.Prefix.Length > 0 ? ":" + e.Prefix : "") + "=\"" + X(e.NamespaceURI) + "\"" : "")
             .Append("/>");
        b.Append("</D:prop><D:status>HTTP/1.1 200 OK</D:status></D:propstat></D:response>");
        await MultistatusEndAsync(c, b).ConfigureAwait(false);
    }
}
