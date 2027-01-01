using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>Błąd budowania polecenia (zły adres, użytkownik, port, szablon) - komunikat po polsku dla użytkownika.</summary>
public sealed class HostCommandException(string message) : Exception(message);

/// <summary>
/// Program i lista argumentów, uruchamiane bez powłoki (każdy argument osobno, ProcessStartInfo.ArgumentList).
/// Hasło nigdy nie jest częścią polecenia: przy <see cref="PasswordOnStdin"/> aplikacja podaje je na standardowe wejście.
/// </summary>
public sealed record LaunchCommand(string Program, IReadOnlyList<string> Arguments)
{
    /// <summary>xfreerdp /from-stdin: hasło (i nowa linia) na standardowe wejście, potem zamknięcie wejścia.</summary>
    public bool PasswordOnStdin { get; init; }

    /// <summary>Jedna linia do pokazania (cudzysłowy tylko tam, gdzie argument ma spację albo jest pusty).</summary>
    public string Display => string.Join(" ", new[] { Program }.Concat(Arguments).Select(HostCommand.QuoteForDisplay));
}

/// <summary>Sprawdzone dane hosta dla jednego sposobu połączenia.</summary>
public sealed record HostTarget(string Host, int Port, string User, string? Key, string Name = "")
{
    public bool IsIPv6 => Host.Contains(':');

    /// <summary>Host do adresów i „host:port” (IPv6 w nawiasach kwadratowych).</summary>
    public string HostForUri => IsIPv6 ? "[" + Host + "]" : Host;

    public string HostPort => HostForUri + ":" + Port;
}

/// <summary>
/// Budowanie poleceń dla metod hosta (RDP, VNC, WWW, własny program) i walidacja danych. Czyste funkcje, bez uruchamiania.
/// Zasada: wartości (host, użytkownik, klucz) nigdy nie tworzą nowych argumentów i nie mogą udawać opcji („-…”).
/// </summary>
public static class HostCommand
{
    // ---------------------------------------------------------- walidacja

    /// <summary>Znaki zakazane w nazwie użytkownika (powłoki, cmd.exe, adresy URI).</summary>
    const string UserForbidden = "\"'`$;&|<>(){}[]*?!%^~#,=/:";

    /// <summary>Znaki, które cmd.exe interpretuje mimo cudzysłowów (pliki .bat / .cmd).</summary>
    const string BatchForbidden = "&|<>^%!\"()";

    public static string? CheckHost(string? host)
    {
        if (string.IsNullOrEmpty(host)) return L.T("Host nie ma adresu.");
        if (host.StartsWith('-')) return L.T("Adres hosta nie może zaczynać się od „-”.");
        if (host.Any(c => char.IsWhiteSpace(c) || char.IsControl(c))) return L.T("Adres hosta nie może zawierać spacji ani znaków sterujących.");
        if (host.Length > 253) return L.T("Adres hosta jest za długi.");
        var bare = host.StartsWith('[') && host.EndsWith(']') ? host[1..^1] : host;
        if (bare.Contains(':') || host.StartsWith('['))
        {
            return IPAddress.TryParse(bare, out var ip) && ip.AddressFamily == AddressFamily.InterNetworkV6
                ? null
                : L.T("Nieprawidłowy adres IPv6. Port wpisz w polu „Port”, nie w adresie.");
        }
        foreach (var c in bare)
        {
            if (!char.IsLetterOrDigit(c) && c is not ('.' or '-' or '_'))
                return L.T($"Adres hosta zawiera niedozwolony znak „{c}”. Wpisz samą nazwę albo adres IP (bez http://, ścieżki i portu).");
        }
        return null;
    }

