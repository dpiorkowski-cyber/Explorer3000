using System.IO;
using System.Windows;
using System.Windows.Controls;
using Explorer3000.Controls;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;
using Button = System.Windows.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;

namespace Explorer3000.Dialogs;

/// <summary>E7: przywracanie migawki restic do wybranego folderu (pełne ścieżki odtwarzane wewnątrz folderu).</summary>
public sealed class ResticRestoreDialog : DialogBase
{
    readonly SyncJob _job;
    readonly SnapshotTable _list = new(224);
    readonly TextBlock _about = Pieces.Line("", 13, muted: true);
    readonly TextBox _target = new();
    readonly TextBlock _note = Pieces.Line("", 13, muted: true);
    readonly Button _browse, _restore, _close;
    CancellationTokenSource _cts = new(); // nowe dla każdego przywracania (po przerwaniu zostałoby przerwane)
    /// <summary>Folder, do którego pliki już wróciły: główny przycisk prowadzi do niego, dopóki ktoś nie wybierze czego innego.</summary>
    string? _restored;
    /// <summary>Propozycja programu; własny wpis użytkownika zostaje przy zmianie dnia.</summary>
    string _suggested = "";
    bool _running, _loading;

    public ResticRestoreDialog(SyncJob job) : base(L.T($"Przywróć z kopii: {job.Name}"), 760)
    {
        _job = job;
        StatusLines = 3; // wynik i błąd bywają w trzech liniach
        ShowInTaskbar = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        Status.Clear();
        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        var title = Pieces.Text(L.T("Z którego dnia?"), 14, bold: true);
        title.Margin = new Thickness(0, 0, 16, 0);
        DockPanel.SetDock(title, Dock.Left);
        _about.TextAlignment = TextAlignment.Right;
        _about.VerticalAlignment = VerticalAlignment.Center;
        body.Children.Add(new DockPanel { Margin = new Thickness(0, 0, 0, 8), Children = { title, _about } });
        body.Children.Add(_list);
        var where = Pieces.Text(L.T("Dokąd?"), 14, bold: true);
        where.Margin = new Thickness(0, 14, 0, 8);
        body.Children.Add(where);
        _browse = new Button { Content = L.T("Wybierz…"), Margin = new Thickness(6, 0, 0, 0) };
        _browse.Click += (_, _) =>
        {
            if (FolderPickerDialog.Pick(this, L.T("Folder przywracania"), _target.Text, allowRemote: false) is { } p) _target.Text = p;
        };
        DockPanel.SetDock(_browse, Dock.Right);
        body.Children.Add(new DockPanel { Children = { _browse, _target } });
        _note.Margin = new Thickness(0, 6, 0, 10);
        body.Children.Add(_note);
        _restore = Steady.Captions(Primary(L.T("Przywróć"), () =>
        {
            if (_restored is { } done) MainWindow.ShowFolder(done);
            else Restore();
        }), L.T("Przywróć"), RestoreCaption(new DateTime(2000, 12, 30, 20, 0, 0)), L.T("Pokaż przywrócone pliki"));
        _close = Steady.Captions(Button(L.T("Zamknij"), () =>
        {
            if (_running) _cts.Cancel();
            else Close();
        }), L.T("Zamknij"), L.T("Przerwij"));
        _close.IsCancel = true;
        body.Children.Add(Buttons(_restore, _close));
        SetBody(body);
        _list.Picked += () =>
        {
            if (_list.Selected is { } s && _target.Text == _suggested) _target.Text = _suggested = s.SuggestedFolder(KnownPaths.Profile);
            Changed();
        };
        _target.TextChanged += (_, _) => Changed();
        Loaded += async (_, _) => await LoadAsync();
        Closing += (_, _) => _cts.Cancel();
        UpdateButtons();
    }

    static string RestoreCaption(DateTime time) => L.T($"Przywróć stan z {DayText.Short(time, DateTime.Now)}");

    /// <summary>Inny dzień albo folder: poprzedni wynik już go nie dotyczy, więc przycisk znowu przywraca.</summary>
    void Changed()
    {
        if (_restored != null) Status.Clear();
        _restored = null;
        UpdateButtons();
    }

    string Target() => _target.Text.Trim().Trim('"');

