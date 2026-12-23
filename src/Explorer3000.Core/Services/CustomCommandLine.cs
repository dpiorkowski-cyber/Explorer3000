using System.IO;
using System.Text;

namespace Explorer3000.Services;

/// <summary>
/// Własne akcje menu: podstawianie {path}, {paths}, {name}… do programu i argumentów. Nazwa pliku to dane, nie
/// polecenie: może mieć cudzysłowy, „$(…)”, grawisy, średniki (np. plik z internetu), a nic z tego nie może się
/// wykonać ani dodać programowi argumentów. Szablon pisze użytkownik, więc to on decyduje o składni powłoki.
/// </summary>
public static class CustomCommandLine
{
    static readonly string[] Keys = { "{paths}", "{path}", "{dir}", "{nameNoExt}", "{name}", "{ext}" };

    sealed class Values
    {
        readonly IReadOnlyList<string> _paths;
        readonly string _first, _dir, _name;

        public Values(IReadOnlyList<string> batch, string folder, string? dir = null)
        {
            _paths = batch;
            _first = batch.Count > 0 ? batch[0] : folder;
            _dir = dir ?? folder;
            _name = Path.GetFileName(_first.TrimEnd('/', Path.DirectorySeparatorChar));
        }

        public IReadOnlyList<string> Paths => _paths;

        public string Get(string key) => key switch
        {
            "{paths}" => string.Join(" ", _paths),
            "{path}" => _first,
            "{dir}" => _dir,
            "{nameNoExt}" => Path.GetFileNameWithoutExtension(_name),
            "{name}" => _name,
            _ => Path.GetExtension(_name),
        };
    }

    static string? KeyAt(string text, int at) =>
        text[at] != '{' ? null : Keys.FirstOrDefault(k => string.CompareOrdinal(text, at, k, 0, k.Length) == 0);

