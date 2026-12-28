using Tmds.DBus.Protocol;

namespace Explorer3000.Linux.Services;

/// <summary>
/// Powiadomienia pulpitu z przyciskami (<c>org.freedesktop.Notifications</c>). Kliknięcie przychodzi sygnałem do
/// połączenia, które pokazało powiadomienie, więc inaczej niż <see cref="DesktopNotify"/> potrzebuje działającego
/// programu. Plasma trzyma je też w historii, z działającymi przyciskami, dopóki połączenie jest otwarte.
/// </summary>
public sealed class ButtonNotifications : IDisposable
{
    const string Service = "org.freedesktop.Notifications", ObjectPath = "/org/freedesktop/Notifications";

    /// <summary>Domyślne kilka sekund to za mało, żeby zdążyć sięgnąć po mysz i kliknąć.</summary>
    const int ShownMs = 15_000;

    readonly DBusConnection _conn;
    readonly bool _markup;
    readonly Dictionary<uint, Action<string>> _clicked = [];

    ButtonNotifications(DBusConnection conn, bool markup)
    {
        _conn = conn;
        _markup = markup;
    }

    /// <summary>Null, gdy nie ma szyny sesji albo pulpit nie pokazuje przycisków.</summary>
    public static async Task<ButtonNotifications?> ConnectAsync()
    {
        if (DBusAddress.Session is not { Length: > 0 } address) return null;
        var conn = new DBusConnection(address);
        try
        {
            await conn.ConnectAsync();
            var features = await conn.CallMethodAsync(Call(conn, "GetCapabilities"), static (Message m, object? _) => m.GetBodyReader().ReadArrayOfString());
            if (features.Contains("actions"))
            {
                var bus = new ButtonNotifications(conn, features.Contains("body-markup"));
                var rule = new MatchRule { Type = MessageType.Signal, Sender = Service, Path = ObjectPath, Interface = Service, Member = "ActionInvoked" };
                await conn.AddMatchAsync(rule, static (Message m, object? _) =>
                {
                    var r = m.GetBodyReader();
                    return (Id: r.ReadUInt32(), Action: r.ReadString());
                }, (Notification<(uint Id, string Action)> n) => { if (n.HasValue) bus.Clicked(n.Value.Id, n.Value.Action); },
                    emitOnCapturedContext: false, ObserverFlags.None, null);
                return bus;
            }
        }
        catch (DBusExceptionBase) { } // nikt nie obsługuje powiadomień
        conn.Dispose();
        return null;
    }

    void Clicked(uint id, string action)
    {
        Action<string>? handler;
        lock (_clicked) _clicked.TryGetValue(id, out handler);
        handler?.Invoke(action); // cudze powiadomienia też dają ten sygnał
    }

    /// <param name="replaces">Numer powiadomienia do podmiany albo 0.</param>
    /// <param name="buttons">Klucz i napis; klucz <c>default</c> to kliknięcie w samo powiadomienie.</param>
    /// <param name="clicked">Dostaje klucz. Wołane z wątku szyny.</param>
    public async Task<uint> ShowAsync(uint replaces, string title, string body, string icon, IReadOnlyList<(string Key, string Label)> buttons, Action<string> clicked)
    {
        var id = await _conn.CallMethodAsync(Message(), static (Message m, object? _) => m.GetBodyReader().ReadUInt32());
        lock (_clicked) _clicked[id] = clicked;
        return id;

        MessageBuffer Message()
        {
            var w = _conn.GetMessageWriter();
            try
            {
                w.WriteMethodCallHeader(Service, ObjectPath, Service, "Notify", "susssasa{sv}i", MessageFlags.None);
                w.WriteString("Explorer3000");
                w.WriteUInt32(replaces);
                w.WriteString(icon);
                w.WriteString(title);
                w.WriteString(_markup ? Escape(body) : body);
                w.WriteArray(buttons.SelectMany(b => new[] { b.Key, b.Label }).ToArray());
                var hints = w.WriteDictionaryStart();
                w.WriteDictionaryEntryStart();
                w.WriteString("desktop-entry");
                w.WriteVariantString(DesktopNotify.DesktopEntry);
                w.WriteDictionaryEnd(hints);
                w.WriteInt32(ShownMs);
                return w.CreateMessage();
            }
            finally { w.Dispose(); }
        }
    }

    /// <summary>Tylko te trzy znaki: GNOME nie zna encji liczbowych i pokazałby „&#243;” zamiast „ó”.</summary>
    static string Escape(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    /// <summary>Chowa powiadomienie, także z historii. Już zamknięte: nic nie robi.</summary>
    public async Task CloseAsync(uint id)
    {
        lock (_clicked) _clicked.Remove(id);
        try { await _conn.CallMethodAsync(Call(_conn, "CloseNotification", id)); }
        catch (DBusExceptionBase) { }
    }

    static MessageBuffer Call(DBusConnection conn, string member, uint? id = null)
    {
        var w = conn.GetMessageWriter();
        try
        {
            w.WriteMethodCallHeader(Service, ObjectPath, Service, member, id == null ? null : "u", MessageFlags.None);
            if (id is { } value) w.WriteUInt32(value);
            return w.CreateMessage();
        }
        finally { w.Dispose(); }
    }

    public void Dispose() => _conn.Dispose();
}
