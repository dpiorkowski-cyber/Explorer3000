using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.ExceptionServices;
using Explorer3000.Models;
using SMBLibrary;
using SMBLibrary.Client;
using SmbAttributes = SMBLibrary.FileAttributes;

namespace Explorer3000.Services;

/// <summary>
/// Udziały SMB na Androidzie (SMBLibrary, SMB 2/3; desktop otwiera udziały przez system). Adres panelu:
/// <c>smb://użytkownik@serwer:445/UDZIAŁ/folder</c> - pierwszy człon ścieżki to udział, „/” to lista udziałów serwera
/// (bez ukrytych z „$” na końcu, np. IPC$, C$). Biblioteka jest synchroniczna i jedno połączenie obsługuje naraz jedno
/// polecenie, więc jak w <see cref="FtpProvider"/>: mała pula sesji na połączenie (do <see cref="MaxSessions"/>),
/// operacja wypożycza sesję na swój czas i wykonuje się na wątku tła. Hasło, które zadziałało, pula trzyma w pamięci do
/// rozłączenia. Użytkownik „DOMENA\nazwa” loguje do domeny; pusty - anonimowo (gość).
/// <para>
/// SMB nie ma odpowiednika klucza hosta SSH: tożsamości serwera nie da się potwierdzić (NTLM), dlatego hasło zostaje
/// w sieci lokalnej (VPN dla dostępu z zewnątrz). SMB 3 szyfruje transmisję, gdy serwer tego wymaga.
/// </para>
/// </summary>
internal sealed class SmbProvider : IRemoteProvider
{
    public static readonly SmbProvider Instance = new();

    /// <summary>Sesji na połączenie: jedna do kopiowania, druga do przeglądania.</summary>
    const int MaxSessions = 2;

    /// <summary>Sesja nieużywana dłużej niż tyle: przed użyciem ECHO, bo serwer mógł ją zamknąć.</summary>
    static readonly TimeSpan IdleCheck = TimeSpan.FromSeconds(30);

    const int TimeoutMs = 20000;

    /// <summary>Kawałek odczytu i zapisu (biblioteka dzieli go na kredyty SMB, serwer podaje swoje maksimum).</summary>
    const int Chunk = 1024 * 1024;

    /// <summary>Zalogowana sesja z otwartymi udziałami (TREE_CONNECT raz na udział).</summary>
    sealed class Session(SMB2Client client)
    {
        public readonly SMB2Client Client = client;
        readonly Dictionary<string, ISMBFileStore> _trees = new(StringComparer.OrdinalIgnoreCase);
        public DateTime LastUsed = DateTime.UtcNow;

        public ISMBFileStore Tree(string share)
        {
            if (_trees.TryGetValue(share, out var t)) return t;
            var store = Client.TreeConnect(share, out var status);
            if (status != NTStatus.STATUS_SUCCESS || store == null) throw Error(status, "/" + share);
            _trees[share] = store;
            return store;
        }

        public void Close()
        {
            foreach (var t in _trees.Values)
            {
                try { t.Disconnect(); } catch { }
            }
            _trees.Clear();
            try { Client.Logoff(); } catch { }
            try { Client.Disconnect(); } catch { }
        }
    }

    sealed class Pool
    {
        public readonly SemaphoreSlim Slots = new(MaxSessions, MaxSessions);
        public readonly object ConnectGate = new();
        public readonly ConcurrentQueue<Session> Idle = new();
        public int Open; // sesje istniejące (wolne i wypożyczone)
        public string? Secret; // hasło, które zadziałało (tylko w pamięci)
        public bool Closed;
    }

    readonly ConcurrentDictionary<string, Pool> _pools = new();

    /// <summary>Serwer zamknął sesję albo udział (wygasła, restart serwera) - sesja nie wraca do puli.</summary>
    sealed class SessionLostException(string message) : IOException(message);

