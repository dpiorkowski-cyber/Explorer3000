using System.Text;
using System.Text.RegularExpressions;
using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>
/// Własne akcje menu na Linuksie: z ustawień akcji i zaznaczonych plików lista argumentów do uruchomienia.
/// Nazwa pliku to zawsze dane, nigdy kawałek polecenia: bez powłoki idzie jako osobny argument, a tam, gdzie szablon
/// jest tekstem dla powłoki (tryb terminala, „bash -c …”), wartości są wpisane w apostrofach jako zmienne na początku
/// skryptu, a w miejscu {path} itd. stoją tylko odwołania do nich - „$(…)” w nazwie pliku niczego nie uruchomi.
/// </summary>
public static class CustomCommand
{
    static readonly string[] Shells = ["sh", "bash", "dash", "zsh", "ksh", "fish"];

    static readonly string[] Names = ["path", "paths", "dir", "name", "nameNoExt", "ext"]; // w szablonie: {path}, {paths}…

    /// <summary>Podstawienia w zwykłym tekście: program, folder roboczy, komunikaty.</summary>
    public static string Expand(string template, IReadOnlyList<string> batch, string folder)
    {
        var values = Values(batch, folder);
        var result = new StringBuilder();
        for (int i = 0; i < template.Length; i++)
        {
            if (Placeholder(template, i) is not { } key)
            {
                result.Append(template[i]);
                continue;
            }
            result.Append(key == "paths" ? string.Join(" ", batch.Select(p => $"\"{p}\"")) : values[key]);
            i += key.Length + 1;
        }
        return result.ToString();
    }

    /// <summary>Program z argumentami do pokazania w pytaniu (nie do uruchomienia): jeden wiersz, bez znaków sterujących.</summary>
    public static string Preview(string program, string arguments, int max = 600)
    {
        var text = PathUtil.Printable((program.Trim() + " " + arguments.Trim()).Trim());
        return text.Length <= max ? text : text[..max].TrimEnd() + " " + L.T($"… (i jeszcze {text.Length - max} znaków)");
    }

    /// <summary>
    /// Windows: goła nazwa programu („powershell.exe”) na pełną ścieżkę z PATH. Inaczej system szukałby jej także
    /// w folderze roboczym akcji, czyli w przeglądanym, gdzie ktoś mógł podłożyć własny plik (przy „jako administrator”
    /// z pełnymi uprawnieniami). Nazwa spoza PATH (np. skrypt z tego folderu) zostaje, jak jest.
    /// </summary>
    public static string WindowsProgram(string program, string? pathVariable, Func<string, bool> exists) =>
        program.Contains('\\') || program.Contains('/') ? program : HostTools.Resolve(program, pathVariable, windows: true, exists) ?? program;

