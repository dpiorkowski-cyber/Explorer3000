using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Http;

namespace Explorer3000.Services.Sharing;

/// <summary>
/// Widok na telewizor (<see cref="TvPage"/>): włącza go logowanie kodem dla telewizora albo „?tv=1” na liście
/// (wyłącza „?tv=0”), zapamiętany w ciasteczku urządzenia. „?thumb=480|1920” na pliku = pomniejszony obraz.
/// </summary>
public sealed partial class HttpsShareServer
{
    /// <summary>
    /// Zmniejszanie obrazów, które daje program z oknem (ścieżka, dłuższy bok w pikselach → JPEG albo PNG, null = nie
    /// umie). Bez niego kafelki mają miniatury z bufora pulpitu, małe zdjęcia albo ikony.
    /// </summary>
    public static Func<string, int, byte[]?>? Thumbnailer { get; set; }

    /// <summary>Większe zdjęcie bez miniatury nie idzie na kafelek w całości (sto takich zatkałoby telewizor).</summary>
    const long MaxOriginalAsTile = 2 * 1024 * 1024;

    /// <summary>Sesje zalogowane kodem dla telewizora: bez wyboru na urządzeniu dostają kafelki.</summary>
    readonly ConcurrentDictionary<string, byte> _tvSessions = new();

    void TvByDefault(string session)
    {
        foreach (var old in _tvSessions.Keys.Where(k => !_sessions.ContainsKey(k)).ToList()) _tvSessions.TryRemove(old, out _);
        _tvSessions[session] = 0;
    }

    string TvCookie => _cookie + "tv";

    /// <summary>Wybór z adresu („?tv=1” / „?tv=0”, zapamiętywany), potem z ciasteczka, potem sposób zalogowania.</summary>
    bool IsTv(HttpContext c)
    {
        if (c.Request.Query.TryGetValue("tv", out var q))
        {
            bool on = q.ToString() != "0";
            var o = CookieOptions();
            o.MaxAge = TimeSpan.FromDays(365);
            c.Response.Cookies.Append(TvCookie, on ? "1" : "0", o);
            return on;
        }
        if (c.Request.Cookies.TryGetValue(TvCookie, out var v)) return v == "1";
        return c.Request.Cookies.TryGetValue(_cookie, out var session) && session != null && _tvSessions.ContainsKey(session);
    }

    static TvItem Item(FileSystemInfo e)
    {
        if (e is not FileInfo f) return new TvItem(e.Name, "folder", -1, false);
        long size = 0;
        try { size = f.Length; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return new TvItem(f.Name, SharePage.MediaKind(f.Name) ?? "file", size, ContentType(f.Name).Inline);
    }

    static string Nonce() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));

    static string ScriptPolicy(string nonce) =>
        $"default-src 'none'; style-src 'self'; img-src 'self'; media-src 'self'; script-src 'nonce-{nonce}'; form-action 'self'; frame-ancestors 'none'; base-uri 'none'";

    Task TvListAsync(HttpContext c, DirectoryInfo dir, string urlPath)
    {
        var items = SharePage.Sort(Entries(dir), SortOf(c)).Select(Item).ToList();
        int page = int.TryParse(c.Request.Query["page"], out var p) ? p : 1;
        var nonce = Nonce();
        return HtmlAsync(c, 200, TvPage.Listing(_share, urlPath, items, page, nonce), ScriptPolicy(nonce));
    }

    Task TvViewAsync(HttpContext c, FileInfo file, DirectoryInfo folder, string folderUrl)
    {
        // Kolejność jak na liście (z folderami), żeby wiedzieć, na której stronie jest który plik.
        var media = SharePage.Sort(Entries(folder), SortOf(c)).Select((e, n) => (e, n))
            .Where(x => x.e is FileInfo f && SharePage.MediaKind(f.Name) != null)
            .Select(x => Item(x.e) with { Page = x.n / TvPage.PageSize + 1 }).ToList();
        int i = Math.Max(0, media.FindIndex(m => m.Name == file.Name));
        if (media.Count == 0) media.Add(Item(file));
        var nonce = Nonce();
        return HtmlAsync(c, 200, TvPage.Viewer(_share, folderUrl, media, i, c.Request.Query.ContainsKey("slides"), nonce), ScriptPolicy(nonce));
    }

    async Task ThumbAsync(HttpContext c, IPAddress ip, FileInfo file)
    {
        int side = c.Request.Query["thumb"].ToString() == TvPage.ScreenSide.ToString() ? TvPage.ScreenSide : TvPage.TileSide;
        var kind = SharePage.MediaKind(file.Name);
        if (kind is not ("image" or "video")) { c.Response.StatusCode = 404; return; }
        var data = await TvThumbnails.GetAsync(file, side, kind == "image", c.RequestAborted).ConfigureAwait(false);
        if (data == null)
        {
            // Bez zmniejszenia: zdjęcie na cały ekran idzie w oryginale, na kafelek tylko małe.
            if (kind == "image" && (side == TvPage.ScreenSide || Item(file).Size <= MaxOriginalAsTile))
                await SendFileAsync(c, ip, file, log: side == TvPage.ScreenSide).ConfigureAwait(false);
            else c.Response.StatusCode = 404;
            return;
        }
        // Obraz na cały ekran to obejrzenie pliku - jak pobranie trafia do dziennika; kafelki nie.
        if (side == TvPage.ScreenSide) Log.Add(ShareEventKind.Transfer, ip, L.T($"Pobieranie: {Relative(file.FullName)}"));
        c.Response.ContentType = data.Length > 1 && data[0] == 0xFF && data[1] == 0xD8 ? "image/jpeg" : "image/png";
        c.Response.ContentLength = data.Length;
        c.Response.Headers.ContentSecurityPolicy = "sandbox";
        c.Response.Headers.CacheControl = "private, max-age=3600";
        if (!HttpMethods.IsHead(c.Request.Method)) await c.Response.Body.WriteAsync(data, c.RequestAborted).ConfigureAwait(false);
    }
}
