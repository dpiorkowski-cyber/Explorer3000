using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>
/// Tekst do publicznego zgłoszenia błędu bez prywatnych rzeczy: ścieżki i nazwy plików, użytkownik, komputer, serwery,
/// adresy i nazwy z ustawień stają się numerami („~/folder-001/plik-002.pdf”, „[serwer-1]”), ta sama nazwa ma zawsze ten
/// sam numer. W dzienniku (<see cref="Log"/>) zasada jest odwrotna niż zwykle: zostają tylko słowa, które program zna
/// (własne teksty i typowe komunikaty systemu), a każde inne znika jako „[…]”. Dzięki temu nazwa, której żadna reguła nie
/// rozpozna, też nie wycieknie. Opis (<see cref="Description"/>) użytkownik pisze sam, więc tam działają same reguły.
/// </summary>
public sealed partial class ReportPrivacy
{
    const string Unknown = "[…]";

    /// <summary>Nazwy użytkownika i komputera, które nic nie mówią, a jako zwykłe słowa zepsułyby tekst.</summary>
    static readonly HashSet<string> Generic = new(StringComparer.OrdinalIgnoreCase)
    {
        "root", "user", "users", "admin", "administrator", "guest", "home", "localhost", "linux", "windows", "fedora", "debian", "ubuntu", "arch",
        "archlinux", "cachyos", "manjaro", "mint", "opensuse", "desktop", "laptop", "server", "test", "komputer", "serwer", "dom", // i18n: bez tłumaczenia
    };