    /// <summary>
    /// Operacja na wypożyczonej sesji (na wątku tła). Zerwane połączenie albo błąd inny niż odpowiedź serwera
    /// (brak pliku, brak dostępu…) zamyka sesję zamiast oddać ją do puli.
    /// </summary>
    async Task<T> Run<T>(RemoteConnection c, Func<Session, T> op, CancellationToken ct)
    {
        var pool = _pools.GetOrAdd(c.Id, _ => new Pool());
        await pool.Slots.WaitAsync(ct).ConfigureAwait(false);
        Session? session = null;
        bool broken = false;
        try
        {
            return await Task.Run(() =>
            {
                session = Take(c, pool, ct);
                return op(session);
            }, ct).ConfigureAwait(false);
        }
        catch (InvalidOperationException) when (session is { Client.IsConnected: false })
        {
            // Po zerwaniu (wyłączone Wi-Fi) biblioteka rzuca surowe „The client is no longer connected”.
            broken = true;
            throw new SessionLostException(L.T("Serwer zamknął połączenie. Spróbuj jeszcze raz."));
        }
        catch (Exception ex)
        {
            broken = ex is SessionLostException || ex is not (IOException or UnauthorizedAccessException or OperationCanceledException);
            throw;
        }
        finally
        {
            if (session != null)
            {
                session.LastUsed = DateTime.UtcNow;
                if (pool.Closed || broken || !session.Client.IsConnected)
                {
                    Interlocked.Decrement(ref pool.Open);
                    session.Close();
                }
                else
                {
                    pool.Idle.Enqueue(session);
                }
            }
            pool.Slots.Release();
        }
    }

    Task Run(RemoteConnection c, Action<Session> op, CancellationToken ct) =>
        Run(c, s => { op(s); return true; }, ct);

    Session Take(RemoteConnection c, Pool pool, CancellationToken ct)
    {
        while (pool.Idle.TryDequeue(out var s))
        {
            if (s.Client.IsConnected && (DateTime.UtcNow - s.LastUsed < IdleCheck || Alive(s))) return s;
            // Serwer zamknął bezczynną sesję: łączymy od nowa (niżej).
            Interlocked.Decrement(ref pool.Open);
            s.Close();
        }
        lock (pool.ConnectGate)
        {
            ct.ThrowIfCancellationRequested();
            var client = Connect(c, pool, ct);
            Interlocked.Increment(ref pool.Open);
            return new Session(client);
        }
    }

    static bool Alive(Session s)
    {
        try { return s.Client.Echo() == NTStatus.STATUS_SUCCESS; }
        catch { return false; }
    }

    public Task ConnectAsync(RemoteConnection c, CancellationToken ct) => Run(c, _ => { }, ct);

    public void Disconnect(RemoteConnection c)
    {
        if (!_pools.TryRemove(c.Id, out var pool)) return;
        pool.Closed = true;
        pool.Secret = null;
        while (pool.Idle.TryDequeue(out var s))
        {
            Interlocked.Decrement(ref pool.Open);
            _ = Task.Run(s.Close);
        }
    }

    public bool IsConnected(RemoteConnection c) => _pools.TryGetValue(c.Id, out var p) && Volatile.Read(ref p.Open) > 0;

    // =====================================================================
    // Łączenie
    // =====================================================================

    /// <summary>
    /// Port inny niż 445 (np. tunel albo serwer testowy): publiczne Connect biblioteki zna tylko 445, a ma wewnętrzną
    /// wersję z portem. Wersja pakietu jest przypięta w Core.csproj; zniknięcie metody daje czytelny komunikat.
    /// </summary>
    static readonly MethodInfo? ConnectWithPort = typeof(SMB2Client).GetMethod("Connect",
        BindingFlags.NonPublic | BindingFlags.Instance, null, new[] { typeof(IPAddress), typeof(SMBTransportType), typeof(int) }, null);

    [DynamicDependency("Connect(System.Net.IPAddress,SMBLibrary.SMBTransportType,System.Int32)", typeof(SMB2Client))]
    static bool Open(SMB2Client client, IPAddress address, int port)
    {
        if (port == SMB2Client.DirectTCPPort) return client.Connect(address, SMBTransportType.DirectTCPTransport);
        if (ConnectWithPort == null) throw new NotSupportedException(L.T($"Udziały SMB działają tylko na porcie {SMB2Client.DirectTCPPort}."));
        try
        {
            return (bool)ConnectWithPort.Invoke(client, new object[] { address, SMBTransportType.DirectTCPTransport, port })!;
        }
        catch (TargetInvocationException e) when (e.InnerException != null)
        {
            ExceptionDispatchInfo.Throw(e.InnerException);
            throw;
        }
    }

    static IPAddress Resolve(string host, CancellationToken ct)
    {
        var h = host.Trim().Trim('[', ']');
        if (IPAddress.TryParse(h, out var ip)) return ip;
        IPAddress[] list;
        try
        {
            list = Dns.GetHostAddressesAsync(h, ct).GetAwaiter().GetResult();
        }
        catch (SocketException ex)
        {
            throw new IOException(L.T($"Nie znaleziono serwera {host} w sieci. Spróbuj adresu IP (np. 192.168.1.10)."), ex);
        }
        return list.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? list.FirstOrDefault()
               ?? throw new IOException(L.T($"Nie znaleziono serwera {host} w sieci. Spróbuj adresu IP (np. 192.168.1.10)."));
    }

