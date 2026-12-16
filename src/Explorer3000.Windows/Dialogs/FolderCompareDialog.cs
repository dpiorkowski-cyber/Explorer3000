using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Explorer3000.Services;
using Button = System.Windows.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Explorer3000.Dialogs;

/// <summary>
/// Porównanie dwóch folderów (albo dwóch plików): co jest tylko po lewej, tylko po prawej, co się różni.
/// Skanowanie w tle z postępem i „Zatrzymaj”. Dwuklik pokazuje element w Explorer3000. Nie blokuje pracy.
/// </summary>
public sealed class FolderCompareDialog : DialogBase
{
    static readonly Brush LeftBrush = new SolidColorBrush(Color.FromRgb(0x3F, 0x8F, 0xD8));
    static readonly Brush RightBrush = new SolidColorBrush(Color.FromRgb(0x12, 0x90, 0x7F));
    static readonly Brush DiffBrush = new SolidColorBrush(Color.FromRgb(0xD9, 0x82, 0x2B));

    readonly string _left;
    readonly string _right;
    readonly bool _files;
    readonly DataGrid _grid;
    readonly DataGridColumn _pathCol;
    readonly WrapPanel _filters = new() { Margin = new Thickness(20, 10, 20, 0) };
    readonly CheckBox _deep;
    readonly ProgressBar _bar = new() { Height = 4, Margin = new Thickness(20, 10, 20, 0), IsIndeterminate = true };
    readonly TextBlock _status;
    readonly Button _run;
    FolderCompare.Filter _filter = FolderCompare.Filter.Differences;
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
        new FolderCompareDialog(left, right).Show();
    }

    FolderCompareDialog(string left, string right) : base(File.Exists(left) ? L.T("Porównaj pliki") : L.T("Porównaj foldery"), 1120)
    {
        _left = left;
        _right = right;
        _files = File.Exists(left) && File.Exists(right);
        Height = 660;
        MinHeight = 320;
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
            Visibility = _files ? Visibility.Collapsed : Visibility.Visible,
        };
        _deep.Click += (_, _) => Start();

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
            RowHeight = 26,
            EnableRowVirtualization = true,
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
            t.Setters.Add(new Setter(TextBlock.ForegroundProperty, brush));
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
        _grid.Columns.Add(_pathCol);
        _grid.Columns.Add(Col(L.T("Stan"), nameof(CompareRow.StateText), nameof(CompareRow.Order), new DataGridLength(140), state));
        _grid.Columns.Add(Col(L.T("Lewa: rozmiar"), nameof(CompareRow.LeftSizeText), nameof(CompareRow.LeftBytes), new DataGridLength(105), rightAlign));
        _grid.Columns.Add(Col(L.T("Lewa: data"), nameof(CompareRow.LeftModifiedText), nameof(CompareRow.LeftSort), new DataGridLength(145), plain));
        _grid.Columns.Add(Col(L.T("Prawa: rozmiar"), nameof(CompareRow.RightSizeText), nameof(CompareRow.RightBytes), new DataGridLength(105), rightAlign));
        _grid.Columns.Add(Col(L.T("Prawa: data"), nameof(CompareRow.RightModifiedText), nameof(CompareRow.RightSort), new DataGridLength(145), plain));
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

        var hint = Label(L.T("Kliknij nagłówek, żeby posortować. Dwuklik pokazuje element w Explorer3000, prawy klik: więcej opcji."), secondary: true, size: 12);
        hint.Margin = new Thickness(20, 4, 20, 0);

        _status = Label("", secondary: true, size: 12);
        _status.VerticalAlignment = VerticalAlignment.Center;
        _status.TextTrimming = TextTrimming.CharacterEllipsis;
        _status.TextWrapping = TextWrapping.NoWrap;
        _run = new Button { Content = L.T("Zatrzymaj"), MinWidth = 110, Margin = new Thickness(12, 0, 8, 0) };
        _run.Click += (_, _) =>
        {
            if (_cts != null) _cts.Cancel();
            else Start();
        };
        var close = new Button { Content = L.T("Zamknij"), MinWidth = 100, IsCancel = true };
        close.Click += (_, _) => Close();

        var footer = new DockPanel { Margin = new Thickness(20, 10, 20, 16), LastChildFill = true };
        DockPanel.SetDock(close, Dock.Right);
        DockPanel.SetDock(_run, Dock.Right);
        footer.Children.Add(close);
        footer.Children.Add(_run);
        footer.Children.Add(_status);

        var top = new StackPanel();
        top.Children.Add(header);
        top.Children.Add(_deep);
        top.Children.Add(_bar);
        top.Children.Add(_filters);
        var bottom = new StackPanel();
        bottom.Children.Add(hint);
        bottom.Children.Add(footer);

        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(top);
        root.Children.Add(bottom);
        root.Children.Add(_grid);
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
        _deep.IsEnabled = false;
        _bar.Visibility = Visibility.Visible;
        _bar.IsIndeterminate = true;
        _status.Text = L.T("Porównuję…");
        bool deep = _deep.IsChecked == true;
        var progress = new Progress<CompareProgress>(p =>
        {
            if (cts.IsCancellationRequested) return;
            if (p.BytesTotal > 0)
            {
                _bar.IsIndeterminate = false;
                _bar.Maximum = p.BytesTotal;
                _bar.Value = p.BytesDone;
                _status.Text = L.T($"Porównuję zawartość: {p.Current} ({Fmt.Size(p.BytesDone)} z {Fmt.Size(p.BytesTotal)})");
            }
            else
            {
                _bar.IsIndeterminate = true;
                _status.Text = $"Sprawdzono {p.Items:N0} {Fmt.Items(p.Items)} · {p.Current}";
            }
        });
        try
        {
            var result = await Task.Run(() => FolderCompare.Compare(_left, _right, deep, progress, cts.Token));
            if (cts.IsCancellationRequested) return;
            ShowResult(result);
            _status.Text = FolderCompare.Summary(result);
            _status.ToolTip = result.Errors.Count == 0 ? null : string.Join("\n", result.Errors.Take(30));
        }
        catch (OperationCanceledException)
        {
            if (_cts == cts) _status.Text = L.T("Zatrzymano porównanie.");
        }
        catch (Exception ex)
        {
            if (_cts == cts) _status.Text = L.T($"Nie udało się porównać: {ex.Message}");
        }
        finally
        {
            if (_cts == cts)
            {
                _cts = null;
                _run.Content = L.T("Porównaj ponownie");
                _deep.IsEnabled = true;
                _bar.Visibility = Visibility.Collapsed;
            }
            cts.Dispose();
        }
    }

    void ShowResult(CompareResult result)
    {
        var rows = result.Rows;
        // Dwa pliki: jedyny wiersz zawsze widoczny.
        if (result.AreFiles) _filter = FolderCompare.Filter.All;
        _view = new ListCollectionView(rows) { Filter = o => FolderCompare.Matches((CompareRow)o, _filter) };
        _grid.ItemsSource = _view;
        // Sortowanie po podpięciu: DataGrid czyści je przy zmianie źródła. Domyślnie kolejność drzewa.
        _view.SortDescriptions.Add(new SortDescription(nameof(CompareRow.Index), ListSortDirection.Ascending));
        foreach (var col in _grid.Columns) col.SortDirection = null;
        _pathCol.SortDirection = ListSortDirection.Ascending;

        _filters.Children.Clear();
        _filters.Visibility = result.AreFiles ? Visibility.Collapsed : Visibility.Visible;
        var buttons = new List<ToggleButton>();
        foreach (var (filter, label) in FolderCompare.Filters)
        {
            int n = FolderCompare.Count(rows, filter);
            var b = new ToggleButton
            {
                Content = $"{label} ({n:N0})",
                Margin = new Thickness(0, 0, 6, 6),
                Padding = new Thickness(10, 4, 10, 4),
                IsChecked = filter == _filter,
            };
            b.Click += (_, _) =>
            {
                foreach (var other in buttons) other.IsChecked = other == b;
                _filter = filter;
                _view?.Refresh();
            };
            buttons.Add(b);
            _filters.Children.Add(b);
        }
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
        Add(L.T("Pokaż po lewej"), () => MainWindow.Reveal(row.LeftPath), row.State != CompareState.OnlyRight);
        Add(L.T("Pokaż po prawej"), () => MainWindow.Reveal(row.RightPath), row.State != CompareState.OnlyLeft);
        cm.Items.Add(new Separator());
        Add(L.T("Kopiuj ścieżkę"), () =>
        {
            try { Clipboard.SetText(row.MainPath); } catch { }
        });
        cm.IsOpen = true;
    }
}
