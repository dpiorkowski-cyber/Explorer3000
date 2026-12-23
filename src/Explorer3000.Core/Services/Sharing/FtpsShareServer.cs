using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Security.Claims;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Explorer3000.Models;
using FubarDev.FtpServer;
using FubarDev.FtpServer.AccountManagement;
using FubarDev.FtpServer.BackgroundTransfer;
using FubarDev.FtpServer.Commands;
using FubarDev.FtpServer.Features;
using FubarDev.FtpServer.FileSystem;
using FubarDev.FtpServer.FileSystem.DotNet;
using FubarDev.FtpServer.Localization;
using NGettext;
using FubarDev.FtpServer.ServerCommands;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Explorer3000.Services.Sharing;

/// <summary>
/// Wbudowany serwer FTPS dla jednego udostępnionego folderu (FubarDev.FtpServer, MIT) z własnymi zabezpieczeniami,
/// bo biblioteka sama ich nie ma (sprawdzone osobną próbą):
/// <list type="bullet">
/// <item><see cref="FtpsGuard"/>: tylko sieć lokalna, TLS obowiązkowy (AUTH TLS przed logowaniem, PROT P przed przesyłaniem),
/// opóźnienie i blokada adresu po złych hasłach, dziennik.</item>
/// <item><see cref="JailFileSystem"/>: nic poza udostępnionym folderem (biblioteka przepuszczała <c>C:</c>), bez dowiązań,
/// tryb tylko do odczytu.</item>
/// </list>
/// </summary>
public sealed class FtpsShareServer : IAsyncDisposable
{
    public const int PassiveFirst = 50000, PassiveLast = 50100;
    /// <summary>Wszystkie połączenia i z jednego adresu.</summary>
    const int MaxConnections = 32, MaxPerAddress = MaxConnections / 2;

    readonly SharedFolder _share;
    readonly string? _password;
    readonly X509Certificate2 _cert;
    ServiceProvider? _services;
    IFtpServerHost? _host;
    IFtpServer? _server;

    public ShareLog Log { get; }
    public LoginGuard Guard { get; } = new();

    /// <param name="password">Hasło logowania (z magazynu); przy logowaniu gościa nieużywane.</param>
    public FtpsShareServer(SharedFolder share, string? password, X509Certificate2 cert, ShareLog? log = null)
    {
        _share = share.Clone();
        _password = password;
        _cert = cert;
        Log = log ?? new ShareLog();
    }

    public bool IsRunning => _host != null;
    public int ActiveConnections => (int)(_server?.Statistics.ActiveConnections ?? 0);

    /// <summary>Uruchamia serwer na wszystkich kartach (0.0.0.0), port z udostępnienia. Zajęty port = <see cref="ShareException"/>.</summary>
    public async Task StartAsync(IPAddress? bind = null)
    {
        if (_host != null) return;
        var root = Path.GetFullPath(_share.Path);
        if (!Directory.Exists(root)) throw new ShareException(L.T($"Folder nie istnieje: {root}"));
        if (_share.Login == ShareLogin.Password && (string.IsNullOrEmpty(_share.User) || string.IsNullOrEmpty(_password)))
            throw new ShareException(L.T("Brak użytkownika albo hasła udostępnienia."));
        int port = _share.EffectivePort;
        bind ??= IPAddress.Any;
        EnsurePortFree(bind, port);

        var services = new ServiceCollection();
        services.AddLogging(b => b.AddProvider(new ShareLogProvider(Log)));
        services.Configure<DotNetFileSystemOptions>(o => { o.RootPath = root; o.AllowNonEmptyDirectoryDelete = false; });
        services.Configure<FtpServerOptions>(o => { o.ServerAddress = bind.ToString(); o.Port = port; o.MaxActiveConnections = MaxConnections; });
        services.Configure<SimplePasvOptions>(o => { o.PasvMinPort = PassiveFirst; o.PasvMaxPort = PassiveLast; });
        services.Configure<AuthTlsOptions>(o => o.ServerCertificate = _cert);
        services.Configure<FtpConnectionOptions>(o => o.DefaultEncoding = new UTF8Encoding(false)); // bez BOM - inaczej znak na początku listingu
        services.AddSingleton<IMembershipProvider>(new ShareMembership(_share, _password));
        services.AddFtpServer(b => b.UseDotNetFileSystem().UseSingleRoot());
        services.AddSingleton<IFtpCatalogLoader, PlainCatalogLoader>();
        services.AddSingleton<DotNetFileSystemProvider>();
        services.AddSingleton<IFileSystemClassFactory>(sp => new JailFactory(sp.GetRequiredService<DotNetFileSystemProvider>(), !_share.Writable));
        services.AddSingleton<IFtpCommandMiddleware>(new FtpsGuard(Log, Guard, !_share.Writable));

        _services = services.BuildServiceProvider();
        _server = _services.GetRequiredService<IFtpServer>();
        var limit = new AddressLimit(MaxPerAddress, Log);
        _server.ConfigureConnection += (_, e) => Admit(limit, e.Connection);
        _host = _services.GetRequiredService<IFtpServerHost>();
        try
        {
            await _host.StartAsync(CancellationToken.None).ConfigureAwait(false);
            // Nasłuch startuje w tle - czekamy, aż gniazdo naprawdę przyjmuje połączenia.
            for (int i = 0; i < 50 && !_server.Ready; i++) await Task.Delay(40).ConfigureAwait(false);
            if (!_server.Ready) throw new ShareException(L.T($"Serwer FTPS nie wystartował na porcie {port}."));
        }
        catch
        {
            await StopAsync().ConfigureAwait(false);
            throw;
        }
        Log.Add(ShareEventKind.Started, null, L.T($"Uruchomiono FTPS na porcie {port}."));
    }

