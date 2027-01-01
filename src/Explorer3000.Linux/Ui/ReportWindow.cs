using Avalonia;
using Avalonia.Controls;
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
    /// <summary>Log ostatniego przebiegu zadania. Bez logu nie robi nic: pozycja menu i przycisk są wtedy szare.</summary>
    public static void ShowLog(Explorer3000.Models.SyncJob job)
    {
        if (Explorer3000.Services.Sync.SyncRunner.ReadLog(job) is { } text)
            new ReportWindow(L.T($"Log: {job.Name}"), text, Explorer3000.Services.Sync.SyncRunner.LogFile(job)).Show();
    }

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
        foreach (var block in Parse(shown)) body.Children.Add(MarkdownView.Render(block));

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
}