    /// <summary>„DOMENA\nazwa” → domena i nazwa; sama nazwa - bez domeny (konto serwera, konto Microsoft jako e-mail).</summary>
    static (string Domain, string User) SplitUser(string user)
    {
        int i = user.IndexOf('\\');
        return i > 0 ? (user[..i], user[(i + 1)..]) : ("", user);
    }

    /// <summary>Nowa zalogowana sesja (na wątku tła: pytanie o hasło czeka na wątek UI).</summary>
    static SMB2Client Connect(RemoteConnection c, Pool pool, CancellationToken ct)
    {
        var address = Resolve(c.Host, ct);
        bool anonymous = c.Auth == RemoteAuth.Anonymous;
        var (domain, user) = SplitUser(c.User);
        var secrets = Remote.Secrets;
        string? error = null;
        bool fromStore = true;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            string secret = "";
            bool remember = false;
            if (!anonymous)
            {
                // Hasło: z pamięci puli (inna sesja już się nim zalogowała), z magazynu, a po odrzuceniu - pytanie.
                var known = pool.Secret ?? (fromStore ? secrets?.Get(c.CredentialTarget) : null);
                if (known == null)
                {
                    var answer = Remote.AskSecret?.Invoke(new SecretQuestion(c, false, error));
                    if (answer == null) throw new RemoteCancelledException();
                    known = answer.Secret;
                    remember = answer.Remember;
                }
                secret = known;
            }

            var client = OpenClient(c, address);
            NTStatus status;
            if (anonymous)
            {
                // Gość: Samba i NAS-y zwykle wpuszczają „guest” bez hasła, inne tylko sesję anonimową (pusty użytkownik).
                status = client.Login("", "guest", "");
                if (status != NTStatus.STATUS_SUCCESS)
                {
                    try { client.Disconnect(); } catch { }
                    client = OpenClient(c, address);
                    status = client.Login("", "", "");
                }
            }
            else
            {
                status = client.Login(domain, user, secret);
            }
            if (status == NTStatus.STATUS_SUCCESS)
            {
                if (remember)
                {
                    try { secrets?.Set(c.CredentialTarget, c.User, secret); } catch { }
                }
                if (!anonymous) pool.Secret = secret;
                return client;
            }
            // Niektóre serwery po złym haśle zamiast LOGON_FAILURE zrywają połączenie (biblioteka zgłasza wtedy
            // INVALID_SMB) - TCP przed chwilą działało, więc to też odrzucone logowanie.
            bool dropped = !client.IsConnected;
            try { client.Disconnect(); } catch { }
            if (!anonymous && (status is NTStatus.STATUS_LOGON_FAILURE or NTStatus.STATUS_WRONG_PASSWORD || dropped))
            {
                // Zapamiętane hasło przestało pasować: usuwamy je i pytamy.
                if (pool.Secret == secret) pool.Secret = null;
                else if (fromStore && secrets?.Get(c.CredentialTarget) != null) secrets.Delete(c.CredentialTarget);
                fromStore = false;
                error = L.T($"Serwer odrzucił użytkownika albo hasło ({c.Host}). Spróbuj jeszcze raz.");
                continue;
            }
            throw new InvalidOperationException(LoginError(status, c, anonymous));
        }
        throw new InvalidOperationException(error ?? L.T("Nie udało się zalogować."));
    }

    static SMB2Client OpenClient(RemoteConnection c, IPAddress address)
    {
        var client = new SMB2Client(TimeoutMs, enableSMB311Support: true);
        if (!Open(client, address, c.Port))
            throw new IOException(L.T($"Nie można połączyć się z {c.Host}:{c.Port}. Serwer jest wyłączony, poza tą siecią albo nie udostępnia plików przez SMB."));
        return client;
    }

    static string LoginError(NTStatus status, RemoteConnection c, bool anonymous) => status switch
    {
        _ when anonymous => L.T($"Serwer {c.Host} nie wpuszcza bez logowania. Podaj użytkownika i hasło w ustawieniach serwera."),
        NTStatus.STATUS_ACCOUNT_LOCKED_OUT => L.T($"Konto {c.User} jest zablokowane na serwerze (za dużo nieudanych logowań). Spróbuj później."),
        NTStatus.STATUS_ACCOUNT_DISABLED or NTStatus.STATUS_ACCOUNT_EXPIRED => L.T($"Konto {c.User} jest wyłączone na serwerze."),
        NTStatus.STATUS_PASSWORD_EXPIRED or NTStatus.STATUS_PASSWORD_MUST_CHANGE => L.T($"Hasło konta {c.User} wygasło - zmień je na serwerze."),
        NTStatus.STATUS_ACCOUNT_RESTRICTION or NTStatus.STATUS_LOGON_TYPE_NOT_GRANTED or NTStatus.STATUS_INVALID_LOGON_HOURS
            => L.T($"Serwer nie pozwala kontu {c.User} logować się przez sieć (np. konto bez hasła albo zasady systemu)."),
        _ => L.T($"Serwer {c.Host} odrzucił logowanie ({status})."),
    };

    // =====================================================================
    // Ścieżki i błędy
    // =====================================================================

    /// <summary>„/UDZIAŁ/a/b” → udział i ścieżka w udziale z ukośnikami wstecznymi („a\b”); „/” → bez udziału.</summary>
    static (string? Share, string Path) Split(string path)
    {
        var p = RemotePath.Normalize(path);
        if (p == "/") return (null, "");
        var rest = p[1..];
        int i = rest.IndexOf('/');
        return i < 0 ? (rest, "") : (rest[..i], rest[(i + 1)..].Replace('/', '\\'));
    }

    static string Join(string dir, string name) => RemotePath.Normalize(dir.TrimEnd('/') + "/" + name);

    static Exception Error(NTStatus status, string path) => status switch
    {
        _ when NotFound(status) => new FileNotFoundException(L.T($"Nie ma na serwerze: {path}")),
        NTStatus.STATUS_BAD_NETWORK_NAME => new FileNotFoundException(L.T($"Serwer nie ma takiego udziału: {path}")),
        NTStatus.STATUS_OBJECT_NAME_COLLISION => new IOException(L.T($"Już istnieje: {path}")),
        NTStatus.STATUS_ACCESS_DENIED => new UnauthorizedAccessException(L.T($"Brak dostępu: {path}")),
        NTStatus.STATUS_SHARING_VIOLATION => new IOException(L.T($"Plik jest otwarty w innym programie: {path}")),
        NTStatus.STATUS_CANNOT_DELETE => new IOException(L.T($"Nie można usunąć (tylko do odczytu?): {path}")),
        NTStatus.STATUS_DIRECTORY_NOT_EMPTY => new IOException(L.T($"Folder nie jest pusty: {path}")),
        // INVALID_SMB: tak biblioteka zgłasza też odpowiedź, której nie dostała (zerwane połączenie).
        NTStatus.STATUS_NETWORK_NAME_DELETED or NTStatus.STATUS_USER_SESSION_DELETED or NTStatus.STATUS_INVALID_SMB
            => new SessionLostException(L.T("Serwer zamknął połączenie. Spróbuj jeszcze raz.")),
        // Sieć zniknęła bez rozłączenia (wyłączone Wi-Fi): zostaje czekanie na odpowiedź, sesja jest do wyrzucenia.
        NTStatus.STATUS_IO_TIMEOUT => new SessionLostException(L.T($"Serwer nie odpowiada: {path}. Spróbuj jeszcze raz.")),
        _ => new IOException(L.T($"Błąd SMB ({status}): {path}")),
    };

    /// <summary>Odmiany „nie ma” - serwery różnie je zgłaszają (Windows: NAME/PATH_NOT_FOUND, Samba i inne także NO_SUCH_FILE).</summary>
    static bool NotFound(NTStatus status) => status is NTStatus.STATUS_OBJECT_NAME_NOT_FOUND or NTStatus.STATUS_OBJECT_PATH_NOT_FOUND
        or NTStatus.STATUS_NO_SUCH_FILE or NTStatus.STATUS_NOT_FOUND;

    static void Check(NTStatus status, string path)
    {
        if (status != NTStatus.STATUS_SUCCESS) throw Error(status, path);
    }

    /// <summary>Otwiera plik albo folder w udziale, wykonuje <paramref name="use"/> i zawsze zamyka uchwyt.</summary>
    static T With<T>(ISMBFileStore store, string rel, string path, AccessMask access, CreateDisposition disposition,
        CreateOptions options, Func<object, T> use, SmbAttributes attributes = 0)
    {
        var status = store.CreateFile(out var handle, out _, rel, access, attributes,
            ShareAccess.Read | ShareAccess.Write | ShareAccess.Delete, disposition, options, null);
        Check(status, path);
        try
        {
            return use(handle);
        }
        finally
        {
            try { store.CloseFile(handle); } catch { }
        }
    }

    static DateTime Local(DateTime t) =>
        t <= DateTime.MinValue.AddDays(1) ? DateTime.MinValue
        : (t.Kind == DateTimeKind.Local ? t : DateTime.SpecifyKind(t, DateTimeKind.Utc).ToLocalTime());

    static RemoteEntry Entry(string dir, FileDirectoryInformation f)
    {
        bool isDir = (f.FileAttributes & SmbAttributes.Directory) != 0;
        bool link = (f.FileAttributes & SmbAttributes.ReparsePoint) != 0;
        return new RemoteEntry(f.FileName, Join(dir, f.FileName), isDir, link, isDir ? 0 : Math.Max(0, f.EndOfFile), Local(f.LastWriteTime), 0);
    }

    // =====================================================================
    // Operacje na plikach
    // =====================================================================

    /// <summary>Po połączeniu: lista udziałów (bez StartPath w sposobie SMB - wtedy udział jest w adresie).</summary>
    public Task<string> HomePathAsync(RemoteConnection c, CancellationToken ct) => Task.FromResult("/");

    static List<RemoteEntry> Shares(Session s)
    {
        var shares = s.Client.ListShares(out var status);
        if (status != NTStatus.STATUS_SUCCESS || shares == null)
            throw new IOException(L.T($"Serwer nie podaje listy udziałów ({status}). Wpisz nazwę udziału w ustawieniach serwera."));
        return shares.Where(n => !n.EndsWith('$'))
            .Select(n => new RemoteEntry(n, "/" + n, true, false, 0, DateTime.MinValue, 0))
            .ToList();
    }

    static List<RemoteEntry> List(Session s, string path, CancellationToken ct)
    {
        var (share, rel) = Split(path);
        if (share == null) return Shares(s);
        var store = s.Tree(share);
        var dir = RemotePath.Normalize(path);
        return With(store, rel, dir, AccessMask.GENERIC_READ | AccessMask.SYNCHRONIZE, CreateDisposition.FILE_OPEN,
            CreateOptions.FILE_DIRECTORY_FILE | CreateOptions.FILE_SYNCHRONOUS_IO_NONALERT, h =>
            {
                var status = store.QueryDirectory(out var items, h, "*", FileInformationClass.FileDirectoryInformation);
                if (status != NTStatus.STATUS_SUCCESS && status != NTStatus.STATUS_NO_MORE_FILES) throw Error(status, dir);
                var list = new List<RemoteEntry>();
                foreach (var f in (items ?? new()).OfType<FileDirectoryInformation>())
                {
                    ct.ThrowIfCancellationRequested();
                    // „/” i „\” w nazwie nie może być (to rozdzielacze ścieżki): taki wpis od serwera pomijamy.
                    if (f.FileName is "." or ".." or "" || f.FileName.IndexOfAny(new[] { '/', '\\', '\0' }) >= 0) continue;
                    list.Add(Entry(dir, f));
                }
                return list;
            });
    }

    public Task<List<RemoteEntry>> ListAsync(RemoteConnection c, string path, CancellationToken ct) =>
        Run(c, s => List(s, path, ct), ct);

    /// <summary>Wpis z listy folderu nadrzędnego (wzorzec = nazwa) - te same pola co na liście; null = nie ma.</summary>
    static RemoteEntry? Stat(Session s, string path)
    {
        path = RemotePath.Normalize(path);
        var (share, rel) = Split(path);
        if (share == null) return new RemoteEntry("/", "/", true, false, 0, DateTime.MinValue, 0);
        if (rel.Length == 0)
        {
            try
            {
                s.Tree(share);
                return new RemoteEntry(share, path, true, false, 0, DateTime.MinValue, 0);
            }
            catch (FileNotFoundException)
            {
                return null;
            }
        }
        var store = s.Tree(share);
        int i = rel.LastIndexOf('\\');
        var parentRel = i < 0 ? "" : rel[..i];
        var name = rel[(i + 1)..];
        var parent = RemotePath.Normalize(path[..path.LastIndexOf('/')] is { Length: > 0 } p ? p : "/");
        var status = store.CreateFile(out var h, out _, parentRel, AccessMask.GENERIC_READ | AccessMask.SYNCHRONIZE, 0,
            ShareAccess.Read | ShareAccess.Write | ShareAccess.Delete, CreateDisposition.FILE_OPEN,
            CreateOptions.FILE_DIRECTORY_FILE | CreateOptions.FILE_SYNCHRONOUS_IO_NONALERT, null);
        // Nie ma folderu nadrzędnego (np. plan kopiowania pyta o zawartość folderu, który dopiero powstanie) = nie ma elementu.
        if (NotFound(status) || status == NTStatus.STATUS_NOT_A_DIRECTORY) return null;
        Check(status, parent);
        try
        {
            status = store.QueryDirectory(out var items, h, name, FileInformationClass.FileDirectoryInformation);
            if (NotFound(status)) return null;
            if (status != NTStatus.STATUS_SUCCESS && status != NTStatus.STATUS_NO_MORE_FILES) throw Error(status, path);
            var f = (items ?? new()).OfType<FileDirectoryInformation>()
                .FirstOrDefault(x => string.Equals(x.FileName, name, StringComparison.OrdinalIgnoreCase));
            return f == null ? null : Entry(parent, f);
        }
        finally
        {
            try { store.CloseFile(h); } catch { }
        }
    }

    public Task<RemoteEntry?> StatAsync(RemoteConnection c, string path, CancellationToken ct) => Run(c, s => Stat(s, path), ct);

    public Task<bool> ExistsAsync(RemoteConnection c, string path, CancellationToken ct) => Run(c, s => Stat(s, path) != null, ct);

    public Task CreateDirectoryAsync(RemoteConnection c, string path, CancellationToken ct) =>
        Run(c, s =>
        {
            var (share, rel) = Split(path);
            if (share == null || rel.Length == 0) throw new IOException(L.T("Udziałów nie da się tworzyć z telefonu - tylko foldery w udziale."));
            var store = s.Tree(share);
            var status = store.CreateFile(out var h, out _, rel, AccessMask.GENERIC_READ | AccessMask.GENERIC_WRITE | AccessMask.SYNCHRONIZE,
                SmbAttributes.Directory, ShareAccess.Read | ShareAccess.Write, CreateDisposition.FILE_CREATE,
                CreateOptions.FILE_DIRECTORY_FILE | CreateOptions.FILE_SYNCHRONOUS_IO_NONALERT, null);
            if (status == NTStatus.STATUS_OBJECT_NAME_COLLISION) throw new IOException(L.T($"Folder już istnieje: {path}"));
            Check(status, path);
            try { store.CloseFile(h); } catch { }
        }, ct);

    public Task RenameAsync(RemoteConnection c, string from, string to, CancellationToken ct) =>
        Run(c, s =>
        {
            var (share, rel) = Split(from);
            var (toShare, toRel) = Split(to);
            if (share == null || rel.Length == 0 || toShare == null || toRel.Length == 0)
                throw new IOException(L.T("Nazwy udziału nie da się zmienić z telefonu."));
            if (!string.Equals(share, toShare, StringComparison.OrdinalIgnoreCase))
                throw new IOException(L.T("Przeniesienie między udziałami: skopiuj i usuń."));
            var store = s.Tree(share);
            With(store, rel, from, AccessMask.DELETE | AccessMask.SYNCHRONIZE | (AccessMask)FileAccessMask.FILE_READ_ATTRIBUTES,
                CreateDisposition.FILE_OPEN, CreateOptions.FILE_SYNCHRONOUS_IO_NONALERT | CreateOptions.FILE_OPEN_REPARSE_POINT, h =>
                {
                    var status = store.SetFileInformation(h, new FileRenameInformationType2 { FileName = toRel, ReplaceIfExists = false });
                    if (status == NTStatus.STATUS_OBJECT_NAME_COLLISION) throw new IOException(L.T($"Już istnieje: {to}"));
                    Check(status, from);
                    return true;
                });
        }, ct);

    public Task DeleteAsync(RemoteConnection c, string path, CancellationToken ct) =>
        Run(c, s =>
        {
            var (share, rel) = Split(path);
            if (share == null || rel.Length == 0) throw new IOException(L.T("Udziałów nie da się usuwać z telefonu - tylko pliki i foldery w udziale."));
            var e = Stat(s, path) ?? throw new FileNotFoundException(L.T($"Nie ma na serwerze: {path}"));
            DeleteTree(s, s.Tree(share), RemotePath.Normalize(path), e.IsDirectory && !e.IsLink, e.IsLink, ct);
        }, ct);

    static void DeleteTree(Session s, ISMBFileStore store, string path, bool isDir, bool isLink, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (isDir)
        {
            foreach (var child in List(s, path, ct))
                DeleteTree(s, store, child.ServerPath, child.IsDirectory && !child.IsLink, child.IsLink, ct);
        }
        var (_, rel) = Split(path);
        // Dowiązanie (punkt ponownej analizy) usuwamy samo, bez wchodzenia do celu.
        var options = CreateOptions.FILE_SYNCHRONOUS_IO_NONALERT | (isLink ? CreateOptions.FILE_OPEN_REPARSE_POINT : 0)
                      | (isDir ? CreateOptions.FILE_DIRECTORY_FILE : CreateOptions.FILE_NON_DIRECTORY_FILE);
        With(store, rel, path, AccessMask.DELETE | AccessMask.SYNCHRONIZE, CreateDisposition.FILE_OPEN, options, h =>
        {
            Check(store.SetFileInformation(h, new FileDispositionInformation { DeletePending = true }), path);
            return true;
        });
    }

    public Task DownloadAsync(RemoteConnection c, string path, Stream output, IProgress<ulong>? progress, CancellationToken ct) =>
        Run(c, s =>
        {
            var (share, rel) = Split(path);
            if (share == null || rel.Length == 0) throw new IOException(L.T($"To nie jest plik: {path}"));
            var store = s.Tree(share);
            int chunk = (int)Math.Min(Chunk, s.Client.MaxReadSize);
            With(store, rel, path, AccessMask.GENERIC_READ | AccessMask.SYNCHRONIZE, CreateDisposition.FILE_OPEN,
                CreateOptions.FILE_NON_DIRECTORY_FILE | CreateOptions.FILE_SEQUENTIAL_ONLY | CreateOptions.FILE_SYNCHRONOUS_IO_NONALERT, h =>
                {
                    long offset = 0;
                    while (true)
                    {
                        ct.ThrowIfCancellationRequested();
                        var status = store.ReadFile(out var data, h, offset, chunk);
                        if (status == NTStatus.STATUS_END_OF_FILE) break;
                        Check(status, path);
                        if (data == null || data.Length == 0) break;
                        output.Write(data, 0, data.Length);
                        offset += data.Length;
                        progress?.Report((ulong)offset);
                    }
                    return true;
                });
        }, ct);

    public Task UploadAsync(RemoteConnection c, Stream input, string path, bool overwrite, IProgress<ulong>? progress, CancellationToken ct) =>
        Run(c, s =>
        {
            var (share, rel) = Split(path);
            if (share == null || rel.Length == 0) throw new IOException(L.T("Pliki można zapisywać tylko w udziale, nie na liście udziałów."));
            var store = s.Tree(share);
            long start = input.CanSeek ? input.Position : 0;
            void Direct() => Write(s, store, rel, path, input, overwrite, progress, ct);
            // Synchronizacja sama wysyła pod nazwę tymczasową i sama zmienia nazwę.
            if (path.EndsWith(Sync.SyncEngine.TempSuffix, StringComparison.OrdinalIgnoreCase))
            {
                Direct();
                return;
            }
            var old = Stat(s, path);
            if (old != null && !overwrite) throw Remote.Untouched(new IOException(L.T($"Plik już istnieje: {path}")));
            // Dowiązanie pod tą nazwą: zapis przez nie (zmiana nazwy zastąpiłaby samo dowiązanie); folder - błąd serwera.
            if (old is { IsLink: true } or { IsDirectory: true })
            {
                Direct();
                return;
            }
            // Jak SFTP i FTP: plik tymczasowy obok i zmiana nazwy - urwane wysyłanie nie niszczy starej wersji i nie
            // zostawia połowy pliku pod docelową nazwą.
            var part = Remote.PartName(RemotePath.Normalize(path));
            var partRel = Split(part).Path;
            NTStatus renamed;
            try
            {
                Write(s, store, partRel, part, input, overwrite: false, progress, ct);
                renamed = With(store, partRel, part, AccessMask.DELETE | AccessMask.SYNCHRONIZE, CreateDisposition.FILE_OPEN,
                    CreateOptions.FILE_NON_DIRECTORY_FILE | CreateOptions.FILE_SYNCHRONOUS_IO_NONALERT,
                    h => store.SetFileInformation(h, new FileRenameInformationType2 { FileName = rel, ReplaceIfExists = overwrite }));
            }
            catch (UnauthorizedAccessException) when (input.CanSeek && !ct.IsCancellationRequested)
            {
                renamed = NTStatus.STATUS_ACCESS_DENIED; // folder nie pozwala na nowy plik albo na zmianę nazwy
            }
            catch (Exception ex)
            {
                DeletePart(store, partRel, part);
                Remote.Untouched(ex);
                throw;
            }
            if (renamed == NTStatus.STATUS_SUCCESS) return;
            DeletePart(store, partRel, part);
            if (renamed == NTStatus.STATUS_OBJECT_NAME_COLLISION)
                throw Remote.Untouched(new IOException(L.T($"Plik już istnieje: {path}")));
            if (!input.CanSeek) throw Remote.Untouched(Error(renamed, path));
            input.Position = start;
            Direct(); // serwer nie pozwala na zmianę nazwy
        }, ct);

    /// <summary>Zapis strumienia do pliku w udziale (<paramref name="overwrite"/> false - plik nie może istnieć).</summary>
    static void Write(Session s, ISMBFileStore store, string rel, string path, Stream input, bool overwrite,
        IProgress<ulong>? progress, CancellationToken ct)
    {
        int chunk = (int)Math.Min(Chunk, s.Client.MaxWriteSize);
        var status = store.CreateFile(out var h, out _, rel, AccessMask.GENERIC_WRITE | AccessMask.SYNCHRONIZE, SmbAttributes.Normal,
            ShareAccess.Read, overwrite ? CreateDisposition.FILE_OVERWRITE_IF : CreateDisposition.FILE_CREATE,
            CreateOptions.FILE_NON_DIRECTORY_FILE | CreateOptions.FILE_SEQUENTIAL_ONLY | CreateOptions.FILE_SYNCHRONOUS_IO_NONALERT, null);
        if (status == NTStatus.STATUS_OBJECT_NAME_COLLISION) throw Remote.Untouched(new IOException(L.T($"Plik już istnieje: {path}")));
        Check(status, path);
        try
        {
            var buffer = new byte[chunk];
            long offset = 0;
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                var data = read == buffer.Length ? buffer : buffer[..read];
                int written = 0;
                while (written < read)
                {
                    var part = written == 0 ? data : data[written..];
                    Check(store.WriteFile(out int n, h, offset + written, part), path);
                    if (n <= 0) throw new IOException(L.T($"Serwer nie przyjął danych: {path}"));
                    written += n;
                }
                offset += read;
                progress?.Report((ulong)offset);
            }
        }
        finally
        {
            try { store.CloseFile(h); } catch { }
        }
    }

    /// <summary>Sprzątanie po nieudanym wysyłaniu; po zerwanym połączeniu plik tymczasowy zostaje pod swoją nazwą.</summary>
    static void DeletePart(ISMBFileStore store, string rel, string path)
    {
        try
        {
            With(store, rel, path, AccessMask.DELETE | AccessMask.SYNCHRONIZE, CreateDisposition.FILE_OPEN,
                CreateOptions.FILE_NON_DIRECTORY_FILE | CreateOptions.FILE_SYNCHRONOUS_IO_NONALERT,
                h => store.SetFileInformation(h, new FileDispositionInformation { DeletePending = true }));
        }
        catch { }
    }

    public Task SetModifiedAsync(RemoteConnection c, string path, DateTime modifiedUtc, CancellationToken ct) =>
        Run(c, s =>
        {
            var (share, rel) = Split(path);
            if (share == null || rel.Length == 0) return;
            var store = s.Tree(share);
            With(store, rel, path, (AccessMask)FileAccessMask.FILE_WRITE_ATTRIBUTES | AccessMask.SYNCHRONIZE, CreateDisposition.FILE_OPEN,
                CreateOptions.FILE_SYNCHRONOUS_IO_NONALERT, h =>
                {
                    // Pozostałe pola zero = „bez zmiany” (MS-FSCC 2.4.7).
                    var info = new FileBasicInformation { LastWriteTime = new SetFileTime(DateTime.SpecifyKind(modifiedUtc.ToUniversalTime(), DateTimeKind.Utc)) };
                    Check(store.SetFileInformation(h, info), path);
                    return true;
                });
        }, ct);

    // Daty z serwera SMB są w UTC z dokładnością do 100 ns i da się je ustawić.
    public Task<bool> PreservesTimesAsync(RemoteConnection c, CancellationToken ct) => Task.FromResult(true);
}