    /// <param name="allowSpaces">RDP: konta Windows typu „Jan Kowalski” (nazwa nie trafia do wiersza poleceń mstsc,
    /// a w Remminie i FreeRDP jest jednym argumentem). Inne odstępy (tabulator itp.) i spacje na brzegach - nadal nie.</param>
    public static string? CheckUser(string? user, bool required, bool allowSpaces = false)
    {
        if (string.IsNullOrEmpty(user)) return required ? L.T("Podaj użytkownika (w hoście albo w tym sposobie połączenia).") : null;
        if (user.StartsWith('-')) return L.T("Nazwa użytkownika nie może zaczynać się od „-”.");
        if (allowSpaces)
        {
            if (user != user.Trim() || user.Any(c => char.IsControl(c) || (char.IsWhiteSpace(c) && c != ' ')))
                return L.T("Nazwa użytkownika nie może zawierać znaków sterujących ani spacji na początku i końcu.");
        }
        else if (user.Any(c => char.IsWhiteSpace(c) || char.IsControl(c))) return L.T("Nazwa użytkownika nie może zawierać spacji ani znaków sterujących.");
        if (user.Length > 256) return L.T("Nazwa użytkownika jest za długa.");
        var bad = user.FirstOrDefault(c => UserForbidden.Contains(c));
        if (bad != '\0') return L.T($"Nazwa użytkownika zawiera niedozwolony znak „{bad}”.");
        return null;
    }

    public static string? CheckPort(int port) => port is < 1 or > 65535 ? L.T("Port musi być liczbą od 1 do 65535.") : null;

    public static string? CheckKeyPath(string? key)
    {
        if (string.IsNullOrEmpty(key)) return null;
        if (key.StartsWith('-')) return L.T("Ścieżka klucza nie może zaczynać się od „-”.");
        if (key.Any(char.IsControl) || key.Contains('"')) return L.T("Ścieżka klucza zawiera niedozwolone znaki.");
        return null;
    }

    public static string? CheckProgram(string? program)
    {
        if (string.IsNullOrWhiteSpace(program)) return L.T("Podaj program do uruchomienia.");
        if (program.StartsWith('-')) return L.T("Nazwa programu nie może zaczynać się od „-”.");
        if (program.Any(char.IsControl) || program.Contains('"')) return L.T("Nazwa programu zawiera niedozwolone znaki (cudzysłów, znaki sterujące).");
        return null;
    }

    static void Throw(string? error)
    {
        if (error != null) throw new HostCommandException(error);
    }

    /// <summary>Host, port, użytkownik i klucz dla metody, po sprawdzeniu. <see cref="HostCommandException"/> przy złych danych.</summary>
    /// <param name="port">Port ustalony wcześniej (np. domyślny własnego rodzaju, <see cref="HostLaunchers.Resolve"/>); null = <see cref="HostEntry.PortFor"/>.</param>
    public static HostTarget Target(HostEntry host, HostMethod method, bool userRequired = false, int? port = null)
    {
        var address = (host.Address ?? "").Trim();
        Throw(CheckHost(address));
        if (address.StartsWith('[')) address = address[1..^1];
        int p = port ?? host.PortFor(method);
        Throw(CheckPort(p));
        var user = (host.UserFor(method) ?? "").Trim();
        Throw(CheckUser(user, userRequired, allowSpaces: method.Kind == HostMethodKind.Rdp));
        var key = string.IsNullOrWhiteSpace(host.KeyPath) ? null : host.KeyPath.Trim();
        Throw(CheckKeyPath(key));
        // Bez „-” na początku: {name} w szablonie może być osobnym argumentem i stałby się opcją programu.
        var name = new string(host.DisplayName.Where(c => !char.IsControl(c)).ToArray()).Trim().TrimStart('-', ' ');
        return new HostTarget(address, p, user, key, name);
    }

    // ---------------------------------------------------------- szablon argumentów

    /// <summary>Jeden argument z szablonu; <see cref="Quoted"/> = był w cudzysłowie (pusty zostaje jako pusty argument).</summary>
    public readonly record struct TemplateArg(string Text, bool Quoted);