    void ShowNote()
    {
        var target = Target();
        bool full = false;
        try { full = Path.IsPathFullyQualified(target) && Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        _note.Text = target.Length == 0 ? L.T("Wybierz folder na przywrócone pliki.") // układ: jeden wiersz, dłuższy tekst się skraca
            : full ? L.T("Ten folder nie jest pusty. Zanim program zastąpi w nim jakikolwiek plik, zapyta.")
            : L.T("Nowy folder. Twoje obecne pliki zostają bez zmian.");
        if (full && _restored == null) _note.Foreground = Look.Warning;
        else _note.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
    }

    /// <summary>Błąd restic po ludzku: najpierw co zrobić, bo to ma być widać bez przewijania, a oryginał na końcu.</summary>
    internal static string Why(string error)
    {
        bool Says(string text) => error.Contains(text, StringComparison.OrdinalIgnoreCase);
        if (Says("wrong password") || Says(L.T("Złe hasło kopii."))) return L.T("Hasło kopii nie pasuje. Popraw je w edycji zadania (menu zadania → „Edytuj…”) i spróbuj ponownie.");
        var advice = Says("no space left") || Says("not enough space") ? L.T("Na dysku zabrakło miejsca. Zwolnij je i spróbuj ponownie.")
            : L.T("Nie udało się. Sprawdź, czy dysk z kopią jest podłączony i czy hasło w edycji zadania jest właściwe.");
        return advice + "\n" + L.T($"Szczegóły: {SystemMessages.Explain(error)}");
    }

    /// <summary>Bez programu restic nic się nie wczyta: komunikat z poleceniem instalacji.</summary>
    internal static bool ResticMissing(Notice notice, Action again)
    {
        if (ExternalTool.Exe("restic") != "restic" || AppDetect.OnPath("restic.exe")) return false;
        var ways = new List<(string, Action)>();
        if (SystemPackages.InstallHint("restic") is { } command)
            ways.Add((L.T("Kopiuj polecenie"), () => ShareUi.CopyText(command, L.T("Skopiowano polecenie. Wklej je w terminalu."))));
        ways.Add((L.T("Spróbuj ponownie"), again));
        notice.Error(SystemPackages.Missing("restic"), [.. ways]);
        return true;
    }

    void UpdateButtons()
    {
        var why = _running ? L.T("Przywracanie już trwa.")
            : _loading ? L.T("Poczekaj, aż wczyta się lista kopii.")
            : _list.Selected == null ? L.T("Najpierw wybierz dzień na liście.") : null;
        _restore.Content = _restored != null ? L.T("Pokaż przywrócone pliki") : _list.Selected is { } s ? RestoreCaption(s.Time) : L.T("Przywróć");
        Pieces.Enable(_restore, why == null, why ?? "");
        foreach (var c in new FrameworkElement[] { _list, _target, _browse }) Pieces.Enable(c, !_running, L.T("Trwa przywracanie. Żeby coś zmienić, najpierw je przerwij."));
        ShowNote();
    }

    async Task LoadAsync()
    {
        if (ResticMissing(Status, () => _ = LoadAsync()))
        {
            _list.Empty.Show(L.T("Nie ma czym odczytać kopii"), L.T("Zainstaluj program restic. Polecenie jest na dole okna."));
            return;
        }
        _loading = true;
        _list.Show([]); // stara lista pod komunikatem myliłaby
        _about.Text = ""; // układ: jeden wiersz, dłuższy tekst się skraca
        _list.Empty.Show(L.T("Wczytywanie listy kopii…"));
        Status.Clear();
        UpdateButtons();
        try
        {
            var all = await Task.Run(() => ResticBackup.Snapshots(_job, _cts.Token));
            _loading = false;
            if (all.Count == 0)
                _list.Empty.Show(L.T("Nie ma jeszcze żadnej kopii"), L.T("Uruchom zadanie kopii (▶), a potem sprawdź jeszcze raz."),
                    Button(L.T("Spróbuj ponownie"), () => _ = LoadAsync()));
            else
            {
                _list.Empty.Hide();
                _about.Text = ResticSnapshot.About(all); // układ: jeden wiersz, dłuższy tekst się skraca
                _list.Show(all);
            }
        }
        catch (OperationCanceledException) { _loading = false; }
        catch (Exception ex)
        {
            _loading = false;
            _list.Empty.Show(L.T("Nie udało się odczytać listy kopii"), L.T("Powód i rada są na dole okna."));
            Status.Error(Why(ex.Message), (L.T("Spróbuj ponownie"), () => _ = LoadAsync()));
        }
        UpdateButtons();
    }

    void Running(bool running)
    {
        _running = running;
        _close.Content = running ? L.T("Przerwij") : L.T("Zamknij");
        UpdateButtons();
    }

    async void Restore()
    {
        if (_running || _list.Selected is not { } snap) return;
        var target = Target();
        if (!Path.IsPathFullyQualified(target))
        {
            Status.Error(L.T("Podaj pełną ścieżkę folderu, np. D:\\przywrocone, albo wybierz go przyciskiem „Wybierz…”."));
            return;
        }
        Running(true);
        var progress = new Progress<string>(t =>
        {
            if (_running) Status.Info(t);
        });
        var cts = _cts = new CancellationTokenSource();
        using var busy = App.Ops.Busy(cts.Cancel); // zamknięcie programu pyta
        try
        {
            Directory.CreateDirectory(target);
            Status.Info(L.T("Sprawdzanie folderu docelowego…"));
            var there = await Task.Run(() => ResticRestoreCheck.Find(_job, snap.Id, target, cts.Token));
            if (there.Count > 0 && !ChoiceDialog.Confirm(this, L.T("Przywracanie nadpisze pliki"),
                    L.T($"Plików z kopii, które już są w tym folderze: {there.Count}. Przywrócenie zastąpi je wersją z kopii i nie da się tego cofnąć, np.:\n\n{string.Join("\n", there.Examples.Select(x => PathUtil.Printable(x)))}\n\nNadpisać?"),
                    L.T("Nadpisz"), L.T("Anuluj"), danger: true))
                Status.Info(L.T("Anulowano - nic nie zmieniono."));
            else
            {
                await Task.Run(() => ResticBackup.Restore(_job, snap.Id, target, cts.Token, progress));
                Running(false); // spóźniony postęp nie przykryje wyniku
                Status.Ok(L.T($"Gotowe. Pliki są w folderze {target}, w tych samych podfolderach co w kopii."));
                _restored = target;
            }
        }
        catch (OperationCanceledException)
        {
            Running(false);
            Status.Warn(L.T("Przerwano przywracanie. Pliki przywrócone przed przerwaniem zostały w folderze."), (L.T("Pokaż folder"), () => MainWindow.ShowFolder(target)));
        }
        catch (Exception ex)
        {
            Running(false);
            Status.Error(Why(ex.Message), (L.T("Spróbuj ponownie"), Restore));
        }
        Running(false);
    }
}
