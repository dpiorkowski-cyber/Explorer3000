using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Explorer3000.Linux.Services;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Sprawdzanie listy sum (<c>SHA256SUMS</c>, <c>plik.sha256</c>): co się zgadza, co się zmieniło i czego brakuje.
/// Liczy w tle z postępem i „Zatrzymaj”. Dwuklik pokazuje plik w Explorer3000. Nie blokuje pracy.
/// </summary>
public sealed class ChecksumWindow : Window
{
    /// <summary>Które wiersze widać. Pliki spoza listy tylko na życzenie: w Pobranych byłoby ich mnóstwo i nic by nie znaczyły.</summary>
    enum Show { Listed, Different, Error, Missing, Ok, Unlisted }

    static bool Fits(ChecksumState state, Show show) => show == Show.Listed ? state != ChecksumState.Unlisted : state.ToString() == show.ToString();

    readonly string _list;
    readonly DataGrid _grid;
    readonly GridSort _sort;
    readonly DataGridColumn _stateCol;
    readonly FilterBar<Show> _filters = new(
    [
        (Show.Listed, L.T("Z listy")), (Show.Different, L.T("Zmienione")), (Show.Error, L.T("Nie do odczytania")),
        (Show.Missing, L.T("Brakujące")), (Show.Ok, L.T("Zgodne")), (Show.Unlisted, L.T("Poza listą")),
    ]) { Margin = new Thickness(20, 10, 14, 0) };
    readonly WorkState _work = new() { Margin = new Thickness(20, 10, 20, 0) };
    readonly Button _run = Steady.Captions(new Button { Margin = new Thickness(8, 0) }, L.T("Zatrzymaj"), L.T("Sprawdź ponownie"));
    DataGridCollectionView? _view;
    CancellationTokenSource? _cts;

    /// <summary>
    /// Otwiera okno i od razu sprawdza. False, gdy plik nie jest listą sum (np. zwykły tekst o takiej nazwie) i trzeba
    /// go otworzyć jak każdy inny.
    /// </summary>
    public static async Task<bool> TryOpenAsync(string listPath)
    {
        List<ChecksumEntry> entries;
        try { entries = await Task.Run(() => Checksums.Load(listPath)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        if (entries.Count == 0) return false;
        new ChecksumWindow(listPath).Show();
        return true;
    }

    ChecksumWindow(string list)
    {
        _list = list;
        Title = L.T("Sprawdzanie sum");
        Width = 1080;
        Height = 600;
        MinWidth = 560;
        MinHeight = 400;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var name = Steady.Line(Look.Text(PathUtil.Printable(Path.GetFileName(list)), 15, bold: true));
        name.Margin = new Thickness(20, 14, 20, 0);
        var folder = Steady.Line(Look.Text(PathUtil.Printable(Path.GetDirectoryName(list) ?? ""), 12, muted: true));
        folder.Margin = new Thickness(20, 2, 20, 0);

        _grid = new DataGrid
        {
            AutoGenerateColumns = false,
            IsReadOnly = true,
            CanUserSortColumns = true,
            CanUserResizeColumns = true,
            CanUserReorderColumns = false,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            GridLinesVisibility = DataGridGridLinesVisibility.None,
            SelectionMode = DataGridSelectionMode.Single,
            RowHeight = 28,
            Margin = new Thickness(20, 4, 20, 0),
        };
        _sort = new GridSort(_grid, () => _view);
        _stateCol = GridCells.Text(nameof(ChecksumRow.StateText), new DataGridLength(140), more: t =>
        {
            t.FontWeight = FontWeight.SemiBold;
            GridCells.Colored(t, nameof(ChecksumRow.State), s => s is ChecksumState.Different or ChecksumState.Error ? Look.Error : s is ChecksumState.Ok ? Look.TextColor : Look.Muted);
        });
        _sort.Add(_stateCol, L.T("Stan"), nameof(ChecksumRow.Order));
        _grid.Columns.Add(_stateCol);
        var path = GridCells.Text(nameof(ChecksumRow.NameText), GridCells.Star(), path: true);
        _sort.Add(path, L.T("Plik"), nameof(ChecksumRow.Name));
        _grid.Columns.Add(path);
        var size = GridCells.Text(nameof(ChecksumRow.SizeText), new DataGridLength(120), right: true);
        _sort.Add(size, L.T("Rozmiar"), nameof(ChecksumRow.Size), true);
        _grid.Columns.Add(size);
        GridCells.RowTips(_grid, r => r is ChecksumRow row ? PathUtil.Printable(row.FullPath) + (row.Problem == null ? "" : "\n" + SystemMessages.Explain(row.Problem)) : null);

        _grid.DoubleTapped += (_, e) =>
        {
            if ((e.Source as Visual)?.FindAncestorOfType<DataGridRow>(includeSelf: true)?.DataContext is ChecksumRow { State: not ChecksumState.Missing } row)
                MainWindow.Reveal(row.FullPath);
        };
        _grid.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (!e.GetCurrentPoint(_grid).Properties.IsRightButtonPressed) return;
            if ((e.Source as Visual)?.FindAncestorOfType<DataGridRow>(includeSelf: true)?.DataContext is not ChecksumRow row) return;
            _grid.SelectedItem = row;
            e.Handled = true;
            ShowRowMenu(row);
        }, RoutingStrategies.Tunnel);

        var asText = new Button { Content = L.T("Otwórz jako tekst") };
        asText.Click += (_, _) => _ = OpenWith.OpenAsync(_list);
        _run.Click += (_, _) =>
        {
            if (_cts != null) _cts.Cancel();
            else Start();
        };
        var close = new Button { Content = L.T("Zamknij"), MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center, IsCancel = true };
        close.Click += (_, _) => Close();
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(20, 10, 20, 16) };
        footer.Children.Add(asText);
        footer.Children.Add(_run);
        footer.Children.Add(close);
        _filters.Changed += () => _view?.Refresh();

