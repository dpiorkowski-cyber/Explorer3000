using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Testy audytu, które ustawiają statyczne pola <see cref="Remote"/> (lista połączeń, pytania): osobna kolekcja bez
/// równoległości, żeby nie ścigały się z innymi klasami (np. SftpLoginTests zeruje <c>Remote.Connections</c> w Dispose).
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class AuditRemoteStatics
{
    public const string Name = "AuditRemoteStatics";
}

/// <summary>Połączenia widoczne dla <see cref="Remote"/> na czas testu; Dispose przywraca poprzedni stan i rozłącza.</summary>
sealed class AuditNetRemoteScope : IDisposable
{
    readonly Func<IReadOnlyList<RemoteConnection>>? _before = Remote.Connections;
    readonly Func<SecretQuestion, SecretAnswer?>? _ask = Remote.AskSecret;
    readonly ISecretStore? _secrets = Remote.Secrets;
    readonly List<RemoteConnection> _list = new();

    public AuditNetRemoteScope(params RemoteConnection[] connections)
    {
        _list.AddRange(connections);
        Remote.Connections = () => _list;
    }

    public void Dispose()
    {
        foreach (var c in _list) Remote.Disconnect(c);
        Remote.Connections = _before;
        Remote.AskSecret = _ask;
        Remote.Secrets = _secrets;
    }
}

/// <summary>
/// Mały serwer WebDAV w pamięci na 127.0.0.1 (HttpListener, zwykły HTTP, bez logowania) do testów klienta
/// <c>dav://</c>: PROPFIND, GET, PUT, MKCOL, DELETE, MOVE. <see cref="Hook"/> pozwala podmienić odpowiedź na wybrane
/// zapytanie (np. 207 przy DELETE, przekierowanie przy PUT, błąd 507).
/// </summary>
sealed class AuditNetFakeDav : IDisposable
{
    public int Port { get; }
    readonly HttpListener _listener = new();
    readonly CancellationTokenSource _stop = new();

    /// <summary>Ścieżka (odkodowana, bez końcowego ukośnika) → treść pliku albo null dla folderu.</summary>
    public readonly ConcurrentDictionary<string, byte[]?> Nodes = new(StringComparer.Ordinal);

    /// <summary>Daty plików zapisanych przez PUT; reszta ma stałą datę.</summary>
    public readonly ConcurrentDictionary<string, DateTime> Times = new(StringComparer.Ordinal);

    /// <summary>Zapytania w kolejności: metoda, ścieżka (odkodowana), długość odebranej treści.</summary>
    public readonly ConcurrentQueue<(string Method, string Path, long Body)> Log = new();

    /// <summary>Zwraca true, gdy sama odpowiedziała (treść zapytania jest już odczytana i przekazana).</summary>
    public Func<HttpListenerContext, string, byte[], bool>? Hook;

    /// <summary>Serwer piszący wprost do celu: z urwanego PUT zostaje to, co zdążyło przyjść.</summary>
    public bool Partial;

    public AuditNetFakeDav()
    {
        Port = TestPorts.Free();
        _listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
        _listener.Start();
        Nodes["/"] = null;
        _ = Task.Run(Loop);
    }

    public RemoteConnection Connection(string user = "tester") => new()
    {
        Name = "audyt-dav", Protocol = RemoteProtocol.WebDavHttp, Host = "127.0.0.1", Port = Port, User = user, Auth = RemoteAuth.Password,
    };

    public void AddDir(string path) => Nodes[path] = null;
    public void AddFile(string path, string text) => Nodes[path] = Encoding.UTF8.GetBytes(text);
    public string? Text(string path) => Nodes.TryGetValue(path, out var b) && b != null ? Encoding.UTF8.GetString(b) : null;

