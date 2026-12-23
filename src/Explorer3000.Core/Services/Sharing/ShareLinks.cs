using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Explorer3000.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;

namespace Explorer3000.Services.Sharing;

/// <summary>
/// Jednorazowe linki do pliku albo folderu (prawy klik → „Udostępnij link…”): <c>https://adres:port/l/sekret</c>,
/// bez hasła (sekret 128 bitów jest w linku), tylko w sieci lokalnej, z terminem ważności i limitem pobrań.
/// <list type="bullet">
/// <item>jeden ukryty serwer HTTPS na stałym porcie (<see cref="DefaultPort"/>, ten sam certyfikat co udostępnienia),
/// uruchamiany przy pierwszym linku i przy starcie programu, gdy są aktywne linki; zatrzymany, gdy żaden nie został;</item>
/// <item>w ustawieniach tylko skrót SHA-256 sekretu (serwer sprawdza po skrócie), sam sekret w magazynie haseł programu
/// (<see cref="ShareManager.Secrets"/>: Menedżer poświadczeń / Secret Service, przy haśle głównym zaszyfrowana baza) -
/// decyzja D21: po ponownym uruchomieniu adres da się znowu skopiować (<see cref="LoadSecrets"/>). Magazyn niedostępny
/// (brak, zablokowana baza) = link działa, tylko adresu nie widać (<see cref="CopyUnavailable"/>). Usunięcie, unieważnienie
/// i wygaśnięcie linku kasuje sekret; wpisy, których nie dało się skasować, sprząta <see cref="LoadSecrets"/> po terminie;</item>
/// <item>strona linku (nazwa, rozmiar, „Pobierz”) nie zużywa pobrania - liczy się dopiero pobranie (podglądy linków
/// w komunikatorach); folder = zip; zły sekret = 404 i próba w <see cref="LoginGuard"/>.</item>
/// </list>
/// Listę trzyma aplikacja (config.json); serwer tylko zwiększa licznik pobrań. Usuwanie wygasłych / wykorzystanych:
/// <see cref="Prune"/> w wątku aplikacji po zdarzeniu <see cref="Changed"/>.
/// </summary>
public static class ShareLinks
{
    public const int DefaultPort = 8444;
    /// <summary>Po wykorzystaniu limitu ten sam adres może jeszcze dociągać plik (wznowienie, zakresy) przez tyle czasu.</summary>
    static readonly TimeSpan ResumeGrace = TimeSpan.FromHours(1);

    static readonly object Gate = new();
    static List<ShareLink> _links = new();
    static int _port = DefaultPort;
    static LinkServer? _server;
    static int _creating;
    static Timer? _timer;

    public static ShareLog Log { get; } = new();

    /// <summary>
    /// Zmiana listy albo licznika pobrań (dowolny wątek): aplikacja w swoim wątku woła <see cref="Prune"/>, zapisuje
    /// ustawienia i odświeża pasek boczny.
    /// </summary>
    public static event Action? Changed;

    public static int Port => _port;

