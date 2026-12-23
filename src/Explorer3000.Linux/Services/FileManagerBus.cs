using System.Text;
using Explorer3000.Models;
using Explorer3000.Services;
using Tmds.DBus.Protocol;

namespace Explorer3000.Linux.Services;

/// <summary>
/// <c>org.freedesktop.FileManager1</c> na szynie sesji: „Pokaż w folderze” z przeglądarek (Chrome, Vivaldi, Firefox)
/// i innych programów woła <c>ShowItems</c> z adresem pliku, a my otwieramy jego folder z zaznaczonym plikiem.
/// <para>
/// Nazwę zajmuje główny proces programu, tylko gdy Explorer3000 jest domyślnym menedżerem plików. Prośba o nazwę
/// z <c>ReplaceExisting</c> czeka w kolejce, gdy obecny właściciel (np. Nemo) nie pozwala jej przejąć - nazwa przejdzie
/// do nas, gdy tamten program się zamknie. Dolphin nie pozwala: otwarty, gdy Explorer3000 się zamykał, trzyma nazwę do
/// zamknięcia wszystkich swoich okien. Dlatego przy ponownym uruchomieniu (aktualizacja, zmiana języka) nowy proces
/// przejmuje nazwę wprost od starego (<see cref="TakeOver"/>), a gdy trzyma ją ktoś inny, program mówi, kto
/// (<see cref="HeldByAsync"/>). Gdy Explorer3000 nie działa, uruchamia go D-Bus z pliku aktywacji
/// (<see cref="ActivationFile"/>, flaga <see cref="ActivationFlag"/>).
/// </para>
/// </summary>
public sealed class FileManagerBus : IPathMethodHandler, IDisposable
{
    public const string BusName = "org.freedesktop.FileManager1";
    public const string ObjectPath = "/org/freedesktop/FileManager1";
    const string Interface = "org.freedesktop.FileManager1";

    /// <summary>Start przez D-Bus (plik aktywacji): jak start w tle, okno pokaże wywołanie ShowItems.</summary>
    public const string ActivationFlag = "--filemanager1";

    /// <summary>Znacznik w pliku aktywacji: usuwamy tylko własny plik.</summary>
    const string Marker = "# Explorer3000";

    /// <summary>Nowy proces po ponownym uruchomieniu: przejmij nazwę od starego, zanim się zamknie.</summary>
    public const string TakeOverFlag = "--przejmij-filemanager1";

    Action<string>? _show;
    readonly List<string> _early = [];
    readonly Action<string> _log;
    DBusConnection? _conn;

    FileManagerBus(Action<string>? show, Action<string> log)
    {
        _show = show;
        _log = log;
    }

    public string Path => ObjectPath;
    public bool HandlesChildPaths => false;

    /// <param name="show">Ścieżka do pokazania (plik: jego folder z zaznaczeniem; folder: ten folder). Wołane z wątku szyny.</param>
    public static async Task<FileManagerBus?> StartAsync(Action<string>? show, Action<string> log)
    {
        var address = DBusAddress.Session;
        if (string.IsNullOrEmpty(address)) return null;
        var bus = new FileManagerBus(show, log);
        var conn = new DBusConnection(address);
        try
        {
            await conn.ConnectAsync();
            conn.AddMethodHandler(bus);
            await conn.QueueNameRequestAsync(BusName, RequestNameOptions.ReplaceExisting,
                onAcquired: (name, _) => log($"{name}: przejęta"), // i18n: bez tłumaczenia - dziennik techniczny
                onLost: null, // bez AllowReplacement nikt nam jej nie odbierze (Tmds nie przyjmuje wtedy onLost)
                actionState: null, emitOnCapturedContext: false);
            bus._conn = conn;
            return bus;
        }
        catch
        {
            conn.Dispose();
            throw;
        }
    }

    static FileManagerBus? _takenOver;

    /// <summary>
    /// Na początku nowego procesu, gdy stary jeszcze działa i czeka z zamknięciem (<see cref="HandOver"/>). Prośby, które
    /// przyjdą przed otwarciem okna, czekają na <see cref="Adopt"/>.
    /// </summary>
    public static void TakeOver()
    {
        try
        {
            var start = Task.Run(() => StartAsync(null, _ => { }));
            if (start.Wait(TimeSpan.FromSeconds(3))) _takenOver = start.Result;
        }
        catch { } // brak szyny: jak przy zwykłym starcie, później
    }

    /// <summary>Usługa przejęta na początku procesu (raz) albo null.</summary>
    public static FileManagerBus? Adopt(Action<string> show)
    {
        var bus = Interlocked.Exchange(ref _takenOver, null);
        bus?.ShowWith(show);
        return bus;
    }

    void ShowWith(Action<string> show)
    {
        string[] waiting;
        lock (_early)
        {
            _show = show;
            waiting = [.. _early];
            _early.Clear();
        }
        foreach (var path in waiting) show(path);
    }

