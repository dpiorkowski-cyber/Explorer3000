using System.IO.Compression;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Explorer3000.Models;
using Explorer3000.Services.Sharing;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Surowy klient FTPS do testów: pozwala wysłać dowolne polecenia w dowolnej kolejności (także bez TLS) - klient
/// biblioteczny sam pilnuje kolejności i nie pokazałby, co serwer przyjmuje.
/// </summary>
sealed class RawFtp : IDisposable
{
    readonly TcpClient _tcp = new();
    Stream _stream = null!;
    readonly List<byte> _buffer = new();
    public bool Tls { get; private set; }

    public static async Task<RawFtp> Connect(int port)
    {
        var f = new RawFtp();
        await f._tcp.ConnectAsync(IPAddress.Loopback, port);
        f._stream = f._tcp.GetStream();
        await f.Read();
        return f;
    }

    public async Task<string> Read()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var all = new StringBuilder();
        string? code = null;
        while (true)
        {
            var line = await ReadLine(cts.Token);
            if (line == null) return all.Append("<zamknięte>").ToString();
            all.AppendLine(line);
            if (code == null && line.Length >= 3) code = line[..3];
            if (code != null && line.Length >= 4 && line.StartsWith(code, StringComparison.Ordinal) && line[3] == ' ') return all.ToString();
            if (line == code) return all.ToString();
        }
    }

    async Task<string?> ReadLine(CancellationToken ct)
    {
        var one = new byte[1];
        while (true)
        {
            int nl = _buffer.IndexOf((byte)'\n');
            if (nl >= 0)
            {
                var line = Encoding.UTF8.GetString(_buffer.GetRange(0, nl).ToArray()).TrimEnd('\r');
                _buffer.RemoveRange(0, nl + 1);
                return line;
            }
            int n;
            try { n = await _stream.ReadAsync(one, ct); }
            catch (IOException) { return null; }
            if (n == 0) return null;
            _buffer.Add(one[0]);
        }
    }

    public async Task<string> Send(string command)
    {
        try { await _stream.WriteAsync(Encoding.UTF8.GetBytes(command + "\r\n")); }
        catch (IOException) { return "<zamknięte>"; }
        return await Read();
    }

    public async Task<string> AuthTls()
    {
        var reply = await Send("AUTH TLS");
        if (!reply.StartsWith("234", StringComparison.Ordinal)) return reply;
        var ssl = new SslStream(_stream, false, (_, _, _, _) => true);
        await ssl.AuthenticateAsClientAsync("127.0.0.1");
        _stream = ssl;
        Tls = true;
        return reply;
    }

    /// <summary>Jak porządny klient: AUTH TLS, logowanie, PBSZ 0, PROT P, TYPE I.</summary>
    public static async Task<RawFtp> Login(int port, string user, string pass)
    {
        var f = await Connect(port);
        await f.AuthTls();
        await f.Send("USER " + user);
        var r = await f.Send("PASS " + pass);
        Assert.StartsWith("230", r);
        await f.Send("PBSZ 0");
        Assert.StartsWith("200", await f.Send("PROT P"));
        await f.Send("TYPE I");
        return f;
    }

    public async Task<TcpClient> OpenPassive(IPAddress? from = null)
    {
        var r = await Send("PASV");
        var m = Regex.Match(r, @"\((\d+),(\d+),(\d+),(\d+),(\d+),(\d+)\)");
        Assert.True(m.Success, "PASV: " + r);
        int port = int.Parse(m.Groups[5].Value) * 256 + int.Parse(m.Groups[6].Value);
        var data = from == null ? new TcpClient() : new TcpClient(new IPEndPoint(from, 0));
        await data.ConnectAsync(IPAddress.Loopback, port);
        return data;
    }

    static async Task<Stream> Secure(TcpClient data, bool tls)
    {
        if (!tls) return data.GetStream();
        var ssl = new SslStream(data.GetStream(), false, (_, _, _, _) => true);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "127.0.0.1" }, cts.Token);
        return ssl;
    }

    /// <summary>Pobranie przez kanał danych (LIST, RETR): odpowiedź na polecenie, treść, odpowiedź końcowa.</summary>
    public async Task<(string Start, string Data, string End)> Download(string command, bool tls = true)
    {
        using var data = await OpenPassive();
        var start = await Send(command);
        if (!start.StartsWith('1')) return (start, "", "");
        var text = new MemoryStream();
        try
        {
            await using var s = await Secure(data, tls);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            await s.CopyToAsync(text, cts.Token);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or System.Security.Authentication.AuthenticationException) { }
        var end = await Read();
        return (start, Encoding.UTF8.GetString(text.ToArray()), end);
    }

    public async Task<(string Start, string End)> Upload(string command, string content)
    {
        using var data = await OpenPassive();
        var start = await Send(command);
        if (!start.StartsWith('1')) return (start, "");
        try
        {
            await using var s = await Secure(data, true);
            await s.WriteAsync(Encoding.UTF8.GetBytes(content));
            await s.FlushAsync();
            if (s is SslStream ssl) await ssl.ShutdownAsync();
        }
        catch (Exception ex) when (ex is IOException or System.Security.Authentication.AuthenticationException) { } // odmowa: serwer zamyka kanał
        data.Close();
        return (start, await Read());
    }

    public void Dispose() => _tcp.Dispose();
}

/// <summary>
/// Rewizja serwerów udostępniania (2026-12-22). Każdy test powstał jako odtworzenie znaleziska
/// audytu. Serwery tylko na 127.0.0.1, porty losowe.
/// </summary>
public sealed class AuditSharingTests : IDisposable
{
    readonly string _base = Directory.CreateTempSubdirectory("e3k-audit-share-").FullName;
    const string Pass = "TajneHaslo123";

    public void Dispose()
    {
        try { Directory.Delete(_base, true); } catch { }
    }

    string Dir(params string[] parts)
    {
        var p = Path.Combine(new[] { _base }.Concat(parts).ToArray());
        Directory.CreateDirectory(p);
        return p;
    }

    // ================================================================ FTPS

    async Task<(FtpsShareServer Server, int Port, string Root, string Outside)> Ftps(bool ro = false, ShareLogin login = ShareLogin.Password)
    {
        var root = Dir("root");
        var outside = Dir("outside");
        File.WriteAllText(Path.Combine(outside, "secret.txt"), "TAJNE");
        File.WriteAllText(Path.Combine(root, "plik.txt"), "0123456789");
        var share = new SharedFolder { Name = "f", Path = root, Protocol = ShareProtocol.Ftps, Login = login, User = "jan", ReadOnly = ro, Port = TestPorts.Free() };
        var server = new FtpsShareServer(share, Pass, Https.Cert);
        await server.StartAsync(IPAddress.Loopback);
        return (server, share.Port, root, outside);
    }

    // -------- 1: wysłanie na nazwę dowiązania wychodziło poza folder

