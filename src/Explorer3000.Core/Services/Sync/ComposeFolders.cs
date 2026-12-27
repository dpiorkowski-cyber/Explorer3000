using System.Text;
using System.Text.RegularExpressions;

namespace Explorer3000.Services.Sync;

/// <summary>Folder komputera, który plik compose podłącza pełną ścieżką.</summary>
/// <param name="Path">Ścieżka po podstawieniu zmiennych, a gdy zmiennej nie ma - zapis z pliku.</param>
/// <param name="Variable">Zmienna, od której ścieżka się zaczyna (zmienia się ją w <c>.env</c>), albo null - ścieżka stoi w pliku compose.</param>
/// <param name="Known">False: zmiennej nie ma ani w <c>.env</c>, ani jako wartości domyślnej.</param>
public sealed record ComposeFolder(string Path, string? Variable, bool Known);

/// <summary>
/// Foldery komputera w pliku compose. Liczą się tylko podłączone wolumeny (listy <c>volumes:</c>, także w blokach
/// <c>x-…</c>, i <c>device:</c>) po podstawieniu zmiennych z <c>.env</c>: argumenty poleceń to ścieżki w kontenerze, a
/// ścieżka względna po przywróceniu prowadzi do nowego folderu.
/// </summary>
public static partial class ComposeFolders
{
    [GeneratedRegex(@"^(?<key>[\w.-]+|""[^""]*""|'[^']*')\s*:(?:\s+(?<value>.*))?$")]
    private static partial Regex KeyLine();

    [GeneratedRegex(@"\bsource\s*:\s*(?<value>""[^""]*""|'[^']*'|(?:\$\{[^}]*\}|[^,}])+)")]
    private static partial Regex InlineSource();

    /// <summary>Pliki compose z etykiety <c>config_files</c>, względem katalogu projektu; pusta lista, gdy któryś leży poza nim.</summary>
    public static List<string> Used(string workDir, string label)
    {
        var work = workDir.TrimEnd('/') + "/";
        var files = new List<string>();
        foreach (var f in label.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var path = f.StartsWith(work, StringComparison.Ordinal) ? f[work.Length..] : f.StartsWith("./", StringComparison.Ordinal) ? f[2..] : f;
            if (path.StartsWith('/') || path.Split('/').Contains("..")) return new();
            files.Add(path);
        }
        return files;
    }

