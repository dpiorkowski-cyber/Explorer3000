using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using Explorer3000.Services;
using static Explorer3000.Services.MarkdownLite;
using List = System.Windows.Documents.List;
using Paragraph = System.Windows.Documents.Paragraph;
using Table = System.Windows.Documents.Table;
using Span = Explorer3000.Services.MarkdownLite.Span;

namespace Explorer3000.Controls;

/// <summary>Bloki z <see cref="MarkdownLite"/> jako dokument WPF: w oknie raportu i w podglądzie plików.</summary>
static class MarkdownDocument
{
    /// <param name="markdown">Tekst Markdown.</param>
    /// <param name="file">Plik z dysku: także cytaty, listy numerowane i odnośniki.</param>
    /// <param name="narrow">Wąski widok (podgląd): tabele dzielą szerokość, zamiast mieć stałe kolumny.</param>
    /// <param name="maxBlocks">Ile bloków najwyżej.</param>
    public static FlowDocument Render(string markdown, bool file = false, bool narrow = false, int maxBlocks = int.MaxValue)
    {
        var doc = new FlowDocument
        {
            FontFamily = new FontFamily("Segoe UI, Tahoma"), // druga na wypadek braku pierwszej, patrz CodeText.Mono
            FontSize = 13.5,
            PagePadding = new Thickness(8, 4, 8, 16),
            TextAlignment = TextAlignment.Left,
        };
        doc.SetResourceReference(FlowDocument.ForegroundProperty, "TextFillColorPrimaryBrush");
        foreach (var block in Parse(markdown, file).Take(maxBlocks))
            if (Element(block, narrow) is { } element) doc.Blocks.Add(element);
        return doc;
    }

