using System.Collections.Concurrent;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>Co odpowiada na porcie serwera (bez logowania).</summary>
public enum ProbedService
{
    /// <summary>Nie wiadomo (serwer milczy albo odpowiada czymś nieznanym).</summary>
    Unknown,
    /// <summary>Port zamknięty: serwer odrzucił połączenie.</summary>
    Closed,
    /// <summary>Serwer nie odpowiada albo nie istnieje (limit czasu, zła nazwa).</summary>
    Unreachable,
    /// <summary>SSH, czyli SFTP (powitanie „SSH-2.0-…”).</summary>
    Ssh,
    /// <summary>FTP bez szyfrowania (powitanie „220”, w FEAT brak AUTH TLS).</summary>
    Ftp,
    /// <summary>FTP z obsługą jawnego FTPS (powitanie „220”, w FEAT „AUTH TLS”).</summary>
    FtpWithTls,
    /// <summary>Niejawne FTPS: najpierw TLS, potem „220”.</summary>
    FtpsImplicit,
    /// <summary>Inna usługa z TLS (np. HTTPS).</summary>
    OtherTls,
    /// <summary>Inna usługa, która sama się przedstawia (np. serwer poczty).</summary>
    Other,
}

/// <summary>Wynik sprawdzenia portu: usługa i jej powitanie (np. „SSH-2.0-SFTPGo_2.6.0”).</summary>
public sealed record ProbeResult(ProbedService Service, string? Banner = null, string? Error = null)
{
    /// <summary>Opis dla użytkownika: „serwer SFTP (SSH-2.0-SFTPGo_2.6.0)”.</summary>
    public string Describe()
    {
        var what = Service switch
        {
            ProbedService.Ssh => L.T("serwer SFTP (SSH)"),
            ProbedService.Ftp => L.T("serwer FTP bez szyfrowania"),
            ProbedService.FtpWithTls => L.T("serwer FTP z szyfrowaniem (FTPS jawne)"),
            ProbedService.FtpsImplicit => L.T("serwer FTPS niejawny (TLS od razu)"),
            ProbedService.OtherTls => L.T("usługa szyfrowana TLS, ale nie FTP (np. strona HTTPS)"),
            ProbedService.Other => L.T("inna usługa, nie serwer plików"),
            ProbedService.Closed => L.T("nic (port zamknięty)"),
            ProbedService.Unreachable => L.T("nic (serwer nie odpowiada)"),
            _ => L.T("usługa, której nie udało się rozpoznać"),
        };
        return Banner is { Length: > 0 } b ? $"{what} ({b})" : what;
    }
}

/// <summary>Podpowiedź po sprawdzeniu portu: jaki protokół ustawić w połączeniu.</summary>
public sealed record ProtocolSuggestion(RemoteProtocol Protocol, bool FtpsImplicit)
{
    public string Name => Protocol switch
    {
        RemoteProtocol.Ftps => FtpsImplicit ? L.T("FTPS niejawne") : "FTPS",
        _ => RemoteConnection.ProtocolNameOf(Protocol),
    };
}

/// <summary>
/// Połączenie ustawione na inny protokół niż ten, który działa na porcie (np. FTPS na porcie serwera SFTP).
/// Okno pokazuje komunikat i przycisk „Zmień na … i połącz” (<see cref="RemoteProbe.Apply"/>).
/// </summary>
public sealed class RemoteProtocolMismatchException(RemoteConnection c, ProbeResult found, ProtocolSuggestion? suggestion, Exception? inner = null)
    : Exception(BuildMessage(c, found, suggestion), inner)
{
    public RemoteConnection Connection { get; } = c;
    public ProbeResult Found { get; } = found;
    /// <summary>Protokół do ustawienia; null, gdy na porcie nie ma serwera plików.</summary>
    public ProtocolSuggestion? Suggestion { get; } = suggestion;

    /// <summary>Samo rozpoznanie (bez rady), do okna z pytaniem „Zmienić protokół…?”.</summary>
    public string Finding { get; } = FindingText(c, found);

    /// <summary>Pytanie do okna bez przycisku w panelu (pasek boczny, okno wyboru folderu).</summary>
    public string Question => Suggestion is { } s
        ? Finding + "\n\n" + L.T($"Zmienić protokół na {s.Name} w ustawieniach hosta i połączyć?")
        : Message;

    static string FindingText(RemoteConnection c, ProbeResult found) =>
        L.T($"Na porcie {c.Port} serwera {c.Host} działa {found.Describe()}, a połączenie jest ustawione jako {RemoteProbe.ConfiguredName(c)}.");

    static string BuildMessage(RemoteConnection c, ProbeResult found, ProtocolSuggestion? s)
    {
        var text = FindingText(c, found);
        return s != null
            ? text + "\n\n" + L.T($"Zmień protokół na {s.Name} w ustawieniach hosta.")
            : text + "\n\n" + L.T("Sprawdź numer portu w ustawieniach hosta.");
    }
}

