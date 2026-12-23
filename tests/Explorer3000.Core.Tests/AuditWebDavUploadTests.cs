using System.Net;
using System.Text;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sharing;

namespace Explorer3000.Core.Tests;

/// <summary>Strumień, który po <c>after</c> bajtach przerywa operację tokenem (jak „Anuluj” w trakcie).</summary>
sealed class CancellingStream(int size, int after, CancellationTokenSource cts) : Stream
{
    long _position;
    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => size;
    public override long Position { get => _position; set => _position = value; }
    public override int Read(byte[] buffer, int offset, int count)
    {
        if (_position >= after) cts.Cancel();
        int n = (int)Math.Min(count, size - _position);
        _position += n;
        return n;
    }
    public override long Seek(long offset, SeekOrigin origin) => _position = offset;
    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

/// <summary>
/// Wysyłanie przez WebDAV: urwane albo obcięte „Zastąp” nie może zniszczyć poprzedniej wersji (serwery, które piszą
/// wprost do docelowego pliku: Nextcloud, rclone serve, WsgiDAV…), i nic po sobie nie zostawia.
/// </summary>
[Collection(AuditRemoteStatics.Name)]
public sealed class AuditWebDavUploadTests : IDisposable
{
    readonly AuditNetFakeDav _dav = new();
    readonly RemoteConnection _c;
    readonly AuditNetRemoteScope _scope;

    public AuditWebDavUploadTests()
    {
        _c = _dav.Connection();
        _scope = new AuditNetRemoteScope(_c);
        Remote.Secrets = null;
        Remote.AskSecret = _ => new SecretAnswer("x", false);
        _dav.AddDir("/d");
        _dav.AddFile("/d/plik.txt", "stara, cała wersja");
    }

    public void Dispose()
    {
        _scope.Dispose();
        _dav.Dispose();
    }