    /// <summary>Biblioteka ma tylko limit ogólny - połączenie ponad limit adresu od razu zamykamy.</summary>
    static void Admit(AddressLimit limit, IFtpConnection connection)
    {
        if ((connection.Features.Get<IConnectionFeature>()?.RemoteEndPoint as IPEndPoint)?.Address is not { } ip) return;
        if (limit.TryEnter(ip))
        {
            connection.Closed += (_, _) => limit.Leave(ip);
            return;
        }
        var writer = connection.Features.Get<IServerCommandFeature>()!.ServerCommandWriter;
        writer.TryWrite(new SendResponseServerCommand(new FtpResponse(421, "Too many connections from your address."))); // i18n: bez tłumaczenia
        writer.TryWrite(new CloseConnectionServerCommand());
    }

    public async Task StopAsync()
    {
        var host = _host;
        _host = null;
        _server = null;
        if (host != null)
        {
            try { await host.StopAsync(CancellationToken.None).ConfigureAwait(false); } catch { }
            Log.Add(ShareEventKind.Stopped, null, L.T("Zatrzymano."));
        }
        if (_services != null) { await _services.DisposeAsync().ConfigureAwait(false); _services = null; }
    }

    public ValueTask DisposeAsync() => new(StopAsync());

    /// <summary>Sprawdza port przed startem: biblioteka zgłasza zajęty port tylko w tle (serwer „działa”, ale nie słucha).</summary>
    internal static void EnsurePortFree(IPAddress bind, int port)
    {
        try
        {
            var probe = new TcpListener(bind, port);
            probe.Start();
            probe.Stop();
        }
        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.AddressAlreadyInUse)
        {
            throw new ShareException(L.T($"Port {port} jest zajęty przez inny program. Wybierz inny port."));
        }
        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.AccessDenied)
        {
            throw new ShareException(L.T($"Brak dostępu do portu {port} (porty poniżej 1024 wymagają administratora albo są zarezerwowane). Wybierz inny port."));
        }
    }
}

public class ShareException(string message) : Exception(message);

/// <summary>
/// Katalog tłumaczeń biblioteki bez kultur: domyślny tworzy <c>CultureInfo("en")</c> w konstruktorze statycznym,
/// co przy niezmiennej kulturze (Linux bez libicu) wywraca każde połączenie. Odpowiedzi serwera i tak są po angielsku.
/// </summary>
sealed class PlainCatalogLoader : IFtpCatalogLoader
{
    public ICatalog DefaultCatalog { get; } = new Catalog(CultureInfo.InvariantCulture);
    public CultureInfo DefaultLanguage => CultureInfo.InvariantCulture;
    public IReadOnlyCollection<string> GetSupportedLanguages() => Array.Empty<string>();
    public Task<ICatalog> LoadAsync(CultureInfo language, CancellationToken cancellationToken = default) => Task.FromResult(DefaultCatalog);
}

