using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Explorer3000.Services;
using static Explorer3000.Services.MarkdownLite;
using Span = Explorer3000.Services.MarkdownLite.Span;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Rysuje bloki z <see cref="MarkdownLite"/>: w oknie raportu i w podglądzie plików. W podglądzie (<c>narrow</c>)
/// tabele dzielą szerokość, zamiast mieć stałe kolumny.
/// </summary>
static class MarkdownView
{
    static readonly IBrush CodeBack = Look.CodeBlock;

    public static Control Render(Block block) => Render(block, narrow: false);

    public static Control Render(Block block, bool narrow)
    {
        switch (block)
        {
            case Heading h:
                var ht = Text(h.Text);
                ht.FontSize = h.Level switch { 1 => 22, 2 => 17, _ => 14.5 };
                ht.FontWeight = FontWeight.SemiBold;
                if (h.Level != 2)
                {
                    ht.Margin = new Thickness(0, h.Level == 1 ? 14 : 10, 0, 6);
                    return ht;
                }
                return new Border
                {
                    Child = ht,
                    BorderBrush = Look.AccentText,
                    BorderThickness = new Thickness(0, 0, 0, 1),
                    Padding = new Thickness(0, 0, 0, 3),
                    Margin = new Thickness(0, 18, 0, 6),
                };
            case Paragraph p:
                var pt = Text(p.Text);
                pt.Margin = new Thickness(0, 0, 0, 8);
                return pt;
            case BulletList l:
                return List(l.Items.Select((item, i) => ("•", item, l.Levels?[i] ?? 0)));
            case NumberedList n:
                return List(n.Items.Select((item, i) => ($"{n.Start + i}.", item, 0)));
            case Quote q:
                return new Border
                {
                    BorderBrush = Look.AccentText,
                    BorderThickness = new Thickness(3, 0, 0, 0),
                    Padding = new Thickness(10, 2, 0, 2),
                    Margin = new Thickness(0, 0, 0, 8),
                    Child = Text(q.Text),
                };
            case Rule:
                return new Border { Height = 1, Background = Look.Stroke, Margin = new Thickness(0, 4, 0, 12) };
            case Table t:
                return RenderTable(t, narrow);
            case CodeBlock c:
                var code = new SelectableTextBlock { FontFamily = CodeText.Mono, FontSize = 12, TextWrapping = TextWrapping.Wrap };
                code.Inlines = CodeText.Inlines(c.Text, CodeColors.LanguageForTag(c.Language));
                return new Border { Background = CodeBack, Padding = new Thickness(8), Margin = new Thickness(0, 0, 0, 8), Child = code };
            default:
                return new Control();
        }
    }

    static Control List(IEnumerable<(string Mark, IReadOnlyList<Span> Text, int Level)> items)
    {
        var list = new StackPanel { Margin = new Thickness(4, 0, 0, 8), Spacing = 2 };
        foreach (var (mark, text, level) in items)
        {
            var row = new DockPanel { Margin = new Thickness(level * 16, 0, 0, 0) };
            var dot = new TextBlock { Text = mark, MinWidth = 16, Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Top };
            DockPanel.SetDock(dot, Dock.Left);
            row.Children.Add(dot);
            row.Children.Add(Text(text));
            list.Children.Add(row);
        }
        return list;
    }

    static Control RenderTable(Table t, bool narrow)
    {
        int cols = t.Rows.Count == 0 ? 0 : t.Rows.Max(r => r.Count);
        // Wąskie tabele (podsumowanie uruchomienia) - stałe kolumny; szerokie (raport zadań) - dzielą szerokość okna.
        bool wide = narrow || cols > 4;
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 10), HorizontalAlignment = wide ? HorizontalAlignment.Stretch : HorizontalAlignment.Left };
        for (int c = 0; c < cols; c++)
            grid.ColumnDefinitions.Add(new ColumnDefinition(wide ? new GridLength(c == 0 && !narrow ? 1.4 : 1, GridUnitType.Star) : new GridLength(c == 0 ? 220 : 160)));
        for (int r = 0; r < t.Rows.Count; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            for (int c = 0; c < cols; c++)
            {
                var spans = c < t.Rows[r].Count ? t.Rows[r][c] : Array.Empty<Span>();
                var tb = Text(spans);
                if (r == 0) tb.FontWeight = FontWeight.SemiBold;
                if (c < t.RightAligned.Count && t.RightAligned[c]) tb.TextAlignment = TextAlignment.Right;
                var cell = new Border { Child = tb, Padding = new Thickness(6, 3), BorderBrush = Look.Stroke, BorderThickness = new Thickness(0, 0, 0, 1) };
                Grid.SetRow(cell, r);
                Grid.SetColumn(cell, c);
                grid.Children.Add(cell);
            }
        }
        return grid;
    }

    static SelectableTextBlock Text(IEnumerable<Span> spans)
    {
        var tb = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13.5 };
        var inlines = new InlineCollection();
        foreach (var s in spans)
        {
            var run = new Run(s.Text);
            if (s.Bold) run.FontWeight = FontWeight.SemiBold;
            if (s.Italic) run.FontStyle = FontStyle.Italic;
            if (s.Code)
            {
                run.FontFamily = CodeText.Mono;
                run.FontSize = 12.5;
                run.Background = CodeBack;
            }
            // Odnośnik tylko wygląda jak odnośnik: podgląd niczego sam nie otwiera, adres widać w dymku.
            if (s.Link != null)
            {
                run.Foreground = Look.AccentText;
                run.TextDecorations = TextDecorations.Underline;
            }
            inlines.Add(run);
        }
        tb.Inlines = inlines;
        var links = spans.Where(s => s.Link != null).Select(s => s.Link!).Distinct().ToList();
        if (links.Count > 0) ToolTip.SetTip(tb, string.Join("\n", links.Select(PathUtil.Printable)));
        return tb;
    }
}
