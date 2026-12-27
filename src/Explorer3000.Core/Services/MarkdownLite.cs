using System.Text;

namespace Explorer3000.Services;

/// <summary>
/// Minimalny parser Markdownu dla okna raportu i podglądu plików: nagłówki, akapity, listy, tabele, bloki kodu
/// oraz w tekście <c>**pogrubienie**</c>, <c>`kod`</c> i znaki ucieczki. Podgląd (tryb dokumentu) dokłada listy
/// numerowane, cytaty, linie poziome, kursywę, odnośniki i obrazy jako podpis. Interfejs tylko rysuje gotowe bloki.
/// </summary>
public static class MarkdownLite
{
    public abstract record Block;
    public sealed record Heading(int Level, IReadOnlyList<Span> Text) : Block;
    public sealed record Paragraph(IReadOnlyList<Span> Text) : Block;
    public sealed record BulletList(IReadOnlyList<IReadOnlyList<Span>> Items, IReadOnlyList<int>? Levels = null) : Block;
    public sealed record NumberedList(IReadOnlyList<IReadOnlyList<Span>> Items, int Start) : Block;
    public sealed record Quote(IReadOnlyList<Span> Text) : Block;
    public sealed record Rule : Block;
    /// <summary>Tabela: pierwszy wiersz to nagłówek. <see cref="RightAligned"/>: kolumny wyrównane do prawej (<c>---:</c>).</summary>
    public sealed record Table(IReadOnlyList<IReadOnlyList<IReadOnlyList<Span>>> Rows, IReadOnlyList<bool> RightAligned) : Block;
    public sealed record CodeBlock(string Text, string Language = "") : Block;

    public sealed record Span(string Text, bool Bold = false, bool Code = false, bool Italic = false, string? Link = null);

