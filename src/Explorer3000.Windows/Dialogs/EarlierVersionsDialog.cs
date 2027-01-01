using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Explorer3000.Controls;
using Explorer3000.Models;
using Explorer3000.Services;
using Button = System.Windows.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Explorer3000.Dialogs;

/// <summary>
/// Wcześniejsze wersje jednego pliku albo folderu ze wszystkich miejsc naraz: kopie restic i wersje z synchronizacji.
/// Lista rośnie w miarę szukania, a przywrócenie to zwykła operacja z Ctrl+Z.
/// </summary>
public sealed class EarlierVersionsDialog : DialogBase
{
    static readonly List<EarlierVersionsDialog> Open = new();

    sealed record Row(FileVersion V, string Against)
    {
        public string Modified => Fmt.When(V.Modified, seconds: true);
        public string Saved => Fmt.When(V.Saved);
        public string Size => V.IsDirectory ? "" : Fmt.Size(V.Size);
        public string From => V.Repeats > 1 ? L.T($"{V.From} i {V.Repeats - 1:N0} {L.Pl(V.Repeats - 1, "inne miejsce", "inne miejsca", "innych miejsc")}") : V.From;
    }

    readonly string _path;
    readonly bool _isFolder;
    readonly TextBlock _now = Steady.Line(Label("", secondary: true, size: 12));
    /// <summary>Ile znaleziono, czego jeszcze szukam, błędy i wynik przywracania.</summary>
    readonly Notice _status = new(2) { Margin = new Thickness(20, 0, 20, 0) };
    /// <summary>Na środku pustej listy: dlaczego jest pusta i co dalej.</summary>
    readonly ListMessage _empty = new() { Margin = new Thickness(20, 32, 20, 10) }; // pod nagłówkiem kolumn
    /// <summary>Miejsca, w których szukanie się nie udało: „Spróbuj ponownie” zagląda tylko do nich.</summary>
    readonly List<FileVersionSource> _failed = new();
    /// <summary>Wynik ostatniego przywrócenia; szukanie, które jeszcze trwa, go nie przykrywa.</summary>
    Action? _done;
    readonly DataGrid _grid = GridParts.Create();
    readonly Button _replace, _beside, _open, _reveal;
    readonly CancellationTokenSource _closing = new();
    readonly List<FileVersion> _found = new();
    readonly List<string> _searching = new(), _errors = new();
    /// <summary>Wersje wydobyte do otwarcia: skąd i gdzie leżą.</summary>
    readonly Dictionary<FileVersion, string> _extracted = new(ReferenceEqualityComparer.Instance);
    readonly Controls.QuickLook _quickLook = new();
    bool _busy;

    public static void ShowFor(string path)
    {
        path = PathUtil.Normalize(path);
        if (Open.FirstOrDefault(w => PathUtil.SamePath(w._path, path)) is { } open)
        {
            open.Activate();
            return;
        }
        new EarlierVersionsDialog(path).Show();
    }

