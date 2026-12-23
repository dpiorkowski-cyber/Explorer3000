using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Explorer3000.Models;
using Explorer3000.Services.Sharing;

namespace Explorer3000.Core.Tests;

/// <summary>Wspólne dla testów strony HTTPS: certyfikat testowy, klient bez sprawdzania certyfikatu, surowe żądanie.</summary>
static class Https
{
    static readonly Lazy<X509Certificate2> _cert = new(() =>
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var tmp = req.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(1));
        return X509CertificateLoader.LoadPkcs12(tmp.Export(X509ContentType.Pfx), null);
    });

    public static X509Certificate2 Cert => _cert.Value;

    public static (HttpClient, CookieContainer) Client(bool cookies = true)
    {
        var jar = new CookieContainer();
        var h = new HttpClientHandler { AllowAutoRedirect = false, CookieContainer = jar, UseCookies = cookies, ServerCertificateCustomValidationCallback = (_, _, _, _) => true };
        return (new HttpClient(h) { Timeout = TimeSpan.FromSeconds(30) }, jar);
    }

    public static async Task<HttpServer> Start(SharedFolder share, string? password)
    {
        share.Port = TestPorts.Free();
        var srv = new HttpsShareServer(share, password, Cert);
        await srv.StartAsync(IPAddress.Loopback);
        return new HttpServer(srv, $"https://127.0.0.1:{share.Port}", share.Port);
    }

    /// <summary>Żądanie bez normalizacji ścieżki przez HttpClient (.. i %2e zostają).</summary>
    public static async Task<(int Status, string Text)> Raw(int port, string path)
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, port);
        using var ssl = new SslStream(tcp.GetStream(), false, (_, _, _, _) => true);
        await ssl.AuthenticateAsClientAsync("127.0.0.1");
        await ssl.WriteAsync(Encoding.UTF8.GetBytes($"GET {path} HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nConnection: close\r\n\r\n"));
        var text = await new StreamReader(ssl, Encoding.UTF8).ReadToEndAsync();
        return (int.TryParse(text.Split(' ').ElementAtOrDefault(1), out var s) ? s : 0, text);
    }

    public static FormUrlEncodedContent Form(params (string Key, string Value)[] fields) =>
        new(fields.ToDictionary(f => f.Key, f => f.Value));

    public static async Task<HttpResponseMessage> Dav(HttpClient http, string method, string url, string? auth = null, HttpContent? body = null, params (string, string)[] headers)
    {
        var req = new HttpRequestMessage(new HttpMethod(method), url) { Content = body };
        if (auth != null) req.Headers.Authorization = new AuthenticationHeaderValue("Basic", auth);
        foreach (var (k, v) in headers) req.Headers.TryAddWithoutValidation(k, v);
        return await http.SendAsync(req);
    }

    public static string Basic(string user, string pass) => Convert.ToBase64String(Encoding.UTF8.GetBytes(user + ":" + pass));

    public static bool IsXml(string s)
    {
        try { new System.Xml.XmlDocument().LoadXml(s); return true; }
        catch { return false; }
    }
}

sealed record HttpServer(HttpsShareServer Server, string Base, int Port) : IAsyncDisposable
{
    public ValueTask DisposeAsync() => Server.DisposeAsync();
}

/// <summary>
/// Odzyskane testy strony HTTPS udostępniania (httpstest, viewtest, agent-share): lista i pobieranie, logowanie,
/// wysyłanie, podgląd, WebDAV, kod dla telewizora, skrzynka. Serwery tylko na 127.0.0.1, port losowy.
/// Blokada po 5 złych hasłach: próby wpisywane wprost do <see cref="HttpsShareServer.Guard"/> (każde złe hasło przez
/// sieć to 1-5 s opóźnienia), przez sieć sprawdzane jedno złe hasło.
/// </summary>
public sealed class RecoveredHttpsShareTests : IDisposable
{
    readonly string _base = Directory.CreateTempSubdirectory("e3k-https-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_base, true); } catch { }
    }

    // ================================================================ httpstest

    string HttpsTree()
    {
        var outside = Path.Combine(_base, "outside");
        var root = Path.Combine(_base, "Udział ąę");
        Directory.CreateDirectory(outside);
        Directory.CreateDirectory(Path.Combine(root, "Podfolder"));
        Directory.CreateDirectory(Path.Combine(root, "Pusty"));
        File.WriteAllText(Path.Combine(outside, "secret.txt"), "TAJNE");
        File.WriteAllText(Path.Combine(root, "zażółć.txt"), "0123456789");
        File.WriteAllText(Path.Combine(root, "strona.html"), "<script>alert(1)</script>");
        File.WriteAllText(Path.Combine(root, "Podfolder", "a b.txt"), "w podfolderze");
        Directory.CreateSymbolicLink(Path.Combine(root, "link"), outside);
        return root;
    }

    [Fact]
    public async Task Guest_listing_downloads_zip_and_no_escape()
    {
        var root = HttpsTree();
        var outside = Path.Combine(_base, "outside");
        await using var s = await Https.Start(new SharedFolder { Name = "Gość", Path = root, Protocol = ShareProtocol.Https, Login = ShareLogin.Guest }, null);
        var (client, _) = Https.Client();
        var B = s.Base;

        var r = await client.GetAsync(B + "/");
        var html = await r.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Contains("zażółć.txt", html);
        Assert.DoesNotContain(">link<", html); // dowiązanie nie w liście
        Assert.True(r.Headers.TryGetValues("Content-Security-Policy", out var csp) && csp.First().Contains("default-src 'none'"));
        Assert.DoesNotContain("multipart", html); // bez formularza wysyłania
        Assert.False(r.Headers.Contains("Server"));
        Assert.Contains("href=\"strona.html\" download>", html);
        Assert.Contains("href=\"za%C5%BC%C3%B3%C5%82%C4%87.txt\" target=\"_blank\"><span", html); // tekst otwiera się w nowej karcie

        r = await client.GetAsync(B + "/" + Uri.EscapeDataString("zażółć.txt"));
        Assert.Equal("0123456789", await r.Content.ReadAsStringAsync());
        Assert.Null(r.Content.Headers.ContentDisposition);
        Assert.Equal("sandbox", r.Headers.GetValues("Content-Security-Policy").First());
        var req = new HttpRequestMessage(HttpMethod.Get, B + "/" + Uri.EscapeDataString("zażółć.txt"));
        req.Headers.Range = new RangeHeaderValue(2, 5);
        r = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.PartialContent, r.StatusCode);
        Assert.Equal("2345", await r.Content.ReadAsStringAsync());
        r = await client.GetAsync(B + "/strona.html");
        Assert.Equal("application/octet-stream", r.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", r.Content.Headers.ContentDisposition?.DispositionType);
        r = await client.GetAsync(B + "/Podfolder");
        Assert.Equal(HttpStatusCode.SeeOther, r.StatusCode);
        Assert.Equal("/Podfolder/", r.Headers.Location?.ToString());
        r = await client.GetAsync(B + "/Podfolder/" + Uri.EscapeDataString("a b.txt"));
        Assert.Equal("w podfolderze", await r.Content.ReadAsStringAsync());
        r = await client.GetAsync(B + "/link/secret.txt");
        Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);

