using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Explorer3000.Models;
using FluentFTP;
using FluentFTP.Exceptions;

namespace Explorer3000.Services;

/// <summary>
/// FTP i FTPS (FluentFTP). <see cref="AsyncFtpClient"/> nie znosi równoległych operacji, więc każde połączenie ma małą
/// pulę sesji (do <see cref="MaxSessions"/>): operacja wypożycza wolną sesję na swój czas. Dzięki drugiej sesji
/// przeglądanie folderów działa w trakcie długiego kopiowania. Hasło, które zadziałało, pula trzyma w pamięci do
/// rozłączenia - kolejna sesja nie pyta drugi raz.
/// <para>
/// FTPS: certyfikat zaufany przez system przechodzi bez pytań. Inny (samopodpisany, na inną nazwę) - pytanie z odciskiem
/// i zapamiętanie odcisku w połączeniu; zmieniony zapamiętany certyfikat blokuje połączenie. Pytanie nigdy nie pada
/// wewnątrz wywołania zwrotnego TLS (serwer może przerwać czekające uzgadnianie): certyfikat odrzucamy, pytamy bez
/// pośpiechu i łączymy od nowa. Nowy serwer jest najpierw sprawdzany sondą (sam TLS, bez logowania), żeby hasło
/// nie poszło do serwera z niesprawdzonym certyfikatem i żeby pytanie o certyfikat było przed pytaniem o hasło.
/// </para>
/// <para>
/// TLS: domyślnie .NET SslStream. Serwer, który wymaga wznowienia sesji TLS na połączeniu danych (FileZilla Server:
/// „425 … TLS session of data connection not resumed”, vsftpd: „522 … session reuse required”), odrzuca jego połączenia
/// danych - wtedy przełączamy serwer (adres i port, do końca działania programu) na GnuTLS (FluentFTP.GnuTLS)
/// i powtarzamy operację. Przy GnuTLS bez ALPN: FileZilla Server zrywa uzgadnianie, gdy klient GnuTLS poda „ftp”.
/// </para>
/// </summary>
internal sealed class FtpProvider : IRemoteProvider
{
    public static readonly FtpProvider Instance = new();

    /// <summary>Sesji na połączenie: jedna do kopiowania, druga do przeglądania. Wiele serwerów (np. TrueNAS) ogranicza połączenia z jednego adresu.</summary>
    const int MaxSessions = 2;

    /// <summary>
    /// Sesja nieużywana dłużej niż tyle: przed użyciem NOOP, bo serwer mógł ją zamknąć. Krótko, żeby pierwsze F5 po
    /// restarcie serwera nie trafiało w martwą sesję (biblioteka czeka wtedy na odpowiedź całą minutę), a kopiowanie wielu plików jeden po drugim nie płaciło za NOOP.
    /// </summary>
    internal static readonly TimeSpan IdleCheck = TimeSpan.FromSeconds(2);

    /// <summary>Ile czekać na odpowiedź serwera (ms). Zerwanego połączenia w trakcie polecenia biblioteka też nie zauważa wcześniej.</summary>
    internal static int ReplyTimeout = 60000;

    sealed class Session(AsyncFtpClient client, bool gnuTls)
    {
        public readonly AsyncFtpClient Client = client;
        public readonly bool GnuTls = gnuTls; // sesja przez GnuTLS (inaczej SslStream)
        public DateTime LastUsed = DateTime.UtcNow;
    }

    sealed class Pool
    {
        public readonly SemaphoreSlim Slots = new(MaxSessions, MaxSessions);
        public readonly SemaphoreSlim ConnectGate = new(1, 1);
        public readonly ConcurrentQueue<Session> Idle = new();
        public int Open; // sesje istniejące (wolne i wypożyczone)
        public string? Secret; // hasło, które zadziałało (tylko w pamięci)
        public bool ChainTrusted; // certyfikat zaufany przez system - bez sondy przy kolejnych sesjach
        public bool Closed;
        public string Server = ""; // host:port (pula jest po identyfikatorze połączenia)
        public volatile bool GnuTls; // nowe sesje przez GnuTLS; stare przez SslStream są zamykane
    }

    readonly ConcurrentDictionary<string, Pool> _pools = new();

    /// <summary>Serwery (host:port), które wymagają wznowienia sesji TLS - łączone przez GnuTLS do końca działania programu.</summary>
    static readonly ConcurrentDictionary<string, bool> NeedsGnuTls = new(StringComparer.OrdinalIgnoreCase);

    static string ServerKey(RemoteConnection c) => $"{c.Host}:{c.Port}";