/// <summary>
/// Rozpoznawanie usługi na porcie po tym, jak się przedstawia: SSH wysyła „SSH-2.0-…”, FTP „220 …” (a FEAT mówi,
/// czy jest AUTH TLS), niejawne FTPS milczy do czasu TLS. Bez logowania i bez wysyłania hasła.
/// Używane przed pierwszym połączeniem (szybkie sprawdzenie powitania, zanim program zapyta o hasło),
/// po nieudanym połączeniu (pełne sprawdzenie z TLS) i przez przycisk „Wykryj” w oknie sposobu połączenia.
/// </summary>
public static class RemoteProbe
{
    static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);
    static readonly TimeSpan GreetingTimeout = TimeSpan.FromSeconds(3);

    /// <summary>Połączenia (adres, port, protokół), dla których szybkie sprawdzenie już przeszło w tym procesie.</summary>
    static readonly ConcurrentDictionary<string, bool> Checked = new();

    static string Key(RemoteConnection c) => $"{c.Host}|{c.Port}|{c.Protocol}|{c.FtpsImplicit}";

    public static string ConfiguredName(RemoteConnection c) => c.Protocol switch
    {
        RemoteProtocol.Ftps => c.FtpsImplicit ? L.T("FTPS niejawne") : "FTPS",
        _ => c.ProtocolName,
    };

    /// <summary>Pełne sprawdzenie portu (z próbą TLS, gdy serwer milczy). Nie rzuca wyjątków poza anulowaniem.</summary>
    public static Task<ProbeResult> DetectAsync(string host, int port, CancellationToken ct = default) => DetectAsync(host, port, tryTls: true, ct);

    static async Task<ProbeResult> DetectAsync(string host, int port, bool tryTls, CancellationToken ct)
    {
        using var tcp = new TcpClient();
        var refused = await ConnectAsync(tcp, host, port, ct).ConfigureAwait(false);
        if (refused != null) return refused;
        var stream = tcp.GetStream();
        var greeting = await ReadLineAsync(stream, GreetingTimeout, ct).ConfigureAwait(false);
        if (greeting != null) return await FromGreetingAsync(stream, greeting, ct).ConfigureAwait(false);
        if (!tryTls) return new ProbeResult(ProbedService.Unknown);
        return await DetectTlsAsync(host, port, ct).ConfigureAwait(false);
    }

    /// <summary>Null = połączono; inaczej wynik „zamknięty” albo „nie odpowiada”.</summary>
    static async Task<ProbeResult?> ConnectAsync(TcpClient tcp, string host, int port, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(ConnectTimeout);
        try
        {
            await tcp.ConnectAsync(host, port, timeout.Token).ConfigureAwait(false);
            return null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new ProbeResult(ProbedService.Unreachable, Error: L.T("brak odpowiedzi"));
        }
        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionRefused)
        {
            return new ProbeResult(ProbedService.Closed, Error: ex.Message);
        }
        catch (Exception ex) when (ex is SocketException or IOException)
        {
            return new ProbeResult(ProbedService.Unreachable, Error: ex.Message);
        }
    }

    static async Task<ProbeResult> FromGreetingAsync(Stream stream, string greeting, CancellationToken ct)
    {
        // SSH może przed identyfikacją wysłać kilka innych wierszy (RFC 4253, 4.2).
        for (int i = 0; i < 5 && !greeting.StartsWith("SSH-", StringComparison.Ordinal) && !greeting.StartsWith("220", StringComparison.Ordinal); i++)
        {
            var next = await ReadLineAsync(stream, TimeSpan.FromMilliseconds(500), ct).ConfigureAwait(false);
            if (next == null) break;
            if (next.StartsWith("SSH-", StringComparison.Ordinal)) greeting = next;
        }
        if (greeting.StartsWith("SSH-", StringComparison.Ordinal)) return new ProbeResult(ProbedService.Ssh, Clean(greeting));
        if (greeting.StartsWith("220", StringComparison.Ordinal))
        {
            // Powitanie bywa wielowierszowe („220-…”); FEAT po nim: czy serwer umie przejść na TLS.
            bool tls = false;
            try
            {
                var feat = Encoding.ASCII.GetBytes("FEAT\r\n");
                await stream.WriteAsync(feat, ct).ConfigureAwait(false);
                for (int i = 0; i < 60; i++)
                {
                    var line = await ReadLineAsync(stream, GreetingTimeout, ct).ConfigureAwait(false);
                    if (line == null) break;
                    if (line.Contains("AUTH TLS", StringComparison.OrdinalIgnoreCase) || line.Contains("AUTH SSL", StringComparison.OrdinalIgnoreCase)) tls = true;
                    if (line.StartsWith("211 ", StringComparison.Ordinal) || line.StartsWith("500", StringComparison.Ordinal) || line.StartsWith("502", StringComparison.Ordinal)) break;
                }
                // Nie każdy serwer wpisuje AUTH TLS do FEAT (np. vsftpd 3.0.5), choć je obsługuje: wprost pytanie.
                // „234” = gotów na TLS; potem już tylko rozłączenie (bez QUIT, bo czeka na uzgodnienie TLS).
                if (!tls)
                {
                    await stream.WriteAsync(Encoding.ASCII.GetBytes("AUTH TLS\r\n"), ct).ConfigureAwait(false);
                    var reply = await ReadLineAsync(stream, GreetingTimeout, ct).ConfigureAwait(false);
                    tls = reply?.StartsWith("234", StringComparison.Ordinal) == true;
                }
                if (!tls) await stream.WriteAsync(Encoding.ASCII.GetBytes("QUIT\r\n"), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { }
            return new ProbeResult(tls ? ProbedService.FtpWithTls : ProbedService.Ftp, Clean(greeting));
        }
        return new ProbeResult(ProbedService.Other, Clean(greeting));
    }

    /// <summary>Serwer milczy: może czeka na TLS (niejawne FTPS albo np. HTTPS).</summary>
    static async Task<ProbeResult> DetectTlsAsync(string host, int port, CancellationToken ct)
    {
        using var tcp = new TcpClient();
        if (await ConnectAsync(tcp, host, port, ct).ConfigureAwait(false) is { } failed) return failed;
        // Tylko rozpoznanie: certyfikat sprawdza właściwe połączenie (z pytaniem o zaufanie).
        using var ssl = new SslStream(tcp.GetStream(), false, (_, _, _, _) => true);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(ConnectTimeout);
        try
        {
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = host }, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch
        {
            return new ProbeResult(ProbedService.Unknown);
        }
        var line = await ReadLineAsync(ssl, GreetingTimeout, ct).ConfigureAwait(false);
        return line != null && line.StartsWith("220", StringComparison.Ordinal)
            ? new ProbeResult(ProbedService.FtpsImplicit, Clean(line))
            : new ProbeResult(ProbedService.OtherTls);
    }

    /// <summary>Jeden wiersz (do 512 bajtów) albo null po czasie / zamknięciu.</summary>
    static async Task<string?> ReadLineAsync(Stream stream, TimeSpan wait, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(wait);
        var buf = new List<byte>(128);
        var one = new byte[1];
        try
        {
            while (buf.Count < 512)
            {
                int n = await stream.ReadAsync(one, timeout.Token).ConfigureAwait(false);
                if (n == 0) break;
                if (one[0] == '\n') break;
                if (one[0] != '\r') buf.Add(one[0]);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { }
        return buf.Count == 0 ? null : Encoding.UTF8.GetString(buf.ToArray());
    }

    /// <summary>Powitanie do pokazania: jeden wiersz, bez znaków sterujących, najwyżej 80 znaków.</summary>
    static string Clean(string s)
    {
        var t = new string(s.Where(ch => !char.IsControl(ch)).ToArray()).Trim();
        return t.Length > 80 ? t[..80] + "…" : t;
    }

    /// <summary>Jaki protokół pasuje do usługi na porcie; null, gdy to nie serwer plików albo nie wiadomo.</summary>
    public static ProtocolSuggestion? SuggestFor(ProbeResult r, RemoteConnection? current = null) => r.Service switch
    {
        ProbedService.Ssh => new(RemoteProtocol.Sftp, false),
        // FTP z TLS: zostań przy FTP, jeśli ktoś świadomie go wybrał; domyślnie szyfrowane FTPS.
        ProbedService.FtpWithTls => current?.Protocol == RemoteProtocol.Ftp ? new(RemoteProtocol.Ftp, false) : new(RemoteProtocol.Ftps, false),
        ProbedService.Ftp => new(RemoteProtocol.Ftp, false),
        ProbedService.FtpsImplicit => new(RemoteProtocol.Ftps, true),
        // TLS bez FTP: najpewniej HTTPS, czyli (dla serwera plików) WebDAV.
        ProbedService.OtherTls => new(RemoteProtocol.WebDav, false),
        _ => null,
    };

    /// <summary>Czy ustawienie połączenia pasuje do usługi (nieznana usługa = nie wiadomo, więc nie przeszkadzamy).</summary>
    static bool Matches(RemoteConnection c, ProbeResult r) => r.Service switch
    {
        ProbedService.Ssh => c.Protocol == RemoteProtocol.Sftp,
        ProbedService.Ftp => c.Protocol == RemoteProtocol.Ftp,
        ProbedService.FtpWithTls => c.Protocol == RemoteProtocol.Ftp || c.Protocol == RemoteProtocol.Ftps && !c.FtpsImplicit,
        ProbedService.FtpsImplicit => c.Protocol == RemoteProtocol.Ftps && c.FtpsImplicit,
        // WebDAV po HTTPS: TLS bez FTP; po HTTP serwer milczy (nieznane, czyli pasuje - niżej).
        ProbedService.OtherTls => c.Protocol == RemoteProtocol.WebDav,
        ProbedService.Other => false,
        _ => true,
    };

    /// <summary>
    /// Przed pierwszym połączeniem (zanim program zapyta o hasło): szybkie sprawdzenie powitania serwera.
    /// Rzuca <see cref="RemoteProtocolMismatchException"/>, gdy na porcie jest pewnie inny protokół.
    /// Niejawne FTPS pomija (serwer milczy do czasu TLS), błędy sieci zostawia właściwemu połączeniu.
    /// </summary>
    public static async Task EnsureProtocolAsync(RemoteConnection c, CancellationToken ct)
    {
        if (c.Protocol == RemoteProtocol.Ftps && c.FtpsImplicit) return;
        // HTTP(S) też milczy do pierwszego zapytania: czekanie na powitanie tylko opóźniłoby połączenie.
        if (RemoteConnection.IsWebDav(c.Protocol)) return;
        var key = Key(c);
        if (Checked.ContainsKey(key)) return;
        var r = await DetectAsync(c.Host, c.Port, tryTls: false, ct).ConfigureAwait(false);
        // Port zamknięty: wyjaśnienie od razu, bez pytania o hasło. Brak odpowiedzi rozstrzyga właściwe
        // połączenie (ma dłuższy limit czasu, a wolna sieć nie musi znaczyć, że serwera nie ma).
        if (r.Service == ProbedService.Closed) throw NetworkError(c, r, null)!;
        // Tylko pewne rozpoznania (SSH, FTP); nieznane powitanie rozstrzygnie właściwe połączenie.
        if (r.Service is not (ProbedService.Ssh or ProbedService.Ftp or ProbedService.FtpWithTls)) return;
        if (!Matches(c, r)) throw new RemoteProtocolMismatchException(c, r, SuggestFor(r, c));
        if (r.Service == ProbedService.FtpWithTls && c.Protocol == RemoteProtocol.Ftp) TlsOffered[TlsKey(c)] = true;
        Checked[key] = true;
    }

    /// <summary>Serwery (adres|port), które przy połączeniu zwykłym FTP zgłosiły AUTH TLS.</summary>
    static readonly ConcurrentDictionary<string, bool> TlsOffered = new(StringComparer.OrdinalIgnoreCase);

    static string TlsKey(RemoteConnection c) => $"{c.Host}|{c.Port}";

    /// <summary>
    /// Połączenie idzie zwykłym FTP (hasło jawnym tekstem), a serwer przy sprawdzeniu zgłosił, że umie FTPS
    /// (AUTH TLS) - okno może zaproponować przełączenie (<see cref="Apply"/> z <see cref="FtpsSuggestion"/>).
    /// </summary>
    public static bool OffersTls(RemoteConnection c) => c.Protocol == RemoteProtocol.Ftp && TlsOffered.ContainsKey(TlsKey(c));

    /// <summary>Jawne FTPS na tym samym porcie (AUTH TLS).</summary>
    public static ProtocolSuggestion FtpsSuggestion { get; } = new(RemoteProtocol.Ftps, false);

    /// <summary>
    /// Po nieudanym połączeniu (błąd sieci albo protokołu, nie hasła): pełne sprawdzenie portu. Zwraca wyjątek
    /// z lepszym wyjaśnieniem albo null, gdy port pasuje do ustawienia (wtedy zostaje oryginalny błąd).
    /// </summary>
    public static async Task<Exception?> ExplainAsync(RemoteConnection c, Exception original, CancellationToken ct)
    {
        ProbeResult r;
        try { r = await DetectAsync(c.Host, c.Port, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { return null; }
        catch { return null; }
        return NetworkError(c, r, original)
            ?? (!Matches(c, r) ? new RemoteProtocolMismatchException(c, r, SuggestFor(r, c), original) : null);
    }

    /// <summary>„Wykryj” nie znalazł serwera plików: co jest na porcie i co z tym zrobić.</summary>
    public static string NoFileServer(ProbeResult r, string host, int port) => r.Service switch
    {
        ProbedService.Closed => L.T($"Port {port} na serwerze {host} jest zamknięty - nic na nim nie nasłuchuje.") + " " + L.T("Sprawdź adres, port, zaporę i czy serwer jest włączony."),
        ProbedService.Unreachable => L.T($"Serwer {host} nie odpowiada na porcie {port}.") + " " + L.T("Sprawdź adres, port, zaporę i czy serwer jest włączony."),
        _ => L.T($"Na porcie {port} jest {r.Describe()}. To nie wygląda na serwer plików - sprawdź port."),
    };

    /// <summary>Port zamknięty albo serwer nie odpowiada: zrozumiały komunikat zamiast błędu gniazda.</summary>
    static Exception? NetworkError(RemoteConnection c, ProbeResult r, Exception? original) => r.Service switch
    {
        ProbedService.Closed => new InvalidOperationException(
            L.T($"Port {c.Port} na serwerze {c.Host} jest zamknięty - nic na nim nie nasłuchuje.") + "\n\n" +
            L.T("Sprawdź numer portu w ustawieniach hosta i czy usługa na serwerze działa."), original),
        ProbedService.Unreachable => new InvalidOperationException(
            L.T($"Serwer {c.Host} nie odpowiada na porcie {c.Port}.") + "\n\n" +
            L.T("Sprawdź adres, port, zaporę i czy serwer jest włączony."), original),
        _ => null,
    };

    /// <summary>
    /// Ustawia w połączeniu podpowiedziany protokół (rozłącza stare sesje, czyści zaufany klucz / certyfikat,
    /// poprawia sposób logowania) i zapisuje przez <see cref="Remote.ConnectionChanged"/>. Zwraca nowy adres
    /// tego samego folderu (schemat adresu zależy od protokołu).
    /// </summary>
    public static string Apply(RemoteConnection c, ProtocolSuggestion s, string? currentUri = null)
    {
        var serverPath = currentUri != null && RemotePath.IsRemote(currentUri) ? RemotePath.ServerPath(currentUri) : null;
        Remote.Disconnect(c);
        c.Protocol = s.Protocol;
        c.FtpsImplicit = s.Protocol == RemoteProtocol.Ftps && s.FtpsImplicit;
        if (!RemoteConnection.AuthAllowed(c.Protocol, c.Auth)) c.Auth = RemoteConnection.DefaultAuth(c.Protocol);
        c.HostKeyAlgorithm = null;
        c.HostKeySha256 = null;
        c.CertificateSha256 = null;
        c.KeyExchange = null;
        Remote.ConnectionChanged?.Invoke(c);
        return RemotePath.Format(c, serverPath ?? (string.IsNullOrWhiteSpace(c.StartPath) ? "/" : c.StartPath));
    }
}