        foreach (var p in new[] { "/../outside/secret.txt", "/..%2Foutside%2Fsecret.txt", "/%2e%2e/outside/secret.txt", "/..%5Coutside%5Csecret.txt",
                     "/Podfolder/../../outside/secret.txt", "/%2e%2e%5c%2e%2e%5coutside/secret.txt",
                     "/" + Uri.EscapeDataString(outside) + "/secret.txt", "/zażółć.txt:stream", "//outside/secret.txt",
                     "/..", "/.%2e/outside/secret.txt", "/etc/passwd", "/%2Fetc%2Fpasswd" })
        {
            var (status, body) = await Https.Raw(s.Port, p);
            Assert.False(body.Contains("TAJNE") || body.Contains("root:"), $"ucieczka {p}: {status}");
            // Kestrel skraca samo „/..” do „/” (lista udziału, nie folder wyżej) - dawniej oczekiwano kodu innego niż 200.
            if (p == "/..") Assert.True(status != 200 || (body.Contains("zażółć.txt") && !body.Contains("outside")), body);
            else Assert.NotEqual(200, status);
        }

        r = await client.GetAsync(B + "/?zip");
        using (var z = new ZipArchive(new MemoryStream(await r.Content.ReadAsByteArrayAsync())))
        {
            var names = z.Entries.Select(e => e.FullName).ToList();
            Assert.Contains("zażółć.txt", names);
            Assert.Contains("Podfolder/a b.txt", names);
            Assert.Contains("Pusty/", names);
            Assert.DoesNotContain(names, n => n.Contains("secret"));
            Assert.Equal("0123456789", new StreamReader(z.GetEntry("zażółć.txt")!.Open()).ReadToEnd());
        }
        Assert.Equal("Gość.zip", r.Content.Headers.ContentDisposition?.FileNameStar);

        r = await client.PostAsync(B + "/", new MultipartFormDataContent { { new StringContent("x"), "files", "nowy.txt" } });
        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        Assert.False(File.Exists(Path.Combine(root, "nowy.txt")));
        r = await client.GetAsync(B + "/_/login");
        Assert.Equal(HttpStatusCode.SeeOther, r.StatusCode);

        using (var plain = new HttpClient { Timeout = TimeSpan.FromSeconds(5) })
            await Assert.ThrowsAnyAsync<Exception>(() => plain.GetAsync($"http://127.0.0.1:{s.Port}/")); // zwykłe HTTP nie działa

