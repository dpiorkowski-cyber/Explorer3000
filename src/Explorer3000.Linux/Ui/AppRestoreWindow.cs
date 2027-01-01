using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Explorer3000.Linux.Services;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// „Przywróć aplikację”: migawka kopii aplikacji jako nowa aplikacja (nowe wolumeny, nic istniejącego nie jest
/// nadpisywane) albo same pliki i zrzuty do folderu. Także klucz odzyskiwania repozytorium.
/// </summary>
public sealed class AppRestoreWindow : DialogWindow
{
    readonly SyncJob _job;
    readonly SnapshotTable _list = new(140);
    readonly TextBlock _about = Pieces.Line("", 13, muted: true);
    readonly RadioButton _asApp = new() { GroupName = "jak", IsChecked = true };
    readonly RadioButton _asFiles = new() { GroupName = "jak" };
    readonly TextBox _name = new();
    readonly TextBox _target = new();
    /// <summary>Postęp, błąd i wynik z tym, co trzeba poprawić; dłuższa lista przewija się w środku.</summary>
    readonly Notice _status = new(5);
    readonly Slot _folder;
    readonly Button _restore, _close, _browse;
    CancellationTokenSource _cts = new();
    bool _running, _loading;
    /// <summary>Gotowe: folder z wynikiem i czy jest w nim aplikacja z instrukcją. Główny przycisk prowadzi wtedy dalej.</summary>
    (string Folder, bool App)? _restored;

    public AppRestoreWindow(SyncJob job) : base(L.F("Przywróć aplikację: {0}", job.Name), 760)
    {
        _job = job;
        ShowInTaskbar = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var project = job.Backup?.App?.Project ?? "";
        Body.Children.Add(ResticRestoreWindow.Question(L.T("Z którego dnia?"), _about));
        Body.Children.Add(_list);

        Body.Children.Add(Look.Text(L.T("Jak?"), 14, bold: true));
        var app = Pieces.ChoiceCard(_asApp, L.T("Jako nową aplikację obok"), L.T("Ta, która działa, zostaje bez zmian."));
        var files = Pieces.ChoiceCard(_asFiles, L.T("Tylko pliki do folderu"), L.T("Bazy danych też jako pliki, do ręcznego wczytania."));
        Grid.SetColumn(files, 2);
        Body.Children.Add(new Grid { ColumnDefinitions = new ColumnDefinitions("*,10,*"), Children = { app, files } });
        _asApp.IsCheckedChanged += (_, _) => Changed();

        _name.Text = AppRestore.SuggestName(project);
        _target.Text = Path.Combine(KnownPaths.Profile, L.F("{0}-przywrocone", project));
        _browse = Look.Button(L.T("Wybierz…"), async () =>
        {
            if (await FolderPickerWindow.PickAsync(this, L.T("Folder przywracania"), _target.Text) is { } p) _target.Text = p;
        });
        var form = Pieces.Form(out var row, 180);
        row(L.T("Nazwa nowej aplikacji"), _name, null);
        row(L.T("Folder, pusty albo nowy"), _target, _browse);
        Body.Children.Add(form);
        Body.Children.Add(_status);

        _folder = new Slot(Look.Button(L.T("Pokaż folder"), () =>
        {
            if (_restored is { } r) Desktop.Open(r.Folder);
        }));
        Footer.Children.Add(_folder);
        // Po zakończeniu ten sam przycisk staje się następnym krokiem.
        _restore = AddButton(L.T("Przywróć"), () =>
        {
            if (_restored is not { } done) _ = RestoreAsync();
            else if (done.App) _ = OpenWith.OpenAsync(AppRestore.InstructionsFile(done.Folder));
            else Desktop.Open(done.Folder);
        }, primary: true);
        Steady.Captions(_restore, ResticRestoreWindow.RestoreCaption(new DateTime(2000, 12, 30, 20, 0, 0)), L.T("Otwórz instrukcję"), L.T("Pokaż przywrócone pliki"));
        _close = AddButton(L.T("Zamknij"), () =>
        {
            if (_running) _cts.Cancel();
            else Close();
        });
        Steady.Captions(_close, L.T("Zamknij"), L.T("Przerwij"));
        _list.Picked += Changed;
        _name.TextChanged += (_, _) => Changed();
        _target.TextChanged += (_, _) => Changed();
        Opened += async (_, _) => await LoadAsync();
        Closing += (_, _) => _cts.Cancel();
        UpdateButtons();
    }

    /// <summary>Inny dzień, sposób albo folder: poprzedni wynik już go nie dotyczy, więc przycisk znowu przywraca.</summary>
    void Changed()
    {
        if (_restored != null) _status.Clear();
        _restored = null;
        UpdateButtons();
    }

