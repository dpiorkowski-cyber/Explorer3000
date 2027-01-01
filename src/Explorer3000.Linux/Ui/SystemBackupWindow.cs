using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Explorer3000.Linux.Services;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Timer kopii ustawiony w systemie (kategoria „Z systemu”): najpierw, czy ostatnia się udała i kiedy będzie następna, pod
/// spodem dziennik usługi (journalctl, tylko odczyt), a nazwy z systemd pod kliknięciem. „Uruchom teraz” tylko dla timerów
/// użytkownika; dla systemowych - polecenie do terminala z sudo (program nie prosi o hasło administratora i niczego
/// w tych timerach nie zmienia). Jedno okno na timer.
/// </summary>
public sealed class SystemBackupWindow : Window
{
    static readonly Dictionary<string, SystemBackupWindow> Open = new();

    SystemTimer _timer;
    /// <summary>„udana · dziś 03:00”: jedno słowo z wynikiem i pora.</summary>
    readonly TextBlock _last = Pieces.Line("", 14), _next = Pieces.Line("", 14);
    readonly TextBlock _help = Pieces.Line("", 13, muted: true);
    readonly SelectableTextBlock _details = new() { FontSize = 13, LineHeight = 20, TextWrapping = TextWrapping.Wrap };
    readonly TextBox _journal = new()
    {
        IsReadOnly = true,
        AcceptsReturn = true,
        TextWrapping = TextWrapping.NoWrap,
        FontFamily = new FontFamily("monospace"),
        FontSize = 12,
    };
    readonly Button _run = new() { Content = L.T("Uruchom teraz"), HorizontalContentAlignment = HorizontalAlignment.Center };
    /// <summary>Skutek przycisków i błędy, nad nimi.</summary>
    readonly Notice _notice = new(2) { Margin = new Thickness(0, 8, 0, 0) };
    bool _starting;

    public static void ShowFor(SystemTimer t)
    {
        if (Open.TryGetValue(t.Key, out var w))
        {
            if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
            w.Activate();
            w.Reload();
            return;
        }
        w = new SystemBackupWindow(t);
        Open[t.Key] = w;
        w.Closed += (_, _) => Open.Remove(t.Key);
        w.Show();
    }

    /// <summary>Podpowiedź wiersza w panelu: wynik, następny termin i to, co z technicznych nazw widać też w oknie.</summary>
    public static string Describe(SystemTimer t) =>
        string.Join("\n", t.Title, L.T($"Ostatnia: {Last(t)}"), L.T($"Następna: {Next(t)}"), "", Details(t));

    static string Last(SystemTimer t) => t.LastAt is { } at ? $"{t.StatusText}, {SyncPlanRow.Relative(at)}" : t.StatusText;

    static string Next(SystemTimer t) => t.NextRun is { } n ? SyncPlanRow.Relative(n) : L.T("brak terminu, harmonogram jest wyłączony");

    static string Details(SystemTimer t) =>
        L.T($"Harmonogram (timer systemd): {t.Unit}") + "\n" + L.T($"Uruchamia usługę: {t.Service}") + "\n"
        + (t.User ? L.T("Działa na Twoim koncie, bez hasła administratora.") : L.T("Działa dla całego komputera, zarządza nią administrator."));

    SystemBackupWindow(SystemTimer t)
    {
        _timer = t;
        Title = L.T($"Kopia z systemu: {t.Title}");
        Width = 820;
        Height = 600;
        MinWidth = 720;
        MinHeight = 540; // niżej z dziennika zostawał jeden wiersz
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Topmost = App.Config?.AlwaysOnTop == true;

        // Najpierw wynik: po niego się tu przychodzi.
        var form = Pieces.Form(out var row, 110);
        _last.Height = 24;
        row(L.T("Ostatnia"), _last, null);
        row("", _help, null);
        row(L.T("Następna"), _next, null);
        if (!t.User)
        {
            // Usługa systemowa: polecenie do terminala (bez sudo / pkexec z programu).
            var cmd = SystemTimers.StartCommand(t);
            row(L.T("Polecenie"), new TextBox { Text = cmd, IsReadOnly = true, FontFamily = new FontFamily("monospace") }, Pieces.CopyButton(() => cmd));
        }
        var note = Look.Text(t.User ? L.T("Ustawiona w systemie. Explorer3000 tylko ją pokazuje i niczego w niej nie zmienia.")
            : L.T("Ustawiona w systemie dla całego komputera, więc uruchamia ją administrator: poleceniem wyżej, w terminalu. Explorer3000 tylko ją pokazuje."), 13, muted: true);
        note.TextWrapping = TextWrapping.Wrap;

        var refresh = Look.Button(L.T("Odśwież"), async () =>
        {
            _notice.Info(L.T("Odświeżam…"));
            SystemBackups.Refresh(TimeSpan.Zero);
            ShowInfo();
            await LoadJournal();
            _notice.Ok(L.T($"Dziennik odświeżony o {DateTime.Now:HH:mm:ss}."));
            ShowJournalAdvice();
        });
        var journalName = Look.Text(L.T("Dziennik"), 14, bold: true);
        journalName.VerticalAlignment = VerticalAlignment.Center;
        var about = Pieces.Line(L.T("co robiła kopia, najnowsze na dole (200 ostatnich wierszy)"), 13, muted: true);
        about.VerticalAlignment = VerticalAlignment.Center;
        about.Margin = new Thickness(12, 0);
        Grid.SetColumn(about, 1);
        Grid.SetColumn(refresh, 2);
        var journalHead = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Margin = new Thickness(0, 6, 0, 0), Children = { journalName, about, refresh } };
        var top = new StackPanel { Spacing = 8, Margin = new Thickness(20, 14, 20, 8), Children = { form, note, journalHead } };