    [Theory]
    [InlineData("STOR", true)]
    [InlineData("APPE", true)]
    [InlineData("STOR", false)] // zerwane dowiązanie: biblioteka tworzyła plik w jego celu
    [InlineData("APPE", false)]
    public async Task Ftps_upload_onto_symlink_does_not_write_outside(string command, bool targetExists)
    {
        var (server, port, root, outside) = await Ftps();
        await using var _ = server;
        var target = Path.Combine(outside, targetExists ? "secret.txt" : "nowy.txt");
        File.CreateSymbolicLink(Path.Combine(root, "dowiazanie.txt"), target);

        using var f = await RawFtp.Login(port, "jan", Pass);
        var (_, end) = await f.Upload(command + " dowiazanie.txt", "PODMIENIONE");

        Assert.Equal("TAJNE", File.ReadAllText(Path.Combine(outside, "secret.txt")));
        Assert.False(File.Exists(Path.Combine(outside, "nowy.txt")));
        Assert.DoesNotContain("226", end);
    }

    [Fact]
    public async Task Ftps_mkd_onto_hidden_link_is_refused()
    {
        var (server, port, root, outside) = await Ftps();
        await using var _ = server;
        Directory.CreateSymbolicLink(Path.Combine(root, "link"), outside);
        using var f = await RawFtp.Login(port, "jan", Pass);
        Assert.StartsWith("5", await f.Send("MKD link"));
        Assert.StartsWith("257", await f.Send("MKD nowy")); // zwykły folder dalej działa
    }

    // -------- 2 i 3: hasło i dane bez TLS

    [Theory]
    [InlineData("AUTH FOO")]
    [InlineData("AUTH TLS-C")]
    [InlineData("AUTH")]
    public async Task Ftps_failed_auth_does_not_allow_plaintext_login(string auth)
    {
        var (server, port, _, _) = await Ftps();
        await using var _s = server;
        using var f = await RawFtp.Connect(port);
        Assert.StartsWith("504", await f.Send(auth));
        Assert.StartsWith("530", await f.Send("USER jan"));
        Assert.StartsWith("530", await f.Send("PASS " + Pass));
    }

    [Fact]
    public async Task Ftps_rejected_prot_does_not_allow_plaintext_data()
    {
        var (server, port, _, _) = await Ftps();
        await using var _s = server;
        using var f = await RawFtp.Connect(port);
        Assert.StartsWith("503", await f.Send("PROT P")); // przed AUTH - odrzucone
        await f.AuthTls();
        await f.Send("USER jan");
        Assert.StartsWith("230", await f.Send("PASS " + Pass));
        var (start, data, _) = await f.Download("LIST", tls: false);
        Assert.StartsWith("521", start);
        Assert.DoesNotContain("plik.txt", data);
        var (start2, data2, _) = await f.Download("SITE BLST LIST", tls: false);
        Assert.DoesNotContain("plik.txt", data2);
    }

    // -------- 4: tryb aktywny tylko na adres klienta (FTP bounce)

    [Theory]
    [InlineData("PORT")]
    [InlineData("EPRT")]
    public async Task Ftps_active_mode_only_to_the_client_address(string command)
    {
        var (server, port, _, _) = await Ftps();
        await using var _s = server;
        var other = new TcpListener(IPAddress.Parse("127.0.0.2"), 0);
        other.Start();
        try
        {
            int lp = ((IPEndPoint)other.LocalEndpoint).Port;
            using var f = await RawFtp.Login(port, "jan", Pass);
            var accept = other.AcceptTcpClientAsync();
            var reply = await f.Send(command == "PORT" ? $"PORT 127,0,0,2,{lp / 256},{lp % 256}" : $"EPRT |1|127.0.0.2|{lp}|");
            Assert.StartsWith("5", reply);
            await f.Send("RETR plik.txt");
            Assert.NotSame(accept, await Task.WhenAny(accept, Task.Delay(700)));
        }
        finally { other.Stop(); }
    }

    [Fact]
    public async Task Ftps_active_mode_to_own_address_still_works()
    {
        var (server, port, _, _) = await Ftps();
        await using var _s = server;
        var own = new TcpListener(IPAddress.Loopback, 0);
        own.Start();
        try
        {
            int lp = ((IPEndPoint)own.LocalEndpoint).Port;
            using var f = await RawFtp.Login(port, "jan", Pass);
            Assert.StartsWith("200", await f.Send($"PORT 127,0,0,1,{lp / 256},{lp % 256}"));
            Assert.StartsWith("200", await f.Send($"EPRT |1|127.0.0.1|{lp}|"));
        }
        finally { own.Stop(); }
    }

    // -------- tylko do odczytu i REIN: odmowa bez zrywania połączenia