    void UpdateButtons()
    {
        var why = _running ? L.T("Przywracanie już trwa.")
            : _loading ? L.T("Poczekaj, aż wczyta się lista kopii.")
            : _list.Selected == null ? L.T("Najpierw wybierz dzień na liście.") : null;
        _restore.Content = _restored is { } done ? done.App ? L.T("Otwórz instrukcję") : L.T("Pokaż przywrócone pliki")
            : _list.Selected is { } s ? ResticRestoreWindow.RestoreCaption(s.Time) : L.T("Przywróć");
        Pieces.Enable(_restore, why == null, why ?? "");
        _folder.Shown = _restored is { App: true };
        var busy = L.T("Trwa przywracanie. Żeby coś zmienić, najpierw je przerwij.");
        foreach (var c in new Control[] { _list, _asApp, _asFiles, _target, _browse }) Pieces.Enable(c, !_running, busy);
        Pieces.Enable(_name, !_running && _asApp.IsChecked == true, _running ? busy : L.T("Nazwa jest potrzebna tylko przy przywracaniu jako nowa aplikacja."));
    }

    /// <summary>Wynik: co powstało, a pod spodem w osobnych wierszach to, co trzeba poprawić przed uruchomieniem.</summary>
    void ShowResult(string folder, string? app, IReadOnlyList<string> fixes)
    {
        _restored = (folder, app != null);
        UpdateButtons();
        if (app == null)
        {
            _status.Ok(L.F("Gotowe. Pliki i zrzuty baz są w folderze {0}.", folder));
            return;
        }
        var done = L.F("Gotowe. Aplikacja {0} stoi obok działającej i nie jest jeszcze uruchomiona.", app);
        if (fixes.Count == 0) _status.Ok(done + "\n" + L.T("Nie trzeba nic poprawiać. Jak ją uruchomić, mówi instrukcja."));
        else _status.Warn(done + " " + L.F("Zanim ją uruchomisz, popraw {0} {1}. Instrukcja mówi, gdzie i na co:", fixes.Count, L.Pl(fixes.Count, "ustawienie", "ustawienia", "ustawień")) + "\n" + string.Join("\n", fixes.Select(f => "• " + f)));
    }

    async Task LoadAsync()
    {
        if (ResticRestoreWindow.ResticMissing(_status, this, () => _ = LoadAsync()))
        {
            _list.Empty.Show(L.T("Nie ma czym odczytać kopii"), L.T("Zainstaluj program restic przyciskiem niżej."));
            return;
        }
        _loading = true;
        _list.Show([]); // stara lista pod komunikatem myliłaby
        _about.Text = ""; // układ: jeden wiersz, dłuższy tekst się skraca
        _status.Clear();
        _list.Empty.Show(L.T("Wczytywanie listy kopii…"));
        UpdateButtons();
        try
        {
            var all = (await Task.Run(() => ResticBackup.Snapshots(_job, _cts.Token))).OrderByDescending(s => s.Time).ToList();
            _loading = false;
            if (all.Count == 0)
                _list.Empty.Show(L.T("Nie ma jeszcze żadnej kopii"), L.T("Uruchom zadanie kopii (▶), a potem sprawdź jeszcze raz."),
                    Look.Button(L.T("Spróbuj ponownie"), () => _ = LoadAsync()));
            else
            {
                _list.Empty.Hide();
                // Foldery kopii to robocze ścieżki zrzutów: tu mówią tylko, że czegoś jest dużo, więc bez nich.
                _about.Text = ResticSnapshot.About([.. all.Select(s => s with { Paths = [] })]); // układ: jeden wiersz, dłuższy tekst się skraca
                _list.Show(all);
            }
        }
        catch (OperationCanceledException) { _loading = false; }
        catch (Exception ex)
        {
            _loading = false;
            _list.Empty.Show(L.T("Nie udało się odczytać listy kopii"), L.T("Powód i rada są niżej."));
            _status.Error(ResticRestoreWindow.Why(ex.Message), (L.T("Spróbuj ponownie"), () => _ = LoadAsync()));
        }
        UpdateButtons();
    }

    void Running(bool running)
    {
        _running = running;
        _close.Content = running ? L.T("Przerwij") : L.T("Zamknij");
        UpdateButtons();
    }

