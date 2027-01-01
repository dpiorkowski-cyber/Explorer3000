using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Explorer3000.Linux.Services;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// ⚙ → „Zgłoś błąd…” i przycisk w oknie nieoczekiwanego błędu: opis od użytkownika, błędy z dziennika i podgląd dokładnie
/// tego tekstu, który trafi do zgłoszenia. Wysyła je użytkownik w przeglądarce (<see cref="BugReportSession"/>).
/// </summary>
public sealed class BugReportWindow : Window
{
    readonly TextBox _description, _preview;
    readonly ComboBox _count = Steady.Choice(new() { MinWidth = 160 });
    readonly Notice _status = new(2) { Margin = new Thickness(20, 8, 20, 0) };
    readonly Button _open, _copy, _save;
    readonly DispatcherTimer _typing = new() { Interval = TimeSpan.FromMilliseconds(300) };
    BugReportSession? _session;
    BugReport? _report;

    public BugReportWindow()
    {
        Title = L.T("Zgłoś błąd");
        Width = 860;
        Height = 760;
        MinWidth = 620;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Topmost = App.Config?.AlwaysOnTop == true;

        // ---------------- góra: co się stanie, opis i dziennik
        _description = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 110,
            VerticalContentAlignment = VerticalAlignment.Top,
        };
        ScrollViewer.SetVerticalScrollBarVisibility(_description, ScrollBarVisibility.Auto);
        foreach (var n in BugReportSession.Counts) _count.Items.Add(BugReportSession.CountText(n));
        _count.SelectedIndex = 0;
        var log = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var logLabel = Look.Text(L.T("Błędy z dziennika"), 13);
        logLabel.VerticalAlignment = VerticalAlignment.Center;
        log.Children.Add(logLabel);
        log.Children.Add(_count);
        var top = new StackPanel { Margin = new Thickness(20, 14, 20, 8), Spacing = 8 };
        top.Children.Add(Wrapped(BugReportSession.Intro, 13));
        top.Children.Add(Look.Text(L.T("Co było robione, co miało się stać, a co się stało?"), 13, bold: true));
        top.Children.Add(_description);
        top.Children.Add(log);
        top.Children.Add(Wrapped(BugReportSession.PreviewLabel, 12, muted: true));

        // ---------------- podgląd: surowy tekst, bo taki trafia do zgłoszenia
        _preview = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("monospace"),
            FontSize = 12,
            VerticalContentAlignment = VerticalAlignment.Top,
        };
        ScrollViewer.SetVerticalScrollBarVisibility(_preview, ScrollBarVisibility.Auto);
        var card = Look.Framed(_preview);
        card.Margin = new Thickness(20, 0, 20, 0);

        // ---------------- stopka
        var close = new Button { Content = L.T("Zamknij"), MinWidth = 90, IsCancel = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        close.Click += (_, _) => Close();
        _open = new Button { Content = L.T("Otwórz zgłoszenie"), Margin = new Thickness(0, 0, 8, 0), HorizontalContentAlignment = HorizontalAlignment.Center };
        _open.Classes.Add("accent");
        _open.Click += async (_, _) => await OpenAsync();
        _copy = new Button { Content = L.T("Kopiuj"), Margin = new Thickness(0, 0, 8, 0) };
        _copy.Click += async (_, _) =>
        {
            if (_report is { } r && await CopyAsync(r.Text)) _status.Ok(L.T("Skopiowano zgłoszenie do schowka"));
        };
        _save = new Button { Content = L.T("Zapisz .md…"), Margin = new Thickness(12, 0, 8, 0) };
        Ready(false);
        _save.Click += async (_, _) => await SaveAsync();
        var footer = new DockPanel { Margin = new Thickness(20, 10, 20, 14) };
        foreach (var b in new[] { close, _open, _copy, _save })
        {
            DockPanel.SetDock(b, Dock.Right);
            footer.Children.Add(b);
        }
        footer.LastChildFill = false;

        var body = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        DockPanel.SetDock(_status, Dock.Bottom);
        body.Children.Add(top);
        body.Children.Add(footer);
        body.Children.Add(_status);
        body.Children.Add(card);
        Content = body;

        _count.SelectionChanged += (_, _) => Render();
        _description.TextChanged += (_, _) =>
        {
            _typing.Stop();
            _typing.Start();
        };
        _typing.Tick += (_, _) => Render();
        Opened += async (_, _) =>
        {
            _description.Focus();
            // W tle: rodzaj instalacji pyta menedżera pakietów, a dziennik ma do 2 MB.
            _session = await Task.Run(() => new BugReportSession(App.Config, App.Hosts, LinuxUpdates.InstallKind));
            Render();
        };
        Closed += (_, _) => _typing.Stop();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
        };
    }

    static TextBlock Wrapped(string text, double size, bool muted = false)
    {
        var t = Look.Text(text, size, muted: muted);
        t.TextWrapping = TextWrapping.Wrap;
        return t;
    }

    void Render()
    {
        _typing.Stop();
        if (_session is not { } session) return;
        _report = session.Render(_description.Text ?? "", BugReportSession.Counts[Math.Max(0, _count.SelectedIndex)]);
        _preview.Text = _report.Text;
        if (session.ErrorCount == 0) _status.Info(L.T("Dziennik błędów jest pusty"));
        else _status.Clear();
        Ready(true);
    }

    void Ready(bool ready)
    {
        foreach (var b in new[] { _open, _copy, _save }) Pieces.Enable(b, ready, L.T("Zgłoszenie się jeszcze przygotowuje."));
    }

    async Task OpenAsync()
    {
        if (_typing.IsEnabled) Render(); // ostatnie słowa opisu, jeszcze nie w podglądzie
        if (_report is not { } r || r.Paste != null && !await CopyAsync(r.Paste)) return;
        Desktop.OpenUrl(r.Url);
        _status.Ok(BugReportSession.OpenedText(r));
    }

    async Task<bool> CopyAsync(string text)
    {
        try
        {
            if (Clipboard is not { } clip) return false;
            await clip.SetTextAsync(text);
            return true;
        }
        catch (Exception ex)
        {
            _status.Error(L.T($"Nie udało się skopiować zgłoszenia. Zapisz je do pliku. {SystemMessages.Explain(ex.Message)}"), (L.T("Zapisz .md…"), () => _ = SaveAsync()));
            return false;
        }
    }

    async Task SaveAsync()
    {
        if (_typing.IsEnabled) Render();
        if (_report is not { } r) return;
        var file = await StorageProvider.SaveAsync(new FilePickerSaveOptions
        {
            Title = L.T("Zapisz zgłoszenie"),
            SuggestedFileName = BugReportSession.FileName(DateTime.Now),
            DefaultExtension = "md",
            FileTypeChoices = [new FilePickerFileType(L.T("Pliki Markdown")) { Patterns = ["*.md"] }],
        });
        if (file?.TryGetLocalPath() is not { } path) return;
        try
        {
            await File.WriteAllTextAsync(path, r.Text, new System.Text.UTF8Encoding(false));
            _status.Ok(L.T($"Zapisano {path}"));
        }
        catch (Exception ex)
        {
            _status.Error(L.T($"Nie udało się zapisać pliku. Wybierz inny folder. {SystemMessages.Explain(ex.Message)}"), (L.T("Spróbuj ponownie"), () => _ = SaveAsync()));
        }
    }
}
