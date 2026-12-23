using System.Text;
using Explorer3000.Services.Portal;
using Tmds.DBus.Protocol;

namespace Explorer3000.Linux.Services.Portal;

/// <summary>Co zrobiło okno wyboru: wynik albo prośba o okno systemowe (przycisk albo błąd okna).</summary>
public sealed record ChooserOutcome(ChooserResult? Result, bool UseSystemDialog)
{
    public static ChooserOutcome Done(ChooserResult r) => new(r, false);
    public static readonly ChooserOutcome SystemDialog = new(null, true);
}

/// <summary>Okno wyboru pliku. <paramref name="closeRequested"/> = program zamknął zapytanie (Request.Close).</summary>
public interface IChooserUi
{
    Task<ChooserOutcome> ShowAsync(FileChooserRequest request, CancellationToken closeRequested);
}

/// <summary>
/// Backend <c>org.freedesktop.impl.portal.FileChooser</c> na szynie sesji (Tmds.DBus.Protocol, które dociąga Avalonia).
/// Klasa nie zna Avalonii: okno dostarcza <see cref="IChooserUi"/>, więc ten sam kod da się sprawdzić bez ekranu.
/// <list type="bullet">
/// <item>Obiekt <c>/org/freedesktop/portal/desktop</c>: OpenFile / SaveFile / SaveFiles, Properties (pusto), Introspect, Ping.</item>
/// <item>Na czas okna obiekt Request pod ścieżką <c>handle</c> z metodą Close (zamyka okno).</item>
/// <item>„Okno systemowe”: to samo wywołanie idzie do <c>org.freedesktop.impl.portal.desktop.gtk</c>, a jego odpowiedź
/// wraca bez zmian (Close też jest przekazywane).</item>
/// </list>
/// Każdy błąd kończy się odpowiedzią 2 (program może wtedy pokazać własne okno, np. Chrome), nigdy wyjątkiem na szynie.
/// </summary>
public sealed class PortalService : IPathMethodHandler
{
    public const string GtkBusName = "org.freedesktop.impl.portal.desktop.gtk";
    const string RequestInterface = "org.freedesktop.impl.portal.Request";

    readonly IChooserUi _ui;
    readonly Func<bool> _forceSystemDialog;
    readonly Action<string> _log;
    DBusConnection _conn = null!;
    string _busName = PortalFiles.BusName;
    int _active;
    long _lastActivityTicks = DateTime.UtcNow.Ticks;
    bool? _gtkAvailable;

    PortalService(IChooserUi ui, Func<bool> forceSystemDialog, Action<string> log)
    {
        _ui = ui;
        _forceSystemDialog = forceSystemDialog;
        _log = log;
    }

    public string Path => PortalFiles.ObjectPath;
    public bool HandlesChildPaths => false;

    /// <summary>Okna otwarte w tej chwili (do wyłączenia procesu po bezczynności).</summary>
    public int ActiveRequests => Volatile.Read(ref _active);
    public DateTime LastActivityUtc => new(Interlocked.Read(ref _lastActivityTicks), DateTimeKind.Utc);
    public DBusConnection Connection => _conn;

    /// <summary>
    /// Łączy z szyną, rejestruje obiekt i zajmuje nazwę. Null, gdy nazwę ma już inny proces (wtedy kończymy).
    /// Wołane przed startem interfejsu: xdp przy swoim starcie synchronicznie pyta o właściwości backendu.
    /// </summary>
    public static async Task<PortalService?> StartAsync(IChooserUi ui, Func<bool> forceSystemDialog, Action<string> log, string? address = null, string busName = PortalFiles.BusName)
    {
        var service = new PortalService(ui, forceSystemDialog, log);
        var conn = new DBusConnection(address ?? DBusAddress.Session ?? throw new InvalidOperationException(L.T("Brak DBUS_SESSION_BUS_ADDRESS.")));
        await conn.ConnectAsync();
        service._conn = conn;
        service._busName = busName;
        conn.AddMethodHandler(service);
        if (!await conn.TryRequestNameAsync(busName, RequestNameOptions.None))
        {
            log(L.T($"Nazwa {busName} jest już zajęta - kończę."));
            conn.Dispose();
            return null;
        }
        log(L.T($"Backend gotowy: {busName}"));
        return service;
    }