    /// <summary>
    /// Windows: linia argumentów, którą program dzieli po swojemu. Nazwa pliku to dane także dla programów, które
    /// czytają ją jeszcze raz:
    /// PowerShell po „-Command” - całość to kod, więc w '…' i „…” oraz poza nimi nazwa jest cytowana po jego zasadach;
    /// Windows Terminal - „;” rozdziela polecenia, także w cudzysłowie;
    /// cmd i pliki .bat / .cmd - „%NAZWA%” zamieniają na zmienną także w cudzysłowie i nie da się tego zacytować,
    /// więc taka nazwa przerywa akcję (<see cref="FormatException"/>).
    /// Poza tym: folder główny kończy się „\” (w cudzysłowie zjadłoby go: „C:\"”), a wartość bez cudzysłowu w szablonie
    /// dzieliłaby się na spacjach i „&amp;” trafiłoby do cmd - wtedy dokładamy cudzysłów.
    /// </summary>
    public static string WindowsArguments(string program, string template, IReadOnlyList<string> batch, string folder, string dir,
        Func<string, bool>? variableDefined = null)
    {
        var file = program.Trim().Trim('"');
        file = file[(file.LastIndexOfAny(['\\', '/']) + 1)..].ToLowerInvariant();
        var exe = Path.GetFileNameWithoutExtension(file);
        var extension = Path.GetExtension(file);
        bool cmd = exe == "cmd" && extension is "" or ".exe";
        bool throughCmd = cmd || extension is ".bat" or ".cmd";
        bool terminal = exe == "wt";
        var code = exe is "powershell" or "pwsh" && PowerShellCode(exe, template) ? new PowerShellContext() : null;
        var (opening, closing) = cmd ? CmdStrippedQuotes(template) : (-1, -1);

        var first = batch.Count > 0 ? batch[0] : folder;
        var name = first.TrimEnd('\\');
        name = name[(name.LastIndexOf('\\') + 1)..];
        var values = new Dictionary<string, string>
        {
            ["path"] = first,
            ["dir"] = dir,
            ["name"] = name,
            ["nameNoExt"] = Path.GetFileNameWithoutExtension(name),
            ["ext"] = Path.GetExtension(name),
        };

        static string BeforeQuote(string s) => s + new string('\\', s.Length - s.TrimEnd('\\').Length); // „\"” = sam cudzysłów
        string Value(string raw)
        {
            if (throughCmd && CmdVariable(raw, variableDefined) is { } variable)
                throw new FormatException(L.T($"Nazwa „{raw}” zawiera „%{variable}%”, które cmd zamieniłby na zawartość zmiennej albo wykonał jako polecenie. Akcja nie została uruchomiona - zmień nazwę."));
            if (terminal) raw = raw.Replace(";", "\\;");
            return code?.Escape(raw) ?? raw;
        }
        bool NeedsQuotes(string s) => code != null
            ? s.IndexOfAny([' ', '\t']) >= 0
            : s.IndexOfAny([' ', '\t', '&', '^', '|', '<', '>', '(', ')', '%', ',', ';', '=']) >= 0;

        var result = new StringBuilder();
        bool quoted = false;
        for (int i = 0; i < template.Length; i++)
        {
            char c = template[i];
            if (Placeholder(template, i) is not { } key)
            {
                if (c == '"')
                {
                    int slashes = 0;
                    while (i - slashes > 0 && template[i - slashes - 1] == '\\') slashes++;
                    if (slashes % 2 == 1) code?.Read('"', Next(template, i)); // \" = cudzysłów dla programu
                    else if (i != opening && i != closing) quoted = !quoted;
                }
                else if (!(c == '\\' && Next(template, i) == '"')) code?.Read(c, Next(template, i));
                result.Append(c);
                continue;
            }
            i += key.Length + 1;
            bool atQuote = i + 1 < template.Length && template[i + 1] == '"';
            if (key != "paths")
            {
                var value = Value(values[key]);
                if (quoted) result.Append(atQuote ? BeforeQuote(value) : value);
                else if (NeedsQuotes(value)) result.Append('"').Append(BeforeQuote(value)).Append('"');
                else result.Append(value);
                continue;
            }
            var items = batch.Select(Value).ToList();
            if (code != null)
                result.Append(string.Join(" ", items.Select(p => quoted ? BeforeQuote(p) : NeedsQuotes(p) ? $"\"{BeforeQuote(p)}\"" : p)));
            // Cudzysłów z szablonu wokół „{paths}” zamyka się i otwiera między nazwami, inaczej pierwsza stałaby poza nim.
            else if (quoted) result.Append(string.Join("\" \"", items.Select(BeforeQuote)));
            else result.Append(string.Join(" ", items.Select(p => $"\"{BeforeQuote(p)}\"")));
        }
        return result.ToString();

        static char Next(string s, int i) => i + 1 < s.Length ? s[i + 1] : '\0';
    }

    /// <summary>Czy argumenty PowerShell to kod (-Command), a nie plik i jego parametry (-File).</summary>
    static bool PowerShellCode(string exe, string template)
    {
        foreach (var word in template.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (word.Length < 2 || word[0] is not ('-' or '/')) continue;
            if ("file".StartsWith(word[1..], StringComparison.OrdinalIgnoreCase)) return false;
            if ("command".StartsWith(word[1..], StringComparison.OrdinalIgnoreCase)) return true;
        }
        return exe == "powershell"; // bez parametru: Windows PowerShell bierze resztę za kod, PowerShell 7 za plik
    }

