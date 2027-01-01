using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Porównanie dwóch folderów: co jest tylko po lewej, tylko po prawej, co się różni. Liczby są na przyciskach nad listą,
/// a postęp i wynik bez wierszy („takie same”) stoją w miejscu listy. Skanowanie w tle z „Zatrzymaj”. Dwuklik pokazuje
/// element w Explorer3000. Nie blokuje pracy. Dwa pliki ma <see cref="FileCompareWindow"/>.
/// </summary>
public sealed class FolderCompareWindow : Window
{
    static readonly IBrush LeftBrush = Look.CompareLeft;
    static readonly IBrush RightBrush = Look.CompareRight;
    static readonly IBrush DiffBrush = Look.CompareDifferent;
    static IBrush BrushOf(CompareState state) => state switch
    {
        CompareState.OnlyLeft => LeftBrush,
        CompareState.OnlyRight => RightBrush,
        CompareState.Different => DiffBrush,
        _ => Look.TextColor,
    };

    readonly string _left;
    readonly string _right;
    readonly DataGrid _grid;
    readonly GridSort _sort;
    readonly DataGridColumn _pathCol;
    readonly FilterBar<FolderCompare.Filter> _filters = new(FolderCompare.Filters, FolderCompare.Filter.OnlyLeft, FolderCompare.Filter.OnlyRight) { Margin = new Thickness(20, 10, 14, 0) };
    readonly CheckBox _deep;
    /// <summary>W miejscu listy, dopóki nie ma w niej wierszy: postęp, „takie same”, błąd.</summary>
    readonly WorkState _work = new();
    readonly Slot _workSlot;
    readonly TextBlock _remarks = Pieces.Line("", 12, muted: true);
    readonly Slot _errorsSlot;
    IReadOnlyList<string> _errors = [];
    readonly Button _run = Steady.Captions(new Button { Margin = new Thickness(12, 0, 8, 0) }, L.T("Zatrzymaj"), L.T("Porównaj ponownie"));
    DataGridCollectionView? _view;
    CancellationTokenSource? _cts;

    /// <summary>Otwiera okno porównania i od razu porównuje.</summary>
    public static void Open(string left, string right)
    {
        if (File.Exists(left) && File.Exists(right)) new FileCompareWindow(left, right).Show();
        else new FolderCompareWindow(left, right).Show();
    }