/// <summary>Ostrzeżenia i błędy biblioteki serwera do dziennika udostępnienia (inaczej giną po cichu w wątkach w tle).</summary>
sealed class ShareLogProvider(ShareLog log) : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) => new Logger(log, categoryName);
    public void Dispose() { }

    sealed class Logger(ShareLog log, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => level >= LogLevel.Warning || Verbose;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? ex, Func<TState, Exception?, string> format)
        {
            if (!IsEnabled(level)) return;
            var text = format(state, ex);
            if (ex != null) text += " - " + ex.GetType().Name + ": " + ex.Message;
            if (Verbose) Console.Error.WriteLine($"[{level}] {category}: {text}");
            if (level >= LogLevel.Warning) log.Add(ShareEventKind.Error, null, text);
        }
    }

    /// <summary>Diagnostyka: wszystkie komunikaty biblioteki na stderr (zmienna EXPLORER3000_SHARE_TRACE=1).</summary>
    static readonly bool Verbose = Environment.GetEnvironmentVariable("EXPLORER3000_SHARE_TRACE") == "1";
}

/// <summary>Logowanie do udostępnienia: jeden użytkownik z hasłem albo gość (anonymous / ftp, dowolne hasło).</summary>
sealed class ShareMembership(SharedFolder share, string? password) : IMembershipProvider
{
    public Task<MemberValidationResult> ValidateUserAsync(string username, string pass)
    {
        if (share.Login == ShareLogin.Guest)
        {
            if (username is "anonymous" or "ftp")
                return Task.FromResult(new MemberValidationResult(MemberValidationStatus.Anonymous, Principal("anonymous")));
            return Task.FromResult(new MemberValidationResult(MemberValidationStatus.InvalidLogin));
        }
        // Nazwa bez rozróżniania wielkości liter (telefon lubi zaczynać od wielkiej), hasło dokładnie.
        bool ok = string.Equals(username, share.User, StringComparison.OrdinalIgnoreCase) & SharePasswords.Matches(password, pass);
        return Task.FromResult(ok
            ? new MemberValidationResult(MemberValidationStatus.AuthenticatedUser, Principal(share.User))
            : new MemberValidationResult(MemberValidationStatus.InvalidLogin));
    }

    static ClaimsPrincipal Principal(string name) =>
        new(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, name) }, "explorer3000"));
}

/// <summary>
/// Pośrednik poleceń: sieć lokalna, TLS obowiązkowy, blokada po złych hasłach, tryb tylko do odczytu, tryb aktywny tylko
/// na adres klienta, dziennik.
/// </summary>
sealed class FtpsGuard(ShareLog log, LoginGuard guard, bool readOnly) : IFtpCommandMiddleware
{
    sealed class State { public bool Auth, Prot, Seen; public string? User; }
    static readonly ConditionalWeakTable<IFtpConnection, State> States = new();

    static readonly HashSet<string> Login = new(StringComparer.OrdinalIgnoreCase) { "USER", "PASS", "ACCT" };
    static readonly HashSet<string> Data = new(StringComparer.OrdinalIgnoreCase) { "LIST", "NLST", "MLSD", "RETR", "STOR", "STOU", "APPE" };
    static readonly HashSet<string> Logged = new(StringComparer.OrdinalIgnoreCase) { "RETR", "STOR", "STOU", "APPE", "DELE", "RMD", "MKD", "RNTO" };
    static readonly HashSet<string> Writes = new(StringComparer.OrdinalIgnoreCase)
        { "STOR", "STOU", "APPE", "DELE", "RMD", "XRMD", "MKD", "XMKD", "RNFR", "RNTO", "MFMT", "MFCT", "MFF" };

