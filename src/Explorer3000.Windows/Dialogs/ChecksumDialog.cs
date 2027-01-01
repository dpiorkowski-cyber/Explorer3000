using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Explorer3000.Controls;
using Explorer3000.Services;
using Button = System.Windows.Controls.Button;
using MenuItem = System.Windows.Controls.MenuItem;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Explorer3000.Dialogs;

/// <summary>
/// Sprawdzanie listy sum (<c>SHA256SUMS</c>, <c>plik.sha256</c>): co się zgadza, co się zmieniło i czego brakuje.
/// Liczy w tle z postępem i „Zatrzymaj”. Dwuklik pokazuje plik w Explorer3000. Nie blokuje pracy.
/// </summary>
public sealed class ChecksumDialog : DialogBase
{
    /// <summary>Które wiersze widać. Pliki spoza listy tylko na życzenie: w Pobranych byłoby ich mnóstwo i nic by nie znaczyły.</summary>
    enum RowFilter { Listed, Different, Error, Missing, Ok, Unlisted }

    static bool Fits(ChecksumState state, RowFilter show) => show == RowFilter.Listed ? state != ChecksumState.Unlisted : state.ToString() == show.ToString();

    readonly string _list;
    readonly DataGrid _grid = GridParts.Create();
    readonly FilterBar<RowFilter> _filters = new(
    [
        (RowFilter.Listed, L.T("Z listy")), (RowFilter.Different, L.T("Zmienione")), (RowFilter.Error, L.T("Nie do odczytania")),
        (RowFilter.Missing, L.T("Brakujące")), (RowFilter.Ok, L.T("Zgodne")), (RowFilter.Unlisted, L.T("Poza listą")),
    ]) { Margin = new Thickness(20, 10, 14, 0) };
    readonly WorkState _work = new() { Margin = new Thickness(20, 10, 20, 0) };
    readonly Button _run = Steady.Captions(new Button { Content = L.T("Zatrzymaj"), Margin = new Thickness(8, 0, 8, 0) }, L.T("Zatrzymaj"), L.T("Sprawdź ponownie"));
    ListCollectionView? _view;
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
        new ChecksumDialog(listPath).Show();
        return true;
    }

    ChecksumDialog(string list) : base(L.T("Sprawdzanie sum"), 1080)
    {
        _list = list;
        Height = 600;
        MinWidth = 560;
        MinHeight = 400;
        ResizeMode = ResizeMode.CanResize;
        ShowInTaskbar = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var name = Steady.Line(Pieces.Text(PathUtil.Printable(Path.GetFileName(list)), 15, bold: true));
        name.Margin = new Thickness(20, 4, 20, 0);
        var folder = Steady.Line(Pieces.Text(PathUtil.Printable(Path.GetDirectoryName(list) ?? ""), 12, muted: true));
        folder.Margin = new Thickness(20, 2, 20, 0);

        _grid.Margin = new Thickness(20, 4, 20, 0);
        _grid.VerticalScrollBarVisibility = ScrollBarVisibility.Visible; // pasek, który znika po filtrze, poszerzał kolumnę „Plik”
        _grid.Columns.Add(GridParts.Text(L.T("Stan"), nameof(ChecksumRow.StateText), 140, nameof(ChecksumRow.Order), more: style =>
        {
            style.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.SemiBold));
            // Kolor tylko dla kłopotów, na zaznaczonym wierszu też czytelny.
            foreach (var state in new[] { ChecksumState.Different, ChecksumState.Error }) Color(state, Look.Error);
            foreach (var state in new[] { ChecksumState.Missing, ChecksumState.Unlisted }) Color(state, Look.Muted);
            void Color(ChecksumState state, Brush brush) => style.Triggers.Add(new DataTrigger
            {
                Binding = new Binding(nameof(ChecksumRow.State)),
                Value = state,
                Setters = { Look.Setter(TextBlock.ForegroundProperty, brush) },
            });
        }));
        _grid.Columns.Add(GridParts.Text(L.T("Plik"), nameof(ChecksumRow.NameText), 0, nameof(ChecksumRow.Name)));
        _grid.Columns.Add(GridParts.Text(L.T("Rozmiar"), nameof(ChecksumRow.SizeText), 120, nameof(ChecksumRow.Size), right: true));
        _grid.LoadingRow += (_, e) => e.Row.ToolTip = e.Row.Item is ChecksumRow row
            ? PathUtil.Printable(row.FullPath) + (row.Problem == null ? "" : "\n" + SystemMessages.Explain(row.Problem))
            : null;
        _grid.MouseDoubleClick += (_, e) =>
        {
            if (GridParts.RowAt<ChecksumRow>(e.OriginalSource) is { State: not ChecksumState.Missing } row) MainWindow.Reveal(row.FullPath);
        };
        _grid.PreviewMouseRightButtonUp += (_, e) =>
        {
            if (GridParts.RowAt<ChecksumRow>(e.OriginalSource) is not { } row) return;
            _grid.SelectedItem = row;
            e.Handled = true;
            ShowRowMenu(row);
        };

        var asText = new Button { Content = L.T("Otwórz jako tekst") };
        asText.Click += (_, _) => MenuActions.OpenAsText(_list);
        _run.Click += (_, _) =>
        {
            if (_cts != null) _cts.Cancel();
            else Start();
        };
        var close = new Button { Content = L.T("Zamknij"), MinWidth = 90, IsCancel = true };
        close.Click += (_, _) => Close();
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(20, 10, 20, 16) };
        footer.Children.Add(asText);
        footer.Children.Add(_run);
        footer.Children.Add(close);

        _filters.Changed += () => _view?.Refresh();
        var top = new StackPanel { Children = { name, folder, _work, _filters } };
        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(top);
        root.Children.Add(footer);
        root.Children.Add(_grid);
        SetBody(root);

        Loaded += (_, _) => Start();
        Closed += (_, _) => _cts?.Cancel();
        PreviewKeyDown += (_, e) =>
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
        _view = new ListCollectionView(rows) { Filter = o => Fits(((ChecksumRow)o).State, _filters.Selected) };
        _view.SortDescriptions.Add(new SortDescription(nameof(ChecksumRow.Order), ListSortDirection.Ascending));
        _filters.SetCounts(show => rows.Count(r => Fits(r.State, show)));
        _grid.ItemsSource = _view;
        _grid.Columns[0].SortDirection = ListSortDirection.Ascending;
        _grid.SelectedItem = null;
    }

    void ShowRowMenu(ChecksumRow row)
    {
        bool there = row.State != ChecksumState.Missing;
        var show = new MenuItem { Header = there ? L.T("Pokaż w folderze") : L.T("Pokaż w folderze (tego pliku nie ma)"), IsEnabled = there };
        show.Click += (_, _) => MainWindow.Reveal(row.FullPath);
        var copy = new MenuItem { Header = L.T("Kopiuj ścieżkę") };
        copy.Click += (_, _) => App.Ops.SetClipboardText(row.FullPath);
        new ContextMenu { Items = { show, copy }, PlacementTarget = _grid, IsOpen = true }.Focus();
    }
}
