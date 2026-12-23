using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Wersje testowe z prywatnego repozytorium: token tylko do API (nie do serwera z plikami), tylko w magazynie haseł,
/// i zwykłe aktualizacje bez poświadczeń.
/// </summary>
[Collection("UpdateAccess")] // wspólny UpdateAccess.Secrets
public sealed class UpdateAccessTests : IDisposable
{
    const string Repo = "wlasciciel/Program-testy";
    static readonly string Token = "github_pat_" + new string('x', 24); // składany, żeby skan sekretów nie brał go za prawdziwy

    readonly string _dir = Path.Combine(Path.GetTempPath(), "e3k-access-" + Guid.NewGuid().ToString("N")[..8]);
    readonly List<Server> _servers = new();
    readonly MemoryStore _store = new();

    public UpdateAccessTests()
    {
        Directory.CreateDirectory(_dir);
        UpdateAccess.Secrets = _store;
    }

    public void Dispose()
    {
        UpdateAccess.Secrets = null;
        foreach (var s in _servers) s.Dispose();
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    sealed class MemoryStore : ISecretStore
    {
        public readonly Dictionary<string, string> Items = new();
        public string? Get(string target) => Items.GetValueOrDefault(target);
        public void Set(string target, string user, string secret) => Items[target] = secret;
        public void Delete(string target) => Items.Remove(target);
    }

    /// <summary>Serwer HTTP: odpowiedź wybiera funkcja ze ścieżki, a całe żądania (z nagłówkami) zostają do sprawdzenia.</summary>
    sealed class Server : IDisposable
    {
        readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        public readonly List<string> Requests = new();
        public Uri Url { get; }

        public Server(Func<string, (int Code, string Headers, byte[] Body)> answer)
        {
            _listener.Start();
            Url = new Uri($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/");
            _ = Task.Run(async () =>
            {
                while (true)
                {
                    TcpClient client;
                    try { client = await _listener.AcceptTcpClientAsync(); }
                    catch { return; }
                    using (client)
                    {
                        var stream = client.GetStream();
                        var text = "";
                        var buffer = new byte[4096];
                        while (!text.Contains("\r\n\r\n"))
                        {
                            int n = await stream.ReadAsync(buffer);
                            if (n == 0) break;
                            text += Encoding.ASCII.GetString(buffer, 0, n);
                        }
                        if (text.Length == 0) continue;
                        lock (Requests) Requests.Add(text);
                        var (code, headers, body) = answer(text.Split(' ')[1]);
                        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {code} X\r\nContent-Length: {body.Length}\r\nConnection: close\r\n{headers}\r\n"));
                        await stream.WriteAsync(body);
                    }
                }
            });
        }

        public void Dispose() => _listener.Stop();
    }

    Server Serve(Func<string, (int, string, byte[])> answer)
    {
        var s = new Server(answer);
        _servers.Add(s);
        return s;
    }

    static UpdateAccess Access(Server api) => new(Repo, Token) { Api = api.Url };

    static string Sha(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    // 999: w testach „obecna wersja” to wersja programu uruchamiającego testy.
    static byte[] Releases(string assetUrl, byte[] file, string tag = "v999.0.0-experimental.2") => JsonSerializer.SerializeToUtf8Bytes(new[]
    {
        new
        {
            tag_name = tag, draft = false, prerelease = true, html_url = "https://github.com/x", body = "polski\n---\nenglish",
            assets = new[] { new { name = "plik.deb", url = assetUrl, browser_download_url = "https://example.invalid/przegladarka", size = file.Length, digest = "sha256:" + Sha(file) } },
        },
    });

    static bool IsDeb(string name) => name.EndsWith(".deb", StringComparison.Ordinal);

    // ---------------------------------------------------------- token tylko do API

    [Fact]
    public async Task Download_SendsTokenToApi_ButNotToTheRedirectedServer()
    {
        var file = "pakiet"u8.ToArray();
        var files = Serve(_ => (200, "", file));
        Server api = null!;
        api = Serve(path => path.EndsWith("/releases?per_page=30", StringComparison.Ordinal)
            ? (200, "", Releases(api.Url + "repos/x/releases/assets/7", file))
            : (302, $"Location: {files.Url}plik?podpis=1\r\n", []));

        var info = await Updates.CheckPrivateAsync(Access(api), IsDeb);
        Assert.NotNull(info);
        Assert.True(info.IsPrivate);
        Assert.Equal("999.0.0-experimental.2", info.Label);
        var path = await Updates.DownloadAsync(info, null, _dir, TimeSpan.FromSeconds(5), default);

        Assert.Equal(file, File.ReadAllBytes(path));
        Assert.Equal(2, api.Requests.Count);
        Assert.All(api.Requests, r => Assert.Contains("Authorization: Bearer " + Token, r));
        Assert.Contains("GET /repos/x/releases/assets/7 ", api.Requests[1]);
        Assert.Contains("Accept: application/octet-stream", api.Requests[1]);
        var last = Assert.Single(files.Requests);
        Assert.DoesNotContain("Authorization", last, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Token, last);
    }

    [Fact]
    public async Task Download_WithWrongSum_IsRejected()
    {
        Server api = null!;
        api = Serve(path => path.Contains("/assets/") ? (200, "", "podmieniony"u8.ToArray()) : (200, "", Releases(api.Url + "assets/7", "pakiet"u8.ToArray())));
        var info = await Updates.CheckPrivateAsync(Access(api), IsDeb);
        await Assert.ThrowsAsync<InvalidDataException>(() => Updates.DownloadAsync(info!, null, _dir, TimeSpan.FromSeconds(5), default));
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public async Task RenamedRepository_RedirectInsideApi_KeepsToken()
    {
        Server api = null!;
        api = Serve(path => path.StartsWith("/repositories/1/", StringComparison.Ordinal) ? (200, "", "[]"u8.ToArray()) : (301, $"Location: {api.Url}repositories/1/releases\r\n", []));
        await Access(api).CheckAsync();
        Assert.Equal(2, api.Requests.Count);
        Assert.Contains("Bearer " + Token, api.Requests[1]);
    }

    [Fact]
    public async Task AssetAddressOutsideApi_GetsNoToken()
    {
        var file = "pakiet"u8.ToArray();
        var other = Serve(_ => (200, "", file));
        var api = Serve(_ => (200, "", Releases(other.Url + "plik", file)));
        var info = await Updates.CheckPrivateAsync(Access(api), IsDeb);
        await Updates.DownloadAsync(info!, null, _dir, TimeSpan.FromSeconds(5), default);
        Assert.DoesNotContain(Token, Assert.Single(other.Requests));
    }

    [Fact]
    public async Task EndlessRedirects_End()
    {
        Server api = null!;
        api = Serve(_ => (302, $"Location: {api.Url}dalej\r\n", []));
        await Assert.ThrowsAsync<HttpRequestException>(() => Access(api).CheckAsync());
        Assert.InRange(api.Requests.Count, 2, 10);
    }

    [Fact]
    public void Redirect_NeverLeavesHttps()
    {
        var api = new Uri("https://api.github.com/repos/a/b");
        Assert.Equal("https://api.github.com/repositories/1", UpdateAccess.Next(api, new Uri("/repositories/1", UriKind.Relative)).ToString());
        Assert.Throws<HttpRequestException>(() => UpdateAccess.Next(api, new Uri("http://api.github.com/x")));
        Assert.Throws<HttpRequestException>(() => UpdateAccess.Next(api, new Uri("file:///etc/passwd")));
    }

    [Fact]
    public void DefaultApi_IsGitHubOverHttps() => Assert.Equal("https://api.github.com/", new UpdateAccess(Repo, Token).Api.ToString());

    // ---------------------------------------------------------- komunikaty

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(404)]
    public async Task DeniedAccess_IsReportedWithoutToken(int code)
    {
        var api = Serve(_ => (code, "", []));
        var ex = await Assert.ThrowsAsync<UpdateAccessException>(() => Access(api).CheckAsync());
        Assert.DoesNotContain(Token, ex.ToString());
    }

    [Fact]
    public async Task RateLimit_IsNotReportedAsBadToken()
    {
        var api = Serve(_ => (403, "X-RateLimit-Remaining: 0\r\n", []));
        await Assert.ThrowsAsync<HttpRequestException>(() => Access(api).CheckAsync());
    }

    [Fact]
    public async Task TokenIsNotInTextOfUpdateInfo()
    {
        Server api = null!;
        api = Serve(_ => (200, "", Releases(api.Url + "assets/7", [1])));
        var access = Access(api);
        var info = await Updates.CheckPrivateAsync(access, IsDeb);
        Assert.DoesNotContain(Token, info!.ToString());
        Assert.DoesNotContain(Token, access.ToString());
        Assert.DoesNotContain(Token, JsonSerializer.Serialize(info));
    }

    // ---------------------------------------------------------- ustawienia i magazyn haseł

    [Fact]
    public async Task Save_PutsTokenOnlyInStore_AndRemoveClearsBoth()
    {
        var api = Serve(_ => (200, "", "[]"u8.ToArray()));
        var cfg = new AppConfig();
        await UpdateAccess.CheckAndSaveAsync(cfg, "https://github.com/" + Repo + "/releases", " " + Token + "\n", (r, t) => new UpdateAccess(r, t) { Api = api.Url });

        Assert.Equal(Repo, cfg.ExperimentalRepo);
        Assert.DoesNotContain(Token, JsonSerializer.Serialize(cfg));
        Assert.Equal(Token, Assert.Single(_store.Items).Value);
        Assert.NotNull(UpdateAccess.Load(cfg));

        // Pusty token = zostaje zapisany wcześniej.
        await UpdateAccess.CheckAndSaveAsync(cfg, Repo, "", (r, t) => new UpdateAccess(r, t) { Api = api.Url });
        Assert.Contains("Bearer " + Token, api.Requests[^1]);

        UpdateAccess.Remove(cfg);
        Assert.Null(cfg.ExperimentalRepo);
        Assert.Empty(_store.Items);
        Assert.Null(UpdateAccess.Load(cfg));
    }

    [Fact]
    public async Task RejectedToken_IsNotSaved()
    {
        var api = Serve(_ => (401, "", []));
        var cfg = new AppConfig();
        await Assert.ThrowsAsync<UpdateAccessException>(() => UpdateAccess.CheckAndSaveAsync(cfg, Repo, Token, (r, t) => new UpdateAccess(r, t) { Api = api.Url }));
        Assert.Null(cfg.ExperimentalRepo);
        Assert.Empty(_store.Items);
    }

    [Fact]
    public void ChangedRepositoryInSettings_DoesNotUseTokenOfThePreviousOne()
    {
        var cfg = new AppConfig();
        new UpdateAccess(Repo, Token).Save(cfg);
        cfg.ExperimentalRepo = "ktos-inny/Program";
        Assert.Throws<UpdateAccessException>(() => UpdateAccess.Load(cfg));

        // Zapis nowego sprząta stary token.
        cfg.ExperimentalRepo = Repo;
        new UpdateAccess("wlasciciel/Inne", Token).Save(cfg);
        Assert.Equal(UpdateAccess.TargetFor("wlasciciel/Inne"), Assert.Single(_store.Items).Key);
    }

    [Fact]
    public void Token_IsNotOnTheListOfHostPasswords() => Assert.False(SavedPasswords.IsOwnTarget(UpdateAccess.TargetFor(Repo)));

    [Theory]
    [InlineData("a/b", "a/b")]
    [InlineData(" https://github.com/Ktos/Moj.Program-dev/releases/tag/v1 ", "Ktos/Moj.Program-dev")]
    [InlineData("github.com/a/b.git", "a/b")]
    [InlineData("https://www.github.com/a/b", "a/b")]
    [InlineData("", null)]
    [InlineData(null, null)]
    [InlineData("samo", null)]
    [InlineData("a/..", null)]
    [InlineData("a/b?x=1", null)]
    [InlineData("https://example.com/a/b", null)]
    [InlineData("a b/c", null)]
    public void ParseRepo(string? text, string? expected) => Assert.Equal(expected, UpdateAccess.ParseRepo(text));

    [Theory]
    [InlineData("")]
    [InlineData("krotki")]
    [InlineData("github_pat_z odstępem 0123456789")]
    [InlineData("github_pat_0123456789\r\nX-Inny: 1")]
    public void BadToken_IsRefused(string token) => Assert.Throws<UpdateAccessException>(() => new UpdateAccess(Repo, token));

    [Fact]
    public void BroadTokens_AreRecognized()
    {
        Assert.True(UpdateAccess.IsBroadToken("ghp_x"));
        Assert.True(UpdateAccess.IsBroadToken(" gho_x"));
        Assert.False(UpdateAccess.IsBroadToken(Token));
        Assert.False(UpdateAccess.IsBroadToken(null));
    }

    // ---------------------------------------------------------- dwa źródła

    static UpdateInfo Info(string label, bool isPrivate)
    {
        Assert.True(Updates.TryParseRelease(label, out var v, out var exp));
        return new UpdateInfo(v, "v" + label, "", null, "https://x", "x", 0, null) { Experimental = exp, Access = isPrivate ? new UpdateAccess(Repo, Token) : null };
    }

    [Theory]
    [InlineData("1.6.0", "1.6.0-experimental.3", false)]
    [InlineData("1.5.1", "1.6.0-experimental.3", true)]
    [InlineData("1.6.0", "1.6.0", false)] // to samo wydanie: publiczne, bez tokenu
    [InlineData(null, "1.6.0-experimental.3", true)]
    [InlineData("1.6.0", null, false)]
    public async Task Newest_OfBothSources(string? official, string? tests, bool isPrivate)
    {
        var best = await Updates.NewestAsync(Task.FromResult(official == null ? null : Info(official, false)), Task.FromResult(tests == null ? null : Info(tests, true)));
        Assert.Equal(isPrivate, best!.IsPrivate);
    }

    [Fact]
    public async Task Newest_ErrorOfOneSourceDoesNotHideTheOther()
    {
        var expired = Task.FromException<UpdateInfo?>(new UpdateAccessException("token"));
        var offline = Task.FromException<UpdateInfo?>(new HttpRequestException("sieć"));
        var nothing = Task.FromResult<UpdateInfo?>(null);
        Assert.Equal("1.6.0", (await Updates.NewestAsync(Task.FromResult<UpdateInfo?>(Info("1.6.0", false)), expired))!.Label);
        Assert.Equal("1.6.0", (await Updates.NewestAsync(offline, Task.FromResult<UpdateInfo?>(Info("1.6.0", true))))!.Label);
        await Assert.ThrowsAsync<UpdateAccessException>(() => Updates.NewestAsync(nothing, expired));
        await Assert.ThrowsAsync<UpdateAccessException>(() => Updates.NewestAsync(offline, expired));
        await Assert.ThrowsAsync<HttpRequestException>(() => Updates.NewestAsync(offline, nothing));
        Assert.Null(await Updates.NewestAsync(nothing, nothing));
    }

    [Fact]
    public void OfficialChannel_NeedsNoAccess()
    {
        var cfg = new AppConfig { ExperimentalUpdates = false, ExperimentalRepo = Repo };
        Assert.False(Updates.NeedsAccess(cfg));
        Assert.Equal(Updates.ReleasesUrl, UpdateAccess.ReleasesPage(cfg));
        cfg.ExperimentalUpdates = true;
        Assert.Equal("https://github.com/" + Repo + "/releases", UpdateAccess.ReleasesPage(cfg));
        cfg.ExperimentalRepo = null;
        Assert.True(Updates.NeedsAccess(cfg));
        Assert.Equal(Updates.ReleasesUrl, UpdateAccess.ReleasesPage(cfg));
    }

    [Fact]
    public async Task WhatsNew_OfTestVersion_ComesFromPrivateRepository()
    {
        var api = Serve(_ => (200, "", """{"body":"polski\n---\nenglish"}"""u8.ToArray()));
        Assert.Equal("english", await WhatsNew.FetchPrivateAsync(() => Access(api), "1.6.0-experimental.3", english: true));
        Assert.Contains($"GET /repos/{Repo}/releases/tags/v1.6.0-experimental.3 ", Assert.Single(api.Requests));
        Assert.Null(await WhatsNew.FetchPrivateAsync(() => throw new UpdateAccessException("brak tokenu"), "1.6.0-experimental.3", english: true));
    }
}
