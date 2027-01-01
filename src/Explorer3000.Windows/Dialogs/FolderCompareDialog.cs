using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Explorer3000.Controls;
using Explorer3000.Services;
using Button = System.Windows.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Explorer3000.Dialogs;

/// <summary>
/// Porównanie dwóch folderów: co jest tylko po lewej, tylko po prawej, co się różni. Liczby są na przyciskach nad listą,
/// a postęp i wynik bez wierszy („takie same”) stoją w miejscu listy. Skanowanie w tle z „Zatrzymaj”. Dwuklik pokazuje
/// element w Explorer3000. Nie blokuje pracy. Dwa pliki ma <see cref="FileCompareDialog"/>. Linux: <c>FolderCompareWindow</c>.
/// </summary>
public sealed class FolderCompareDialog : DialogBase
{
    static readonly Brush LeftBrush = Look.CompareLeft;
    static readonly Brush RightBrush = Look.CompareRight;
    static readonly Brush DiffBrush = Look.CompareDifferent;

    readonly string _left;
    readonly string _right;
    readonly DataGrid _grid;
    readonly DataGridColumn _pathCol;
    readonly FilterBar<FolderCompare.Filter> _filters = new(FolderCompare.Filters, FolderCompare.Filter.OnlyLeft, FolderCompare.Filter.OnlyRight) { Margin = new Thickness(20, 10, 14, 0) };
    readonly CheckBox _deep;
    /// <summary>W miejscu listy, dopóki nie ma w niej wierszy: postęp, „takie same”, błąd.</summary>
    readonly WorkState _work = new();
    readonly Slot _workSlot;
    readonly TextBlock _remarks = Pieces.Line("", 12, muted: true);
    readonly Slot _errorsSlot;
    IReadOnlyList<string> _errors = [];
    readonly Button _run = Steady.Captions(new Button { Content = L.T("Zatrzymaj"), Margin = new Thickness(12, 0, 8, 0) }, L.T("Zatrzymaj"), L.T("Porównaj ponownie"));
    ICollectionView? _view;
    CancellationTokenSource? _cts;

    /// <summary>Otwiera okno porównania i od razu porównuje.</summary>
    public static void Open(string left, string right)
    {
        if (RemotePath.IsRemote(left) || RemotePath.IsRemote(right))
        {
            App.Ops.Warn(L.T("Porównywanie działa na razie tylko dla folderów na dysku lub w sieci Windows, nie na serwerach SFTP."));
            return;
        }
        if (File.Exists(left) && File.Exists(right)) new FileCompareDialog(left, right).Show();
        else new FolderCompareDialog(left, right).Show();
    }

    FolderCompareDialog(string left, string right) : base(L.T("Porównaj foldery"), 1360)
    {
        _left = left;
        _right = right;
        Height = 660;
        MinWidth = 1100;
        MinHeight = 420;
        ResizeMode = ResizeMode.CanResize;
        ShowInTaskbar = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        // Nagłówek: obie ścieżki.
        var header = new Grid { Margin = new Thickness(20, 6, 20, 0) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.RowDefinitions.Add(new RowDefinition());
        header.RowDefinitions.Add(new RowDefinition());
        void PathRow(int row, string label, string path, Brush brush)
        {
            var l = Label(label, size: 13);
            l.Foreground = brush;
            l.FontWeight = FontWeights.SemiBold;
            l.Margin = new Thickness(0, 2, 12, 2);
            var p = new TextBox
            {
                Text = path,
                ToolTip = path,
                IsReadOnly = true,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Padding = new Thickness(0),
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center,
            };
            p.SetResourceReference(TextBox.ForegroundProperty, "TextFillColorPrimaryBrush");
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
        _deep.Click += (_, _) => Start();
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
            CanUserAddRows = false,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            GridLinesVisibility = DataGridGridLinesVisibility.None,
            SelectionMode = DataGridSelectionMode.Single,
            RowHeight = 28,
            EnableRowVirtualization = true,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Visible, // pasek, który pojawia się z wynikami, zwężał kolumny
            Margin = new Thickness(20, 4, 20, 0),
        };
        VirtualizingPanel.SetIsVirtualizing(_grid, true);
        VirtualizingPanel.SetVirtualizationMode(_grid, VirtualizationMode.Recycling);
        // Wspólne style wierszy i komórek list, jeśli są w App.xaml (bez nich zostaje styl z motywu WPF-UI).
        if (TryFindResource("E3GridRowStyle") is Style rowStyle) _grid.RowStyle = rowStyle;
        if (TryFindResource("E3GridCellStyle") is Style cellStyle) _grid.CellStyle = cellStyle;

        var plain = TextStyle(HorizontalAlignment.Left);
        var rightAlign = TextStyle(HorizontalAlignment.Right);
        rightAlign.Setters.Add(new Setter(TextBlock.MarginProperty, new Thickness(0, 0, 14, 0)));
        var state = TextStyle(HorizontalAlignment.Left);
        state.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.SemiBold));
        foreach (var (s, brush) in new[] { (CompareState.OnlyLeft, LeftBrush), (CompareState.OnlyRight, RightBrush), (CompareState.Different, DiffBrush) })
        {
            var t = new DataTrigger { Binding = new Binding(nameof(CompareRow.State)), Value = s };
            t.Setters.Add(Look.Setter(TextBlock.ForegroundProperty, brush));
            state.Triggers.Add(t);
        }