        Assert.Equal(1, s.Server.ActiveConnections);
        Assert.Contains(s.Server.Log.Items, e => e.Kind == ShareEventKind.Transfer && e.Text.Contains("zażółć.txt"));
    }

    [Fact]
    public async Task Password_login_upload_origin_checks_qr_key_and_block()
    {
        var root = HttpsTree();
        var share = new SharedFolder { Name = "Dom", Path = root, Protocol = ShareProtocol.Https, Login = ShareLogin.Password, User = "jan", ReadOnly = false };
        await using var s = await Https.Start(share, "TajneHaslo123");
        var B = s.Base;
        var (c2, _) = Https.Client();

        var r = await c2.GetAsync(B + "/Podfolder/");
        Assert.Equal(HttpStatusCode.SeeOther, r.StatusCode);
        Assert.Equal("/_/login?r=%2FPodfolder%2F", r.Headers.Location?.ToString());
        r = await c2.GetAsync(B + "/" + Uri.EscapeDataString("zażółć.txt"));
        Assert.Equal(HttpStatusCode.SeeOther, r.StatusCode);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        r = await c2.PostAsync(B + "/_/login", Https.Form(("user", "jan"), ("password", "zle"), ("r", "/")));
        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        Assert.True(sw.ElapsedMilliseconds >= 900, $"{sw.ElapsedMilliseconds} ms"); // opóźnienie po złym haśle

        var lreq = new HttpRequestMessage(HttpMethod.Post, B + "/_/login") { Content = Https.Form(("user", "Jan"), ("password", "TajneHaslo123"), ("r", "/Podfolder/")) };
        lreq.Headers.Add("Origin", "https://evil.example");
        Assert.Equal(HttpStatusCode.BadRequest, (await c2.SendAsync(lreq)).StatusCode);

        r = await c2.PostAsync(B + "/_/login", Https.Form(("user", "Jan"), ("password", "TajneHaslo123"), ("r", "//evil.example/")));
        var setCookie = r.Headers.TryGetValues("Set-Cookie", out var sc) ? sc.First() : "";
        Assert.Equal(HttpStatusCode.SeeOther, r.StatusCode);
        Assert.Contains("secure", setCookie);
        Assert.Contains("httponly", setCookie);
        Assert.Contains("samesite=", setCookie);
        Assert.Equal("/", r.Headers.Location?.ToString()); // powrót tylko na tę stronę
        r = await c2.GetAsync(B + "/");
        var html = await r.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Contains("multipart", html);
        Assert.Contains("/_/logout", html);
        Assert.Equal("same-origin", r.Headers.GetValues("Referrer-Policy").First());

        // Jak przeglądarka telefonu: Origin i Sec-Fetch-Site.
        foreach (var (originHdr, siteHdr, expectOk, label) in new (string?, string?, bool, string)[]
        {
            (B, "same-origin", true, "Origin strony + same-origin"),
            ("null", "same-origin", true, "Origin null + same-origin"),
            (B, null, true, "sam Origin strony"),
            ("null", null, false, "sam Origin null"),
            ("https://evil.example", "cross-site", false, "obca strona cross-site"),
            (B, "cross-site", false, "cross-site mimo Origin"),
        })
        {
            var (cb, _) = Https.Client();
            var br = new HttpRequestMessage(HttpMethod.Post, B + "/_/login") { Content = Https.Form(("user", "jan"), ("password", "TajneHaslo123"), ("r", "/")) };
            if (originHdr != null) br.Headers.Add("Origin", originHdr);
            if (siteHdr != null) br.Headers.Add("Sec-Fetch-Site", siteHdr);
            var bres = await cb.SendAsync(br);
            bool isOk = bres.StatusCode == HttpStatusCode.SeeOther;
            Assert.True(isOk == expectOk, $"{label}: {(int)bres.StatusCode}");
            if (!isOk)
            {
                Assert.Equal("text/html", bres.Content.Headers.ContentType?.MediaType);
                Assert.True((await bres.Content.ReadAsStringAsync()).Length > 100, label);
            }
        }

        var form = new MultipartFormDataContent
        {
            { new ByteArrayContent(Encoding.UTF8.GetBytes("ucieczka")), "files", "../evil.txt" },
            { new ByteArrayContent(Encoding.UTF8.GetBytes("drugi")), "files", "zażółć.txt" },
        };
        var ureq = new HttpRequestMessage(HttpMethod.Post, B + "/Podfolder/") { Content = form };
        ureq.Headers.Add("Origin", B);
        r = await c2.SendAsync(ureq);
        Assert.Equal(HttpStatusCode.SeeOther, r.StatusCode);
        Assert.StartsWith("/Podfolder/?ok=2", r.Headers.Location!.ToString());
        Assert.True(File.Exists(Path.Combine(root, "Podfolder", "evil.txt"))); // nazwa ze ścieżką zapisana w folderze
        Assert.False(File.Exists(Path.Combine(root, "evil.txt")));
        r = await c2.PostAsync(B + "/Podfolder/", new MultipartFormDataContent { { new ByteArrayContent(Encoding.UTF8.GetBytes("trzeci")), "files", "zażółć.txt" } });
        Assert.Equal("drugi", File.ReadAllText(Path.Combine(root, "Podfolder", "zażółć.txt")));
        Assert.Equal("trzeci", File.ReadAllText(Path.Combine(root, "Podfolder", "zażółć (2).txt")));
        Assert.Empty(Directory.GetFiles(Path.Combine(root, "Podfolder"), "*.e3k-upload"));

        ureq = new HttpRequestMessage(HttpMethod.Post, B + "/") { Content = new MultipartFormDataContent { { new StringContent("x"), "files", "csrf.txt" } } };
        ureq.Headers.Add("Origin", "https://evil.example");
        Assert.Equal(HttpStatusCode.Forbidden, (await c2.SendAsync(ureq)).StatusCode);
        Assert.False(File.Exists(Path.Combine(root, "csrf.txt")));

        await c2.SendAsync(new HttpRequestMessage(HttpMethod.Post, B + "/_/logout"));
        Assert.Equal(HttpStatusCode.SeeOther, (await c2.GetAsync(B + "/")).StatusCode);

        var (c3, _) = Https.Client();
        r = await c3.GetAsync(B + "/Podfolder/?k=" + s.Server.Key);
        Assert.Equal(HttpStatusCode.SeeOther, r.StatusCode);
        Assert.Equal("/Podfolder/", r.Headers.Location?.ToString()); // klucz QR: przekierowanie bez klucza
        r = await c3.GetAsync(B + "/");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("same-origin", r.Headers.GetValues("Referrer-Policy").First()); // dawniej no-referrer - zob. HandleAsync

        var (c5, _) = Https.Client(cookies: false);
        c5.DefaultRequestHeaders.Add("Cookie", $"e3k{s.Port}=sfalszowany");
        Assert.Equal(HttpStatusCode.SeeOther, (await c5.GetAsync(B + "/")).StatusCode);

        // Blokada po 5 złych próbach: dobre hasło też odrzucone.
        for (int i = 0; i < LoginGuard.MaxFailures; i++) s.Server.Guard.Failed(IPAddress.Loopback);
        var (c4, _) = Https.Client();
        r = await c4.PostAsync(B + "/_/login", Https.Form(("user", "jan"), ("password", "TajneHaslo123")));
        Assert.Equal((HttpStatusCode)429, r.StatusCode);

        await s.Server.StopAsync();
        await Assert.ThrowsAnyAsync<Exception>(() => c3.GetAsync(B + "/")); // zatrzymany = nie odpowiada
        await s.Server.StartAsync(IPAddress.Loopback);
        Assert.True(s.Server.IsRunning); // ponowny start na tym samym porcie
    }

    [Fact]
    public async Task Bad_qr_key_is_rejected()
    {
        var root = HttpsTree();
        await using var s = await Https.Start(new SharedFolder { Name = "Dom", Path = root, Protocol = ShareProtocol.Https, Login = ShareLogin.Password, User = "jan" }, "TajneHaslo123");
        var (c4, _) = Https.Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await c4.GetAsync(s.Base + "/?k=zlyklucz")).StatusCode);
        Assert.Equal(HttpStatusCode.SeeOther, (await c4.GetAsync(s.Base + "/")).StatusCode);
    }

    // ================================================================ viewtest

    [Fact]
    public async Task Media_viewer_pages_navigation_and_session()
    {
        var dir = Path.Combine(_base, "view");
        Directory.CreateDirectory(dir);
        foreach (var n in new[] { "a.jpg", "b zdjęcie.png", "c.mp4", "d.txt", "e.zip", "f.mp3" }) File.WriteAllBytes(Path.Combine(dir, n), new byte[] { 1, 2, 3 });
        var (http, _) = Https.Client();

        await using (var s = await Https.Start(new SharedFolder { Name = "test", Path = dir, Protocol = ShareProtocol.Https, Login = ShareLogin.Guest }, null))
        {
            var b = s.Base + "/";
            var list = await http.GetStringAsync(b);
            Assert.Contains("href=\"a.jpg?view\" target=\"_blank\"", list);
            Assert.Contains("href=\"c.mp4?view\" target=\"_blank\"", list);
            Assert.Contains("href=\"d.txt\" target=\"_blank\"", list);
            Assert.Contains("href=\"e.zip\" download", list);

            var r = await http.GetAsync(b + "b%20zdj%C4%99cie.png?view");
            var html = await r.Content.ReadAsStringAsync();
            var csp = r.Headers.TryGetValues("Content-Security-Policy", out var v) ? string.Join(";", v) : "";
            var nonce = Regex.Match(csp, "'nonce-([^']+)'").Groups[1].Value;
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            Assert.Equal("text/html", r.Content.Headers.ContentType?.MediaType);
            Assert.Contains("<img src=\"b%20zdj%C4%99cie.png\"", html);
            Assert.Contains("id=\"prev\" class=\"nav\" href=\"a.jpg?view\"", html);
            Assert.Contains("id=\"next\" class=\"nav\" href=\"c.mp4?view\"", html);
            Assert.Contains("2 / 4", html);
            Assert.True(nonce.Length > 10, csp);
            Assert.Contains($"<script nonce=\"{nonce}\">", html);
            Assert.Contains("media-src 'self'", csp);
            Assert.Contains("class=\"vback\" href=\"/\"", html);

            var first = await http.GetStringAsync(b + "a.jpg?view");
            Assert.DoesNotContain("id=\"prev\"", first);
            Assert.Contains("id=\"next\"", first);
            var last = await http.GetStringAsync(b + "f.mp3?view");
            Assert.DoesNotContain("id=\"next\"", last);
            Assert.Contains("<audio src=\"f.mp3\"", last);
            Assert.Contains("<video src=\"c.mp4\"", await http.GetStringAsync(b + "c.mp4?view"));
            var raw = await http.GetAsync(b + "a.jpg");
            Assert.Equal("image/jpeg", raw.Content.Headers.ContentType?.MediaType);
            Assert.Null(raw.Content.Headers.ContentDisposition);
            Assert.Equal("text/plain", (await http.GetAsync(b + "d.txt?view")).Content.Headers.ContentType?.MediaType);

            Directory.CreateDirectory(Path.Combine(dir, "sub"));
            File.WriteAllBytes(Path.Combine(dir, "sub", "x.jpg"), new byte[] { 1 });
            var sub = await http.GetStringAsync(b + "sub/x.jpg?view");
            Assert.Contains("class=\"vback\" href=\"/sub/\"", sub);
            Assert.DoesNotContain("id=\"prev\"", sub);
            Assert.DoesNotContain("1 / 1", sub);
        }

        await using (var s = await Https.Start(new SharedFolder { Name = "test2", Path = dir, Protocol = ShareProtocol.Https, Login = ShareLogin.Password, User = "jan" }, "haslo12345678"))
        {
            var b = s.Base + "/";
            Assert.Equal(303, (int)(await http.GetAsync(b + "a.jpg?view")).StatusCode);
            var login = new HttpRequestMessage(HttpMethod.Post, b + "_/login") { Content = Https.Form(("user", "jan"), ("password", "haslo12345678"), ("r", "/")) };
            login.Headers.Add("Sec-Fetch-Site", "same-origin");
            var lr = await http.SendAsync(login);
            var setCookie = lr.Headers.TryGetValues("Set-Cookie", out var sc) ? string.Join(";", sc) : "";
            Assert.Equal(303, (int)lr.StatusCode);
            Assert.Contains("samesite=lax", setCookie, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("secure", setCookie);
            Assert.Contains("httponly", setCookie);
            Assert.Equal(HttpStatusCode.OK, (await http.GetAsync(b + "a.jpg?view")).StatusCode);
            var foreign = new HttpRequestMessage(HttpMethod.Post, b + "_/logout");
            foreign.Headers.Add("Sec-Fetch-Site", "cross-site");
            await http.SendAsync(foreign);
            Assert.Equal(HttpStatusCode.OK, (await http.GetAsync(b)).StatusCode); // wylogowanie z obcej strony nie działa
        }
    }

    // ================================================================ agent-share: WebDAV, telewizor, skrzynka

    const string Pass = "e3k-dav-789";
    static readonly string Polish = "zażółć gęślą jaźń.txt";

    string DavTree()
    {
        var dir = Path.Combine(_base, "dav");
        Directory.CreateDirectory(Path.Combine(dir, "sub"));
        File.WriteAllText(Path.Combine(dir, "a.txt"), "zawartość A");
        File.WriteAllBytes(Path.Combine(dir, "sub", "big.bin"), Enumerable.Range(0, 100_000).Select(i => (byte)(i % 256)).ToArray());
        File.WriteAllText(Path.Combine(dir, Polish), "polski plik");
        File.WriteAllText(Path.Combine(_base, "sekret.txt"), "poza folderem");
        return dir;
    }

    static SharedFolder DavShare(string dir, bool ro, ShareLogin login = ShareLogin.Password, bool drop = false) =>
        new() { Name = "dav", Path = dir, Protocol = ShareProtocol.Https, Login = login, User = "jan", ReadOnly = ro || drop, UploadOnly = drop };

    static StringContent Xml(string s) => new(s, Encoding.UTF8, "application/xml");

    const string LockBody = "<?xml version=\"1.0\" encoding=\"utf-8\"?><D:lockinfo xmlns:D=\"DAV:\"><D:lockscope><D:exclusive/></D:lockscope><D:locktype><D:write/></D:locktype><D:owner><D:href>jan</D:href></D:owner></D:lockinfo>";

    [Fact]
    public async Task WebDav_read_write_locks_and_path_protection()
    {
        var dir = DavTree();
        await using var s = await Https.Start(DavShare(dir, ro: false), Pass);
        var auth = Https.Basic("jan", Pass);
        var (http, _) = Https.Client(cookies: false);
        var url = s.Base + "/dav";

        var r = await http.GetAsync(s.Base + "/_/certyfikat.cer");
        var der = await r.Content.ReadAsByteArrayAsync();
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal(Https.Cert.Export(X509ContentType.Cert), der); // publiczny certyfikat bez logowania

        r = await Https.Dav(http, "OPTIONS", url + "/");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.True(r.Headers.TryGetValues("DAV", out var dav) && dav.First().Contains('2'));
        Assert.True(r.Headers.TryGetValues("MS-Author-Via", out var via) && via.First() == "DAV");
        r = await Https.Dav(http, "PROPFIND", url + "/", null, null, ("Depth", "0"));
        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        Assert.StartsWith("Basic", r.Headers.WwwAuthenticate.ToString());
        r = await Https.Dav(http, "PROPFIND", url + "/", auth, null, ("Depth", "0"));
        var xml = await r.Content.ReadAsStringAsync();
        Assert.Equal(207, (int)r.StatusCode);
        Assert.Contains("<D:collection/>", xml);
        Assert.DoesNotContain("a.txt", xml);
        r = await Https.Dav(http, "PROPFIND", url + "/", auth, Xml("<?xml version=\"1.0\"?><D:propfind xmlns:D=\"DAV:\"><D:allprop/></D:propfind>"), ("Depth", "1"));
        xml = await r.Content.ReadAsStringAsync();
        var encoded = Uri.EscapeDataString(Polish);
        Assert.Equal(207, (int)r.StatusCode);
        Assert.Contains($"<D:displayname>{Polish}</D:displayname>", xml);
        Assert.Contains("/dav/" + encoded, xml);
        Assert.Contains("/dav/sub/", xml);
        Assert.Contains("<D:getcontentlength>11</D:getcontentlength>", xml);
        Assert.Contains("GMT</D:getlastmodified>", xml);
        Assert.DoesNotContain("sekret", xml);
        Assert.True(Https.IsXml(xml));
        Assert.Equal(HttpStatusCode.Forbidden, (await Https.Dav(http, "PROPFIND", url + "/", auth, null, ("Depth", "infinity"))).StatusCode);
        r = await Https.Dav(http, "PROPFIND", url + "/" + encoded, auth, null, ("Depth", "0"));
        Assert.Equal(207, (int)r.StatusCode);
        Assert.Contains("<D:resourcetype/>", await r.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await Https.Dav(http, "PROPFIND", url + "/nie-ma.txt", auth, null, ("Depth", "0"))).StatusCode);

        var get = new HttpRequestMessage(HttpMethod.Get, url + "/sub/big.bin");
        get.Headers.Authorization = new AuthenticationHeaderValue("Basic", auth);
        get.Headers.Range = new RangeHeaderValue(1000, 1009);
        r = await http.SendAsync(get);
        var part = await r.Content.ReadAsByteArrayAsync();
        Assert.Equal(HttpStatusCode.PartialContent, r.StatusCode);
        Assert.Equal(10, part.Length);
        Assert.Equal((byte)(1000 % 256), part[0]);
        r = await Https.Dav(http, "GET", url + "/" + encoded, auth);
        Assert.Equal("polski plik", await r.Content.ReadAsStringAsync());

        // Zapis
        var big = RandomNumberGenerator.GetBytes(2 * 1024 * 1024);
        r = await Https.Dav(http, "PUT", url + "/sub/wysłany%202MB.bin", auth, new ByteArrayContent(big));
        var putPath = Path.Combine(dir, "sub", "wysłany 2MB.bin");
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        Assert.Equal(SHA256.HashData(big), SHA256.HashData(File.ReadAllBytes(putPath)));
        Assert.DoesNotContain(Directory.EnumerateFiles(Path.Combine(dir, "sub")), f => f.EndsWith(".e3k-upload"));
        r = await Https.Dav(http, "PUT", url + "/sub/wysłany%202MB.bin", auth, new ByteArrayContent(Encoding.UTF8.GetBytes("nowa treść")));
        Assert.Equal(HttpStatusCode.NoContent, r.StatusCode);
        Assert.Equal("nowa treść", File.ReadAllText(putPath));
        Assert.Equal(HttpStatusCode.Conflict, (await Https.Dav(http, "PUT", url + "/nie-ma/x.txt", auth, new StringContent("x"))).StatusCode);
        r = await Https.Dav(http, "MKCOL", url + "/Nowy%20folder%20ą", auth);
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        Assert.True(Directory.Exists(Path.Combine(dir, "Nowy folder ą")));
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await Https.Dav(http, "MKCOL", url + "/Nowy%20folder%20ą", auth)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Https.Dav(http, "MKCOL", url + "/a/b/c", auth)).StatusCode);
        r = await Https.Dav(http, "MOVE", url + "/sub/wysłany%202MB.bin", auth, null, ("Destination", url + "/Nowy%20folder%20%C4%85/przeniesiony.bin"));
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        Assert.False(File.Exists(putPath));
        Assert.True(File.Exists(Path.Combine(dir, "Nowy folder ą", "przeniesiony.bin")));
        r = await Https.Dav(http, "COPY", url + "/Nowy%20folder%20%C4%85/", auth, null, ("Destination", url + "/kopia/"));
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        Assert.True(File.Exists(Path.Combine(dir, "kopia", "przeniesiony.bin")));
        r = await Https.Dav(http, "COPY", url + "/a.txt", auth, null, ("Destination", url + "/kopia/przeniesiony.bin"), ("Overwrite", "F"));
        Assert.Equal(HttpStatusCode.PreconditionFailed, r.StatusCode);
        r = await Https.Dav(http, "COPY", url + "/a.txt", auth, null, ("Destination", url + "/kopia/przeniesiony.bin"));
        Assert.Equal(HttpStatusCode.NoContent, r.StatusCode);
        Assert.Equal("zawartość A", File.ReadAllText(Path.Combine(dir, "kopia", "przeniesiony.bin")));
        Assert.Equal(HttpStatusCode.Forbidden, (await Https.Dav(http, "MOVE", url + "/kopia/", auth, null, ("Destination", url + "/kopia/w-srodku/"))).StatusCode);
        r = await Https.Dav(http, "DELETE", url + "/kopia/", auth);
        Assert.Equal(HttpStatusCode.NoContent, r.StatusCode);
        Assert.False(Directory.Exists(Path.Combine(dir, "kopia")));
        Assert.Equal(HttpStatusCode.Forbidden, (await Https.Dav(http, "DELETE", url + "/", auth)).StatusCode);
        Assert.True(Directory.Exists(dir));

        // Blokady
        r = await Https.Dav(http, "LOCK", url + "/a.txt", auth, Xml(LockBody), ("Timeout", "Second-600"));
        var lockXml = await r.Content.ReadAsStringAsync();
        var token = r.Headers.TryGetValues("Lock-Token", out var lt) ? lt.First() : "";
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.StartsWith("<opaquelocktoken:", token);
        Assert.Contains("<D:activelock>", lockXml);
        Assert.Contains(">jan</D:href>", lockXml); // właściciel jako InnerXml (z xmlns:D)
        Assert.True(Https.IsXml(lockXml));
        r = await Https.Dav(http, "LOCK", url + "/a.txt", auth, null, ("If", $"({token})"));
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.True(r.Headers.TryGetValues("Lock-Token", out var lt2) && lt2.First() == token);
        Assert.Equal(HttpStatusCode.NoContent, (await Https.Dav(http, "UNLOCK", url + "/a.txt", auth, null, ("Lock-Token", token))).StatusCode);
        r = await Https.Dav(http, "LOCK", url + "/nowy-przez-lock.txt", auth, Xml(LockBody));
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        Assert.Equal(0, new FileInfo(Path.Combine(dir, "nowy-przez-lock.txt")).Length);
        r = await Https.Dav(http, "PROPPATCH", url + "/a.txt", auth, Xml("<?xml version=\"1.0\"?><D:propertyupdate xmlns:D=\"DAV:\" xmlns:Z=\"urn:schemas-microsoft-com:\"><D:set><D:prop><Z:Win32LastModifiedTime>Wed, 17 Dec 2026 10:00:00 GMT</Z:Win32LastModifiedTime></D:prop></D:set></D:propertyupdate>"));
        var ppXml = await r.Content.ReadAsStringAsync();
        Assert.Equal(207, (int)r.StatusCode);
        Assert.Contains("Win32LastModifiedTime", ppXml);
        Assert.True(Https.IsXml(ppXml));
        Assert.Equal("zawartość A", File.ReadAllText(Path.Combine(dir, "a.txt")));

        // Ochrona ścieżek
        int before = Directory.GetFiles(_base).Length;
        foreach (var bad in new[] { "/dav/../sekret.txt", "/dav/%2e%2e/sekret.txt", "/dav/sub/..%2f..%2fsekret.txt", "/dav/%2e%2e%5csekret.txt", "/dav/sub%5c..%5c..%5csekret.txt" })
        {
            r = await Https.Dav(http, "PROPFIND", s.Base + bad, auth, null, ("Depth", "1"));
            Assert.DoesNotContain("sekret", await r.Content.ReadAsStringAsync());
            r = await Https.Dav(http, "GET", s.Base + bad, auth);
            Assert.DoesNotContain("poza folderem", await r.Content.ReadAsStringAsync());
        }
        foreach (var bad in new[] { "/dav/../zlo1.txt", "/dav/%2e%2e/zlo2.txt", "/dav/sub/..%5c..%5czlo3.txt", "/dav/C:%5czlo4.txt", "/dav/sub/%2e%2e%2f%2e%2e%2fzlo5.txt" })
            await Https.Dav(http, "PUT", s.Base + bad, auth, new StringContent("zło"));
        Assert.Equal(before, Directory.GetFiles(_base).Length);
        Assert.DoesNotContain(Directory.GetFiles(dir), f => Path.GetFileName(f).StartsWith("zlo"));
        int moved = 0;
        foreach (var dest in new[] { url + "/../zlo6.txt", url + "/%2e%2e/zlo7.txt", "/dav/%2e%2e/zlo8.txt", url + "/sub%5c..%5c..%5czlo9.txt", s.Base + "/zlo10.txt" })
        {
            File.WriteAllText(Path.Combine(dir, "do-przeniesienia.txt"), "x");
            if ((await Https.Dav(http, "MOVE", url + "/do-przeniesienia.txt", auth, null, ("Destination", dest))).IsSuccessStatusCode) moved++;
        }
        Assert.Equal(0, moved);
        Assert.Equal(before, Directory.GetFiles(_base).Length);
        r = await Https.Dav(http, "MOVE", url + "/do-przeniesienia.txt", auth, null, ("Destination", "https://inny-serwer.example/dav/x.txt"));
        Assert.Equal(HttpStatusCode.BadGateway, r.StatusCode);
    }

    [Fact]
    public async Task WebDav_read_only_and_guest_cannot_write()
    {
        var dir = DavTree();
        var auth = Https.Basic("jan", Pass);
        var (http, _) = Https.Client(cookies: false);
        await using (var s = await Https.Start(DavShare(dir, ro: true), Pass))
        {
            var url = s.Base + "/dav";
            Assert.Equal(207, (int)(await Https.Dav(http, "PROPFIND", url + "/", auth, null, ("Depth", "1"))).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await Https.Dav(http, "GET", url + "/a.txt", auth)).StatusCode);
            var codes = new List<int>
            {
                (int)(await Https.Dav(http, "PUT", url + "/ro.txt", auth, new StringContent("x"))).StatusCode,
                (int)(await Https.Dav(http, "DELETE", url + "/a.txt", auth)).StatusCode,
                (int)(await Https.Dav(http, "MKCOL", url + "/ro-folder", auth)).StatusCode,
                (int)(await Https.Dav(http, "MOVE", url + "/a.txt", auth, null, ("Destination", url + "/b.txt"))).StatusCode,
                (int)(await Https.Dav(http, "COPY", url + "/a.txt", auth, null, ("Destination", url + "/c.txt"))).StatusCode,
                (int)(await Https.Dav(http, "LOCK", url + "/a.txt", auth, Xml(LockBody))).StatusCode,
                (int)(await Https.Dav(http, "PROPPATCH", url + "/a.txt", auth, Xml("<D:propertyupdate xmlns:D=\"DAV:\"/>"))).StatusCode,
            };
            Assert.All(codes, c => Assert.Equal(403, c));
            Assert.True(File.Exists(Path.Combine(dir, "a.txt")));
            Assert.False(File.Exists(Path.Combine(dir, "ro.txt")));
        }
        await using (var s = await Https.Start(DavShare(dir, ro: true, ShareLogin.Guest), null))
        {
            var url = s.Base + "/dav";
            var r = await Https.Dav(http, "PROPFIND", url + "/", null, null, ("Depth", "1"));
            Assert.Equal(207, (int)r.StatusCode);
            Assert.Contains("a.txt", await r.Content.ReadAsStringAsync());
            var codes = new[]
            {
                (int)(await Https.Dav(http, "PUT", url + "/gosc.txt", null, new StringContent("x"))).StatusCode,
                (int)(await Https.Dav(http, "PUT", url + "/gosc.txt", auth, new StringContent("x"))).StatusCode,
                (int)(await Https.Dav(http, "DELETE", url + "/a.txt")).StatusCode,
                (int)(await Https.Dav(http, "MKCOL", url + "/g")).StatusCode,
            };
            Assert.All(codes, c => Assert.Equal(403, c));
            Assert.False(File.Exists(Path.Combine(dir, "gosc.txt")));
            Assert.Throws<ShareException>(() => s.Server.NewTvCode()); // gość nie dostaje kodu
        }
    }

    static async Task<HttpResponseMessage> CodeLogin(HttpClient h, string baseUrl, string code)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, baseUrl + "/_/login") { Content = Https.Form(("code", code), ("r", "/")) };
        req.Headers.Add("Origin", baseUrl);
        return await h.SendAsync(req);
    }

    [Fact]
    public async Task Tv_code_login_one_time_expiring_and_not_bypassing_block()
    {
        var dir = DavTree();
        await using var s = await Https.Start(DavShare(dir, ro: false), Pass);
        var (tv, tvJar) = Https.Client();
        var loginPage = await (await tv.GetAsync(s.Base + "/_/login")).Content.ReadAsStringAsync();
        Assert.Contains("name=\"code\"", loginPage);
        Assert.Contains("inputmode=\"numeric\"", loginPage);
        var (code, until) = s.Server.NewTvCode();
        Assert.Equal(6, code.Length);
        Assert.All(code, c => Assert.True(char.IsDigit(c)));
        Assert.InRange(until, DateTime.UtcNow.AddMinutes(9.5), DateTime.UtcNow.AddMinutes(10.5));
        var r = await CodeLogin(tv, s.Base, code[..3] + " " + code[3..]);
        Assert.Equal(303, (int)r.StatusCode); // dobry kod (ze spacją)
        Assert.Equal(1, tvJar.Count);
        var (tv2, tv2Jar) = Https.Client();
        r = await CodeLogin(tv2, s.Base, code);
        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode); // jednorazowy
        Assert.Equal(0, tv2Jar.Count);
        var (code2, _) = s.Server.NewTvCode();
        r = await CodeLogin(tv2, s.Base, code2 == "000000" ? "000001" : "000000");
        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        r = await CodeLogin(tv2, s.Base, code2);
        Assert.Equal(303, (int)r.StatusCode); // zły kod nie unieważnia dobrego
        Assert.Equal(1, tv2Jar.Count);
        s.Server.Guard.Succeeded(IPAddress.Loopback); // każde złe hasło to 1-5 s opóźnienia - krócej
        s.Server.TvCodeLifetime = TimeSpan.FromMilliseconds(200);
        var (code3, _) = s.Server.NewTvCode();
        await Task.Delay(400);
        var (tv3, tv3Jar) = Https.Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await CodeLogin(tv3, s.Base, code3)).StatusCode);
        Assert.Equal(0, tv3Jar.Count);
        Assert.True(s.Server.Log.Items.Count(e => e.Kind == ShareEventKind.LoginFailed && e.Text.Contains("telewizor")) >= 2);

        // Blokada adresu: ani hasło, ani kod jej nie omijają.
        var (http, _) = Https.Client(cookies: false);
        var url = s.Base + "/dav/";
        Assert.Equal(207, (int)(await Https.Dav(http, "PROPFIND", url, Https.Basic("JAN", Pass), null, ("Depth", "0"))).StatusCode); // nazwa bez wielkości liter
        s.Server.TvCodeLifetime = TimeSpan.FromMinutes(10);
        var (tvc, _) = s.Server.NewTvCode();
        for (int i = 0; i < LoginGuard.MaxFailures; i++) s.Server.Guard.Failed(IPAddress.Loopback);
        Assert.Equal(HttpStatusCode.Forbidden, (await Https.Dav(http, "PROPFIND", url, Https.Basic("jan", Pass), null, ("Depth", "0"))).StatusCode);
        Assert.True(s.Server.Guard.IsBlocked(IPAddress.Loopback));
        Assert.Equal((HttpStatusCode)429, (await CodeLogin(Https.Client().Item1, s.Base, tvc)).StatusCode);
    }

    [Fact]
    public async Task Drop_box_accepts_uploads_without_overwriting_and_hides_content()
    {
        var dir = DavTree();
        await using var s = await Https.Start(DavShare(dir, ro: true, drop: true), Pass);
        var auth = Https.Basic("jan", Pass);
        var (http, _) = Https.Client(cookies: false);
        var (web, _) = Https.Client();
        var lreq = new HttpRequestMessage(HttpMethod.Post, s.Base + "/_/login") { Content = Https.Form(("user", "jan"), ("password", Pass), ("r", "/")) };
        lreq.Headers.Add("Origin", s.Base);
        await web.SendAsync(lreq);
        var page = await (await web.GetAsync(s.Base + "/")).Content.ReadAsStringAsync();
        Assert.Contains("type=\"file\"", page);
        Assert.DoesNotContain("a.txt", page);
        Assert.DoesNotContain("sub/", page);
        Assert.DoesNotContain("?zip", page);
        var r = await web.GetAsync(s.Base + "/a.txt");
        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        Assert.DoesNotContain("zawartość A", await r.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Forbidden, (await web.GetAsync(s.Base + "/sub/")).StatusCode);
        Assert.NotEqual("application/zip", (await web.GetAsync(s.Base + "/?zip")).Content.Headers.ContentType?.MediaType);
        var up = new HttpRequestMessage(HttpMethod.Post, s.Base + "/") { Content = new MultipartFormDataContent { { new ByteArrayContent(Encoding.UTF8.GetBytes("ze strony")), "files", "a.txt" } } };
        up.Headers.Add("Origin", s.Base);
        r = await web.SendAsync(up);
        Assert.Equal(303, (int)r.StatusCode);
        Assert.Equal("zawartość A", File.ReadAllText(Path.Combine(dir, "a.txt")));
        Assert.Equal("ze strony", File.ReadAllText(Path.Combine(dir, "a (2).txt")));

        var dropDav = s.Base + "/dav";
        r = await Https.Dav(http, "PUT", dropDav + "/a.txt", auth, new ByteArrayContent(Array.Empty<byte>()));
        await Https.Dav(http, "PUT", dropDav + "/a.txt", auth, new StringContent("przez dav"));
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        Assert.Equal("zawartość A", File.ReadAllText(Path.Combine(dir, "a.txt")));
        Assert.Equal("przez dav", File.ReadAllText(Path.Combine(dir, "a (3).txt"))); // drugi PUT do tego samego pliku
        Assert.False(File.Exists(Path.Combine(dir, "a (4).txt")));
        r = await Https.Dav(http, "PROPFIND", dropDav + "/a.txt", auth, null, ("Depth", "0"));
        Assert.Equal(207, (int)r.StatusCode);
        Assert.Contains("<D:getcontentlength>9</D:getcontentlength>", await r.Content.ReadAsStringAsync());
        r = await Https.Dav(http, "PROPFIND", dropDav + "/", auth, null, ("Depth", "1"));
        var dropList = await r.Content.ReadAsStringAsync();
        Assert.Equal(207, (int)r.StatusCode);
        Assert.Contains("<D:displayname>a (3).txt</D:displayname>", dropList); // tylko to, co wysłał ten klient
        Assert.DoesNotContain("big", dropList);
        Assert.DoesNotContain("/dav/sub/", dropList);
        Assert.DoesNotContain(">a.txt<", dropList);
        Assert.DoesNotContain("a (2).txt", dropList);
        Assert.Equal(HttpStatusCode.Forbidden, (await Https.Dav(http, "GET", dropDav + "/a.txt", auth)).StatusCode);
        r = await Https.Dav(http, "MKCOL", dropDav + "/od-jana", auth);
        var r2 = await Https.Dav(http, "PUT", dropDav + "/od-jana/zdjecie.jpg", auth, new StringContent("jpg"));
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        Assert.Equal(HttpStatusCode.Created, r2.StatusCode);
        Assert.True(File.Exists(Path.Combine(dir, "od-jana", "zdjecie.jpg")));
        r = await Https.Dav(http, "PUT", dropDav + "/sub/do-cudzego.txt", auth, new StringContent("x"));
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.False(File.Exists(Path.Combine(dir, "sub", "do-cudzego.txt")));
        var codes = new[]
        {
            (int)(await Https.Dav(http, "DELETE", dropDav + "/a%20(3).txt", auth)).StatusCode,
            (int)(await Https.Dav(http, "MOVE", dropDav + "/a%20(3).txt", auth, null, ("Destination", dropDav + "/b.txt"))).StatusCode,
            (int)(await Https.Dav(http, "COPY", dropDav + "/a.txt", auth, null, ("Destination", dropDav + "/c.txt"))).StatusCode,
        };
        Assert.All(codes, c => Assert.Equal(403, c));
        Assert.True(File.Exists(Path.Combine(dir, "a (3).txt")));
    }
}

