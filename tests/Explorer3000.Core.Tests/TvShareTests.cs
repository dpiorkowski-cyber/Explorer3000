using System.Net;
using System.Security.Cryptography;
using System.Text;
using Explorer3000.Models;
using Explorer3000.Services.Sharing;

namespace Explorer3000.Core.Tests;

/// <summary>Widok na telewizor strony HTTPS: kafelki, przeglądanie na cały ekran i miniatury (<c>?thumb</c>).</summary>
public sealed class TvShareTests : IDisposable
{
    readonly string _base = Directory.CreateTempSubdirectory("e3k-tv-").FullName;
    readonly Func<string, int, byte[]?>? _thumbnailer = HttpsShareServer.Thumbnailer;

    public void Dispose()
    {
        HttpsShareServer.Thumbnailer = _thumbnailer;
        try { Directory.Delete(_base, true); } catch { }
    }

    string Tree()
    {
        var root = Path.Combine(_base, "Zdjęcia");
        Directory.CreateDirectory(Path.Combine(root, "Wakacje"));
        File.WriteAllBytes(Path.Combine(root, "a mały.jpg"), Jpeg(100));
        File.WriteAllBytes(Path.Combine(root, "b duży.jpg"), Jpeg(3 * 1024 * 1024));
        File.WriteAllBytes(Path.Combine(root, "c film.mp4"), new byte[64]);
        File.WriteAllText(Path.Combine(root, "d notatka.txt"), "tekst");
        File.WriteAllText(Path.Combine(root, "Wakacje", "x.png"), "nie obraz");
        return root;
    }

    static byte[] Jpeg(int size)
    {
        var data = new byte[size];
        data[0] = 0xFF;
        data[1] = 0xD8;
        data[2] = 0xFF;
        return data;
    }

    static SharedFolder Guest(string root) =>
        new() { Name = "TV", Path = root, Protocol = ShareProtocol.Https, Login = ShareLogin.Guest };

    static async Task<string> Html(HttpClient client, string url)
    {
        var r = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return await r.Content.ReadAsStringAsync();
    }

    [Fact]
    public async Task Tv_code_turns_on_tiles_and_the_choice_is_remembered()
    {
        var root = Tree();
        var share = new SharedFolder { Name = "TV", Path = root, Protocol = ShareProtocol.Https, User = "jan" };
        await using var s = await Https.Start(share, "tajne-haslo");
        var (client, _) = Https.Client();

        var code = s.Server.NewTvCode().Code;
        var login = await client.PostAsync(s.Base + "/_/login", Https.Form(("r", "/"), ("code", code)));
        Assert.Equal(HttpStatusCode.SeeOther, login.StatusCode);

        var html = await Html(client, s.Base + "/");
        Assert.Contains("class=\"tile f\"", html);
        Assert.Contains("/_/tv.css", html);
        Assert.Contains("action=\"/_/logout\"", html);
        Assert.Contains("/_/tv.css", await Html(client, s.Base + "/Wakacje/")); // zostaje w podfolderach

        var normal = await Html(client, s.Base + "/?tv=0");
        Assert.DoesNotContain("class=\"tile", normal);
        Assert.Contains("href=\"?tv=1\"", normal);
        Assert.DoesNotContain("class=\"tile", await Html(client, s.Base + "/"));
        Assert.Contains("class=\"tile", await Html(client, s.Base + "/?tv=1"));

        Assert.Contains(".grid", await Html(client, s.Base + "/_/tv.css"));
    }

    [Fact]
    public async Task Listing_has_tiles_actions_and_script_with_nonce()
    {
        var root = Tree();
        await using var s = await Https.Start(Guest(root), null);
        var (client, _) = Https.Client();

        var r = await client.GetAsync(s.Base + "/?tv=1");
        var html = await r.Content.ReadAsStringAsync();
        var csp = r.Headers.GetValues("Content-Security-Policy").First();
        var nonce = System.Text.RegularExpressions.Regex.Match(csp, "'nonce-([^']+)'").Groups[1].Value;
        Assert.NotEmpty(nonce);
        Assert.Contains("<script nonce=\"" + nonce + "\">", html);
        Assert.Contains("default-src 'none'", csp);

        // Foldery najpierw, potem pliki; zdjęcia i filmy otwierają podgląd i mają miniaturę.
        Assert.True(html.IndexOf("class=\"tile f\" href=\"Wakacje/\"", StringComparison.Ordinal)
                    < html.IndexOf("class=\"tile f\" href=\"a%20ma%C5%82y.jpg?view\"", StringComparison.Ordinal));
        Assert.Contains("data-src=\"a%20ma%C5%82y.jpg?thumb=480\"", html);
        Assert.Contains("data-src=\"c%20film.mp4?thumb=480\"", html);
        Assert.Contains("href=\"d%20notatka.txt\"", html);
        Assert.DoesNotContain("d%20notatka.txt?thumb", html);
        Assert.Contains("a%20ma%C5%82y.jpg?view&amp;slides", html); // pokaz od pierwszego zdjęcia
        Assert.DoesNotContain("id=\"up\"", html); // to już folder główny
        Assert.Contains("id=\"up\"", await Html(client, s.Base + "/Wakacje/?tv=1"));
    }