    /// <summary>Przy starcie programu: lista z config.json (ta sama instancja - zmiany idą prosto do ustawień) i port.</summary>
    public static void Install(List<ShareLink> links, int port)
    {
        lock (Gate)
        {
            _links = links;
            _port = port is >= 1024 and <= 65535 ? port : DefaultPort;
        }
        _timer ??= new Timer(_ => Tick(), null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));
    }

    /// <summary>Linki aktywne (ważne i z dostępnymi pobraniami), od najnowszego.</summary>
    public static IReadOnlyList<ShareLink> Active
    {
        get
        {
            var now = DateTime.UtcNow;
            lock (Gate) return _links.Where(l => l.IsActive(now)).OrderByDescending(l => l.Created).ToList();
        }
    }

    public static bool IsRunning => _server != null;

    /// <summary>Plik albo folder na tym komputerze, który można wysłać linkiem (nie dowiązanie, nie serwer, nie udział).</summary>
    public static bool CanLink(string? path)
    {
        if (string.IsNullOrEmpty(path) || path.StartsWith(@"\\", StringComparison.Ordinal) || path.Contains("://") || !Path.IsPathRooted(path))
            return false;
        FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
        return info.Exists && ShareJail.Visible(info);
    }

    /// <summary>Adres linku (null = sekret nieznany - zob. <see cref="CopyUnavailable"/> - albo brak adresu w sieci lokalnej).</summary>
    public static string? Url(ShareLink l, IReadOnlyList<LanAddress>? lan = null)
    {
        if (l.Secret == null) return null;
        var first = (lan ?? LanAddresses.Get()).FirstOrDefault();
        return first == null ? null : $"https://{first.Address}:{_port}/l/{l.Secret}";
    }

    /// <summary>
    /// Nowy link: sekret 128 bitów, w liście tylko jego skrót. Uruchamia serwer linków, gdy nie działa (zajęty port,
    /// zablokowana baza haseł = <see cref="ShareException"/>, link nie powstaje). Nie w wątku UI.
    /// </summary>
    public static async Task<ShareLink> CreateAsync(string path, TimeSpan valid, int maxDownloads, IPAddress? bind = null)
    {
        if (!CanLink(path)) throw new ShareException(L.T("Link można utworzyć tylko do istniejącego pliku albo folderu na tym komputerze."));
        var secret = Base64Url(RandomNumberGenerator.GetBytes(16));
        var link = new ShareLink
        {
            Path = Path.GetFullPath(path),
            IsFolder = Directory.Exists(path),
            Created = DateTime.UtcNow,
            Expires = DateTime.UtcNow + valid,
            MaxDownloads = Math.Max(0, maxDownloads),
            SecretHash = Hash(secret),
            Secret = secret,
        };
        // Do chwili dopisania linku serwer nie jest „bezczynny” (unieważnienie innego zatrzymałoby go w międzyczasie).
        lock (Gate) _creating++;
        try
        {
            await EnsureServerAsync(bind).ConfigureAwait(false);
            SaveSecret(link);
            lock (Gate) _links.Add(link);
        }
        finally
        {
            lock (Gate) _creating--;
        }
        Log.Add(ShareEventKind.Started, null, L.T($"Utworzono link: {link.Name}"));
        Raise();
        return link;
    }

    /// <summary>Unieważnienie: link przestaje działać od razu (usuwany z listy).</summary>
    public static void Revoke(string id)
    {
        ShareLink? removed;
        lock (Gate)
        {
            removed = _links.FirstOrDefault(l => l.Id == id);
            if (removed != null) _links.Remove(removed);
        }
        if (removed != null)
        {
            Log.Add(ShareEventKind.Stopped, null, L.T($"Unieważniono link: {removed.Name}"));
            ForgetSecrets(new[] { removed });
        }
        Raise();
        _ = StopIfIdleAsync();
    }

    /// <summary>Usuwa wygasłe i wykorzystane (w wątku aplikacji, przed zapisem ustawień). True = coś usunięto.</summary>
    public static bool Prune()
    {
        var now = DateTime.UtcNow;
        List<ShareLink> gone;
        lock (Gate)
        {
            gone = _links.Where(l => !l.IsActive(now) && !InGrace(l, now)).ToList();
            _links.RemoveAll(gone.Contains);
        }
        if (gone.Count == 0) return false;
        ForgetSecrets(gone);
        _ = StopIfIdleAsync();
        return true;
    }

    // ---------------------------------------------------------- sekrety w magazynie haseł (D21)

    /// <summary>
    /// Magazyn sekretów bez pytania o hasło główne: null, gdy go nie ma albo baza jest zablokowana. Widok „cichy” -
    /// odczyt sekretu linku to nie połączenie (nie liczy się do rozłączania przy blokadzie bazy).
    /// </summary>
    static ISecretStore? QuietStore()
    {
        var s = ShareManager.Secrets;
        if (s is VaultSecretStore v) return v.IsLocked ? null : v.Quiet;
        return s;
    }

    /// <summary>
    /// Zapis sekretu nowego linku (nie w wątku UI; przy zablokowanej bazie może poprosić o odblokowanie - tak jak hasła
    /// udostępnień). Błąd zapisu nie przerywa tworzenia linku: działa jak dawniej, tylko po ponownym uruchomieniu nie da się
    /// go skopiować. Jako „użytkownik” wpisu idzie termin ważności (sprzątanie w <see cref="LoadSecrets"/>).
    /// </summary>
    static void SaveSecret(ShareLink link)
    {
        if (link.Secret == null || ShareManager.Secrets is not { } store) return;
        try
        {
            store.Set(link.SecretTarget, HostsVault.LinkUser(link), link.Secret);
            link.SecretStored = true;
        }
        catch (Exception ex) { Log.Add(ShareEventKind.Error, null, L.T($"Adres linku nie został zapamiętany w magazynie haseł ({ex.Message}) - link działa, ale po ponownym uruchomieniu programu nie da się go skopiować.")); }
    }

    /// <summary>Ostatnie kasowanie sekretów w tle (do zaczekania w testach).</summary>
    public static Task SecretsCleanup { get; private set; } = Task.CompletedTask;

    /// <summary>Usunięcie sekretów (w tle - magazyn systemu bywa wolny). Zablokowana baza: zostają do sprzątnięcia po terminie.</summary>
    static void ForgetSecrets(IReadOnlyList<ShareLink> gone)
    {
        var targets = gone.Select(l => l.SecretTarget).ToList();
        foreach (var l in gone) l.SecretStored = false;
        if (ShareManager.Secrets == null) return;
        SecretsCleanup = Task.Run(() =>
        {
            if (QuietStore() is not { } store) return;
            foreach (var t in targets)
            {
                try { store.Delete(t); } catch { }
            }
        });
    }

    /// <summary>
    /// Wczytuje z magazynu haseł sekrety aktywnych linków, których adresu nie ma w pamięci (po ponownym uruchomieniu)
    /// - sekret musi pasować do skrótu z ustawień. Przy okazji kasuje wpisy linków po terminie (unieważnione przy
    /// zablokowanej bazie, wygasłe przy wyłączonym programie). Nie pyta o hasło główne, chyba że <paramref name="unlock"/>
    /// (przycisk „Odblokuj” w oknie linków). Nie w wątku UI. True = wczytano co najmniej jeden sekret.
    /// </summary>
    public static bool LoadSecrets(bool unlock = false)
    {
        if (unlock && ShareManager.Secrets is VaultSecretStore v && !v.EnsureUnlocked()) return false;
        if (QuietStore() is not { } store) return false;
        List<ShareLink> missing;
        lock (Gate) missing = _links.Where(l => l.Secret == null && l.SecretHash.Length == 64).ToList();
        bool loaded = false;
        foreach (var l in missing)
        {
            string? secret = null;
            try { secret = store.Get(l.SecretTarget); } catch { }
            if (secret != null && string.Equals(Hash(secret), l.SecretHash, StringComparison.OrdinalIgnoreCase))
            {
                l.Secret = secret;
                l.SecretStored = true;
                loaded = true;
            }
        }
        SweepSecrets(store);
        if (loaded) Raise();
        return loaded;
    }

    /// <summary>
    /// Kasuje wpisy linków po terminie (termin zapisany jako „użytkownik” wpisu). Tylko po terminie - ten sam magazyn może
    /// mieć wpisy innej instancji programu (inny folder ustawień), więc „nie ma na mojej liście” nie wystarcza.
    /// </summary>
    static void SweepSecrets(ISecretStore store)
    {
        IReadOnlyList<SecretEntry>? entries;
        try { entries = store.List(); } catch { return; }
        if (entries == null) return;
        var now = DateTime.UtcNow;
        HashSet<string> mine;
        lock (Gate) mine = _links.Select(l => l.SecretTarget).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var e in entries)
        {
            if (!e.Target.StartsWith(ShareLink.SecretPrefix, StringComparison.OrdinalIgnoreCase) || mine.Contains(e.Target)) continue;
            if (!DateTime.TryParse(e.User, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var expires)
                || expires.ToUniversalTime() > now) continue;
            try { store.Delete(e.Target); } catch { }
        }
    }

    /// <summary>
    /// Dlaczego „Kopiuj” jest nieaktywne (null = adres znany). Tekst do pokazania przy linku; <c>Locked</c> = baza haseł
    /// zablokowana (okno może zaproponować „Odblokuj” → <see cref="LoadSecrets"/> z <c>unlock: true</c>).
    /// </summary>
    public static (string Text, bool Locked)? CopyUnavailable(ShareLink l, IReadOnlyList<LanAddress>? lan = null)
    {
        if (l.Secret != null)
            return (lan ?? LanAddresses.Get()).Count > 0 ? null : (L.T("Ten komputer nie ma adresu w sieci lokalnej - czy jest podłączony do sieci?"), false);
        if (ShareManager.Secrets is VaultSecretStore v && v.IsLocked)
            return (L.T("Adres linku jest w bazie haseł, która jest zablokowana - odblokuj ją, żeby go skopiować. Link działa."), true);
        if (ShareManager.Secrets == null || ShareManager.Secrets is VaultSecretStore { System: null, IsEncrypted: false })
            return (L.T("Brak magazynu haseł - adres linku był widoczny tylko do zamknięcia programu. Link działa, ale skopiować go już się nie da."), false);
        return (L.T("Adresu tego linku nie ma w magazynie haseł (np. magazyn był niedostępny przy tworzeniu) - link działa, ale skopiować go się nie da."), false);
    }

    /// <summary>
    /// Przy starcie programu: adresy linków z magazynu haseł (bez pytania o hasło główne) i serwer tylko wtedy, gdy są
    /// aktywne linki. Błędy w dzienniku linków.
    /// </summary>
    public static async Task StartIfNeededAsync()
    {
        try { await Task.Run(() => LoadSecrets()).ConfigureAwait(false); } catch { }
        if (Active.Count == 0) return;
        try { await EnsureServerAsync(null).ConfigureAwait(false); }
        catch (Exception ex) { Log.Add(ShareEventKind.Error, null, ex.Message); }
    }

    public static async Task StopAsync()
    {
        LinkServer? s;
        lock (Gate)
        {
            s = _server;
            _server = null;
        }
        if (s != null) await s.StopAsync().ConfigureAwait(false);
    }

    static async Task StopIfIdleAsync()
    {
        // Pod tą samą blokadą co uruchamianie: nowy serwer nie zacznie słuchać, zanim stary nie zwolni portu.
        await StartGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var now = DateTime.UtcNow;
            bool idle;
            lock (Gate) idle = _creating == 0 && !_links.Any(l => l.IsActive(now) || InGrace(l, now));
            if (idle) await StopAsync().ConfigureAwait(false);
        }
        finally
        {
            StartGate.Release();
        }
    }

    static readonly SemaphoreSlim StartGate = new(1, 1);

    static async Task EnsureServerAsync(IPAddress? bind)
    {
        await StartGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_server != null) return;
            var cert = await Task.Run(() =>
            {
                if (ShareManager.NetworkCheck?.Invoke() is { } refused) throw new ShareException(refused);
                ShareManager.EnsureUnlockedForLinks();
                return ShareCertificate.Get(ShareManager.Secrets);
            }).ConfigureAwait(false);
            var server = new LinkServer(_port, cert, Log);
            await server.StartAsync(bind ?? IPAddress.Any).ConfigureAwait(false);
            lock (Gate) _server = server;
        }
        finally
        {
            StartGate.Release();
        }
    }

    static void Tick()
    {
        var now = DateTime.UtcNow;
        bool stale;
        lock (Gate) stale = _links.Any(l => !l.IsActive(now) && !InGrace(l, now));
        if (stale) Raise();
    }

    static void Raise()
    {
        try { Changed?.Invoke(); } catch { }
    }

    internal static string Hash(string secret) => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(secret)));

    static string Base64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    static bool InGrace(ShareLink l, DateTime now) =>
        l.UsedUp && now < l.Expires && l.LastDownloadIp != null && now - l.UsedUpAt < ResumeGrace;

    /// <summary>Link o tym sekrecie (porównanie skrótów w stałym czasie, po wszystkich linkach). Null = brak.</summary>
    internal static ShareLink? Find(string secret)
    {
        if (secret.Length is < 16 or > 64) return null;
        var given = Convert.FromHexString(Hash(secret));
        ShareLink? found = null;
        lock (Gate)
            foreach (var l in _links)
            {
                byte[] stored;
                try { stored = Convert.FromHexString(l.SecretHash); } catch { continue; }
                if (stored.Length == given.Length && CryptographicOperations.FixedTimeEquals(stored, given)) found = l;
            }
        return found;
    }

    /// <summary>
    /// Czy wolno pobrać i czy to liczy się do limitu. Liczy się każde żądanie z treścią (<paramref name="data"/>) poza
    /// dalszą częścią pliku (<paramref name="resume"/>) dla adresu, który już pobierał - inaczej limit obchodziłby
    /// nagłówek <c>Range</c>. Po wykorzystaniu limitu tylko takie dalsze części, przez godzinę.
    /// </summary>
    internal static (bool Allowed, bool Counted) TryDownload(ShareLink l, IPAddress ip, bool data, bool resume)
    {
        var now = DateTime.UtcNow;
        bool counted;
        lock (Gate)
        {
            if (!_links.Contains(l) || now >= l.Expires) return (false, false);
            bool known = l.DownloadIps.Contains(ip);
            counted = data && !(resume && known);
            if (l.UsedUp)
            {
                if (counted || !known || !InGrace(l, now)) return (false, false);
            }
            else if (counted)
            {
                l.Downloads++;
                l.DownloadIps.Add(ip);
                l.LastDownloadIp = ip;
                if (l.UsedUp) l.UsedUpAt = now;
            }
        }
        if (counted) Raise();
        return (true, counted);
    }

    internal static bool Usable(ShareLink l) => l.IsActive(DateTime.UtcNow);
}

