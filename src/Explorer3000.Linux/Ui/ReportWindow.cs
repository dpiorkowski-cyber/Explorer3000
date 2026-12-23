using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Explorer3000.Linux.Services;
using Explorer3000.Services;
using static Explorer3000.Services.MarkdownLite;
using Span = Explorer3000.Services.MarkdownLite.Span;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Raport albo log synchronizacji w programie: same podsumowania (bez dziennika zdarzeń, który bywa długi
/// na dziesiątki tysięcy wierszy). Pełny raport otwiera „Otwórz w Markdown” (domyślny program dla .md),
/// a „Pokaż plik raportu” wskazuje plik w Explorer3000. Okno nie blokuje programu.
/// </summary>
public sealed class ReportWindow : Window
{
    static readonly IBrush CodeBack = Look.CodeBlock;
    static readonly FontFamily Mono = new("monospace");

    /// <param name="markdown">Pełny raport; w oknie widać go bez dziennika.</param>
    /// <param name="file">Plik z pełnym raportem. Gdy go nie ma, „Otwórz w Markdown” zapisuje raport do pliku tymczasowego.</param>
    /// <param name="guide">Poradnik, nie raport: tekst w całości, bez uwagi o dzienniku zdarzeń.</param>
    public ReportWindow(string title, string markdown, string? file = null, bool guide = false)
    {
        Title = title;
        Width = 900;
        Height = 640;
        MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Topmost = App.Config?.AlwaysOnTop == true;

        var shown = markdown;
        if (!guide)
        {
            shown = Explorer3000.Services.Sync.SyncReport.WithoutJournal(markdown, out int removed);
            shown += "\n" + Explorer3000.Services.Sync.SyncReport.JournalNote(removed) + "\n";
        }
        var body = new StackPanel { Margin = new Thickness(20, 8, 20, 16) };
        foreach (var block in Parse(shown)) body.Children.Add(Render(block));

        bool hasFile = file != null && File.Exists(file);
        var footer = new DockPanel { Margin = new Thickness(20, 8, 20, 16), LastChildFill = false };
        var close = new Button { Content = L.T("Zamknij"), MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center, IsDefault = true, IsCancel = true };
        close.Click += (_, _) => Close();
        DockPanel.SetDock(close, Dock.Right);
        footer.Children.Add(close);
        var open = new Button { Content = L.T("Otwórz w Markdown"), Margin = new Thickness(0, 0, 8, 0) };
        ToolTip.SetTip(open, L.T("Pełny raport z dziennikiem w domyślnym programie dla plików .md"));
        open.Click += (_, _) =>
        {
            try { _ = OpenWith.OpenAsync(hasFile ? file! : TempCopy(title, markdown)); }
            catch { }
        };
        footer.Children.Add(open);
        if (hasFile)
        {
            var show = new Button { Content = L.T("Pokaż plik raportu") };
            ToolTip.SetTip(show, file);
            show.Click += (_, _) => MainWindow.Reveal(file!);
            footer.Children.Add(show);
        }

        var dock = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        dock.Children.Add(footer);
        dock.Children.Add(new ScrollViewer { Content = body });
        Content = dock;
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
        };
    }

    /// <summary>Raport bez pliku (np. zapis się nie udał): kopia w folderze tymczasowym do otwarcia w innym programie.</summary>
    static string TempCopy(string title, string markdown)
    {
        // Nowy folder tylko dla właściciela: pod stałą nazwą w /tmp ktoś inny mógł podłożyć dowiązanie.
        var dir = Directory.CreateTempSubdirectory("explorer3000-raport-").FullName;
        var name = new string(title.Select(c => c == '/' || c == '\0' ? '_' : c).ToArray());
        var path = Path.Combine(dir, name + ".md");
        File.WriteAllText(path, markdown, new System.Text.UTF8Encoding(false));
        return path;
    }

    static Control Render(Block block)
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
                    BorderBrush = Look.Accent,
                    BorderThickness = new Thickness(0, 0, 0, 1),
                    Padding = new Thickness(0, 0, 0, 3),
                    Margin = new Thickness(0, 18, 0, 6),
                };
            case Paragraph p:
                var pt = Text(p.Text);
                pt.Margin = new Thickness(0, 0, 0, 8);
                return pt;
            case BulletList l:
                var list = new StackPanel { Margin = new Thickness(4, 0, 0, 8), Spacing = 2 };
                foreach (var item in l.Items)
                {
                    var row = new DockPanel();
                    var dot = new TextBlock { Text = "•", Width = 16, VerticalAlignment = VerticalAlignment.Top };
                    DockPanel.SetDock(dot, Dock.Left);
                    row.Children.Add(dot);
                    row.Children.Add(Text(item));
                    list.Children.Add(row);
                }
                return list;
            case Table t:
                return RenderTable(t);
            case CodeBlock c:
                return new Border
                {
                    Background = CodeBack,
                    Padding = new Thickness(8),
                    Margin = new Thickness(0, 0, 0, 8),
                    Child = new SelectableTextBlock { Text = c.Text, FontFamily = Mono, FontSize = 12, TextWrapping = TextWrapping.Wrap },
                };
            default:
                return new Control();
        }
    }

    static Control RenderTable(Table t)
    {
        int cols = t.Rows.Count == 0 ? 0 : t.Rows.Max(r => r.Count);
        // Wąskie tabele (podsumowanie uruchomienia) - stałe kolumny; szerokie (raport zadań) - dzielą szerokość okna.
        bool wide = cols > 4;
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 10), HorizontalAlignment = wide ? HorizontalAlignment.Stretch : HorizontalAlignment.Left };
        for (int c = 0; c < cols; c++)
            grid.ColumnDefinitions.Add(new ColumnDefinition(wide ? new GridLength(c == 0 ? 1.4 : 1, GridUnitType.Star) : new GridLength(c == 0 ? 220 : 160)));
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
            if (s.Code)
            {
                run.FontFamily = Mono;
                run.FontSize = 12.5;
                run.Background = CodeBack;
            }
            inlines.Add(run);
        }
        tb.Inlines = inlines;
        return tb;
    }
}