    /// <summary>
    /// Serwer odrzucił połączenie danych, bo nie wznowiło sesji TLS połączenia sterującego (wymóg FileZilla Server, vsftpd
    /// z require_ssl_reuse i innych). Szukamy w całym łańcuchu wyjątków - transfery FluentFTP opakowują błąd serwera.
    /// </summary>
    internal static bool IsSessionReuseRequired(Exception? ex)
    {
        for (; ex != null; ex = ex.InnerException)
        {
            if (ex is not FtpCommandException fe) continue;
            if (fe.CompletionCode is not ("425" or "522" or "450" or "534")) continue;
            var m = fe.Message;
            if (m.Contains("resum", StringComparison.OrdinalIgnoreCase) || m.Contains("reuse", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>Serwer odmówił (plik albo folder już jest) - sesja jest w porządku i wraca do puli.</summary>
    sealed class RefusedException(string message) : IOException(message);

    /// <summary>Wypożyczona sesja; Dispose oddaje ją do puli (albo zamyka, gdy operacja się nie udała).</summary>
    sealed class Lease(FtpProvider owner, Pool pool, Session session) : IAsyncDisposable
    {
        public AsyncFtpClient Client => session.Client;
        public bool GnuTls => session.GnuTls;
        public bool Broken;

        public async ValueTask DisposeAsync()
        {
            session.LastUsed = DateTime.UtcNow;
            if (pool.Closed || Broken || !session.Client.IsConnected || session.GnuTls != pool.GnuTls)
            {
                Interlocked.Decrement(ref pool.Open);
                await owner.Close(session, dead: Broken).ConfigureAwait(false);
            }
            else
            {
                pool.Idle.Enqueue(session);
            }
            pool.Slots.Release();
        }
    }

    async Task<Lease> AcquireAsync(RemoteConnection c, CancellationToken ct)
    {
        var pool = _pools.GetOrAdd(c.Id, _ => new Pool { Server = ServerKey(c), GnuTls = NeedsGnuTls.ContainsKey(ServerKey(c)) });
        await pool.Slots.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            while (pool.Idle.TryDequeue(out var s))
            {
                if (s.GnuTls == pool.GnuTls && s.Client.IsConnected && (DateTime.UtcNow - s.LastUsed < IdleCheck || await StillConnected(s.Client, ct).ConfigureAwait(false)))
                    return new Lease(this, pool, s);
                // Serwer zamknął bezczynną sesję: łączymy od nowa (niżej).
                Interlocked.Decrement(ref pool.Open);
                await Close(s, dead: true).ConfigureAwait(false);
            }
            await pool.ConnectGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                bool gnu = pool.GnuTls;
                var client = await Task.Run(() => Connect(c, pool, gnu, ct), ct).ConfigureAwait(false);
                Interlocked.Increment(ref pool.Open);
                return new Lease(this, pool, new Session(client, gnu));
            }
            finally
            {
                pool.ConnectGate.Release();
            }
        }
        catch
        {
            pool.Slots.Release();
            throw;
        }
    }

    static async Task<bool> StillConnected(AsyncFtpClient client, CancellationToken ct)
    {
        // Własny limit: przy połączeniu zamkniętym przez serwer biblioteka nie trzyma się swojego i czeka całą minutę.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(3000);
        try { return await client.IsStillConnected(3000, limit.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return false; }
    }

    /// <param name="dead">Sesja zerwana: bez pożegnania z serwerem, bo biblioteka czekałaby na odpowiedź całą minutę.</param>
    async Task Close(Session s, bool dead = false)
    {
        if (dead) s.Client.Config.DisconnectWithQuit = false;
        try { await s.Client.Disconnect().ConfigureAwait(false); } catch { }
        try { await s.Client.DisposeAsync().ConfigureAwait(false); } catch { }
    }

    /// <summary>
    /// Operacja na wypożyczonej sesji. Zerwane połączenie (nie błąd serwera typu „brak pliku”) zamyka sesję.
    /// Serwer wymaga wznowienia sesji TLS na połączeniu danych: przełączenie na GnuTLS i jedno powtórzenie
    /// (połączenie danych nie powstało, więc nic nie zostało przesłane).
    /// </summary>
    /// <param name="again">Operacja tylko czyta: po zerwanym połączeniu jeszcze raz na nowej sesji.</param>
    async Task<T> Run<T>(RemoteConnection c, Func<AsyncFtpClient, Task<T>> op, CancellationToken ct, bool again = false)
    {
        bool retried = false;
        for (int attempt = 0; ; attempt++)
        {
            var lease = await AcquireAsync(c, ct).ConfigureAwait(false);
            await using (lease.ConfigureAwait(false))
            {
                try
                {
                    return await op(lease.Client).ConfigureAwait(false);
                }
                catch (Exception ex) when (attempt == 0 && c.Protocol == RemoteProtocol.Ftps && !lease.GnuTls && IsSessionReuseRequired(ex))
                {
                    lease.Broken = true;
                    SwitchToGnuTls(c);
                }
                catch (Exception ex) when (IsConnectionLost(ex) && !ct.IsCancellationRequested)
                {
                    lease.Broken = true;
                    // Biblioteka mówi o gniazdach po angielsku. Powtarzamy raz: serwer mógł się tylko zrestartować.
                    // Brak odpowiedzi przy żywym połączeniu to przeciążony serwer: druga próba tylko podwoiłaby czekanie.
                    if (!again || retried || ex is TimeoutException && lease.Client.IsConnected)
                    {
                        var lost = new IOException(L.T($"Połączenie z serwerem {c.Host} zostało zerwane."), ex);
                        throw Remote.IsUntouched(ex) ? Remote.Untouched(lost) : lost;
                    }
                    retried = true;
                }
                catch (Exception ex) when (ex is not (FtpCommandException or RefusedException or FileNotFoundException))
                {
                    lease.Broken = true; // przerwany transfer albo zerwana sesja: nie oddawaj jej do puli
                    throw;
                }
            }
        }
    }

    /// <summary>Zerwane połączenie, a nie odpowiedź serwera na polecenie. 421 to pożegnanie serwera, który kończy pracę.</summary>
    internal static bool IsConnectionLost(Exception? ex)
    {
        for (; ex != null; ex = ex.InnerException)
        {
            if (ex is FtpCommandException fe) return fe.CompletionCode == "421";
            if (ex is System.Net.Sockets.SocketException or FtpMissingSocketException or ObjectDisposedException or TimeoutException) return true;
        }
        return false;
    }

    /// <summary>Serwer (wszystkie połączenia na ten adres i port) od teraz przez GnuTLS; wolne sesje SslStream są zamykane.</summary>
    void SwitchToGnuTls(RemoteConnection c)
    {
        var key = ServerKey(c);
        NeedsGnuTls[key] = true;
        foreach (var pool in _pools.Values)
            if (string.Equals(pool.Server, key, StringComparison.OrdinalIgnoreCase)) pool.GnuTls = true;
    }

    Task Run(RemoteConnection c, Func<AsyncFtpClient, Task> op, CancellationToken ct) =>
        Run(c, async cl => { await op(cl).ConfigureAwait(false); return true; }, ct);

    public async Task ConnectAsync(RemoteConnection c, CancellationToken ct)
    {
        await using var lease = await AcquireAsync(c, ct).ConfigureAwait(false);
    }

    public void Disconnect(RemoteConnection c)
    {
        if (!_pools.TryRemove(c.Id, out var pool)) return;
        pool.Closed = true;
        pool.Secret = null;
        while (pool.Idle.TryDequeue(out var s))
        {
            Interlocked.Decrement(ref pool.Open);
            _ = Close(s);
        }
    }

    public bool IsConnected(RemoteConnection c) => _pools.TryGetValue(c.Id, out var p) && Volatile.Read(ref p.Open) > 0;

    // =====================================================================
    // Łączenie
    // =====================================================================

    /// <summary>Wynik sprawdzenia certyfikatu w wywołaniu zwrotnym TLS (bez pytań - te dopiero po przerwaniu).</summary>
    sealed class CertCheck
    {
        public CertificateQuestion? Unknown;
        public string? Changed;
        public bool Trusted;
    }

    AsyncFtpClient Create(RemoteConnection c, string user, string password, CertCheck check, bool probe, bool gnuTls = false)
    {
        var config = new FtpConfig
        {
            EncryptionMode = c.Protocol != RemoteProtocol.Ftps ? FtpEncryptionMode.None
                : c.FtpsImplicit ? FtpEncryptionMode.Implicit : FtpEncryptionMode.Explicit,
            DataConnectionType = FtpDataConnectionType.AutoPassive,
            DataConnectionEncryption = true,
            ValidateAnyCertificate = false,
            ConnectTimeout = 20000,
            ReadTimeout = ReplyTimeout,
            DataConnectionConnectTimeout = 20000,
            DataConnectionReadTimeout = 60000,
            // Daty: MLSD podaje UTC; ServerTimeZone = UTC (domyślnie), więc bez przeliczania. MFMT też w UTC.
            TimeConversion = FtpDate.UTC,
            RetryAttempts = 1,
            // Sesje łączy pula (z pytaniami o hasło i certyfikat); FluentFTP po cichu łączy tylko po zerwaniu.
            SelfConnectMode = FtpSelfConnectMode.OnConnectionLost,
        };
        if (gnuTls && c.Protocol == RemoteProtocol.Ftps)
        {
            config.CustomStream = typeof(FluentFTP.GnuTLS.GnuTlsStream);
            config.CustomStreamConfig = new FluentFTP.GnuTLS.GnuConfig
            {
                // Bez ALPN: FileZilla Server 1.13 zrywa uzgadnianie, gdy klient GnuTLS poda „ftp” (sprawdzone 2026-12-17).
                SetALPNControlConnection = "",
                SetALPNDataConnection = "",
            };
        }
        var client = new AsyncFtpClient(c.Host, new NetworkCredential(user, password), c.Port, config)
        {
            Encoding = Encoding.UTF8, // nazwy plików w UTF-8 (FluentFTP i tak wyśle OPTS UTF8 ON, jeśli serwer to zgłasza)
        };
        client.ValidateCertificate += (_, e) =>
        {
            using var cert = new X509Certificate2(e.Certificate);
            var fp = Fingerprint(cert);
            // GnuTLS ocenia certyfikat po swojemu (np. samopodpisany zgłasza tylko jako niezgodność nazwy):
            // zaufanie i opis problemu liczymy wtedy sami, tak jak dla SslStream.
            var errors = e.PolicyErrors;
            var chain = e.Chain;
            using var own = gnuTls ? new X509Chain() : null;
            if (own != null)
            {
                errors = SystemPolicy(cert, c.Host, own);
                chain = own;
            }
            if (c.CertificateSha256 != null)
            {
                bool same = string.Equals(c.CertificateSha256, fp, StringComparison.OrdinalIgnoreCase);
                if (!same) check.Changed = fp;
                e.Accept = same && !probe;
                return;
            }
            if (errors == SslPolicyErrors.None)
            {
                check.Trusted = true;
                e.Accept = !probe;
                return;
            }
            check.Unknown = new CertificateQuestion(c, fp, cert.Subject, cert.Issuer, cert.NotBefore, cert.NotAfter, Problem(errors, chain));
            e.Accept = false;
        };
        return client;
    }

    /// <summary>Ocena certyfikatu przez system (łańcuch do zaufanego wystawcy i nazwa serwera) - dla GnuTLS.</summary>
    internal static SslPolicyErrors SystemPolicy(X509Certificate2 cert, string host, X509Chain chain)
    {
        var errors = SslPolicyErrors.None;
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck; // jak SslStream bez sprawdzania odwołań
        chain.ChainPolicy.ApplicationPolicy.Add(new System.Security.Cryptography.Oid("1.3.6.1.5.5.7.3.1")); // uwierzytelnianie serwera
        if (!chain.Build(cert)) errors |= SslPolicyErrors.RemoteCertificateChainErrors;
        if (!cert.MatchesHostname(host.Trim('[', ']'))) errors |= SslPolicyErrors.RemoteCertificateNameMismatch;
        return errors;
    }

    /// <summary>Odcisk SHA256 jak z openssl: wielkie litery szesnastkowe rozdzielone dwukropkami.</summary>
    internal static string Fingerprint(X509Certificate2 cert) =>
        string.Join(':', cert.GetCertHash(System.Security.Cryptography.HashAlgorithmName.SHA256).Select(b => b.ToString("X2")));

    internal static string Problem(SslPolicyErrors errors, X509Chain? chain)
    {
        var parts = new List<string>();
        if (errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch)) parts.Add(L.T("certyfikat wystawiono na inną nazwę serwera"));
        if (errors.HasFlag(SslPolicyErrors.RemoteCertificateChainErrors))
        {
            var status = chain?.ChainStatus ?? [];
            if (status.Any(s => s.Status.HasFlag(X509ChainStatusFlags.NotTimeValid))) parts.Add(L.T("certyfikat wygasł albo jeszcze nie obowiązuje"));
            if (status.Any(s => s.Status.HasFlag(X509ChainStatusFlags.UntrustedRoot) || s.Status.HasFlag(X509ChainStatusFlags.PartialChain)))
                parts.Add(L.T("system nie ufa wystawcy (np. certyfikat samopodpisany)"));
            if (parts.Count == 0 || errors == SslPolicyErrors.RemoteCertificateChainErrors && parts.All(p => p.StartsWith("certyfikat wystawiono")))
                parts.Add(L.T("system nie ufa certyfikatowi"));
        }
        if (errors.HasFlag(SslPolicyErrors.RemoteCertificateNotAvailable)) parts.Add(L.T("serwer nie przedstawił certyfikatu"));
        return string.Join("; ", parts.Distinct());
    }

    /// <summary>Tylko TLS, bez logowania (połączenie przerywane w uzgadnianiu): jaki certyfikat ma serwer. Null, gdy się nie udało.</summary>
    async Task<CertCheck?> ProbeCertificate(RemoteConnection c, CancellationToken ct)
    {
        var check = new CertCheck();
        await using var client = Create(c, "anonymous", "", check, probe: true);
        try { await client.Connect(ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { }
        return check.Unknown != null || check.Changed != null || check.Trusted ? check : null;
    }

    bool AskCertificate(RemoteConnection c, CertificateQuestion q)
    {
        if (Remote.ConfirmCertificate?.Invoke(q) != true) throw new RemoteCancelledException();
        c.CertificateSha256 = q.Sha256;
        Remote.ConnectionChanged?.Invoke(c);
        return true;
    }

    /// <summary>Nowa zalogowana sesja (na wątku tła: pytania czekają na wątek UI).</summary>
    async Task<AsyncFtpClient> Connect(RemoteConnection c, Pool pool, bool gnuTls, CancellationToken ct)
    {
        // Na porcie inny protokół (np. SFTP)? Powiedz od razu, zanim program zapyta o certyfikat i hasło.
        await RemoteProbe.EnsureProtocolAsync(c, ct).ConfigureAwait(false);
        if (c.Protocol == RemoteProtocol.Ftps && c.CertificateSha256 == null && !pool.ChainTrusted)
        {
            var probed = await ProbeCertificate(c, ct).ConfigureAwait(false);
            if (probed?.Trusted == true) pool.ChainTrusted = true;
            else if (probed?.Unknown is { } q) AskCertificate(c, q);
            // Sonda się nie udała (np. serwer bez TLS): błąd pokaże właściwe połączenie niżej.
        }

        bool anonymous = c.Auth == RemoteAuth.Anonymous;
        var secrets = Remote.Secrets;
        string? error = null;
        bool fromStore = true;
        SecretAnswer? carried = null;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            string user = anonymous ? "anonymous" : c.User;
            string? secret;
            bool remember = false;
            if (anonymous)
            {
                secret = "anonymous@"; // zwyczajowo adres e-mail; nic nie pytamy i nic nie zapisujemy
            }
            else
            {
                // Hasło: z pamięci puli (inna sesja już się nim zalogowała), z magazynu, a po odrzuceniu - pytanie.
                secret = carried?.Secret ?? pool.Secret ?? (fromStore ? secrets?.Get(c.CredentialTarget) : null);
                remember = carried?.Remember ?? false;
                carried = null;
                if (secret == null)
                {
                    var answer = Remote.AskSecret?.Invoke(new SecretQuestion(c, false, error));
                    if (answer == null) throw new RemoteCancelledException();
                    secret = answer.Secret;
                    remember = answer.Remember;
                }
            }

            var check = new CertCheck();
            var client = Create(c, user, secret, check, probe: false, gnuTls);
            try
            {
                await client.Connect(ct).ConfigureAwait(false);
                if (remember)
                {
                    try { secrets?.Set(c.CredentialTarget, c.User, secret); } catch { }
                }
                if (check.Trusted) pool.ChainTrusted = true;
                if (!anonymous) pool.Secret = secret;
                return client;
            }
            catch (FtpAuthenticationException ex) when (ex.CompletionCode == "421")
            {
                // Serwer odciął ten komputer (np. blokada po złych hasłach w Explorer3000) - kolejne hasło nic nie da.
                await client.DisposeAsync().ConfigureAwait(false);
                throw new InvalidOperationException(L.T($"Serwer {c.Host} odrzucił połączenie: {ex.Message}\n\nJeśli to blokada po zbyt wielu nieudanych logowaniach, spróbuj ponownie za kilkanaście minut."), ex);
            }
            catch (FtpAuthenticationException ex)
            {
                await client.DisposeAsync().ConfigureAwait(false);
                if (anonymous) throw new InvalidOperationException(L.T($"Serwer nie pozwala logować się anonimowo: {ex.Message}"), ex);
                // Zapamiętane hasło przestało pasować: usuwamy je i pytamy.
                if (pool.Secret == secret) pool.Secret = null;
                else if (fromStore && secrets?.Get(c.CredentialTarget) != null) secrets.Delete(c.CredentialTarget);
                fromStore = false;
                // Port w komunikacie: pomyłka portu (inny serwer, który nie zna tego konta) widać od razu.
                error = L.T($"Serwer odrzucił hasło ({c.Host}:{c.Port}). Spróbuj jeszcze raz.");
            }
            catch (Exception) when (check.Changed != null)
            {
                await client.DisposeAsync().ConfigureAwait(false);
                throw new CertificateChangedException(c, c.CertificateSha256!, check.Changed);
            }
            catch (Exception) when (check.Unknown is { } q)
            {
                // Np. sonda pominięta (certyfikat był zaufany), a serwer pokazał teraz inny: zapytaj bez pośpiechu i połącz od nowa.
                await client.DisposeAsync().ConfigureAwait(false);
                pool.ChainTrusted = false;
                AskCertificate(c, q);
                if (!anonymous) carried = new SecretAnswer(secret, remember);
            }
            catch (Exception ex) when (c.Protocol == RemoteProtocol.Ftps && ex is FtpSecurityNotAvailableException)
            {
                await client.DisposeAsync().ConfigureAwait(false);
                throw new InvalidOperationException(L.T("Serwer nie obsługuje FTPS (szyfrowania TLS). ") +
                    (c.FtpsImplicit ? L.T("Spróbuj jawnego FTPS na porcie 21.") : L.T("Sprawdź ustawienia serwera albo port.")), ex);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                await client.DisposeAsync().ConfigureAwait(false);
                // Błąd sieci albo protokołu: sprawdź, co naprawdę jest na porcie (zamknięty, inna usługa…).
                if (await RemoteProbe.ExplainAsync(c, ex, ct).ConfigureAwait(false) is { } better) throw better;
                throw;
            }
            catch
            {
                await client.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }
        throw new InvalidOperationException(error ?? L.T("Nie udało się zalogować."));
    }

    // =====================================================================
    // Operacje na plikach
    // =====================================================================

    public Task<string> HomePathAsync(RemoteConnection c, CancellationToken ct) =>
        Run(c, async cl =>
        {
            var wd = await cl.GetWorkingDirectory(ct).ConfigureAwait(false);
            return string.IsNullOrEmpty(wd) ? "/" : RemotePath.Normalize(wd);
        }, ct, again: true);

    static DateTime Local(DateTime utc) =>
        utc == DateTime.MinValue ? DateTime.MinValue : DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime();

    /// <summary>Chmod FluentFTP to cyfry ósemkowe zapisane dziesiętnie (np. 755).</summary>
    static int ModeOf(FtpListItem f) =>
        f.Chmod <= 0 ? 0 : ((f.Chmod / 100 % 10) << 6) | ((f.Chmod / 10 % 10) << 3) | (f.Chmod % 10);

    static string Join(string dir, string name) => RemotePath.Clean(dir.TrimEnd('/') + "/" + name);

    /// <summary>Serwery (połączenia), które nie znają „LIST -a” - odpowiadają błędem, który FluentFTP zamienia w pustą listę.</summary>
    static readonly ConcurrentDictionary<string, bool> NoListAll = new();

    /// <summary>
    /// MLSD, gdy serwer go ma (dokładne daty w UTC, wszystkie pliki), inaczej LIST -a (z plikami ukrytymi).
    /// Pusta lista z LIST -a: sprawdzamy jeszcze zwykłe LIST, bo niektóre serwery nie znają opcji -a.
    /// </summary>
    static async Task<FtpListItem[]> Listing(AsyncFtpClient cl, string path, CancellationToken ct)
    {
        // Serwer z MLST (w FEAT) ma też MLSD - FluentFTP go wtedy używa.
        if (cl.HasFeature(FtpCapability.MLST)) return await cl.GetListing(path, FtpListOption.Auto, ct).ConfigureAwait(false);
        var key = $"{cl.Host}:{cl.Port}";
        if (NoListAll.ContainsKey(key)) return await cl.GetListing(path, FtpListOption.Auto, ct).ConfigureAwait(false);
        var items = await cl.GetListing(path, FtpListOption.AllFiles, ct).ConfigureAwait(false);
        if (items.Length > 0) return items;
        var plain = await cl.GetListing(path, FtpListOption.Auto, ct).ConfigureAwait(false);
        if (plain.Length > 0) NoListAll[key] = true;
        return plain;
    }

    async Task<List<RemoteEntry>> List(AsyncFtpClient cl, string path, CancellationToken ct)
    {
        var items = await Listing(cl, path, ct).ConfigureAwait(false);
        var list = new List<RemoteEntry>();
        foreach (var f in items)
        {
            if (f.Name is "." or ".." or "" || f.Name.Contains('/')) continue;
            bool link = f.Type == FtpObjectType.Link;
            bool dir = f.Type == FtpObjectType.Directory;
            if (link)
            {
                // Dowiązanie: rodzaj wg celu (folder czy plik); zerwane - jak plik.
                if (f.LinkObject != null) dir = f.LinkObject.Type == FtpObjectType.Directory;
                else
                {
                    try { dir = await cl.DirectoryExists(Join(path, f.Name), ct).ConfigureAwait(false); } catch (FtpCommandException) { }
                }
            }
            list.Add(new RemoteEntry(f.Name, Join(path, f.Name), dir, link, dir ? 0 : Math.Max(0, f.Size), Local(f.Modified), ModeOf(f)));
        }
        return list;
    }

    public Task<List<RemoteEntry>> ListAsync(RemoteConnection c, string path, CancellationToken ct) =>
        Run(c, cl => List(cl, path, ct), ct, again: true);

    async Task<RemoteEntry?> Stat(AsyncFtpClient cl, string path, CancellationToken ct)
    {
        path = RemotePath.Clean(path);
        if (path == "/") return new RemoteEntry("/", "/", true, false, 0, DateTime.MinValue, 0);
        int i = path.LastIndexOf('/');
        var parent = i <= 0 ? "/" : path[..i];
        var name = path[(i + 1)..];
        if (cl.HasFeature(FtpCapability.MLST))
        {
            var f = await cl.GetObjectInfo(path, false, ct).ConfigureAwait(false);
            if (f == null) return null;
            if (f.Type != FtpObjectType.Link)
            {
                bool dir = f.Type == FtpObjectType.Directory;
                return new RemoteEntry(name, path, dir, false, dir ? 0 : Math.Max(0, f.Size), Local(f.Modified), ModeOf(f));
            }
        }
        // Bez MLST (albo dowiązanie): wpis z listy folderu nadrzędnego.
        try
        {
            return (await List(cl, parent, ct).ConfigureAwait(false)).FirstOrDefault(e => e.Name == name);
        }
        catch (FtpCommandException)
        {
            return null; // nie ma folderu nadrzędnego
        }
    }

    public Task<RemoteEntry?> StatAsync(RemoteConnection c, string path, CancellationToken ct) =>
        Run(c, cl => Stat(cl, path, ct), ct, again: true);

    public Task<bool> ExistsAsync(RemoteConnection c, string path, CancellationToken ct) =>
        Run(c, async cl => await Stat(cl, path, ct).ConfigureAwait(false) != null, ct, again: true);

    public Task CreateDirectoryAsync(RemoteConnection c, string path, CancellationToken ct) =>
        Run(c, async cl =>
        {
            if (!await cl.CreateDirectory(path, false, ct).ConfigureAwait(false))
                throw new RefusedException(L.T($"Folder już istnieje: {path}"));
        }, ct);

    public Task RenameAsync(RemoteConnection c, string from, string to, CancellationToken ct) =>
        Run(c, async cl =>
        {
            // Wiele serwerów (vsftpd) przy RNTO po cichu zastępuje istniejący plik - jak SFTP i WebDAV odmawiamy.
            // Sama zmiana wielkości liter zostaje możliwa (serwery, które ich nie rozróżniają).
            if (!string.Equals(from, to, StringComparison.OrdinalIgnoreCase) && await Stat(cl, to, ct).ConfigureAwait(false) != null)
                throw new RefusedException(L.T($"Już istnieje na serwerze: {to}"));
            await cl.Rename(from, to, ct).ConfigureAwait(false);
        }, ct);

    public Task DeleteAsync(RemoteConnection c, string path, CancellationToken ct) =>
        Run(c, async cl =>
        {
            var e = await Stat(cl, path, ct).ConfigureAwait(false) ?? throw new FileNotFoundException(L.T($"Nie ma na serwerze: {path}"));
            await DeleteTree(cl, RemotePath.Clean(path), e.IsDirectory && !e.IsLink, ct).ConfigureAwait(false);
        }, ct);

    static async Task DeleteTree(AsyncFtpClient cl, string path, bool isDir, CancellationToken ct)
    {
        if (!isDir)
        {
            await cl.DeleteFile(path, ct).ConfigureAwait(false);
            return;
        }
        var items = await Listing(cl, path, ct).ConfigureAwait(false);
        foreach (var f in items)
        {
            ct.ThrowIfCancellationRequested();
            // Nazwa z „/” z listy wskazywałaby poza folder (np. „../..”).
            if (f.Name is "." or ".." or "" || f.Name.Contains('/')) continue;
            await DeleteTree(cl, Join(path, f.Name), f.Type == FtpObjectType.Directory, ct).ConfigureAwait(false);
        }
        // Folder jest już pusty: samo RMD (DeleteDirectory z FluentFTP listowałby go jeszcze raz).
        var reply = await cl.Execute("RMD " + path, ct).ConfigureAwait(false);
        if (!reply.Success) throw new FtpCommandException(reply);
    }

    public Task DownloadAsync(RemoteConnection c, string path, Stream output, IProgress<ulong>? progress, CancellationToken ct)
    {
        long start = output.CanSeek ? output.Position : 0;
        return Run(c, async cl =>
        {
            Rewind(output, start); // powtórzenie po przełączeniu na GnuTLS
            var p = progress == null ? null : new Progress<FtpProgress>(x => progress.Report((ulong)Math.Max(0, x.TransferredBytes)));
            // Urwane połączenie danych bywa potwierdzane jak udane - porównujemy z rozmiarem z serwera (SIZE; -1 = nie zna).
            long expected = await cl.GetFileSize(path, -1, ct).ConfigureAwait(false);
            if (!await cl.DownloadStream(output, path, 0, p, ct).ConfigureAwait(false))
                throw new IOException(L.T($"Nie udało się pobrać {path}"));
            if (output.CanSeek && output.Position - start < expected)
                throw new IOException(L.T($"Pobieranie {path} przerwane: {output.Position - start} z {expected} B."));
        }, ct);
    }

    static void Rewind(Stream s, long position)
    {
        if (s.CanSeek && s.Position != position) s.Position = position;
    }

    /// <summary>
    /// Plik idzie pod nazwę tymczasową obok celu i dopiero cały dostaje właściwą: „zastąp” z FluentFTP najpierw
    /// usuwał stary plik, więc zerwane połączenie zostawiało tylko połowę nowego. Wprost wysyłamy przez dowiązanie
    /// i gdy serwer nie pozwala utworzyć pliku obok albo zmienić nazwy.
    /// </summary>
    public Task UploadAsync(RemoteConnection c, Stream input, string path, bool overwrite, IProgress<ulong>? progress, CancellationToken ct)
    {
        long start = input.CanSeek ? input.Position : 0;
        return Run(c, async cl =>
        {
            var p = progress == null ? null : new Progress<FtpProgress>(x => progress.Report((ulong)Math.Max(0, x.TransferredBytes)));
            async Task Send(string to)
            {
                Rewind(input, start); // powtórzenie po przełączeniu na GnuTLS albo druga próba wprost
                var status = await cl.UploadStream(input, to, FtpRemoteExists.NoCheck, false, p, ct).ConfigureAwait(false);
                if (status == FtpStatus.Failed) throw new IOException(L.T($"Nie udało się wysłać {path}"));
            }

            // Synchronizacja sama wysyła pod nazwę tymczasową i sama zmienia nazwę.
            bool direct = path.EndsWith(Sync.SyncEngine.TempSuffix, StringComparison.OrdinalIgnoreCase);
            var old = await cl.FileExists(path, ct).ConfigureAwait(false) ? await Stat(cl, path, ct).ConfigureAwait(false) : null;
            if (old != null && !overwrite) throw Remote.Untouched(new RefusedException(L.T($"Plik już istnieje: {path}")));
            if (direct || old is { IsLink: true })
            {
                await Send(path).ConfigureAwait(false);
                return;
            }

            var part = Remote.PartName(path);
            try
            {
                await Send(part).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // Serwer w ogóle nie utworzył pliku tymczasowego (np. nie wolno tworzyć w folderze, a ten plik wolno
                // zapisać): wprost. Gdy powstał choćby w części (brak miejsca, urwany odczyt), starego nie ruszamy.
                if (old != null && ex is FtpException or IOException && cl.IsConnected && !await cl.FileExists(part, ct).ConfigureAwait(false))
                {
                    await Send(path).ConfigureAwait(false);
                    return;
                }
                await DeletePart(cl, part).ConfigureAwait(false);
                Remote.Untouched(ex);
                throw;
            }

            if (old is { Mode: > 0 })
            {
                try { await cl.Chmod(part, int.Parse(Convert.ToString(old.Mode, 8)), ct).ConfigureAwait(false); }
                catch (FtpCommandException) { } // serwer bez SITE CHMOD
            }
            try
            {
                await cl.Rename(part, path, ct).ConfigureAwait(false);
                return;
            }
            catch (FtpCommandException) when (cl.IsConnected) { }
            // Część serwerów nie zmienia nazwy na istniejący plik: najpierw usunięcie starego (nowy już jest cały).
            if (old != null)
            {
                try
                {
                    await cl.DeleteFile(path, ct).ConfigureAwait(false);
                    await cl.Rename(part, path, ct).ConfigureAwait(false);
                    return;
                }
                catch (FtpCommandException) when (cl.IsConnected) { }
            }
            await DeletePart(cl, part).ConfigureAwait(false);
            await Send(path).ConfigureAwait(false);
        }, ct);
    }

    static async Task DeletePart(AsyncFtpClient cl, string part)
    {
        try { if (cl.IsConnected) await cl.DeleteFile(part, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) when (ex is FtpException or IOException or TimeoutException or System.Net.Sockets.SocketException) { }
    }

    public Task SetModifiedAsync(RemoteConnection c, string path, DateTime modifiedUtc, CancellationToken ct) =>
        Run(c, async cl =>
        {
            // Tylko MFMT; serwer bez niego zostawia datę wysłania (bez błędu).
            if (!cl.HasFeature(FtpCapability.MFMT)) return;
            await cl.SetModifiedTime(path, modifiedUtc.ToUniversalTime(), ct).ConfigureAwait(false);
        }, ct);

    // Daty dokładne tylko z MLSD (UTC, sekundy); LIST podaje czas serwera bez strefy, czasem bez roku i godziny.
    public Task<bool> PreservesTimesAsync(RemoteConnection c, CancellationToken ct) =>
        Run(c, cl => Task.FromResult(cl.HasFeature(FtpCapability.MLST) && cl.HasFeature(FtpCapability.MFMT)), ct);
}
