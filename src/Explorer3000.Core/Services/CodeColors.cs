namespace Explorer3000.Services;

/// <summary>
/// Kolorowanie składni do podglądu: prosty skaner bez bibliotek dla popularnych języków. Zna komentarze, napisy,
/// liczby i słowa kluczowe, a w plikach z danymi także klucze. Nie jest to parser: w razie wątpliwości tekst zostaje
/// zwykły, nic się w nim nie zmienia.
/// </summary>
public static class CodeColors
{
    public enum Kind { Keyword, Type, String, Comment, Number, Name, Added, Removed }

    public readonly record struct Token(int Start, int Length, Kind Kind);

    enum Mode { Code, Markup, Diff }

    sealed class Language
    {
        public Mode Mode = Mode.Code;
        public string[] Line = [];
        public (string Open, string Close)[] Blocks = [];
        public string Quotes = "\"'";
        public HashSet<string> Keywords = new(StringComparer.Ordinal);
        public HashSet<string> Types = new(StringComparer.Ordinal);
        public bool Triple, KeyColon, KeyEquals, Sections, AtRules, HashNeedsSpace, PlainSingleQuotes, Lifetimes;
    }

    static HashSet<string> Words(string words, bool ignoreCase = false) =>
        new(words.Split(' ', StringSplitOptions.RemoveEmptyEntries), ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    static readonly (string, string)[] CBlock = [("/*", "*/")];

    static Language C(string keywords, string types) => new() { Line = ["//"], Blocks = CBlock, Keywords = Words(keywords), Types = Words(types) };

    static readonly Dictionary<string, Language> Languages = Build();

    static Dictionary<string, Language> Build()
    {
        const string common = "if else for while do switch case default break continue return new class public private protected static void this null true false try catch finally throw "; // i18n: bez tłumaczenia
        const string num = "int long short byte float double char bool boolean string void var object decimal uint ulong size_t auto";
        var map = new Dictionary<string, Language>(StringComparer.Ordinal)
        {
            ["csharp"] = C(common + "abstract as async await base const delegate enum event explicit extern fixed foreach get goto implicit in init interface internal is lock nameof namespace operator out override params partial readonly record ref sealed set sizeof stackalloc struct typeof unchecked unsafe using value virtual volatile when where with yield yield not and or global required file", num), // i18n: bez tłumaczenia
            ["java"] = C(common + "abstract assert extends final implements import instanceof interface native package record sealed permits strictfp super synchronized throws transient var volatile yield", num + " Integer String Object List Map"),
            ["kotlin"] = C(common + "as fun in is interface object package super typealias val var when by companion data enum internal lateinit open override sealed suspend import constructor init", num + " Int Long String Boolean Unit Any List Map"), // i18n: bez tłumaczenia
            ["js"] = C(common + "async await const delete export extends from function import in instanceof let of super typeof var with yield undefined get set debugger as", "Array Boolean Date Error Map Number Object Promise RegExp Set String Symbol"),
            ["ts"] = C(common + "abstract as async await const declare delete enum export extends from function implements import in instanceof interface is keyof let module namespace of readonly satisfies super type typeof var yield undefined", "any boolean never number object string symbol unknown void Array Record Promise Map Set Partial"),
            ["c"] = C(common + "const enum extern goto inline register restrict sizeof struct typedef union volatile signed unsigned", num + " FILE uint8_t uint16_t uint32_t uint64_t int8_t int16_t int32_t int64_t"),
            ["cpp"] = C(common + "auto const constexpr decltype delete enum explicit export extern friend goto inline mutable namespace noexcept nullptr operator override sizeof struct template typedef typename union using virtual volatile concept requires co_await co_return co_yield final", num + " std string vector map set unique_ptr shared_ptr"),
            ["rust"] = C("as async await break const continue crate dyn else enum extern false fn for if impl in let loop match mod move mut pub ref return self Self static struct super trait true type unsafe use where while", "i8 i16 i32 i64 i128 isize u8 u16 u32 u64 u128 usize f32 f64 bool char str String Vec Option Result Box"), // i18n: bez tłumaczenia
            ["go"] = C("break case chan const continue default defer else fallthrough for func go goto if import interface map package range return select struct switch type var nil true false iota", "bool byte complex64 complex128 error float32 float64 int int8 int16 int32 int64 rune string uint uint8 uint16 uint32 uint64 uintptr any"),
            ["swift"] = C(common + "actor any as async await deinit enum extension fileprivate func guard import in init inout internal is let nil open operator override protocol repeat rethrows self some struct subscript super throws typealias var where", "Int Int64 Double Float Bool String Character Array Dictionary Set Optional"),
            ["php"] = new() { Line = ["//", "#"], Blocks = CBlock, Keywords = Words(common + "abstract array as clone const echo elseif empty endif endforeach extends final fn foreach function global implements include interface isset list match namespace print require trait unset use var while yield"), Types = Words("int string bool float array object mixed void") }, // i18n: bez tłumaczenia
            ["python"] = new() { Line = ["#"], Triple = true, Keywords = Words("and as assert async await break class continue def del elif else except finally for from global if import in is lambda match case nonlocal not or pass raise return try while with yield None True False self"), Types = Words("int float str bool bytes list dict set tuple object") },
            ["ruby"] = new() { Line = ["#"], HashNeedsSpace = true, Keywords = Words("alias and begin break case class def defined? do else elsif end ensure false for if in module next nil not or redo rescue retry return self super then true undef unless until when while yield require attr_accessor attr_reader puts") }, // i18n: bez tłumaczenia
            ["shell"] = new() { Line = ["#"], HashNeedsSpace = true, PlainSingleQuotes = true, Keywords = Words("if then else elif fi for while until do done case esac in function select time return exit break continue local export readonly declare unset shift source alias set trap eval exec read echo printf cd test sudo end begin and or not") }, // i18n: bez tłumaczenia
            ["powershell"] = new() { Line = ["#"], Blocks = [("<#", "#>")], Keywords = Words("begin break catch class continue data define do dynamicparam else elseif end enum exit filter finally for foreach from function hidden if in param process return static switch throw trap try until using while", true) }, // i18n: bez tłumaczenia
            ["lua"] = new() { Line = ["--"], Blocks = [("--[[", "]]")], Keywords = Words("and break do else elseif end false for function goto if in local nil not or repeat return then true until while") }, // i18n: bez tłumaczenia
            ["r"] = new() { Line = ["#"], Keywords = Words("if else for while repeat function return break next in TRUE FALSE NULL NA Inf library require") }, // i18n: bez tłumaczenia
            ["sql"] = new() { Line = ["--"], Blocks = CBlock, Quotes = "'\"`", Keywords = Words("select from where and or not in is null like between join inner left right full outer cross on group by order having limit offset insert into values update set delete create table view index drop alter add column primary key foreign references unique default check constraint as distinct union all case when then else end exists begin commit rollback transaction with returning pragma if trigger function procedure declare over partition", true), Types = Words("int integer bigint smallint serial text varchar char boolean bool real float double numeric decimal date time timestamp datetime blob json jsonb uuid", true) },
            ["kql"] = new() { Line = ["//"], Keywords = Words("where project extend summarize by join kind on order sort top take limit count distinct union let parse mv-expand render and or not in has contains startswith endswith ago between bin asc desc", true) },
            ["json"] = new() { Line = ["//"], Blocks = CBlock, Quotes = "\"", KeyColon = true, Keywords = Words("true false null") },
            ["yaml"] = new() { Line = ["#"], HashNeedsSpace = true, KeyColon = true, Keywords = Words("true false null yes no on off True False Null") },
            ["toml"] = new() { Line = ["#"], KeyEquals = true, Sections = true, Triple = true, Keywords = Words("true false") },
            ["ini"] = new() { Line = ["#", ";"], HashNeedsSpace = true, KeyEquals = true, Sections = true, Quotes = "\"", Keywords = Words("true false yes no") },
            ["css"] = new() { Blocks = CBlock, KeyColon = true, AtRules = true },
            ["docker"] = new() { Line = ["#"], HashNeedsSpace = true, Keywords = Words("FROM RUN CMD LABEL EXPOSE ENV ADD COPY ENTRYPOINT VOLUME USER WORKDIR ARG ONBUILD STOPSIGNAL HEALTHCHECK SHELL AS") },
            ["make"] = new() { Line = ["#"], HashNeedsSpace = true, Keywords = Words("include ifeq ifneq ifdef ifndef else endif define endef export override") },
            ["markup"] = new() { Mode = Mode.Markup, Blocks = [("<!--", "-->")] },
            ["diff"] = new() { Mode = Mode.Diff },
        };
        return map;
    }

    static readonly Dictionary<string, string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        [".cs"] = "csharp", [".csx"] = "csharp", [".java"] = "java", [".kt"] = "kotlin", [".kts"] = "kotlin", [".gradle"] = "java",
        [".js"] = "js", [".mjs"] = "js", [".cjs"] = "js", [".jsx"] = "js", [".ts"] = "ts", [".tsx"] = "ts",
        [".c"] = "c", [".h"] = "c", [".cpp"] = "cpp", [".cc"] = "cpp", [".cxx"] = "cpp", [".hpp"] = "cpp", [".hh"] = "cpp",
        [".rs"] = "rust", [".go"] = "go", [".swift"] = "swift", [".php"] = "php", [".py"] = "python", [".pyw"] = "python", [".rb"] = "ruby",
        [".sh"] = "shell", [".bash"] = "shell", [".zsh"] = "shell", [".fish"] = "shell", [".ps1"] = "powershell", [".psm1"] = "powershell", [".psd1"] = "powershell",
        [".lua"] = "lua", [".r"] = "r", [".sql"] = "sql", [".kql"] = "kql", [".json"] = "json", [".jsonl"] = "json", [".jsonc"] = "json",
        [".yml"] = "yaml", [".yaml"] = "yaml", [".toml"] = "toml", [".ini"] = "ini", [".cfg"] = "ini", [".conf"] = "ini",
        [".desktop"] = "ini", [".service"] = "ini", [".timer"] = "ini", [".editorconfig"] = "ini", [".gitconfig"] = "ini", [".properties"] = "ini",
        [".css"] = "css", [".scss"] = "css", [".less"] = "css",
        [".html"] = "markup", [".htm"] = "markup", [".xml"] = "markup", [".xaml"] = "markup", [".axaml"] = "markup", [".svg"] = "markup",
        [".csproj"] = "markup", [".props"] = "markup", [".targets"] = "markup", [".plist"] = "markup",
        [".diff"] = "diff", [".patch"] = "diff", [".dockerfile"] = "docker", [".mk"] = "make",
    };