    string Uri(string path) => RemotePath.Format(_c, path);
    static MemoryStream Text(string s) => new(Encoding.UTF8.GetBytes(s));
    string[] Names() => _dav.Nodes.Keys.Where(k => k.StartsWith("/d/", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToArray();
    Task Upload(string path, string text, bool overwrite) => Remote.UploadAsync(Text(text), Uri(path), overwrite, null);

    /// <summary>
    /// Odpowiedź na GET bez długości i bez „chunked” (koniec = zamknięcie połączenia, np. za prostym pośrednikiem), z połową
    /// pliku; albo z zapowiedzianą pełną długością.
    /// </summary>
    [Theory]
    [InlineData("close")]
    [InlineData("length")]
    [InlineData("chunked")]
    public async Task Short_download_is_an_error(string how)
    {
        _dav.AddFile("/d/duzy.bin", new string('a', 10_000));
        using var raw = new RawDav(_dav, how);
        var c = _dav.Connection();
        c.Port = raw.Port;
        using var scope = new AuditNetRemoteScope(c);
        var output = new MemoryStream();

        var ex = await Assert.ThrowsAnyAsync<IOException>(() => Remote.DownloadAsync(RemotePath.Format(c, "/d/duzy.bin"), output, null));

        Assert.Contains("/d/duzy.bin", ex.Message);
    }

    [Fact]
    public async Task Complete_download_without_length_is_accepted()
    {
        _dav.AddFile("/d/duzy.bin", new string('a', 10_000));
        using var raw = new RawDav(_dav, "close-full");
        var c = _dav.Connection();
        c.Port = raw.Port;
        using var scope = new AuditNetRemoteScope(c);
        var output = new MemoryStream();

        await Remote.DownloadAsync(RemotePath.Format(c, "/d/duzy.bin"), output, null);

        Assert.Equal(10_000, output.Length);
    }

    /// <summary>Serwer, który zapisuje tylko połowę wysłanej treści i mówi, że wszystko dobrze.</summary>
    void Truncating() => _dav.Hook = (ctx, path, body) =>
    {
        if (ctx.Request.HttpMethod != "PUT") return false;
        _dav.Nodes[path] = body[..(body.Length / 2)];
        AuditNetFakeDav.Reply(ctx, 201);
        return true;
    };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Upload_leaves_the_whole_file_and_nothing_else(bool replace)
    {
        var name = replace ? "/d/plik.txt" : "/d/nowy.txt";

        await Upload(name, "nowa treść", replace);

        Assert.Equal("nowa treść", _dav.Text(name));
        Assert.Equal(replace ? new[] { "/d/plik.txt" } : new[] { "/d/nowy.txt", "/d/plik.txt" }, Names());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Truncated_upload_is_an_error_and_keeps_the_old_content(bool replace)
    {
        var name = replace ? "/d/plik.txt" : "/d/nowy.txt";
        Truncating();

        await Assert.ThrowsAnyAsync<IOException>(() => Upload(name, new string('n', 1000), replace));

        Assert.Equal("stara, cała wersja", _dav.Text("/d/plik.txt"));
        Assert.Equal(new[] { "/d/plik.txt" }, Names());
    }

    [Fact]
    public async Task Broken_upload_over_existing_file_keeps_the_old_content()
    {
        // Serwer, który zostawia to, co zdążyło przyjść.
        _dav.Partial = true;

        await Assert.ThrowsAnyAsync<Exception>(() => Remote.UploadAsync(new BrokenStream(3_000_000, 1_000_000), Uri("/d/plik.txt"), overwrite: true, null));
        await Task.Delay(500); // serwer dopisuje urwane zapytanie

        Assert.Equal("stara, cała wersja", _dav.Text("/d/plik.txt"));
        Assert.Equal(new[] { "/d/plik.txt" }, Names());
    }

    [Fact]
    public async Task Cancelled_upload_keeps_the_old_content_and_leaves_nothing()
    {
        _dav.Partial = true;
        using var cts = new CancellationTokenSource();
        var progress = new Progress<ulong>();
        var input = new CancellingStream(3_000_000, 1_000_000, cts);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Remote.UploadAsync(input, Uri("/d/plik.txt"), overwrite: true, progress, cts.Token));
        await Task.Delay(1000);
        Assert.Equal("stara, cała wersja", _dav.Text("/d/plik.txt"));
        Assert.Equal(new[] { "/d/plik.txt" }, Names());
    }

    [Theory]
    [InlineData(403)]
    [InlineData(405)]
    [InlineData(501)]
    [InlineData(502)] // Apache za proxy HTTPS: „Destination” z innym schematem
    public async Task Server_refusing_move_still_gets_the_file(int status)
    {
        _dav.Hook = (ctx, path, _) =>
        {
            if (ctx.Request.HttpMethod != "MOVE") return false;
            AuditNetFakeDav.Reply(ctx, status);
            return true;
        };

        await Upload("/d/plik.txt", "nowa treść", overwrite: true);
        await Upload("/d/drugi.txt", "druga", overwrite: false);

        Assert.Equal("nowa treść", _dav.Text("/d/plik.txt"));
        Assert.Equal("druga", _dav.Text("/d/drugi.txt"));
        Assert.Equal(new[] { "/d/drugi.txt", "/d/plik.txt" }, Names());
    }

    [Fact]
    public async Task Upload_only_server_gets_the_file_without_temporary_leftovers()
    {
        // Skrzynka: wolno tylko wysyłać - bez MOVE i bez DELETE plik tymczasowy zostałby na zawsze.
        _dav.Hook = (ctx, _, _) =>
        {
            if (ctx.Request.HttpMethod is not ("MOVE" or "DELETE")) return false;
            AuditNetFakeDav.Reply(ctx, 403);
            return true;
        };

        await Upload("/d/nowy.txt", "treść", overwrite: false);

        Assert.Equal("treść", _dav.Text("/d/nowy.txt"));
        Assert.Equal(new[] { "/d/nowy.txt", "/d/plik.txt" }, Names());
        Assert.Equal("/d/nowy.txt", Assert.Single(_dav.Log, l => l.Method == "PUT").Path);
    }

    [Fact]
    public async Task Server_answering_403_to_move_of_a_missing_file_is_still_used_with_move()
    {
        // golang.org/x/net/webdav (rclone serve webdav): MOVE nieistniejącego = 403, DELETE nieistniejącego = 404.
        _dav.Hook = (ctx, path, _) =>
        {
            if (ctx.Request.HttpMethod != "MOVE" || _dav.Nodes.ContainsKey(path)) return false;
            AuditNetFakeDav.Reply(ctx, 403);
            return true;
        };

        await Upload("/d/plik.txt", "nowa treść", overwrite: true);

        Assert.Equal("nowa treść", _dav.Text("/d/plik.txt"));
        Assert.Contains(_dav.Log, l => l.Method == "PUT" && l.Path.EndsWith(FileCopy.PartSuffix, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Folder_under_the_target_name_is_never_replaced()
    {
        _dav.AddDir("/d/album");
        _dav.AddFile("/d/album/zdjecie.jpg", "JPG");

        await Assert.ThrowsAnyAsync<IOException>(() => Upload("/d/album", "plik", overwrite: true));

        Assert.Equal("JPG", _dav.Text("/d/album/zdjecie.jpg"));
        Assert.Equal(new[] { "/d/album", "/d/album/zdjecie.jpg", "/d/plik.txt" }, Names());
    }

    [Fact]
    public async Task File_that_appeared_meanwhile_is_not_replaced_without_consent()
    {
        _dav.Hook = (ctx, path, _) =>
        {
            if (ctx.Request.HttpMethod == "MOVE" && _dav.Nodes.ContainsKey(path)) _dav.AddFile("/d/nowy.txt", "cudzy");
            return false;
        };

        var ex = await Assert.ThrowsAnyAsync<IOException>(() => Upload("/d/nowy.txt", "mój", overwrite: false));

        Assert.Contains("istnieje", ex.Message);
        Assert.Equal("cudzy", _dav.Text("/d/nowy.txt"));
        Assert.Equal(new[] { "/d/nowy.txt", "/d/plik.txt" }, Names());
    }

    [Fact]
    public async Task Move_that_deleted_the_target_and_failed_does_not_lose_the_new_version()
    {
        int moves = 0;
        _dav.Hook = (ctx, path, _) =>
        {
            if (ctx.Request.HttpMethod != "MOVE" || !_dav.Nodes.ContainsKey(path) || Interlocked.Increment(ref moves) != 1) return false;
            _dav.Nodes.TryRemove("/d/plik.txt", out _); // jak golang: najpierw usuwa cel, potem zmiana nazwy zawodzi
            AuditNetFakeDav.Reply(ctx, 500);
            return true;
        };

        await Upload("/d/plik.txt", "nowa treść", overwrite: true);

        Assert.Equal("nowa treść", _dav.Text("/d/plik.txt"));
        Assert.Equal(new[] { "/d/plik.txt" }, Names());
    }

    [Fact]
    public async Task Move_that_keeps_failing_without_target_keeps_the_new_version_under_temporary_name()
    {
        _dav.Hook = (ctx, path, _) =>
        {
            if (ctx.Request.HttpMethod != "MOVE" || !_dav.Nodes.ContainsKey(path)) return false;
            _dav.Nodes.TryRemove("/d/plik.txt", out _);
            AuditNetFakeDav.Reply(ctx, 500);
            return true;
        };

        var ex = await Assert.ThrowsAnyAsync<IOException>(() => Upload("/d/plik.txt", "nowa treść", overwrite: true));

        var left = Assert.Single(Names());
        Assert.EndsWith(FileCopy.PartSuffix, left);
        Assert.Equal("nowa treść", _dav.Text(left));
        Assert.Contains(left[(left.LastIndexOf('/') + 1)..], ex.Message);
    }

    [Fact]
    public async Task Move_done_but_answer_lost_counts_as_success()
    {
        _dav.Hook = (ctx, path, _) =>
        {
            if (ctx.Request.HttpMethod != "MOVE" || !_dav.Nodes.TryRemove(path, out var data)) return false;
            _dav.Nodes["/d/plik.txt"] = data;
            ctx.Response.Abort();
            return true;
        };

        await Upload("/d/plik.txt", "nowa treść", overwrite: true);

        Assert.Equal("nowa treść", _dav.Text("/d/plik.txt"));
    }

    [Fact]
    public async Task Locked_target_is_reported_and_kept()
    {
        _dav.Hook = (ctx, path, _) =>
        {
            if (ctx.Request.HttpMethod != "MOVE" || !_dav.Nodes.ContainsKey(path)) return false;
            AuditNetFakeDav.Reply(ctx, 423);
            return true;
        };

        var ex = await Assert.ThrowsAnyAsync<IOException>(() => Upload("/d/plik.txt", "nowa treść", overwrite: true));

        Assert.Contains("423", ex.Message);
        Assert.Equal("stara, cała wersja", _dav.Text("/d/plik.txt"));
        Assert.Equal(new[] { "/d/plik.txt" }, Names());
    }
}

/// <summary>To samo na własnym serwerze WebDAV programu (udostępnianie po HTTPS).</summary>
[Collection(AuditRemoteStatics.Name)]
public sealed class AuditWebDavOwnServerTests : IDisposable
{
    const string Pass = "TajneHaslo123";
    readonly string _root = Directory.CreateTempSubdirectory("e3k-dav-wlasny").FullName;
    readonly AuditNetRemoteScope _scope = new();

    public void Dispose()
    {
        _scope.Dispose();
        try { Directory.Delete(_root, true); }
        catch { }
    }

    async Task<(HttpServer Server, RemoteConnection Connection)> Start(bool drop = false)
    {
        var share = new SharedFolder
        {
            Name = "Dom", Path = _root, Protocol = ShareProtocol.Https, Login = ShareLogin.Password, User = "jan",
            ReadOnly = drop, UploadOnly = drop,
        };
        var s = await Https.Start(share, Pass);
        var c = new RemoteConnection
        {
            Name = "wlasny-dav", Protocol = RemoteProtocol.WebDav, Host = "127.0.0.1", Port = s.Port, User = "jan",
            Auth = RemoteAuth.Password, CertificateSha256 = FtpProvider.Fingerprint(Https.Cert),
        };
        Remote.Secrets = null;
        Remote.AskSecret = _ => new SecretAnswer(Pass, false);
        Remote.Connections = () => new[] { c };
        return (s, c);
    }

    static MemoryStream Text(string s) => new(Encoding.UTF8.GetBytes(s));
    string[] Names() => Directory.GetFileSystemEntries(_root).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray()!;

    [Fact]
    public async Task Replace_and_broken_replace()
    {
        var (s, c) = await Start();
        await using var _ = s;
        var file = Path.Combine(_root, "raport żółty #1.txt");
        File.WriteAllText(file, "stara");
        var uri = RemotePath.Format(c, "/dav/raport żółty #1.txt");

        await Remote.UploadAsync(Text("nowa treść"), uri, overwrite: true, null);
        Assert.Equal("nowa treść", File.ReadAllText(file));

        await Assert.ThrowsAnyAsync<Exception>(() => Remote.UploadAsync(new BrokenStream(3_000_000, 1_000_000), uri, overwrite: true, null));
        await Task.Delay(1500);

        Assert.Equal("nowa treść", File.ReadAllText(file));
        Assert.Equal(new[] { "raport żółty #1.txt" }, Names());
        Remote.Disconnect(c);
    }

    [Fact]
    public async Task Replacing_a_file_keeps_its_permissions()
    {
        if (OperatingSystem.IsWindows()) return;
        var (s, c) = await Start();
        await using var _ = s;
        var file = Path.Combine(_root, "skrypt.sh");
        File.WriteAllText(file, "#!/bin/sh\necho 1\n");
        const UnixFileMode mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        File.SetUnixFileMode(file, mode);

        await Remote.UploadAsync(Text("#!/bin/sh\necho 2\n"), RemotePath.Format(c, "/dav/skrypt.sh"), overwrite: true, null);

        Assert.Equal("#!/bin/sh\necho 2\n", File.ReadAllText(file));
        Assert.Equal(mode, File.GetUnixFileMode(file));
        Remote.Disconnect(c);
    }

    [Fact]
    public async Task Drop_box_gets_the_file_without_temporary_leftovers()
    {
        var (s, c) = await Start(drop: true);
        await using var _ = s;
        File.WriteAllText(Path.Combine(_root, "a.txt"), "cudzy");

        await Remote.UploadAsync(Text("mój"), RemotePath.Format(c, "/dav/b.txt"), overwrite: false, null);

        Assert.Equal("mój", File.ReadAllText(Path.Combine(_root, "b.txt")));
        Assert.Equal("cudzy", File.ReadAllText(Path.Combine(_root, "a.txt")));
        Assert.Equal(new[] { "a.txt", "b.txt" }, Names());
        Remote.Disconnect(c);
    }
}

/// <summary>
/// Prawdziwe serwery WebDAV (kontenery: Apache mod_dav, nginx dav-ext, Nextcloud, rclone serve). Bez E3K_DAV test nic
/// nie robi. E3K_DAV: adresy folderów po spacji, np. „http://127.0.0.1:18481/ http://127.0.0.1:18480/remote.php/dav/files/tester”;
/// logowanie E3K_DAV_USER / E3K_DAV_PASS.
/// </summary>
[Collection(AuditRemoteStatics.Name)]
public sealed class AuditWebDavRealServerTests : IDisposable
{
    readonly AuditNetRemoteScope _scope = new();

    public void Dispose() => _scope.Dispose();

    [Fact]
    public async Task Real_webdav_servers_keep_the_old_version_and_no_leftovers()
    {
        var urls = Environment.GetEnvironmentVariable("E3K_DAV");
        if (string.IsNullOrWhiteSpace(urls)) return;
        var user = Environment.GetEnvironmentVariable("E3K_DAV_USER") ?? "";
        var pass = Environment.GetEnvironmentVariable("E3K_DAV_PASS") ?? "";
        var chunk = WebDavProvider.NextcloudChunk;
        WebDavProvider.NextcloudChunk = 5 << 20; // kilka kawałków bez wielkich plików
        try
        {
            foreach (var url in urls.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                try { await One(new Uri(url), user, pass); }
                catch (Exception ex) { throw new Xunit.Sdk.XunitException(url + ": " + ex); }
            }
        }
        finally { WebDavProvider.NextcloudChunk = chunk; }
    }

    static async Task One(Uri url, string user, string pass)
    {
        var c = new RemoteConnection
        {
            Name = "prawdziwy-" + url.Port, Protocol = RemoteProtocol.WebDavHttp, Host = url.Host, Port = url.Port, User = user, Auth = RemoteAuth.Password,
        };
        Remote.Secrets = null;
        Remote.AskSecret = _ => new SecretAnswer(pass, false);
        Remote.Connections = () => new[] { c };
        var root = url.AbsolutePath.TrimEnd('/') + "/e3k test " + Guid.NewGuid().ToString("N")[..6];
        string U(string name) => RemotePath.Format(c, root + "/" + name);
        async Task<byte[]> Get(string name)
        {
            var ms = new MemoryStream();
            await Remote.DownloadAsync(U(name), ms, null);
            return ms.ToArray();
        }
        async Task<string[]> Names() => (await Remote.ListAsync(RemotePath.Format(c, root))).Select(e => e.Name).Order(StringComparer.Ordinal).ToArray();
        static MemoryStream Text(string s) => new(Encoding.UTF8.GetBytes(s));

        await Remote.CreateDirectoryAsync(RemotePath.Format(c, root));
        try
        {
            const string name = "zażółć #1 %.txt";
            await Remote.UploadAsync(Text("stara, cała wersja"), U(name), overwrite: false, null);
            await Assert.ThrowsAnyAsync<IOException>(() => Remote.UploadAsync(Text("x"), U(name), overwrite: false, null));
            await Remote.UploadAsync(Text("druga wersja"), U(name), overwrite: true, null);
            Assert.Equal("druga wersja", Encoding.UTF8.GetString(await Get(name)));

            await Assert.ThrowsAnyAsync<Exception>(() => Remote.UploadAsync(new BrokenStream(12_000_000, 7_000_000), U(name), overwrite: true, null));
            await Assert.ThrowsAnyAsync<Exception>(() => Remote.UploadAsync(new BrokenStream(12_000_000, 7_000_000), U("nowy.bin"), overwrite: false, null));
            using (var cts = new CancellationTokenSource())
            {
                var input = new CancellingStream(32_000_000, 7_000_000, cts);
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Remote.UploadAsync(input, U(name), overwrite: true, null, cts.Token));
            }
            await Task.Delay(3000);
            Assert.Equal("druga wersja", Encoding.UTF8.GetString(await Get(name)));
            Assert.Equal(new[] { name }, await Names());

            var big = new byte[12_000_000];
            new Random(5).NextBytes(big);
            await Remote.UploadAsync(new MemoryStream(big), U(name), overwrite: true, null);
            var back = await Get(name);
            Assert.True(big.AsSpan().SequenceEqual(back));
            await Remote.UploadAsync(new MemoryStream(), U("pusty"), overwrite: false, null);
            Assert.Empty(await Get("pusty"));
            await Remote.UploadAsync(new MemoryStream(), U(name), overwrite: true, null);
            Assert.Empty(await Get(name));
            Assert.Equal(new[] { "pusty", name }, await Names());
        }
        finally
        {
            try { await Remote.DeleteAsync(RemotePath.Format(c, root)); }
            catch { }
            Remote.Disconnect(c);
        }
    }
}

/// <summary>Surowy serwer do prób pobierania: PROPFIND przez <see cref="AuditNetFakeDav"/>, GET odpowiada sam.</summary>
sealed class RawDav : IDisposable
{
    readonly System.Net.Sockets.TcpListener _listener = new(IPAddress.Loopback, 0);
    public int Port { get; }

    public RawDav(AuditNetFakeDav dav, string how)
    {
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = Task.Run(async () =>
        {
            while (true)
            {
                System.Net.Sockets.TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(); }
                catch { return; }
                _ = Task.Run(() => Serve(client, dav, how));
            }
        });
    }

    static async Task Serve(System.Net.Sockets.TcpClient client, AuditNetFakeDav dav, string how)
    {
        using var _ = client;
        var stream = client.GetStream();
        var head = new StringBuilder();
        var one = new byte[1];
        while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
        {
            if (await stream.ReadAsync(one) == 0) return;
            head.Append((char)one[0]);
        }
        var lines = head.ToString().Split("\r\n");
        var parts = lines[0].Split(' ');
        var length = lines.FirstOrDefault(l => l.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase));
        if (length != null) await stream.ReadExactlyAsync(new byte[int.Parse(length.Split(':')[1])]);
        var path = System.Uri.UnescapeDataString(parts[1]);
        Task Write(string s) => stream.WriteAsync(Encoding.UTF8.GetBytes(s)).AsTask();
        var data = dav.Nodes.GetValueOrDefault(path.TrimEnd('/'));
        if (parts[0] == "PROPFIND")
        {
            var body = "<?xml version=\"1.0\"?><D:multistatus xmlns:D=\"DAV:\"><D:response><D:href>" + parts[1] + "</D:href><D:propstat><D:prop>" +
                       (data == null ? "<D:resourcetype><D:collection/></D:resourcetype>" : $"<D:resourcetype/><D:getcontentlength>{data.Length}</D:getcontentlength>") +
                       "</D:prop><D:status>HTTP/1.1 200 OK</D:status></D:propstat></D:response></D:multistatus>";
            await Write($"HTTP/1.1 207 Multi-Status\r\nContent-Type: application/xml\r\nContent-Length: {Encoding.UTF8.GetByteCount(body)}\r\nConnection: close\r\n\r\n{body}");
            return;
        }
        var half = data![..(data.Length / 2)];
        switch (how)
        {
            case "length":
                await Write($"HTTP/1.1 200 OK\r\nContent-Length: {data.Length}\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(half);
                break;
            case "chunked":
                await Write($"HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\nConnection: close\r\n\r\n{half.Length:X}\r\n");
                await stream.WriteAsync(half);
                await Write("\r\n");
                break;
            default:
                await Write("HTTP/1.1 200 OK\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(how == "close-full" ? data : half);
                break;
        }
        client.Client.Shutdown(System.Net.Sockets.SocketShutdown.Send);
        await Task.Delay(200);
    }

    public void Dispose() => _listener.Stop();
}
