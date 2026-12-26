using System.Net;
using System.Net.Sockets;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sharing;

namespace Explorer3000.Core.Tests;

/// <summary>FTPS po zerwanym połączeniu: odczyt łączy się od nowa, a zapis mówi po ludzku, co się stało.</summary>
[Collection(AuditRemoteStatics.Name)]
public sealed class RemoteFtpLostTests : IAsyncLifetime
{
    const string Pass = "e3k-test-ftps-1";
    readonly string _root = Directory.CreateTempSubdirectory("e3k-ftps-zerwane").FullName;
    readonly System.Security.Cryptography.X509Certificates.X509Certificate2 _cert = ShareCertificate.Create();
    readonly int _port = TestPorts.Free();
    readonly RemoteConnection _c;
    readonly (ISecretStore?, Func<CertificateQuestion, bool>?, Func<IReadOnlyList<RemoteConnection>>?) _before = (Remote.Secrets, Remote.ConfirmCertificate, Remote.Connections);
    FtpsShareServer? _server;
    Relay? _relay;

    public RemoteFtpLostTests()
    {
        File.WriteAllText(Path.Combine(_root, "plik.txt"), "treść");
        FtpProvider.ReplyTimeout = 3000;
        _c = new RemoteConnection { Name = "t", Protocol = RemoteProtocol.Ftps, Host = "127.0.0.1", Port = _port, User = "jan", Auth = RemoteAuth.Password };
        var secrets = new MemSecretStore();
        secrets.Set(_c.CredentialTarget, _c.User, Pass);
        Remote.Secrets = secrets;
        Remote.ConfirmCertificate = _ => true;
        Remote.Connections = () => new[] { _c };
    }

    public async Task InitializeAsync() => _server = await StartAsync();

    public async Task DisposeAsync()
    {
        Remote.Disconnect(_c);
        FtpProvider.ReplyTimeout = 60000;
        (Remote.Secrets, Remote.ConfirmCertificate, Remote.Connections) = _before;
        _relay?.Dispose();
        if (_server != null) await _server.DisposeAsync();
        _cert.Dispose();
        Directory.Delete(_root, true);
    }

    async Task<FtpsShareServer> StartAsync(int? port = null)
    {
        var share = new SharedFolder { Name = "t", Path = _root, Protocol = ShareProtocol.Ftps, Login = ShareLogin.Password, User = "jan", Port = port ?? _port };
        var server = new FtpsShareServer(share, Pass, _cert);
        await server.StartAsync(IPAddress.Loopback);
        return server;
    }

    string Uri(string path) => RemotePath.Format(_c, path);

    async Task<string[]> Names() => (await Remote.ListAsync(Uri("/"))).Select(e => e.Name).ToArray();

    /// <summary>Tyle bezczynności, że przed następnym poleceniem program sprawdza sesję.</summary>
    static readonly TimeSpan Idle = FtpProvider.IdleCheck + TimeSpan.FromMilliseconds(200);

    [Fact]
    public async Task Listing_after_server_restart_works_the_first_time()
    {
        Assert.Equal(new[] { "plik.txt" }, await Names());

        await _server!.DisposeAsync();
        _server = await StartAsync();
        await Task.Delay(Idle);

        Assert.Equal(new[] { "plik.txt" }, await Names());
    }

    [Fact]
    public async Task Server_that_is_gone_is_reported_without_library_messages()
    {
        await Names();

        await _server!.DisposeAsync();
        _server = null;
        await Task.Delay(Idle);

        var ex = await Assert.ThrowsAnyAsync<Exception>(Names);
        Assert.Contains($"Port {_port} na serwerze 127.0.0.1 jest zamknięty", ex.Message);
    }

    [Fact]
    public async Task Connection_lost_while_writing_is_named_and_not_repeated()
    {
        // Serwer za przekaźnikiem, który zrywa połączenie sterujące w chwili wysłania polecenia.
        var behind = TestPorts.Free();
        await _server!.DisposeAsync();
        _server = await StartAsync(behind);
        _relay = new Relay(_port, behind);
        Assert.Equal(new[] { "plik.txt" }, await Names());

        _relay.CutOnNextRequest = true;
        var ex = await Assert.ThrowsAsync<IOException>(() => Remote.CreateDirectoryAsync(Uri("/nowy")));

        Assert.Equal("Połączenie z serwerem 127.0.0.1 zostało zerwane.", ex.Message);
        Assert.Equal(new[] { "plik.txt" }, await Names()); // następna operacja łączy się od nowa
    }

    [Theory]
    [InlineData("421", true)]
    [InlineData("550", false)]
    public void Server_answer_is_not_a_lost_connection(string code, bool lost) =>
        Assert.Equal(lost, FtpProvider.IsConnectionLost(new IOException("x", new FluentFTP.Exceptions.FtpCommandException(code, "x"))));

    [Fact]
    public async Task Reading_is_repeated_when_the_connection_breaks_during_the_command()
    {
        var behind = TestPorts.Free();
        await _server!.DisposeAsync();
        _server = await StartAsync(behind);
        _relay = new Relay(_port, behind);
        await Names();

        _relay.CutOnNextRequest = true;

        Assert.Equal(new[] { "plik.txt" }, await Names());
    }

    [Fact]
    public void Socket_error_deep_inside_is_a_lost_connection()
    {
        Assert.True(FtpProvider.IsConnectionLost(new AggregateException(new IOException("x", new SocketException(104)))));
        Assert.False(FtpProvider.IsConnectionLost(new IOException("brak miejsca na dysku")));
    }

    /// <summary>Przekaźnik TCP. Na żądanie zrywa połączenie, gdy klient coś wyśle, zanim dotrze to do serwera.</summary>
    sealed class Relay : IDisposable
    {
        readonly TcpListener _listener;
        readonly int _target;
        public volatile bool CutOnNextRequest;

        public Relay(int port, int target)
        {
            _target = target;
            _listener = new TcpListener(IPAddress.Loopback, port);
            _listener.Start();
            _ = AcceptAsync();
        }

        async Task AcceptAsync()
        {
            try
            {
                while (true) _ = ServeAsync(await _listener.AcceptTcpClientAsync());
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException) { }
        }

        async Task ServeAsync(TcpClient client)
        {
            using var closing = client;
            using var server = new TcpClient();
            try
            {
                await server.ConnectAsync(IPAddress.Loopback, _target);
                _ = server.GetStream().CopyToAsync(client.GetStream()).ContinueWith(_ => client.Close(), TaskScheduler.Default);
                var buffer = new byte[16384];
                for (int n; (n = await client.GetStream().ReadAsync(buffer)) > 0;)
                {
                    if (CutOnNextRequest)
                    {
                        CutOnNextRequest = false;
                        client.LingerState = new LingerOption(true, 0); // RST, jak po padzie serwera
                        return;
                    }
                    await server.GetStream().WriteAsync(buffer.AsMemory(0, n));
                }
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException) { }
        }

        public void Dispose() => _listener.Stop();
    }
}