    /// <summary>Gdzie w kodzie PowerShell jesteśmy (w '…', w „…” albo poza) i jak tam wpisać tekst dosłownie.</summary>
    sealed class PowerShellContext
    {
        const string Single = "'‘’‚‛", Double = "\"“”„"; // PowerShell uznaje też cudzysłowy drukarskie
        readonly Stack<(char Quote, int Parens)> _outer = new();
        char _quote;
        int _parens;
        bool _skip;

        public void Read(char c, char next)
        {
            if (_skip) _skip = false;
            else if (_quote == '\'')
            {
                if (Single.Contains(c)) _quote = '\0';
            }
            else if (c == '`') _skip = true;
            else if (c == '$' && next == '(') // „$(…)”: w środku znowu kod
            {
                _outer.Push((_quote, _parens));
                (_quote, _parens, _skip) = ('\0', 0, true);
            }
            else if (_quote == '"')
            {
                if (Double.Contains(c)) _quote = '\0';
            }
            else if (Single.Contains(c)) _quote = '\'';
            else if (Double.Contains(c)) _quote = '"';
            else if (c == '(') _parens++;
            else if (c == ')')
            {
                if (_parens > 0) _parens--;
                else if (_outer.Count > 0) (_quote, _parens) = _outer.Pop();
            }
        }

        public string Escape(string value)
        {
            // Wewnątrz „"$(…)"” napis na zewnątrz zjada cudzysłowy drukarskie mimo „`”, a podwojone skleja w jeden
            // (sprawdzone na PowerShell 7) - tam nazwa idzie jako '…' albo przez [char].
            bool nested = _outer.Any(o => o.Quote == '"');
            bool special = value.Length > 0 && (value[0] is '-' or '–' or '—' or '―' // „-x” byłby parametrem
                || value.Any(c => char.IsWhiteSpace(c) || Single.Contains(c) || Double.Contains(c) || "`$;&|<>(){}@#,".Contains(c)));
            if (_quote == '\0' && !nested)
                return !special ? value : string.Concat(value.Select((c, i) =>
                    char.IsWhiteSpace(c) || Single.Contains(c) || Double.Contains(c) || "`$;&|<>(){}@#,".Contains(c)
                    || i == 0 && c is '-' or '–' or '—' or '―' ? "`" + c : c.ToString()));
            if (_quote == '"')
                return string.Concat(value.Select(c =>
                    nested && "“”„".Contains(c) ? $"$([char]0x{(int)c:X4})" : c is '`' or '$' || Double.Contains(c) ? "`" + c : c.ToString()));
            var literal = string.Concat(value.Select(c => Single.Contains(c) || nested && "“”„".Contains(c) ? $"{c}{c}" : c.ToString()));
            return _quote == '\'' || !special ? literal : "'" + literal + "'";
        }
    }

    /// <summary>
    /// cmd po „/c” i „/k”, gdy reszta zaczyna się od cudzysłowu, usuwa ten i ostatni w linii - nie obejmują więc
    /// niczego, co stoi między nimi.
    /// </summary>
    static (int Opening, int Closing) CmdStrippedQuotes(string template)
    {
        var match = Regex.Match(template, @"(^|\s)/[ck]\s*""", RegexOptions.IgnoreCase);
        if (!match.Success) return (-1, -1);
        int opening = match.Index + match.Length - 1, closing = template.LastIndexOf('"');
        return closing > opening ? (opening, closing) : (-1, -1);
    }

    /// <summary>Pierwsze „%NAZWA%” w tekście, które cmd by rozwinął (zmienna istnieje albo jest wbudowana).</summary>
    static string? CmdVariable(string value, Func<string, bool>? defined)
    {
        defined ??= n => Environment.GetEnvironmentVariable(n) != null;
        for (int start = value.IndexOf('%'); start >= 0;)
        {
            int end = value.IndexOf('%', start + 1);
            if (end < 0) break;
            var name = value[(start + 1)..end];
            var variable = name.Split(':')[0];
            if (variable.Length > 0 && (DynamicVariables.Contains(variable, StringComparer.OrdinalIgnoreCase) || defined(variable))) return name;
            start = end;
        }
        return null;
    }

