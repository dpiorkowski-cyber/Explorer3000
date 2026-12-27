using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Explorer3000.Controls;
using Explorer3000.Services;
using Button = System.Windows.Controls.Button;

namespace Explorer3000.Dialogs;

/// <summary>
/// Raport albo log synchronizacji w programie: same podsumowania (bez dziennika zdarzeń, który bywa długi
/// na dziesiątki tysięcy wierszy). Pełny raport otwiera „Otwórz w Markdown” (domyślny program dla .md),
/// a „Pokaż plik raportu” wskazuje plik w Explorer3000. Okno nie blokuje programu.
/// </summary>
public sealed class ReportDialog : DialogBase
{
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
        var doc = MarkdownDocument.Render(shown);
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
}
