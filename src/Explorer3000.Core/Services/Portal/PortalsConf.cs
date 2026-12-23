using System.Text;
using System.Text.RegularExpressions;

namespace Explorer3000.Services.Portal;

/// <summary>
/// Edycja <c>portals.conf</c> xdg-desktop-portal (od 1.17): klucz <c>org.freedesktop.impl.portal.FileChooser</c>
/// w sekcji <c>[preferred]</c>. Zapisujemy samo <c>explorer3000</c> (bez listy zapasowej): gdy naszego pliku
/// <c>.portal</c> nie ma, xdp sam schodzi do <c>default=…</c>, potem do <c>UseIn</c> i do gtk. Lista
/// <c>explorer3000;gtk</c> w xdp 1.18 przegrałaby z gtk w GNOME (1.18 sortuje backendy, ignorując kolejność).
/// Poprzednia wartość klucza trafia do komentarza i wraca przy wyłączeniu; plik utworzony przez nas jest usuwany.
/// </summary>
public static class PortalsConf
{
    public const string Key = "org.freedesktop.impl.portal.FileChooser";
    public const string Backend = "explorer3000";
    public const string Subdir = "xdg-desktop-portal";
    const string CreatedMarker = "# explorer3000: plik utworzony przez Explorer3000"; // i18n: bez tłumaczenia (znacznik w pliku konfiguracyjnym)
    const string PreviousMarker = "# explorer3000: poprzednio ";
    const string None = "brak";

