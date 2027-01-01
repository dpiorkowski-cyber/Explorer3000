using System.Globalization;
using System.Text.RegularExpressions;
using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>Host znaleziony przy imporcie (podgląd z polami wyboru przed dodaniem do bazy).</summary>
public sealed class HostImportItem
{
    public required HostEntry Host { get; init; }

    /// <summary>Skąd: „~/.ssh/config”, „PuTTY”, nazwa pliku .remmina.</summary>
    public string Source { get; set; } = "";

    /// <summary>Uwagi dla użytkownika (np. klucz .ppk, którego nie da się użyć wprost).</summary>
    public List<string> Notes { get; } = new();
}

/// <summary>
/// Import hostów z ~/.ssh/config, PuTTY (sesje z rejestru, czytane przez aplikację Windows) i Remminy (*.remmina).
/// Hasła nigdy nie są importowane. Każdy host trafia do grupy „Import”.
/// </summary>
public static class HostImport
{
    public const string ImportGroup = "Import";

    static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public static string SshConfigPath => Path.Combine(Home, ".ssh", "config");

    // =====================================================================
    // ~/.ssh/config
    // =====================================================================

    sealed class SshBlock
    {
        public List<string> Patterns { get; } = new();
        public bool Ignored { get; init; } // blok Match: warunków nie oceniamy
        public List<(string Key, string Value)> Options { get; } = new();
    }

    /// <summary>Hosty z pliku konfiguracji ssh (domyślnie ~/.ssh/config). Brak pliku = pusta lista.</summary>
    /// <param name="mustRead">Plik jest, a nie da się go odczytać: wyjątek z powodem zamiast pustej listy (import z menu).</param>
    public static List<HostImportItem> FromSshConfig(string? path = null, string? home = null, bool mustRead = false)
    {
        path ??= SshConfigPath;
        home ??= Home;
        if (!File.Exists(path)) return new();
        if (mustRead) File.OpenRead(path).Dispose();
        var blocks = new List<SshBlock> { new() { Patterns = { "*" } } }; // opcje przed pierwszym Host dotyczą wszystkich
        ReadSshConfig(path, home, blocks, 0);
        return HostsFromBlocks(blocks, home, "~/.ssh/config");
    }

    /// <summary>To samo dla tekstu (testy, schowek).</summary>
    public static List<HostImportItem> ParseSshConfig(string text, string? home = null)
    {
        home ??= Home;
        var blocks = new List<SshBlock> { new() { Patterns = { "*" } } };
        ParseSshLines(text.Split('\n'), home, blocks, 0);
        return HostsFromBlocks(blocks, home, "~/.ssh/config");
    }

    static void ReadSshConfig(string path, string home, List<SshBlock> blocks, int depth)
    {
        string[] lines;
        try { lines = File.ReadAllLines(path); }
        catch { return; }
        ParseSshLines(lines, home, blocks, depth);
    }

    /// <summary>„${ZMIENNA}” w ścieżce klucza, jak rozwija ją ssh; nieustawiona zostaje bez zmian.</summary>
    static readonly Regex EnvRx = new(@"\$\{([^}]+)\}", RegexOptions.Compiled);

    static readonly Regex KeywordRx = new(@"^(\S+?)(?:\s*=\s*|\s+)(.*)$", RegexOptions.Compiled);

