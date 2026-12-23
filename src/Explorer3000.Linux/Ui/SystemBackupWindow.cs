using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Explorer3000.Linux.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Timer kopii ustawiony w systemie (kategoria „Z systemu”): stan, ostatni przebieg i dziennik usługi (journalctl,
/// tylko odczyt). „Uruchom teraz” tylko dla timerów użytkownika; dla systemowych - polecenie do terminala z sudo
/// (program nie prosi o hasło administratora i niczego w tych timerach nie zmienia). Jedno okno na timer.
/// </summary>
public sealed class SystemBackupWindow : Window
{
    static readonly Dictionary<string, SystemBackupWindow> Open = new();
    static readonly IBrush OkBrush = Look.Ok;

    SystemTimer _timer;
    readonly TextBlock _info = new() { TextWrapping = TextWrapping.Wrap, FontSize = 13 };
    readonly TextBlock _status = new() { FontWeight = FontWeight.SemiBold, FontSize = 13 };
    readonly TextBox _journal = new()
    {
        IsReadOnly = true,
        AcceptsReturn = true,
        TextWrapping = TextWrapping.NoWrap,
        FontFamily = new FontFamily("monospace"),
        FontSize = 12,
    };
    readonly Button _run = new() { Content = L.T("Uruchom teraz") };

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

    /// <summary>Opis timera w kilku wierszach (podpowiedź w panelu i nagłówek okna).</summary>
    public static string Describe(SystemTimer t)
    {
        var lines = new List<string>
        {
            t.User ? L.T($"{t.Unit} - timer użytkownika") : L.T($"{t.Unit} - timer systemowy"),
        };
        if (t.Description.Length > 0) lines.Add(t.Description);
        lines.Add(L.T($"Usługa: {t.Service}"));
        lines.Add(L.T($"Następnie: {(t.NextRun is { } n ? SyncPlanRow.Relative(n) : L.T("brak terminu"))}"));
        // Usługa uruchomiona ręcznie (bez timera) też jest „ostatnim przebiegiem”.
        var last = t.LastRun is { } l && t.ExitTime is { } x ? (l > x ? l : x) : t.LastRun ?? t.ExitTime;
        lines.Add(L.T($"Ostatnio: {(last is { } d ? d.ToString("g") : L.T("nigdy"))}"));
        lines.Add(L.T($"Wynik: {t.StatusText}") + (t.ExitTime is { } e ? L.T($" (koniec {e:g})") : ""));
        return string.Join("\n", lines);
    }

    SystemBackupWindow(SystemTimer t)
    {
        _timer = t;
        Title = L.T($"Kopia z systemu: {t.Name}");
        Width = 980;
        Height = 640;
        MinWidth = 560;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Topmost = App.Config?.AlwaysOnTop == true;

        var top = new StackPanel { Spacing = 6, Margin = new Thickness(20, 16, 20, 8) };
        top.Children.Add(_status);
        top.Children.Add(_info);
        var note = Look.Text(L.T("Tylko podgląd: Explorer3000 nie zmienia, nie wyłącza i nie przejmuje timerów ustawionych w systemie."), 12, muted: true);
        note.TextWrapping = TextWrapping.Wrap;
        top.Children.Add(note);

        if (!t.User)
        {
            // Usługa systemowa: polecenie do terminala (bez sudo / pkexec z programu).
            var cmd = SystemTimers.StartCommand(t);
            var label = Look.Text(L.T("Uruchomienie teraz wymaga uprawnień administratora - wpisz w terminalu:"), 13);
            label.TextWrapping = TextWrapping.Wrap;
            label.Margin = new Thickness(0, 6, 0, 0);
            top.Children.Add(label);
            var box = new TextBox { Text = cmd, IsReadOnly = true, FontFamily = new FontFamily("monospace") };
            var copy = new Button { Content = L.T("Kopiuj"), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            copy.Click += async (_, _) =>
            {
                if (Clipboard is { } clip) await clip.SetTextAsync(cmd);
                copy.Content = L.T("Skopiowano");
            };
            var row = new DockPanel();
            DockPanel.SetDock(copy, Dock.Right);
            row.Children.Add(copy);
            row.Children.Add(box);
            top.Children.Add(row);
        }

        var journalHead = Look.Text(L.T("Dziennik usługi (ostatnie 200 wierszy)"), 14, bold: true);
        journalHead.Margin = new Thickness(0, 8, 0, 0);
        top.Children.Add(journalHead);

        var refresh = new Button { Content = L.T("Odśwież"), Margin = new Thickness(0, 0, 8, 0) };
        refresh.Click += (_, _) => Reload(force: true);
        _run.Margin = new Thickness(0, 0, 8, 0);
        _run.IsVisible = t.User;
        ToolTip.SetTip(_run, L.T("systemctl --user start - usługa rusza od razu, timer zostaje bez zmian"));
        _run.Click += async (_, _) =>
        {
            _run.IsEnabled = false;
            var err = await SystemBackups.StartUser(_timer);
            if (err != null) _journal.Text = L.T($"Nie udało się uruchomić {_timer.Service}:\n{err}");
            await Task.Delay(1500);
            Reload(force: true);
            _run.IsEnabled = true;
        };
        var close = new Button { Content = L.T("Zamknij"), MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center, IsCancel = true };
        close.Click += (_, _) => Close();
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(20, 10, 20, 16) };
        footer.Children.Add(refresh);
        footer.Children.Add(_run);
        footer.Children.Add(close);

        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(top);
        root.Children.Add(footer);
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
        _ = LoadJournal();
    }

    void ShowInfo()
    {
        _status.Text = L.T($"Wynik ostatniego przebiegu: {_timer.StatusText}");
        _status.Foreground = _timer.StatusKey switch { "OK" => OkBrush, "ERR" => Look.Alert, "RUN" => Look.Accent, _ => Look.TextColor };
        _info.Text = Describe(_timer);
        _run.IsEnabled = _timer.StatusKey != "RUN";
    }

    void Reload(bool force = false)
    {
        if (force) SystemBackups.Refresh(TimeSpan.Zero);
        ShowInfo();
        _ = LoadJournal();
    }

    async Task LoadJournal()
    {
        if (_journal.Text is not { Length: > 0 }) _journal.Text = L.T("Wczytywanie dziennika…");
        var text = await SystemBackups.Journal(_timer);
        _journal.Text = text;
        _journal.CaretIndex = text.Length; // najnowsze wpisy na dole - przewiń do końca
    }
}