    /// <summary>Język po nazwie pliku; null, gdy nie znamy.</summary>
    public static string? LanguageFor(string fileName)
    {
        var name = Path.GetFileName(fileName);
        if (name.Equals("Dockerfile", StringComparison.OrdinalIgnoreCase) || name.Equals("Containerfile", StringComparison.OrdinalIgnoreCase)) return "docker";
        if (name is "Makefile" or "GNUmakefile") return "make";
        if (name is ".bashrc" or ".profile" or ".bash_profile" or ".zshrc" or "PKGBUILD") return "shell";
        return Extensions.TryGetValue(Path.GetExtension(name), out var lang) ? lang : null;
    }

    /// <summary>Nazwa z bloku kodu w Markdownie (<c>```python</c>, <c>```sh</c>, <c>```c#</c>).</summary>
    public static string? LanguageForTag(string tag)
    {
        var t = tag.Trim().ToLowerInvariant();
        if (t.Length == 0) return null;
        if (Languages.ContainsKey(t)) return t;
        return t switch
        {
            "c#" => "csharp", "c++" => "cpp", "javascript" => "js", "typescript" => "ts", "py" => "python",
            "bash" or "sh" or "zsh" or "fish" or "console" => "shell", "yml" => "yaml", "html" or "xml" => "markup",
            "dockerfile" => "docker", "makefile" => "make", "pwsh" or "ps1" => "powershell", "golang" => "go", "rs" => "rust",
            "kt" => "kotlin", "rb" => "ruby", "jsonc" or "jsonl" => "json", "patch" => "diff",
            _ => null,
        };
    }