/// <summary>Serwer jednorazowych linków (Kestrel): strona linku i pobieranie; tylko sieć lokalna, tylko TLS.</summary>
sealed class LinkServer
{
    readonly int _port;
    readonly X509Certificate2 _cert;
    readonly ShareLog _log;
    readonly ConcurrentSet _rejected = new();
    WebApplication? _app;

    public LoginGuard Guard { get; } = new();

    public LinkServer(int port, X509Certificate2 cert, ShareLog log)
    {
        _port = port;
        _cert = cert;
        _log = log;
    }

    public async Task StartAsync(IPAddress bind)
    {
        FtpsShareServer.EnsurePortFree(bind, _port);
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            Args = Array.Empty<string>(),
            ContentRootPath = AppContext.BaseDirectory,
            EnvironmentName = "Production",
        });
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new ShareLogProvider(_log));
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.AddServerHeader = false;
            k.Limits.MaxRequestBodySize = 16 * 1024;
            k.Limits.MaxConcurrentConnections = 32;
            var limit = new AddressLimit(16, _log); // połowa puli
            k.Listen(bind, _port, l => HttpsShareServer.LimitPerAddress(l, limit).UseHttps(_cert));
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
            throw new ShareException(L.T($"Serwer linków nie wystartował na porcie {_port}: {ex.Message}"));
        }
        _app = app;
        _log.Add(ShareEventKind.Started, null, L.T($"Uruchomiono serwer linków na porcie {_port}."));
    }

    public async Task StopAsync()
    {
        var app = _app;
        _app = null;
        if (app == null) return;
        try { using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3)); await app.StopAsync(cts.Token).ConfigureAwait(false); } catch { }
        try { await app.DisposeAsync().ConfigureAwait(false); } catch { }
        _log.Add(ShareEventKind.Stopped, null, L.T("Zatrzymano serwer linków (brak aktywnych linków)."));
    }

    async Task HandleAsync(HttpContext c)
    {
        var ip = c.Connection.RemoteIpAddress;
        var h = c.Response.Headers;
        h["X-Content-Type-Options"] = "nosniff";
        h["Referrer-Policy"] = "no-referrer"; // sekret w adresie nie wycieka dalej
        h["X-Frame-Options"] = "DENY";
        h.CacheControl = "no-store";
        if (!LanFilter.IsLocal(ip))
        {
            if (ip != null && _rejected.Add(ip)) _log.Add(ShareEventKind.Rejected, ip, L.T("Odrzucono połączenie spoza sieci lokalnej."));
            c.Response.StatusCode = 403;
            return;
        }
        ip = ip!.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip;
        var path = c.Request.Path.Value ?? "/";
        if (path == "/_/style.css")
        {
            c.Response.ContentType = "text/css; charset=utf-8";
            await c.Response.WriteAsync(SharePage.Css).ConfigureAwait(false);
            return;
        }
        if (!HttpMethods.IsGet(c.Request.Method) && !HttpMethods.IsHead(c.Request.Method)) { c.Response.StatusCode = 405; return; }
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is < 2 or > 3 || parts[0] != "l" || (parts.Length == 3 && parts[2] != "get"))
        {
            await PageAsync(c, 404, L.T("Nie znaleziono"), L.T("Nie ma takiego linku.")).ConfigureAwait(false);
            return;
        }
        if (Guard.IsBlocked(ip))
        {
            await PageAsync(c, 429, L.T("Zablokowano"), L.T($"Zbyt wiele nieudanych prób - spróbuj ponownie za {(int)LoginGuard.BlockTime.TotalMinutes} minut.")).ConfigureAwait(false);
            return;
        }
        var link = ShareLinks.Find(parts[1]);
        if (link == null)
        {
            var (delay, blocked) = Guard.Failed(ip);
            _log.Add(ShareEventKind.LoginFailed, ip, L.T("Zły albo nieistniejący link."));
            if (blocked) _log.Add(ShareEventKind.Blocked, ip, L.T($"Adres zablokowany na {(int)LoginGuard.BlockTime.TotalMinutes} min po zbyt wielu nieudanych logowaniach."));
            await Task.Delay(delay).ConfigureAwait(false);
            await PageAsync(c, 404, L.T("Nie znaleziono"), L.T("Nie ma takiego linku.")).ConfigureAwait(false);
            return;
        }
        // Plik / folder: dla pliku folder nadrzędny jako „więzienie”, dozwolony tylko ten jeden plik.
        var jail = new ShareJail(link.IsFolder ? link.Path : Path.GetDirectoryName(link.Path) ?? link.Path);
        var target = link.IsFolder ? jail.Resolve("/") : jail.Resolve("/" + Path.GetFileName(link.Path));
        if (target == null || target is DirectoryInfo != link.IsFolder)
        {
            await PageAsync(c, 410, L.T("Link nieaktualny"), L.T("Udostępniony plik albo folder już nie istnieje.")).ConfigureAwait(false);
            return;
        }
        if (parts.Length == 2)
        {
            if (!ShareLinks.Usable(link))
            {
                await PageAsync(c, 410, L.T("Link wygasł"), L.T("Ten link wygasł albo wykorzystano już limit pobrań. Poproś o nowy.")).ConfigureAwait(false);
                return;
            }
            var size = target is FileInfo f ? Fmt.Size(f.Length) : L.T("folder - pobierzesz go jako zip");
            int left = link.MaxDownloads > 0 ? link.MaxDownloads - link.Downloads : 0;
            await HtmlAsync(c, 200, SharePage.Link(link.Name, link.IsFolder, size, link.Expires, left, "/l/" + parts[1] + "/get")).ConfigureAwait(false);
            return;
        }

        bool data = !HttpMethods.IsHead(c.Request.Method), resume = !data;
        if (data && target is FileInfo source)
        {
            // Nieczytelny plik (prawa, zablokowany) nie może zużyć jednorazowego linku.
            try
            {
                using var probe = new FileStream(source.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.Add(ShareEventKind.Error, ip, L.T($"Nie udało się otworzyć pliku z linku: {link.Name} ({ex.Message})"));
                await PageAsync(c, 503, L.T("Plik niedostępny"), L.T("Nie udało się otworzyć udostępnionego pliku. Spróbuj później albo poproś o nowy link.")).ConfigureAwait(false);
                return;
            }
            // Jeden zakres od środka pliku to dalsza część; wszystko inne (też nieczytelny nagłówek) to cały plik.
            if (RangeHeaderValue.TryParse(c.Request.Headers.Range.ToString(), out var r) && r.Unit.Equals("bytes", StringComparison.OrdinalIgnoreCase)
                && r.Ranges.Count == 1 && r.Ranges.First().From is > 0 and var from)
            {
                resume = true;
                if (from >= source.Length && c.Request.Headers.IfRange.Count == 0) data = false; // 416 - nic nie wychodzi
            }
        }
        var (allowed, counted) = ShareLinks.TryDownload(link, ip, data, resume);
        if (!allowed)
        {
            await PageAsync(c, 410, L.T("Link wygasł"), L.T("Ten link wygasł albo wykorzystano już limit pobrań. Poproś o nowy.")).ConfigureAwait(false);
            return;
        }
        if (counted) _log.Add(ShareEventKind.Transfer, ip, L.T($"Pobieranie z linku: {link.Name} ({link.Downloads}{(link.MaxDownloads > 0 ? "/" + link.MaxDownloads : "")})"));
        if (target is FileInfo file)
        {
            c.Response.Headers.ContentSecurityPolicy = "sandbox";
            await Results.File(file.FullName, "application/octet-stream", file.Name, SharePage.Written(file) ?? DateTime.UnixEpoch, enableRangeProcessing: true)
                .ExecuteAsync(c).ConfigureAwait(false);
            return;
        }
        var dir = (DirectoryInfo)target;
        var name = link.Name + ".zip";
        c.Response.ContentType = "application/zip";
        c.Response.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment") { FileNameStar = name, FileName = HttpsShareServer.Ascii(name) }.ToString();
        if (HttpMethods.IsHead(c.Request.Method)) return;
        if (await HttpsShareServer.SendZipAsync(c, jail, dir).ConfigureAwait(false) is { } error)
            _log.Add(ShareEventKind.Error, ip, L.T($"Pobieranie folderu przerwane: {error.Message}"));
    }

    static Task PageAsync(HttpContext c, int status, string title, string text) => HtmlAsync(c, status, SharePage.Plain(title, text));

    static async Task HtmlAsync(HttpContext c, int status, string html)
    {
        c.Response.StatusCode = status;
        c.Response.ContentType = "text/html; charset=utf-8";
        c.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'self'; form-action 'none'; frame-ancestors 'none'; base-uri 'none'";
        if (HttpMethods.IsHead(c.Request.Method)) return;
        await c.Response.WriteAsync(html).ConfigureAwait(false);
    }

    sealed class ConcurrentSet
    {
        readonly System.Collections.Concurrent.ConcurrentDictionary<IPAddress, byte> _d = new();
        public bool Add(IPAddress ip) => _d.TryAdd(ip, 0);
    }
}
