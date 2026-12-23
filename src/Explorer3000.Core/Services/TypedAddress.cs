namespace Explorer3000.Services;

/// <summary>
/// Adresy wpisane albo wklejone w pasek adresu, których system plików nie rozumie wprost: udziały SMB w postaci
/// innego systemu (<c>smb://serwer/udział</c> na Windows, <c>\\serwer\udział</c> na Linuksie), <c>file://</c>
/// i adresy serwerów bez użytkownika (np. skopiowany adres udostępnienia FTPS <c>ftps://192.168.1.10:2121</c>),
/// adresy WWW serwerów WebDAV (<c>https://…</c> → <c>davs://…</c>).
/// </summary>
public static class TypedAddress
{
    /// <summary>
    /// <c>smb://serwer/udział/pod/folder</c> albo <c>\\serwer\udział\pod\folder</c> → (<c>smb://serwer/udział</c>,
    /// <c>pod/folder</c>). Bez udziału: (<c>smb://serwer</c>, ""). Nazwy w adresie smb:// są odkodowane (%20 → spacja),
    /// użytkownik (<c>smb://jan@serwer/…</c>) zostaje w adresie udziału.
    /// </summary>
    public static bool TryParseSmb(string? text, out string shareUri, out string subPath)
    {
        shareUri = "";
        subPath = "";
        var t = text?.Trim().Trim('"') ?? "";
        string rest;
        bool url = t.StartsWith("smb://", StringComparison.OrdinalIgnoreCase);
        if (url) rest = t[6..].Replace('\\', '/');
        else if (t.StartsWith(@"\\", StringComparison.Ordinal) || t.StartsWith("//", StringComparison.Ordinal)) rest = t[2..].Replace('\\', '/');
        else return false;
        // W postaci \\serwer\udział „%20” to część nazwy, nie kod.
        var parts = rest.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(p => url ? Unescape(p) : p).ToList();
        if (parts.Count == 0 || parts.Any(p => p is "." or "..")) return false;
        shareUri = "smb://" + parts[0] + (parts.Count > 1 ? "/" + parts[1] : "");
        subPath = string.Join('/', parts.Skip(2));
        return true;
    }

    /// <summary>Ten sam udział w postaci Windows: <c>smb://serwer/udział/a/b</c> → <c>\\serwer\udział\a\b</c>.</summary>
    public static string? SmbToUnc(string? text)
    {
        if (text == null || !text.Trim().StartsWith("smb://", StringComparison.OrdinalIgnoreCase)) return null;
        if (!TryParseSmb(text, out var share, out var sub)) return null;
        var host = share[6..];
        int at = host.IndexOf('@');
        int slash = host.IndexOf('/');
        if (at >= 0 && (slash < 0 || at < slash)) host = host[(at + 1)..]; // użytkownik nie należy do ścieżki UNC
        var unc = @"\\" + host.Replace('/', '\\');
        return sub.Length > 0 ? unc + @"\" + sub.Replace('/', '\\') : unc;
    }

    /// <summary><c>file:///home/jan/a%20b</c> → <c>/home/jan/a b</c>; <c>file:///C:/x</c> → <c>C:\x</c>. Null - to nie file://.</summary>
    public static string? FromFileUri(string? text)
    {
        var t = text?.Trim().Trim('"');
        if (t == null || !t.StartsWith("file://", StringComparison.OrdinalIgnoreCase)) return null;
        // Niezakodowane „#” i „?” w nazwie: dla Uri to początek fragmentu i zapytania - ścieżka byłaby ucięta.
        t = t.Replace("#", "%23").Replace("?", "%3F");
        return Uri.TryCreate(t, UriKind.Absolute, out var u) && u.IsFile ? u.LocalPath : null;
    }

    /// <summary>
    /// Adres serwera bez użytkownika (<c>ftps://host:port/ścieżka</c>): ten sam adres z użytkownikiem zapisanego hosta
    /// o tym protokole, adresie i porcie. Null - adres ma użytkownika, nie jest adresem serwera albo nie ma takiego hosta.
    /// </summary>
    public static string? WithSavedUser(string? text, IEnumerable<Models.RemoteConnection> connections)
    {
        var t = text?.Trim().Trim('"');
        if (t != null && FromHttp(t) is { } dav) t = dav;
        if (t == null || !RemotePath.IsRemote(t) || RemotePath.TryParse(t, out _)) return null;
        if (!TryHostPort(t, out var scheme, out var host, out var port, out var path)) return null;
        var c = connections.FirstOrDefault(x => RemotePath.Scheme(x.Protocol) == scheme
            && string.Equals(x.Host, host, StringComparison.OrdinalIgnoreCase) && x.Port == port);
        return c == null ? null : RemotePath.Format(c, path);
    }

    /// <summary>
    /// Wpisany adres przetłumaczony na to, co rozumie pasek adresu (file:// → ścieżka, adres bez użytkownika → zapisany
    /// host). <paramref name="error"/> - komunikat dla adresu serwera bez użytkownika i bez zapisanego hosta.
    /// </summary>
    public static string Resolve(string text, out string? error)
    {
        error = null;
        if (FromFileUri(text) is { } local) return local;
        // https://użytkownik@serwer/ścieżka (WebDAV) z użytkownikiem: adres programu davs://…
        if (FromHttp(text) is { } dav && RemotePath.TryParse(dav, out _)) return dav;
        if (WithSavedUser(text, Remote.Connections?.Invoke() ?? Array.Empty<Models.RemoteConnection>()) is { } withUser) return withUser;
        error = UnknownServer(text);
        return text;
    }