    static void ParseSshLines(IEnumerable<string> lines, string home, List<SshBlock> blocks, int depth)
    {
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            var m = KeywordRx.Match(line);
            if (!m.Success) continue;
            var key = m.Groups[1].Value.ToLowerInvariant();
            var rest = m.Groups[2].Value.Trim();
            switch (key)
            {
                case "host":
                    var b = new SshBlock();
                    b.Patterns.AddRange(Tokens(rest));
                    blocks.Add(b);
                    break;
                case "match":
                    blocks.Add(new SshBlock { Ignored = true });
                    break;
                case "include":
                    if (depth >= 8) break; // jak ssh: ograniczenie zagnieżdżenia
                    var outer = blocks[^1];
                    var count = blocks.Count;
                    foreach (var pattern in Tokens(rest))
                        foreach (var file in ExpandInclude(pattern, home))
                            ReadSshConfig(file, home, blocks, depth + 1);
                    // Jak ssh: Host z dołączonego pliku kończy się razem z nim - dalsze opcje należą do bloku z Include.
                    if (blocks.Count != count)
                    {
                        var back = new SshBlock { Ignored = outer.Ignored };
                        back.Patterns.AddRange(outer.Patterns);
                        blocks.Add(back);
                    }
                    break;
                default:
                    blocks[^1].Options.Add((key, rest));
                    break;
            }
        }
    }

    /// <summary>Słowa oddzielone spacjami; fragmenty w cudzysłowach razem.</summary>
    static List<string> Tokens(string s)
    {
        var list = new List<string>();
        var cur = new System.Text.StringBuilder();
        bool quoted = false, any = false;
        foreach (var ch in s)
        {
            if (ch == '"')
            {
                quoted = !quoted;
                any = true;
                continue;
            }
            if (!quoted && char.IsWhiteSpace(ch))
            {
                if (any) list.Add(cur.ToString());
                cur.Clear();
                any = false;
                continue;
            }
            if (!quoted && ch == '#' && !any) break; // komentarz do końca wiersza
            cur.Append(ch);
            any = true;
        }
        if (any) list.Add(cur.ToString());
        return list;
    }

    /// <summary>Include: ścieżka względna jest względem ~/.ssh; gwiazdka tylko w nazwie pliku.</summary>
    static IEnumerable<string> ExpandInclude(string pattern, string home)
    {
        var p = ExpandTilde(pattern, home);
        if (!Path.IsPathRooted(p)) p = Path.Combine(home, ".ssh", p);
        var dir = Path.GetDirectoryName(p);
        var name = Path.GetFileName(p);
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return Array.Empty<string>();
        if (!name.Contains('*') && !name.Contains('?')) return File.Exists(p) ? new[] { p } : Array.Empty<string>();
        try { return Directory.GetFiles(dir, name).OrderBy(f => f, StringComparer.Ordinal).ToArray(); }
        catch { return Array.Empty<string>(); }
    }

    static string ExpandTilde(string p, string home) =>
        p == "~" ? home : p.StartsWith("~/", StringComparison.Ordinal) || p.StartsWith("~\\", StringComparison.Ordinal) ? Path.Combine(home, p[2..]) : p;

    static bool IsWildcard(string pattern) => pattern.Contains('*') || pattern.Contains('?') || pattern.StartsWith('!');

    /// <summary>Wzorzec ssh (* i ?), bez rozróżniania wielkości liter.</summary>
    static bool Glob(string pattern, string name) =>
        Regex.IsMatch(name, "^" + Regex.Escape(pattern).Replace(@"\*", ".*").Replace(@"\?", ".") + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    static bool BlockMatches(SshBlock b, string name)
    {
        if (b.Ignored) return false;
        bool positive = false;
        foreach (var p in b.Patterns)
        {
            if (p.StartsWith('!'))
            {
                if (Glob(p[1..], name)) return false;
            }
            else if (Glob(p, name))
            {
                positive = true;
            }
        }
        return positive;
    }

    static List<HostImportItem> HostsFromBlocks(List<SshBlock> blocks, string home, string source)
    {
        var names = blocks.Where(b => !b.Ignored).SelectMany(b => b.Patterns).Where(p => !IsWildcard(p))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var items = new List<HostImportItem>();
        foreach (var alias in names)
        {
            // Jak ssh: dla każdej opcji wygrywa pierwsza wartość z pasujących bloków (w kolejności pliku).
            var opts = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var b in blocks.Where(b => BlockMatches(b, alias)))
                foreach (var (k, v) in b.Options)
                    opts.TryAdd(k, v);

            string address = opts.TryGetValue("hostname", out var hn) ? (Tokens(hn).FirstOrDefault() ?? alias).Replace("%h", alias) : alias;
            string user = opts.TryGetValue("user", out var u) ? Tokens(u).FirstOrDefault() ?? "" : "";
            int port = opts.TryGetValue("port", out var ps) && int.TryParse(Tokens(ps).FirstOrDefault(), NumberStyles.None, CultureInfo.InvariantCulture, out var pn) && pn is > 0 and <= 65535 ? pn : 22;
            string? key = null;
            if (opts.TryGetValue("identityfile", out var idf) && Tokens(idf).FirstOrDefault() is { Length: > 0 } idPath && !idPath.Equals("none", StringComparison.OrdinalIgnoreCase))
            {
                key = EnvRx.Replace(idPath, m => Environment.GetEnvironmentVariable(m.Groups[1].Value) is { Length: > 0 } e ? e : m.Value).Replace("%d", home).Replace("%u", Environment.UserName).Replace("%h", address).Replace("%r", user).Replace("%%", "%");
                key = ExpandTilde(key, home);
                if (!Path.IsPathRooted(key)) key = Path.Combine(home, key);
                key = Path.GetFullPath(key);
            }

            var item = NewSshHost(alias, address, user, port, key, source);
            if (opts.ContainsKey("proxyjump") || opts.ContainsKey("proxycommand"))
                item.Notes.Add(L.T("ProxyJump / ProxyCommand nie są przenoszone - terminal ssh użyje ich z ~/.ssh/config, panel plików nie."));
            items.Add(item);
        }
        return items;
    }

    /// <summary>Host z terminalem SSH i plikami SFTP (klucz, gdy jest; inaczej hasło, o które zapyta pierwsze połączenie).</summary>
    static HostImportItem NewSshHost(string name, string address, string user, int port, string? key, string source)
    {
        var notes = new List<string>();
        if (user.Length == 0)
        {
            user = Environment.UserName;
            notes.Add(L.T($"Bez użytkownika - wpisano „{user}” (jak ssh)."));
        }
        if (key != null && key.EndsWith(".ppk", StringComparison.OrdinalIgnoreCase))
        {
            notes.Add(L.T($"Klucz PuTTY {Path.GetFileName(key)} nie zadziała wprost - wyeksportuj go w PuTTYgen do formatu OpenSSH i wskaż w edycji hosta."));
            key = null;
        }
        else if (key != null && !File.Exists(key))
        {
            notes.Add(L.T($"Plik klucza {key} nie istnieje."));
        }
        var host = new HostEntry { Name = name, Address = address, User = user, KeyPath = key, Group = ImportGroup };
        host.Methods.Add(new HostMethod { Kind = HostMethodKind.Ssh, Port = port == 22 ? null : port });
        host.Methods.Add(new HostMethod
        {
            Kind = HostMethodKind.Files,
            Connection = new RemoteConnection
            {
                Name = name, Protocol = RemoteProtocol.Sftp, Host = address, Port = port, User = user,
                Auth = key != null ? RemoteAuth.Key : RemoteAuth.Auto, KeyPath = key,
            },
        });
        var item = new HostImportItem { Host = host, Source = source };
        item.Notes.AddRange(notes);
        return item;
    }

    // =====================================================================
    // PuTTY (wartości z HKCU\Software\SimonTatham\PuTTY\Sessions - rejestr czyta aplikacja Windows)
    // =====================================================================

    /// <summary>
    /// Sesje PuTTY: nazwa klucza rejestru (zakodowana jak w URL, np. „m%C3%B3j%20serwer”) i jej wartości.
    /// Tylko protokół ssh; sesje bez adresu (np. „Default Settings”) są pomijane.
    /// </summary>
    public static List<HostImportItem> FromPuttySessions(IEnumerable<(string Key, IReadOnlyDictionary<string, object?> Values)> sessions)
    {
        var items = new List<HostImportItem>();
        foreach (var (key, values) in sessions)
        {
            string Str(string n) => values.TryGetValue(n, out var v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture)?.Trim() ?? "" : "";
            var protocol = Str("Protocol");
            if (protocol.Length > 0 && !protocol.Equals("ssh", StringComparison.OrdinalIgnoreCase)) continue;
            var address = Str("HostName");
            if (address.Length == 0) continue;
            var user = Str("UserName");
            int at = address.LastIndexOf('@'); // PuTTY pozwala wpisać „user@host” w polu adresu
            if (at > 0)
            {
                if (user.Length == 0) user = address[..at];
                address = address[(at + 1)..];
            }
            int port = values.TryGetValue("PortNumber", out var pv) && pv != null && int.TryParse(Convert.ToString(pv, CultureInfo.InvariantCulture), out var p) && p is > 0 and <= 65535 ? p : 22;
            string name;
            try { name = Uri.UnescapeDataString(key); }
            catch { name = key; }
            var keyFile = Str("PublicKeyFile");
            items.Add(NewSshHost(name, address, user, port, keyFile.Length > 0 ? keyFile : null, "PuTTY"));
        }
        return items;
    }

    // =====================================================================
    // Remmina (*.remmina w ~/.local/share/remmina i ~/.config/remmina)
    // =====================================================================

    /// <summary>Foldery profili Remminy.</summary>
    public static IEnumerable<string> RemminaFolders(string? home = null)
    {
        home ??= Home;
        var data = Environment.GetEnvironmentVariable("XDG_DATA_HOME"); // i18n: bez tłumaczenia
        var config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        return new[]
        {
            Path.Combine(string.IsNullOrEmpty(data) ? Path.Combine(home, ".local", "share") : data, "remmina"),
            Path.Combine(string.IsNullOrEmpty(config) ? Path.Combine(home, ".config") : config, "remmina"),
        }.Distinct();
    }

    /// <summary>Profile Remminy z folderów (domyślnie standardowych). Profile tego samego serwera łączą się w jeden host.</summary>
    public static List<HostImportItem> FromRemmina(IEnumerable<string>? folders = null)
    {
        var files = new List<(string Name, string Text)>();
        foreach (var dir in folders ?? RemminaFolders())
        {
            if (!Directory.Exists(dir)) continue;
            string[] found;
            try { found = Directory.GetFiles(dir, "*.remmina"); }
            catch { continue; }
            foreach (var f in found.OrderBy(f => f, StringComparer.Ordinal))
            {
                try { files.Add((Path.GetFileName(f), File.ReadAllText(f))); }
                catch { }
            }
        }
        return ParseRemmina(files);
    }

    /// <summary>Pliki .remmina (nazwa, treść). Hasła (password=…) są pomijane.</summary>
    public static List<HostImportItem> ParseRemmina(IEnumerable<(string FileName, string Text)> files)
    {
        var items = new List<HostImportItem>();
        foreach (var (fileName, text) in files)
        {
            var v = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            bool inSection = false;
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.Trim();
                if (line.StartsWith('[')) { inSection = line.Equals("[remmina]", StringComparison.OrdinalIgnoreCase); continue; }
                if (!inSection || line.Length == 0 || line[0] is '#' or ';') continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                var k = line[..eq].Trim();
                if (k.Contains("password", StringComparison.OrdinalIgnoreCase)) continue; // nigdy haseł
                v[k] = line[(eq + 1)..].Trim();
            }
            string Get(string k) => v.TryGetValue(k, out var s) ? s : "";

            var protocol = Get("protocol").ToUpperInvariant();
            HostMethodKind? kind = protocol switch
            {
                "SSH" => HostMethodKind.Ssh,
                "SFTP" => HostMethodKind.Files,
                "RDP" => HostMethodKind.Rdp,
                "VNC" => HostMethodKind.Vnc,
                _ => null,
            };
            if (kind == null) continue;
            var server = Get("server");
            if (server.Length == 0) server = Get("ssh_server");
            var (address, port) = SplitServer(server);
            if (address.Length == 0) continue;
            if (port is int vp && kind == HostMethodKind.Vnc && vp < 100) port = 5900 + vp; // VNC: „host:1” = ekran 1
            var user = Get("username");
            if (user.Length == 0 && kind is HostMethodKind.Ssh or HostMethodKind.Files) user = Get("ssh_username");
            string? key = null;
            var auth = Get("ssh_auth");
            if (kind is HostMethodKind.Ssh or HostMethodKind.Files && Get("ssh_privatekey") is { Length: > 0 } pk && (auth.Length == 0 || auth == "1"))
                key = pk;
            var name = Get("name");
            if (name.Length == 0) name = address;

            // Ten sam serwer z kilku profili (np. SSH i RDP) = jeden host z kilkoma sposobami połączenia. Drugi profil tego
            // samego rodzaju z innym portem albo użytkownikiem to osobny host (np. porty przekierowane na routerze) -
            // wcześniej po cichu przepadał.
            int effective = port ?? HostMethod.DefaultPort(kind.Value);
            var item = items.FirstOrDefault(i => i.Host.Address.Equals(address, StringComparison.OrdinalIgnoreCase)
                && i.Host.Methods.FirstOrDefault(m => m.Kind == kind) is var same
                && (same == null || i.Host.PortFor(same) == effective && (user.Length == 0 || user.Equals(same.Connection?.User ?? same.User ?? i.Host.User, StringComparison.Ordinal))));
            if (item == null)
            {
                // Import do bazy uznaje za ten sam host parę adres + nazwa, więc nazwy muszą się różnić.
                var unique = name;
                for (int n = 2; items.Any(i => i.Host.Address.Equals(address, StringComparison.OrdinalIgnoreCase) && i.Host.Name.Equals(unique, StringComparison.CurrentCultureIgnoreCase)); n++)
                    unique = $"{name} ({n})";
                name = unique;
                item = new HostImportItem
                {
                    Host = new HostEntry { Name = name, Address = address, User = user, Group = ImportGroup },
                    Source = fileName,
                };
                items.Add(item);
            }
            else if (!item.Source.Split(", ").Contains(fileName))
            {
                item.Source += ", " + fileName;
            }
            var host = item.Host;
            if (host.User.Length == 0 && user.Length > 0) host.User = user;
            if (key != null && host.KeyPath == null)
            {
                if (key.EndsWith(".ppk", StringComparison.OrdinalIgnoreCase))
                    item.Notes.Add(L.T($"Klucz PuTTY {Path.GetFileName(key)} nie zadziała wprost - wyeksportuj go do formatu OpenSSH."));
                else
                {
                    host.KeyPath = key;
                    if (!File.Exists(key)) item.Notes.Add(L.T($"Plik klucza {key} nie istnieje."));
                }
            }
            if (host.Methods.Any(m => m.Kind == kind)) continue;
            var method = new HostMethod { Kind = kind.Value };
            int def = HostMethod.DefaultPort(kind.Value);
            if (kind == HostMethodKind.Files)
            {
                var u = user.Length > 0 ? user : host.User;
                if (u.Length == 0)
                {
                    u = Environment.UserName;
                    item.Notes.Add(L.T($"Bez użytkownika - wpisano „{u}”."));
                    if (host.User.Length == 0) host.User = u;
                }
                method.Connection = new RemoteConnection
                {
                    Name = host.DisplayName, Protocol = RemoteProtocol.Sftp, Host = address, Port = port ?? 22, User = u,
                    Auth = host.KeyPath != null && key != null ? RemoteAuth.Key : RemoteAuth.Auto,
                    KeyPath = host.KeyPath != null && key != null ? host.KeyPath : null,
                };
            }
            else if (port is int p && p != def)
            {
                method.Port = p;
            }
            if (user.Length > 0 && !user.Equals(host.User, StringComparison.Ordinal)) method.User = user;
            host.Methods.Add(method);
        }
        return items;
    }

    /// <summary>„host”, „host:port”, „[::1]:port” → adres i port (null = domyślny).</summary>
    public static (string Address, int? Port) SplitServer(string server)
    {
        server = server.Trim();
        if (server.StartsWith('['))
        {
            int close = server.IndexOf(']');
            if (close < 0) return (server, null);
            var addr = server[1..close];
            var rest = server[(close + 1)..];
            return (addr, rest.StartsWith(':') && int.TryParse(rest[1..], out var p6) && p6 is > 0 and <= 65535 ? p6 : null);
        }
        int colon = server.LastIndexOf(':');
        if (colon > 0 && server.IndexOf(':') == colon && int.TryParse(server[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var p) && p is > 0 and <= 65535)
            return (server[..colon], p);
        return (server, null);
    }
}