    FolderCompareWindow(string left, string right)
    {
        _left = left;
        _right = right;
        Title = L.T("Porównaj foldery");
        Width = 1360;
        Height = 660;
        MinWidth = 1100;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        // Nagłówek: obie ścieżki.
        var header = new Grid { Margin = new Thickness(20, 14, 20, 0), ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowDefinitions = new RowDefinitions("Auto,Auto") };
        void PathRow(int row, string label, string path, IBrush brush)
        {
            var l = Look.Text(label, 13, bold: true);
            l.Foreground = brush;
            l.Margin = new Thickness(0, 2, 12, 2);
            var p = Steady.Line(new SelectableTextBlock { Text = PathUtil.Printable(path), FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
            Grid.SetRow(l, row);
            Grid.SetRow(p, row);
            Grid.SetColumn(p, 1);
            header.Children.Add(l);
            header.Children.Add(p);
        }
        PathRow(0, L.T("Lewa:"), left, LeftBrush);
        PathRow(1, L.T("Prawa:"), right, RightBrush);

        _deep = new CheckBox
        {
            Content = L.T("Porównuj zawartość plików o tym samym rozmiarze i innej dacie (wolniej)"),
            Margin = new Thickness(20, 8, 20, 0),
        };
        _deep.IsCheckedChanged += (_, _) => Start();
        _filters.Changed += () =>
        {
            _view?.Refresh();
            ShowWork();
        };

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

        DataGridColumn Col(string header, string binding, string sort, DataGridLength width, bool right = false, bool desc = false)
        {
            var col = GridCells.Text(binding, width, right, path: true);
            _sort.Add(col, header, sort, desc);
            _grid.Columns.Add(col);
            return col;
        }

        _pathCol = Col(L.T("Ścieżka"), nameof(CompareRow.PathText), nameof(CompareRow.Index), new DataGridLength(1, DataGridLengthUnitType.Star));
        _pathCol.MinWidth = 200;
        var state = GridCells.Text(nameof(CompareRow.StateText), new DataGridLength(145), more: t =>
        {
            t.FontWeight = FontWeight.SemiBold;
            GridCells.Colored(t, nameof(CompareRow.State), s => s is CompareState state ? BrushOf(state) : Look.TextColor);
        });
        _sort.Add(state, L.T("Stan"), nameof(CompareRow.Order));
        _grid.Columns.Add(state);
        Col(L.T("Lewa: rozmiar"), nameof(CompareRow.LeftSizeText), nameof(CompareRow.LeftBytes), new DataGridLength(170), right: true, desc: true);
        Col(L.T("Lewa: data"), nameof(CompareRow.LeftModifiedText), nameof(CompareRow.LeftSort), new DataGridLength(180), desc: true);
        Col(L.T("Prawa: rozmiar"), nameof(CompareRow.RightSizeText), nameof(CompareRow.RightBytes), new DataGridLength(170), right: true, desc: true);
        Col(L.T("Prawa: data"), nameof(CompareRow.RightModifiedText), nameof(CompareRow.RightSort), new DataGridLength(180), desc: true);

        GridCells.RowTips(_grid, r => (r as CompareRow)?.Tooltip);
        _grid.DoubleTapped += (_, _) =>
        {
            if (_grid.SelectedItem is CompareRow row) MainWindow.Reveal(row.MainPath);
        };
        _grid.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (!e.GetCurrentPoint(_grid).Properties.IsRightButtonPressed) return;
            if ((e.Source as Visual)?.FindAncestorOfType<DataGridRow>(includeSelf: true)?.DataContext is not CompareRow row) return;
            _grid.SelectedItem = row;
            e.Handled = true;
            ShowRowMenu(row);
        }, RoutingStrategies.Tunnel);

        _run.Click += (_, _) =>
        {
            if (_cts != null) _cts.Cancel();
            else Start();
        };
        var close = new Button { Content = L.T("Zamknij"), MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center, IsCancel = true };
        close.Click += (_, _) => Close();
        var footer = new DockPanel { Margin = new Thickness(20, 10, 20, 16) };
        DockPanel.SetDock(close, Dock.Right);
        DockPanel.SetDock(_run, Dock.Right);
        footer.Children.Add(close);
        footer.Children.Add(_run);
        // Po lewej to, czego z listy nie widać; bez tego podpowiedź, co da się zrobić z wierszem.
        var errors = Look.Button(L.T("Pokaż błędy"), () => ShowErrors(_errors));
        _errorsSlot = new Slot(errors);
        DockPanel.SetDock(_errorsSlot, Dock.Right);
        footer.Children.Add(_errorsSlot);
        _remarks.VerticalAlignment = VerticalAlignment.Center;
        _remarks.Margin = new Thickness(0, 0, 12, 0);
        footer.Children.Add(_remarks);
        ShowRemarks("");

        var top = new StackPanel();
        top.Children.Add(header);
        top.Children.Add(_deep);
        top.Children.Add(_filters);

        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(top);
        root.Children.Add(footer);
        // Pod nagłówkiem kolumn, w miejscu pierwszych wierszy.
        _workSlot = new Slot(_work, shown: true) { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(20, 44, 20, 0) };
        root.Children.Add(new Panel { Children = { _grid, _workSlot } });
        Content = root;

        Opened += (_, _) => Start();
        Closed += (_, _) => _cts?.Cancel();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
        };
    }

    /// <summary>Porównuje od nowa (na starcie, po zmianie opcji i z przycisku „Porównaj ponownie”).</summary>
    async void Start()
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        _run.Content = L.T("Zatrzymaj");
        _grid.ItemsSource = _view = null; // poprzedni wynik nie ma udawać nowego
        _filters.Clear();
        ShowRemarks("");
        _errors = [];
        _work.Progress(L.T("Porównuję…"));
        ShowWork();
        bool deep = _deep.IsChecked == true;
        var progress = new Progress<CompareProgress>(p =>
        {
            if (_cts != cts || cts.IsCancellationRequested) return;
            if (p.BytesTotal > 0) _work.Progress(L.T($"Porównuję zawartość: {Fmt.Size(p.BytesDone)} z {Fmt.Size(p.BytesTotal)}"), p.Current, (double)p.BytesDone / p.BytesTotal);
            else _work.Progress(L.T($"Sprawdzono {p.Items:N0} {Fmt.Items(p.Items)}"), p.Current);
        });
        try
        {
            var result = await Task.Run(() => FolderCompare.Compare(_left, _right, deep, progress, cts.Token));
            cts.Token.ThrowIfCancellationRequested();
            _errors = result.Errors;
            var text = FolderCompare.Verdict(result);
            if (result.Errors.Count > 0) _work.Warn(text);
            else if (result.Identical) _work.Ok(text);
            else _work.Info(text);
            ShowRemarks(FolderCompare.Remarks(result));
            ShowResult(result);
        }
        catch (OperationCanceledException)
        {
            if (_cts == cts) _work.Info(L.T("Zatrzymano porównanie, więc wyników nie ma. „Porównaj ponownie” zaczyna od początku."));
        }
        catch (Exception ex)
        {
            if (_cts == cts) _work.Error(L.T($"Nie udało się porównać: {ex.Message}"), (L.T("Spróbuj ponownie"), Start));
        }
        finally
        {
            if (_cts == cts)
            {
                _cts = null;
                _run.Content = L.T("Porównaj ponownie");
            }
            cts.Dispose();
        }
    }

    void ShowErrors(IReadOnlyList<string> errors) => _ = Dialogs.Info(this, Title!,
        L.T("Tych elementów nie udało się odczytać, więc nie wiadomo, czy są takie same:") + "\n\n" + string.Join("\n", errors.Take(200).Select(SystemMessages.Explain))
        + (errors.Count > 200 ? "\n" + L.T($"i {errors.Count - 200:N0} więcej") : ""));

    void ShowResult(CompareResult result)
    {
        var rows = result.Rows;
        _view = new DataGridCollectionView(rows) { Filter = o => FolderCompare.Matches((CompareRow)o, _filters.Selected) };
        _filters.SetCounts(f => FolderCompare.Count(rows, f), f => FolderCompare.Bytes(rows, f));
        _view.Refresh(); // wybrany przycisk mógł się zmienić razem z liczbami
        _grid.ItemsSource = _view;
        _grid.SelectedItem = null;
        _sort.Set(_pathCol, descending: false, markOnly: true); // wiersze już ułożone w kolejności drzewa
        ShowWork();
    }

    void ShowWork() => _workSlot.Shown = _view is not { Count: > 0 };

    void ShowRemarks(string text)
    {
        bool failed = _errors.Count > 0;
        _errorsSlot.Shown = failed;
        _remarks.Text = text.Length > 0 ? text : L.T("Kliknij nagłówek, żeby posortować. Dwuklik pokazuje element w Explorer3000, prawy klik: więcej opcji."); // układ: jeden wiersz, dłuższy tekst się skraca
        _remarks.Foreground = failed ? Look.Warning : Look.Muted;
    }

    void ShowRowMenu(CompareRow row)
    {
        var cm = new ContextMenu();
        void Add(string header, Action action, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }
        bool left = row.State != CompareState.OnlyRight, right = row.State != CompareState.OnlyLeft;
        Add(left ? L.T("Pokaż po lewej") : L.T("Pokaż po lewej (tu go nie ma)"), () => MainWindow.Reveal(row.LeftPath), left);
        Add(right ? L.T("Pokaż po prawej") : L.T("Pokaż po prawej (tu go nie ma)"), () => MainWindow.Reveal(row.RightPath), right);
        cm.Items.Add(new Separator());
        Add(L.T("Kopiuj ścieżkę"), async () =>
        {
            if (Clipboard is { } clip) await clip.SetTextAsync(row.MainPath);
        });
        cm.Open(_grid);
    }
}