    /// <summary><c>XDG_CURRENT_DESKTOP</c> → nazwy plików do sprawdzenia: <c>X-Cinnamon</c> → <c>x-cinnamon</c>.</summary>
    public static IReadOnlyList<string> Desktops(string? xdgCurrentDesktop) =>
        (xdgCurrentDesktop ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(d => d.ToLowerInvariant()).Distinct().ToList();

    /// <summary>Katalogi z <c>portals.conf</c> w kolejności, w jakiej szuka ich xdp (pierwszy znaleziony plik wygrywa).</summary>
    public static IReadOnlyList<string> SearchDirs(string configHome, IEnumerable<string> configDirs, string dataHome, IEnumerable<string> dataDirs)
    {
        var dirs = new List<string> { PosixPath.Combine(configHome, Subdir) };
        dirs.AddRange(configDirs.Select(d => PosixPath.Combine(d, Subdir)));
        dirs.Add("/etc/" + Subdir);
        dirs.Add(PosixPath.Combine(dataHome, Subdir));
        dirs.AddRange(dataDirs.Select(d => PosixPath.Combine(d, Subdir)));
        dirs.Add("/usr/share/" + Subdir);
        return dirs.Select(d => PosixPath.Normalize(d)).Distinct().ToList();
    }

    /// <summary>Kandydaci w katalogu: najpierw <c>&lt;pulpit&gt;-portals.conf</c> dla każdego pulpitu, potem <c>portals.conf</c>.</summary>
    public static IEnumerable<string> FileNames(IReadOnlyList<string> desktops) =>
        desktops.Select(d => d + "-portals.conf").Append("portals.conf");

    /// <summary>
    /// Plik, którego xdp naprawdę użyje: pierwszy istniejący z niepustą sekcją <c>[preferred]</c>
    /// (plik bez kluczy w <c>[preferred]</c> xdp pomija). <paramref name="read"/> zwraca treść albo null.
    /// </summary>
    public static (string Path, string Text)? FindEffective(IReadOnlyList<string> dirs, IReadOnlyList<string> desktops, Func<string, string?> read)
    {
        foreach (var dir in dirs)
            foreach (var name in FileNames(desktops))
            {
                var path = PosixPath.Combine(dir, name);
                var text = read(path);
                if (text != null && HasPreferredKeys(text)) return (path, text);
            }
        return null;
    }

    public static bool HasPreferredKeys(string text) => PreferredEntries(SplitLines(text)).Any();

    /// <summary>Wartość klucza w <c>[preferred]</c> (ostatnie wystąpienie, jak w GKeyFile), null gdy brak.</summary>
    public static string? GetValue(string text, string key = Key)
    {
        string? value = null;
        foreach (var (_, k, v) in PreferredEntries(SplitLines(text)))
            if (k == key) value = v;
        return value;
    }

    /// <summary>Czy w tym pliku FileChooser wskazuje na Explorer3000 (pierwszy wpis listy).</summary>
    public static bool IsEnabled(string text) =>
        GetValue(text) is { } v && v.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() == Backend;

    public static bool IsCreatedByUs(string text) => SplitLines(text).Any(l => l.Trim() == CreatedMarker);

    /// <summary>
    /// Nowy plik użytkownika: kopia obowiązującego pliku systemowego (żeby nie zgubić <c>default=…</c>
    /// i innych kluczy) z naszym wpisem. Do 1.20 xdp czyta tylko pierwszy znaleziony plik.
    /// </summary>
    public static string CreateFrom(string? sourceText, string? sourcePath)
    {
        var sb = new StringBuilder();
        sb.Append(CreatedMarker).Append('\n');
        sb.Append("# Okno otwierania i zapisu plików: Explorer3000. Wyłączenie w Explorer3000 (⚙) usuwa ten plik").Append('\n'); // i18n: bez tłumaczenia (treść pliku konfiguracyjnego)
        sb.Append("# albo: explorer3000 --portal-wylacz").Append('\n'); // i18n: bez tłumaczenia
        if (sourcePath != null) sb.Append("# Reszta skopiowana z: ").Append(sourcePath).Append('\n'); // i18n: bez tłumaczenia
        sb.Append('\n');
        sb.Append(string.IsNullOrWhiteSpace(sourceText) ? "[preferred]\n" : StripOurLines(sourceText));
        return Enable(sb.ToString());
    }

    /// <summary>Ustawia nasz backend dla FileChoosera, zapamiętując poprzednią wartość w komentarzu.</summary>
    public static string Enable(string text)
    {
        var lines = SplitLines(text);
        if (IsEnabled(text) && lines.Any(l => l.StartsWith(PreviousMarker, StringComparison.Ordinal) || l.Trim() == CreatedMarker))
            return text;

        int section = lines.FindIndex(l => IsSectionHeader(l, "preferred"));
        if (section < 0)
        {
            if (lines.Count > 0 && lines[^1].Length > 0) lines.Add("");
            lines.Add("[preferred]");
            section = lines.Count - 1;
        }
        var ours = $"{Key}={Backend}";
        var entries = PreferredEntries(lines).Where(e => e.Key == Key).ToList();
        bool created = lines.Any(l => l.Trim() == CreatedMarker);
        bool marked = lines.Any(l => l.StartsWith(PreviousMarker, StringComparison.Ordinal));
        // Wpis z naszym backendem na początku to nie „poprzednia wartość” - wyłączenie nie wyłączyłoby niczego.
        var current = entries.Count > 0 && FirstEntry(entries[^1].Value) != Backend ? lines[entries[^1].Index].Trim() : null;
        if (entries.Count == 0)
            lines.Insert(section + 1, ours);
        else
        {
            // Od końca, żeby indeksy się nie przesuwały.
            for (int i = entries.Count - 1; i >= 1; i--) lines.RemoveAt(entries[i].Index);
            lines[entries[0].Index] = ours;
        }
        if (!created)
        {
            int at = entries.Count > 0 ? entries[0].Index : section + 1;
            if (!marked) lines.Insert(at, PreviousMarker + (current ?? None));
            else if (current != null || entries.Count == 0)
            {
                // Od ostatniego włączenia zmieniono klucz ręcznie: przy wyłączeniu wraca to, co jest teraz.
                int marker = lines.FindIndex(l => l.StartsWith(PreviousMarker, StringComparison.Ordinal));
                lines[marker] = PreviousMarker + (current ?? None);
            }
        }
        return JoinLines(lines);
    }

    /// <summary>
    /// Cofa <see cref="Enable"/>. Null = plik był utworzony przez Explorer3000 i należy go usunąć.
    /// W edytowanym pliku wraca poprzednia linia (albo nasza znika, gdy wcześniej klucza nie było).
    /// </summary>
    public static string? Disable(string text)
    {
        var lines = SplitLines(text);
        if (lines.Any(l => l.Trim() == CreatedMarker)) return null;
        string? previous = null;
        int marker = lines.FindIndex(l => l.StartsWith(PreviousMarker, StringComparison.Ordinal));
        if (marker >= 0)
        {
            previous = lines[marker][PreviousMarker.Length..].Trim();
            lines.RemoveAt(marker);
        }
        var entries = PreferredEntries(lines).Where(e => e.Key == Key && FirstEntry(e.Value) == Backend).ToList();
        for (int i = entries.Count - 1; i >= 0; i--)
        {
            int idx = entries[i].Index;
            if (i == 0 && previous != null && previous != None && previous.StartsWith(Key, StringComparison.Ordinal))
                lines[idx] = previous;
            else
                lines.RemoveAt(idx);
        }
        return JoinLines(lines);
    }

    // ------------------------------------------------------------------ format pliku klucz=wartość

    static string? FirstEntry(string value) => value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();

    static string StripOurLines(string text) => JoinLines(SplitLines(text)
        .Where(l => !l.StartsWith(PreviousMarker, StringComparison.Ordinal) && l.Trim() != CreatedMarker).ToList());

    static List<string> SplitLines(string text) => text.Replace("\r\n", "\n").Split('\n').ToList();

    static string JoinLines(List<string> lines)
    {
        var s = string.Join('\n', lines);
        return s.EndsWith('\n') ? s : s + "\n";
    }

    static bool IsSectionHeader(string line, string? name = null)
    {
        var t = line.Trim();
        if (t.Length < 2 || t[0] != '[' || t[^1] != ']') return false;
        return name == null || t[1..^1].Trim() == name;
    }

    static readonly Regex EntryRx = new(@"^\s*([A-Za-z0-9._\-]+)\s*=\s*(.*?)\s*$", RegexOptions.CultureInvariant);

    /// <summary>Wpisy klucz=wartość z sekcji <c>[preferred]</c> z indeksem linii.</summary>
    static IEnumerable<(int Index, string Key, string Value)> PreferredEntries(List<string> lines)
    {
        bool inPreferred = false;
        for (int i = 0; i < lines.Count; i++)
        {
            var l = lines[i];
            if (IsSectionHeader(l))
            {
                inPreferred = IsSectionHeader(l, "preferred");
                continue;
            }
            if (!inPreferred || l.TrimStart().StartsWith('#')) continue;
            var m = EntryRx.Match(l);
            if (m.Success) yield return (i, m.Groups[1].Value, m.Groups[2].Value);
        }
    }
}

/// <summary>Wersja xdg-desktop-portal i to, co z niej wynika dla naszego backendu.</summary>
public sealed record XdpVersion(int Major, int Minor, int Patch) : IComparable<XdpVersion>
{
    static readonly Regex Rx = new(@"(\d+)\.(\d+)(?:\.(\d+))?", RegexOptions.CultureInvariant);