    /// <summary>
    /// Dzieli szablon na argumenty: spacje rozdzielają, "…" i '…' grupują (bez cudzysłowów w wyniku),
    /// podwojony cudzysłów w środku = znak cudzysłowu. Ukośnik odwrotny to zwykły znak (ścieżki Windows).
    /// </summary>
    public static List<TemplateArg> SplitTemplate(string? template)
    {
        var result = new List<TemplateArg>();
        if (string.IsNullOrEmpty(template)) return result;
        var sb = new StringBuilder();
        bool inToken = false, quoted = false;
        char quote = '\0';
        for (int i = 0; i < template.Length; i++)
        {
            char c = template[i];
            if (quote != '\0')
            {
                if (c != quote) sb.Append(c);
                else if (i + 1 < template.Length && template[i + 1] == quote)
                {
                    sb.Append(c);
                    i++;
                }
                else quote = '\0';
            }
            else if (char.IsWhiteSpace(c))
            {
                if (!inToken) continue;
                result.Add(new TemplateArg(sb.ToString(), quoted));
                sb.Clear();
                inToken = quoted = false;
            }
            else if (c is '"' or '\'')
            {
                quote = c;
                inToken = quoted = true;
            }
            else
            {
                if (char.IsControl(c)) throw new HostCommandException(L.T("W argumentach jest niewidoczny znak, np. koniec wiersza. Wpisz je jeszcze raz."));
                sb.Append(c);
                inToken = true;
            }
        }
        if (quote != '\0') throw new HostCommandException(L.T("W argumentach brakuje drugiego cudzysłowu."));
        if (inToken) result.Add(new TemplateArg(sb.ToString(), quoted));
        return result;
    }

    static readonly Regex Placeholder = new(@"\{(host|address|name|port|user|key)\}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static IReadOnlyDictionary<string, string> Values(HostTarget t) => new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["host"] = t.Host,
        ["address"] = t.Host,
        ["name"] = t.Name, // nazwa hosta z listy (np. „NAS w piwnicy”)
        ["port"] = t.Port.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["user"] = t.User,
        ["key"] = t.Key ?? "",
    };

    /// <summary>
    /// Najpierw podział szablonu, potem podstawienie zmiennych wewnątrz każdego argumentu (jedno przejście:
    /// wartość z „{port}” w środku nie jest rozwijana drugi raz). Argument, który był samą zmienną bez cudzysłowu
    /// i wyszedł pusty (np. {key} bez klucza), znika. Wartość nigdy nie tworzy dodatkowego argumentu.
    /// </summary>
    public static List<string> ExpandTemplate(string? template, IReadOnlyDictionary<string, string> values)
    {
        var args = new List<string>();
        foreach (var a in SplitTemplate(template))
        {
            var text = Placeholder.Replace(a.Text, m => values.TryGetValue(m.Groups[1].Value, out var v) ? v : m.Value);
            if (text.Length == 0 && !a.Quoted) continue;
            args.Add(text);
        }
        return args;
    }

    // ---------------------------------------------------------- RDP

    /// <summary>Windows: mstsc.exe /v:host:port. Hasło: poświadczenie TERMSRV/host w Menedżerze poświadczeń (nie w argumentach).</summary>
    public static LaunchCommand Mstsc(string mstscPath, HostTarget t) => new(mstscPath, new[] { "/v:" + t.HostPort });

    /// <summary>Nazwa poświadczenia, którego szuka mstsc (bez portu).</summary>
    public static string RdpCredentialTarget(HostTarget t) => "TERMSRV/" + t.Host;

    /// <summary>Remmina: remmina -c rdp://user@host:port (albo vnc://). Hasło pyta Remmina.</summary>
    public static LaunchCommand Remmina(string remminaPath, string scheme, HostTarget t) =>
        new(remminaPath, new[] { "-c", RemminaUri(scheme, t) });

    public static string RemminaUri(string scheme, HostTarget t) =>
        $"{scheme}://{(t.User.Length > 0 ? Uri.EscapeDataString(t.User) + "@" : "")}{t.HostPort}";

    /// <summary>
    /// FreeRDP: /v:host:port /u:user /from-stdin i zaufanie przy pierwszym połączeniu do certyfikatu
    /// (FreeRDP 3: /cert:tofu, FreeRDP 2: /cert-tofu) - bez tego pytanie o certyfikat czytałoby hasło ze standardowego wejścia.
    /// Hasło tylko na standardowe wejście, nigdy /p:. Z /from-stdin FreeRDP pyta o wszystko, czego nie dostał: bez /d: pierwszą
    /// linię (hasło) bierze za domenę i przerywa połączenie. Tylko „FIRMA\jan” niesie domenę sam.
    /// </summary>
    public static LaunchCommand FreeRdp(string path, HostTarget t, int majorVersion)
    {
        Throw(CheckUser(t.User, required: true, allowSpaces: true));
        var args = new List<string> { "/v:" + t.HostPort, "/u:" + t.User };
        if (!t.User.Contains('\\')) args.Add("/d:");
        args.AddRange(["/from-stdin", majorVersion >= 3 ? "/cert:tofu" : "/cert-tofu"]);
        return new LaunchCommand(path, args.ToArray())
        {
            PasswordOnStdin = true,
        };
    }