    public async Task StopAsync()
    {
        try { await _conn.ReleaseNameAsync(_busName); } catch { }
        _conn.Dispose();
    }

    public ValueTask HandleMethodAsync(MethodContext context)
    {
        var request = context.Request;
        var iface = request.InterfaceIsSet ? request.InterfaceAsString : null;
        var member = request.MemberAsString ?? "";
        try
        {
            if (context.IsDBusIntrospectRequest)
            {
                context.ReplyIntrospectXml(new[] { IntrospectionXml }, (IList<string>)Array.Empty<string>());
                return default;
            }
            if (iface == "org.freedesktop.DBus.Properties")
            {
                ReplyProperties(context, member);
                return default;
            }
            if (iface == "org.freedesktop.DBus.Peer" && member == "Ping")
            {
                ReplyEmpty(context);
                return default;
            }
            if (iface is null or PortalFiles.Interface && request.SignatureAsString == "osssa{sv}" &&
                member is "OpenFile" or "SaveFile" or "SaveFiles")
            {
                var mode = member switch { "SaveFile" => ChooserMode.Save, "SaveFiles" => ChooserMode.SaveFiles, _ => ChooserMode.Open };
                var reader = request.GetBodyReader();
                var handle = reader.ReadObjectPathAsString();
                var appId = reader.ReadString();
                var parent = reader.ReadString();
                var title = reader.ReadString();
                var options = DbusValues.ReadOptions(ref reader);
                // Okno trwa długo: odpowiadamy później, a szyna obsługuje w tym czasie inne wywołania (np. Close).
                context.DisposesAsynchronously = true;
                _ = Task.Run(() => HandleChooserAsync(context, member, mode, handle, appId, parent, title, options));
                return default;
            }
            context.ReplyUnknownMethodError();
        }
        catch (Exception ex)
        {
            _log(L.T($"Błąd obsługi wywołania: {ex.Message}"));
            if (!context.ReplySent && !context.DisposesAsynchronously) context.ReplyError("org.freedesktop.DBus.Error.InvalidArgs", L.T("Nieprawidłowe argumenty."));
        }
        return default;
    }

    async Task HandleChooserAsync(MethodContext context, string method, ChooserMode mode, string handle, string appId, string parent, string title, Dictionary<string, DbusVariant> options)
    {
        Interlocked.Increment(ref _active);
        Touch();
        using var close = new CancellationTokenSource();
        bool forwarding = false;
        var requestObject = new RequestObject(handle, () =>
        {
            _log("Request.Close");
            try { close.Cancel(); } catch (ObjectDisposedException) { }
            if (Volatile.Read(ref forwarding)) _ = ForwardCloseAsync(handle);
        });
        bool registered = false;
        try
        {
            _conn.AddMethodHandler(requestObject);
            registered = true;
        }
        catch (Exception ex)
        {
            _log(L.T($"Nie zarejestrowano obiektu Request {handle}: {ex.Message}"));
        }

        try
        {
            (uint Response, Dictionary<string, DbusVariant>? Raw, ChooserResult? Own) reply;
            if (_forceSystemDialog() && await GtkAvailableAsync())
            {
                Volatile.Write(ref forwarding, true);
                var f = await ForwardAsync(method, handle, appId, parent, title, options);
                reply = (f.Response, f.Results, null);
            }
            else
            {
                var plain = new Dictionary<string, object?>(StringComparer.Ordinal);
                foreach (var (k, v) in options) plain[k] = DbusValues.ToPlain(v);
                var request = FileChooserRequest.Parse(mode, appId, parent, title, plain);
                foreach (var warning in request.Warnings) _log(L.T($"Pominięta opcja {warning}"));

                ChooserOutcome outcome;
                try
                {
                    outcome = await _ui.ShowAsync(request, close.Token);
                }
                catch (Exception ex)
                {
                    _log(L.T($"Okno wyboru nie zadziałało: {ex}"));
                    outcome = ChooserOutcome.SystemDialog;
                }

                if (outcome.UseSystemDialog && !close.IsCancellationRequested && await GtkAvailableAsync())
                {
                    Volatile.Write(ref forwarding, true);
                    var f = await ForwardAsync(method, handle, appId, parent, title, options);
                    reply = (f.Response, f.Results, null);
                }
                else
                {
                    reply = (0, null, close.IsCancellationRequested ? ChooserResult.Cancel : outcome.Result ?? (outcome.UseSystemDialog ? ChooserResult.Failed : ChooserResult.Cancel));
                }
            }

            SendReply(context, reply.Own, reply.Response, reply.Raw);
            _log(L.T($"{method}: odpowiedź {(reply.Own?.Response ?? reply.Response)}"));
        }
        catch (Exception ex)
        {
            _log(L.T($"{method} zakończone błędem: {ex}"));
            TryReplyFailure(context);
        }
        finally
        {
            if (registered)
            {
                try { _conn.RemoveMethodHandler(handle); } catch { }
            }
            context.Dispose();
            Interlocked.Decrement(ref _active);
            Touch();
        }
    }

