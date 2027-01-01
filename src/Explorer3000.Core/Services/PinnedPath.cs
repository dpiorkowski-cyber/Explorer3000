namespace Explorer3000.Services;

/// <summary>
/// Ścieżki w „Przypiętych”: folder z dysku albo adres folderu na serwerze (<see cref="RemotePath"/>: SFTP, FTP, WebDAV).
/// Serwera nie pytamy, czy folder jest - połączenie i ewentualne pytanie o hasło są dopiero przy otwieraniu.
/// </summary>
public static class PinnedPath
{
    /// <summary>
    /// Postać do zapisania w konfiguracji; null, gdy adresu serwera nie da się odczytać. Hasło wpisane w adresie
    /// (<c>sftp://jan:hasło@nas</c>) znika: konfiguracja jest zwykłym tekstem, hasła są w systemowym magazynie.
    /// </summary>
    public static string? ForSaving(string path)
    {
        if (!RemotePath.IsRemote(path)) return PathUtil.Normalize(path);
        if (!RemotePath.TryParse(path, out var p)) return null;
        int colon = p.User.IndexOf(':');
        if (colon == 0) return null;
        if (colon > 0) p = p with { User = p.User[..colon] };
        return RemotePath.At(p.Authority + "/", p.Path);
    }

    /// <summary>Ten sam folder? Na serwerze wielkość liter w ścieżce ma znaczenie także wtedy, gdy program działa w Windows.</summary>
    public static bool Same(string? a, string? b)
    {
        if (!RemotePath.IsRemote(a) && !RemotePath.IsRemote(b)) return PathUtil.SamePath(a, b);
        return a != null && b != null && RemotePath.TryParse(ForSaving(a), out var x) && RemotePath.TryParse(ForSaving(b), out var y)
            && x.Protocol == y.Protocol && x.Port == y.Port && x.User == y.User && x.Path == y.Path
            && x.Host.Equals(y.Host, StringComparison.OrdinalIgnoreCase);
    }
}
