using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Android.Services;

/// <summary>
/// Serwery widoczne na telefonie: sposoby „Pliki” hostów (SFTP, FTP, FTPS, WebDAV - połączenie zapisane w bazie) i udziały SMB
/// (sposób <see cref="HostMethodKind.Smb"/>, ten sam co na desktopie). Dla SMB połączenie powstaje w locie i nie trafia
/// do bazy: Id = Id sposobu (stałe - pula sesji i adresy paneli), udział i podfolder jako ścieżka startowa,
/// użytkownik pusty = gość. Hasło SMB w Keystore pod <see cref="RemoteConnection.CredentialTarget"/>.
/// </summary>
public static class PhoneServers
{
    /// <summary>Użytkownik w adresie udziału dostępnego bez logowania (adres panelu musi mieć użytkownika).</summary>
    public const string GuestUser = "guest";

    public static IEnumerable<(HostMethod Method, RemoteConnection Connection)> Of(HostEntry h)
    {
        foreach (var m in h.Methods)
        {
            if (m.Kind == HostMethodKind.Files && m.Connection != null) yield return (m, m.Connection);
            else if (m.Kind == HostMethodKind.Smb && !string.IsNullOrWhiteSpace(h.Address)) yield return (m, Smb(h, m));
        }
    }

    /// <summary>Nazwa serwera na liście i w nagłówku panelu: nazwa hosta, a bez niej nazwa połączenia albo user@adres.</summary>
    public static string NameOf(HostEntry h, RemoteConnection c) => string.IsNullOrWhiteSpace(h.Name) ? c.DisplayName : h.Name;

    /// <summary>Nazwa serwera dla połączenia (szuka hosta po Id połączenia; bez hosta - nazwa połączenia).</summary>
    public static string NameOf(HostsStore? store, RemoteConnection c)
    {
        foreach (var h in store?.Database.Hosts ?? [])
            foreach (var (_, x) in Of(h))
                if (x.Id == c.Id) return NameOf(h, c);
        return c.DisplayName;
    }

    /// <summary>Wszystkie połączenia (dla <see cref="Remote.Connections"/>; kopia - bezpieczna z wątku łączenia).</summary>
    public static IReadOnlyList<RemoteConnection> All(HostsStore store) =>
        store.Database.Hosts.SelectMany(h => Of(h).Select(x => x.Connection)).ToList();

    /// <summary>Udział i podfolder sposobu SMB bez ukośników na brzegach („dane/zdjęcia”).</summary>
    public static string Share(HostMethod m) => (m.Share ?? "").Replace('\\', '/').Trim('/');

    static RemoteConnection Smb(HostEntry h, HostMethod m)
    {
        var user = h.UserFor(m).Trim();
        var share = Share(m);
        return new RemoteConnection
        {
            Id = m.Id,
            Name = h.Name,
            Protocol = RemoteProtocol.Smb,
            Host = h.Address.Trim(),
            Port = m.Port ?? RemoteConnection.DefaultPort(RemoteProtocol.Smb, false),
            User = user.Length == 0 ? GuestUser : user,
            Auth = user.Length == 0 ? RemoteAuth.Anonymous : RemoteAuth.Password,
            StartPath = share.Length > 0 ? "/" + share : "",
        };
    }

    /// <summary>Opis pod nazwą na liście: „SFTP · user@host:22”, „SMB · user@host/udział”.</summary>
    public static string Describe(RemoteConnection c)
    {
        var who = c.Auth == RemoteAuth.Anonymous ? "" : c.User + "@";
        if (c.Protocol != RemoteProtocol.Smb) return $"{c.ProtocolName} · {who}{c.Host}:{c.Port}";
        var port = c.Port == RemoteConnection.DefaultPort(RemoteProtocol.Smb, false) ? "" : ":" + c.Port;
        return $"SMB · {who}{c.Host}{port}{c.StartPath}";
    }
}