    async Task Loop()
    {
        while (!_stop.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync().ConfigureAwait(false); }
            catch { return; }
            _ = Task.Run(() => Handle(ctx));
        }
    }

    static string PathOf(HttpListenerContext ctx)
    {
        var p = Uri.UnescapeDataString(ctx.Request.Url!.AbsolutePath);
        return p.Length > 1 ? p.TrimEnd('/') : p;
    }

    public static void Reply(HttpListenerContext ctx, int status, string? body = null, string contentType = "application/xml; charset=utf-8")
    {
        try
        {
            ctx.Response.StatusCode = status;
            var bytes = body == null ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(body);
            if (body != null) ctx.Response.ContentType = contentType;
            ctx.Response.ContentLength64 = bytes.Length;
            ctx.Response.OutputStream.Write(bytes);
            ctx.Response.Close();
        }
        catch
        {
        }
    }

    void Handle(HttpListenerContext ctx)
    {
        try
        {
            var path = PathOf(ctx);
            using var ms = new MemoryStream();
            try { ctx.Request.InputStream.CopyTo(ms); }
            catch when (Partial && ctx.Request.HttpMethod == "PUT") { Nodes[path] = ms.ToArray(); throw; }
            var body = ms.ToArray();
            Log.Enqueue((ctx.Request.HttpMethod, path, body.Length));
            if (Hook?.Invoke(ctx, path, body) == true) return;
            switch (ctx.Request.HttpMethod)
            {
                case "PROPFIND":
                    if (!Nodes.ContainsKey(path)) { Reply(ctx, 404); return; }
                    var sb = new StringBuilder("<?xml version=\"1.0\" encoding=\"utf-8\"?><D:multistatus xmlns:D=\"DAV:\">");
                    Append(sb, path);
                    if (ctx.Request.Headers["Depth"] != "0" && Nodes[path] == null)
                        foreach (var child in Nodes.Keys.Where(k => k != path && ParentOf(k) == path).OrderBy(k => k, StringComparer.Ordinal))
                            Append(sb, child);
                    sb.Append("</D:multistatus>");
                    Reply(ctx, 207, sb.ToString());
                    return;
                case "GET":
                    if (!Nodes.TryGetValue(path, out var data) || data == null) { Reply(ctx, 404); return; }
                    ctx.Response.StatusCode = 200;
                    ctx.Response.ContentLength64 = data.Length;
                    ctx.Response.OutputStream.Write(data);
                    ctx.Response.Close();
                    return;
                case "PUT":
                    if (!Nodes.ContainsKey(ParentOf(path))) { Reply(ctx, 409); return; }
                    Nodes[path] = body;
                    Times[path] = DateTime.UtcNow; // jak prawdziwy serwer: zapis zmienia datę pliku
                    Reply(ctx, 201);
                    return;
                case "MKCOL":
                    if (Nodes.ContainsKey(path)) { Reply(ctx, 405); return; }
                    if (!Nodes.ContainsKey(ParentOf(path))) { Reply(ctx, 409); return; }
                    Nodes[path] = null;
                    Reply(ctx, 201);
                    return;
                case "DELETE":
                    if (!Nodes.ContainsKey(path)) { Reply(ctx, 404); return; }
                    foreach (var k in Nodes.Keys.Where(k => k == path || k.StartsWith(path + "/", StringComparison.Ordinal)).ToList()) Nodes.TryRemove(k, out _);
                    Reply(ctx, 204);
                    return;
                case "MOVE":
                    var dest = Uri.UnescapeDataString(new Uri(ctx.Request.Headers["Destination"]!).AbsolutePath).TrimEnd('/');
                    if (!Nodes.ContainsKey(path)) { Reply(ctx, 404); return; }
                    bool replace = Nodes.ContainsKey(dest);
                    if (replace && ctx.Request.Headers["Overwrite"] == "F") { Reply(ctx, 412); return; }
                    // RFC 4918: z „Overwrite: T” cel (także folder z zawartością) najpierw znika.
                    foreach (var k in Nodes.Keys.Where(k => k == dest || k.StartsWith(dest + "/", StringComparison.Ordinal)).ToList()) Nodes.TryRemove(k, out _);
                    foreach (var k in Nodes.Keys.Where(k => k == path || k.StartsWith(path + "/", StringComparison.Ordinal)).ToList())
                    {
                        Nodes.TryRemove(k, out var v);
                        Nodes[dest + k[path.Length..]] = v;
                    }
                    Times[dest] = DateTime.UtcNow;
                    Reply(ctx, replace ? 204 : 201);
                    return;
                default:
                    Reply(ctx, 403); // PROPPATCH i reszta: serwer bez ustawiania dat
                    return;
            }
        }
        catch
        {
            try { ctx.Response.Abort(); } catch { }
        }
    }

    static string ParentOf(string path)
    {
        int i = path.LastIndexOf('/');
        return i <= 0 ? "/" : path[..i];
    }

    void Append(StringBuilder sb, string path)
    {
        bool dir = Nodes[path] == null;
        var href = string.Join('/', path.Split('/').Select(Uri.EscapeDataString)) + (dir && path != "/" ? "/" : "");
        sb.Append("<D:response><D:href>").Append(System.Security.SecurityElement.Escape(href)).Append("</D:href><D:propstat><D:prop>");
        sb.Append(dir ? "<D:resourcetype><D:collection/></D:resourcetype>" : $"<D:resourcetype/><D:getcontentlength>{Nodes[path]!.Length}</D:getcontentlength>");
        var modified = Times.TryGetValue(path, out var t) ? t : new DateTime(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc);
        sb.Append("<D:getlastmodified>").Append(modified.ToString("R", System.Globalization.CultureInfo.InvariantCulture)).Append("</D:getlastmodified>");
        sb.Append("</D:prop><D:status>HTTP/1.1 200 OK</D:status></D:propstat></D:response>");
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { _listener.Stop(); } catch { }
        try { _listener.Close(); } catch { }
    }
}