    [Fact]
    public async Task Listing_is_split_into_pages()
    {
        var root = Path.Combine(_base, "duzo");
        Directory.CreateDirectory(root);
        for (int i = 0; i < 130; i++) File.WriteAllText(Path.Combine(root, $"f{i:000}.txt"), "x");
        await using var s = await Https.Start(Guest(root), null);
        var (client, _) = Https.Client();

        var first = await Html(client, s.Base + "/?tv=1");
        Assert.Contains("f000.txt", first);
        Assert.DoesNotContain("f060.txt", first);
        Assert.Contains("href=\"?page=2\"", first);
        var last = await Html(client, s.Base + "/?page=99"); // poza zakresem = ostatnia
        Assert.Contains("f129.txt", last);
        Assert.DoesNotContain("f119.txt", last);
        Assert.Contains("href=\"?page=2\"", last);
        Assert.DoesNotContain("href=\"?page=4\"", last);
    }

    [Fact]
    public async Task Viewer_goes_back_to_the_listing_page_of_the_shown_file()
    {
        var root = Path.Combine(_base, "strony");
        Directory.CreateDirectory(Path.Combine(root, "album"));
        // Folder na liście liczy się do stron: 59 plików po nim domyka stronę 1.
        for (int i = 0; i < 70; i++) File.WriteAllBytes(Path.Combine(root, $"f{i:000}.jpg"), Jpeg(10));
        await using var s = await Https.Start(Guest(root), null);
        var (client, _) = Https.Client();
        await Html(client, s.Base + "/?tv=1");

        var first = await Html(client, s.Base + "/f058.jpg?view");
        Assert.Contains("id=\"back\" href=\"/\"", first);
        var second = await Html(client, s.Base + "/f059.jpg?view");
        Assert.Contains("id=\"back\" href=\"/?page=2\"", second);
        // Każdy plik niesie swoją stronę, więc po przewinięciu pilotem „Folder” też trafia we właściwą.
        Assert.Contains("data-name=\"f058.jpg\" data-back=\"/\"", second);
        Assert.Contains("data-name=\"f069.jpg\" data-back=\"/?page=2\"", second);
    }

    [Fact]
    public async Task Viewer_lists_all_media_of_the_folder_and_marks_the_current_one()
    {
        var root = Tree();
        await using var s = await Https.Start(Guest(root), null);
        var (client, _) = Https.Client();
        await client.GetAsync(s.Base + "/?tv=1");

        var html = await Html(client, s.Base + "/" + Uri.EscapeDataString("b duży.jpg") + "?view&slides");
        Assert.Contains("data-index=\"1\" data-slides=\"1\"", html);
        Assert.Contains("data-kind=\"image\" data-src=\"a%20ma%C5%82y.jpg\"", html);
        Assert.Contains("data-screen=\"b%20du%C5%BCy.jpg?thumb=1920\"", html);
        Assert.Contains("data-kind=\"video\" data-src=\"c%20film.mp4\"", html);
        Assert.DoesNotContain("notatka", html);
        Assert.Contains("id=\"back\" href=\"/\"", html);

        var again = await Html(client, s.Base + "/" + Uri.EscapeDataString("a mały.jpg") + "?view");
        Assert.Contains("data-index=\"0\" data-slides=\"0\"", again);
    }

    [Fact]
    public async Task Names_with_html_characters_stay_text()
    {
        if (OperatingSystem.IsWindows()) return; // te znaki są w nazwach tylko na Linuksie
        var root = Path.Combine(_base, "znaki");
        Directory.CreateDirectory(root);
        File.WriteAllBytes(Path.Combine(root, "<img src=x onerror=alert(1)>\".jpg"), Jpeg(10));
        await using var s = await Https.Start(Guest(root), null);
        var (client, _) = Https.Client();

        foreach (var url in new[] { "/?tv=1", "/" + Uri.EscapeDataString("<img src=x onerror=alert(1)>\".jpg") + "?view" })
        {
            var html = await Html(client, s.Base + url);
            Assert.DoesNotContain("<img src=x", html);
            Assert.Contains("&lt;img src=x onerror=alert(1)&gt;&quot;.jpg", html);
        }
    }

