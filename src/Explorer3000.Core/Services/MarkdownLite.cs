using System.Text;

namespace Explorer3000.Services;

/// <summary>
/// Minimalny parser Markdownu dla okna raportu: nagłówki, akapity, listy, tabele, bloki kodu
/// oraz w tekście <c>**pogrubienie**</c>, <c>`kod`</c> i znaki ucieczki. Wystarcza dla raportów synchronizacji;
/// interfejs (WPF, Avalonia) tylko rysuje gotowe bloki.
/// </summary>
public static class MarkdownLite
{
    public abstract record Block;
    public sealed record Heading(int Level, IReadOnlyList<Span> Text) : Block;
    public sealed record Paragraph(IReadOnlyList<Span> Text) : Block;
    public sealed record BulletList(IReadOnlyList<IReadOnlyList<Span>> Items) : Block;
    /// <summary>Tabela: pierwszy wiersz to nagłówek. <see cref="RightAligned"/>: kolumny wyrównane do prawej (<c>---:</c>).</summary>
    public sealed record Table(IReadOnlyList<IReadOnlyList<IReadOnlyList<Span>>> Rows, IReadOnlyList<bool> RightAligned) : Block;
    public sealed record CodeBlock(string Text) : Block;

    public sealed record Span(string Text, bool Bold = false, bool Code = false);

    public static List<Block> Parse(string markdown)
    {
        var blocks = new List<Block>();
        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        var para = new List<string>();
        var bullets = new List<IReadOnlyList<Span>>();
        var table = new List<string>();

        void FlushPara()
        {
            if (para.Count > 0) blocks.Add(new Paragraph(Inline(string.Join(" ", para))));
            para.Clear();
        }
        void FlushBullets()
        {
            if (bullets.Count > 0) blocks.Add(new BulletList(bullets.ToList()));
            bullets.Clear();
        }
        void FlushTable()
        {
            if (table.Count > 0) blocks.Add(ParseTable(table));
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
                var code = new StringBuilder();
                for (i++; i < lines.Length && !lines[i].Trim().StartsWith("```"); i++) code.AppendLine(lines[i]);
                blocks.Add(new CodeBlock(code.ToString().TrimEnd('\n', '\r')));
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
                    blocks.Add(new Heading(level, Inline(t[(level + 1)..].Trim())));
                    continue;
                }
            }
            if (t.StartsWith("- ") || t.StartsWith("* "))
            {
                FlushPara();
                bullets.Add(Inline(t[2..]));
                continue;
            }
            FlushBullets();
            para.Add(t);
        }
        FlushAll();
        return blocks;
    }

    static Table ParseTable(List<string> lines)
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
            rows.Add(cells.Select(c => (IReadOnlyList<Span>)Inline(c.Trim())).ToList());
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
    public static List<Span> Inline(string text)
    {
        var spans = new List<Span>();
        var sb = new StringBuilder();
        bool bold = false;

        void Flush()
        {
            if (sb.Length > 0) spans.Add(new Span(sb.ToString(), bold));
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
                    spans.Add(new Span(code, bold, Code: true));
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
            sb.Append(c);
        }
        Flush();
        return spans;
    }

    /// <summary>Sam tekst (np. do kopiowania albo dostępności).</summary>
    public static string Plain(IEnumerable<Span> spans) => string.Concat(spans.Select(s => s.Text));
}