    void Touch() => Interlocked.Exchange(ref _lastActivityTicks, DateTime.UtcNow.Ticks);

    /// <summary>Odpowiedź <c>ua{sv}</c>: własny wynik albo surowe wyniki z backendu gtk (przekazane bez zmian).</summary>
    static void SendReply(MethodContext context, ChooserResult? own, uint response, Dictionary<string, DbusVariant>? raw)
    {
        var w = context.CreateReplyWriter("ua{sv}");
        try
        {
            if (own != null)
            {
                DbusValues.WriteResult(ref w, own);
            }
            else
            {
                w.WriteUInt32(response);
                DbusValues.WriteOptions(ref w, raw ?? new Dictionary<string, DbusVariant>());
            }
            context.Reply(w.CreateMessage());
        }
        finally
        {
            w.Dispose();
        }
    }

    static void TryReplyFailure(MethodContext context)
    {
        try
        {
            if (!context.ReplySent) SendReply(context, ChooserResult.Failed, 0, null);
        }
        catch { }
    }

    static MessageBuffer BuildForward(DBusConnection conn, string method, string handle, string appId, string parent, string title, Dictionary<string, DbusVariant> options)
    {
        var w = conn.GetMessageWriter();
        try
        {
            w.WriteMethodCallHeader(GtkBusName, PortalFiles.ObjectPath, PortalFiles.Interface, method, "osssa{sv}", MessageFlags.None);
            w.WriteObjectPath(handle);
            w.WriteString(appId);
            w.WriteString(parent);
            w.WriteString(title);
            DbusValues.WriteOptions(ref w, options);
            return w.CreateMessage();
        }
        finally
        {
            w.Dispose();
        }
    }

    static MessageBuffer BuildClose(DBusConnection conn, string handle)
    {
        var w = conn.GetMessageWriter();
        try
        {
            w.WriteMethodCallHeader(GtkBusName, handle, RequestInterface, "Close", null, MessageFlags.None);
            return w.CreateMessage();
        }
        finally
        {
            w.Dispose();
        }
    }

    // ------------------------------------------------------------------ okno systemowe (gtk)

    /// <summary>Czy na szynie da się uruchomić backend gtk (xdg-desktop-portal-gtk).</summary>
    public async Task<bool> GtkAvailableAsync()
    {
        if (_gtkAvailable is bool known) return known;
        try
        {
            var names = await _conn.ListActivatableServicesAsync();
            var running = await _conn.ListServicesAsync();
            _gtkAvailable = names.Contains(GtkBusName) || running.Contains(GtkBusName);
        }
        catch
        {
            _gtkAvailable = false;
        }
        return _gtkAvailable.Value;
    }

    async Task<(uint Response, Dictionary<string, DbusVariant> Results)> ForwardAsync(string method, string handle, string appId, string parent, string title, Dictionary<string, DbusVariant> options)
    {
        _log(L.T($"{method}: przekazuję do okna systemowego (gtk)"));
        var message = BuildForward(_conn, method, handle, appId, parent, title, options);
        return await _conn.CallMethodAsync(message, static (Message m, object? _) =>
        {
            var r = m.GetBodyReader();
            var response = r.ReadUInt32();
            var results = DbusValues.ReadOptions(ref r);
            return (response, results);
        }, null);
    }