    [Fact]
    public async Task Thumbnails_without_a_thumbnailer_give_small_originals_only()
    {
        var root = Tree();
        HttpsShareServer.Thumbnailer = null;
        await using var s = await Https.Start(Guest(root), null);
        var (client, _) = Https.Client();

        var small = await client.GetAsync(s.Base + "/" + Uri.EscapeDataString("a mały.jpg") + "?thumb=480");
        Assert.Equal(HttpStatusCode.OK, small.StatusCode);
        Assert.Equal(100, (await small.Content.ReadAsByteArrayAsync()).Length);
        var big = s.Base + "/" + Uri.EscapeDataString("b duży.jpg");
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(big + "?thumb=480")).StatusCode);
        var screen = await client.GetAsync(big + "?thumb=1920"); // na cały ekran idzie oryginał
        Assert.Equal(3 * 1024 * 1024, (await screen.Content.ReadAsByteArrayAsync()).Length);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(s.Base + "/" + Uri.EscapeDataString("d notatka.txt") + "?thumb=480")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(s.Base + "/" + Uri.EscapeDataString("c film.mp4") + "?thumb=480")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(s.Base + "/nie-ma.jpg?thumb=480")).StatusCode);
    }

    [Fact]
    public async Task Thumbnailer_result_is_cached_until_the_file_changes()
    {
        var root = Tree();
        var calls = new List<(string Name, int Side)>();
        HttpsShareServer.Thumbnailer = (path, side) =>
        {
            if (!path.StartsWith(_base, StringComparison.Ordinal)) return null;
            lock (calls) calls.Add((Path.GetFileName(path), side));
            return Jpeg(20);
        };
        await using var s = await Https.Start(Guest(root), null);
        var (client, _) = Https.Client();
        var url = s.Base + "/" + Uri.EscapeDataString("b duży.jpg") + "?thumb=";

        var first = await client.GetAsync(url + "480");
        Assert.Equal("image/jpeg", first.Content.Headers.ContentType!.MediaType);
        Assert.Equal(20, (await first.Content.ReadAsByteArrayAsync()).Length);
        Assert.Equal("sandbox", first.Headers.GetValues("Content-Security-Policy").First());
        await client.GetAsync(url + "480");
        await client.GetAsync(url + "1920");
        await client.GetAsync(url + "7"); // inne rozmiary = kafelek
        Assert.Equal(new[] { ("b duży.jpg", 480), ("b duży.jpg", 1920) }, calls);

        File.SetLastWriteTimeUtc(Path.Combine(root, "b duży.jpg"), DateTime.UtcNow.AddDays(-3));
        await client.GetAsync(url + "480");
        Assert.Equal(3, calls.Count);
    }

    [Fact]
    public async Task Thumbnails_need_a_login()
    {
        var root = Tree();
        await using var s = await Https.Start(new SharedFolder { Name = "TV", Path = root, Protocol = ShareProtocol.Https, User = "jan" }, "tajne-haslo");
        var (client, _) = Https.Client();
        var r = await client.GetAsync(s.Base + "/" + Uri.EscapeDataString("a mały.jpg") + "?thumb=480");
        Assert.Equal(HttpStatusCode.SeeOther, r.StatusCode);
    }

    [Fact]
    public void Desktop_thumbnail_is_used_only_while_not_older_than_the_file()
    {
        if (OperatingSystem.IsWindows()) return;
        var file = Path.Combine(_base, "zdjęcie 1.jpg");
        File.WriteAllBytes(file, Jpeg(10));
        var written = File.GetLastWriteTimeUtc(file);
        var cache = Path.Combine(_base, "cache", "thumbnails", "large");
        Directory.CreateDirectory(cache);
        var name = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(new Uri(file).AbsoluteUri))).ToLowerInvariant() + ".png";
        File.WriteAllBytes(Path.Combine(cache, name), [1, 2, 3]);

        Assert.Equal(new byte[] { 1, 2, 3 }, TvThumbnails.FromDesktopCache(file, written, Path.Combine(_base, "cache")));
        File.SetLastWriteTimeUtc(Path.Combine(cache, name), written.AddMinutes(-5));
        Assert.Null(TvThumbnails.FromDesktopCache(file, written, Path.Combine(_base, "cache")));
    }
}
