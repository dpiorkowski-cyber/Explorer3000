// Narzędzie tłumaczeń Explorer3000 (Roslyn). Ścieżki względem katalogu repozytorium (bieżący folder).
//
//   wrap <plik|folder>...      owija w L.T(...) napisy z polskimi literami (zwykłe i $"…"); pomija const, atrybuty,
//                              etykiety case, wartości domyślne parametrów, porównania i argumenty L.T/L.F/L.Pl
//                              (pominięte porównania wypisuje do przejrzenia)
//   review <plik|folder>...    napisy BEZ polskich liter, które wyglądają na tekst dla użytkownika (do decyzji ręcznej)
//   missing <słownik.json> <plik|folder>...
//                              dopisuje do słownika (Localization/en/<obszar>.json) klucze z podanych plików,
//                              których nie ma w żadnym słowniku, z pustą wartością do uzupełnienia
//   check                      cały src/: brakujące i puste tłumaczenia, niezgodne {0}, nieużywane wpisy,
//                              nieowinięte napisy z polskimi literami; kod wyjścia 1 przy brakach
//   keys <plik|folder>...      wypisuje klucze z plików (diagnostyka)
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

static class Program
{
    const string DictDir = "src/Explorer3000.Core/Localization/en";
    static readonly Regex Polish = new("[ąćęłńóśźżĄĆĘŁŃÓŚŹŻ]");
    // Polskie słowa bez znaków diakrytycznych (napisy z ą/ę/ł… łapie Polish). Tylko słowa, które nie są angielskie.
    static readonly HashSet<string> PolishWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "z", "w", "i", "do", "na", "nie", "lub", "albo", "od", "po", "przy", "dla", "jest", "oraz", "tylko", "jako", "ze",
        "za", "bez", "pod", "nad", "czy", "jak", "ten", "ta", "tego", "tym", "tak", "jeszcze", "teraz", "zawsze", "nigdy",
        "plik", "pliki", "pliku", "plikiem", "foldery", "folderu", "folderze", "folderem", "nazwa", "nazwy", "rozmiar", "typ",
        "data", "kopiowanie", "kopiuj", "wklej", "wytnij", "zapisz", "anuluj", "zamknij", "dalej", "wstecz", "szukaj",
        "ustawienia", "pasek", "okno", "okna", "nowy", "nowa", "nowe", "edytuj", "wersja", "firma", "podpis", "atrybuty",
        "entropia", "serwer", "serwera", "klucz", "klucze", "klucza", "grupa", "grupy", "grupie", "ulubione", "synchronizacja",
        "synchronizuj", "synchronizacji", "kosz", "kosza", "wszystko", "wszystkie", "zaznacz", "odznacz", "widok", "sortuj",
        "sortowanie", "kolumny", "kolumna", "ukryj", "wybierz", "dodaj", "dyski", "dysk", "uruchom", "pomoc", "aktualizacje",
        "aktualizacja", "pobierz", "instaluj", "zainstaluj", "uwaga", "gotowe", "przerwij", "przerwano", "brak", "tutaj",
        "integracja", "wygląd", "motyw", "ciemny", "jasny", "jak", "systemie", "domyslny", "panel", "panelu", "panele",
        "obszar", "obszaru", "roboczy", "zadanie", "zadania", "harmonogram", "hasło", "haslo", "polaczenie", "uzytkownik",
        "adres", "port", "protokol", "terminal", "sposob", "program", "programu", "programy", "nazwe", "rozmiary", "podglad",
        "zmiana", "zmien", "nazwy", "kopia", "kopie", "kopii", "zapasowe", "zapasowa", "tryb", "tryby", "kategorie", "bazy",
        "baza", "hosty", "hosta", "sieci", "chmura", "przypiete", "miejsca", "lista", "listy", "trwale", "otwarte", "pokaz",
        "zakladka", "zakladki", "kolor", "rodzaj", "rodzaje", "ekran", "opis", "wiersz", "wiersze", "czas", "godzina", "dzien",
        "dni", "tydzien", "miesiac", "minut", "minuty", "sekund", "elementy", "elementow", "element", "elementu", "katalog",
        "dokument", "tekst", "tekstowy", "obraz", "wideo", "muzyka", "pulpit", "dokumenty", "pobrane", "obrazy",
    };

    static readonly Regex Word = new(@"\p{L}+");
    static readonly Regex PolishSuffix = new(@"(anie|enie|ania|enia|owych|owego|owej|owym|ami|ach)$", RegexOptions.IgnoreCase);

    /// <summary>Tekst po polsku: polskie litery, polskie słowo albo (dla słów od 6 liter) polska końcówka.</summary>
    static bool IsPolishText(string s)
    {
        if (Polish.IsMatch(s)) return true;
        if (!Regex.IsMatch(s, @"\p{L}{2,}")) return false;
        if (Regex.IsMatch(s, @"^[A-Z0-9_]+$")) return false; // nazwy zmiennych środowiskowych i stałych (XDG_DATA_HOME)
        if (s.Contains("://") || s.StartsWith("--") || s.Contains('\\') || Regex.IsMatch(s, @"^[\w.\-/]+\.\w{2,4}$")) return false; // adresy, flagi, ścieżki, pliki
        foreach (Match m in Word.Matches(s))
        {
            if (m.Value.Length == 1 && !s.Contains(' ')) continue; // „w” samo w sobie to nie zdanie
            if (PolishWords.Contains(m.Value)) return s.Contains(' ') || char.IsUpper(s[0]);
            if (m.Value.Length >= 6 && PolishSuffix.IsMatch(m.Value) && (s.Contains(' ') || char.IsUpper(s[0]))) return true;
        }
        return false;
    }

    static readonly Regex XamlT =new(@"\{l:T\s+(?:'(?<q>[^']*)'|(?<u>[^}']*))\}");

    static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (args.Length == 0) { Console.WriteLine("polecenia: wrap | review | missing | check | keys"); return 2; }
        var rest = args.Skip(1).ToArray();
        return args[0] switch
        {
            "wrap" => Wrap(Files(rest)),
            "review" => Review(Files(rest)),
            "missing" => Missing(rest[0], Files(rest.Skip(1).ToArray())),
            "check" => Check(rest),
            "keys" => PrintKeys(Files(rest)),
            _ => 2,
        };
    }

    static List<string> Files(string[] paths)
    {
        var list = new List<string>();
        foreach (var p in paths)
        {
            if (File.Exists(p)) list.Add(p);
            else if (Directory.Exists(p))
                list.AddRange(Directory.EnumerateFiles(p, "*.*", SearchOption.AllDirectories)
                    .Where(f => (f.EndsWith(".cs") || f.EndsWith(".xaml")) && !IsGenerated(f)));
        }
        return list.Select(f => f.Replace('\\', '/')).Distinct().Order().ToList();
    }

    static bool IsGenerated(string f) =>
        f.Replace('\\', '/') is var n && (n.Contains("/obj/") || n.Contains("/bin/") || n.Contains("/Localization/"));

    // ------------------------------------------------------------------ owijanie

    static int Wrap(List<string> files)
    {
        int total = 0;
        foreach (var f in files.Where(f => f.EndsWith(".cs")))
        {
            var text = File.ReadAllText(f);
            var tree = CSharpSyntaxTree.ParseText(text, path: f);
            var rw = new Wrapper();
            var root = rw.Visit(tree.GetRoot());
            foreach (var s in rw.Skipped) Console.WriteLine($"POMINIĘTE {f}:{s}");
            if (rw.Count == 0) continue;
            total += rw.Count;
            var bom = File.ReadAllBytes(f) is [0xEF, 0xBB, 0xBF, ..];
            File.WriteAllText(f, root.ToFullString(), new UTF8Encoding(bom));
            Console.WriteLine($"{f}: {rw.Count}");
        }
        Console.WriteLine($"Owinięte: {total}");
        return 0;
    }

    sealed class Wrapper : CSharpSyntaxRewriter
    {
        public int Count;
        public readonly List<string> Skipped = new();

        public override SyntaxNode? VisitLiteralExpression(LiteralExpressionSyntax node)
        {
            if (!node.IsKind(SyntaxKind.StringLiteralExpression) || !IsPolishText(node.Token.ValueText)) return node;
            return Decide(node, node);
        }

        /// <summary>„zdanie. ” + „dalszy ciąg” (same literały) = jeden napis do tłumaczenia, a nie dwa kawałki.</summary>
        public override SyntaxNode? VisitBinaryExpression(BinaryExpressionSyntax node)
        {
            if (node.IsKind(SyntaxKind.AddExpression) && Folded(node) is { } text && IsPolishText(text))
            {
                var lit = SyntaxFactory.LiteralExpression(SyntaxKind.StringLiteralExpression, SyntaxFactory.Literal(text))
                    .WithLeadingTrivia(node.GetLeadingTrivia()).WithTrailingTrivia(node.GetTrailingTrivia());
                var why = SkipReason(node);
                if (why != null) return base.VisitBinaryExpression(node); // const itp.: bez zmian
                return Decide(node, lit);
            }
            return base.VisitBinaryExpression(node);
        }

        static string? Folded(ExpressionSyntax e) => e switch
        {
            LiteralExpressionSyntax l when l.IsKind(SyntaxKind.StringLiteralExpression) => l.Token.ValueText,
            BinaryExpressionSyntax b when b.IsKind(SyntaxKind.AddExpression) && Folded(b.Left) is { } x && Folded(b.Right) is { } y => x + y,
            ParenthesizedExpressionSyntax p => Folded(p.Expression),
            _ => null,
        };

        public override SyntaxNode? VisitInterpolatedStringExpression(InterpolatedStringExpressionSyntax node)
        {
            bool candidate = IsPolishText(string.Concat(node.Contents.OfType<InterpolatedStringTextSyntax>().Select(t => t.TextToken.ValueText)));
            var visited = (InterpolatedStringExpressionSyntax)base.VisitInterpolatedStringExpression(node)!;
            return candidate ? Decide(node, visited) : visited;
        }

        SyntaxNode Decide(ExpressionSyntax original, ExpressionSyntax current)
        {
            var why = SkipReason(original);
            if (why == "" || IsAllowed(original)) return current; // już w L.T itp. albo znacznik „bez tłumaczenia” - bez komunikatu
            if (why != null)
            {
                if (why != "const")
                    Skipped.Add($"{original.GetLocation().GetLineSpan().StartLinePosition.Line + 1}: [{why}] {Short(original.ToString())}");
                return current;
            }
            Count++;
            var inner = current.WithoutTrivia();
            var wrapped = SyntaxFactory.InvocationExpression(
                    SyntaxFactory.MemberAccessExpression(SyntaxKind.SimpleMemberAccessExpression,
                        SyntaxFactory.IdentifierName("L"), SyntaxFactory.IdentifierName("T")),
                    SyntaxFactory.ArgumentList(SyntaxFactory.SingletonSeparatedList(SyntaxFactory.Argument(inner))))
                .WithLeadingTrivia(current.GetLeadingTrivia()).WithTrailingTrivia(current.GetTrailingTrivia());
            return wrapped;
        }
    }

    /// <summary>null = owijać; "" = już przetłumaczone (cicho); inny tekst = powód pominięcia.</summary>
    static string? SkipReason(ExpressionSyntax node)
    {
        // argument L.T / L.F / L.Pl / Pl(...) albo wnętrze innego napisu do tłumaczenia
        if (node.Parent is ArgumentSyntax { Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax inv } } && IsLocalizeCall(inv))
            return "";
        for (SyntaxNode? p = node.Parent; p != null; p = p.Parent)
        {
            switch (p)
            {
                case AttributeArgumentSyntax: return "atrybut";
                case CaseSwitchLabelSyntax or ConstantPatternSyntax or CasePatternSwitchLabelSyntax: return "case/wzorzec";
                case ParameterSyntax: return "wartość domyślna parametru";
                case FieldDeclarationSyntax fd when fd.Modifiers.Any(SyntaxKind.ConstKeyword): return "const";
                case LocalDeclarationStatementSyntax ld when ld.IsConst: return "const";
                case InvocationExpressionSyntax i when i.Expression is IdentifierNameSyntax { Identifier.Text: "nameof" }: return "nameof";
                case StatementSyntax or MemberDeclarationSyntax: goto done;
            }
        }
        done:
        var parent = node.Parent;
        while (parent is ParenthesizedExpressionSyntax) parent = parent.Parent;
        if (parent is BinaryExpressionSyntax b && (b.IsKind(SyntaxKind.EqualsExpression) || b.IsKind(SyntaxKind.NotEqualsExpression)))
            return "porównanie";
        if (parent is ArgumentSyntax { Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax call } } &&
            call.Expression is MemberAccessExpressionSyntax { Name.Identifier.Text: "Equals" or "StartsWith" or "EndsWith" or "Contains" or "IndexOf" or "Replace" or "Split" })
            return "porównanie/szukanie";
        if (parent is SwitchExpressionArmSyntax arm && arm.Pattern.DescendantNodesAndSelf().Contains(node)) return "case/wzorzec";
        return null;
    }

    static bool IsLocalizeCall(InvocationExpressionSyntax inv) => inv.Expression switch
    {
        MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.Text: "L" }, Name.Identifier.Text: "T" or "F" or "Pl" } => true,
        IdentifierNameSyntax { Identifier.Text: "Pl" } => true,
        MemberAccessExpressionSyntax { Name.Identifier.Text: "Pl" } => true,
        _ => false,
    };

    static string Short(string s) => s.Length > 110 ? s[..110] + "…" : s;

    // ------------------------------------------------------------------ przegląd napisów bez polskich liter

    static readonly Regex Wordy = new(@"^[A-ZĄĆĘŁŃÓŚŹŻ][a-ząćęłńóśźż]+([ \-,.:…][\p{L}\d\-,.:…()„”""/ ]*)?$");

    static int Review(List<string> files)
    {
        foreach (var f in files.Where(f => f.EndsWith(".cs")))
        {
            var root = CSharpSyntaxTree.ParseText(File.ReadAllText(f), path: f).GetRoot();
            foreach (var lit in root.DescendantNodes().OfType<LiteralExpressionSyntax>().Where(l => l.IsKind(SyntaxKind.StringLiteralExpression)))
            {
                var v = lit.Token.ValueText;
                if (Polish.IsMatch(v) || v.Length < 3 || !Wordy.IsMatch(v)) continue;
                if (SkipReason(lit) is "" or "const" or "atrybut" or "nameof") continue;
                if (lit.Ancestors().OfType<InterpolatedStringExpressionSyntax>().Any()) continue;
                Console.WriteLine($"{f}:{lit.GetLocation().GetLineSpan().StartLinePosition.Line + 1}: {Short(v)}");
            }
            foreach (var s in root.DescendantNodes().OfType<InterpolatedStringExpressionSyntax>())
            {
                var lits = string.Concat(s.Contents.OfType<InterpolatedStringTextSyntax>().Select(t => t.TextToken.ValueText)).Trim();
                if (Polish.IsMatch(lits) || lits.Length < 4 || !Regex.IsMatch(lits, @"[A-Za-z]{3,} [A-Za-z]{2,}")) continue;
                if (SkipReason(s) is "" or "const") continue;
                Console.WriteLine($"{f}:{s.GetLocation().GetLineSpan().StartLinePosition.Line + 1}: {Short(s.ToString())}");
            }
        }
        return 0;
    }

    // ------------------------------------------------------------------ klucze

    record Key(string Text, string File, int Line, bool Plural = false);

    static IEnumerable<Key> KeysOf(string f)
    {
        var text = File.ReadAllText(f);
        if (f.EndsWith(".xaml"))
        {
            foreach (Match m in XamlT.Matches(text))
            {
                int line = text.AsSpan(0, m.Index).Count('\n') + 1;
                var k = m.Groups["q"].Success ? m.Groups["q"].Value : m.Groups["u"].Value.Trim();
                yield return new Key(System.Net.WebUtility.HtmlDecode(k), f, line);
            }
            yield break;
        }
        var root = CSharpSyntaxTree.ParseText(text, path: f).GetRoot();
        foreach (var inv in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            // L.T / L.F / L.Pl oraz pomocnicze Pl(...) / X.Pl(...) (wołają L.Pl)
            string? name = inv.Expression switch
            {
                MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.Text: "L" } } m => m.Name.Identifier.Text,
                MemberAccessExpressionSyntax { Name.Identifier.Text: "Pl" } => "Pl",
                IdentifierNameSyntax { Identifier.Text: "Pl" } => "Pl",
                _ => null,
            };
            if (name == null) continue;
            var a = inv.ArgumentList.Arguments;
            int line = inv.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
            switch (name)
            {
                case "T" or "F" when a.Count >= 1:
                    if (KeyOf(a[0].Expression) is { } k) yield return new Key(k, f, line);
                    break;
                case "Pl" when a.Count == 4:
                    var parts = a.Skip(1).Select(x => KeyOf(x.Expression)).ToList();
                    if (parts.All(p => p != null)) yield return new Key(string.Join("|", parts), f, line, true);
                    break;
            }
        }
    }

    static string? KeyOf(ExpressionSyntax e) => e switch
    {
        LiteralExpressionSyntax l when l.IsKind(SyntaxKind.StringLiteralExpression) => l.Token.ValueText,
        InterpolatedStringExpressionSyntax s => InterpolatedKey(s),
        _ => null,
    };

    static string InterpolatedKey(InterpolatedStringExpressionSyntax s)
    {
        var sb = new StringBuilder();
        int i = 0;
        foreach (var c in s.Contents)
        {
            if (c is InterpolatedStringTextSyntax t) sb.Append(Unescape(t.TextToken.ValueText).Replace("{", "{{").Replace("}", "}}"));
            else if (c is InterpolationSyntax h)
            {
                sb.Append('{').Append(i++);
                if (h.AlignmentClause != null) sb.Append(',').Append(h.AlignmentClause.Value.ToString().Replace(" ", ""));
                if (h.FormatClause != null) sb.Append(':').Append(h.FormatClause.FormatStringToken.ValueText);
                sb.Append('}');
            }
        }
        return sb.ToString();
    }

    /// <summary>Tekst z $"…" bywa jeszcze z podwójnymi klamrami (jak w źródle) - do postaci, którą dostaje L.Handler.</summary>
    static string Unescape(string s) => s.Replace("{{", "{").Replace("}}", "}");

    static int PrintKeys(List<string> files)
    {
        foreach (var k in files.SelectMany(KeysOf)) Console.WriteLine($"{k.File}:{k.Line}: {k.Text}");
        return 0;
    }

    // ------------------------------------------------------------------ słowniki

    static readonly JsonSerializerOptions ReadOpts = new() { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    static readonly JsonSerializerOptions WriteOpts = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    static readonly string[] Platforms = { "windows", "linux", "android" };

    /// <summary>Słownik tak, jak widzi go L na danym systemie: najpierw en/&lt;system&gt;/, potem wspólne.
    /// Bez systemu: wszystkie pliki (wspólne i obu systemów).</summary>
    static Dictionary<string, (string File, string Value)> LoadAll(string? platform = null)
    {
        var all = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
        if (!Directory.Exists(DictDir)) return all;
        var dirs = platform != null ? new[] { platform } : Platforms;
        var files = dirs.Select(d => Path.Combine(DictDir, d)).Where(Directory.Exists)
            .SelectMany(d => Directory.EnumerateFiles(d, "*.json").Order())
            .Concat(Directory.EnumerateFiles(DictDir, "*.json").Order());
        foreach (var f in files)
            foreach (var (k, v) in JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(f), ReadOpts) ?? new())
                all.TryAdd(k, (Path.GetRelativePath(DictDir, f).Replace('\\', '/'), v));
        return all;
    }

    /// <summary>Na których systemach działa kod z pliku (Core i narzędzia: na obu).</summary>
    static string[] PlatformsOf(string file) =>
        file.Contains("Explorer3000.Windows") ? new[] { "windows" } :
        file.Contains("Explorer3000.Linux") ? new[] { "linux" } :
        file.Contains("Explorer3000.Android") ? new[] { "android" } : Platforms;

    static int Missing(string dictFile, List<string> files)
    {
        var all = LoadAll();
        var existing = File.Exists(dictFile)
            ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(dictFile), ReadOpts) ?? new()
            : new Dictionary<string, string>();
        int added = 0;
        foreach (var k in files.SelectMany(KeysOf))
            if (!all.ContainsKey(k.Text) && !existing.ContainsKey(k.Text)) { existing[k.Text] = ""; added++; }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(dictFile))!);
        File.WriteAllText(dictFile, JsonSerializer.Serialize(existing, WriteOpts) + "\n", new UTF8Encoding(false));
        Console.WriteLine($"{dictFile}: dopisane {added}, razem {existing.Count}");
        return 0;
    }

    static readonly Regex Hole = new(@"(?<!\{)\{(\d+)(?:[,:][^}]*)?\}");

    /// <summary>Bez argumentów cały src/; z plikami / folderami raport BRAK / NIEOWINIĘTE tylko dla nich (klucze z całego src/).</summary>
    static int Check(string[] only)
    {
        var files = Files(new[] { "src" });
        var mine = only.Length == 0 ? files.ToHashSet() : Files(only).ToHashSet();
        var keys = files.SelectMany(KeysOf).ToList();
        var all = LoadAll();
        var byPlatform = Platforms.ToDictionary(p => p, p => LoadAll(p));
        int problems = 0;

        foreach (var g in keys.Where(k => mine.Contains(k.File))
                     .SelectMany(k => PlatformsOf(k.File).Select(p => (k, p)))
                     .GroupBy(x => (x.k.Text, x.p), x => x.k))
        {
            var k = g.First();
            if (!byPlatform[g.Key.p].TryGetValue(k.Text, out var e)) { Console.WriteLine($"BRAK ({g.Key.p}) {k.File}:{k.Line}: {Short(k.Text)}"); problems++; continue; }
            if (string.IsNullOrWhiteSpace(e.Value)) { Console.WriteLine($"PUSTE {e.File}: {Short(k.Text)}"); problems++; continue; }
            var a = Hole.Matches(k.Text).Select(m => m.Groups[1].Value).Distinct().Order();
            var b = Hole.Matches(e.Value).Select(m => m.Groups[1].Value).Distinct().Order();
            if (!a.SequenceEqual(b)) { Console.WriteLine($"WZORZEC {e.File}: {Short(k.Text)} => {Short(e.Value)}"); problems++; }
            if (g.Any(x => x.Plural) && !e.Value.Contains('|'))
            { Console.WriteLine($"LICZEBNIK {e.File}: {k.Text} => {e.Value} (oczekiwane „jeden|wiele”)"); problems++; }
        }

        var used = keys.Select(k => k.Text).ToHashSet();
        foreach (var (k, (f, _)) in all.Where(x => only.Length == 0 && !used.Contains(x.Key)))
            Console.WriteLine($"NIEUŻYWANE {f}: {Short(k)}");

        int unwrapped = 0;
        foreach (var f in files.Where(f => f.EndsWith(".cs") && mine.Contains(f)))
        {
            var root = CSharpSyntaxTree.ParseText(File.ReadAllText(f), path: f).GetRoot();
            foreach (var n in root.DescendantNodes())
            {
                ExpressionSyntax? e = n switch
                {
                    LiteralExpressionSyntax l when l.IsKind(SyntaxKind.StringLiteralExpression) && IsPolishText(l.Token.ValueText) => l,
                    InterpolatedStringExpressionSyntax s when IsPolishText(string.Concat(s.Contents.OfType<InterpolatedStringTextSyntax>().Select(t => t.TextToken.ValueText))) => s,
                    _ => null,
                };
                if (e == null || SkipReason(e) == "" || IsAllowed(e)) continue;
                if (e.Ancestors().OfType<InterpolatedStringExpressionSyntax>().Any(s => SkipReason(s) == "")) continue;
                Console.WriteLine($"NIEOWINIĘTE {f}:{e.GetLocation().GetLineSpan().StartLinePosition.Line + 1}: {Short(e.ToString())}");
                unwrapped++;
            }
        }

        Console.WriteLine($"Klucze: {used.Count}, słownik: {all.Count}, problemy: {problems}, nieowinięte: {unwrapped}");
        return problems > 0 ? 1 : 0;
    }

    /// <summary>Napis celowo bez tłumaczenia: komentarz <c>// i18n: bez tłumaczenia</c> w tej samej linii albo linię wyżej.</summary>
    static bool IsAllowed(SyntaxNode n)
    {
        var line = n.GetLocation().GetLineSpan().StartLinePosition.Line;
        var text = n.SyntaxTree.GetText();
        for (int i = Math.Max(0, line - 1); i <= line; i++)
            if (text.Lines[i].ToString().Contains("i18n: bez tłumaczenia")) return true;
        // const: nie da się owinąć; liczy się użycie (L.T(STAŁA) nie jest kluczem - takie stałe trzeba przenieść)
        return false;
    }
}