    /// <summary>Kolorowane kawałki po kolei, bez nakładania się. Nieznany język = pusta lista.</summary>
    public static List<Token> Tokenize(string text, string? language)
    {
        var tokens = new List<Token>();
        if (language == null || !Languages.TryGetValue(language, out var lang)) return tokens;
        switch (lang.Mode)
        {
            case Mode.Markup: Markup(text, tokens); break;
            case Mode.Diff: Diff(text, tokens); break;
            default: Code(text, lang, tokens); break;
        }
        return tokens;
    }

    static void Diff(string text, List<Token> tokens)
    {
        int start = 0;
        while (start < text.Length)
        {
            int end = text.IndexOf('\n', start);
            if (end < 0) end = text.Length;
            int len = end - start;
            if (len > 0)
            {
                Kind? kind = text[start] switch
                {
                    '+' => Kind.Added,
                    '-' => Kind.Removed,
                    '@' => Kind.Comment,
                    _ => null,
                };
                if (kind != null) tokens.Add(new Token(start, len, kind.Value));
            }
            start = end + 1;
        }
    }

    static void Markup(string text, List<Token> tokens)
    {
        int i = 0, n = text.Length;
        while (i < n)
        {
            int open = text.IndexOf('<', i);
            if (open < 0) return;
            if (string.CompareOrdinal(text, open, "<!--", 0, 4) == 0)
            {
                int close = text.IndexOf("-->", open + 4, StringComparison.Ordinal);
                int end = close < 0 ? n : close + 3;
                tokens.Add(new Token(open, end - open, Kind.Comment));
                i = end;
                continue;
            }
            int p = open + 1;
            if (p < n && text[p] is '/' or '?' or '!') p++;
            int nameStart = p;
            while (p < n && (char.IsLetterOrDigit(text[p]) || text[p] is '-' or ':' or '.' or '_')) p++;
            if (p == nameStart)
            {
                i = open + 1;
                continue; // samo „<” w tekście
            }
            tokens.Add(new Token(open, p - open, Kind.Keyword));
            while (p < n && text[p] != '>' && text[p] != '<')
            {
                char c = text[p];
                if (c is '"' or '\'')
                {
                    int close = text.IndexOf(c, p + 1);
                    int end = close < 0 ? n : close + 1;
                    tokens.Add(new Token(p, end - p, Kind.String));
                    p = end;
                }
                else if (char.IsLetter(c))
                {
                    int s = p;
                    while (p < n && (char.IsLetterOrDigit(text[p]) || text[p] is '-' or ':' or '.' or '_')) p++;
                    tokens.Add(new Token(s, p - s, Kind.Name));
                }
                else p++;
            }
            if (p < n && text[p] == '>')
            {
                int s = p > 0 && text[p - 1] is '/' or '?' ? p - 1 : p;
                tokens.Add(new Token(s, p + 1 - s, Kind.Keyword));
                p++;
            }
            i = p;
        }
    }