/// <summary>
/// Atrapa serwera FTP (zwykły FTP, tryb pasywny, bez MLSD) na 127.0.0.1: listy folderów w formacie uniksowym podaje
/// test (<see cref="Lists"/>: folder → wiersze LIST), pliki <see cref="Files"/>. Do prób z serwerem, który kłamie.
/// </summary>
sealed class AuditNetFakeFtp : IDisposable
{
    public int Port { get; }
    readonly System.Net.Sockets.TcpListener _listener;
    readonly CancellationTokenSource _stop = new();

    public readonly ConcurrentDictionary<string, string[]> Lists = new(StringComparer.Ordinal);
    public readonly ConcurrentDictionary<string, byte[]> Files = new(StringComparer.Ordinal);
    public readonly ConcurrentQueue<string> Log = new();

    /// <summary>Odpowiedzi na SIZE (bez wpisu: serwer nie zna SIZE).</summary>
    public readonly ConcurrentDictionary<string, long> Sizes = new(StringComparer.Ordinal);

    /// <summary>Odpowiedź po przesłaniu pliku (np. „426 …” = serwer przerwał w połowie).</summary>
    public string RetrReply = "226 koniec";

    public AuditNetFakeFtp()
    {
        _listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = Task.Run(Loop);
    }

    public RemoteConnection Connection() => new()
    {
        Name = "audyt-ftp", Protocol = RemoteProtocol.Ftp, Host = "127.0.0.1", Port = Port, User = "anonymous", Auth = RemoteAuth.Anonymous,
    };