    /// <summary>
    /// Adres serwera plików (sftp / ftp / ftps, z użytkownikiem albo bez), którego nie ma w zapisanych hostach:
    /// host z wypełnionymi polami do okna „nowy host”. Null - zapisany albo to nie adres serwera.
    /// </summary>
    public static Models.HostEntry? UnsavedServer(string text, IEnumerable<Models.RemoteConnection> connections)
    {
        var t = text.Trim().Trim('"');
        if (FromHttp(t) is { } dav) t = dav;
        if (!RemotePath.IsRemote(t)) return null;
        var list = connections.ToList();
        if (RemotePath.TryParse(t, out _) ? list.Any(c => RemotePath.BelongsTo(t, c)) : WithSavedUser(t, list) != null) return null;
        return HostEdit.FromAddress(t);
    }

    /// <summary>Adres serwera bez użytkownika i bez zapisanego hosta: komunikat, co zrobić (inaczej null).</summary>
    public static string? UnknownServer(string text)
    {
        var t = text.Trim().Trim('"');
        if (FromHttp(t) is { } dav) t = dav;
        if (!RemotePath.IsRemote(t) || RemotePath.TryParse(t, out _)) return null;
        if (!TryHostPort(t, out var scheme, out var host, out var port, out _)) return null;
        return L.T($"Nie ma zapisanego hosta {host}:{port} ({scheme.ToUpperInvariant()}). Dodaj go w sekcji Hosty (+) albo wpisz adres z użytkownikiem, np. {scheme}://użytkownik@{host}:{port}");
    }

    /// <summary>
    /// Serwer odpowiada, ale udziału o tej nazwie nie ma: komunikat z listą jego udziałów i udział, który
    /// najpewniej chodziło (jedyny zawierający wpisaną nazwę, np. „test-1-4” → „test-1-4-smb”), albo null.
    /// </summary>
    public static (string Message, string? Suggestion) MissingShare(string server, string share, IReadOnlyList<string> shares)
    {
        var like = shares.Where(s => s.Contains(share, StringComparison.OrdinalIgnoreCase)
            || share.Contains(s, StringComparison.OrdinalIgnoreCase)).ToList();
        var list = shares.Count == 0 ? L.T("(brak widocznych udziałów)") : string.Join(", ", shares.Take(20)) + (shares.Count > 20 ? ", …" : "");
        return (L.T($"Na serwerze {server} nie ma udziału „{share}”.\nDostępne udziały: {list}"), like.Count == 1 ? like[0] : null);
    }

    /// <summary>
    /// Adres WWW serwera WebDAV (<c>https://[użytkownik@]serwer[:port]/ścieżka</c>, np. Nextcloud
    /// <c>https://chmura.pl/remote.php/dav/files/jan/</c>) w postaci adresu programu: <c>davs://…</c> (http:// → <c>dav://</c>),
    /// z jawnym portem. Null - to nie adres http(s)://.
    /// </summary>
    public static string? FromHttp(string? text)
    {
        var t = text?.Trim().Trim('"');
        if (t == null) return null;
        bool https = t.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        if (!https && !t.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) return null;
        if (!Uri.TryCreate(t, UriKind.Absolute, out var u) || u.Host.Length == 0) return null;
        var scheme = https ? "davs" : "dav";
        var user = u.UserInfo.Length > 0 ? u.UserInfo.Split(':')[0] + "@" : ""; // hasła z adresu nie bierzemy
        var host = u.HostNameType == UriHostNameType.IPv6 ? "[" + u.Host.Trim('[', ']') + "]" : u.Host;
        return $"{scheme}://{user}{host}:{u.Port}{u.AbsolutePath}";
    }

    /// <summary>Części adresu serwera bez użytkownika (port domyślny: 22 dla sftp, 21 dla ftp i ftps, 443 / 80 dla davs / dav).</summary>
    public static bool TryHostPort(string uri, out string scheme, out string host, out int port, out string path)
    {
        scheme = host = path = "";
        port = 0;
        int s = uri.IndexOf("://", StringComparison.Ordinal);
        if (s < 0) return false;
        scheme = uri[..s].ToLowerInvariant();
        var rest = uri[(s + 3)..];
        int slash = rest.IndexOf('/');
        var authority = slash < 0 ? rest : rest[..slash];
        path = slash < 0 ? "/" : Unescape(rest[slash..]);
        if (authority.Contains('@')) return false;
        port = RemotePath.FromScheme(scheme) is { } proto ? Models.RemoteConnection.DefaultPort(proto, false) : 21;
        host = authority;
        int colon = authority.LastIndexOf(':');
        if (colon > 0 && !authority.EndsWith(']'))
        {
            if (!int.TryParse(authority[(colon + 1)..], out port) || port is <= 0 or > 65535) return false;
            host = authority[..colon];
        }
        host = host.Trim('[', ']');
        return host.Length > 0;
    }

    static string Unescape(string s)
    {
        try { return Uri.UnescapeDataString(s); }
        catch { return s; }
    }
}
