using System.Text;

namespace Explorer3000.Services;

/// <summary>Program z pliku <c>.desktop</c> (Linux, specyfikacja freedesktop Desktop Entry).</summary>
/// <param name="WindowClass"><c>StartupWMClass</c>: jak program nazywa swoje okna, gdy inaczej niż plik .desktop.</param>
public sealed record DesktopApp(string Id, string Name, string Exec, IReadOnlyList<string> MimeTypes, bool Terminal, string Path, string? WindowClass = null);

/// <summary>
/// Programy zainstalowane w systemie (pliki <c>.desktop</c>): lista edytorów tekstu i składanie polecenia z pola
/// <c>Exec</c> jako listy argumentów (bez powłoki) - do „Edytuj” i „Edytuj w…” na Linuksie.
/// </summary>
public static class DesktopApps
{
    /// <summary>Foldery <c>applications</c> w kolejności ważności (użytkownik przed systemem, jak w specyfikacji).</summary>
    public static IEnumerable<string> ApplicationDirs()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var dataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        yield return System.IO.Path.Combine(string.IsNullOrEmpty(dataHome) ? System.IO.Path.Combine(home, ".local", "share") : dataHome, "applications");
        var dataDirs = Environment.GetEnvironmentVariable("XDG_DATA_DIRS");
        var dirs = string.IsNullOrEmpty(dataDirs) ? ["/usr/local/share", "/usr/share"] : dataDirs.Split(':', StringSplitOptions.RemoveEmptyEntries);
        foreach (var d in dirs) yield return System.IO.Path.Combine(d, "applications");
        yield return "/var/lib/flatpak/exports/share/applications";
        yield return System.IO.Path.Combine(home, ".local", "share", "flatpak", "exports", "share", "applications");
    }

    /// <summary>
    /// Wszystkie widoczne programy (bez NoDisplay / Hidden, bez programów, których <c>TryExec</c> nie ma).
    /// Ten sam identyfikator w kilku folderach - wygrywa pierwszy (użytkownika).
    /// </summary>
    public static List<DesktopApp> All(IEnumerable<string>? dirs = null)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<DesktopApp>();
        foreach (var dir in (dirs ?? ApplicationDirs()).Distinct())
        {
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(dir, "*.desktop", SearchOption.AllDirectories).ToList(); }
            catch { continue; }
            foreach (var file in files)
            {
                // Identyfikator: ścieżka względem folderu z „/” zamienionym na „-” (np. kde4/kate.desktop → kde4-kate.desktop).
                var id = System.IO.Path.GetRelativePath(dir, file).Replace('/', '-');
                if (!seen.Add(id)) continue;
                try
                {
                    if (Parse(File.ReadLines(file), id, file) is { } app) list.Add(app);
                }
                catch { }
            }
        }
        return list;
    }

    /// <summary>Sekcja [Desktop Entry]; null = ukryty, nie aplikacja albo bez Exec.</summary>
    public static DesktopApp? Parse(IEnumerable<string> lines, string id, string path = "")
    {
        bool inMain = false;
        string? name = null, localName = null, exec = null, type = null, tryExec = null, windowClass = null;
        bool hidden = false, terminal = false;
        var mimes = new List<string>();
        var lang = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.StartsWith('['))
            {
                inMain = line == "[Desktop Entry]";
                continue;
            }
            if (!inMain || line.StartsWith('#')) continue;
            int eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim();
            switch (key)
            {
                case "Name": name = value; break;
                case "Exec": exec = Unescape(value); break;
                case "Type": type = value; break;
                case "TryExec": tryExec = value; break;
                case "StartupWMClass": windowClass = value; break;
                case "NoDisplay" or "Hidden": hidden |= value.Equals("true", StringComparison.OrdinalIgnoreCase); break;
                case "Terminal": terminal = value.Equals("true", StringComparison.OrdinalIgnoreCase); break; // i18n: bez tłumaczenia
                case "MimeType": mimes.AddRange(value.Split(';', StringSplitOptions.RemoveEmptyEntries)); break;
                default:
                    if (key == $"Name[{lang}]") localName = value;
                    break;
            }
        }
        // Puste Exec: poleceniem zostałby sam plik, więc „Edytuj w…” uruchomiłoby np. skrypt zamiast go otworzyć.
        if (hidden || string.IsNullOrWhiteSpace(exec) || (type != null && type != "Application")) return null;
        if (tryExec != null && !ExecutableExists(tryExec)) return null;
        return new DesktopApp(id, localName ?? name ?? id, exec, mimes, terminal, path, windowClass);
    }

    /// <summary>
    /// Nazwy (małymi literami), po których widać, że okno należy do programu: identyfikator .desktop, jego ostatni
    /// człon, <c>StartupWMClass</c> i nazwa programu z Exec. Obsidian 1.16 ma plik <c>obsidian.desktop</c>, a okno
    /// <c>md.obsidian.Obsidian</c>.
    /// </summary>
    public static List<string> WindowKeys(DesktopApp app)
    {
        var keys = new List<string>();
        void Add(string? k)
        {
            if (!string.IsNullOrWhiteSpace(k) && !keys.Contains(k.ToLowerInvariant())) keys.Add(k.ToLowerInvariant());
        }
        var id = app.Id.EndsWith(".desktop", StringComparison.OrdinalIgnoreCase) ? app.Id[..^8] : app.Id;
        Add(id);
        Add(id.Split('.')[^1]);
        Add(app.WindowClass);
        var argv = SplitExec(app.Exec);
        if (argv.Count > 0 && System.IO.Path.GetFileName(argv[0]) is var exe && exe is not ("flatpak" or "env" or "sh" or "bash" or "snap")) Add(exe);
        return keys;
    }

    /// <summary>Ucieczki wartości napisowej ze specyfikacji (<c>\s \n \t \r \\</c>), przed podziałem Exec na słowa.</summary>
    static string Unescape(string value)
    {
        if (!value.Contains('\\')) return value;
        var sb = new StringBuilder();
        for (int i = 0; i < value.Length; i++)
        {
            if (value[i] == '\\' && i + 1 < value.Length && "sntr\\".IndexOf(value[i + 1]) is var at and >= 0)
            {
                sb.Append(" \n\t\r\\"[at]);
                i++;
            }
            else sb.Append(value[i]);
        }
        return sb.ToString();
    }

    static bool ExecutableExists(string program)
    {
        if (program.Contains('/')) return File.Exists(program);
        var path = Environment.GetEnvironmentVariable("PATH") ?? "/usr/bin:/bin";
        return path.Split(':', StringSplitOptions.RemoveEmptyEntries).Any(d => File.Exists(System.IO.Path.Combine(d, program)));
    }

    /// <summary>Edytory tekstu: programy, które deklarują <c>text/plain</c>, po nazwie.</summary>
    public static List<DesktopApp> TextEditors(IEnumerable<DesktopApp> apps) =>
        apps.Where(a => a.MimeTypes.Contains("text/plain", StringComparer.OrdinalIgnoreCase))
            .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>
    /// Polecenie z pola Exec dla jednego pliku: słowa według reguł cytowania specyfikacji, <c>%f %F %u %U</c> = plik
    /// (jako osobny argument - nazwa nigdy nie trafia do powłoki), pozostałe kody (<c>%i %c %k</c>…) pominięte,
    /// <c>%%</c> = „%”. Gdy Exec nie ma miejsca na plik, plik dopisany na końcu.
    /// </summary>
    public static List<string> BuildArgv(string exec, string file)
    {
        var words = SplitExec(exec);
        var argv = new List<string>();
        bool placed = false;
        foreach (var w in words)
        {
            if (w is "%f" or "%F" or "%u" or "%U")
            {
                if (!placed) argv.Add(file);
                placed = true;
                continue;
            }
            if (w.Length == 2 && w[0] == '%') continue; // %i, %c, %k i przestarzałe kody
            var sb = new StringBuilder();
            for (int i = 0; i < w.Length; i++)
            {
                if (w[i] == '%' && i + 1 < w.Length)
                {
                    char c = w[++i];
                    if (c == '%') sb.Append('%');
                    else if (c is 'f' or 'F' or 'u' or 'U' && !placed)
                    {
                        sb.Append(file);
                        placed = true;
                    }
                    continue;
                }
                sb.Append(w[i]);
            }
            if (sb.Length > 0) argv.Add(sb.ToString());
        }
        if (!placed) argv.Add(file);
        return argv;
    }

    /// <summary>
    /// Polecenia dla kilku plików: <c>%F</c> / <c>%U</c> - jedno wywołanie ze wszystkimi plikami, <c>%f</c> / <c>%u</c>
    /// albo brak kodu - osobne wywołanie dla każdego pliku (jak w specyfikacji).
    /// </summary>
    public static List<List<string>> BuildArgvs(string exec, IReadOnlyList<string> files)
    {
        if (files.Count == 0) return new();
        var words = SplitExec(exec);
        int multi = words.FindIndex(w => w is "%F" or "%U");
        if (multi < 0) return files.Select(f => BuildArgv(exec, f)).ToList();
        var argv = BuildArgv(exec, files[0]);
        // BuildArgv wstawia pierwszy plik w miejscu %F / %U; pozostałe zaraz za nim.
        int at = argv.IndexOf(files[0]);
        argv.InsertRange(at + 1, files.Skip(1));
        return [argv];
    }

    /// <summary>Podział Exec na słowa: spacje rozdzielają, w „…” działają ucieczki <c>\" \` \$ \\</c>.</summary>
    public static List<string> SplitExec(string exec)
    {
        var words = new List<string>();
        var sb = new StringBuilder();
        bool quoted = false, any = false;
        for (int i = 0; i < exec.Length; i++)
        {
            char c = exec[i];
            if (quoted)
            {
                if (c == '\\' && i + 1 < exec.Length && exec[i + 1] is '"' or '`' or '$' or '\\') sb.Append(exec[++i]);
                else if (c == '"') quoted = false;
                else sb.Append(c);
            }
            else if (c == '"')
            {
                quoted = true;
                any = true;
            }
            else if (c == ' ' || c == '\t')
            {
                if (sb.Length > 0 || any) words.Add(sb.ToString());
                sb.Clear();
                any = false;
            }
            else sb.Append(c);
        }
        if (sb.Length > 0 || any) words.Add(sb.ToString());
        return words;
    }

    /// <summary>
    /// Wygląda na plik tekstowy (do pokazania „Edytuj”): brak bajtu zerowego w pierwszych 8 KB. Pusty plik też.
    /// </summary>
    public static bool LooksLikeText(string path)
    {
        try
        {
            Span<byte> buf = stackalloc byte[8192];
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1);
            int n = fs.Read(buf);
            return buf[..n].IndexOf((byte)0) < 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Klucz przypisania edytora: rozszerzenie małymi literami z kropką („.sh”), bez rozszerzenia - nazwa pliku.</summary>
    public static string EditorKey(string fileName)
    {
        var ext = System.IO.Path.GetExtension(fileName);
        return (ext.Length > 0 ? ext : fileName).ToLowerInvariant();
    }
}