    async Task Loop()
    {
        while (!_stop.IsCancellationRequested)
        {
            System.Net.Sockets.TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false); }
            catch { return; }
            _ = Task.Run(() => Session(client));
        }
    }

    async Task Session(System.Net.Sockets.TcpClient client)
    {
        using var _ = client;
        var stream = client.GetStream();
        using var reader = new StreamReader(stream, new UTF8Encoding(false));
        await using var writer = new StreamWriter(stream, new UTF8Encoding(false)) { NewLine = "\r\n", AutoFlush = true };
        System.Net.Sockets.TcpListener? data = null;
        string? renameFrom = null;
        try
        {
            await writer.WriteLineAsync("220 audyt FTP");
            while (await reader.ReadLineAsync() is { } line)
            {
                Log.Enqueue(line);
                var sp = line.IndexOf(' ');
                var cmd = (sp < 0 ? line : line[..sp]).ToUpperInvariant();
                var arg = sp < 0 ? "" : line[(sp + 1)..];
                switch (cmd)
                {
                    case "USER": await writer.WriteLineAsync("331 haslo"); break;
                    case "PASS": await writer.WriteLineAsync("230 zalogowano"); break;
                    case "SYST": await writer.WriteLineAsync("215 UNIX Type: L8"); break;
                    case "PWD": await writer.WriteLineAsync("257 \"/\" is current directory"); break;
                    case "TYPE": case "OPTS": case "CWD": case "NOOP": await writer.WriteLineAsync("200 ok"); break;
                    case "QUIT": await writer.WriteLineAsync("221 bye"); return;
                    case "EPSV":
                        data?.Stop();
                        data = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
                        data.Start();
                        await writer.WriteLineAsync($"229 Entering Extended Passive Mode (|||{((IPEndPoint)data.LocalEndpoint).Port}|)");
                        break;
                    case "PASV":
                        data?.Stop();
                        data = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
                        data.Start();
                        int p = ((IPEndPoint)data.LocalEndpoint).Port;
                        await writer.WriteLineAsync($"227 Entering Passive Mode (127,0,0,1,{p / 256},{p % 256})");
                        break;
                    case "LIST":
                    case "NLST":
                    {
                        if (data == null) { await writer.WriteLineAsync("425 no data connection"); break; }
                        var path = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries).LastOrDefault(a => a.StartsWith('/')) ?? "/";
                        path = path.Length > 1 ? path.TrimEnd('/') : path;
                        if (!Lists.TryGetValue(path, out var rows)) { await writer.WriteLineAsync("550 no such directory"); break; }
                        await writer.WriteLineAsync("150 lista");
                        using (var dc = await data.AcceptTcpClientAsync())
                        {
                            var bytes = Encoding.UTF8.GetBytes(string.Concat(rows.Select(r => r + "\r\n")));
                            await dc.GetStream().WriteAsync(bytes);
                        }
                        data.Stop();
                        data = null;
                        await writer.WriteLineAsync("226 koniec");
                        break;
                    }
                    case "RETR":
                    {
                        if (data == null) { await writer.WriteLineAsync("425 no data connection"); break; }
                        if (!Files.TryGetValue(arg, out var content)) { await writer.WriteLineAsync("550 no such file"); break; }
                        await writer.WriteLineAsync("150 plik");
                        using (var dc = await data.AcceptTcpClientAsync())
                            await dc.GetStream().WriteAsync(content);
                        data.Stop();
                        data = null;
                        await writer.WriteLineAsync(RetrReply);
                        break;
                    }
                    case "FEAT" when !Sizes.IsEmpty: await writer.WriteLineAsync("211-Features:\r\n SIZE\r\n211 End"); break;
                    case "SIZE":
                        await writer.WriteLineAsync(Sizes.TryGetValue(arg, out var size) ? $"213 {size}" : "502 not implemented");
                        break;
                    // Jak vsftpd (rename(2)): RNTO po cichu zastępuje istniejący plik.
                    case "RNFR": renameFrom = arg; await writer.WriteLineAsync("350 podaj nową nazwę"); break;
                    case "RNTO":
                        if (renameFrom != null && Files.TryRemove(renameFrom, out var moved)) Files[arg] = moved;
                        await writer.WriteLineAsync("250 zmieniono");
                        break;
                    default: await writer.WriteLineAsync("502 not implemented"); break;
                }
            }
        }
        catch
        {
        }
        finally
        {
            data?.Stop();
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { _listener.Stop(); } catch { }
    }
}