        var top = new StackPanel();
        top.Children.Add(name);
        top.Children.Add(folder);
        top.Children.Add(_work);
        top.Children.Add(_filters);
        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(top);
        root.Children.Add(footer);
        root.Children.Add(_grid);
        Content = root;

        Opened += (_, _) => Start();
        Closed += (_, _) => _cts?.Cancel();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
        };
    }

    async void Start()
    {
        var cts = _cts = new CancellationTokenSource();
        _run.Content = L.T("Zatrzymaj");
        _grid.ItemsSource = _view = null; // poprzedni wynik nie ma udawać nowego
        _filters.Clear();
        _work.Progress(L.T("Sprawdzam…"));
        var progress = new LatestProgress<ChecksumProgress>(p =>
        {
            if (cts.IsCancellationRequested || _cts != cts) return;
            _work.Progress(L.T($"Sprawdzono {p.Files:N0} z {p.FilesTotal:N0} · {Fmt.Size(p.BytesDone)} z {Fmt.Size(p.BytesTotal)}"), p.Current,
                p.BytesTotal == 0 ? null : (double)p.BytesDone / p.BytesTotal);
        });
        try
        {
            // Lista jeszcze raz z dysku: „Sprawdź ponownie” ma widzieć jej nową treść.
            var rows = await Task.Run(() => Checksums.Verify(_list, Checksums.Load(_list), progress, cts.Token));
            cts.Token.ThrowIfCancellationRequested();
            _cts = null;
            ShowResult(rows);
            var text = string.Join(" ", new[] { Checksums.Summary(rows), Checksums.Advice(rows) }.OfType<string>());
            if (rows.All(r => r.State is ChecksumState.Ok or ChecksumState.Unlisted)) _work.Ok(text);
            else _work.Error(text);
        }
        catch (OperationCanceledException) { _work.Info(L.T("Zatrzymano sprawdzanie, więc nie wiadomo, czy pliki są w porządku. „Sprawdź ponownie” zaczyna od początku.")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _work.Error(File.Exists(_list) ? L.T($"Nie udało się przeczytać listy sum: {ex.Message}") : L.T("Nie ma już pliku z listą sum. Jeśli leży na innym dysku, podłącz go jeszcze raz."), (L.T("Spróbuj ponownie"), Start));
        }
        finally
        {
            _cts = null;
            _run.Content = L.T("Sprawdź ponownie");
            cts.Dispose();
        }
    }

    void ShowResult(List<ChecksumRow> rows)
    {
        _view = new DataGridCollectionView(rows) { Filter = o => Fits(((ChecksumRow)o).State, _filters.Selected) };
        _filters.SetCounts(show => rows.Count(r => Fits(r.State, show)));
        _grid.ItemsSource = _view;
        _sort.Set(_stateCol, descending: false);
        _grid.SelectedItem = null;
    }

    void ShowRowMenu(ChecksumRow row)
    {
        var cm = new ContextMenu();
        bool there = row.State != ChecksumState.Missing;
        var show = new MenuItem { Header = there ? L.T("Pokaż w folderze") : L.T("Pokaż w folderze (tego pliku nie ma)"), IsEnabled = there };
        show.Click += (_, _) => MainWindow.Reveal(row.FullPath);
        cm.Items.Add(show);
        var copy = new MenuItem { Header = L.T("Kopiuj ścieżkę") };
        copy.Click += async (_, _) =>
        {
            if (Clipboard is { } clip) await clip.SetTextAsync(row.FullPath);
        };
        cm.Items.Add(copy);
        cm.Open(_grid);
    }
}