    static bool At(string text, int i, string mark) => string.CompareOrdinal(text, i, mark, 0, mark.Length) == 0;

    static bool WordChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '$';

    static void Code(string text, Language lang, List<Token> tokens)
    {
        int i = 0, n = text.Length;
        bool lineStart = true; // przed pierwszym niebiałym znakiem linii (sekcje, klucze)
        while (i < n)
        {
            char c = text[i];
            if (c == '\n')
            {
                lineStart = true;
                i++;
                continue;
            }
            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }

            // Bloki przed komentarzami liniowymi („--[[” w Lua zaczyna się jak „--”).
            var block = Array.Find(lang.Blocks, b => At(text, i, b.Open));
            if (block.Open != null)
            {
                int close = text.IndexOf(block.Close, i + block.Open.Length, StringComparison.Ordinal);
                int end = close < 0 ? n : close + block.Close.Length;
                tokens.Add(new Token(i, end - i, Kind.Comment));
                i = end;
                lineStart = false;
                continue;
            }
            if (Array.Exists(lang.Line, m => At(text, i, m)) && (!lang.HashNeedsSpace || c != '#' || i == 0 || char.IsWhiteSpace(text[i - 1])))
            {
                int end = text.IndexOf('\n', i);
                if (end < 0) end = n;
                tokens.Add(new Token(i, end - i, Kind.Comment));
                i = end;
                continue;
            }
            if (lang.Sections && lineStart && c == '[')
            {
                int end = text.IndexOf(']', i);
                int line = text.IndexOf('\n', i);
                if (end > 0 && (line < 0 || end < line))
                {
                    while (end + 1 < n && text[end + 1] == ']') end++;
                    tokens.Add(new Token(i, end + 1 - i, Kind.Type));
                    i = end + 1;
                    lineStart = false;
                    continue;
                }
            }
            if (lang.Quotes.IndexOf(c) >= 0)
            {
                int end = StringEnd(text, i, lang);
                if (end > i)
                {
                    var kind = lang.KeyColon && FollowedBy(text, end, ':') ? Kind.Name : lang.KeyEquals && lineStart && FollowedBy(text, end, '=') ? Kind.Name : Kind.String;
                    tokens.Add(new Token(i, end - i, kind));
                    i = end;
                    lineStart = false;
                    continue;
                }
            }
            if (char.IsDigit(c) && (i == 0 || !WordChar(text[i - 1])))
            {
                int p = i + 1;
                while (p < n && (char.IsLetterOrDigit(text[p]) || text[p] is '_' || text[p] == '.' && p + 1 < n && char.IsDigit(text[p + 1]))) p++;
                tokens.Add(new Token(i, p - i, Kind.Number));
                i = p;
                lineStart = false;
                continue;
            }
            if (WordChar(c) || c == '@' && lang.AtRules)
            {
                int p = i + 1;
                while (p < n && (WordChar(text[p]) || text[p] == '-' && (lang.KeyColon || lang.KeyEquals || lang.AtRules))) p++;
                var word = text[i..p];
                Kind? kind = null;
                if ((lang.KeyColon || lang.KeyEquals) && lineStart && IsKey(text, p, lang)) kind = Kind.Name;
                else if (lang.KeyColon && lang.AtRules && FollowedBy(text, p, ':') && PreviousIs(text, i, ';', '{')) kind = Kind.Name; // css w jednej linii
                else if (c == '@' && lang.AtRules) kind = Kind.Keyword;
                else if (lang.Keywords.Contains(word)) kind = Kind.Keyword;
                else if (lang.Types.Contains(word)) kind = Kind.Type;
                if (kind != null) tokens.Add(new Token(i, p - i, kind.Value));
                i = p;
                lineStart = false;
                continue;
            }
            if (c != '-') lineStart = false; // „- klucz: wartość” w YAML
            i++;
        }
    }

    static bool FollowedBy(string text, int i, char expected)
    {
        while (i < text.Length && text[i] is ' ' or '\t') i++;
        return i < text.Length && text[i] == expected;
    }

    static bool PreviousIs(string text, int i, char a, char b)
    {
        int p = i - 1;
        while (p >= 0 && char.IsWhiteSpace(text[p])) p--;
        return p >= 0 && (text[p] == a || text[p] == b);
    }

    /// <summary>Słowo na początku linii, po którym stoi dwukropek albo znak równości.</summary>
    static bool IsKey(string text, int end, Language lang)
    {
        int p = end;
        while (p < text.Length && (text[p] == '.' || WordChar(text[p]) || text[p] == '-')) p++;
        while (p < text.Length && text[p] is ' ' or '\t') p++;
        if (p >= text.Length) return false;
        if (lang.KeyEquals && text[p] == '=') return true;
        // W CSS „a:hover” to nie właściwość: po dwukropku właściwości idzie spacja albo wartość i średnik na linii.
        return lang.KeyColon && text[p] == ':' && (p + 1 >= text.Length || char.IsWhiteSpace(text[p + 1]) || lang.AtRules && LineHas(text, p, ';'));
    }

    static bool LineHas(string text, int from, char c)
    {
        int end = text.IndexOf('\n', from);
        return text.IndexOf(c, from, (end < 0 ? text.Length : end) - from) >= 0;
    }

    /// <summary>Koniec napisu (za cudzysłowem) albo <paramref name="start"/>, gdy to nie napis (np. apostrof w komentarzu HTML).</summary>
    static int StringEnd(string text, int start, Language lang)
    {
        char quote = text[start];
        int n = text.Length;
        if (lang.Triple && start + 2 < n && text[start + 1] == quote && text[start + 2] == quote)
        {
            int close = text.IndexOf(new string(quote, 3), start + 3, StringComparison.Ordinal);
            return close < 0 ? n : close + 3;
        }
        bool escapes = !(lang.PlainSingleQuotes && quote == '\'');
        for (int i = start + 1; i < n; i++)
        {
            char c = text[i];
            if (c == '\\' && escapes)
            {
                i++;
                continue;
            }
            if (c == quote) return i + 1;
            // Napis z „ i ' kończy się w tej samej linii: inaczej pojedynczy apostrof (np. w YAML albo Lifetimes w Ruście) malowałby resztę.
            if (c == '\n' && quote != '`') return start;
        }
        return start;
    }
}