    static readonly string[] DynamicVariables =
        ["CD", "DATE", "TIME", "RANDOM", "ERRORLEVEL", "CMDEXTVERSION", "CMDCMDLINE", "HIGHESTNUMANODENUMBER"];

    /// <summary>
    /// Lista argumentów (pierwszy to program). <paramref name="terminal"/>: skrypt basha z pauzą na końcu - argumenty
    /// akcji mogą wtedy używać składni powłoki (potoki, przekierowania); inaczej są tylko dzielone na słowa.
    /// </summary>
    public static List<string> Build(CustomAction a, IReadOnlyList<string> batch, string folder, bool terminal, string pausePrompt)
    {
        var values = Values(batch, folder);
        var program = Expand(a.Program, batch, folder);
        bool fish = false;

        List<string>? words = null;
        int script = -1; // indeks tekstu po „-c” powłoki (programu albo słowa dalej: „env bash -c …”)
        if (ScriptLaunch.TrySplitArgs(a.Arguments, out var split, out var error))
        {
            words = split;
            for (int s = -1; s < split.Count && script < 0; s++)
            {
                var shell = Path.GetFileName(s < 0 ? program : split[s]);
                if (!Shells.Contains(shell)) continue;
                script = ScriptIndex(split, s + 1);
                fish = shell == "fish";
            }
        }

        List<string> command = [program];
        if (script >= 0 || !terminal)
        {
            if (words == null) throw new FormatException(error);
            for (int i = 0; i < words.Count; i++)
            {
                if (i == script)
                {
                    var (variables, body) = Script(words[i], values, batch, fish);
                    command.Add(variables + body);
                }
                else if (words[i].Contains("{paths}", StringComparison.Ordinal))
                {
                    // „{paths}” to tyle argumentów, ile plików; tekst wokół zostaje przy pierwszym i ostatnim.
                    var at = words[i].IndexOf("{paths}", StringComparison.Ordinal);
                    var before = Expand(words[i][..at], batch, folder);
                    var after = Expand(words[i][(at + "{paths}".Length)..], batch, folder);
                    for (int k = 0; k < batch.Count; k++)
                        command.Add((k == 0 ? before : "") + batch[k] + (k == batch.Count - 1 ? after : ""));
                }
                else command.Add(Expand(words[i], batch, folder));
            }
        }
        if (a.RunAsAdmin) command.Insert(0, "pkexec");
        if (!terminal) return command;

        // W terminalu, z pauzą na końcu, żeby było widać wynik.
        string line;
        if (script >= 0) line = string.Join(" ", command.Select(SshCommand.ShellQuote));
        else
        {
            // Argumenty własnej akcji to z założenia tekst dla powłoki, więc zostają tekstem - bez wartości w środku.
            var (variables, args) = Script(a.Arguments, values, batch, fish: false);
            line = variables + (a.RunAsAdmin ? "pkexec " : "") + SshCommand.ShellQuote(program) + " " + args;
        }
        return ["bash", "-c", line + "; echo; read -n1 -r -p " + SshCommand.ShellQuote(pausePrompt)];
    }

    /// <summary>„-c” (także „-lc”, „-ec”) albo „--command”: indeks następnego słowa, -1 = brak.</summary>
    static int ScriptIndex(List<string> words, int from)
    {
        for (int i = from; i + 1 < words.Count; i++)
        {
            var w = words[i];
            if (w == "--command" || w.Length > 1 && w[0] == '-' && w[1] != '-' && w[^1] == 'c') return i + 1;
            if (!w.StartsWith('-')) return -1; // to już plik ze skryptem
        }
        return -1;
    }

    static Dictionary<string, string> Values(IReadOnlyList<string> batch, string folder)
    {
        var first = batch.Count > 0 ? batch[0] : folder;
        var name = Path.GetFileName(first.TrimEnd('/'));
        return new Dictionary<string, string>
        {
            ["path"] = first,
            ["dir"] = folder,
            ["name"] = name,
            ["nameNoExt"] = Path.GetFileNameWithoutExtension(name),
            ["ext"] = Path.GetExtension(name),
        };
    }