    /// <summary>Główna wersja z wyjścia „xfreerdp /version” („This is FreeRDP version 2.11.5 (…)”).</summary>
    public static int? ParseFreeRdpMajor(string? output)
    {
        if (output == null) return null;
        var m = Regex.Match(output, @"FreeRDP version (\d+)\.", RegexOptions.IgnoreCase);
        return m.Success ? int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : null;
    }

    // ---------------------------------------------------------- VNC

    /// <summary>TightVNC / TigerVNC / RealVNC / UltraVNC: host::port (pełny port, nie numer ekranu).</summary>
    public static LaunchCommand VncViewer(string path, HostTarget t) => new(path, new[] { t.HostForUri + "::" + t.Port });

    /// <summary>gvncviewer (gtk-vnc) zna tylko „host:ekran” (port 5900 + ekran).</summary>
    public static LaunchCommand GVncViewer(string path, HostTarget t)
    {
        if (t.Port is < 5900 or > 5999) throw new HostCommandException(L.T("gvncviewer łączy się tylko z portami 5900–5999. Zainstaluj Remmina albo vncviewer (TigerVNC)."));
        return new LaunchCommand(path, new[] { t.HostForUri + ":" + (t.Port - 5900) });
    }

    // ---------------------------------------------------------- własny program

    /// <summary>Domyślne argumenty, gdy metoda RDP/VNC ma własny program bez argumentów.</summary>
    public static string DefaultTemplate(HostMethodKind kind) => kind switch
    {
        HostMethodKind.Rdp => "/v:{host}:{port}",
        HostMethodKind.Vnc => HostViewerSettings.DefaultVncArguments,
        _ => "",
    };

    /// <summary>Program z bazy hostów (własny albo zamiast domyślnego RDP/VNC) - wymaga zatwierdzenia przed uruchomieniem.</summary>
    public static bool NeedsApproval(HostMethod m) =>
        m.Kind == HostMethodKind.Custom || (m.Kind is HostMethodKind.Rdp or HostMethodKind.Vnc && !string.IsNullOrWhiteSpace(m.Program));

    /// <summary>Program i szablon argumentów metody (to, co zatwierdza użytkownik).</summary>
    public static (string Program, string Template) MethodCommand(HostMethod m)
    {
        var program = (m.Program ?? "").Trim();
        var template = string.IsNullOrWhiteSpace(m.Arguments) ? DefaultTemplate(m.Kind) : m.Arguments!;
        return (program, template);
    }

    /// <summary>
    /// Program z szablonem: podział, podstawienie, kontrola. Dla .bat / .cmd (cmd.exe czyta argumenty po swojemu)
    /// wartości nie mogą mieć znaków specjalnych cmd.
    /// </summary>
    public static LaunchCommand Custom(string program, string? template, HostTarget t)
    {
        program = (program ?? "").Trim();
        Throw(CheckProgram(program));
        var values = Values(t);
        if (IsBatchFile(program))
        {
            var used = Placeholder.Matches(template ?? "").Select(m => m.Groups[1].Value.ToLowerInvariant()).Distinct();
            foreach (var name in used)
            {
                var bad = values[name].FirstOrDefault(c => BatchForbidden.Contains(c));
                if (bad != '\0') throw new HostCommandException(L.T($"Wartość {"{" + name + "}"} zawiera znak „{bad}”, którego nie można bezpiecznie przekazać do pliku .bat/.cmd."));
            }
        }
        return new LaunchCommand(program, ExpandTemplate(template, values));
    }