/// <summary>
/// Odzyskane testy jednorazowych linków (agent-share). Serwer linków jest statyczny i bierze certyfikat z folderu
/// ustawień - stąd kolekcja z podmienionym folderem konfiguracji. Pominięte: „po ponownym uruchomieniu” (serwer
/// uruchamiany bez adresu słucha na wszystkich interfejsach).
/// </summary>
[Collection("SyncState")]
public sealed class RecoveredShareLinksTests : SyncTestBase
{
    [Fact]
    public async Task One_time_links_limits_expiry_revoke_and_folder_zip()
    {
        var oldSecrets = ShareManager.Secrets;
        ShareManager.Secrets = new MemSecretStore();
        var port = TestPorts.Free();
        var links = new List<ShareLink>();
        ShareLinks.Install(links, port);
        try
        {
            var dir = Dir("linki");
            Directory.CreateDirectory(Path.Combine(dir, "sub"));
            File.WriteAllText(Path.Combine(dir, "sub", "b.txt"), "b");
            File.WriteAllText(Path.Combine(dir, "a.txt"), "zawartość A");
            var polish = "zażółć gęślą jaźń.txt";
            var linkFile = Path.Combine(dir, polish);
            File.WriteAllText(linkFile, "polski plik");
            string LinkUrl(ShareLink l) => $"https://127.0.0.1:{port}/l/{l.Secret}";
            var (lhttp, _) = Https.Client();

            var l1 = await ShareLinks.CreateAsync(linkFile, TimeSpan.FromHours(24), 1, IPAddress.Loopback);
            Assert.True(l1.Secret!.Length >= 22);
            Assert.Equal(64, l1.SecretHash.Length);
            var json = JsonSerializer.Serialize(links);
            Assert.DoesNotContain(l1.Secret, json); // w ustawieniach tylko skrót
            Assert.Contains(l1.SecretHash, json);
            var r = await lhttp.GetAsync(LinkUrl(l1));
            var landing = await r.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            Assert.Contains(polish, landing);
            Assert.Contains("/get", landing);
            Assert.Equal(0, l1.Downloads); // strona nie zużywa pobrania
            Assert.Equal("no-referrer", r.Headers.GetValues("Referrer-Policy").First());
            r = await lhttp.GetAsync(LinkUrl(l1) + "/get");
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            Assert.Equal("polski plik", await r.Content.ReadAsStringAsync());
            Assert.Equal(1, l1.Downloads);
            Assert.Equal("attachment", r.Content.Headers.ContentDisposition?.DispositionType);
            Assert.Equal(HttpStatusCode.Gone, (await lhttp.GetAsync(LinkUrl(l1) + "/get")).StatusCode);
            Assert.Equal(HttpStatusCode.Gone, (await lhttp.GetAsync(LinkUrl(l1))).StatusCode);
            var resume = new HttpRequestMessage(HttpMethod.Get, LinkUrl(l1) + "/get");
            resume.Headers.Range = new RangeHeaderValue(3, null);
            r = await lhttp.SendAsync(resume);
            Assert.Equal(HttpStatusCode.PartialContent, r.StatusCode); // wznowienie po limicie
            Assert.Equal(1, l1.Downloads);
            Assert.DoesNotContain(l1, ShareLinks.Active);

            var l2 = await ShareLinks.CreateAsync(linkFile, TimeSpan.FromHours(1), 0, IPAddress.Loopback);
            int okCount = 0;
            for (int i = 0; i < 3; i++) if ((await lhttp.GetAsync(LinkUrl(l2) + "/get")).StatusCode == HttpStatusCode.OK) okCount++;
            Assert.Equal(3, okCount);
            Assert.Equal(3, l2.Downloads);
            Assert.Contains(l2, ShareLinks.Active);

            var l3 = await ShareLinks.CreateAsync(Path.Combine(dir, "sub"), TimeSpan.FromHours(1), 1, IPAddress.Loopback);
            r = await lhttp.GetAsync(LinkUrl(l3) + "/get");
            var zip = await r.Content.ReadAsByteArrayAsync();
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            Assert.Equal("PK", Encoding.ASCII.GetString(zip, 0, 2)); // folder jako zip
            Assert.Equal(1, l3.Downloads);

            // Termin przestawiony, a nie odczekany: przy obciążonym komputerze krótka ważność mijała przed pierwszym żądaniem.
            var l4 = await ShareLinks.CreateAsync(linkFile, TimeSpan.FromHours(1), 1, IPAddress.Loopback);
            Assert.InRange(l4.Expires - l4.Created, TimeSpan.FromHours(1), TimeSpan.FromMinutes(61));
            Assert.Equal(HttpStatusCode.OK, (await lhttp.GetAsync(LinkUrl(l4))).StatusCode);
            l4.Expires = DateTime.UtcNow.AddSeconds(-1);
            r = await lhttp.GetAsync(LinkUrl(l4) + "/get");
            Assert.Equal(HttpStatusCode.Gone, r.StatusCode);
            Assert.Equal(0, l4.Downloads);
            Assert.True(ShareLinks.Prune());
            Assert.DoesNotContain(l4, links);
            Assert.Contains(l2, links);

            var l5 = await ShareLinks.CreateAsync(linkFile, TimeSpan.FromHours(1), 1, IPAddress.Loopback);
            ShareLinks.Revoke(l5.Id);
            Assert.Equal(HttpStatusCode.NotFound, (await lhttp.GetAsync(LinkUrl(l5))).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await lhttp.GetAsync($"https://127.0.0.1:{port}/l/AAAAAAAAAAAAAAAAAAAAAA")).StatusCode);
            r = await lhttp.GetAsync($"https://127.0.0.1:{port}/l/{l2.Secret}/../../a.txt");
            Assert.True(r.StatusCode != HttpStatusCode.OK || !(await r.Content.ReadAsStringAsync()).Contains("zawartość A"));
            Assert.False(ShareLinks.CanLink(@"\\serwer\udzial\a.txt"));
            Assert.False(ShareLinks.CanLink("sftp://x/y"));
            Assert.False(ShareLinks.CanLink(Path.Combine(dir, "nie-ma.txt")));
            Assert.NotNull(ShareEdit.Validate(new SharedFolder { Name = "x", Path = dir, Protocol = ShareProtocol.Https, User = "jan", Port = port }, []));
            using (var plain = new HttpClient { Timeout = TimeSpan.FromSeconds(5) })
            {
                try { Assert.DoesNotContain(polish, await (await plain.GetAsync($"http://127.0.0.1:{port}/l/{l2.Secret}")).Content.ReadAsStringAsync()); }
                catch (HttpRequestException) { } // zwykłe HTTP nic nie pokazuje
            }
            var reloaded = JsonSerializer.Deserialize<List<ShareLink>>(JsonSerializer.Serialize(links))!;
            Assert.All(reloaded, l => Assert.Null(l.Secret));
            Assert.Null(ShareLinks.Url(reloaded[0])); // sekret nieznany - adresu nie da się pokazać
            foreach (var l in links.ToList()) ShareLinks.Revoke(l.Id);
            for (int i = 0; i < 20 && ShareLinks.IsRunning; i++) await Task.Delay(50);
            Assert.False(ShareLinks.IsRunning); // serwer zatrzymany, gdy nie ma linków
        }
        finally
        {
            await ShareLinks.StopAsync();
            await ShareLinks.SecretsCleanup;
            ShareLinks.Install(new List<ShareLink>(), ShareLinks.DefaultPort);
            ShareCertificate.Reset(null);
            ShareManager.Secrets = oldSecrets;
        }
    }
}