    /// <summary>Zmienne z pliku <c>.env</c>, tak jak czyta je compose (cudzysłowy, komentarze, <c>export</c>).</summary>
    public static Dictionary<string, string> Env(string text)
    {
        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("export ", StringComparison.Ordinal)) line = line[7..].TrimStart();
            int eq = line.IndexOf('=');
            if (eq <= 0 || line[0] == '#') continue;
            env[line[..eq].TrimEnd()] = Scalar(line[(eq + 1)..]);
        }
        return env;
    }

    public static List<ComposeFolder> Find(string compose, IReadOnlyDictionary<string, string> env)
    {
        var found = new List<ComposeFolder>();
        string owner = "";
        int item = -1; // wcięcie ostatniego elementu listy: dalsze, głębsze wiersze należą do niego
        foreach (var raw in compose.Replace("\r", "").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            int indent = raw.Length - raw.TrimStart().Length;
            bool mounts = owner == "volumes" || owner.StartsWith("x-", StringComparison.Ordinal);
            if (line[0] == '-' && (line.Length == 1 || line[1] == ' '))
            {
                item = indent;
                if (!mounts) continue;
                line = line[1..].TrimStart();
                if (line.StartsWith('{')) Long(InlineSource().Match(line).Groups["value"].Value);
                else if (KeyLine().Match(line) is { Success: true } first) Property(first);
                else Short(Scalar(line));
                continue;
            }
            if (KeyLine().Match(line) is not { Success: true } key) continue;
            if (item >= 0 && indent > item)
            {
                if (mounts) Property(key);
                continue;
            }
            item = -1;
            owner = key.Groups["key"].Value.Trim('"', '\'');
            var value = key.Groups["value"].Value;
            if (owner == "device") Long(value);
            else if (owner == "volumes" && value.StartsWith('['))
                foreach (var entry in Entries(value)) Short(Scalar(entry));
        }
        return found.DistinctBy(f => f.Path).ToList();

        void Property(Match m)
        {
            if (m.Groups["key"].Value is "source" or "src") Long(m.Groups["value"].Value);
        }

        void Long(string value)
        {
            if (Scalar(value) is { Length: > 0 } source) Add(source);
        }

        // „folder:/w/kontenerze[:opcje]”. Bez drugiej części to wolumen bez nazwy, a nie folder komputera.
        void Short(string entry)
        {
            int colon = Outside(entry, ':');
            if (colon > 0 && Expand(entry[(colon + 1)..], env, out _).StartsWith('/')) Add(entry[..colon]);
        }

        void Add(string source)
        {
            var path = Expand(source, env, out var missing);
            var variable = source.StartsWith('$') ? Variable(source) : null;
            if (missing) found.Add(new(source, variable, false));
            else if (path.Length > 0 && path[0] is '/' or '~' && !IsSystem(path)) found.Add(new(path, variable, true));
        }
    }

    /// <summary>Zegar, gniazda i urządzenia: wspólne z natury, aplikacja nie trzyma w nich danych.</summary>
    static bool IsSystem(string path) =>
        path is "/etc/localtime" or "/etc/timezone" || path.EndsWith(".sock", StringComparison.Ordinal)
        || new[] { "/dev/", "/proc/", "/sys/" }.Any(p => (path + "/").StartsWith(p, StringComparison.Ordinal));

    /// <summary>Wartość bez cudzysłowów i komentarza na końcu.</summary>
    static string Scalar(string value)
    {
        value = value.Trim();
        if (value.Length > 1 && value[0] is '"' or '\'' && value.IndexOf(value[0], 1) is > 0 and var end) return value[1..end];
        int comment = value.StartsWith('#') ? 0 : value.IndexOf(" #", StringComparison.Ordinal);
        return comment < 0 ? value : value[..comment].TrimEnd();
    }

    /// <summary>Elementy listy zapisanej w jednym wierszu: <c>[a, "b"]</c>.</summary>
    static IEnumerable<string> Entries(string list)
    {
        var rest = list[1..];
        int close = Outside(rest, ']');
        if (close >= 0) rest = rest[..close];
        while (rest.Length > 0)
        {
            int comma = Outside(rest, ',');
            yield return comma < 0 ? rest : rest[..comma];
            rest = comma < 0 ? "" : rest[(comma + 1)..];
        }
    }

    /// <summary>Pierwsze wystąpienie znaku poza <c>${…}</c> albo -1.</summary>
    static int Outside(string s, char what)
    {
        int depth = 0;
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '{' && i > 0 && s[i - 1] == '$') depth++;
            else if (s[i] == '}' && depth > 0) depth--;
            else if (s[i] == what && depth == 0) return i;
        }
        return -1;
    }

    static string Variable(string s) => new(s.SkipWhile(c => c is '$' or '{').TakeWhile(c => char.IsAsciiLetterOrDigit(c) || c == '_').ToArray());

    /// <summary>Podstawia zmienne jak compose: <c>$A</c>, <c>${A}</c>, <c>${A:-domyślna}</c>, <c>${A:?błąd}</c>, <c>${A:+zamiast}</c>, <c>$$</c>.</summary>
    /// <param name="missing">Zmiennej nie ma w <paramref name="env"/> i plik nie podaje domyślnej.</param>
    internal static string Expand(string s, IReadOnlyDictionary<string, string> env, out bool missing) => Expand(s, env, 0, out missing);

    static string Expand(string s, IReadOnlyDictionary<string, string> env, int depth, out bool missing)
    {
        missing = false;
        if (depth > 8) return s; // zmienna wskazująca samą siebie
        var text = new StringBuilder();
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] != '$' || i + 1 == s.Length)
            {
                text.Append(s[i]);
                continue;
            }
            if (s[i + 1] == '$')
            {
                text.Append('$');
                i++;
                continue;
            }
            bool braces = s[i + 1] == '{';
            var rest = s[(i + (braces ? 2 : 1))..];
            var name = Variable(rest);
            int end = braces ? Outside(rest, '}') : name.Length;
            if (name.Length == 0 || end < 0)
            {
                text.Append(s[i]);
                continue;
            }
            var rule = braces ? rest[name.Length..end] : "";
            i += braces ? end + 2 : end;

            // „:” przed znakiem reguły: pusta wartość liczy się jak brak zmiennej.
            bool orEmpty = rule.StartsWith(':');
            if (orEmpty) rule = rule[1..];
            bool set = env.TryGetValue(name, out var value) && !(orEmpty && value.Length == 0);
            bool lost = false;
            if (rule.StartsWith('+')) text.Append(set ? Expand(rule[1..], env, depth + 1, out lost) : "");
            else if (set) text.Append(Expand(value!, env, depth + 1, out lost));
            else if (rule.StartsWith('-')) text.Append(Expand(rule[1..], env, depth + 1, out lost));
            else lost = true;
            missing |= lost;
        }
        return text.ToString();
    }
}