    async Task RestoreAsync()
    {
        if (_running || _list.Selected is not { } snap) return;
        var target = (_target.Text ?? "").Trim();
        if (target.StartsWith('~')) target = KnownPaths.Profile + target[1..];
        var name = _asApp.IsChecked == true ? (_name.Text ?? "").Trim() : null;
        if (AppRestore.Problem(_job, target, name) is { } problem)
        {
            _status.Error(problem);
            return;
        }
        Running(true);
        var progress = new Progress<string>(t =>
        {
            if (_running) _status.Info(t);
        });
        var cts = _cts = new CancellationTokenSource();
        using var busy = App.Ops.Busy(cts.Cancel); // zamknięcie programu pyta
        try
        {
            var result = await Task.Run(() => AppRestore.Run(_job, snap.Id, target, name, cts.Token, progress));
            Running(false);
            if (result.Cancelled) _status.Warn(L.T("Przerwano przywracanie."));
            else if (!result.Ok) _status.Error(ResticRestoreWindow.Why(string.Join("\n", result.Errors)), (L.T("Spróbuj ponownie"), () => _ = RestoreAsync()));
            else ShowResult(target, name, result.SafetyMessages);
        }
        catch (Exception ex)
        {
            Running(false);
            _status.Error(ResticRestoreWindow.Why(ex.Message), (L.T("Spróbuj ponownie"), () => _ = RestoreAsync()));
        }
        Running(false);
    }

    /// <summary>Drugie hasło repozytorium, pokazane raz do zapisania poza komputerem.</summary>
    public static async Task RecoveryKeyAsync(Window owner, SyncJob job)
    {
        if (!await Dialogs.Confirm(owner, L.T("Klucz odzyskiwania"),
                L.T("Dodać do kopii drugie, zapasowe hasło? Przyda się, gdy zginie ten komputer albo jego magazyn haseł. Zapisz je w menedżerze haseł albo na papierze."),
                L.T("Utwórz"), L.T("Anuluj"))) return;
        var window = new DialogWindow(L.T("Klucz odzyskiwania"), 520) { StatusLines = 3 };
        var text = Look.Text(L.F("Zapasowe hasło do kopii w {0}. Program pokazuje je tylko teraz.", job.Backup?.Target ?? ""), 13);
        window.Body.Children.Add(Steady.Lines(text, 3));
        var box = new TextBox { IsReadOnly = true, FontFamily = new FontFamily("monospace"), FontSize = 16, PlaceholderText = L.T("Tworzę hasło…") };
        window.Body.Children.Add(box);
        window.Status.Clear();
        var copy = Pieces.CopyButton(() => box.Text ?? "");
        window.Footer.Children.Add(copy);
        bool saved = false, asking = false;
        var done = window.AddButton(L.T("Zapisane, zamknij"), () =>
        {
            saved = true;
            window.Close(true);
        }, primary: true);
        var cancel = window.AddButton(L.T("Zamknij"), () => window.Close(false));
        // Hasło widać tylko tutaj: zamknięcie inną drogą niż „Zapisane” pyta.
        window.Closing += async (_, e) =>
        {
            if (saved || string.IsNullOrEmpty(box.Text)) return;
            e.Cancel = true;
            if (asking) return;
            asking = true;
            if (await Dialogs.Confirm(window, L.T("Klucz odzyskiwania"),
                    L.T("Zamknąć bez zapisania hasła? Nie da się go zobaczyć drugi raz (zostanie w kopii, ale nikt go nie pozna)."), L.T("Zamknij mimo to"), L.T("Wróć"), danger: true))
            {
                saved = true;
                window.Close(false);
            }
            asking = false;
        };

        async Task Create()
        {
            var making = L.T("Poczekaj, aż hasło powstanie.");
            Pieces.Enable(copy, false, making);
            Pieces.Enable(done, false, making);
            window.Status.Info(L.T("Dodaję zapasowe hasło do kopii…"));
            try
            {
                box.Text = await Task.Run(() => AppKeySetup.AddRecoveryKey(job, CancellationToken.None));
                Pieces.Enable(copy, true, "");
                Pieces.Enable(done, true, "");
                window.Status.Ok(L.T("Gotowe. Zapisz hasło w menedżerze haseł albo na papierze."));
            }
            catch (Exception ex)
            {
                box.PlaceholderText = L.T("Hasło nie powstało.");
                var none = L.T("Hasło nie powstało. Spróbuj ponownie.");
                Pieces.Enable(copy, false, none);
                Pieces.Enable(done, false, none);
                window.Status.Error(ResticRestoreWindow.Why(ex.Message), (L.T("Spróbuj ponownie"), () => _ = Create()));
            }
        }

        window.Opened += (_, _) =>
        {
            if (!ResticRestoreWindow.ResticMissing(window.Status, window, () => _ = Create())) _ = Create();
        };
        await window.ShowOverAsync(owner);
    }
}
