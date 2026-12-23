using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using Explorer3000.Models;
using Explorer3000.Services.Sharing;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Jedno urządzenie w sieci nie może zająć wszystkich połączeń serwera: limit na adres, a drugi adres (127.0.0.2)
/// nadal się łączy. Połączenia „bezczynne” - tak robi to najtaniej ktoś, kto chce zablokować udostępnienie.
/// </summary>
public sealed class AuditShareAddressLimitTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("e3k-limit-").FullName;
    readonly List<TcpClient> _held = new();

    public void Dispose()
    {
        foreach (var c in _held) c.Dispose();
        try { Directory.Delete(_root, true); } catch { }
    }

    async Task<TcpClient> From(string address, int port)
    {
        var c = new TcpClient(new IPEndPoint(IPAddress.Parse(address), 0)) { ReceiveTimeout = 5000 };
        _held.Add(c);
        await c.ConnectAsync(IPAddress.Loopback, port);
        return c;
    }

    async Task Hog(int port, int count)
    {
        for (int i = 0; i < count; i++)
            try { await From("127.0.0.1", port); }
            catch (SocketException) { } // odrzucone, zanim klient skończył się łączyć
        await Task.Delay(500); // serwer zdążył przyjąć (i ewentualnie zamknąć) wszystkie
    }

    /// <summary>Ile z trzymanych połączeń serwer zostawił otwartych (zamknięte dają koniec strumienia).</summary>
    static int StillOpen(IEnumerable<TcpClient> clients) => clients.Count(c =>
    {
        var s = c.Client;
        var buffer = new byte[4096];
        try
        {
            while (s.Poll(100_000, SelectMode.SelectRead))
                if (s.Receive(buffer) == 0) return false;
            return true;
        }
        catch (SocketException) { return false; }
    });

    SharedFolder Share(ShareProtocol protocol) =>
        new() { Name = "f", Path = _root, Protocol = protocol, Login = ShareLogin.Password, User = "jan", Port = TestPorts.Free() };

    static async Task<string> HttpsStatus(TcpClient tcp)
    {
        using var ssl = new SslStream(tcp.GetStream(), false, (_, _, _, _) => true);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "127.0.0.1" }, timeout.Token);
        await ssl.WriteAsync(Encoding.ASCII.GetBytes("GET /favicon.ico HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n"), timeout.Token);
        return await new StreamReader(ssl).ReadLineAsync(timeout.Token) ?? "";
    }

    [Fact]
    public async Task Ftps_one_address_cannot_take_all_connections()
    {
        var share = Share(ShareProtocol.Ftps);
        await using var server = new FtpsShareServer(share, "TajneHaslo123", Https.Cert);
        await server.StartAsync(IPAddress.Loopback);
        await Hog(share.Port, 40);
        Assert.InRange(StillOpen(_held), 8, 16);

        var other = await From("127.0.0.2", share.Port);
        var reader = new StreamReader(other.GetStream());
        Assert.StartsWith("220", await reader.ReadLineAsync());
        await other.GetStream().WriteAsync("AUTH TLS\r\n"u8.ToArray());
        Assert.StartsWith("234", await reader.ReadLineAsync());
        Assert.Single(server.Log.Items, e => e.Kind == ShareEventKind.Rejected);

        // Zamknięte połączenia zwalniają miejsce: ten sam adres znowu się łączy.
        foreach (var c in _held) c.Dispose();
        _held.Clear();
        await Task.Delay(1000);
        for (int i = 0; i < 16; i++)
            Assert.StartsWith("220", await new StreamReader((await From("127.0.0.1", share.Port)).GetStream()).ReadLineAsync());
        await Task.Delay(500);
        Assert.Equal(16, StillOpen(_held));
    }

    [Fact]
    public async Task Https_one_address_cannot_take_all_connections()
    {
        var share = Share(ShareProtocol.Https);
        await using var server = new HttpsShareServer(share, "TajneHaslo123", Https.Cert);
        await server.StartAsync(IPAddress.Loopback);
        await Hog(share.Port, 80);

        Assert.Contains("404", await HttpsStatus(await From("127.0.0.2", share.Port)));
        Assert.InRange(StillOpen(_held.Take(80)), 16, 32);
    }

    [Fact]
    public async Task Links_one_address_cannot_take_all_connections()
    {
        int port = TestPorts.Free();
        var server = new LinkServer(port, Https.Cert, new ShareLog());
        await server.StartAsync(IPAddress.Loopback);
        try
        {
            await Hog(port, 40);

            // Nieznany sekret = 404, ale odpowiedź przychodzi.
            Assert.Contains("404", await HttpsStatus(await From("127.0.0.2", port)));
            Assert.InRange(StillOpen(_held.Take(40)), 8, 16);
        }
        finally
        {
            await server.StopAsync();
        }
    }
}