    static string? Placeholder(string text, int at)
    {
        if (at >= text.Length || text[at] != '{') return null;
        foreach (var key in Names)
            if (string.CompareOrdinal(text, at + 1, key, 0, key.Length) == 0 && at + 1 + key.Length < text.Length && text[at + 1 + key.Length] == '}')
                return key;
        return null;
    }

    /// <summary>
    /// Tekst dla powłoki: {x} zamienione na odwołanie w cudzysłowie (wewnątrz cudzysłowu albo apostrofu najpierw go
    /// zamykamy) i osobno przypisania użytych zmiennych do wstawienia przed nim.
    /// </summary>
    static (string Variables, string Body) Script(string template, Dictionary<string, string> values, IReadOnlyList<string> batch, bool fish)
    {
        var body = new StringBuilder();
        var used = new List<string>();
        // Stos cytowania: „$(…)” i `…` otwierają wewnątrz cudzysłowu nowy kontekst bez cudzysłowu.
        var outer = new Stack<(char Quote, int Parens, bool Backtick)>();
        (char Quote, int Parens, bool Backtick) now = ('\0', 0, false);
        for (int i = 0; i < template.Length; i++)
        {
            char c = template[i];
            if (Placeholder(template, i) is { } key)
            {
                if (!used.Contains(key)) used.Add(key);
                var reference = key != "paths" ? $"\"$E3K_{key}\"" : fish ? "$E3K_paths" : "\"$@\"";
                body.Append(now.Quote switch { '\0' => reference, 'A' => "'" + reference + "$'", var q => q + reference + q });
                i += key.Length + 1;
                continue;
            }
            if (c == '\\' && (now.Quote != '\'' || fish))
            {
                if (Placeholder(template, i + 1) != null)
                {
                    // Ukośnik zabrałby cudzysłów przed wartością. W cudzysłowie ma zostać ukośnikiem,
                    // poza nim powłoka i tak by go zjadła.
                    if (now.Quote != '\0') body.Append(@"\\");
                    continue;
                }
                if (i + 1 < template.Length)
                {
                    body.Append(c).Append(template[++i]);
                    continue;
                }
            }
            body.Append(c);
            if (now.Quote is '\'' or 'A') // 'A' = $'…'
            {
                if (c == '\'') now.Quote = '\0';
            }
            else if (c == '$' && i + 1 < template.Length && template[i + 1] == '(')
            {
                body.Append(template[++i]);
                outer.Push(now);
                now = ('\0', 0, false);
            }
            else if (c == '`')
            {
                if (now.Backtick && now.Quote == '\0') now = outer.Pop();
                else
                {
                    outer.Push(now);
                    now = ('\0', 0, true);
                }
            }
            else if (c == '"') now.Quote = now.Quote == '"' ? '\0' : '"';
            else if (now.Quote == '\0')
            {
                if (c == '\'') now.Quote = i > 0 && template[i - 1] == '$' && (i < 2 || template[i - 2] != '\\') ? 'A' : '\'';
                else if (c == '(') now.Parens++;
                else if (c == ')')
                {
                    if (now.Parens > 0) now.Parens--;
                    else if (outer.Count > 0 && !now.Backtick) now = outer.Pop();
                }
            }
        }
        string Quote(string s) => fish ? "'" + s.Replace("\\", "\\\\").Replace("'", "\\'") + "'" : SshCommand.ShellQuote(s);
        var prefix = new StringBuilder();
        foreach (var key in used)
        {
            var items = key == "paths" ? batch : [values[key]];
            var list = string.Join(" ", items.Select(Quote));
            if (fish) prefix.Append($"set E3K_{key} {list}; ");
            else if (key == "paths") prefix.Append($"set -- {list}; ");
            else prefix.Append($"E3K_{key}={list}; ");
        }
        return (prefix.ToString(), body.ToString());
    }
}