        // Nazwy z systemd przydają się w terminalu, a nie do oceny, czy kopia jest.
        _details.Text = Details(t);
        _details.Margin = new Thickness(26, 0, 0, 0);
        _details.IsVisible = false;
        var arrow = new TextBlock { Text = "▸", Width = 18, Foreground = Look.AccentText };
        var fold = new Button
        {
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { arrow, Look.Text(L.T("Szczegóły techniczne: nazwa harmonogramu i usługi"), 13) } },
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(4, 6), Margin = new Thickness(0, 8, 0, 0),
        };
        fold.Click += (_, _) =>
        {
            _details.IsVisible = !_details.IsVisible; // układ: sekcję rozwija użytkownik, miejsce oddaje jej dziennik, okno zostaje
            arrow.Text = _details.IsVisible ? "▾" : "▸"; // układ: znaczek ma stałą szerokość 18
        };

        _run.Classes.Add("accent");
        ToolTip.SetTip(_run, L.T("Kopia rusza od razu, a harmonogram zostaje bez zmian."));
        _run.Click += (_, _) => Start();
        var close = new Button { Content = L.T("Zamknij"), MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center, IsCancel = true };
        close.Click += (_, _) => Close();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Right, Children = { _run, close } };
        var bottom = new StackPanel { Margin = new Thickness(20, 0, 20, 16), Children = { fold, _details, _notice, buttons } };

        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(top);
        root.Children.Add(bottom);
        _journal.Margin = new Thickness(20, 0, 20, 0);
        root.Children.Add(_journal);
        Content = root;

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
        };
        Action changed = () =>
        {
            if (SystemBackups.Current.FirstOrDefault(x => x.Key == _timer.Key) is { } fresh)
            {
                _timer = fresh;
                ShowInfo();
            }
        };
        SystemBackups.Changed += changed;
        Closed += (_, _) => SystemBackups.Changed -= changed;
        ShowInfo();
        _ = FirstLoad();
    }

    async Task FirstLoad()
    {
        await LoadJournal();
        ShowJournalAdvice();
    }

    async void Start()
    {
        _starting = true;
        ShowInfo();
        _notice.Info(L.T("Uruchamiam kopię…"));
        var error = await SystemBackups.StartUser(_timer);
        if (error == null)
        {
            _notice.Ok(L.T("Kopia ruszyła. Wynik pojawi się u góry."));
            await Task.Delay(1500);
            SystemBackups.Refresh(TimeSpan.Zero);
            await LoadJournal();
        }
        else
            _notice.Error(L.T($"Nie udało się uruchomić. Sprawdź dziennik wyżej i spróbuj ponownie. Szczegóły: {SystemMessages.Explain(error)}"), (L.T("Spróbuj ponownie"), Start),
                (L.T("Kopiuj polecenie"), () => _ = Pieces.CopyAsync(this, SystemTimers.StartCommand(_timer))));
        _starting = false;
        ShowInfo();
    }

    /// <summary>Bez uprawnień dziennik systemowy jest pusty: polecenie, które go pokazuje, od razu do skopiowania.</summary>
    void ShowJournalAdvice()
    {
        var command = "sudo journalctl " + string.Join(" ", SystemTimers.JournalArgs(_timer));
        if (_journal.Text?.Contains(command) == true)
            _notice.Warn(L.T("Cały dziennik zobaczysz w terminalu."), (L.T("Kopiuj polecenie"), () => _ = Pieces.CopyAsync(this, command)));
    }

    void ShowInfo()
    {
        _last.Inlines =
        [
            new Run(_timer.StatusText) { FontSize = 16, FontWeight = FontWeight.SemiBold, Foreground = _timer.StatusKey switch { "OK" => Look.Ok, "ERR" => Look.Error, "RUN" => Look.AccentText, _ => Look.TextColor } },
            new Run(_timer.LastAt is { } at ? " · " + SyncPlanRow.Relative(at) : ""),
        ];
        _help.Text = _timer.StatusHelp; // układ: jeden wiersz, dłuższy tekst się skraca
        _next.Text = Next(_timer); // układ: jeden wiersz, dłuższy tekst się skraca
        var why = !_timer.User ? L.T("Ta kopia jest dla całego komputera: uruchomisz ją poleceniem w terminalu, które widać wyżej.")
            : _starting || _timer.StatusKey == "RUN" ? L.T("Ta kopia właśnie trwa.") : null;
        Pieces.Enable(_run, why == null, why ?? "");
    }

    void Reload()
    {
        ShowInfo();
        _ = FirstLoad();
    }

    async Task LoadJournal()
    {
        if (_journal.Text is not { Length: > 0 }) _journal.Text = L.T("Wczytywanie dziennika…");
        var text = await SystemBackups.Journal(_timer);
        _journal.Text = text;
        _journal.CaretIndex = text.LastIndexOf('\n') + 1; // najnowsze wpisy na dole, a widok od początku wiersza
    }
}