    public async Task InvokeAsync(FtpExecutionContext context, FtpCommandExecutionDelegate next)
    {
        var conn = context.Connection;
        var st = States.GetOrCreateValue(conn);
        var ip = (conn.Features.Get<IConnectionFeature>()?.RemoteEndPoint as IPEndPoint)?.Address;
        var name = context.Command.Name;

        if (!LanFilter.IsLocal(ip))
        {
            if (!st.Seen) log.Add(ShareEventKind.Rejected, ip, L.T("Odrzucono połączenie spoza sieci lokalnej."));
            st.Seen = true;
            await Close(context, 421, "Only local network clients are allowed.");
            return;
        }
        if (!st.Seen)
        {
            st.Seen = true;
            // Zablokowany adres: w dzienniku odrzucenie zamiast „Połączenie.”. Rozłączenie dopiero przy logowaniu (niżej):
            // po TLS klient dostaje odpowiedź 421 z powodem, a nie mylące „serwer nie obsługuje TLS”.
            if (ip != null && guard.IsBlocked(ip))
                log.Add(ShareEventKind.Rejected, ip, L.T("Odrzucono połączenie: adres zablokowany po nieudanych logowaniach."));
            else
                log.Add(ShareEventKind.Connected, ip, L.T("Połączenie."));
        }
        if (ip != null && Login.Contains(name) && guard.IsBlocked(ip))
        {
            await Close(context, 421, "Too many failed logins. Try again later.");
            return;
        }
        var arg = context.Command.Argument.Trim();
        bool site = name.Equals("SITE", StringComparison.OrdinalIgnoreCase);
        bool Sub(string command) => site && arg.StartsWith(command, StringComparison.OrdinalIgnoreCase);

        if (Login.Contains(name) && !st.Auth) { await Reply(context, 530, "TLS required: use AUTH TLS first."); return; }
        if ((Data.Contains(name) || Sub("BLST")) && !st.Prot) { await Reply(context, 521, "Data connection must be protected: use PROT P."); return; } // i18n: bez tłumaczenia
        // Biblioteka odrzuca zapis dopiero w systemie plików, po „150” - i zrywa wtedy całe połączenie.
        if (readOnly && (Writes.Contains(name) || Sub("CHMOD") || Sub("UTIME"))) { await Reply(context, 550, "Read-only share."); return; } // i18n: bez tłumaczenia
        // Na REIN biblioteka wywraca się wyjątkiem.
        if (name.Equals("REIN", StringComparison.OrdinalIgnoreCase)) { await Reply(context, 502, "Command not implemented."); return; } // i18n: bez tłumaczenia
        // Tryb aktywny tylko na adres klienta: inaczej serwer łączy się, z czym klient każe (FTP bounce).
        if ((name.Equals("PORT", StringComparison.OrdinalIgnoreCase) || name.Equals("EPRT", StringComparison.OrdinalIgnoreCase))
            && !SameHost(ActiveAddress(name, arg), ip))
        {
            await Reply(context, 501, "The data address must be the client address."); // i18n: bez tłumaczenia
            return;
        }
        if (name.Equals("USER", StringComparison.OrdinalIgnoreCase)) st.User = context.Command.Argument;

        await next(context);

        // Stan TLS tylko po poleceniach, które biblioteka przyjmuje: na inne AUTH odpowiada 504 i kanał zostaje jawny,
        // a PROT przed AUTH odrzuca i dane dalej szłyby jawnie.
        if (name.Equals("AUTH", StringComparison.OrdinalIgnoreCase))
        {
            if (arg.Equals("TLS", StringComparison.OrdinalIgnoreCase) || arg.Equals("SSL", StringComparison.OrdinalIgnoreCase)) st.Auth = true;
            st.Prot = false;
        }
        else if (name.Equals("PROT", StringComparison.OrdinalIgnoreCase))
            st.Prot = st.Auth && arg.Equals("P", StringComparison.OrdinalIgnoreCase);
        else if (name.Equals("PASS", StringComparison.OrdinalIgnoreCase) && ip != null)
        {
            bool ok = conn.Features.Get<IAuthorizationInformationFeature>()?.FtpUser?.Identity?.IsAuthenticated == true;
            if (ok)
            {
                guard.Succeeded(ip);
                log.Add(ShareEventKind.LoggedIn, ip, L.T($"Zalogowano: {st.User}"));
            }
            else
            {
                var (delay, blocked) = guard.Failed(ip);
                log.Add(ShareEventKind.LoginFailed, ip, L.T($"Nieudane logowanie: {st.User}"));
                if (blocked) log.Add(ShareEventKind.Blocked, ip, L.T($"Adres zablokowany na {(int)LoginGuard.BlockTime.TotalMinutes} min po zbyt wielu nieudanych logowaniach."));
                await Task.Delay(delay);
            }
        }
        else if (Logged.Contains(name))
        {
            log.Add(ShareEventKind.Transfer, ip, $"{name} {context.Command.Argument}");
        }
    }