    async Task ForwardCloseAsync(string handle)
    {
        try
        {
            await _conn.CallMethodAsync(BuildClose(_conn, handle));
        }
        catch (Exception ex)
        {
            _log(L.T($"Close dla gtk: {ex.Message}"));
        }
    }

    // ------------------------------------------------------------------ Properties, Introspect

    static void ReplyProperties(MethodContext context, string member)
    {
        if (member == "GetAll")
        {
            var w = context.CreateReplyWriter("a{sv}");
            try
            {
                var d = w.WriteDictionaryStart();
                w.WriteDictionaryEnd(d);
                context.Reply(w.CreateMessage());
            }
            finally
            {
                w.Dispose();
            }
            return;
        }
        if (member == "Get")
        {
            context.ReplyError("org.freedesktop.DBus.Error.UnknownProperty", L.T("Brak takiej właściwości."));
            return;
        }
        if (member == "Set")
        {
            context.ReplyError("org.freedesktop.DBus.Error.PropertyReadOnly", L.T("Właściwości są tylko do odczytu."));
            return;
        }
        context.ReplyUnknownMethodError();
    }

    static void ReplyEmpty(MethodContext context)
    {
        var w = context.CreateReplyWriter(null);
        try { context.Reply(w.CreateMessage()); }
        finally { w.Dispose(); }
    }

    static readonly ReadOnlyMemory<byte> IntrospectionXml = Encoding.UTF8.GetBytes("""
        <interface name="org.freedesktop.impl.portal.FileChooser">
          <method name="OpenFile">
            <arg type="o" name="handle" direction="in"/>
            <arg type="s" name="app_id" direction="in"/>
            <arg type="s" name="parent_window" direction="in"/>
            <arg type="s" name="title" direction="in"/>
            <arg type="a{sv}" name="options" direction="in"/>
            <arg type="u" name="response" direction="out"/>
            <arg type="a{sv}" name="results" direction="out"/>
          </method>
          <method name="SaveFile">
            <arg type="o" name="handle" direction="in"/>
            <arg type="s" name="app_id" direction="in"/>
            <arg type="s" name="parent_window" direction="in"/>
            <arg type="s" name="title" direction="in"/>
            <arg type="a{sv}" name="options" direction="in"/>
            <arg type="u" name="response" direction="out"/>
            <arg type="a{sv}" name="results" direction="out"/>
          </method>
          <method name="SaveFiles">
            <arg type="o" name="handle" direction="in"/>
            <arg type="s" name="app_id" direction="in"/>
            <arg type="s" name="parent_window" direction="in"/>
            <arg type="s" name="title" direction="in"/>
            <arg type="a{sv}" name="options" direction="in"/>
            <arg type="u" name="response" direction="out"/>
            <arg type="a{sv}" name="results" direction="out"/>
          </method>
        </interface>
        """);

    /// <summary>Obiekt <c>org.freedesktop.impl.portal.Request</c> pod ścieżką <c>handle</c>: Close zamyka okno.</summary>
    sealed class RequestObject : IPathMethodHandler
    {
        readonly Action _onClose;

        public RequestObject(string path, Action onClose)
        {
            Path = path;
            _onClose = onClose;
        }

        public string Path { get; }
        public bool HandlesChildPaths => false;

        public ValueTask HandleMethodAsync(MethodContext context)
        {
            // Wyjątek z obsługi zrywa połączenie z szyną (Tmds), więc nic nie może stąd wylecieć.
            try
            {
                var r = context.Request;
                if (context.IsDBusIntrospectRequest)
                {
                    context.ReplyIntrospectXml(new[] { Xml }, (IList<string>)Array.Empty<string>());
                    return default;
                }
                if ((!r.InterfaceIsSet || r.InterfaceAsString == RequestInterface) && r.MemberAsString == "Close")
                {
                    try { _onClose(); } catch { }
                    ReplyEmpty(context);
                    return default;
                }
                context.ReplyUnknownMethodError();
            }
            catch
            {
                try { if (!context.ReplySent) context.ReplyError("org.freedesktop.DBus.Error.Failed", L.T("Błąd.")); } catch { }
            }
            return default;
        }

        static readonly ReadOnlyMemory<byte> Xml = Encoding.UTF8.GetBytes(
            "<interface name=\"org.freedesktop.impl.portal.Request\"><method name=\"Close\"/></interface>");
    }
}