    /// <summary>Z wyjścia <c>xdg-desktop-portal --version</c>, <c>dpkg-query</c> (<c>1.20.0+ds-2ubuntu1</c>) albo <c>pacman -Q</c>.</summary>
    public static XdpVersion? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var m = Rx.Match(text);
        if (!m.Success) return null;
        return new XdpVersion(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value),
            m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0);
    }

    public int CompareTo(XdpVersion? other) => other == null ? 1 :
        Major != other.Major ? Major.CompareTo(other.Major) :
        Minor != other.Minor ? Minor.CompareTo(other.Minor) :
        Patch.CompareTo(other.Patch);

    public bool AtLeast(int major, int minor, int patch = 0) => CompareTo(new XdpVersion(major, minor, patch)) >= 0;

    /// <summary><c>portals.conf</c> działa od 1.17. Wcześniej (Mint 21: 1.14) backend wybiera <c>UseIn</c>.</summary>
    public bool SupportsPortalsConf => AtLeast(1, 17);

    /// <summary>Pliki <c>.portal</c> z <c>~/.local/share/xdg-desktop-portal/portals</c> - od 1.20.1.</summary>
    public bool ReadsUserPortalFiles => AtLeast(1, 20, 1);

    public override string ToString() => $"{Major}.{Minor}.{Patch}";
}

