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
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Porównanie dwóch folderów (albo dwóch plików): co jest tylko po lewej, tylko po prawej, co się różni.
/// Skanowanie w tle z postępem i „Zatrzymaj”. Dwuklik pokazuje element w Explorer3000. Nie blokuje pracy.
/// </summary>
public sealed class FolderCompareWindow : Window
{
    static readonly IBrush LeftBrush = Look.CompareLeft;
    static readonly IBrush RightBrush = Look.CompareRight;
    static readonly IBrush DiffBrush = Look.CompareDifferent;
    static readonly IValueConverter StateBrush = new FuncValueConverter<CompareState, IBrush?>(s => s switch
    {
        CompareState.OnlyLeft => LeftBrush,
        CompareState.OnlyRight => RightBrush,
        CompareState.Different => DiffBrush,
        _ => null,
    });

    readonly string _left;
    readonly string _right;
    readonly bool _files;
    readonly DataGrid _grid;
    readonly GridSort _sort;
    readonly DataGridColumn _pathCol;
    readonly WrapPanel _filters = new() { Margin = new Thickness(20, 10, 20, 0) };
    readonly CheckBox _deep;
    readonly ProgressBar _bar = new() { Height = 4, MinHeight = 4, Margin = new Thickness(20, 10, 20, 0), IsIndeterminate = true };
    readonly TextBlock _status = Look.Text("", 12, muted: true);
    readonly Button _run;
    FolderCompare.Filter _filter = FolderCompare.Filter.Differences;
    DataGridCollectionView? _view;
    CancellationTokenSource? _cts;

    /// <summary>Otwiera okno porównania i od razu porównuje.</summary>
    public static void Open(string left, string right) => new FolderCompareWindow(left, right).Show();

    FolderCompareWindow(string left, string right)
    {
        _left = left;
        _right = right;
        _files = File.Exists(left) && File.Exists(right);
        Title = _files ? L.T("Porównaj pliki") : L.T("Porównaj foldery");
        Width = 1240;
        Height = 660;
        MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        // Nagłówek: obie ścieżki.
        var header = new Grid { Margin = new Thickness(20, 14, 20, 0), ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowDefinitions = new RowDefinitions("Auto,Auto") };
        void PathRow(int row, string label, string path, IBrush brush)
        {
            var l = Look.Text(label, 13, bold: true);
            l.Foreground = brush;
            l.Margin = new Thickness(0, 2, 12, 2);
            var p = new TextBox
            {
                Text = path,
                IsReadOnly = true,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Padding = new Thickness(0),
                MinHeight = 0,
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center,
            };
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
            IsVisible = !_files,
        };
        _deep.IsCheckedChanged += (_, _) =>
        {
            if (_deep.IsEnabled) Start();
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
            DataGridColumn col = right
                ? new DataGridTemplateColumn
                {
                    CellTemplate = new FuncDataTemplate<CompareRow>((_, _) =>
                    {
                        var t = new TextBlock { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 14, 0) };
                        t.Bind(TextBlock.TextProperty, new Binding(binding));
                        return t;
                    }, supportsRecycling: true),
                }
                : new DataGridTextColumn { Binding = new Binding(binding) };
            col.Width = width;
            _sort.Add(col, header, sort, desc);
            _grid.Columns.Add(col);
            return col;
        }

