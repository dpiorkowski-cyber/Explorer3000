using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Explorer3000.Services;
using Microsoft.Win32;
using Button = System.Windows.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;

namespace Explorer3000.Dialogs;

/// <summary>
/// ⚙ → „Zgłoś błąd…” i okno nieoczekiwanego błędu: opis od użytkownika, błędy z dziennika i podgląd dokładnie tego tekstu,
/// który trafi do zgłoszenia. Wysyła je użytkownik w przeglądarce (<see cref="BugReportSession"/>).
/// </summary>
public sealed class BugReportDialog : DialogBase
{
    readonly TextBox _description, _preview;
    readonly ComboBox _count = new() { MinWidth = 160 };
    readonly TextBlock _status;
    readonly Button _open, _copy, _save;
    readonly DispatcherTimer _typing = new() { Interval = TimeSpan.FromMilliseconds(300) };
    BugReportSession? _session;
    BugReport? _report;

    public BugReportDialog() : base(L.T("Zgłoś błąd"), 860)
    {
        Height = 760;
        MinWidth = 620;
        MinHeight = 480;
        ResizeMode = ResizeMode.CanResize;

        // ---------------- góra: co się stanie, opis i dziennik
        _description = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Left, // styl WPF-UI justuje
            Height = 110,
            VerticalContentAlignment = VerticalAlignment.Top,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(0, 0, 0, 8),
        };
        foreach (var n in BugReportSession.Counts) _count.Items.Add(BugReportSession.CountText(n));
        _count.SelectedIndex = 0;
        var log = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        var logLabel = Label(L.T("Błędy z dziennika"), size: 13);
        logLabel.VerticalAlignment = VerticalAlignment.Center;
        logLabel.Margin = new Thickness(0, 0, 8, 0);
        log.Children.Add(logLabel);
        log.Children.Add(_count);
        var top = new StackPanel { Margin = new Thickness(20, 4, 20, 8) };
        top.Children.Add(Label(BugReportSession.Intro, size: 13));
        var ask = Label(L.T("Co było robione, co miało się stać, a co się stało?"), size: 13);
        ask.FontWeight = FontWeights.SemiBold;
        ask.Margin = new Thickness(0, 10, 0, 4);
        top.Children.Add(ask);
        top.Children.Add(_description);
        top.Children.Add(log);
        top.Children.Add(Label(BugReportSession.PreviewLabel, secondary: true, size: 12));

        // ---------------- podgląd: surowy tekst, bo taki trafia do zgłoszenia
        _preview = new TextBox
        {
            IsReadOnly = true,
            IsReadOnlyCaretVisible = true,
            IsUndoEnabled = false,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Left, // styl WPF-UI justuje
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 12,
            VerticalContentAlignment = VerticalAlignment.Top,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        var card = Card(_preview);
        card.Margin = new Thickness(20, 0, 20, 0);

        // ---------------- stopka
        _status = Label("", secondary: true, size: 12);
        _status.VerticalAlignment = VerticalAlignment.Center;
        var close = new Button { Content = L.T("Zamknij"), MinWidth = 100, IsCancel = true };
        close.Click += (_, _) => Close();
        _open = new Wpf.Ui.Controls.Button { Content = L.T("Otwórz zgłoszenie"), Appearance = Wpf.Ui.Controls.ControlAppearance.Primary, IsEnabled = false, Margin = new Thickness(0, 0, 8, 0) };
        _open.Click += (_, _) => OpenReport();
        _copy = new Button { Content = L.T("Kopiuj"), IsEnabled = false, Margin = new Thickness(0, 0, 8, 0) };
        _copy.Click += (_, _) =>
        {
            if (_report is { } r && CopyText(r.Text)) _status.Text = L.T("Skopiowano zgłoszenie do schowka");
        };
        _save = new Button { Content = L.T("Zapisz .md…"), IsEnabled = false, Margin = new Thickness(12, 0, 8, 0) };
        _save.Click += (_, _) => SaveReport();
        var footer = new DockPanel { Margin = new Thickness(20, 10, 20, 14) };
        foreach (var b in new[] { close, _open, _copy, _save })
        {
            DockPanel.SetDock(b, Dock.Right);
            footer.Children.Add(b);
        }
        footer.Children.Add(_status);

        var body = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        body.Children.Add(top);
        body.Children.Add(footer);
        body.Children.Add(card);
        SetBody(body);

        _count.SelectionChanged += (_, _) => RenderReport();
        _description.TextChanged += (_, _) =>
        {
            _typing.Stop();
            _typing.Start();
        };
        _typing.Tick += (_, _) => RenderReport();
        Loaded += async (_, _) =>
        {
            _description.Focus();
            _session = await Task.Run(() => new BugReportSession(App.Config, App.Hosts,
                UpdateService.IsInstalled ? L.T("instalator") : L.T("wersja przenośna"))); // w tle: dziennik ma do 2 MB
            RenderReport();
        };
        Closed += (_, _) => _typing.Stop();
    }

    void RenderReport()
    {
        _typing.Stop();
        if (_session is not { } session) return;
        _report = session.Render(_description.Text, BugReportSession.Counts[Math.Max(0, _count.SelectedIndex)]);
        _preview.Text = _report.Text;
        _status.Text = session.ErrorCount == 0 ? L.T("Dziennik błędów jest pusty") : "";
        _open.IsEnabled = _copy.IsEnabled = _save.IsEnabled = true;
    }

    void OpenReport()
    {
        if (_typing.IsEnabled) RenderReport(); // ostatnie słowa opisu, jeszcze nie w podglądzie
        if (_report is not { } r || r.Paste != null && !CopyText(r.Paste)) return;
        MenuActions.OpenUrl(r.Url);
        _status.Text = BugReportSession.OpenedText(r);
    }

    static bool CopyText(string text)
    {
        if (App.Ops.SetClipboardText(text)) return true;
        App.Ops.Warn(L.T("Schowek jest zajęty przez inny program - spróbuj jeszcze raz"));
        return false;
    }

    void SaveReport()
    {
        if (_typing.IsEnabled) RenderReport();
        if (_report is not { } r) return;
        var dlg = new SaveFileDialog
        {
            Title = L.T("Zapisz zgłoszenie"),
            FileName = BugReportSession.FileName(DateTime.Now),
            Filter = L.T("Pliki Markdown (*.md)|*.md|Wszystkie pliki|*.*"),
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            File.WriteAllText(dlg.FileName, r.Text, new System.Text.UTF8Encoding(false));
            _status.Text = L.T($"Zapisano {dlg.FileName}");
        }
        catch (Exception ex)
        {
            App.Ops.Warn(L.T($"Nie udało się zapisać pliku:\n{ex.Message}"));
        }
    }
}
