using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>
/// Ścieżki zdalne w panelach: <c>sftp://użytkownik@host:port/ścieżka/na/serwerze</c> (też ftp, ftps, davs = WebDAV
/// po HTTPS, dav = WebDAV po HTTP; dla WebDAV ścieżka to ścieżka adresu URL, odkodowana). Zwykłe funkcje
/// <see cref="Path"/> psują takie adresy (zamieniają / na \), więc dla nich jest ten zestaw.
/// Część po hoście to zawsze ścieżka bezwzględna z ukośnikami.
/// </summary>
public static class RemotePath
{
    public readonly record struct Parts(RemoteProtocol Protocol, string User, string Host, int Port, string Path)
    {
        /// <summary>Klucz połączenia (bez ścieżki): sftp://user@host:port</summary>
        public string Authority => $"{Scheme(Protocol)}://{Escape(User)}@{Host}:{Port}";
    }

    public static string Scheme(RemoteProtocol p) => p switch
    {
        RemoteProtocol.Ftp => "ftp",
        RemoteProtocol.Ftps => "ftps",
        RemoteProtocol.WebDav => "davs",
        RemoteProtocol.WebDavHttp => "dav",
        RemoteProtocol.Smb => "smb",
        _ => "sftp",
    };

    /// <summary>Protokół ze schematu adresu (sftp, ftp, ftps, davs, dav); null - nieznany.</summary>
    public static RemoteProtocol? FromScheme(string scheme) => scheme.ToLowerInvariant() switch
    {
        "sftp" => RemoteProtocol.Sftp,
        "ftp" => RemoteProtocol.Ftp,
        "ftps" => RemoteProtocol.Ftps,
        "davs" => RemoteProtocol.WebDav,
        "dav" => RemoteProtocol.WebDavHttp,
        "smb" when SmbClient => RemoteProtocol.Smb,
        _ => null,
    };

    /// <summary>
    /// <c>smb://użytkownik@host:445/udział/ścieżka</c> jest adresem panelu tylko na Androidzie (własny klient SMB).
    /// Na Linuksie <c>smb://serwer/udział</c> to adres gvfs (folder systemu) - tam ten schemat musi zostać „lokalny”.
    /// </summary>
    static readonly bool SmbClient = OperatingSystem.IsAndroid();

    /// <summary>
    /// Na pasku stanu panelu z folderem serwera: „Zalogowano jako użytkownik@host (SFTP)” - przy kilku kontach
    /// na jednym serwerze adres w polu ścieżki bywa ucięty. Null dla folderów na dysku.
    /// </summary>
    public static string? LoginInfo(string? uri)
    {
        if (!TryParse(uri, out var p)) return null;
        var proto = RemoteConnection.ProtocolNameOf(p.Protocol);
        return L.T($"Zalogowano jako {p.User}@{p.Host} ({proto})");
    }

    public static bool IsRemote(string? path) =>
        path != null && (path.StartsWith("sftp://", StringComparison.OrdinalIgnoreCase)
                         || path.StartsWith("ftp://", StringComparison.OrdinalIgnoreCase)
                         || path.StartsWith("ftps://", StringComparison.OrdinalIgnoreCase)
                         || path.StartsWith("davs://", StringComparison.OrdinalIgnoreCase)
                         || path.StartsWith("dav://", StringComparison.OrdinalIgnoreCase)
                         || SmbClient && path.StartsWith("smb://", StringComparison.OrdinalIgnoreCase));

    static string Escape(string user) => Uri.EscapeDataString(user);

    public static string Format(RemoteConnection c, string path) =>
        $"{Scheme(c.Protocol)}://{Escape(c.User)}@{c.Host}:{c.Port}{Normalize(path)}";

    /// <summary>Ścieżka serwera: zawsze od /, bez podwójnych i końcowych ukośników (poza samym /).</summary>
    public static string Normalize(string path)
    {
        var parts = path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        var stack = new List<string>();
        foreach (var p in parts)
        {
            if (p == ".") continue;
            if (p == "..") { if (stack.Count > 0) stack.RemoveAt(stack.Count - 1); continue; }
            stack.Add(p);
        }
        return "/" + string.Join('/', stack);
    }

    public static bool TryParse(string? uri, out Parts parts)
    {
        parts = default;
        if (!IsRemote(uri)) return false;
        int schemeEnd = uri!.IndexOf("://", StringComparison.Ordinal);
        var scheme = uri[..schemeEnd].ToLowerInvariant();
        var rest = uri[(schemeEnd + 3)..];
        int slash = rest.IndexOf('/');
        var authority = slash < 0 ? rest : rest[..slash];
        var path = slash < 0 ? "/" : rest[slash..];
        int at = authority.LastIndexOf('@');
        if (at <= 0) return false;
        var user = Uri.UnescapeDataString(authority[..at]);
        var hostPort = authority[(at + 1)..];
        var proto = FromScheme(scheme) ?? RemoteProtocol.Sftp;
        int port = RemoteConnection.DefaultPort(proto, false);
        string host = hostPort;
        // [IPv6]:port albo host:port
        if (hostPort.StartsWith('['))
        {
            int close = hostPort.IndexOf(']');
            if (close < 0) return false;
            host = hostPort[1..close];
            if (close + 1 < hostPort.Length && hostPort[close + 1] == ':' && !int.TryParse(hostPort[(close + 2)..], out port)) return false;
        }
        else
        {
            int colon = hostPort.LastIndexOf(':');
            if (colon >= 0)
            {
                if (!int.TryParse(hostPort[(colon + 1)..], out port)) return false;
                host = hostPort[..colon];
            }
        }
        if (host.Length == 0 || port is <= 0 or > 65535) return false;
        parts = new Parts(proto, user, host, port, Normalize(Uri.UnescapeDataString(path)));
        return true;
    }

    /// <summary>Adres w jednej postaci (port jawnie, ścieżka znormalizowana); null, gdy to nie adres zdalny.</summary>
    public static string? Canonical(string uri) => TryParse(uri, out var p) ? p.Authority + p.Path : null;

    /// <summary>Folder nadrzędny adresu zdalnego; null dla korzenia serwera.</summary>
    public static string? Parent(string uri)
    {
        if (!TryParse(uri, out var p) || p.Path == "/") return null;
        int i = p.Path.LastIndexOf('/');
        return p.Authority + (i <= 0 ? "/" : p.Path[..i]);
    }

    public static string Combine(string uri, string name)
    {
        if (!TryParse(uri, out var p)) throw new ArgumentException(L.T($"To nie jest adres zdalny: {uri}"));
        return p.Authority + Normalize(p.Path.TrimEnd('/') + "/" + name);
    }

    /// <summary>Ostatni człon ścieżki; dla korzenia: host.</summary>
    public static string Name(string uri)
    {
        if (!TryParse(uri, out var p)) return uri;
        if (p.Path == "/") return p.Host;
        return p.Path[(p.Path.LastIndexOf('/') + 1)..];
    }

    /// <summary>Ścieżka na serwerze (część po hoście).</summary>
    public static string ServerPath(string uri) => TryParse(uri, out var p) ? p.Path : uri;

    /// <summary>Czy adres należy do tego połączenia (ten sam protokół, użytkownik, host i port).</summary>
    public static bool BelongsTo(string uri, RemoteConnection c) =>
        TryParse(uri, out var p) && p.Protocol == c.Protocol && p.Port == c.Port
        && string.Equals(p.Host, c.Host, StringComparison.OrdinalIgnoreCase) && p.User == c.User;
}
