using System.Text;
using Explorer3000.Linux.Services.Portal;
using Explorer3000.Services;
using Tmds.DBus.Protocol;

namespace Explorer3000.Linux.Services;

/// <summary>Napęd: czy da się wyłączyć jego zasilanie i jakie nośniki przyjmuje (czytnik kart, napęd płyt).</summary>
public sealed record UdisksDrive(bool CanPowerOff, IReadOnlyList<string> Media);

/// <summary>
/// udisks przez D-Bus (szyna systemowa): sygnały o podłączonych dyskach i to, czego <c>udisksctl</c> nie powie bez
/// terminala, czyli otwarcie LUKS kluczem z systemu. Zwykłe montowanie zostaje w <see cref="Drives"/>.
/// </summary>
public static class Udisks
{
    const string Service = "org.freedesktop.UDisks2", Root = "/org/freedesktop/UDisks2";
    const string ObjectManager = "org.freedesktop.DBus.ObjectManager";
    const string Block = Service + ".Block", Encrypted = Service + ".Encrypted", Filesystem = Service + ".Filesystem", Drive = Service + ".Drive";

    /// <summary>Połączenie z szyną systemową albo null, gdy jej nie ma.</summary>
    static async Task<DBusConnection?> ConnectAsync()
    {
        if (DBusAddress.System is not { Length: > 0 } address) return null;
        var conn = new DBusConnection(address);
        try
        {
            await conn.ConnectAsync();
            return conn;
        }
        catch
        {
            conn.Dispose();
            throw;
        }
    }

    // ------------------------------------------------------------------ podłączanie i odłączanie

    /// <summary>
    /// Nasłuch podłączanych dysków. <paramref name="appeared"/> dostaje klucz dysku i jego urządzenia,
    /// <paramref name="gone"/> klucz dysku, który odłączono. Wołane z wątku szyny, po kolei. Null: brak szyny systemowej.
    /// </summary>
    public static async Task<IDisposable?> WatchAsync(Action<string, Func<IReadOnlyList<string>>> appeared, Action<string> gone)
    {
        if (await ConnectAsync() is not { } conn) return null;
        try
        {
            var arrivals = new DriveArrivals();
            // Sygnał sprzed odczytu listy: dysk jest już na tej liście, więc nie jest nowy.
            bool ready = false;
            var rule = new MatchRule { Type = MessageType.Signal, Sender = Service, Path = Root, Interface = ObjectManager, Member = "InterfacesAdded" };
            await conn.AddMatchAsync(rule, static (Message m, object? _) =>
            {
                var r = m.GetBodyReader();
                return (Path: r.ReadObjectPathAsString(), Interfaces: Plain(DbusValues.Read(ref r, "a{sa{sv}}")));
            }, (Notification<(string Path, Dictionary<object, object?> Interfaces)> n) =>
            {
                if (!n.HasValue) return; // koniec połączenia
                string? key;
                lock (arrivals)
                {
                    if (!ready) return;
                    var (path, interfaces) = n.Value;
                    key = arrivals.Added(path, BlockOf(interfaces), interfaces.ContainsKey(Filesystem) || interfaces.ContainsKey(Encrypted), DateTime.UtcNow);
                }
                if (key != null) appeared(key, () => { lock (arrivals) return arrivals.Devices(key); });
            }, emitOnCapturedContext: false, ObserverFlags.None, null);
            rule.Member = "InterfacesRemoved";
            await conn.AddMatchAsync(rule, static (Message m, object? _) =>
            {
                var r = m.GetBodyReader();
                return (Path: r.ReadObjectPathAsString(), Interfaces: r.ReadArrayOfString());
            }, (Notification<(string Path, string[] Interfaces)> n) =>
            {
                if (!n.HasValue) return;
                string? key = null;
                lock (arrivals)
                {
                    var (path, interfaces) = n.Value;
                    if (interfaces.Contains(Block)) key = arrivals.Removed(path, wholeBlock: true);
                    else if (interfaces.Contains(Filesystem) || interfaces.Contains(Encrypted)) arrivals.Removed(path, wholeBlock: false);
                }
                if (key != null) gone(key);
            }, emitOnCapturedContext: false, ObserverFlags.None, null);
            var connected = await ObjectsAsync(conn);
            lock (arrivals)
            {
                foreach (var path in connected.Keys) arrivals.AlreadyConnected((string)path);
                ready = true;
            }
            return conn;
        }
        catch
        {
            conn.Dispose();
            throw;
        }
    }

    static UdisksBlock? BlockOf(Dictionary<object, object?> interfaces)
    {
        if (interfaces.GetValueOrDefault(Block) is not Dictionary<object, object?> p) return null;
        bool cleartext = p.GetValueOrDefault("CryptoBackingDevice") is string and not "/";
        return new UdisksBlock(Text(p.GetValueOrDefault("Device")), p.GetValueOrDefault("Drive") as string ?? "/",
            Internal: cleartext || p.GetValueOrDefault("HintSystem") is not false || p.GetValueOrDefault("HintIgnore") is true);
    }

    // ------------------------------------------------------------------ LUKS