    static System.Windows.Documents.Block? Element(MarkdownLite.Block block, bool narrow)
    {
        switch (block)
        {
            case Heading h:
                var hp = Para(h.Text);
                hp.FontSize = h.Level switch { 1 => 22, 2 => 17, _ => 14.5 };
                hp.FontWeight = FontWeights.SemiBold;
                hp.Margin = new Thickness(0, h.Level <= 2 ? 18 : 10, 0, 6);
                if (h.Level == 2)
                {
                    hp.BorderThickness = new Thickness(0, 0, 0, 1);
                    hp.BorderBrush = Look.AccentText;
                    hp.Padding = new Thickness(0, 0, 0, 3);
                }
                return hp;
            case MarkdownLite.Paragraph p:
                var pp = Para(p.Text);
                pp.Margin = new Thickness(0, 0, 0, 8);
                return pp;
            case BulletList l:
                return Bullets(l);
            case NumberedList n:
                var numbered = new List { MarkerStyle = TextMarkerStyle.Decimal, StartIndex = Math.Max(1, n.Start), Margin = new Thickness(0, 0, 0, 8), Padding = new Thickness(24, 0, 0, 0) };
                foreach (var item in n.Items)
                {
                    var np = Para(item);
                    np.Margin = new Thickness(0, 1, 0, 1);
                    numbered.ListItems.Add(new ListItem(np));
                }
                return numbered;
            case Quote q:
                var quote = Para(q.Text);
                quote.BorderBrush = Look.AccentText;
                quote.BorderThickness = new Thickness(3, 0, 0, 0);
                quote.Padding = new Thickness(10, 2, 0, 2);
                quote.Margin = new Thickness(0, 0, 0, 8);
                return quote;
            case Rule:
                var rule = new Paragraph { FontSize = 1, BorderThickness = new Thickness(0, 0, 0, 1), Margin = new Thickness(0, 4, 0, 12) };
                rule.SetResourceReference(System.Windows.Documents.Block.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
                return rule;
            case MarkdownLite.Table t:
                return RenderTable(t, narrow);
            case CodeBlock c:
                var code = new Paragraph
                {
                    FontFamily = CodeText.Mono,
                    FontSize = 12,
                    Background = Look.CodeBlock,
                    Padding = new Thickness(8),
                    Margin = new Thickness(0, 0, 0, 8),
                };
                code.Inlines.AddRange(CodeText.Inlines(c.Text, CodeColors.LanguageForTag(c.Language)));
                return code;
            default:
                return null;
        }
    }

    /// <summary>Wcięcia z pliku jako listy w listach, żeby razem z tekstem przesuwał się punktor.</summary>
    static List Bullets(BulletList source)
    {
        var levels = new List<List> { new() { MarkerStyle = TextMarkerStyle.Disc, Margin = new Thickness(0, 0, 0, 8), Padding = new Thickness(18, 0, 0, 0) } };
        for (int i = 0; i < source.Items.Count; i++)
        {
            // O jeden poziom w głąb na raz, także gdy plik przeskakuje dwa.
            int level = Math.Clamp(source.Levels?[i] ?? 0, 0, levels[^1].ListItems.Count == 0 ? levels.Count - 1 : levels.Count);
            if (level == levels.Count)
            {
                var sub = new List { MarkerStyle = TextMarkerStyle.Circle, Margin = new Thickness(0), Padding = new Thickness(18, 0, 0, 0) };
                levels[^1].ListItems.LastListItem.Blocks.Add(sub);
                levels.Add(sub);
            }
            else levels.RemoveRange(level + 1, levels.Count - level - 1);
            var p = Para(source.Items[i]);
            p.Margin = new Thickness(0, 1, 0, 1);
            levels[level].ListItems.Add(new ListItem(p));
        }
        return levels[0];
    }

    static Table RenderTable(MarkdownLite.Table t, bool narrow)
    {
        int cols = t.Rows.Count == 0 ? 0 : t.Rows.Max(r => r.Count);
        var table = new Table { CellSpacing = 0, Margin = new Thickness(0, 0, 0, 10) };
        for (int c = 0; c < cols; c++)
            table.Columns.Add(new TableColumn { Width = narrow ? new GridLength(1, GridUnitType.Star) : new GridLength(c == 0 ? 220 : 160) });
        var group = new TableRowGroup();
        for (int r = 0; r < t.Rows.Count; r++)
        {
            var row = new TableRow();
            for (int c = 0; c < cols; c++)
            {
                var spans = c < t.Rows[r].Count ? t.Rows[r][c] : Array.Empty<Span>();
                var p = Para(spans);
                p.Margin = new Thickness(0);
                if (c < t.RightAligned.Count && t.RightAligned[c]) p.TextAlignment = TextAlignment.Right;
                if (r == 0) p.FontWeight = FontWeights.SemiBold;
                var cell = new TableCell(p) { Padding = new Thickness(6, 3, 6, 3), BorderThickness = new Thickness(0, 0, 0, 1) };
                cell.SetResourceReference(TableCell.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
                row.Cells.Add(cell);
            }
            group.Rows.Add(row);
        }
        table.RowGroups.Add(group);
        return table;
    }

    static Paragraph Para(IEnumerable<Span> spans)
    {
        var p = new Paragraph();
        foreach (var s in spans)
        {
            var run = new Run(s.Text);
            if (s.Bold) run.FontWeight = FontWeights.SemiBold;
            if (s.Italic) run.FontStyle = FontStyles.Italic;
            if (s.Code)
            {
                run.FontFamily = CodeText.Mono;
                run.FontSize = 12.5;
                run.Background = Look.CodeBlock;
            }
            // Odnośnik tylko wygląda jak odnośnik: podgląd niczego sam nie otwiera, adres widać w dymku.
            if (s.Link != null)
            {
                run.Foreground = Look.AccentText;
                run.TextDecorations = TextDecorations.Underline;
                run.ToolTip = PathUtil.Printable(s.Link);
            }
            p.Inlines.Add(run);
        }
        return p;
    }
}