    EarlierVersionsDialog(string path) : base(L.T($"Wcześniejsze wersje: {Path.GetFileName(path)}"), 980)
    {
        _path = path;
        _isFolder = Directory.Exists(path);
        Height = 560;
        MinWidth = 860;
        MinHeight = 440;
        ResizeMode = ResizeMode.CanResize;
        ShowInTaskbar = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var heading = Steady.Line(Label(path, size: 15));
        heading.FontWeight = FontWeights.SemiBold;
        _now.Margin = new Thickness(0, 2, 0, 0);
        var top = new StackPanel { Margin = new Thickness(20, 4, 20, 10), Children = { heading, _now } };

        _grid.CanUserSortColumns = false;
        _grid.Margin = new Thickness(20, 0, 20, 10);
        if (!_isFolder)
        {
            _grid.Columns.Add(GridParts.Text(L.T("Zmieniony"), nameof(Row.Modified), 190));
            _grid.Columns.Add(GridParts.Text(L.T("Rozmiar"), nameof(Row.Size), 95, right: true));
        }
        if (!_isFolder) _grid.Columns.Add(GridParts.Text(L.T("Względem obecnego pliku"), nameof(Row.Against), 210));
        _grid.Columns.Add(GridParts.Text(L.T("Kopia z dnia"), nameof(Row.Saved), 160));
        _grid.Columns.Add(GridParts.Text(L.T("Skąd"), nameof(Row.From), 0));
        _grid.SelectionChanged += (_, _) => UpdateButtons();
        _grid.MouseDoubleClick += (_, e) =>
        {
            if (GridParts.RowAt<Row>(e.OriginalSource) != null) _ = OpenSelected();
        };

        Button Add(string text, Action click)
        {
            var b = new Button { Content = text, Margin = new Thickness(0, 0, 8, 0) };
            ToolTipService.SetShowOnDisabled(b, true);
            b.Click += (_, _) => click();
            return b;
        }
        _replace = Add(L.T("Zastąp obecny plik"), () => _ = Restore(beside: false));
        _replace.Visibility = _isFolder ? Visibility.Collapsed : Visibility.Visible;
        _beside = Add(L.T("Przywróć obok"), () => _ = Restore(beside: true));
        _open = Add(_isFolder ? L.T("Otwórz w panelu") : L.T("Otwórz"), () => _ = OpenSelected());
        _reveal = Add(L.T("Pokaż w folderze"), () =>
        {
            if (Selected?.Path is { } at) MainWindow.Reveal(at);
        });
        _reveal.Visibility = _isFolder ? Visibility.Collapsed : Visibility.Visible;
        var close = new Button { Content = L.T("Zamknij"), MinWidth = 90 };
        close.Click += (_, _) => Close();
        var footer = new DockPanel { Margin = new Thickness(20, 10, 20, 16) };
        DockPanel.SetDock(close, Dock.Right);
        footer.Children.Add(close);
        footer.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { _replace, _beside, _open, _reveal } });
        var body = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        DockPanel.SetDock(_status, Dock.Bottom);
        body.Children.Add(top);
        body.Children.Add(footer);
        body.Children.Add(_status);
        body.Children.Add(new Grid { Children = { _grid, _empty } });
        SetBody(new Grid { Children = { body, _quickLook } });

        PreviewKeyDown += Window_PreviewKeyDown;
        Open.Add(this);
        Closed += (_, _) =>
        {
            Open.Remove(this);
            _closing.Cancel();
        };
        Loaded += (_, _) => Search();
    }

    FileVersion? Selected => (_grid.SelectedItem as Row)?.V;

    void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_quickLook.IsOpen) return;
        switch (e.Key)
        {
            case Key.Escape: Close(); break;
            case Key.Space when _grid.IsKeyboardFocusWithin && Selected is { IsDirectory: false }: _ = Preview(); break;
            case Key.Enter when _grid.IsKeyboardFocusWithin && Selected != null: _ = OpenSelected(); break;
            default: return;
        }
        e.Handled = true;
    }

    // =====================================================================
    // Szukanie
    // =====================================================================

    void Search()
    {
        ShowNow();
        foreach (var source in FileVersions.Sources(_path, App.Config.SyncJobs).Where(s => s.Find != null)) _ = LookInto(source);
        ShowFound();
    }

    void ShowNow()
    {
        var file = new FileInfo(_path);
        _now.Text = _isFolder ? L.T("Folder z wybranego dnia można otworzyć i odzyskać z niego także usunięte pliki.")
            : file.Exists ? L.T($"Teraz: zmieniony {Fmt.When(FileDate.Local(file), seconds: true)}, {Fmt.Size(file.Length)}")
            : L.T("Tego pliku już tu nie ma.");
    }

    async Task LookInto(FileVersionSource source)
    {
        _done = null;
        _searching.Add(source.Title);
        ShowFound();
        try { _found.AddRange(await Task.Run(() => source.Find!(_closing.Token))); }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _errors.Add($"{source.Title}: {SystemMessages.Explain(ex.Message)}");
            _failed.Add(source);
        }
        _searching.Remove(source.Title);
        if (!_closing.IsCancellationRequested) ShowFound();
    }

    void ShowFound()
    {
        var keep = Selected;
        var now = _isFolder ? null : new FileInfo(_path);
        var rows = FileVersions.Merge(_found, _path).Select(v => new Row(v, v.Against(now))).ToList();
        _grid.ItemsSource = rows;
        _grid.SelectedItem = rows.FirstOrDefault(r => keep != null && r.V.Path == keep.Path && r.V.Saved == keep.Saved && r.V.From == keep.From)
                             ?? rows.FirstOrDefault(r => !r.V.IsCurrent) ?? rows.FirstOrDefault();
        ShowState(rows.Count);
        UpdateButtons();
        if (rows.Count > 0 && !_grid.IsKeyboardFocusWithin) Dispatcher.BeginInvoke(() => _grid.Focus(), DispatcherPriority.Input);
    }

    void ShowState(int rows)
    {
        if (rows > 0) _empty.Hide();
        else if (_searching.Count > 0) _empty.Show(L.T("Szukam wcześniejszych wersji…"));
        else if (_errors.Count > 0) _empty.Show(L.T("Nie udało się przeszukać wszystkich miejsc"), L.T("Powód jest niżej."));
        else
        {
            var how = new Button { Content = L.T("Jak mieć wcześniejsze wersje") };
            how.Click += (_, _) => new HelpDialog(L.T("Duże operacje, sumy i wcześniejsze wersje")) { Owner = this }.Show();
            _empty.Show(L.T("Nie ma wcześniejszych wersji."), L.T("Program szuka ich w kopiach zapasowych restic i w synchronizacji z zachowywaniem wersji."), how);
        }

        if (_done != null) _done();
        else if (_errors.Count > 0)
            _status.Error(L.T("Nie wszędzie dało się zajrzeć. Sprawdź, czy dysk z kopią jest podłączony, i spróbuj ponownie.") + "\n" + string.Join("\n", _errors), (L.T("Spróbuj ponownie"), Retry));
        else if (_searching.Count > 0) _status.Info(L.T($"Szukam: {string.Join(", ", _searching)}…"));
        else if (rows > 0) _status.Info(L.T($"Wersji: {rows:N0}"));
        else _status.Clear();
    }

    void Retry()
    {
        var again = _failed.ToList();
        _failed.Clear();
        _errors.Clear();
        foreach (var source in again) _ = LookInto(source);
    }

    // =====================================================================
    // Co z wersją
    // =====================================================================

    void UpdateButtons()
    {
        var v = Selected;
        var none = _busy ? L.T("Poczekaj, aż skończy się poprzednia czynność.") : v == null ? L.T("Najpierw wybierz wersję na liście.") : null;
        Enable(_replace, none == null && v is { IsCurrent: false }, none ?? L.T("Ta wersja jest taka sama jak obecny plik."),
            L.T("Obecny plik trafi do kosza. Ctrl+Z przywraca go z powrotem."));
        Enable(_beside, none == null, none, L.T("Osobna kopia w tym samym folderze, z datą w nazwie. Nic nie jest zastępowane."));
        Enable(_open, none == null && v is { IsDirectory: false } or { Path: not null }, none ?? L.T("Tego folderu nie da się otworzyć z kopii. Przywróć go obok."),
            _isFolder ? L.T("Folder z tego dnia, tylko do odczytu. Można z niego skopiować pojedyncze pliki, także te już usunięte.") : null);
        Enable(_reveal, none == null && v?.Path != null, none ?? L.T("Ta wersja siedzi w kopii, nie jest plikiem na dysku. Otwórz ją albo przywróć obok."));
    }

    /// <summary>Szary przycisk mówi w dymku, dlaczego; aktywny, co robi.</summary>
    static void Enable(Button button, bool enabled, string? why, string? tip = null)
    {
        button.IsEnabled = enabled;
        button.ToolTip = enabled ? tip : why;
    }

    async Task Work(Func<FileVersion, Task> work)
    {
        if (_busy || Selected is not { } version) return;
        _busy = true;
        UpdateButtons();
        if (version.Path == null) _status.Info(L.T("Wydobywam wersję z kopii, to może potrwać. Zamknięcie okna to przerywa."));
        try { await work(version); }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            var error = L.T($"Nie udało się. Usuń przyczynę i spróbuj jeszcze raz. Szczegóły: {SystemMessages.Explain(ex.Message)}");
            _done = () => _status.Error(error);
        }
        finally
        {
            _busy = false;
            if (!_closing.IsCancellationRequested) ShowFound();
            _done = null;
        }
    }

    Task Restore(bool beside) => Work(async version =>
    {
        if (!beside && ChoiceDialog.Ask(this, L.T("Zastąpić obecny plik?"),
                L.T($"{_path}\n\nW jego miejsce wejdzie wersja zmieniona {Fmt.When(version.Modified, seconds: true)}. Obecny plik trafi do kosza, a Ctrl+Z w głównym oknie cofa zamianę."),
                L.T("Zastąp"), L.T("Anuluj")) != 0) return;
        if (await App.Ops.RestoreVersionAsync(version, _extracted.GetValueOrDefault(version), _path, beside) is not { } done) return;
        ShowNow();
        var text = beside || version.IsDirectory ? L.T($"Przywrócono obok: {Path.GetFileName(done)}") : L.T("Przywrócono. Poprzedni plik jest w koszu, a Ctrl+Z w głównym oknie cofa zamianę.");
        _done = () => _status.Ok(text, (L.T("Pokaż w folderze"), () => MainWindow.Reveal(done)));
    });

    Task OpenSelected() => Work(async version =>
    {
        if (version.IsDirectory)
        {
            if (version.Path != null) MainWindow.ShowFolder(version.Path);
        }
        else if (await Readable(version) is { } file)
        {
            try { Process.Start(new ProcessStartInfo(file) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(file) }); }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { } // anulowane „Otwórz za pomocą”
        }
    });

    Task Preview() => Work(async version =>
    {
        if (await Readable(version) is not { } file) return;
        _quickLook.Open(_ => new FileItem { Name = Path.GetFileName(_path), FullPath = file, Modified = version.Modified, Size = version.Size },
            () => _ = OpenSelected(), () => _grid.Focus());
    });

    /// <summary>Ścieżka do czytania; wersja z kopii jest wydobywana raz, do folderu tymczasowego sprzątanego jak ten po archiwach.</summary>
    async Task<string?> Readable(FileVersion version)
    {
        if (version.Path != null) return version.Path;
        if (_extracted.TryGetValue(version, out var ready) && File.Exists(ready)) return ready;
        if (RemoteOpenGuard.NotEnoughSpace(Archives.TempRoot, Path.GetFileName(_path), version.Size) is { } noSpace) throw new IOException(noSpace);
        var into = Path.Combine(Archives.TempRoot, "wersja-" + Guid.NewGuid().ToString("N")[..8]);
        return _extracted[version] = await App.Ops.ExtractVersionAsync(version, into, _closing.Token);
    }
}