    /// <summary>Adres z PORT („h1,h2,h3,h4,p1,p2”) albo EPRT („|1|adres|port|”); null = nie da się odczytać.</summary>
    static IPAddress? ActiveAddress(string command, string arg)
    {
        if (command.Equals("PORT", StringComparison.OrdinalIgnoreCase))
        {
            var n = arg.Split(',', StringSplitOptions.TrimEntries);
            return n.Length == 6 && n.All(x => byte.TryParse(x, out _)) ? new IPAddress(n.Take(4).Select(byte.Parse).ToArray()) : null;
        }
        var parts = arg.Length > 0 ? arg.Split(arg[0]) : Array.Empty<string>();
        return parts.Length >= 4 && IPAddress.TryParse(parts[2], out var a) ? a : null;
    }

    static bool SameHost(IPAddress? a, IPAddress? b) =>
        a != null && b != null && (a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a).Equals(b.IsIPv4MappedToIPv6 ? b.MapToIPv4() : b);

    static Task Reply(FtpContext c, int code, string msg) =>
        c.ServerCommandWriter.WriteAsync(new SendResponseServerCommand(new FtpResponse(code, msg)), c.Connection.CancellationToken).AsTask();

    static async Task Close(FtpContext c, int code, string msg)
    {
        await Reply(c, code, msg);
        await c.ServerCommandWriter.WriteAsync(new CloseConnectionServerCommand(), c.Connection.CancellationToken);
    }
}

sealed class JailFactory(DotNetFileSystemProvider inner, bool readOnly) : IFileSystemClassFactory
{
    public async Task<IUnixFileSystem> Create(IAccountInformation a) =>
        new JailFileSystem((DotNetFileSystem)await inner.Create(a).ConfigureAwait(false), readOnly);
}

/// <summary>
/// System plików serwera ograniczony do udostępnionego folderu: odrzuca nazwy z <c>/ \</c> (na Windows też <c>:</c>) i <c>.</c> / <c>..</c>,
/// sprawdza pełną ścieżkę każdego wpisu, ukrywa dowiązania i junction (mogłyby prowadzić poza folder) oraz potoki
/// i urządzenia, niczego nie tworzy pod nazwą już zajętą, w trybie tylko do odczytu blokuje każdy zapis.
/// </summary>
sealed class JailFileSystem : IUnixFileSystem
{
    readonly DotNetFileSystem _fs;
    readonly bool _ro;
    readonly string _root;

    public JailFileSystem(DotNetFileSystem fs, bool readOnly)
    {
        _fs = fs;
        _ro = readOnly;
        _root = Path.GetFullPath(((DotNetDirectoryEntry)fs.Root).DirectoryInfo.FullName).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
    }

    public bool SupportsAppend => !_ro && _fs.SupportsAppend;
    public bool SupportsNonEmptyDirectoryDelete => false;
    public StringComparer FileSystemEntryComparer => _fs.FileSystemEntryComparer;
    public IUnixDirectoryEntry Root => _fs.Root;

    internal static bool BadName(string? n) => BadName(n, OperatingSystem.IsWindows());

    /// <summary>
    /// Dwukropek to na Windows dysk i strumień pliku (na Linuksie zwykły znak, np. „12:30”); kropkę i spację na końcu
    /// Windows obcina („.. ” to „..”).
    /// </summary>
    internal static bool BadName(string? n, bool windows) =>
        string.IsNullOrEmpty(n) || n == "." || n == ".." || n.IndexOfAny(new[] { '/', '\\', '\0' }) >= 0
        || windows && (n.Contains(':') || n.EndsWith('.') || n.EndsWith(' '));