        _pathCol = Col(L.T("Ścieżka"), nameof(CompareRow.PathText), nameof(CompareRow.Index), new DataGridLength(1, DataGridLengthUnitType.Star));
        var state = new DataGridTemplateColumn
        {
            Width = new DataGridLength(150),
            CellTemplate = new FuncDataTemplate<CompareRow>((_, _) =>
            {
                var t = new TextBlock { FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0) };
                t.Bind(TextBlock.TextProperty, new Binding(nameof(CompareRow.StateText)));
                t.Bind(TextBlock.ForegroundProperty, new Binding(nameof(CompareRow.State)) { Converter = StateBrush });
                return t;
            }, supportsRecycling: true),
        };
        _sort.Add(state, L.T("Stan"), nameof(CompareRow.Order));
        _grid.Columns.Add(state);
        Col(L.T("Lewa: rozmiar"), nameof(CompareRow.LeftSizeText), nameof(CompareRow.LeftBytes), new DataGridLength(150), right: true, desc: true);
        Col(L.T("Lewa: data"), nameof(CompareRow.LeftModifiedText), nameof(CompareRow.LeftSort), new DataGridLength(185), desc: true);
        Col(L.T("Prawa: rozmiar"), nameof(CompareRow.RightSizeText), nameof(CompareRow.RightBytes), new DataGridLength(150), right: true, desc: true);
        Col(L.T("Prawa: data"), nameof(CompareRow.RightModifiedText), nameof(CompareRow.RightSort), new DataGridLength(185), desc: true);

        _grid.LoadingRow += (_, e) => ToolTip.SetTip(e.Row, (e.Row.DataContext as CompareRow)?.Tooltip);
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

        _run = new Button { Content = L.T("Zatrzymaj"), MinWidth = 110, HorizontalContentAlignment = HorizontalAlignment.Center, Margin = new Thickness(12, 0, 8, 0) };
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
        _status.VerticalAlignment = VerticalAlignment.Center;
        _status.TextWrapping = TextWrapping.NoWrap;
        _status.TextTrimming = TextTrimming.CharacterEllipsis;
        footer.Children.Add(_status);

        var hint = Look.Text(L.T("Kliknij nagłówek, żeby posortować. Dwuklik pokazuje element w Explorer3000, prawy klik: więcej opcji."), 12, muted: true);
        hint.Margin = new Thickness(20, 4, 20, 0);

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
        _deep.IsEnabled = false;
        _bar.IsVisible = true;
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
                _status.Text = L.T($"Sprawdzono {p.Items:N0} {Fmt.Items(p.Items)}") + " · " + p.Current;
            }
        });
        try
        {
            var result = await Task.Run(() => FolderCompare.Compare(_left, _right, deep, progress, cts.Token));
            if (cts.IsCancellationRequested) return;
            ShowResult(result);
            _status.Text = FolderCompare.Summary(result);
            ToolTip.SetTip(_status, result.Errors.Count == 0 ? null : string.Join("\n", result.Errors.Take(30)));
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
                _bar.IsVisible = false;
            }
            cts.Dispose();
        }
    }

    void ShowResult(CompareResult result)
    {
        var rows = result.Rows;
        // Dwa pliki: jedyny wiersz zawsze widoczny.
        if (result.AreFiles) _filter = FolderCompare.Filter.All;
        _view = new DataGridCollectionView(rows) { Filter = o => FolderCompare.Matches((CompareRow)o, _filter) };
        _grid.ItemsSource = _view;
        _sort.Set(_pathCol, descending: false, markOnly: true); // wiersze już ułożone w kolejności drzewa

        _filters.Children.Clear();
        _filters.IsVisible = !result.AreFiles;
        var buttons = new List<ToggleButton>();
        foreach (var (filter, label) in FolderCompare.Filters)
        {
            int n = FolderCompare.Count(rows, filter);
            var b = new ToggleButton { Content = $"{label} ({n:N0})", Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(10, 4), IsChecked = filter == _filter };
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
        var cm = new ContextMenu();
        void Add(string header, Action action, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }
        Add(L.T("Pokaż po lewej"), () => MainWindow.Reveal(row.LeftPath), row.State != CompareState.OnlyRight);
        Add(L.T("Pokaż po prawej"), () => MainWindow.Reveal(row.RightPath), row.State != CompareState.OnlyLeft);
        cm.Items.Add(new Separator());
        Add(L.T("Kopiuj ścieżkę"), async () =>
        {
            if (Clipboard is { } clip) await clip.SetTextAsync(row.MainPath);
        });
        cm.Open(_grid);
    }
}