        DataGridTextColumn Col(string header, string binding, string sort, DataGridLength width, Style style) => new()
        {
            Header = header,
            Binding = new Binding(binding),
            SortMemberPath = sort,
            Width = width,
            ElementStyle = style,
        };
        _pathCol = Col(L.T("Ścieżka"), nameof(CompareRow.PathText), nameof(CompareRow.Index), new DataGridLength(1, DataGridLengthUnitType.Star), plain);
        _pathCol.MinWidth = 200;
        _grid.Columns.Add(_pathCol);
        _grid.Columns.Add(Col(L.T("Stan"), nameof(CompareRow.StateText), nameof(CompareRow.Order), new DataGridLength(145), state));
        _grid.Columns.Add(Col(L.T("Lewa: rozmiar"), nameof(CompareRow.LeftSizeText), nameof(CompareRow.LeftBytes), new DataGridLength(170), rightAlign));
        _grid.Columns.Add(Col(L.T("Lewa: data"), nameof(CompareRow.LeftModifiedText), nameof(CompareRow.LeftSort), new DataGridLength(180), plain));
        _grid.Columns.Add(Col(L.T("Prawa: rozmiar"), nameof(CompareRow.RightSizeText), nameof(CompareRow.RightBytes), new DataGridLength(170), rightAlign));
        _grid.Columns.Add(Col(L.T("Prawa: data"), nameof(CompareRow.RightModifiedText), nameof(CompareRow.RightSort), new DataGridLength(180), plain));
        var headerTemplate = (DataTemplate)Application.Current.FindResource("SortHeaderTemplate");
        foreach (var col in _grid.Columns) col.HeaderTemplate = headerTemplate;

        _grid.LoadingRow += (_, e) => e.Row.ToolTip = (e.Row.Item as CompareRow)?.Tooltip;
        _grid.MouseDoubleClick += (_, e) =>
        {
            if (RowAt(e.OriginalSource) is { } row) MainWindow.Reveal(row.MainPath);
        };
        _grid.PreviewMouseRightButtonDown += (_, e) =>
        {
            if (RowAt(e.OriginalSource) is { } row) _grid.SelectedItem = row;
        };
        _grid.MouseRightButtonUp += (_, e) =>
        {
            if (RowAt(e.OriginalSource) is not { } row) return;
            e.Handled = true;
            ShowRowMenu(row);
        };

        _run.Click += (_, _) =>
        {
            if (_cts != null) _cts.Cancel();
            else Start();
        };
        var close = new Button { Content = L.T("Zamknij"), MinWidth = 90, IsCancel = true };
        close.Click += (_, _) => Close();

        var footer = new DockPanel { Margin = new Thickness(20, 10, 20, 16), LastChildFill = true };
        DockPanel.SetDock(close, Dock.Right);
        DockPanel.SetDock(_run, Dock.Right);
        footer.Children.Add(close);
        footer.Children.Add(_run);
        // Po lewej to, czego z listy nie widać; bez tego podpowiedź, co da się zrobić z wierszem.
        var errors = Pieces.Small(L.T("Pokaż błędy"));
        errors.Click += (_, _) => ShowErrors(_errors);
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
        root.Children.Add(new Grid { Children = { _grid, _workSlot } });
        SetBody(root);

        Loaded += (_, _) => Start();
        Closed += (_, _) => _cts?.Cancel();
    }

    static Style TextStyle(HorizontalAlignment align)
    {
        var s = new Style(typeof(TextBlock));
        s.Setters.Add(new Setter(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center));
        s.Setters.Add(new Setter(TextBlock.HorizontalAlignmentProperty, align));
        s.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        return s;
    }

    static CompareRow? RowAt(object source) =>
        source is DependencyObject src ? Services.Visuals.FindAncestor<DataGridRow>(src)?.Item as CompareRow : null;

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

    void ShowErrors(IReadOnlyList<string> errors) => MessageBox.Show(this,
        L.T("Tych elementów nie udało się odczytać, więc nie wiadomo, czy są takie same:") + "\n\n" + string.Join("\n", errors.Take(200).Select(SystemMessages.Explain))
        + (errors.Count > 200 ? "\n" + L.T($"i {errors.Count - 200:N0} więcej") : ""),
        Title, MessageBoxButton.OK, MessageBoxImage.Information);

    void ShowResult(CompareResult result)
    {
        var rows = result.Rows;
        _view = new ListCollectionView(rows) { Filter = o => FolderCompare.Matches((CompareRow)o, _filters.Selected) };
        _filters.SetCounts(f => FolderCompare.Count(rows, f), f => FolderCompare.Bytes(rows, f));
        _view.Refresh(); // wybrany przycisk mógł się zmienić razem z liczbami
        _grid.ItemsSource = _view;
        // Sortowanie po podpięciu: DataGrid czyści je przy zmianie źródła. Domyślnie kolejność drzewa.
        _view.SortDescriptions.Add(new SortDescription(nameof(CompareRow.Index), ListSortDirection.Ascending));
        foreach (var col in _grid.Columns) col.SortDirection = null;
        _pathCol.SortDirection = ListSortDirection.Ascending;
        _grid.SelectedItem = null;
        ShowWork();
    }

    void ShowWork() => _workSlot.Shown = _view is not { IsEmpty: false };

    void ShowRemarks(string text)
    {
        bool failed = _errors.Count > 0;
        _errorsSlot.Shown = failed;
        _remarks.Text = text.Length > 0 ? text : L.T("Kliknij nagłówek, żeby posortować. Dwuklik pokazuje element w Explorer3000, prawy klik: więcej opcji."); // układ: jeden wiersz, dłuższy tekst się skraca
        if (failed) _remarks.Foreground = Look.Warning;
        else _remarks.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
    }

    void ShowRowMenu(CompareRow row)
    {
        var cm = new ContextMenu { PlacementTarget = _grid, Placement = PlacementMode.MousePoint };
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
        Add(L.T("Kopiuj ścieżkę"), () =>
        {
            try { Clipboard.SetText(row.MainPath); } catch { }
        });
        cm.IsOpen = true;
    }
}
