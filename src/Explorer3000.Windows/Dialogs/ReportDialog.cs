using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Explorer3000.Services;
using static Explorer3000.Services.MarkdownLite;
using Button = System.Windows.Controls.Button;
using List = System.Windows.Documents.List;
using Paragraph = System.Windows.Documents.Paragraph;
using Table = System.Windows.Documents.Table;
using Span = Explorer3000.Services.MarkdownLite.Span;

namespace Explorer3000.Dialogs;

/// <summary>
/// Raport albo log synchronizacji w programie: same podsumowania (bez dziennika zdarzeń, który bywa długi
/// na dziesiątki tysięcy wierszy). Pełny raport otwiera „Otwórz w Markdown” (domyślny program dla .md),
/// a „Pokaż plik raportu” wskazuje plik w Explorer3000. Okno nie blokuje programu.
/// </summary>
public sealed class ReportDialog : DialogBase
{
    static readonly Brush CodeBack = new SolidColorBrush(Color.FromArgb(0x22, 0x80, 0x80, 0x80));
    static readonly FontFamily Mono = new("Cascadia Mono, Consolas");

    /// <param name="markdown">Pełny raport; w oknie widać go bez dziennika.</param>
    /// <param name="file">Plik z pełnym raportem. Gdy go nie ma, „Otwórz w Markdown” zapisuje raport do pliku tymczasowego.</param>
    /// <param name="guide">Tekst w całości, bez uwagi o dzienniku zdarzeń (np. raport zadań).</param>
    public ReportDialog(string title, string markdown, string? file = null, bool guide = false) : base(title, 900)
    {
        Height = 640;
        MinHeight = 320;
        ResizeMode = ResizeMode.CanResize;
        ShowInTaskbar = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var shown = markdown;
        if (!guide)
        {
            shown = Services.Sync.SyncReport.WithoutJournal(markdown, out int removed);
            shown += "\n" + Services.Sync.SyncReport.JournalNote(removed) + "\n";
        }
        var doc = Render(shown);
        var viewer = new FlowDocumentScrollViewer
        {
            Document = doc,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            IsToolBarVisible = false,
            Margin = new Thickness(12, 0, 12, 0),
        };

        bool hasFile = file != null && File.Exists(file);
        var open = new Button { Content = L.T("Otwórz w Markdown"), MinWidth = 140, Margin = new Thickness(0, 0, 8, 0), ToolTip = L.T("Pełny raport z dziennikiem w domyślnym programie dla plików .md") };
        open.Click += (_, _) =>
        {
            try
            {
                var path = hasFile ? file! : TempCopy(title, markdown);
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, L.T("Nie udało się otworzyć raportu:\n") + ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        };
        var buttons = new DockPanel { Margin = new Thickness(20, 10, 20, 16), LastChildFill = false };
        var close = new Button { Content = L.T("Zamknij"), MinWidth = 100, IsCancel = true, IsDefault = true };
        close.Click += (_, _) => Close();
        DockPanel.SetDock(close, Dock.Right);
        buttons.Children.Add(close);
        buttons.Children.Add(open);
        if (hasFile)
        {
            var show = new Button { Content = L.T("Pokaż plik raportu"), MinWidth = 130, ToolTip = file };
            show.Click += (_, _) => MainWindow.Reveal(file!);
            buttons.Children.Add(show);
        }

        var root = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);
        root.Children.Add(viewer);
        SetBody(root);
    }

    /// <summary>Raport bez pliku (np. zapis się nie udał): kopia w folderze tymczasowym do otwarcia w innym programie.</summary>
    static string TempCopy(string title, string markdown)
    {
        var dir = Path.Combine(Path.GetTempPath(), "Explorer3000");
        Directory.CreateDirectory(dir);
        var name = new string(title.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray());
        var path = Path.Combine(dir, name + ".md");
        File.WriteAllText(path, markdown, new System.Text.UTF8Encoding(false));
        return path;
    }

    static FlowDocument Render(string markdown)
    {
        var doc = new FlowDocument
        {
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 13.5,
            PagePadding = new Thickness(8, 4, 8, 16),
            TextAlignment = TextAlignment.Left,
        };
        doc.SetResourceReference(FlowDocument.ForegroundProperty, "TextFillColorPrimaryBrush");

        foreach (var block in Parse(markdown))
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
                        hp.SetResourceReference(System.Windows.Documents.Block.BorderBrushProperty, "E3AccentBrush");
                        hp.Padding = new Thickness(0, 0, 0, 3);
                    }
                    doc.Blocks.Add(hp);
                    break;
                case MarkdownLite.Paragraph p:
                    var pp = Para(p.Text);
                    pp.Margin = new Thickness(0, 0, 0, 8);
                    doc.Blocks.Add(pp);
                    break;
                case BulletList l:
                    var list = new List { MarkerStyle = TextMarkerStyle.Disc, Margin = new Thickness(0, 0, 0, 8), Padding = new Thickness(18, 0, 0, 0) };
                    foreach (var item in l.Items)
                    {
                        var ip = Para(item);
                        ip.Margin = new Thickness(0, 1, 0, 1);
                        list.ListItems.Add(new ListItem(ip));
                    }
                    doc.Blocks.Add(list);
                    break;
                case MarkdownLite.Table t:
                    doc.Blocks.Add(RenderTable(t));
                    break;
                case CodeBlock c:
                    doc.Blocks.Add(new Paragraph(new Run(c.Text))
                    {
                        FontFamily = Mono,
                        FontSize = 12,
                        Background = CodeBack,
                        Padding = new Thickness(8),
                        Margin = new Thickness(0, 0, 0, 8),
                    });
                    break;
            }
        }
        return doc;
    }

    static Table RenderTable(MarkdownLite.Table t)
    {
        int cols = t.Rows.Count == 0 ? 0 : t.Rows.Max(r => r.Count);
        var table = new Table { CellSpacing = 0, Margin = new Thickness(0, 0, 0, 10) };
        for (int c = 0; c < cols; c++) table.Columns.Add(new TableColumn { Width = new GridLength(c == 0 ? 220 : 160) });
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
            if (s.Code)
            {
                run.FontFamily = Mono;
                run.FontSize = 12.5;
                run.Background = CodeBack;
            }
            p.Inlines.Add(run);
        }
        return p;
    }
}