    public static bool IsBatchFile(string program)
    {
        var ext = Path.GetExtension(program.Trim());
        return ext.Equals(".bat", StringComparison.OrdinalIgnoreCase) || ext.Equals(".cmd", StringComparison.OrdinalIgnoreCase);
    }

    // ---------------------------------------------------------- WWW

    /// <summary>
    /// Adres strony: <see cref="HostMethod.Url"/> (bez schematu = https://) albo https://adres[:port]
    /// (http dla portu 80). Dozwolone tylko http i https.
    /// </summary>
    public static Uri WebUrl(HostEntry host, HostMethod method)
    {
        var raw = method.Url?.Trim();
        if (!string.IsNullOrEmpty(raw))
        {
            if (raw.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
                throw new HostCommandException(L.T("Adres strony nie może zawierać spacji ani znaków sterujących."));
            if (!raw.Contains("://")) raw = "https://" + raw;
            if (!Uri.TryCreate(raw, UriKind.Absolute, out var u) || (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) || string.IsNullOrEmpty(u.Host))
                throw new HostCommandException(L.T("Dozwolone są tylko adresy stron http:// i https://."));
            return u;
        }
        var address = (host.Address ?? "").Trim();
        Throw(CheckHost(address));
        if (address.StartsWith('[')) address = address[1..^1];
        int port = host.PortFor(method);
        Throw(CheckPort(port));
        var t = new HostTarget(address, port, "", null);
        var scheme = port == 80 ? "http" : "https";
        var text = port is 80 or 443 ? $"{scheme}://{t.HostForUri}/" : $"{scheme}://{t.HostPort}/";
        if (!Uri.TryCreate(text, UriKind.Absolute, out var built)) throw new HostCommandException(L.T("Nie udało się zbudować adresu strony."));
        return built;
    }

    // ---------------------------------------------------------- pomocnicze

    public static string QuoteForDisplay(string a) =>
        a.Length == 0 || a.Any(c => char.IsWhiteSpace(c) || c is '"' or '\'') ? "\"" + a.Replace("\"", "\"\"") + "\"" : a;
}

/// <summary>
/// Zatwierdzanie poleceń z bazy hostów. Skrót to HMAC-SHA256 kluczem zapisanym tylko na tym komputerze,
/// więc baza od kogoś innego (z gotowym „zatwierdzeniem”) i tak wymaga potwierdzenia.
/// </summary>
public static class LaunchApproval
{
    public const string KeyFileName = "launch-approval.key";

    public static string Hash(byte[] key, HostMethodKind kind, string program, string template)
    {
        var payload = Encoding.UTF8.GetBytes($"e3k-launch-v1\n{kind}\n{program}\n{template}");
        return "v1:" + Convert.ToHexString(HMACSHA256.HashData(key, payload)).ToLowerInvariant();
    }

    public static bool Matches(byte[] key, string? stored, HostMethodKind kind, string program, string template)
    {
        if (string.IsNullOrEmpty(stored)) return false;
        var expected = Encoding.ASCII.GetBytes(Hash(key, kind, program, template));
        var actual = Encoding.ASCII.GetBytes(stored);
        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    /// <summary>
    /// Klucz z pliku w folderze konfiguracji (tworzy nowy, prawa 600 na Linuksie). Null, gdy się nie da -
    /// wtedy aplikacja używa klucza tylko na czas sesji (zatwierdzenie nie przetrwa restartu).
    /// </summary>
    public static byte[]? LoadOrCreateKey(string dir)
    {
        try
        {
            var path = Path.Combine(dir, KeyFileName);
            if (File.Exists(path))
            {
                var existing = Convert.FromBase64String(File.ReadAllText(path).Trim());
                if (existing.Length >= 32) return existing;
            }
            var key = RandomNumberGenerator.GetBytes(32);
            SafeFile.Write(path, Encoding.ASCII.GetBytes(Convert.ToBase64String(key)));
            return key;
        }
        catch
        {
            return null;
        }
    }
}

/// <summary>Wyszukiwanie programów do połączeń (funkcje z podmienianym dostępem do plików - testowalne).</summary>
public static class HostTools
{
    /// <summary>Miejsca tvnviewer.exe: Program Files i Program Files (x86).</summary>
    public static IEnumerable<string> TightVncCandidates(Func<string, string?> env) =>
        new[] { "ProgramFiles", "ProgramW6432", "ProgramFiles(x86)" }
            .Select(env).Where(d => !string.IsNullOrEmpty(d)).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(d => Path.Combine(d!, "TightVNC", "tvnviewer.exe"));