    bool Inside(IUnixFileSystemEntry? e)
    {
        FileSystemInfo? info = e switch
        {
            DotNetDirectoryEntry d => d.DirectoryInfo,
            DotNetFileEntry f => f.FileInfo,
            _ => null,
        };
        if (info == null) return false;
        try
        {
            if (info.LinkTarget != null) return false;
            if (info is FileInfo && ShareJail.Special(info.FullName)) return false;
            var full = Path.GetFullPath(info.FullName).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return full.StartsWith(_root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    void Write()
    {
        if (_ro) throw new UnauthorizedAccessException("Read-only share.");
    }

    static void Name(string n)
    {
        if (BadName(n)) throw new UnauthorizedAccessException("Invalid name.");
    }

    void In(IUnixFileSystemEntry e)
    {
        if (!Inside(e)) throw new UnauthorizedAccessException("Outside the shared folder.");
    }

    public async Task<IReadOnlyList<IUnixFileSystemEntry>> GetEntriesAsync(IUnixDirectoryEntry dir, CancellationToken ct)
    {
        if (!Inside(dir)) return Array.Empty<IUnixFileSystemEntry>();
        return (await _fs.GetEntriesAsync(dir, ct).ConfigureAwait(false)).Where(Inside).ToList();
    }

    public async Task<IUnixFileSystemEntry?> GetEntryByNameAsync(IUnixDirectoryEntry dir, string name, CancellationToken ct)
    {
        if (BadName(name) || !Inside(dir)) return null;
        var e = await _fs.GetEntryByNameAsync(dir, name, ct).ConfigureAwait(false);
        return Inside(e) ? e : null;
    }

    static string Full(IUnixDirectoryEntry dir, string name) => Path.Combine(((DotNetDirectoryEntry)dir).DirectoryInfo.FullName, name);

    static FubarDev.FtpServer.FileSystem.Error.FileNameNotAllowedException Taken() => new("The name is already in use.");

    /// <summary>
    /// Ścieżka nowego wpisu - tylko gdy nic pod nią nie ma. Biblioteka pyta najpierw o wpis o tej nazwie, a dowiązania
    /// są dla niej niewidoczne: „nowy” plik poszedłby za dowiązaniem poza udostępniony folder.
    /// </summary>
    static string Free(IUnixDirectoryEntry dir, string name)
    {
        var full = Full(dir, name);
        if (File.Exists(full) || Directory.Exists(full) || new FileInfo(full).LinkTarget != null) throw Taken();
        return full;
    }

    public Task<IUnixFileSystemEntry> MoveAsync(IUnixDirectoryEntry parent, IUnixFileSystemEntry source, IUnixDirectoryEntry target, string fileName, CancellationToken ct)
    {
        Write(); Name(fileName); In(source); In(target);
        if (new FileInfo(Full(target, fileName)).LinkTarget != null) throw Taken();
        return _fs.MoveAsync(parent, source, target, fileName, ct);
    }

    public Task UnlinkAsync(IUnixFileSystemEntry entry, CancellationToken ct)
    {
        Write(); In(entry);
        if (entry is IUnixDirectoryEntry { IsRoot: true }) throw new UnauthorizedAccessException("Cannot delete the shared folder.");
        return _fs.UnlinkAsync(entry, ct);
    }

    public Task<IUnixDirectoryEntry> CreateDirectoryAsync(IUnixDirectoryEntry dir, string name, CancellationToken ct)
    {
        Write(); Name(name); In(dir);
        Free(dir, name);
        return _fs.CreateDirectoryAsync(dir, name, ct);
    }

    public Task<Stream> OpenReadAsync(IUnixFileEntry f, long start, CancellationToken ct)
    {
        In(f);
        return _fs.OpenReadAsync(f, start, ct);
    }

    public Task<IBackgroundTransfer?> AppendAsync(IUnixFileEntry f, long? start, Stream data, CancellationToken ct)
    {
        Write(); In(f);
        return _fs.AppendAsync(f, start, data, ct);
    }

    public async Task<IBackgroundTransfer?> CreateAsync(IUnixDirectoryEntry dir, string name, Stream data, CancellationToken ct)
    {
        Write(); Name(name); In(dir);
        // Sami, nie przez bibliotekę (FileInfo.Create idzie za dowiązaniem): CreateNew nie otworzy niczego, co już jest.
        await using var file = new FileStream(Free(dir, name), FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        await data.CopyToAsync(file, 81920, ct).ConfigureAwait(false);
        return null;
    }

    public Task<IBackgroundTransfer?> ReplaceAsync(IUnixFileEntry f, Stream data, CancellationToken ct)
    {
        Write(); In(f);
        return _fs.ReplaceAsync(f, data, ct);
    }

    public Task<IUnixFileSystemEntry> SetMacTimeAsync(IUnixFileSystemEntry e, DateTimeOffset? m, DateTimeOffset? a, DateTimeOffset? c, CancellationToken ct)
    {
        Write(); In(e);
        return _fs.SetMacTimeAsync(e, m, a, c, ct);
    }
}