    readonly string _home;
    readonly List<(Regex Pattern, Func<string> Label)> _names = new();
    readonly Dictionary<string, int> _paths = new(StringComparer.Ordinal), _servers = new(StringComparer.OrdinalIgnoreCase), _other = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="home">Katalog domowy (zostaje z niego „~”).</param>
    /// <param name="servers">Nazwy i adresy serwerów z bazy hostów i połączeń.</param>
    /// <param name="users">Loginy na serwerach.</param>
    /// <param name="names">Nazwy nadane w programie: obszary, zadania, grupy, udostępnienia.</param>
    public ReportPrivacy(string home, string user, string machine, IEnumerable<string?>? servers = null, IEnumerable<string?>? users = null, IEnumerable<string?>? names = null)
    {
        _home = home.TrimEnd('/', '\\');
        void Add(string? name, Func<string, string> label, bool generic = false)
        {
            name = name?.Trim();
            if (name is not { Length: >= 2 } || Generic.Contains(name) || generic && Words().Matches(name).All(w => IsPlainWord(w.Value))) return;
            // Razem z tym, co po kropce: znany „nas” to także „nas.firma.example”, a „jan” - „jan.kowalski”.
            _names.Add((new Regex(@"(?<![\p{L}\p{N}_])" + Regex.Escape(name) + @"(?:\.[\p{L}\p{N}_\-]+)*(?![\p{L}\p{N}_])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), () => label(name)));
        }
        Add(user, _ => L.T("[użytkownik]"));
        Add(machine, _ => L.T("[komputer]"));
        foreach (var s in servers ?? []) Add(s, Server);
        foreach (var u in users ?? []) Add(u, _ => L.T("[użytkownik]"));
        foreach (var n in names ?? []) Add(n, Other, generic: true); // „Kopia zapasowa” zostaje, „Kopia Kowalski” nie
        _names.Sort((a, b) => b.Pattern.ToString().Length - a.Pattern.ToString().Length); // „nas-biuro” przed „nas”
    }

    /// <summary>Dane tego komputera i nazwy z ustawień programu. Zablokowana baza hostów nie jest odblokowywana.</summary>
    public static ReportPrivacy Create(AppConfig? cfg, HostsStore? hosts)
    {
        List<HostEntry> entries;
        try { entries = hosts is { IsLocked: false } ? hosts.Snapshot().Hosts : new(); }
        catch { entries = new(); }
        var connections = (cfg?.RemoteConnections ?? new()).Concat(entries.SelectMany(h => h.Methods).Select(m => m.Connection).OfType<RemoteConnection>()).ToList();
        return new ReportPrivacy(KnownPaths.Profile, Environment.UserName, Environment.MachineName,
            entries.SelectMany(h => new[] { h.Name, h.Address }).Concat(connections.SelectMany(c => new[] { c.Name, c.Host })),
            entries.SelectMany(h => h.Methods.Select(m => m.User).Append(h.User)).Concat(connections.Select(c => c.User)).Append(cfg?.SambaLogin),
            cfg == null ? null : cfg.Workspaces.Select(w => w.Name).Concat(cfg.SyncJobs.Select(j => j.Name)).Concat(cfg.SyncGroups).Concat(cfg.PinnedGroups)
                .Concat(cfg.FavoriteGroups).Concat(cfg.SharedFolders.Select(s => s.Name)).Concat(entries.Select(h => h.Group)));
    }

    /// <summary>Numeruje od początku: zgłoszenie układane od nowa przy każdej zmianie opisu nie ma dziur w numerach.</summary>
    public void Reset()
    {
        _paths.Clear();
        _servers.Clear();
        _other.Clear();
    }

    // =====================================================================
    // Dziennik i opis
    // =====================================================================

    /// <summary>
    /// Wpis dziennika. Ramki śladu („   at Explorer3000.…(…)”) to same nazwy z kodu, więc zostają, a z pliku źródłowego
    /// tylko nazwa bez ścieżki. Każdy inny wiersz to komunikat.
    /// </summary>
    public string Log(string entry)
    {
        var sb = new StringBuilder();
        foreach (var raw in entry.ReplaceLineEndings("\n").Split('\n'))
        {
            var line = SourcePath().Replace(raw.TrimEnd(), " in $1");
            sb.Append(Frame().IsMatch(line) ? line : Line(line, log: true)).Append('\n');
        }
        return sb.ToString().TrimEnd('\n');
    }

    /// <summary>Opis wpisany przez użytkownika: ścieżki, nazwy plików z rozszerzeniem, adresy, nazwy z ustawień i hasła.</summary>
    public string Description(string text) =>
        string.Join('\n', SecretMask.Apply(text).ReplaceLineEndings("\n").Split('\n').Select(l => Line(l.TrimEnd(), log: false)));

    [GeneratedRegex(@"^\s+at (?:[^\s/\\'""„”:]+ )*[^\s/\\'""„”:]*\)(?: in [\w.+\-]+\.\w+:line \d+)?$|^--- End of (?:stack trace from previous location|inner exception stack trace) ---$|^\s+…$", RegexOptions.CultureInvariant)]
    private static partial Regex Frame();

    [GeneratedRegex(@" in (?:[A-Za-z]:)?[/\\](?:[^\r\n]*[/\\])?([^/\\\r\n]+:line \d+)$", RegexOptions.CultureInvariant)]
    private static partial Regex SourcePath();

    /// <summary>Gotowe kawałki są na czas pracy schowane pod znakiem, którego w tekście nie ma - następne reguły ich nie ruszą.</summary>
    const char Mark = '\uE000';

    string Line(string text, bool log)
    {
        if (text.Length == 0) return text;
        text = SecretMask.Apply(DiskReportNames.Clean(text)).Replace(Mark, '?');
        var done = new List<string>();
        string Keep(string piece)
        {
            done.Add(piece);
            return $"{Mark}{(char)(Mark + done.Count)}";
        }
        // Znak z numerem mieści tyle kawałków, ile jest znaków prywatnych Unicode; dłuższego wiersza nie ma po co pokazywać.
        const int Limit = 6000;
        string Swap(Regex pattern, string s, Func<Match, string?> map) => pattern.Replace(s, m => done.Count < Limit && map(m) is { } r ? Keep(r) : m.Value);

        text = Swap(Stars(), text, m => m.Value);
        // Cudzysłowy najpierw: tylko w nich wiadomo, gdzie kończy się nazwa ze spacjami.
        text = Swap(Quoted(), text, m => m.Groups["s"].Value is var s && (log || s.AsSpan().ContainsAny('/', '\\') || HasFileExtension(s))
            ? m.Value[0] + Name(s, Parameter().IsMatch(text[Math.Max(0, m.Index - 12)..m.Index])) + m.Value[^1] : null);
        text = Swap(Url(), text, m => UrlAlias(m.Value));
        text = Swap(Mail(), text, m => m.Groups["host"].Value.Contains('.') && !log ? L.T("[e-mail]") : L.T("[użytkownik]") + "@" + Server(m.Groups["host"].Value));
        text = Paths(text, Keep);
        text = Swap(Address(), text, m => IPAddress.TryParse(m.Value.Split('%')[0], out var ip) ? IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) ? m.Value : Server(m.Value)
            : Mac().IsMatch(m.Value) ? Server(m.Value) : null);
        foreach (var (pattern, label) in _names) text = Swap(pattern, text, _ => label());
        text = Swap(HostPort(), text, m => m.Groups[1].Value.Equals("localhost", StringComparison.OrdinalIgnoreCase) || IsCode(m.Groups[1].Value) ? null : Server(m.Groups[1].Value) + ":" + m.Groups[2].Value);
        text = Swap(Dotted(), text, m => log || HasFileExtension(m.Value) ? Name(m.Value, false) : null);
        if (log)
        {
            text = Words().Replace(text, m => IsPlainWord(m.Value) ? m.Value : Unknown);
            text = Repeated().Replace(text, Unknown);
        }
        return Expand(text);

        string Expand(string s) // kawałek może mieć w sobie wcześniejszy (adres w cudzysłowie, gwiazdki w ścieżce)
        {
            if (!s.Contains(Mark)) return s;
            var sb = new StringBuilder(s.Length + 64);
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] == Mark && i + 1 < s.Length) sb.Append(Expand(done[s[++i] - Mark - 1]));
                else sb.Append(s[i]);
            }
            return sb.ToString();
        }
    }

    [GeneratedRegex(@"\*{3}|\u2026")]
    private static partial Regex Stars();

    [GeneratedRegex(@"\b[a-z][a-z0-9+.\-]{1,15}://[^\s'""„”“«»<>`]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Url();

    /// <summary>Tekst w cudzysłowie. Apostrof w środku nazwy („Jan's file”) jej nie kończy, a „can't” niczego nie zaczyna.</summary>
    [GeneratedRegex(@"(?<![\p{L}\p{N}])'(?<s>(?:[^'\r\n]|'(?=[\p{L}\p{N}]))+)'(?![\p{L}\p{N}])|""(?<s>[^""\r\n]+)""|[„“](?<s>[^”“\r\n]+)[”“]|«(?<s>[^»\r\n]+)»|`(?<s>[^`\r\n]+)[`']")]
    private static partial Regex Quoted();

    [GeneratedRegex(@"\b(?:Parameter|parametr|parameter|argument) $", RegexOptions.CultureInvariant)]
    private static partial Regex Parameter();

    [GeneratedRegex(@"(?<![\w.+\-])[\w.+\-]+@(?<host>[\w\-]+(?:\.[\w\-]+)*)", RegexOptions.CultureInvariant)]
    private static partial Regex Mail();

    [GeneratedRegex(@"(?<!Version=)(?<![\w.:])(?:\d{1,3}(?:\.\d{1,3}){3}(?![\w.])|\[?(?:[0-9a-f]{0,4}:){2,7}[0-9a-f]{0,4}(?:%\w+)?(?![\w:]))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Address();

    [GeneratedRegex(@"^(?:[0-9a-f]{2}:){5}[0-9a-f]{2}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Mac();

    [GeneratedRegex(@"(?<![\w.\-])([\p{L}][\w.\-]*):(\d{2,5})(?!\w)", RegexOptions.CultureInvariant)]
    private static partial Regex HostPort();

    [GeneratedRegex(@"[\p{L}\p{N}_][\w~+\-]*(?:\.[\w~+\-]+)+(?:[`\[][\w`.,\[\]]*)?", RegexOptions.CultureInvariant)]
    private static partial Regex Dotted();

    [GeneratedRegex(@"[\p{L}\p{N}_][\p{L}\p{M}\p{N}_]*", RegexOptions.CultureInvariant)]
    private static partial Regex Words();

    [GeneratedRegex(@"\[…\](?:[\s\-+_,.]*\[…\])+", RegexOptions.CultureInvariant)]
    private static partial Regex Repeated();

    // =====================================================================
    // Ścieżki, nazwy, serwery
    // =====================================================================

    [GeneratedRegex(@"(?<![\w/\\~.:])(?:~?/(?=[^\s/])|[A-Za-z]:[\\/]|\\\\(?=[^\s\\]))", RegexOptions.CultureInvariant)]
    private static partial Regex PathStart();

    [GeneratedRegex(@"\.[\p{L}\p{N}~]{1,10}$", RegexOptions.CultureInvariant)]
    private static partial Regex WordWithExtension();

    static readonly char[] PathBreaks = " \t\r\n'\"„”“«»<>|".ToCharArray();
    static readonly char[] PathTail = ":,;.)]".ToCharArray();

    string Paths(string text, Func<string, string> keep)
    {
        var sb = new StringBuilder();
        int at = 0;
        for (var m = PathStart().Match(text); m.Success; m = PathStart().Match(text, at))
        {
            int end = PathEnd(text, m.Index);
            sb.Append(text, at, m.Index - at).Append(keep(PathAlias(text[m.Index..end])));
            at = end;
        }
        return sb.Append(text, at, text.Length - at).ToString();
    }

    /// <summary>
    /// Koniec ścieżki bez cudzysłowu. Nazwy mają spacje, więc ścieżka idzie dalej, dopóki w następnych słowach jest jeszcze
    /// ukośnik albo rozszerzenie pliku („/dane/Moje faktury/luty 2026.pdf: Odmowa dostępu”).
    /// </summary>
    static int PathEnd(string s, int start)
    {
        int end = WordEnd(s, start), next = end;
        for (int words = 0; words < 12 && next < s.Length && s[next] == ' ' && s[next - 1] is not (':' or ',' or ';'); words++)
        {
            int from = next + 1;
            next = WordEnd(s, from);
            if (next == from || s[from] is '/' or '\\' or '~' or Mark || PathStart().Match(s, from) is { Success: true } p && p.Index == from) break;
            var word = s.AsSpan(from, next - from);
            if (word.ContainsAny('/', '\\') || WordWithExtension().IsMatch(word.TrimEnd(PathTail))) end = next;
        }
        while (end > start + 1 && PathTail.Contains(s[end - 1])) end--;
        return end;

        static int WordEnd(string s, int from) => s.IndexOfAny(PathBreaks, from) is >= 0 and var i ? i : s.Length;
    }

    string PathAlias(string path, bool remote = false)
    {
        bool unc = path.StartsWith(@"\\", StringComparison.Ordinal);
        char sep = path.Contains('\\') ? '\\' : '/';
        string lead = "", rest = path;
        if (unc) (lead, rest) = (@"\\", path[2..]);
        else if (!remote && _home.Length > 1 && path.StartsWith(_home, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
                 && (path.Length == _home.Length || path[_home.Length] is '/' or '\\')) (lead, rest) = ("~", path[_home.Length..]);
        else if (path.Length > 1 && path[1] == ':') (lead, rest) = (path[..2], path[2..]);
        else if (path[0] == '~') (lead, rest) = ("~", path[1..]);
        if (rest.StartsWith(sep) && !unc) lead += sep;
        var parts = rest.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < parts.Length; i++)
            parts[i] = unc && i == 0 ? Server(parts[i]) : Segment(parts[i], last: i == parts.Length - 1 && !path.EndsWith(sep));
        return lead + string.Join(sep, parts) + (parts.Length > 0 && path.EndsWith(sep) ? sep.ToString() : "");
    }

    static readonly HashSet<string> OwnFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "config.json", "hosts.json", "hosts.e3k", "bledy.log", "explorer3000", "Explorer3000.exe", "known_hosts", "fstab", "smb.conf", "crontab",
        "tmp", "dev", "shm", "gvfs", "dbus-1", "services", "kioclient", "mimeapps.list", "applications", "autostart", "system32", "drivers",
    };

    static string Extension(string name)
    {
        var ext = Path.GetExtension(name);
        return ext.Length > 1 && ext.Length < name.Length && DiskFileKinds.IsKnown(ext) ? ext.ToLowerInvariant() : "";
    }

    static bool HasFileExtension(string name) => Extension(name).Length > 0 && !IsCode(name) && !IsLibrary(name);

    string Segment(string name, bool last)
    {
        if (DiskReportNames.IsKnown(name) || OwnFiles.Contains(name) || IsLibrary(name) || name is "." or ".." || name.Length == 2 && name[0] == Mark) return name;
        var ext = last ? Extension(name) : "";
        var stem = ext.Length > 0 ? name[..^ext.Length] : name;
        if (ext.Length > 0 && (DiskReportNames.IsKnown(stem) || OwnFiles.Contains(stem))) return stem + ext;
        // Nie wiadomo, czy ostatni człon bez znanego rozszerzenia to plik, czy folder.
        return Number(_paths, stem, ext.Length > 0 ? L.T("plik") : last ? L.T("nazwa") : L.T("folder")) + ext;
    }

    static string Number(Dictionary<string, int> numbers, string key, string label)
    {
        if (!numbers.TryGetValue(key, out int n)) numbers[key] = n = numbers.Count + 1;
        return label + "-" + n.ToString("000", CultureInfo.InvariantCulture);
    }

    string Server(string name)
    {
        name = name.Trim('[', ']');
        if (PublicHosts.Contains(name) || name.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return name;
        if (!_servers.TryGetValue(name, out int n)) _servers[name] = n = _servers.Count + 1;
        return L.T($"[serwer-{n}]");
    }

    string Other(string name)
    {
        if (!_other.TryGetValue(name, out int n)) _other[name] = n = _other.Count + 1;
        return L.T($"[nazwa-{n}]");
    }

    /// <summary>Serwery programu: bez nich nie widać, przy czym zawiodła aktualizacja.</summary>
    static readonly HashSet<string> PublicHosts = new(StringComparer.OrdinalIgnoreCase)
        { "github.com", "api.github.com", "raw.githubusercontent.com", "objects.githubusercontent.com", "release-assets.githubusercontent.com" };

    [GeneratedRegex(@"^(?<scheme>[^:]+)://(?:[^/@]*@)?(?<host>\[[^\]]*\]|[^/:?#]*)(?<port>:\d+)?(?<path>/[^?#]*)?", RegexOptions.CultureInvariant)]
    private static partial Regex UrlParts();

    string UrlAlias(string url)
    {
        int tail = url.Length;
        while (tail > 0 && PathTail.Contains(url[tail - 1]) && url[tail - 1] != ']') tail--;
        var m = UrlParts().Match(url[..tail]);
        if (!m.Success) return Unknown;
        var host = m.Groups["host"].Value;
        // Ścieżka na GitHubie to nazwa repozytorium, a to bywa prywatne.
        var path = m.Groups["path"].Value is not { Length: > 1 } p ? m.Groups["path"].Value
            : PublicHosts.Contains(host) ? p.Contains("/" + Updates.Repo, StringComparison.OrdinalIgnoreCase) ? p : "/…"
            : PathAlias(p, remote: true);
        return m.Groups["scheme"].Value + "://" + (host.Length == 0 ? "" : Server(host)) + m.Groups["port"].Value + path + url[tail..];
    }

    /// <summary>Tekst z cudzysłowu albo słowo z kropką: nazwa z kodu, biblioteka i słowo programu zostają, reszta to numer.</summary>
    string Name(string s, bool parameter)
    {
        if (s.Length == 2 && s[0] == Mark) return s;
        if (parameter && Identifier().IsMatch(s) || IsCode(s) || IsLibrary(s) || VersionNumber().IsMatch(s) || PublicHosts.Contains(s)) return s;
        if (s.Contains("://", StringComparison.Ordinal)) return UrlAlias(s);
        bool path = PathStart().Match(s) is { Success: true, Index: 0 };
        if (!path && Extension(s).Length == 0 && Words().Matches(s).All(w => IsPlainWord(w.Value)) && !s.Contains(Mark)) return s;
        if (path || s.AsSpan().ContainsAny('/', '\\')) return PathAlias(s);
        return s.Contains(Mark) ? Unknown : Segment(s, last: true);
    }

    [GeneratedRegex(@"^[A-Za-z_]\w{0,40}$", RegexOptions.CultureInvariant)]
    private static partial Regex Identifier();

    [GeneratedRegex(@"^v?\d+(?:\.\d+)+(?:-[a-z]+(?:\.\d+)*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VersionNumber();

    [GeneratedRegex(@"^(?:System|Microsoft|MS|Windows|Avalonia|Explorer3000|Wpf|Renci|FluentFTP|Tmds|SkiaSharp|HarfBuzzSharp|SharpCompress|Konscious|QRCoder|GnuTLS|FubarDev|Newtonsoft|SMBLibrary|org\.freedesktop|org\.kde|org\.gnome|org\.gtk)(?:\.[A-Za-z_][\w+]*)*(?:[`\[][\w`.,+\[\]]*)?$", RegexOptions.CultureInvariant)]
    private static partial Regex CodeName();

    /// <summary>Nazwa klasy, metody albo usługi D-Bus. Plik „System.docx” nią nie jest.</summary>
    static bool IsCode(string s) => CodeName().IsMatch(s) && Extension(s).Length == 0;

    [GeneratedRegex(@"^(?:lib[\w+\-.]+\.so(?:\.\d+)*|[\w\-.]+\.dll)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Library();

    static bool IsLibrary(string s) => Library().IsMatch(s);

    // =====================================================================
    // Znane słowa
    // =====================================================================

    /// <summary>Imiona i nazwiska z przykładów w tekstach programu: jako słowa z ekranu byłyby „znane”.</summary>
    static readonly string[] Examples = ["jan", "ola", "anna", "adam", "kowalski", "kowalska", "nowak", "john", "smith", "alice", "bob"];

    static readonly Lazy<HashSet<string>> Vocabulary = new(() =>
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string text)
        {
            foreach (Match m in Words().Matches(text)) set.Add(m.Value);
        }
        foreach (var (pl, en) in L.EnglishDictionary)
        {
            Add(pl);
            Add(en);
        }
        Add(SystemWords);
        foreach (var e in Examples) set.Remove(e);
        return set;
    });

    /// <summary>Słowa z komunikatów .NET, Linuksa i Windows, których nie ma w tekstach programu.</summary>
    const string SystemWords =
        "a about abort aborted absolute access accessed accessible across active actively actual added address addresses adapter after again algorithm all allocate allocated allowed already an and another any api app application are argument arguments array as assembly async at attempt attempted attempting attribute authenticate authenticated authentication available " +
        "back bad base be because been before begin being below between bind binding block blocked blocks both bound boundary bounds broken buffer busy but by bytes call called caller calling can cancelled cannot canceled capacity cast cause caused certificate chain change changed character characters check child circular class clear client clipboard close closed closing code collection column com command common compatible complete completed component connect connected connecting connection connections constructor contain contained containing contains content context control convert converted copy core corrupt corrupted could count create created creating cross current currently " +
        "data database dead deadlock decode decrypt default defined delete deleted denied dependencies dependency deserialize descriptor destination detected determine device dictionary did different digit directory disabled disconnected disk dispatcher display disposed divide do does domain done down driver drop due duplicate during each element elements empty enabled encoding encountered encrypt end ended endpoint ended enough entry enumerate enumeration environment equal error errors establish established event exceeded exceeds exception exchange exclusive executable execute executed execution exist existing exists exit exited expected expired export expression extended external " + // i18n: bez tłumaczenia
        "factory fail failed failure fatal fault field file filename files filesystem finalizer find finished first flag flags font for forbidden forcibly format forward found frame free from full function gateway gave generic get given global got greater group had handle handler handles handshake has hash have header heap height host hosts how if image implementation implemented import in incomplete incorrect index indicates infinite initial initialize initialized initializer input inside install installed instance instead insufficient integer interface internal interrupted into invalid invocation invoke invoked io is issued item items it its " +
        "json just key keys kind known last later layout least left length less level library limit line link links list load loaded loading local located location lock locked long longer lookup loop lost made make manager many mapping mark matching max maximum may measure memory message messages metadata method methods minimum mismatch missing mode modified module monitor more most mounted moved multiple must name named names native navigate necessary need needed negative negotiation nested network never new next no node non none nonzero not nothing null number object objects of off offset on once one only open opened opening operand operation operations operator option optional or order other out output outside over overflow overlapped own owner owning " +
        "package packet page parameter parameters parent parse part partial parts party passed path paths pending perform performed peer permission permissions permitted pipe pixel place platform pointer policy pool port position possible prefix prepare present prevent previous previously primary private process processes processing program programs properly property protocol provide provided provider public queue range rank reach reached read reader reading readonly ready reason received recognized record recursive redirect reference referenced refused register registered rejected related relative release remote remove removed rename render rendering replace reply request requested require required requires reset resolution resolve resolved resource resources respond responded response restart result results retry return returned reverse right root row run running runtime " + // i18n: bez tłumaczenia
        "same scheme scope screen section secure security see seek segment send sent separate sequence serialize server service session set setting shared shutdown side signal signature simultaneously size small so socket software some source space specified specify stack stale start started state status step still stop stopped storage store stream string style subsystem succeeded success such support supported surface suspended swap switch symbolic synchronization syntax system table target task temporarily temporary terminated text than that the their them then there these they this thread threads through throw thrown time timed timeout to token too tree tried try trying two type types " +
        "unable unavailable unauthorized unexpected unhandled unique unit unknown unlock unmanaged unnecessary unreachable unrecognized unresolved unsupported until up update updated upper url usage use used useful user uses using valid validation value values variable verification verify version very via view violation virtual visible visual volume wait waiting warning was way were what when where whether which while width will window windows with within without word work working would write writing written wrong xml yet yield you your zero " +
        "localhost errno enoent eacces eperm eio exdev enospc enotempty ebusy erofs eloop enametoolong eexist sigkill sigterm sigsegv exit stderr stdout stdin systemctl journalctl gio udisksctl xdg open rclone restic rsync ssh sftp ftp ftps smb webdav http https tls ssl dbus wayland x11 kwin gtk kde gnome dpi gpu cpu utf ascii unicode hwnd wpf direct3d hresult win32 clsid guid iid " +
        "namespace schema member restriction particle channel please consider constraint supplied asynchronous arrays serialized declaration deserialization serialization serializer serializable members transport entity culture literal underlying byte according converter prohibited decimal reference references inner correct illegal fixed " +
        "whitespace fallback corresponding determined generated associated false parsing ambiguous protection uri ref refer body positive ticks dynamic synchronous mapped concurrent undefined delegate delegates instances might expecting nodes validate halted incompatible legal bits specifies primitive bit padding symbol instruction " +
        "overload headers proxy prefixes encode pipes disable marshalling writable ensure construct conversion span indicate indicated correctly timer payload cookie populate children rpc wrapper opcode resulted applied retrieved attached assemblies visibility past sockets processor redirected routine annotation assigned region comma " +
        "readable setter upgrade writer combined interfaces cryptographic constant decoded minus become exceptions constraints parsed reflection extends prematurely nullable modify initialization inotify absent ioctl desired slot advertise multihop multibyte route semaphores quota died recoverable kill hardware qualified executing " +
        "throwing computed buffers unspecified blocking resolving additional append acquired released beyond threw continuation milliseconds allocation limited vector overflowed keyword resulting real enumerator operating chunk threading acceptable hostname specifying allows unexpectedly disallowed plaintext subset includes incorrectly " +
        "neutral hook floating late fully invoking activation flow callback endian three dynamically wrapped defining managed trace listener numeric eight descriptors retrieve callbacks compiler four effective override username transfer chunked tunnel consumed listen performing renegotiation decryption algorithms delimiter immutable " +
        "malformed transmission incoming parser transform mismatched implementing implicitly higher indices compatibility emit condition pointers tracking utc overlapping acquire mutex around existed labels apartment transition obsolete complement truncate dimension admin suppressed kinds inaccessible representation uninitialized " +
        "serializing obtained alignment problems overrides appropriate normalization chars registration multicast portion garbage completion encoder info ranges correspond requesting downgrade negotiated kerberos impersonation delegation requirement modules sufficient therefore indentation alternative cipher produced submitted " +
        "authorization outstanding respect auto feed occur recursion bus trap core dumped nxdomain resolver lookup broadcast unreachable reachable exhausted stalled lag stat chmod chown mkdir rmdir unlink readlink symlink fuse mount umount nfs cifs btrfs ext4 ntfs exfat vfat xfs mtp udisks polkit pkexec sudo flatpak appimage pacman dpkg " +
        "rpm portal compositor xwayland skia avalonia freerdp xfreerdp vnc nla samba tar zip rar 7z gzip zstd xz sqlite libssh known hosts publickey keyboard interactive " + // i18n: bez tłumaczenia
        // komunikaty polskiego Windows i .NET
        "aby adres adresu adresie argument argumentu być bibliotekę biblioteki bieżący bieżącego błąd błędu błędny było brak chwilowo ciągu czas czasu dane danych dla do dostępny dostęp dostępne dostępu dozwolona dozwolone dysk dysku działa format formatu funkcja funkcji gdy hosta indeks indeksu inny innego innym istnieje istniejące jako jest jeszcze już katalog katalogu katalogiem klasy klucz klucza komputer komputera limit lub ma maszyny metody może można musi na nadal należy nazwa nazwy nazwie nie nieistniejący nieobsługiwany nieoczekiwany niepoprawna niepoprawny nieprawidłowa nieprawidłowe nieprawidłowy nieznany numer obiekt obiektu obsługiwane obsługiwany odczyt odczytu odmowa odmówiono odnaleźć odpowiada odpowiedzi określona określone określonego określonej określony operacja operacji operację otwarty oznacza pamięci parametr parametru plik pliki plików pliku podana podany podczas połączenia połączenie ponieważ poza problem proces procesu program programu przekroczono przekroczony przerwane przestrzeni przez przywilejów pusty rozmiar serwer serwera sieci sieciowa sieciowy składni sprawdź system systemie systemu ścieżka ścieżki tylko typ typu uchwyt uchwytu udało udostępnionego ukończyć urządzenia urządzenie usługa usługi ustawiono uszkodzony utworzyć użyciu użyć używany w wartość wartości wątek wątku wejścia wersja wersji więcej wiersza wskazany wyjątek wykonać wykonania wykonywania wymagana wystarczającej wystąpił wyjścia wywołania z za zajęty zakończona zakończone zakresem zapis zapisu zasobów zasobu zażądanej zbyt zdalny zdalnego zerwane został została zostało zostały żądana żądania żądanej żądanie"; // i18n: bez tłumaczenia

    /// <summary>Słowo z tekstów programu albo systemu, krótka liczba, kod szesnastkowy, a z „AccessDenied” każdy człon osobno.</summary>
    static bool IsPlainWord(string word)
    {
        if (word.All(char.IsAsciiDigit)) return word.Length <= 6;
        if (HexCode().IsMatch(word)) return true;
        var known = Vocabulary.Value;
        if (known.Contains(word)) return true;
        if (word.Length == 1) return true;
        var parts = CamelCase().Matches(word);
        return parts.Count > 1 && parts.Sum(p => p.Length) == word.Length && parts.All(p => p.Value.All(char.IsAsciiDigit) ? p.Length <= 4 : known.Contains(p.Value));
    }

    [GeneratedRegex(@"^0x[0-9a-f]{1,16}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HexCode();

    [GeneratedRegex(@"[A-Z]+(?![a-z])|[A-Z]?[a-z]+|\d+", RegexOptions.CultureInvariant)]
    private static partial Regex CamelCase();
}