    /// <summary>
    /// Otwiera LUKS kluczem, który zna system: plikiem z wpisu tego dysku w <c>/etc/crypttab</c>. Klucz czyta sam udisks
    /// (puste hasło w <c>Unlock</c>), program go nie widzi. Tak samo robi <c>udisksctl unlock</c>. False, gdy system nie
    /// ma klucza do tego dysku i trzeba podać hasło; nieudane otwarcie to wyjątek <see cref="DBusErrorReplyException"/>.
    /// </summary>
    public static async Task<bool> UnlockWithSystemKeyAsync(string device)
    {
        DBusConnection? conn = null;
        Dictionary<object, object?> objects;
        try
        {
            conn = await ConnectAsync();
            if (conn == null) return false;
            objects = await ObjectsAsync(conn);
        }
        catch (DBusExceptionBase)
        {
            conn?.Dispose();
            return false; // bez udisks: powód powie udisksctl w terminalu
        }
        using var _ = conn;
        foreach (var (path, value) in objects)
        {
            if (value is not Dictionary<object, object?> interfaces || !interfaces.ContainsKey(Encrypted)
                || interfaces.GetValueOrDefault(Block) is not Dictionary<object, object?> block || Text(block.GetValueOrDefault("Device")) != device) continue;
            if (!HasKeyFile(block.GetValueOrDefault("Configuration"))) return false;
            await conn.CallMethodAsync(Unlock(conn, (string)path));
            return true;
        }
        return false;

        static MessageBuffer Unlock(DBusConnection conn, string path)
        {
            var w = conn.GetMessageWriter();
            try
            {
                w.WriteMethodCallHeader(Service, path, Encrypted, "Unlock", "sa{sv}", MessageFlags.None);
                w.WriteString("");
                w.WriteDictionaryEnd(w.WriteDictionaryStart());
                return w.CreateMessage();
            }
            finally { w.Dispose(); }
        }
    }

    /// <summary>Wpis crypttab z plikiem klucza. Bez ścieżki albo z /dev (np. /dev/urandom) udisks klucza nie użyje.</summary>
    static bool HasKeyFile(object? configuration) =>
        configuration is object?[] entries && entries.Any(e =>
            e is object?[] and ["crypttab", Dictionary<object, object?> details]
            && Text(details.GetValueOrDefault("passphrase-path")) is { Length: > 0 } file && !file.StartsWith("/dev", StringComparison.Ordinal));

    // ------------------------------------------------------------------ obrazy dysków

    /// <summary>
    /// Podłączony obraz sam się odłączy, gdy nikt go już nie używa: po odmontowaniu, także z Dolphina. Ustawiane po
    /// zamontowaniu, bo wcześniej system odłączyłby go od razu.
    /// </summary>
    public static async Task ReleaseLoopWhenUnusedAsync(string loop)
    {
        try
        {
            using var conn = await ConnectAsync();
            if (conn != null) await conn.CallMethodAsync(SetAutoclear(conn, Root + "/block_devices/" + Path.GetFileName(loop)));
        }
        catch (DBusExceptionBase ex) { ErrorLog.Write(ex, "udisks SetAutoclear"); } // obraz zostanie podłączony do restartu

        static MessageBuffer SetAutoclear(DBusConnection conn, string path)
        {
            var w = conn.GetMessageWriter();
            try
            {
                w.WriteMethodCallHeader(Service, path, Service + ".Loop", "SetAutoclear", "ba{sv}", MessageFlags.None);
                w.WriteBool(true);
                w.WriteDictionaryEnd(w.WriteDictionaryStart());
                return w.CreateMessage();
            }
            finally { w.Dispose(); }
        }
    }

    // ------------------------------------------------------------------ odłączanie

    /// <summary>Napęd urządzenia <paramref name="device"/> albo null, gdy udisks go nie zna (albo nie działa).</summary>
    public static async Task<UdisksDrive?> DriveOfAsync(string device)
    {
        try
        {
            using var conn = await ConnectAsync();
            if (conn == null) return null;
            var objects = await ObjectsAsync(conn);
            foreach (var value in objects.Values)
            {
                if (value is not Dictionary<object, object?> interfaces || interfaces.GetValueOrDefault(Block) is not Dictionary<object, object?> block
                    || Text(block.GetValueOrDefault("Device")) != device || block.GetValueOrDefault("Drive") is not string path) continue;
                if ((objects.GetValueOrDefault(path) as Dictionary<object, object?>)?.GetValueOrDefault(Drive) is not Dictionary<object, object?> drive) return null;
                var media = drive.GetValueOrDefault("MediaCompatibility") is IEnumerable<object?> list ? list.OfType<string>().ToList() : [];
                return new UdisksDrive(drive.GetValueOrDefault("CanPowerOff") is true, media);
            }
            return null;
        }
        catch (DBusExceptionBase) { return null; }
    }

    // ------------------------------------------------------------------ odczyt

    /// <summary>Wszystkie obiekty udisks: ścieżka → interfejs → właściwości. Uruchamia udisks, gdy jeszcze nie działa.</summary>
    static async Task<Dictionary<object, object?>> ObjectsAsync(DBusConnection conn)
    {
        return await conn.CallMethodAsync(Call(conn), static (Message m, object? _) =>
        {
            var r = m.GetBodyReader();
            return Plain(DbusValues.Read(ref r, "a{oa{sa{sv}}}"));
        });

        static MessageBuffer Call(DBusConnection conn)
        {
            var w = conn.GetMessageWriter();
            try
            {
                w.WriteMethodCallHeader(Service, Root, ObjectManager, "GetManagedObjects", null, MessageFlags.None);
                return w.CreateMessage();
            }
            finally { w.Dispose(); }
        }
    }

    static Dictionary<object, object?> Plain(object? value) => (Dictionary<object, object?>)DbusValues.ToPlain(value)!;

    /// <summary>Ścieżki przychodzą jako <c>ay</c> z zerem na końcu.</summary>
    static string Text(object? bytes) => bytes is byte[] b ? Encoding.UTF8.GetString(b).TrimEnd('\0') : "";
}
