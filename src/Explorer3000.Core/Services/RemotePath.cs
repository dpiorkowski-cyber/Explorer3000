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
        $"{Scheme(c.Protocol)}://{Escape(c.User)}@{c.Host}:{c.Port}{InUri(Clean(path))}";

    /// <summary>
    /// Ścieżka wpisana przez człowieka (folder startowy, pole w oknie): „\” znaczy to samo co „/”, dalej jak
    /// <see cref="Clean"/>. Do nazw i ścieżek z serwera służy <see cref="Clean"/> - tam „\” jest częścią nazwy.
    /// </summary>
    public static string Normalize(string path) => Clean(path.Replace('\\', '/'));

    /// <summary>Ścieżka serwera: zawsze od /, bez podwójnych i końcowych ukośników (poza samym /), bez „.” i „..”.</summary>
    internal static string Clean(string path)
    {
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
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
        // „\” wpisane w adresie to ukośnik; zakodowane (%5C - tak zapisują je adresy z programu) zostaje w nazwie.
        parts = new Parts(proto, user, host, port, Clean(Uri.UnescapeDataString(path.Replace('\\', '/'))));
        return true;
    }

    /// <summary>
    /// Ścieżka serwera zapisana w adresie tak, żeby <see cref="TryParse"/> oddał ją bez zmian: nazwa z dosłownym
    /// „%20” nie zamienia się w spację (inny plik!), a „\” w nazwie w ukośnik.
    /// </summary>
    static string InUri(string path) =>
        System.Text.RegularExpressions.Regex.Replace(path, "%(?=[0-9A-Fa-f]{2})", "%25").Replace("\\", "%5C");

    /// <summary>Adres ścieżki serwera na tym samym połączeniu co <paramref name="uri"/>.</summary>
    public static string At(string uri, string serverPath)
    {
        if (!TryParse(uri, out var p)) throw new ArgumentException(L.T($"To nie jest adres zdalny: {uri}"));
        return p.Authority + InUri(Clean(serverPath));
    }

    /// <summary>Adres w jednej postaci (port jawnie, ścieżka znormalizowana); null, gdy to nie adres zdalny.</summary>
    public static string? Canonical(string uri) => TryParse(uri, out var p) ? p.Authority + InUri(p.Path) : null;

    /// <summary>Folder nadrzędny adresu zdalnego; null dla korzenia serwera.</summary>
    public static string? Parent(string uri)
    {
        if (!TryParse(uri, out var p) || p.Path == "/") return null;
        int i = p.Path.LastIndexOf('/');
        return p.Authority + (i <= 0 ? "/" : InUri(p.Path[..i]));
    }

    public static string Combine(string uri, string name)
    {
        if (!TryParse(uri, out var p)) throw new ArgumentException(L.T($"To nie jest adres zdalny: {uri}"));
        return p.Authority + InUri(Clean(p.Path.TrimEnd('/') + "/" + name));
    }

    /// <summary>Ostatni człon ścieżki; dla korzenia: host.</summary>
    public static string Name(string uri)
    {
        if (!TryParse(uri, out var p)) return uri;
        if (p.Path == "/") return p.Host;
        return p.Path[(p.Path.LastIndexOf('/') + 1)..];
    }

    /// <summary>
    /// Czy nazwa z serwera może być nazwą pliku na dysku bez zmian. „\” na Linuksie to zwykły znak, ale „..” między
    /// ukośnikami (w którąkolwiek stronę) odrzucamy wszędzie; na Windows także znaki i nazwy zakazane - „plik:strumień”,
    /// „CON”, kropka na końcu zapisałyby się gdzie indziej, niż wskazuje nazwa.
    /// </summary>
    public static bool IsSafeLocalName(string name)
    {
        if (name.Length == 0 || name is "." or ".." || name.Contains('/') || name.Contains('\0') || name.Split('\\').Contains("..")) return false;
        if (!OperatingSystem.IsWindows()) return true;
        if (name.Any(ch => ch < 32 || "<>:\"\\|?*".Contains(ch)) || name[^1] is '.' or ' ') return false;
        var stem = name.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
        return !(stem is "CON" or "PRN" or "AUX" or "NUL"
                 || stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && (char.IsAsciiDigit(stem[3]) || stem[3] is '¹' or '²' or '³'));
    }

    /// <summary>Nazwa pliku na dysku dla kopii z serwera (otwieranie, edycja): to, czego nie można zapisać, zastępuje „_”.</summary>
    public static string LocalName(string uri)
    {
        var name = Name(uri);
        if (IsSafeLocalName(name)) return name;
        var bad = OperatingSystem.IsWindows() ? "<>:\"/\\|?*" : "/\\";
        var clean = new string(name.Select(ch => ch < 32 || bad.Contains(ch) ? '_' : ch).ToArray()).TrimEnd('.', ' ');
        return IsSafeLocalName(clean) ? clean : "_" + clean;
    }

    /// <summary>Ścieżka na serwerze (część po hoście).</summary>
    public static string ServerPath(string uri) => TryParse(uri, out var p) ? p.Path : uri;

    /// <summary>Czy adres należy do tego połączenia (ten sam protokół, użytkownik, host i port).</summary>
    public static bool BelongsTo(string uri, RemoteConnection c) =>
        TryParse(uri, out var p) && p.Protocol == c.Protocol && p.Port == c.Port
        && string.Equals(p.Host, c.Host, StringComparison.OrdinalIgnoreCase) && p.User == c.User;
}