    void Show(string path)
    {
        lock (_early)
        {
            if (_show == null)
            {
                _early.Add(path);
                return;
            }
        }
        _show(path);
    }

    /// <summary>
    /// Stary proces tuż przed końcem: pozwala przejąć nazwę następcy i czeka, aż to zrobi. Puszczona zwyczajnie
    /// poszłaby do programu, który stoi w kolejce (Dolphin), a on już by jej nie oddał.
    /// </summary>
    public void HandOver(TimeSpan limit)
    {
        try
        {
            Task.Run(async () =>
            {
                using var end = new CancellationTokenSource(limit);
                if (await OwnerAsync() != _conn?.UniqueName) return;
                await CallAsync("RequestName", BusName, (uint)(RequestNameOptions.AllowReplacement | RequestNameOptions.ReplaceExisting));
                while (!end.IsCancellationRequested && await OwnerAsync() == _conn?.UniqueName) await Task.Delay(30);
            }).Wait(limit + TimeSpan.FromSeconds(1));
        }
        catch { } // zamykamy się tak czy inaczej
    }

    /// <summary>Program, który trzyma nazwę zamiast nas (nazwa procesu, np. <c>dolphin</c>), albo null.</summary>
    public async Task<string?> HeldByAsync()
    {
        try
        {
            return await HolderPidAsync() is { } pid && (await File.ReadAllTextAsync($"/proc/{pid}/comm")).Trim() is { Length: > 0 } name ? name : null;
        }
        catch { return null; } // tamten program właśnie się skończył
    }

    /// <summary>
    /// <c>dolphin --daemon</c>: usługa bez okna, którą uruchomiła szyna, zanim Explorer3000 został domyślnym menedżerem.
    /// Robi tylko to jedno i sama się nie kończy, więc trzymałaby nazwę do wylogowania. Okien Dolphina nie ruszamy.
    /// </summary>
    public async Task StopIdleDolphinAsync()
    {
        try
        {
            if (await HolderPidAsync() is not { } pid) return;
            var args = (await File.ReadAllTextAsync($"/proc/{pid}/cmdline")).TrimEnd('\0').Split('\0');
            if (args is [var program, "--daemon"] && System.IO.Path.GetFileName(program) == "dolphin") kill(pid, 15 /* SIGTERM */);
        }
        catch { } // właśnie się skończył
    }

    [System.Runtime.InteropServices.DllImport("libc")]
    static extern int kill(int pid, int sig);

    async Task<int?> HolderPidAsync()
    {
        if (await OwnerAsync() is not { } owner || owner == _conn?.UniqueName) return null;
        return (int)await CallAsync("GetConnectionUnixProcessID", owner, null, static (Message m, object? _) => m.GetBodyReader().ReadUInt32());
    }

    async Task<string?> OwnerAsync()
    {
        try { return await CallAsync("GetNameOwner", BusName, null, static (Message m, object? _) => m.GetBodyReader().ReadString()); }
        catch (DBusErrorReplyException) { return null; } // nikt jej nie ma
    }

    Task CallAsync(string member, string text, uint flags) => CallAsync(member, text, flags, static (Message m, object? _) => m.GetBodyReader().ReadUInt32());

    /// <summary>Wywołanie samej szyny (<c>org.freedesktop.DBus</c>).</summary>
    Task<T> CallAsync<T>(string member, string text, uint? flags, MessageValueReader<T> read)
    {
        var conn = _conn ?? throw new ObjectDisposedException(nameof(FileManagerBus));
        var w = conn.GetMessageWriter();
        try
        {
            w.WriteMethodCallHeader("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", member, flags == null ? "s" : "su", MessageFlags.None);
            w.WriteString(text);
            if (flags is { } f) w.WriteUInt32(f);
            return conn.CallMethodAsync(w.CreateMessage(), read);
        }
        finally { w.Dispose(); }
    }

    public void Dispose()
    {
        var conn = _conn;
        _conn = null;
        if (conn == null) return;
        try { _ = conn.ReleaseNameAsync(BusName); } catch { }
        conn.Dispose();
    }