    [Theory]
    [InlineData("STOR nowy.txt")]
    [InlineData("STOR plik.txt")]
    [InlineData("APPE plik.txt")]
    [InlineData("STOU")]
    [InlineData("DELE plik.txt")]
    [InlineData("MKD nowy")]
    [InlineData("XMKD nowy")]
    [InlineData("RMD pod")]
    [InlineData("RNFR plik.txt")]
    [InlineData("MFMT 20200101000000 plik.txt")]
    [InlineData("REIN")]
    public async Task Ftps_read_only_refuses_and_keeps_the_session(string command)
    {
        var (server, port, root, _) = await Ftps(ro: true);
        await using var _s = server;
        Directory.CreateDirectory(Path.Combine(root, "pod"));
        var stamp = File.GetLastWriteTimeUtc(Path.Combine(root, "plik.txt"));
        using var f = await RawFtp.Login(port, "jan", Pass);
        using var data = await f.OpenPassive();
        Assert.StartsWith("5", await f.Send(command));
        Assert.StartsWith("257", await f.Send("PWD"));
        Assert.Equal(new[] { "plik.txt", "pod" }, Directory.GetFileSystemEntries(root).Select(Path.GetFileName).Order());
        Assert.Equal("0123456789", File.ReadAllText(Path.Combine(root, "plik.txt")));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(Path.Combine(root, "plik.txt")));
    }

    // -------- potoki i urządzenia: nie są plikami do pobrania

    [Fact]
    public async Task Ftps_named_pipe_is_not_a_file()
    {
        if (OperatingSystem.IsWindows()) return;
        var (server, port, root, _) = await Ftps();
        await using var _s = server;
        MakeFifo(Path.Combine(root, "rura"));
        using var f = await RawFtp.Login(port, "jan", Pass);
        var (_, list, _) = await f.Download("LIST");
        Assert.Contains("plik.txt", list);
        Assert.DoesNotContain("rura", list);
        using var data = await f.OpenPassive();
        Assert.StartsWith("550", await f.Send("SIZE rura"));
        Assert.StartsWith("5", await f.Send("RETR rura"));
    }

    static void MakeFifo(string path)
    {
        using var p = System.Diagnostics.Process.Start("mkfifo", path)!;
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
    }

    // -------- wyjście poza folder ścieżkami (sprawdzone: w porządku)

    [Theory]
    [InlineData("../outside/secret.txt")]
    [InlineData("/../outside/secret.txt")]
    [InlineData("..\\outside\\secret.txt")]
    [InlineData("pod/../../outside/secret.txt")]
    [InlineData("%2e%2e/outside/secret.txt")]
    public async Task Ftps_paths_never_leave_the_share(string path)
    {
        var (server, port, root, outside) = await Ftps();
        await using var _s = server;
        Directory.CreateDirectory(Path.Combine(root, "pod"));
        using var f = await RawFtp.Login(port, "jan", Pass);
        var (start, data, _) = await f.Download("RETR " + path);
        Assert.DoesNotContain("TAJNE", data);
        Assert.StartsWith("5", await f.Send("SIZE " + path));
        using (var d = await f.OpenPassive())
        {
            var reply = await f.Send("STOR " + path);
            if (reply.StartsWith('1')) return; // ".." w korzeniu jest pomijane - zapis zostaje w folderze (sprawdzane niżej)
        }
        Assert.Equal("TAJNE", File.ReadAllText(Path.Combine(outside, "secret.txt")));
        Assert.Single(Directory.GetFileSystemEntries(outside));
    }

    // ================================================================ WebDAV: MOVE / COPY

    /// <summary>Strona HTTPS z zapisem (WebDAV pod /dav) nad folderem „web”.</summary>
    sealed record Web(HttpServer S, HttpClient Http, string Auth, string Root) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => S.DisposeAsync();

        public string At(params string[] parts) => Path.Combine(new[] { Root }.Concat(parts).ToArray());

        public Task<HttpResponseMessage> Dav(string method, string path, HttpContent? body = null, params (string, string)[] headers) =>
            Https.Dav(Http, method, S.Base + "/dav" + path, Auth, body, headers);

        public Task<HttpResponseMessage> Move(string from, string to, string method = "MOVE", string? overwrite = null) =>
            Dav(method, from, null, overwrite == null
                ? new[] { ("Destination", S.Base + "/dav" + to) }
                : new[] { ("Destination", S.Base + "/dav" + to), ("Overwrite", overwrite) });
    }

    async Task<Web> Dav(string? root = null, bool ro = false)
    {
        root ??= Dir("web");
        var s = await Https.Start(new SharedFolder { Name = "w", Path = root, Protocol = ShareProtocol.Https, User = "jan", ReadOnly = ro }, Pass);
        return new Web(s, Https.Client(cookies: false).Item1, Https.Basic("jan", Pass), root);
    }

    static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    /// <summary>Wszystkie pliki drzewa z treścią („a/b.txt=x”) - porównanie „nic się nie zmieniło”.</summary>
    static string[] Snapshot(string root) =>
        Directory.GetFiles(root, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 })
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/') + "=" + File.ReadAllText(f)).Order(StringComparer.Ordinal).ToArray();

    // -------- 8: cel będący folderem, w którym leży źródło, kasował wszystko

    [Theory]
    [InlineData("MOVE", "/A/B/c.txt", "/A")]
    [InlineData("MOVE", "/A/B", "/A")]
    [InlineData("MOVE", "/A/B/c.txt", "/A/B")]
    [InlineData("COPY", "/A/B/c.txt", "/A")]
    [InlineData("COPY", "/A/B", "/A")]
    public async Task Dav_move_onto_a_parent_folder_deletes_nothing(string method, string from, string to)
    {
        await using var w = await Dav();
        Write(w.At("A", "B", "c.txt"), "c");
        Write(w.At("A", "inny.txt"), "inny");
        var before = Snapshot(w.Root);
        var r = await w.Move(from, to, method);
        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        Assert.Equal(before, Snapshot(w.Root));
    }

    // -------- 9: cel kasowany przed operacją - po nieudanej przepadał

    [Fact]
    public async Task Dav_failed_move_keeps_the_destination()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        await using var w = await Dav();
        Write(w.At("ro", "src.txt"), "src");
        Write(w.At("cel.txt"), "CEL");
        var before = Snapshot(w.Root);
        File.SetUnixFileMode(w.At("ro"), UnixFileMode.UserRead | UnixFileMode.UserExecute); // nie da się stąd zabrać pliku
        try
        {
            var r = await w.Move("/ro/src.txt", "/cel.txt");
            Assert.False(r.IsSuccessStatusCode, r.StatusCode.ToString());
            Assert.Equal(before, Snapshot(w.Root));
        }
        finally { File.SetUnixFileMode(w.At("ro"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
    }

    [Theory]
    [InlineData(true)]  // cel istnieje
    [InlineData(false)] // cel nowy - nie może zostać połowa kopii
    public async Task Dav_failed_folder_copy_keeps_the_destination_and_leaves_no_partial_copy(bool destinationExists)
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        await using var w = await Dav();
        Write(w.At("src", "a.txt"), "a");
        Write(w.At("src", "z", "tajny.txt"), "t");
        if (destinationExists) Write(w.At("cel", "stary.txt"), "stary");
        File.SetUnixFileMode(w.At("src", "z", "tajny.txt"), UnixFileMode.None);
        try
        {
            var r = await w.Move("/src", "/cel", "COPY");
            Assert.False(r.IsSuccessStatusCode, r.StatusCode.ToString());
            Assert.Equal(destinationExists, Directory.Exists(w.At("cel")));
            if (destinationExists) Assert.Equal(new[] { "stary.txt=stary" }, Snapshot(w.At("cel")));
            Assert.Equal(destinationExists ? new[] { "cel", "src" } : new[] { "src" },
                Directory.GetFileSystemEntries(w.Root).Select(e => Path.GetFileName(e)!).Order().ToArray());
        }
        finally { File.SetUnixFileMode(w.At("src", "z", "tajny.txt"), UnixFileMode.UserRead | UnixFileMode.UserWrite); }
    }

    [Fact]
    public async Task Dav_move_and_copy_still_replace_and_rename()
    {
        await using var w = await Dav();
        Write(w.At("a.txt"), "a");
        Write(w.At("b.txt"), "b");
        Write(w.At("F", "x.txt"), "x");
        Write(w.At("G", "y.txt"), "y");

        Assert.Equal(HttpStatusCode.PreconditionFailed, (await w.Move("/a.txt", "/b.txt", overwrite: "F")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await w.Move("/a.txt", "/b.txt", "COPY")).StatusCode);
        Assert.Equal("a", File.ReadAllText(w.At("b.txt")));
        Assert.Equal(HttpStatusCode.Created, (await w.Move("/a.txt", "/c.txt")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await w.Move("/c.txt", "/b.txt")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await w.Move("/F", "/G", "COPY")).StatusCode);
        Assert.Equal(new[] { "x.txt=x" }, Snapshot(w.At("G")));
        Assert.Equal(HttpStatusCode.Created, (await w.Move("/F", "/H")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await w.Move("/H", "/G")).StatusCode);
        Assert.Equal(new[] { "G/x.txt=x", "b.txt=a" }, Snapshot(w.Root));
        Assert.Equal(new[] { "G", "b.txt" }, Directory.GetFileSystemEntries(w.Root).Select(e => Path.GetFileName(e)!).Order(StringComparer.Ordinal).ToArray()); // bez resztek
    }

    [Fact]
    public async Task Dav_rename_changing_only_letter_case_works()
    {
        await using var w = await Dav();
        Write(w.At("Foto.jpg"), "f");
        Write(w.At("Album", "x"), "x");
        Assert.True((await w.Move("/Foto.jpg", "/foto.jpg")).IsSuccessStatusCode);
        Assert.True((await w.Move("/Album", "/album")).IsSuccessStatusCode);
        Assert.Equal(new[] { "album", "foto.jpg" }, Directory.GetFileSystemEntries(w.Root).Select(e => Path.GetFileName(e)!).Order(StringComparer.Ordinal).ToArray());
    }

    // -------- 10: na dysku bez rozróżniania wielkości liter (exFAT, NTFS, CIFS) zmiana wielkości liter kasowała plik

    /// <summary>
    /// Wymaga folderu bez rozróżniania wielkości liter w zmiennej E3K_CASEFOLD_DIR (bez niej test nic nie robi).
    /// Bez roota na Linuksie 6.13+: <c>tools/test-fs.sh</c>.
    /// </summary>
    [Theory]
    [InlineData("MOVE", null)]
    [InlineData("MOVE", "F")]
    [InlineData("COPY", null)]
    public async Task Dav_case_insensitive_disk_never_loses_the_file(string method, string? overwrite)
    {
        var dir = Environment.GetEnvironmentVariable("E3K_CASEFOLD_DIR");
        if (dir == null) return;
        var root = Path.Combine(dir, "t" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        await using var w = await Dav(root);
        Write(w.At("Foto.jpg"), "f");
        Write(w.At("Album", "x"), "x");
        Assert.True(File.Exists(w.At("foto.jpg")), "E3K_CASEFOLD_DIR rozróżnia wielkość liter");

        foreach (var (from, to) in new[] { ("/Foto.jpg", "/foto.jpg"), ("/Album", "/album"), ("/album/x", "/ALBUM") })
        {
            var r = await w.Move(from, to, method, overwrite);
            Assert.Equal("f", File.ReadAllText(w.At("foto.jpg")));
            Assert.Equal("x", File.ReadAllText(w.At("album", "x")));
            if (method == "MOVE" && from != "/album/x") Assert.True(r.IsSuccessStatusCode, $"{from} {r.StatusCode}");
            else Assert.False(r.IsSuccessStatusCode, $"{from} {r.StatusCode}");
        }
        if (method == "MOVE")
            Assert.Equal(new[] { "album", "foto.jpg" }, Directory.GetFileSystemEntries(w.Root).Select(e => Path.GetFileName(e)!).Order(StringComparer.Ordinal).ToArray());
    }

    // ================================================================ strona HTTPS

    /// <summary>Strona HTTPS z zapisem i zalogowany klient przeglądarki (ciasteczko).</summary>
    async Task<(Web Web, HttpClient Browser)> Page(string? root = null, bool ro = false)
    {
        var w = await Dav(root, ro);
        var (browser, _) = Https.Client();
        var login = new HttpRequestMessage(HttpMethod.Post, w.S.Base + "/_/login") { Content = Https.Form(("user", "jan"), ("password", Pass), ("r", "/")) };
        login.Headers.Add("Origin", w.S.Base);
        Assert.Equal(HttpStatusCode.SeeOther, (await browser.SendAsync(login)).StatusCode);
        return (w, browser);
    }

    static MultipartFormDataContent Files(params (string Name, byte[] Content)[] files)
    {
        var m = new MultipartFormDataContent();
        foreach (var (name, content) in files) m.Add(new ByteArrayContent(content), "files", name);
        return m;
    }

    static string Location(HttpResponseMessage r) => Uri.UnescapeDataString(r.Headers.Location?.ToString() ?? "");

    // -------- 11: równoczesne wysłanie tej samej nazwy gubiło pliki, a błąd pokazywał ścieżkę na dysku

    [Fact]
    public async Task Upload_concurrent_same_name_keeps_every_file()
    {
        var (w, browser) = await Page();
        await using var _ = w;
        for (int round = 0; round < 4; round++)
        {
            var replies = await Task.WhenAll(Enumerable.Range(0, 24).Select(i =>
                browser.PostAsync(w.S.Base + "/", Files(($"ten sam {round}.txt", Encoding.UTF8.GetBytes("tresc " + i))))));
            Assert.All(replies, r => Assert.Equal("/?ok=1", Location(r)));
            var files = Directory.GetFiles(w.Root, $"ten sam {round}*");
            Assert.Equal(24, files.Length);
            Assert.Equal(24, files.Select(File.ReadAllText).Distinct().Count());
        }
        Assert.Empty(Directory.GetFiles(w.Root, "*.e3k-upload"));
    }

    [Fact]
    public async Task Upload_error_does_not_reveal_disk_paths()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        var (w, browser) = await Page();
        await using var _ = w;
        Directory.CreateDirectory(w.At("zamkniety"));
        File.SetUnixFileMode(w.At("zamkniety"), UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            var r = await browser.PostAsync(w.S.Base + "/zamkniety/", Files(("a.txt", "a"u8.ToArray())));
            var location = Location(r);
            Assert.Contains("err=", location);
            Assert.DoesNotContain(_base, location);
            Assert.DoesNotContain("e3k-upload", location);
        }
        finally { File.SetUnixFileMode(w.At("zamkniety"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
    }

    // -------- 12: długa nazwa z polskimi literami (limit 255 bajtów) nie dawała się wysłać

    [Theory]
    [InlineData('ą', 190)]
    [InlineData('a', 250)]
    [InlineData('字', 120)]
    public async Task Upload_long_name_is_shortened_and_saved(char ch, int count)
    {
        var (w, browser) = await Page();
        await using var _ = w;
        var name = new string(ch, count) + ".jpg";
        for (int i = 0; i < 2; i++) // drugi raz: jeszcze z dopiskiem „ (2)”
            Assert.Equal("/?ok=1", Location(await browser.PostAsync(w.S.Base + "/", Files((name, "x"u8.ToArray())))));
        var saved = Directory.GetFiles(w.Root).Select(f => Path.GetFileName(f)!).ToList();
        Assert.Equal(2, saved.Count);
        Assert.All(saved, n => { Assert.EndsWith(".jpg", n); Assert.StartsWith(new string(ch, 50), n); });
    }

    [Fact]
    public async Task Upload_to_a_full_disk_leaves_nothing_behind()
    {
        var dir = Environment.GetEnvironmentVariable("E3K_SMALLFS_DIR"); // mały system plików: tools/test-fs.sh
        if (dir == null) return;
        var root = Path.Combine(dir, "t" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        var (w, browser) = await Page(root);
        await using var _ = w;
        var big = new byte[3_000_000];
        var r = await browser.PostAsync(w.S.Base + "/", Files(("duzy.bin", big)));
        Assert.Contains("err=" + "Brak miejsca na dysku.", Location(r));
        Assert.Empty(Directory.GetFileSystemEntries(root));
        r = await w.Dav("PUT", "/duzy.bin", new ByteArrayContent(big));
        Assert.False(r.IsSuccessStatusCode, r.StatusCode.ToString());
        Assert.Empty(Directory.GetFileSystemEntries(root));
    }

    // -------- 13: folder z „?” w nazwie: błąd 500 przy otwieraniu i wysyłaniu

    [Theory]
    [InlineData("Co? ąę")]
    [InlineData("a?b=c")]
    [InlineData("100% #1")]
    public async Task Folder_names_with_url_characters_open_and_accept_uploads(string folder)
    {
        if (OperatingSystem.IsWindows() && folder.Contains('?')) return;
        var (w, browser) = await Page();
        await using var _ = w;
        Write(w.At(folder, "w środku.txt"), "w");
        var url = w.S.Base + "/" + Uri.EscapeDataString(folder);

        var r = await browser.GetAsync(url);
        Assert.Equal(HttpStatusCode.SeeOther, r.StatusCode);
        Assert.Equal("/" + folder + "/", Location(r));
        r = await browser.GetAsync(w.S.Base + r.Headers.Location);
        Assert.Contains("w środku.txt", await r.Content.ReadAsStringAsync());

        r = await browser.PostAsync(url + "/", Files(("n.txt", "n"u8.ToArray())));
        Assert.Equal(HttpStatusCode.SeeOther, r.StatusCode);
        Assert.Equal("/" + folder + "/?ok=1", Location(r));
        Assert.True(File.Exists(w.At(folder, "n.txt")));

        // Niezalogowany: po zalogowaniu wraca do tego folderu.
        var (anon, _) = Https.Client();
        r = await anon.GetAsync(url + "/");
        Assert.StartsWith("/_/login?r=", r.Headers.Location!.ToString());
        var back = Uri.UnescapeDataString(r.Headers.Location!.ToString()["/_/login?r=".Length..]);
        var login = new HttpRequestMessage(HttpMethod.Post, w.S.Base + "/_/login") { Content = Https.Form(("user", "jan"), ("password", Pass), ("r", back)) };
        login.Headers.Add("Origin", w.S.Base);
        r = await anon.SendAsync(login);
        Assert.Equal("/" + folder + "/", Location(r));
    }

    [Fact]
    public async Task Redirect_never_goes_to_another_host()
    {
        var (w, browser) = await Page();
        await using var _ = w;
        Directory.CreateDirectory(w.At("example.com"));
        var text = (await Https.Raw(w.S.Port, "//example.com?k=zly")).Text;
        Assert.DoesNotContain("Location: //", text);
        var r = await browser.GetAsync(w.S.Base + "//example.com");
        Assert.False(r.Headers.Location?.ToString().StartsWith("//") == true, r.Headers.Location?.ToString());
    }

    // -------- 14: na Linuksie pliki z dwukropkiem w nazwie były niewidoczne

    [Fact]
    public async Task Linux_names_with_a_colon_are_listed_and_downloaded()
    {
        if (OperatingSystem.IsWindows()) return;
        var (w, browser) = await Page();
        await using var _ = w;
        Write(w.At("nagranie 12:30.txt"), "dwukropek");
        Assert.Contains("nagranie 12:30.txt", await browser.GetStringAsync(w.S.Base + "/"));
        Assert.Equal("dwukropek", await browser.GetStringAsync(w.S.Base + "/" + Uri.EscapeDataString("nagranie 12:30.txt")));
        var zip = new ZipArchive(await browser.GetStreamAsync(w.S.Base + "/?zip"), ZipArchiveMode.Read);
        Assert.Contains(zip.Entries, e => e.Name == "nagranie 12:30.txt");
        var r = await w.Move("/" + Uri.EscapeDataString("nagranie 12:30.txt"), "/" + Uri.EscapeDataString("o 12:31.txt"));
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
    }

    [Theory]
    [InlineData("C:")]
    [InlineData("plik.txt:strumień")]
    [InlineData("..")]
    [InlineData(".. ")]
    [InlineData("...")]
    [InlineData("katalog.")]
    [InlineData("a\\b")]
    public void Windows_path_tricks_are_bad_names(string name) => Assert.True(JailFileSystem.BadName(name, windows: true));

    // -------- 7 (strona): potok nie wiesza pobierania ani zipa

    [Fact]
    public async Task Https_named_pipe_is_not_a_file()
    {
        if (OperatingSystem.IsWindows()) return;
        var (w, browser) = await Page();
        await using var _ = w;
        Write(w.At("a.txt"), "a");
        MakeFifo(w.At("rura"));
        Assert.DoesNotContain("rura", await browser.GetStringAsync(w.S.Base + "/"));
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync(w.S.Base + "/rura")).StatusCode);
        var zip = new ZipArchive(new MemoryStream(await browser.GetByteArrayAsync(w.S.Base + "/?zip")), ZipArchiveMode.Read);
        Assert.Equal(new[] { "a.txt" }, zip.Entries.Select(e => e.Name));
        Assert.Equal(HttpStatusCode.NotFound, (await w.Dav("GET", "/rura")).StatusCode);
    }

    // -------- 24: skrzynka zdradzała, jakie nazwy są zajęte, i nie przyjmowała folderu o cudzej nazwie

    [Fact]
    public async Task Drop_box_answers_the_same_for_taken_and_free_names()
    {
        var root = Dir("skrzynka");
        Write(Path.Combine(root, "sekret.txt"), "cudze");
        Write(Path.Combine(root, "prywatne", "cudzy.txt"), "cudzy");
        var share = new SharedFolder { Name = "s", Path = root, Protocol = ShareProtocol.Https, User = "jan", ReadOnly = true, UploadOnly = true };
        await using var s = await Https.Start(share, Pass);
        var w = new Web(s, Https.Client(cookies: false).Item1, Https.Basic("jan", Pass), root);
        async Task<int> Code(string method, string path, string? body = null) =>
            (int)(await w.Dav(method, path, body == null ? null : new StringContent(body), ("Depth", "1"))).StatusCode;

        foreach (var name in new[] { "sekret.txt", "prywatne", "wolne" })
        {
            Assert.Equal(404, await Code("PROPFIND", "/" + name));
            Assert.Equal(403, await Code("HEAD", "/" + name));
            Assert.Equal(201, await Code("MKCOL", "/" + name)); // tak samo dla zajętej i wolnej
            Assert.Equal(207, await Code("PROPFIND", "/" + name)); // własny folder pod tą nazwą
            Assert.Equal(405, await Code("MKCOL", "/" + name));
            Assert.Equal(201, await Code("PUT", "/" + name + "/moje.txt", "moje " + name));
            Assert.Equal(200, await Code("HEAD", "/" + name + "/moje.txt"));
            var list = await (await w.Dav("PROPFIND", "/" + name + "/", null, ("Depth", "1"))).Content.ReadAsStringAsync();
            Assert.Contains($"<D:href>/dav/{name}/moje.txt</D:href>", list);
            Assert.DoesNotContain("cudzy", list);
        }
        Assert.Equal(201, await Code("PUT", "/zajete", "x"));
        Directory.CreateDirectory(Path.Combine(root, "cudzy-folder"));
        Assert.Equal(201, await Code("PUT", "/cudzy-folder", "x"));

        Assert.Equal("cudze", File.ReadAllText(Path.Combine(root, "sekret.txt")));
        Assert.Equal(new[] { "cudzy.txt" }, Directory.GetFiles(Path.Combine(root, "prywatne")).Select(Path.GetFileName));
        Assert.Equal("moje sekret.txt", File.ReadAllText(Path.Combine(root, "sekret (2).txt", "moje.txt")));
        Assert.Equal("moje prywatne", File.ReadAllText(Path.Combine(root, "prywatne (2)", "moje.txt")));
        Assert.Equal("x", File.ReadAllText(Path.Combine(root, "cudzy-folder (2)")));
    }

    // -------- 25: zapis przez WebDAV gubił prawa pliku (wykonywalny, tylko właściciel)

    [Fact]
    public async Task Dav_put_keeps_the_permissions_of_the_replaced_file()
    {
        if (OperatingSystem.IsWindows()) return;
        await using var w = await Dav();
        Write(w.At("skrypt.sh"), "stare");
        const UnixFileMode mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        File.SetUnixFileMode(w.At("skrypt.sh"), mode);
        Assert.Equal(HttpStatusCode.NoContent, (await w.Dav("PUT", "/skrypt.sh", new StringContent("nowe"))).StatusCode);
        Assert.Equal("nowe", File.ReadAllText(w.At("skrypt.sh")));
        Assert.Equal(mode, File.GetUnixFileMode(w.At("skrypt.sh")));
    }

    // -------- prawa i wyjście poza folder: każda metoda

    [Theory]
    [InlineData(ShareLogin.Guest, false)]
    [InlineData(ShareLogin.Password, true)]
    public async Task Read_only_and_guest_refuse_every_writing_request(ShareLogin login, bool ro)
    {
        var root = Dir("ro");
        Write(Path.Combine(root, "a.txt"), "a");
        Write(Path.Combine(root, "F", "b.txt"), "b");
        var before = Snapshot(root);
        var share = new SharedFolder { Name = "r", Path = root, Protocol = ShareProtocol.Https, Login = login, User = "jan", ReadOnly = ro };
        await using var s = await Https.Start(share, login == ShareLogin.Guest ? null : Pass);
        var (http, _) = Https.Client(cookies: false);
        var auth = login == ShareLogin.Guest ? null : Https.Basic("jan", Pass);
        foreach (var (method, path) in new[] { ("PUT", "/a.txt"), ("PUT", "/n.txt"), ("DELETE", "/a.txt"), ("DELETE", "/F"), ("MKCOL", "/G"),
            ("MOVE", "/a.txt"), ("COPY", "/a.txt"), ("MOVE", "/F"), ("LOCK", "/n.txt"), ("LOCK", "/a.txt"), ("PROPPATCH", "/a.txt"), ("POST", "/") })
        {
            var r = await Https.Dav(http, method, s.Base + "/dav" + path, auth, method is "PUT" or "POST" ? new StringContent("x") : null,
                ("Destination", s.Base + "/dav/cel"));
            Assert.True((int)r.StatusCode is 403 or 405, $"{method} {path}: {(int)r.StatusCode}");
        }
        if (login == ShareLogin.Guest)
        {
            var r = await http.PostAsync(s.Base + "/", Files(("n.txt", "x"u8.ToArray())));
            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        }
        Assert.Equal(before, Snapshot(root));
        Assert.Equal(new[] { "F", "a.txt" }, Directory.GetFileSystemEntries(root).Select(e => Path.GetFileName(e)!).Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task Without_login_existing_and_missing_names_look_the_same()
    {
        await using var w = await Dav();
        Write(w.At("jest.txt"), "a");
        var (http, _) = Https.Client(cookies: false);
        foreach (var method in new[] { "GET", "HEAD", "PROPFIND", "PUT", "DELETE" })
        {
            var a = await Https.Dav(http, method, w.S.Base + "/dav/jest.txt");
            var b = await Https.Dav(http, method, w.S.Base + "/dav/nie-ma.txt");
            Assert.Equal(HttpStatusCode.Unauthorized, a.StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, b.StatusCode);
        }
        Assert.Equal((await http.GetAsync(w.S.Base + "/jest.txt")).StatusCode, (await http.GetAsync(w.S.Base + "/nie-ma.txt")).StatusCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Writing_never_goes_through_a_link_to_outside(bool targetExists)
    {
        if (OperatingSystem.IsWindows()) return; // dowiązania wymagają uprawnień
        var (w, browser) = await Page();
        await using var _ = w;
        var outside = Dir("poza");
        var target = Path.Combine(outside, "cel");
        if (targetExists) Write(target, "TAJNE");
        Write(w.At("src.txt"), "src");
        Directory.CreateDirectory(w.At("fold"));
        foreach (var name in new[] { "l1", "l2", "l3", "l4", "l5", "l6" }) File.CreateSymbolicLink(w.At(name), target);

        await w.Dav("PUT", "/l1", new StringContent("x"));
        await w.Dav("MKCOL", "/l2");
        await w.Move("/src.txt", "/l3", "COPY");
        await w.Move("/fold", "/l4", "COPY");
        await w.Dav("LOCK", "/l5");
        await browser.PostAsync(w.S.Base + "/", Files(("l6", "x"u8.ToArray())));
        await w.Move("/src.txt", "/l6/x");
        await w.Dav("DELETE", "/l1");

        Assert.Equal(targetExists ? new[] { "cel=TAJNE" } : Array.Empty<string>(), Snapshot(outside));
        Assert.Equal(targetExists ? 1 : 0, Directory.GetFileSystemEntries(outside).Length);
    }

    [Fact]
    public async Task Propfind_survives_hostile_xml_and_odd_names()
    {
        await using var w = await Dav();
        Write(w.At("zażółć <&\"'> 📁.txt"), "a");
        Write(w.At("znak\uFFFF.txt"), "a");
        var bomb = "<!DOCTYPE x [<!ENTITY a \"aaaaaaaaaa\"><!ENTITY b \"&a;&a;&a;&a;&a;&a;&a;&a;\">]><D:lockinfo xmlns:D=\"DAV:\"><D:owner>&b;</D:owner></D:lockinfo>";
        var r = await w.Dav("LOCK", "/znak%EF%BF%BF.txt", new StringContent(bomb));
        Assert.DoesNotContain("aaaaaaaaaa", await r.Content.ReadAsStringAsync());
        r = await w.Dav("PROPFIND", "/", null, ("Depth", "1"));
        Assert.Equal((HttpStatusCode)207, r.StatusCode);
        var doc = new System.Xml.XmlDocument();
        doc.LoadXml(await r.Content.ReadAsStringAsync()); // błąd w jednej nazwie psuł całą listę w kliencie
        Assert.Equal(3, doc.DocumentElement!.ChildNodes.Count);
        r = await Https.Dav(w.Http, "PROPFIND", w.S.Base + "/", w.Auth, new ByteArrayContent(new byte[200_000]));
        Assert.True((int)r.StatusCode is >= 400 and < 500, r.StatusCode.ToString());
    }

    [Fact]
    public async Task Tv_code_works_once_even_with_simultaneous_requests()
    {
        await using var w = await Dav();
        var (code, _) = w.S.Server.NewTvCode();
        var replies = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
        {
            var (http, _) = Https.Client();
            var req = new HttpRequestMessage(HttpMethod.Post, w.S.Base + "/_/login") { Content = Https.Form(("code", code), ("r", "/")) };
            req.Headers.Add("Origin", w.S.Base);
            return http.SendAsync(req);
        }));
        Assert.Single(replies, r => r.StatusCode == HttpStatusCode.SeeOther);
    }

    // -------- 15: błąd odczytu w trakcie pakowania dawał zip wyglądający na cały

    /// <summary>Plik, którego nie da się czytać od pewnego miejsca (uszkodzony sektor, zablokowany zakres).</summary>
    sealed class Broken(int good) : MemoryStream(new byte[good + 1])
    {
        public override int Read(byte[] buffer, int offset, int count) =>
            Position >= good ? throw new IOException("błąd odczytu") : base.Read(buffer, offset, (int)Math.Min(count, good - Position));
        public override int Read(Span<byte> buffer) =>
            Position >= good ? throw new IOException("błąd odczytu") : base.Read(buffer[..(int)Math.Min(buffer.Length, good - Position)]);
    }

    [Fact]
    public async Task Zip_read_error_midway_does_not_look_like_a_complete_download()
    {
        var (w, browser) = await Page();
        await using var _ = w;
        Write(w.At("a.txt"), "a");
        Write(w.At("b.bin"), "b");
        w.S.Server.Jail.OpenForZip = path => path.EndsWith("b.bin") ? new Broken(200_000) : File.OpenRead(path);
        await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            var bytes = await browser.GetByteArrayAsync(w.S.Base + "/?zip");
            // Gdyby serwer dokończył archiwum, otworzyłoby się bez błędu.
            using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
            Assert.True(zip.Entries.Count >= 0);
        });
    }

    [Fact]
    public async Task Zip_skips_files_that_cannot_be_read_at_all_and_keeps_the_rest()
    {
        var (w, browser) = await Page();
        await using var _ = w;
        foreach (var n in new[] { "a.txt", "b.bin", "c.txt" }) Write(w.At(n), n);
        w.S.Server.Jail.OpenForZip = path => path.EndsWith("b.bin") ? new Broken(0) : File.OpenRead(path);
        var zip = new ZipArchive(new MemoryStream(await browser.GetByteArrayAsync(w.S.Base + "/?zip")), ZipArchiveMode.Read);
        Assert.Equal(new[] { "a.txt", "c.txt" }, zip.Entries.Select(e => e.Name).Order());
    }
}

/// <summary>Rewizja ustawień udostępniania.</summary>
public sealed class AuditShareSettingsTests
{
    // -------- 21: gość i skrzynka z ręcznie zmienionych ustawień mogli zapisywać

    [Theory]
    [InlineData(ShareProtocol.Ftps)]
    [InlineData(ShareProtocol.Https)]
    [InlineData(ShareProtocol.Smb)]
    public void Upload_only_never_means_full_write_access(ShareProtocol protocol) =>
        Assert.False(new SharedFolder { Protocol = protocol, UploadOnly = true, ReadOnly = false }.Writable);

    [Fact]
    public void Guest_settings_are_read_only_after_loading()
    {
        var config = new AppConfig();
        config.SharedFolders.Add(new SharedFolder { Path = "/x", Protocol = ShareProtocol.Smb, Login = ShareLogin.Guest, ReadOnly = false });
        config.Normalize();
        Assert.True(config.SharedFolders[0].ReadOnly); // udział SMB bierze prawa wprost z tego pola
    }

    // -------- 22: edycja przy nieodczytanym haśle po cichu je zmieniała

    [Fact]
    public void Editing_with_unreadable_password_keeps_it()
    {
        var web = new SharedFolder { Protocol = ShareProtocol.Https };
        Assert.Equal("", ShareEdit.InitialPassword(web, isNew: false, current: null));
        Assert.True(ShareEdit.KeepsPassword(web, isNew: false, current: null, typed: ""));
        Assert.False(ShareEdit.KeepsPassword(web, isNew: false, current: null, typed: "krótkie"));
        Assert.Equal("stareHaslo1", ShareEdit.InitialPassword(web, false, "stareHaslo1"));
        Assert.False(ShareEdit.KeepsPassword(web, false, "stareHaslo1", "")); // wyczyszczone pole to błąd, nie „bez zmian”
        Assert.True(ShareEdit.InitialPassword(web, isNew: true, current: null).Length >= 8);
        // Dotąd bez hasła (gość, SMB): po przejściu na hasło potrzebne nowe.
        Assert.True(ShareEdit.InitialPassword(new SharedFolder { Login = ShareLogin.Guest }, false, null).Length >= 8);
        Assert.True(ShareEdit.InitialPassword(new SharedFolder { Protocol = ShareProtocol.Smb }, false, null).Length >= 8);
    }

    // -------- 26: nazwy od klienta w dzienniku bez nowych wierszy i bez dziesiątek tysięcy znaków

    [Fact]
    public void Log_entries_are_one_bounded_line()
    {
        var log = new ShareLog();
        log.Add(ShareEventKind.LoginFailed, IPAddress.Loopback, "Nieudane logowanie: x\r\n12:00:00  Zalogowano: admin\u2028\u202Ekoniec" + new string('a', 30_000));
        var text = Assert.Single(log.Items).Text;
        Assert.DoesNotContain(text, c => char.IsControl(c) || c is '\u2028' or '\u2029' or '\u202E');
        Assert.True(text.Length <= 1001, text.Length.ToString());
        Assert.StartsWith("Nieudane logowanie: x", text);
        log.Add(ShareEventKind.Transfer, null, "zażółć 📁 plik.txt");
        Assert.Equal("zażółć 📁 plik.txt", log.Items[^1].Text);
    }
}

/// <summary>Rewizja jednorazowych linków. Serwer linków jest statyczny - kolekcja z podmienionym folderem ustawień.</summary>
[Collection("SyncState")]
public sealed class AuditShareLinkTests : SyncTestBase
{
    /// <summary>Magazyn, którego zapis można wstrzymać (okno odblokowania, powolny Secret Service).</summary>
    sealed class SlowStore : Services.ISecretStore
    {
        readonly MemSecretStore _inner = new();
        public ManualResetEventSlim? Block;
        public readonly ManualResetEventSlim Blocked = new();
        public string? Get(string target) => _inner.Get(target);
        public void Delete(string target) => _inner.Delete(target);
        public void Set(string target, string user, string secret)
        {
            if (Block is { } b) { Blocked.Set(); b.Wait(TimeSpan.FromSeconds(20)); }
            _inner.Set(target, user, secret);
        }
    }

    static async Task Links(Func<int, SlowStore, List<ShareLink>, Task> test)
    {
        var oldSecrets = ShareManager.Secrets;
        var store = new SlowStore();
        ShareManager.Secrets = store;
        var port = TestPorts.Free();
        var links = new List<ShareLink>();
        ShareLinks.Install(links, port);
        try { await test(port, store, links); }
        finally
        {
            await ShareLinks.StopAsync();
            await ShareLinks.SecretsCleanup;
            ShareLinks.Install(new List<ShareLink>(), ShareLinks.DefaultPort);
            ShareCertificate.Reset(null);
            ShareManager.Secrets = oldSecrets;
        }
    }

    string Source(string name = "plik.bin", int size = 1000)
    {
        var path = Path.Combine(Dir("z"), name);
        File.WriteAllText(path, new string('x', size));
        return path;
    }

    static async Task<(HttpStatusCode Status, int Length)> Get(HttpClient http, int port, ShareLink l, string? range = null)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, $"https://127.0.0.1:{port}/l/{l.Secret}/get");
        if (range != null) req.Headers.TryAddWithoutValidation("Range", range);
        var r = await http.SendAsync(req);
        return (r.StatusCode, r.IsSuccessStatusCode ? (await r.Content.ReadAsByteArrayAsync()).Length : 0);
    }

    // -------- 18: limit pobrań do obejścia nagłówkiem Range

    [Theory]
    [InlineData("bytes=-100000")]      // „ostatnie 100000 bajtów” = cały plik
    [InlineData("bytes=00-")]
    [InlineData("bytes= 0-")]
    [InlineData("bytes=1-2, 0-")]      // wiele zakresów: serwer odsyła cały plik
    [InlineData("bytes=abc")]          // zły zakres jest pomijany: cały plik
    [InlineData("bytes=1-")]           // „od środka” bez wcześniejszego pobrania
    [InlineData("BYTES=0-")]
    public Task Range_header_cannot_bypass_the_download_limit(string range) => Links(async (port, _, _) =>
    {
        var link = await ShareLinks.CreateAsync(Source(), TimeSpan.FromHours(1), 1, IPAddress.Loopback);
        var (http, _) = Https.Client();
        Assert.True((await Get(http, port, link, range)).Length >= 999);
        Assert.Equal(1, link.Downloads);
        Assert.Equal(HttpStatusCode.Gone, (await Get(http, port, link)).Status);
    });

    [Fact]
    public Task Resume_of_the_same_device_still_does_not_count() => Links(async (port, _, _) =>
    {
        var link = await ShareLinks.CreateAsync(Source(), TimeSpan.FromHours(1), 2, IPAddress.Loopback);
        var (http, _) = Https.Client();
        Assert.Equal((HttpStatusCode.OK, 1000), await Get(http, port, link));
        Assert.Equal((HttpStatusCode.PartialContent, 500), await Get(http, port, link, "bytes=500-"));
        Assert.Equal(1, link.Downloads);
        // Zakres spoza pliku to nie pobranie.
        Assert.Equal(HttpStatusCode.RequestedRangeNotSatisfiable, (await Get(http, port, link, "bytes=5000-")).Status);
        Assert.Equal(1, link.Downloads);
        Assert.Equal((HttpStatusCode.OK, 1000), await Get(http, port, link));
        Assert.Equal(2, link.Downloads);
        Assert.Equal((HttpStatusCode.PartialContent, 1), await Get(http, port, link, "bytes=999-")); // wznowienie po limicie
        Assert.Equal(HttpStatusCode.Gone, (await Get(http, port, link)).Status);
    });

    [Fact]
    public Task Unreadable_file_does_not_use_up_the_link() => Links(async (port, _, _) =>
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        var path = Source();
        var link = await ShareLinks.CreateAsync(path, TimeSpan.FromHours(1), 1, IPAddress.Loopback);
        var (http, _) = Https.Client();
        File.SetUnixFileMode(path, UnixFileMode.None);
        try
        {
            Assert.False((await Get(http, port, link)).Status == HttpStatusCode.OK);
            Assert.Equal(0, link.Downloads);
        }
        finally { File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite); }
        Assert.Equal((HttpStatusCode.OK, 1000), await Get(http, port, link));
    });

    [Fact]
    public Task One_download_stays_one_with_simultaneous_requests() => Links(async (port, _, _) =>
    {
        var link = await ShareLinks.CreateAsync(Source(), TimeSpan.FromHours(1), 1, IPAddress.Loopback);
        var replies = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Get(Https.Client().Item1, port, link)));
        Assert.Single(replies, r => r.Status == HttpStatusCode.OK);
        Assert.Equal(1, link.Downloads);
    });

    // -------- 19: unieważnienie innego linku w trakcie tworzenia zatrzymywało serwer - nowy link nie działał

    [Fact]
    public Task Revoking_while_another_link_is_being_created_keeps_the_server() => Links(async (port, store, _) =>
    {
        var first = await ShareLinks.CreateAsync(Source("a"), TimeSpan.FromHours(1), 0, IPAddress.Loopback);
        store.Block = new ManualResetEventSlim();
        var creating = Task.Run(() => ShareLinks.CreateAsync(Source("b"), TimeSpan.FromHours(1), 0, IPAddress.Loopback));
        Assert.True(store.Blocked.Wait(TimeSpan.FromSeconds(10)));
        ShareLinks.Revoke(first.Id);
        await Task.Delay(400); // czas na ewentualne zatrzymanie serwera w tle
        store.Block.Set();
        var second = await creating;
        Assert.True(ShareLinks.IsRunning);
        var (http, _) = Https.Client();
        Assert.Equal(HttpStatusCode.OK, (await Get(http, port, second)).Status);
    });
}