/// <summary>Treść plików <c>.portal</c> i <c>.service</c> (D-Bus) backendu Explorer3000.</summary>
public static class PortalFiles
{
    public const string BusName = "org.freedesktop.impl.portal.desktop.explorer3000";
    public const string Interface = "org.freedesktop.impl.portal.FileChooser";
    public const string ObjectPath = "/org/freedesktop/portal/desktop";
    public const string PortalFileName = "explorer3000.portal";
    /// <summary>Plik dla xdp &lt; 1.17 (Mint 21) z <c>UseIn</c> - instalowany tylko na życzenie, przez pkexec.</summary>
    public const string LegacyPortalFileName = "explorer3000-mint21.portal";
    public const string ServiceFileName = BusName + ".service";
    public const string Marker = "# Explorer3000";
    public const string PortalFlag = "--portal";

    /// <summary>
    /// Plik <c>.portal</c>. Bez <paramref name="useIn"/> (wersja z pakietu): xdp 1.14 go pomija, a 1.17+ używa
    /// tylko wtedy, gdy <c>portals.conf</c> wskaże <c>explorer3000</c>.
    /// </summary>
    public static string Portal(IReadOnlyList<string>? useIn = null)
    {
        var sb = new StringBuilder();
        sb.Append(Marker).Append(": okno otwierania i zapisu plików (backend xdg-desktop-portal)\n"); // i18n: bez tłumaczenia
        sb.Append("[portal]\n");
        sb.Append("DBusName=").Append(BusName).Append('\n');
        sb.Append("Interfaces=").Append(Interface).Append(";\n");
        if (useIn is { Count: > 0 })
            sb.Append("UseIn=").Append(string.Join(';', useIn.Select(d => new string(d.Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_').ToArray())).Where(d => d.Length > 0))).Append(";\n");
        return sb.ToString();
    }

    /// <summary>
    /// Zapis pliku systemowego jako root: treść na wejściu standardowym, nie przez plik w katalogu użytkownika (ten
    /// dałoby się podmienić na dowiązanie, np. do /etc/shadow, gdy czeka okno hasła).
    /// </summary>
    public const string RootWriteScript = """
        set -eu
        umask 022
        case "$1" in /*) ;; *) exit 2 ;; esac
        mkdir -p -- "${1%/*}"
        rm -f -- "$1.new"
        cat > "$1.new"
        mv -f -- "$1.new" "$1"
        """;

    public static string[] RootWrite(string target) => ["/bin/sh", "-c", RootWriteScript.Replace("\r", ""), "sh", target];

    /// <summary>Plik aktywacji D-Bus: <c>Exec</c> w składni powłoki (cudzysłów, znaki specjalne poprzedzone \).</summary>
    public static string Service(string executable)
    {
        if (!PosixPath.IsAbsolute(executable) || executable.Any(char.IsControl))
            throw new ArgumentException(L.T("Nieprawidłowa ścieżka programu."), nameof(executable));
        var quoted = new StringBuilder("\"");
        foreach (var c in executable)
        {
            if (c is '"' or '\\' or '$' or '`') quoted.Append('\\');
            quoted.Append(c);
        }
        quoted.Append('"');
        return $"{Marker}: okno otwierania i zapisu plików\n[D-BUS Service]\nName={BusName}\nExec={quoted} {PortalFlag}\n"; // i18n: bez tłumaczenia
    }

    /// <summary>Program z linii <c>Exec=</c> (pierwszy argument, z obsługą cudzysłowów); null, gdy brak.</summary>
    public static string? ExecProgram(string serviceText)
    {
        foreach (var raw in serviceText.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            if (!line.StartsWith("Exec=", StringComparison.Ordinal)) continue;
            var s = line[5..].TrimStart();
            var sb = new StringBuilder();
            char quote = '\0';
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (quote == '\0' && char.IsWhiteSpace(c)) break;
                if (c == '\\' && i + 1 < s.Length && quote != '\'') { sb.Append(s[++i]); continue; }
                if ((c == '"' || c == '\'') && (quote == '\0' || quote == c)) { quote = quote == '\0' ? c : '\0'; continue; }
                sb.Append(c);
            }
            return sb.Length > 0 ? sb.ToString() : null;
        }
        return null;
    }

    public static bool IsOurs(string text) => text.Contains(Marker, StringComparison.Ordinal);
}