    /// <summary>Jedno przejście: wstawiona ścieżka z „{name}” w środku nie jest już podstawiana drugi raz.</summary>
    static string Replace(string template, Func<string, int, string> value)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < template.Length;)
        {
            if (KeyAt(template, i) is { } key)
            {
                sb.Append(value(key, i + key.Length));
                i += key.Length;
            }
            else sb.Append(template[i++]);
        }
        return sb.ToString();
    }

    /// <summary>Zwykłe podstawienie (nazwa programu, folder roboczy, pojedynczy argument bez powłoki).</summary>
    public static string Expand(string template, IReadOnlyList<string> batch, string folder)
    {
        var v = new Values(batch, folder);
        return Replace(template, (key, _) => v.Get(key));
    }

    // ------------------------------------------------------------------ Linux

    static string Shell(string program) => Path.GetFileName(program) is var n && n is "sh" or "bash" or "dash" or "zsh" or "ksh" or "fish" ? n : "";

    /// <summary>
    /// Argumenty dla programu uruchamianego bez powłoki: najpierw podział szablonu (jak .NET dzieli Arguments),
    /// potem podstawienie, więc nazwa nie rozpadnie się na kilka argumentów. Samo „{paths}” to osobny argument
    /// na każdą ścieżkę; skrypt po „-c” powłoki dostaje nazwy w cudzysłowach powłoki.
    /// </summary>
    public static List<string> Argv(string program, string template, IReadOnlyList<string> batch, string folder)
    {
        var v = new Values(batch, folder);
        var shell = Shell(program);
        var result = new List<string>();
        var script = false;
        foreach (var token in Split(template))
        {
            if (script) result.Add(Quoted(token, v, shell == "fish"));
            else if (token == "{paths}") result.AddRange(v.Paths);
            else result.Add(Replace(token, (key, _) => v.Get(key)));
            script = shell.Length > 0 && !script && IsScriptOption(token);
        }
        return result;
    }

    static bool IsScriptOption(string token) =>
        token.Length >= 2 && token[0] == '-' && token[1] != '-' && token[^1] == 'c' && token.Skip(1).All(char.IsAsciiLetter);

    /// <summary>
    /// Argumenty wklejane do polecenia powłoki (akcja w terminalu): potoki i przekierowania z szablonu działają,
    /// a każda nazwa jest zacytowana stosownie do miejsca, w którym stoi (bez cudzysłowu, w „…” albo w '…').
    /// </summary>
    public static string ShellArguments(string program, string template, IReadOnlyList<string> batch, string folder)
    {
        var v = new Values(batch, folder);
        var shell = Shell(program);
        if (shell.Length > 0)
        {
            // „bash -c "…'{path}'…"”: skrypt czyta druga powłoka, więc nazwy cytujemy dla niej, a cały skrypt dla tej.
            var tokens = Tokens(template);
            for (int i = 0; i + 1 < tokens.Count; i++)
            {
                if (!IsScriptOption(tokens[i].Text)) continue;
                var (start, end, text) = tokens[i + 1];
                return Quoted(template[..start], v, false) + QuoteSh(Quoted(text, v, shell == "fish")) + Quoted(template[end..], v, false);
            }
        }
        return Quoted(template, v, false);
    }

    public static string QuoteSh(string s) => "'" + s.Replace("'", "'\\''") + "'";

    enum Context { Plain, Single, Double, Ansi }

    static string Escape(string value, Context context, bool fish) => context switch
    {
        Context.Single when !fish => value.Replace("'", "'\\''"),
        Context.Single or Context.Ansi => value.Replace("\\", "\\\\").Replace("'", "\\'"),
        Context.Double => fish
            ? value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("$", "\\$")
            : value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("$", "\\$").Replace("`", "\\`"),
        _ => value.Length == 0 ? "" : fish ? "'" + Escape(value, Context.Single, true) + "'" : QuoteSh(value),
    };

    static string Quoted(string template, Values v, bool fish)
    {
        var sb = new StringBuilder();
        var context = Context.Plain;
        var open = new Stack<(Context Outer, char Closer)>(); // „$(…)” i grawisy: w środku cytowanie od nowa
        for (int i = 0; i < template.Length; i++)
        {
            if (KeyAt(template, i) is { } key)
            {
                sb.Append(context == Context.Plain && key == "{paths}"
                    ? string.Join(" ", v.Paths.Select(p => Escape(p, context, fish)))
                    : Escape(v.Get(key), context, fish));
                i += key.Length - 1;
                continue;
            }
            char c = template[i];
            char next = i + 1 < template.Length ? template[i + 1] : '\0';
            if (c == '\\' && (context != Context.Single || fish))
            {
                // Ukośnik przed zmienną zabrałby otwierający cudzysłów wstawianej nazwy.
                if (next != '\0' && KeyAt(template, i + 1) == null)
                {
                    sb.Append(c).Append(next);
                    i++;
                }
                continue;
            }
            sb.Append(c);
            switch (context)
            {
                case Context.Single or Context.Ansi:
                    if (c == '\'') context = Context.Plain;
                    break;
                case Context.Double:
                    if (c == '"') context = Context.Plain;
                    else if (c == '$' && next == '(' || c == '`')
                    {
                        open.Push((context, c == '`' ? '`' : ')'));
                        if (c == '$') { sb.Append(next); i++; }
                        context = Context.Plain;
                    }
                    break;
                default:
                    if (c == '\'') context = Context.Single;
                    else if (c == '"') context = Context.Double;
                    else if (c == '$' && next == '\'') { sb.Append(next); i++; context = Context.Ansi; }
                    else if (open.Count > 0 && c == open.Peek().Closer) context = open.Pop().Outer;
                    else if (c == '(') open.Push((Context.Plain, ')'));
                    else if (c == '`') open.Push((Context.Plain, '`'));
                    break;
            }
        }
        return sb.ToString();
    }

    /// <summary>Słowa szablonu według cytowania powłoki: położenie w tekście i treść bez cudzysłowów.</summary>
    static List<(int Start, int End, string Text)> Tokens(string s)
    {
        var list = new List<(int, int, string)>();
        for (int i = 0; i < s.Length;)
        {
            if (char.IsWhiteSpace(s[i]) || "|&;<>()".Contains(s[i])) { i++; continue; }
            int start = i;
            var text = new StringBuilder();
            char quote = '\0';
            for (; i < s.Length; i++)
            {
                char c = s[i];
                if (quote == '\0' && (char.IsWhiteSpace(c) || "|&;<>()".Contains(c))) break;
                if (c == quote) quote = '\0';
                else if (quote == '\0' && c is '"' or '\'') quote = c;
                else if (c == '\\' && quote != '\'' && i + 1 < s.Length && (quote == '\0' || s[i + 1] is '$' or '`' or '"' or '\\'))
                    text.Append(s[++i]);
                else text.Append(c);
            }
            list.Add((start, i, text.ToString()));
        }
        return list;
    }

    /// <summary>Podział napisu argumentów tak, jak robi to .NET (zasady CommandLineToArgvW).</summary>
    public static List<string> Split(string arguments)
    {
        var list = new List<string>();
        for (int i = 0; i < arguments.Length;)
        {
            if (arguments[i] is ' ' or '\t') { i++; continue; }
            var arg = new StringBuilder();
            var quoted = false;
            while (i < arguments.Length)
            {
                int slashes = 0;
                while (i < arguments.Length && arguments[i] == '\\') { slashes++; i++; }
                if (slashes > 0)
                {
                    if (i >= arguments.Length || arguments[i] != '"') arg.Append('\\', slashes);
                    else
                    {
                        arg.Append('\\', slashes / 2);
                        if (slashes % 2 == 1) { arg.Append('"'); i++; }
                    }
                    continue;
                }
                char c = arguments[i];
                if (c == '"')
                {
                    if (quoted && i + 1 < arguments.Length && arguments[i + 1] == '"') { arg.Append('"'); i += 2; continue; }
                    quoted = !quoted;
                    i++;
                    continue;
                }
                if (c is ' ' or '\t' && !quoted) break;
                arg.Append(c);
                i++;
            }
            list.Add(arg.ToString());
        }
        return list;
    }

    // ------------------------------------------------------------------ Windows

    /// <summary>
    /// Napis argumentów na Windows (nazwy nie mogą tam zawierać cudzysłowu). PowerShell: apostrof w nazwie wewnątrz
    /// '…' jest podwajany, inaczej kończy napis i reszta nazwy wykonuje się jako polecenie. „C:\” przed zamykającym
    /// cudzysłowem dostaje podwojony ukośnik, inaczej program widzi cudzysłów jako część ścieżki.
    /// </summary>
    public static string ExpandWindows(string program, string template, IReadOnlyList<string> batch, string folder, string dir)
    {
        var v = new Values(batch, folder, dir);
        var exe = Path.GetFileNameWithoutExtension(program[(program.LastIndexOf('\\') + 1)..]);
        var powershell = exe.Equals("powershell", StringComparison.OrdinalIgnoreCase) || exe.Equals("pwsh", StringComparison.OrdinalIgnoreCase);
        return Replace(template, (key, after) =>
        {
            if (key == "{paths}") return string.Join(" ", v.Paths.Select(p => $"\"{TrailingSlashes(p)}\""));
            var value = v.Get(key);
            var before = template[..(after - key.Length)];
            if (powershell && before.Count(c => c == '\'') % 2 == 1)
                foreach (var quote in new[] { "'", "‘", "’", "‚", "‛" }) value = value.Replace(quote, quote + quote);
            if (after < template.Length && template[after] == '"') value = TrailingSlashes(value);
            return value;
        });

        static string TrailingSlashes(string s) => s + new string('\\', s.Length - s.TrimEnd('\\').Length);
    }
}