    public ValueTask HandleMethodAsync(MethodContext context)
    {
        // Wyjątek z obsługi zrywa połączenie z szyną (Tmds), więc nic nie może stąd wylecieć.
        try
        {
            var request = context.Request;
            var iface = request.InterfaceIsSet ? request.InterfaceAsString : null;
            var member = request.MemberAsString ?? "";
            if (context.IsDBusIntrospectRequest)
            {
                context.ReplyIntrospectXml(new[] { IntrospectionXml }, (IList<string>)Array.Empty<string>());
                return default;
            }
            if (iface == "org.freedesktop.DBus.Peer" && member == "Ping")
            {
                ReplyEmpty(context);
                return default;
            }
            if (iface is null or Interface && request.SignatureAsString == "ass" &&
                member is "ShowItems" or "ShowFolders" or "ShowItemProperties")
            {
                var reader = request.GetBodyReader();
                var uris = reader.ReadArrayOfString();
                _log($"{member} {string.Join(" ", uris)}"); // i18n: bez tłumaczenia - dziennik techniczny
                ReplyEmpty(context);
                // Jedno okno, jeden panel: pokazujemy pierwszy element (przeglądarki wskazują jeden plik).
                if (uris.Select(ToLocalPath).FirstOrDefault(p => p != null) is { } path) Show(path);
                return default;
            }
            context.ReplyUnknownMethodError();
        }
        catch (Exception ex)
        {
            _log("FileManager1: " + ex.Message);
            try { if (!context.ReplySent && !context.NoReplyExpected) context.ReplyError("org.freedesktop.DBus.Error.Failed", ex.Message); } catch { }
        }
        return default;
    }

    /// <summary>Adres <c>file://</c> (albo zwykła ścieżka) → ścieżka lokalna; inne adresy (sftp:, smb:) - null.</summary>
    public static string? ToLocalPath(string uri)
    {
        if (string.IsNullOrWhiteSpace(uri)) return null;
        if (uri.StartsWith('/')) return uri;
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var u) || !u.IsFile) return null;
        var path = u.LocalPath;
        return path.Length > 1 ? path.TrimEnd('/') : path;
    }

    static void ReplyEmpty(MethodContext context)
    {
        if (context.NoReplyExpected) return;
        var w = context.CreateReplyWriter(null);
        try { context.Reply(w.CreateMessage()); }
        finally { w.Dispose(); }
    }

    // ------------------------------------------------------------------ plik aktywacji D-Bus

    /// <summary>Plik aktywacji w katalogu użytkownika: ma pierwszeństwo przed plikami innych menedżerów w /usr/share.</summary>
    public static string ActivationFile => System.IO.Path.Combine(
        Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } d ? d : System.IO.Path.Combine(KnownPaths.Profile, ".local/share"),
        "dbus-1/services", BusName + ".service");

    static string ActivationText(string exe) =>
        // i18n: bez tłumaczenia - plik usługi D-Bus
        $"""
        [D-BUS Service]
        {Marker}: "Pokaż w folderze" z innych programów otwiera Explorer3000 (usuwany, gdy Explorer3000 przestaje być domyślnym menedżerem plików)
        Name={BusName}
        Exec={ExecQuoting.Shell(exe)} {ActivationFlag}

        """;

    /// <summary>Tworzy albo poprawia plik aktywacji (ścieżka programu mogła się zmienić). Cudzego pliku nie rusza.</summary>
    public static void EnsureActivationFile()
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe)) return;
        var file = ActivationFile;
        var text = ActivationText(exe);
        if (File.Exists(file))
        {
            var current = File.ReadAllText(file);
            if (current == text || !current.Contains(Marker)) return;
        }
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text, new UTF8Encoding(false));
        ReloadServices();
    }

    /// <summary>Usuwa plik aktywacji, jeśli jest nasz.</summary>
    public static void RemoveActivationFile()
    {
        var file = ActivationFile;
        if (!File.Exists(file) || !File.ReadAllText(file).Contains(Marker)) return;
        File.Delete(file);
        ReloadServices();
    }

    /// <summary>
    /// Szyna sama zauważa zmiany tylko w folderach, które były przy logowaniu. Bez tego świeżo włączony Explorer3000 nie
    /// uruchamiał się na „Pokaż w folderze” do następnego zalogowania.
    /// </summary>
    static void ReloadServices()
    {
        try
        {
            Task.Run(async () =>
            {
                if (DBusAddress.Session is not { Length: > 0 } address) return;
                using var conn = new DBusConnection(address);
                await conn.ConnectAsync();
                await conn.CallMethodAsync(ReloadConfig(conn));
            }).Wait(2000);
        }
        catch { } // zadziała od następnego zalogowania

        static MessageBuffer ReloadConfig(DBusConnection conn)
        {
            var w = conn.GetMessageWriter();
            try
            {
                w.WriteMethodCallHeader("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "ReloadConfig", null, MessageFlags.None);
                return w.CreateMessage();
            }
            finally { w.Dispose(); }
        }
    }

    static readonly ReadOnlyMemory<byte> IntrospectionXml = Encoding.UTF8.GetBytes("""
        <interface name="org.freedesktop.FileManager1">
          <method name="ShowFolders">
            <arg type="as" name="URIs" direction="in"/>
            <arg type="s" name="StartupId" direction="in"/>
          </method>
          <method name="ShowItems">
            <arg type="as" name="URIs" direction="in"/>
            <arg type="s" name="StartupId" direction="in"/>
          </method>
          <method name="ShowItemProperties">
            <arg type="as" name="URIs" direction="in"/>
            <arg type="s" name="StartupId" direction="in"/>
          </method>
        </interface>
        """);
}
