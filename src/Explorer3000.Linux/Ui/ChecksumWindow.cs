using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Converters;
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
    static readonly IValueConverter StateBrush = new FuncValueConverter<ChecksumState, IBrush?>(s => s switch
    {
        ChecksumState.Ok => Look.TextColor,   // kolor tylko dla kłopotów, na zaznaczonym wierszu też czytelny
        ChecksumState.Different or ChecksumState.Error => Look.Error,
        _ => Look.Muted,
    });

    readonly string _list;
    readonly DataGrid _grid;
    readonly GridSort _sort;
    readonly DataGridColumn _stateCol;
    readonly WrapPanel _filters = new() { Margin = new Thickness(20, 10, 20, 0) };
    readonly ProgressBar _bar = new() { Height = 4, MinHeight = 4, Margin = new Thickness(20, 10, 20, 0), IsIndeterminate = true };
    readonly TextBlock _status = Look.Text("", 14, bold: true);
    readonly Button _run;
    ChecksumState? _filter;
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
        Width = 860;
        Height = 560;
        MinWidth = 480;
        MinHeight = 300;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var name = Look.Text(PathUtil.Printable(Path.GetFileName(list)), 15, bold: true);
        name.Margin = new Thickness(20, 14, 20, 0);
        var folder = Look.Text(PathUtil.Printable(Path.GetDirectoryName(list) ?? ""), 12, muted: true);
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
        _stateCol = new DataGridTemplateColumn
        {
            Width = new DataGridLength(140),
            CellTemplate = new FuncDataTemplate<ChecksumRow>((_, _) =>
            {
                var t = new TextBlock { FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0) };
                t.Bind(TextBlock.TextProperty, new Binding(nameof(ChecksumRow.StateText)));
                t.Bind(TextBlock.ForegroundProperty, new Binding(nameof(ChecksumRow.State)) { Converter = StateBrush });
                return t;
            }, supportsRecycling: true),
        };
        _sort.Add(_stateCol, L.T("Stan"), nameof(ChecksumRow.Order));
        _grid.Columns.Add(_stateCol);
        var path = new DataGridTextColumn { Binding = new Binding(nameof(ChecksumRow.NameText)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) };
        _sort.Add(path, L.T("Plik"), nameof(ChecksumRow.Name));
        _grid.Columns.Add(path);
        var size = new DataGridTemplateColumn
        {
            Width = new DataGridLength(120),
            CellTemplate = new FuncDataTemplate<ChecksumRow>((_, _) =>
            {
                var t = new TextBlock { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0) };
                t.Bind(TextBlock.TextProperty, new Binding(nameof(ChecksumRow.SizeText)));
                return t;
            }, supportsRecycling: true),
        };
        _sort.Add(size, L.T("Rozmiar"), nameof(ChecksumRow.Size), true);
        _grid.Columns.Add(size);

        _grid.LoadingRow += (_, e) => ToolTip.SetTip(e.Row, (e.Row.DataContext as ChecksumRow)?.Problem);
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
        _run = new Button { Content = L.T("Zatrzymaj"), MinWidth = 160, HorizontalContentAlignment = HorizontalAlignment.Center, Margin = new Thickness(8, 0) };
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
        _status.Margin = new Thickness(20, 10, 20, 0);
        _status.TextWrapping = TextWrapping.NoWrap;
        _status.TextTrimming = TextTrimming.CharacterEllipsis;

        var top = new StackPanel();
        top.Children.Add(name);
        top.Children.Add(folder);
        top.Children.Add(_status);
        top.Children.Add(_bar);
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
        _bar.IsVisible = true;
        _bar.IsIndeterminate = true;
        Say(L.T("Sprawdzam…"));
        var progress = new LatestProgress<ChecksumProgress>(p =>
        {
            if (cts.IsCancellationRequested || _cts != cts) return;
            _bar.IsIndeterminate = p.BytesTotal == 0;
            _bar.Maximum = Math.Max(1, p.BytesTotal);
            _bar.Value = p.BytesDone;
            _status.Text = $"{p.Files:N0} / {p.FilesTotal:N0} · {Fmt.Size(p.BytesDone)} / {Fmt.Size(p.BytesTotal)} · {PathUtil.Printable(p.Current)}";
        });
        try
        {
            // Lista jeszcze raz z dysku: „Sprawdź ponownie” ma widzieć jej nową treść.
            var rows = await Task.Run(() => Checksums.Verify(_list, Checksums.Load(_list), progress, cts.Token));
            if (cts.IsCancellationRequested) return;
            _cts = null;
            ShowResult(rows);
            var good = rows.All(r => r.State is ChecksumState.Ok or ChecksumState.Unlisted);
            Say(Checksums.Summary(rows), good ? Look.Ok : Look.Error);
        }
        catch (OperationCanceledException) { Say(L.T("Zatrzymano sprawdzanie.")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Say(ex.Message, Look.Error); }
        finally
        {
            _cts = null;
            _run.Content = L.T("Sprawdź ponownie");
            _bar.IsVisible = false;
            cts.Dispose();
        }
    }

    void Say(string text, IBrush? color = null)
    {
        _status.Text = text;
        _status.Foreground = color ?? Look.TextColor;
    }

    void ShowResult(List<ChecksumRow> rows)
    {
        // Pliki spoza listy tylko na życzenie: w Pobranych byłoby ich mnóstwo i nic by nie znaczyły.
        _filter = null;
        _view = new DataGridCollectionView(rows) { Filter = o => _filter is { } only ? ((ChecksumRow)o).State == only : ((ChecksumRow)o).State != ChecksumState.Unlisted };
        _grid.ItemsSource = _view;
        _sort.Set(_stateCol, descending: false);
        _grid.SelectedItem = null;

        _filters.Children.Clear();
        var buttons = new List<ToggleButton>();
        void Filter(string label, ChecksumState? state, int count)
        {
            if (count == 0 && state != null) return;
            var b = new ToggleButton { Content = $"{label} ({count:N0})", Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(10, 4), IsChecked = state == null };
            b.Click += (_, _) =>
            {
                foreach (var other in buttons) other.IsChecked = other == b;
                _filter = state;
                _view?.Refresh();
            };
            buttons.Add(b);
            _filters.Children.Add(b);
        }
        int Count(ChecksumState s) => rows.Count(r => r.State == s);
        Filter(L.T("Z listy"), null, rows.Count - Count(ChecksumState.Unlisted));
        Filter(L.T("Zmienione"), ChecksumState.Different, Count(ChecksumState.Different));
        Filter(L.T("Nie do odczytania"), ChecksumState.Error, Count(ChecksumState.Error));
        Filter(L.T("Brakujące"), ChecksumState.Missing, Count(ChecksumState.Missing));
        Filter(L.T("Zgodne"), ChecksumState.Ok, Count(ChecksumState.Ok));
        Filter(L.T("Poza listą"), ChecksumState.Unlisted, Count(ChecksumState.Unlisted));
    }

    void ShowRowMenu(ChecksumRow row)
    {
        var cm = new ContextMenu();
        var show = new MenuItem { Header = L.T("Pokaż w folderze"), IsEnabled = row.State != ChecksumState.Missing };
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