    /// <param name="document">Tryb podglądu pliku; raporty zostają przy prostszym czytaniu (te same bloki co dotąd).</param>
    public static List<Block> Parse(string markdown, bool document = false)
    {
        var blocks = new List<Block>();
        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        var para = new List<string>();
        var bullets = new List<IReadOnlyList<Span>>();
        var levels = new List<int>();
        var numbers = new List<IReadOnlyList<Span>>();
        int firstNumber = 1;
        var quote = new List<string>();
        var table = new List<string>();
        List<Span> Text(string t) => Inline(t, document);

        void FlushPara()
        {
            if (para.Count > 0) blocks.Add(new Paragraph(Text(string.Join(" ", para))));
            para.Clear();
        }
        void FlushBullets()
        {
            if (bullets.Count > 0) blocks.Add(new BulletList(bullets.ToList(), levels.Any(l => l > 0) ? levels.ToList() : null));
            bullets.Clear();
            levels.Clear();
            if (numbers.Count > 0) blocks.Add(new NumberedList(numbers.ToList(), firstNumber));
            numbers.Clear();
            if (quote.Count > 0) blocks.Add(new Quote(Text(string.Join(" ", quote))));
            quote.Clear();
        }
        void FlushTable()
        {
            if (table.Count > 0) blocks.Add(ParseTable(table, document));
            table.Clear();
        }
        void FlushAll()
        {
            FlushPara();
            FlushBullets();
            FlushTable();
        }

        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var t = line.Trim();

            if (t.StartsWith("```"))
            {
                FlushAll();
                var tag = document ? t.TrimStart('`').Trim() : "";
                var code = new StringBuilder();
                for (i++; i < lines.Length && !lines[i].Trim().StartsWith("```"); i++) code.AppendLine(lines[i]);
                blocks.Add(new CodeBlock(code.ToString().TrimEnd('\n', '\r'), tag));
                continue;
            }
            if (t.Length == 0)
            {
                FlushAll();
                continue;
            }
            if (t.StartsWith('|'))
            {
                FlushPara();
                FlushBullets();
                table.Add(t);
                continue;
            }
            FlushTable();
            if (t.StartsWith('#'))
            {
                int level = t.TakeWhile(c => c == '#').Count();
                if (level <= 6 && t.Length > level && t[level] == ' ')
                {
                    FlushAll();
                    blocks.Add(new Heading(level, Text(t[(level + 1)..].Trim())));
                    continue;
                }
            }
            if (document && t.Length >= 3 && (t.All(c => c is '-' or ' ') || t.All(c => c is '*' or ' ') || t.All(c => c is '_' or ' ')) && t.Count(c => c != ' ') >= 3)
            {
                FlushAll();
                blocks.Add(new Rule());
                continue;
            }
            if (t.StartsWith("- ") || t.StartsWith("* ") || document && t.StartsWith("+ "))
            {
                FlushPara();
                if (numbers.Count > 0 || quote.Count > 0) FlushBullets();
                bullets.Add(Text(t[2..]));
                levels.Add(document ? Math.Min(3, (line.Length - line.TrimStart().Length) / 2) : 0);
                continue;
            }
            if (document && NumberPrefix(t) is { } number)
            {
                FlushPara();
                if (bullets.Count > 0 || quote.Count > 0) FlushBullets();
                if (numbers.Count == 0) firstNumber = number.Value;
                numbers.Add(Text(t[number.Length..]));
                continue;
            }
            if (document && t.StartsWith('>'))
            {
                FlushPara();
                if (bullets.Count > 0 || numbers.Count > 0) FlushBullets();
                quote.Add(t.TrimStart('>', ' '));
                continue;
            }
            FlushBullets();
            para.Add(t);
        }
        FlushAll();
        return blocks;
    }

    /// <summary>„12. ” albo „12) ” na początku linii.</summary>
    static (int Value, int Length)? NumberPrefix(string t)
    {
        int digits = t.TakeWhile(char.IsAsciiDigit).Count();
        if (digits is 0 or > 6 || t.Length < digits + 2 || t[digits] is not ('.' or ')') || t[digits + 1] != ' ') return null;
        return (int.Parse(t[..digits]), digits + 2);
    }

    static Table ParseTable(List<string> lines, bool document)
    {
        var rows = new List<IReadOnlyList<IReadOnlyList<Span>>>();
        var right = new List<bool>();
        foreach (var line in lines)
        {
            var cells = SplitRow(line);
            if (cells.All(c => c.Trim().Trim(':').Length > 0 && c.Trim().Trim(':').All(ch => ch == '-')))
            {
                right = cells.Select(c => c.Trim().EndsWith(':')).ToList();
                continue;
            }
            rows.Add(cells.Select(c => (IReadOnlyList<Span>)Inline(c.Trim(), document)).ToList());
        }
        return new Table(rows, right);
    }

    /// <summary>Komórki wiersza tabeli; <c>\|</c> i <c>|</c> wewnątrz <c>`kodu`</c> nie dzielą.</summary>
    static List<string> SplitRow(string line)
    {
        var t = line.Trim();
        if (t.StartsWith('|')) t = t[1..];
        if (t.EndsWith('|') && !t.EndsWith("\\|")) t = t[..^1];
        var cells = new List<string>();
        var sb = new StringBuilder();
        bool code = false;
        for (int i = 0; i < t.Length; i++)
        {
            char c = t[i];
            if (c == '\\' && i + 1 < t.Length && !code)
            {
                sb.Append(c).Append(t[++i]);
                continue;
            }
            if (c == '`') code = !code;
            if (c == '|' && !code)
            {
                cells.Add(sb.ToString());
                sb.Clear();
                continue;
            }
            sb.Append(c);
        }
        cells.Add(sb.ToString());
        return cells;
    }

    /// <summary>Tekst w linii: <c>**pogrubienie**</c>, <c>`kod`</c> (też <c>`` ` ``</c>) i <c>\</c> jako ucieczka.</summary>
    public static List<Span> Inline(string text, bool document = false)
    {
        var spans = new List<Span>();
        var sb = new StringBuilder();
        bool bold = false, italic = false;

        void Flush()
        {
            if (sb.Length > 0) spans.Add(new Span(sb.ToString(), bold, Italic: italic));
            sb.Clear();
        }

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\\' && i + 1 < text.Length && !char.IsLetterOrDigit(text[i + 1]))
            {
                sb.Append(text[++i]);
                continue;
            }
            if (c == '`')
            {
                int ticks = 1;
                while (i + ticks < text.Length && text[i + ticks] == '`') ticks++;
                var fence = new string('`', ticks);
                int end = text.IndexOf(fence, i + ticks, StringComparison.Ordinal);
                if (end > 0)
                {
                    Flush();
                    var code = text[(i + ticks)..end];
                    if (ticks > 1 && code.Length >= 2 && code[0] == ' ' && code[^1] == ' ') code = code[1..^1];
                    spans.Add(new Span(code, bold, Code: true, Italic: italic));
                    i = end + ticks - 1;
                    continue;
                }
            }
            if (c == '*' && i + 1 < text.Length && text[i + 1] == '*')
            {
                Flush();
                bold = !bold;
                i++;
                continue;
            }
            if (document && c is '[' or '!' && LinkAt(text, i) is { } link)
            {
                Flush();
                spans.Add(link.Image
                    ? new Span("🖼 " + (link.Text.Length > 0 ? link.Text : link.Url), bold, Italic: true)
                    : new Span(link.Text.Length > 0 ? link.Text : link.Url, bold, Italic: italic, Link: link.Url));
                i += link.Length - 1;
                continue;
            }
            if (document && c is '*' or '_' && Emphasis(text, i, c, italic))
            {
                Flush();
                italic = !italic;
                continue;
            }
            sb.Append(c);
        }
        Flush();
        return spans;
    }

    static (string Text, string Url, int Length, bool Image)? LinkAt(string s, int i)
    {
        bool image = s[i] == '!';
        int open = image ? i + 1 : i;
        if (open >= s.Length || s[open] != '[') return null;
        int close = s.IndexOf(']', open + 1);
        if (close < 0 || close + 1 >= s.Length || s[close + 1] != '(') return null;
        int depth = 1, end = close + 2;
        for (; end < s.Length; end++)
        {
            if (s[end] == '(') depth++;
            else if (s[end] == ')' && --depth == 0) break;
        }
        if (end >= s.Length) return null;
        var url = s[(close + 2)..end].Trim();
        int space = url.IndexOf(' '); // tytuł w cudzysłowie po adresie
        if (space > 0) url = url[..space];
        return (s[(open + 1)..close], url, end + 1 - i, image);
    }

    /// <summary>Czy <c>*</c> albo <c>_</c> otwiera lub zamyka kursywę. Podkreślenie w środku słowa (nazwy zmiennych) to nie kursywa.</summary>
    static bool Emphasis(string s, int i, char mark, bool open)
    {
        char before = i > 0 ? s[i - 1] : ' ', after = i + 1 < s.Length ? s[i + 1] : ' ';
        if (mark == '_' && char.IsLetterOrDigit(open ? after : before)) return false;
        if (open) return !char.IsWhiteSpace(before);
        if (char.IsWhiteSpace(after)) return false;
        for (int j = i + 1; j < s.Length; j++)
            if (s[j] == mark && !char.IsWhiteSpace(s[j - 1]) && (mark != '_' || j + 1 >= s.Length || !char.IsLetterOrDigit(s[j + 1]))) return true;
        return false;
    }

    /// <summary>Sam tekst (np. do kopiowania albo dostępności).</summary>
    public static string Plain(IEnumerable<Span> spans) => string.Concat(spans.Select(s => s.Text));
}