    /// <summary>Inne znane przeglądarki VNC na Windows (do podpowiedzi w ustawieniach).</summary>
    public static IEnumerable<(string Name, string Path)> OtherVncCandidates(Func<string, string?> env)
    {
        foreach (var d in new[] { "ProgramFiles", "ProgramW6432", "ProgramFiles(x86)" }.Select(env)
                     .Where(d => !string.IsNullOrEmpty(d)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            yield return ("RealVNC Viewer", Path.Combine(d!, "RealVNC", "VNC Viewer", "vncviewer.exe"));
            yield return ("UltraVNC", Path.Combine(d!, "uvnc bvba", "UltraVNC", "vncviewer.exe"));
            yield return ("TigerVNC", Path.Combine(d!, "TigerVNC", "vncviewer.exe"));
        }
    }

    public static string? FirstExisting(IEnumerable<string> candidates, Func<string, bool> exists) =>
        candidates.FirstOrDefault(c => !string.IsNullOrEmpty(c) && exists(c));

    /// <summary>
    /// Program po nazwie w PATH (albo ścieżka, jeśli podana z folderem). Windows: dokleja .exe / .com / .bat / .cmd.
    /// Bez szukania w bieżącym folderze.
    /// </summary>
    public static string? Resolve(string program, string? pathVariable, bool windows, Func<string, bool> exists)
    {
        program = program.Trim();
        if (program.Length == 0) return null;
        string[] exts = windows && Path.GetExtension(program).Length == 0 ? new[] { ".exe", ".com", ".bat", ".cmd" } : new[] { "" };
        bool hasDir = program.Contains('/') || (windows && program.Contains('\\'));
        if (hasDir || Path.IsPathRooted(program))
            return exts.Select(e => program + e).FirstOrDefault(exists);
        foreach (var dir in (pathVariable ?? "").Split(windows ? ';' : ':', StringSplitOptions.RemoveEmptyEntries))
        {
            var d = dir.Trim().Trim('"');
            bool rooted = windows ? Path.IsPathRooted(d) && d.Length >= 2 && (d[1] == ':' || d.StartsWith(@"\\")) : d.StartsWith('/');
            if (!rooted) continue; // względne wpisy w PATH = bieżący folder: pomijamy
            char sep = windows ? '\\' : '/';
            foreach (var e in exts)
            {
                var p = d.TrimEnd(sep) + sep + program + e;
                if (exists(p)) return p;
            }
        }
        return null;
    }

    /// <summary>Foldery wtyczek Remminy (Debian/Ubuntu/Mint: /usr/lib/&lt;arch&gt;/remmina/plugins).</summary>
    public static IEnumerable<string> RemminaPluginDirs(IEnumerable<string> multiarchLibDirs) =>
        multiarchLibDirs.Select(d => Path.Combine(d, "remmina", "plugins"))
            .Concat(new[] { "/usr/lib/remmina/plugins", "/usr/lib64/remmina/plugins", "/usr/local/lib/remmina/plugins" })
            .Select(p => p.Replace('\\', '/'));

    /// <summary>
    /// Czy Remmina ma wtyczkę protokołu (remmina-plugin-rdp / -vnc). Gdy żadnego folderu wtyczek nie widać
    /// (inna instalacja, np. Flatpak), zakładamy, że tak - Remmina sama powie, czego brakuje.
    /// </summary>
    public static bool RemminaHasPlugin(string protocol, IEnumerable<string> pluginDirs, Func<string, bool> dirExists, Func<string, bool> fileExists)
    {
        var dirs = pluginDirs.Where(dirExists).ToList();
        if (dirs.Count == 0) return true;
        return dirs.Any(d => fileExists(Path.Combine(d, $"remmina-plugin-{protocol}.so").Replace('\\', '/')));
    }
}
