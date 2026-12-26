using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Explorer3000.Linux.Services;
using Explorer3000.Services;
using AvPath = Avalonia.Controls.Shapes.Path;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// „Analizuj zajętość”: drzewo folderów z rozmiarami liczonymi w tle i odświeżanymi na żywo. Drzewo to płaska
/// lista z wcięciami (wirtualizacja DataGrid znosi setki tysięcy plików). Dwuklik zagłębia się w folder bez
/// ponownego skanowania, pod spodem największe pliki i typy plików. Nie wchodzi w symlinki ani w inne systemy
/// plików (jak <c>du -x</c>). Każde okno to osobna analiza.
/// </summary>
public sealed class DiskUsageWindow : Window
{
    static readonly IBrush FolderBrush = Look.FolderBrush;
    static readonly IBrush FileBrush = Look.FileBrush;
    static readonly IValueConverter KindGeometry = new FuncValueConverter<DiskRowKind, Geometry>(k => k == DiskRowKind.Folder ? Look.FolderGeo : Look.FileGeo);
    static readonly IValueConverter KindBrush = new FuncValueConverter<DiskRowKind, IBrush>(k => k == DiskRowKind.Folder ? FolderBrush : FileBrush);
    static readonly IValueConverter PendingOpacity = new FuncValueConverter<bool, double>(p => p ? 0.65 : 1.0);
    static readonly IValueConverter GroupStyle = new FuncValueConverter<bool, FontStyle>(g => g ? FontStyle.Italic : FontStyle.Normal);
    // UnsetValue z konwertera nie przywraca dziedziczonego koloru, tylko domyślny (czarny) - na ciemnym tle nazwy
    // były niewidoczne. Zwykły wiersz dostaje więc wprost kolor tekstu z bieżącego motywu.
    static readonly IValueConverter DeniedBrush = new FuncValueConverter<bool, object?>(d => d ? Look.Alert : Look.TextColor);

    readonly DiskUsageScanner _scanner;
    readonly DiskUsageTree _tree;
    readonly DataGrid _grid;
    readonly DataGrid _topGrid;
    readonly DataGrid _extGrid;
    readonly GridSort _topSort;
    readonly GridSort _extSort;
    DataGridCollectionView? _topView, _extView;
    readonly TextBlock _progress = Look.Text("", 13);
    readonly TextBlock _current = Look.Text("", 12, muted: true);
    readonly ProgressBar _busy = new() { IsIndeterminate = true, Height = 3, MinHeight = 3, Margin = new Thickness(0, 4, 0, 0) };
    readonly WrapPanel _crumbs = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    readonly Button _stop;
    readonly Button _report;
    readonly TextBlock _listsNote = Look.Text("", 12, muted: true);
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    int _tick;
    bool _listsBusy, _closed, _started, _filling;
    DiskNode? _crumbsFor;

    /// <summary>Otwiera okno analizy folderu albo dysku i od razu zaczyna skanowanie.</summary>
    public static void ShowFor(string path)
    {
        if (!Directory.Exists(path))
        {
            App.Ops.Warn(L.T($"Folder nie istnieje:\n{path}"));
            return;
        }
        new DiskUsageWindow(path).Show();
    }

    DiskUsageWindow(string path)
    {
        Title = L.T($"Zajętość: {PathUtil.DisplayName(path)}");
        Width = 1240;
        Height = 800;
        MinWidth = 760;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        _scanner = new DiskUsageScanner(path);
        _tree = new DiskUsageTree(_scanner.Root);

        // ---------------- góra: ścieżka (korzeń widoku) i stan skanowania
        _stop = new Button { Content = L.T("Zatrzymaj"), MinWidth = 120, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Center };
        _stop.Click += (_, _) =>
        {
            if (_scanner.IsRunning) _scanner.Cancel();
            else StartScan(_scanner.Root);
        };
        var top = new DockPanel { Margin = new Thickness(20, 12, 20, 6) };
        DockPanel.SetDock(_stop, Dock.Right);
        top.Children.Add(_stop);
        top.Children.Add(_crumbs);

        _current.TextWrapping = TextWrapping.NoWrap;
        _current.TextTrimming = TextTrimming.CharacterEllipsis;
        var status = new StackPanel { Margin = new Thickness(20, 0, 20, 6) };
        status.Children.Add(_progress);
        status.Children.Add(_current);
        status.Children.Add(_busy);

        // ---------------- drzewo
        _grid = new DataGrid
        {
            AutoGenerateColumns = false,
            IsReadOnly = true,
            CanUserSortColumns = false,
            CanUserResizeColumns = true,
            CanUserReorderColumns = false,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            GridLinesVisibility = DataGridGridLinesVisibility.None,
            SelectionMode = DataGridSelectionMode.Single,
            RowHeight = 26,
            Margin = new Thickness(20, 0, 20, 0),
        };
        _grid.Columns.Add(new DataGridTemplateColumn
        {
            Header = L.T("Nazwa"),
            Width = new DataGridLength(1, DataGridLengthUnitType.Star),
            MinWidth = 280,
            CellTemplate = new FuncDataTemplate<DiskRow>((_, _) => NameCell(), supportsRecycling: true),
        });
        _grid.Columns.Add(RightCol(L.T("Rozmiar"), nameof(DiskRow.SizeText), 105));
        _grid.Columns.Add(RightCol(_scanner.AllocatedIsEstimate ? L.T("Zajęte (≈ rozmiar)") : L.T("Zajęte na dysku"), nameof(DiskRow.AllocatedText), 150));
        _grid.Columns.Add(RightCol(L.T("Pliki"), nameof(DiskRow.FilesText), 85));
        _grid.Columns.Add(RightCol(L.T("Foldery"), nameof(DiskRow.FoldersText), 95));
        _grid.Columns.Add(new DataGridTextColumn { Header = L.T("Ostatnia modyfikacja"), Binding = new Binding(nameof(DiskRow.ModifiedText)) { Mode = BindingMode.OneWay }, Width = new DataGridLength(195) });
        _grid.ItemsSource = _tree.Rows;

        _grid.AddHandler(PointerPressedEvent, Grid_PointerPressed, RoutingStrategies.Tunnel);
        _grid.AddHandler(KeyDownEvent, Grid_KeyDown, RoutingStrategies.Tunnel);
        _grid.DoubleTapped += (_, e) =>
        {
            if (e.Source is TextBlock { Tag: "toggle" }) return;
            if (RowOf(e.Source) is { } row) Activate(row);
        };

        // ---------------- zakładki: największe pliki i typy
        _topGrid = ListGrid();
        _topSort = new GridSort(_topGrid, () => _topView);
        AddCol(_topGrid, _topSort, L.T("Plik"), nameof(DiskFile.Name), nameof(DiskFile.Name), new DataGridLength(1, DataGridLengthUnitType.Star));
        AddCol(_topGrid, _topSort, "Folder", nameof(DiskFile.FolderPath), nameof(DiskFile.FolderPath), new DataGridLength(2, DataGridLengthUnitType.Star));
        var topSize = AddCol(_topGrid, _topSort, L.T("Rozmiar"), nameof(DiskFile.SizeText), nameof(DiskFile.Size), new DataGridLength(120), right: true);
        AddCol(_topGrid, _topSort, L.T("Zajęte"), nameof(DiskFile.AllocatedText), nameof(DiskFile.Allocated), new DataGridLength(110), right: true);
        AddCol(_topGrid, _topSort, L.T("Zmodyfikowano"), nameof(DiskFile.ModifiedText), nameof(DiskFile.Modified), new DataGridLength(170), desc: true);
        _topSort.Set(topSize, descending: true, markOnly: true);
        _topGrid.SelectionChanged += (_, e) =>
        {
            if (!_filling && e.AddedItems.Count > 0 && e.AddedItems[0] is DiskFile f) RevealInTree(_tree.Reveal(f));
        };

        _extGrid = ListGrid();
        _extSort = new GridSort(_extGrid, () => _extView);
        AddCol(_extGrid, _extSort, L.T("Rozszerzenie"), nameof(DiskExtensionStat.Extension), nameof(DiskExtensionStat.Extension), new DataGridLength(1, DataGridLengthUnitType.Star));
        var extSize = AddCol(_extGrid, _extSort, L.T("Rozmiar"), nameof(DiskExtensionStat.SizeText), nameof(DiskExtensionStat.Size), new DataGridLength(110), right: true);
        AddCol(_extGrid, _extSort, L.T("Zajęte"), nameof(DiskExtensionStat.AllocatedText), nameof(DiskExtensionStat.Allocated), new DataGridLength(110), right: true);
        AddCol(_extGrid, _extSort, L.T("Pliki"), nameof(DiskExtensionStat.CountText), nameof(DiskExtensionStat.Count), new DataGridLength(100), right: true);
        AddCol(_extGrid, _extSort, L.T("Udział"), nameof(DiskExtensionStat.ShareText), nameof(DiskExtensionStat.Share), new DataGridLength(100), right: true);
        _extSort.Set(extSize, descending: true, markOnly: true);

        var tabs = new TabControl { Margin = new Thickness(20, 0, 20, 0) };
        tabs.Items.Add(new TabItem { Header = L.T("Największe pliki"), Content = _topGrid });
        tabs.Items.Add(new TabItem { Header = L.T("Typy plików"), Content = _extGrid });

        // ---------------- stopka
        _listsNote.TextWrapping = TextWrapping.NoWrap;
        _listsNote.TextTrimming = TextTrimming.CharacterEllipsis;
        var close = new Button { Content = L.T("Zamknij"), MinWidth = 90, IsCancel = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        close.Click += (_, _) => Close();
        _report = new Button { Content = L.T("Eksportuj jako Markdown do analizy przez LLM…"), Margin = new Thickness(12, 0, 8, 0), IsEnabled = false };
        ToolTip.SetTip(_report, L.T("Tekst z tej analizy do wklejenia w Claude albo inny model językowy: drzewo folderów, największe pliki, rozpoznane cache, kopie i pliki tymczasowe. Najpierw podgląd."));
        ToolTip.SetShowOnDisabled(_report, true);
        _report.Click += (_, _) => ShowReport(_tree.ViewRoot);
        var footer = new DockPanel { Margin = new Thickness(20, 8, 20, 14) };
        DockPanel.SetDock(close, Dock.Right);
        DockPanel.SetDock(_report, Dock.Right);
        footer.Children.Add(close);
        footer.Children.Add(_report);
        footer.Children.Add(_listsNote);

        var body = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,3*,6,1.3*,Auto") };
        body.RowDefinitions[2].MinHeight = 120;
        body.RowDefinitions[4].MinHeight = 90;
        var splitter = new GridSplitter { ResizeDirection = GridResizeDirection.Rows, Background = Brushes.Transparent };
        Place(body, top, 0);
        Place(body, status, 1);
        Place(body, _grid, 2);
        Place(body, splitter, 3);
        Place(body, tabs, 4);
        Place(body, footer, 5);
        Content = body;

        _timer.Tick += (_, _) => OnTick();
        _scanner.Completed += () => Dispatcher.UIThread.Post(OnFinished);
        Closed += (_, _) =>
        {
            _closed = true;
            _timer.Stop();
            _scanner.Cancel();
        };
        Opened += (_, _) =>
        {
            StartScan(_scanner.Root);
            if (_tree.Rows.Count > 0) Select(_tree.Rows[0]);
            _grid.Focus();
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
        };
    }

    static void Place(Grid grid, Control c, int row)
    {
        Grid.SetRow(c, row);
        grid.Children.Add(c);
    }

    static DataGridTemplateColumn RightCol(string header, string binding, double width) => new()
    {
        Header = header,
        Width = new DataGridLength(width),
        CellTemplate = new FuncDataTemplate<object>((_, _) =>
        {
            var t = new TextBlock { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 12, 0) };
            t.Bind(TextBlock.TextProperty, new Binding(binding) { Mode = BindingMode.OneWay });
            return t;
        }, supportsRecycling: true),
    };

    static DataGrid ListGrid() => new()
    {
        AutoGenerateColumns = false,
        IsReadOnly = true,
        CanUserSortColumns = true,
        CanUserResizeColumns = true,
        CanUserReorderColumns = false,
        HeadersVisibility = DataGridHeadersVisibility.Column,
        GridLinesVisibility = DataGridGridLinesVisibility.None,
        SelectionMode = DataGridSelectionMode.Single,
        RowHeight = 26,
    };

    static DataGridColumn AddCol(DataGrid grid, GridSort sort, string header, string binding, string sortPath, DataGridLength width, bool right = false, bool desc = false)
    {
        DataGridColumn col = right ? RightCol(header, binding, 0) : new DataGridTextColumn { Binding = new Binding(binding) { Mode = BindingMode.OneWay } };
        col.Width = width;
        sort.Add(col, header, sortPath, desc || right);
        grid.Columns.Add(col);
        return col;
    }

    /// <summary>Komórka nazwy: wcięcie, ▸/▾, ikona, nazwa, a z prawej pasek udziału w folderze nadrzędnym i rozmiar.</summary>
    Control NameCell()
    {
        var dock = new DockPanel { Background = Brushes.Transparent };
        dock.Bind(ToolTip.TipProperty, new Binding(nameof(DiskRow.Tip)) { Mode = BindingMode.OneWay });

        var indent = new Border();
        indent.Bind(WidthProperty, new Binding(nameof(DiskRow.Indent)) { Mode = BindingMode.OneWay });
        DockPanel.SetDock(indent, Dock.Left);
        dock.Children.Add(indent);

        var chevron = new TextBlock
        {
            Tag = "toggle",
            Width = 18,
            TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent,
            Foreground = Look.Muted,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        chevron.Bind(TextBlock.TextProperty, new Binding(nameof(DiskRow.Glyph)) { Mode = BindingMode.OneWay });
        DockPanel.SetDock(chevron, Dock.Left);
        dock.Children.Add(chevron);

        var icon = new AvPath { Width = 14, Height = 14, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 7, 0) };
        icon.Bind(AvPath.DataProperty, new Binding(nameof(DiskRow.Kind)) { Converter = KindGeometry, Mode = BindingMode.OneWay });
        icon.Bind(Avalonia.Controls.Shapes.Shape.FillProperty, new Binding(nameof(DiskRow.Kind)) { Converter = KindBrush, Mode = BindingMode.OneWay });
        DockPanel.SetDock(icon, Dock.Left);
        dock.Children.Add(icon);

        var size = new TextBlock { Width = 66, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0), FontSize = 11, Foreground = Look.Muted };
        size.Bind(TextBlock.TextProperty, new Binding(nameof(DiskRow.SizeText)) { Mode = BindingMode.OneWay });
        DockPanel.SetDock(size, Dock.Right);
        dock.Children.Add(size);

        // Pasek udziału w folderze nadrzędnym z procentem na nim (2 w 1).
        var fill = new Border { HorizontalAlignment = HorizontalAlignment.Left, Background = Look.Accent, Opacity = 0.75, CornerRadius = new CornerRadius(3) };
        fill.Bind(WidthProperty, new Binding(nameof(DiskRow.BarWidth)) { Mode = BindingMode.OneWay });
        var bar = new Grid { Width = DiskRow.BarLength, Height = 17, Margin = new Thickness(10, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        bar.Children.Add(new Border { Background = Look.Stroke, CornerRadius = new CornerRadius(3) });
        bar.Children.Add(fill);
        var pct = new TextBlock { FontSize = 10.5, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        pct.Bind(TextBlock.TextProperty, new Binding(nameof(DiskRow.PercentText)) { Mode = BindingMode.OneWay });
        bar.Children.Add(pct);
        ToolTip.SetTip(bar, L.T("% zajętości folderu nadrzędnego"));
        DockPanel.SetDock(bar, Dock.Right);
        dock.Children.Add(bar);

        var name = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        name.Bind(TextBlock.TextProperty, new Binding(nameof(DiskRow.Name)) { Mode = BindingMode.OneWay });
        name.Bind(OpacityProperty, new Binding(nameof(DiskRow.IsPending)) { Converter = PendingOpacity, Mode = BindingMode.OneWay });
        name.Bind(TextBlock.FontStyleProperty, new Binding(nameof(DiskRow.IsGroup)) { Converter = GroupStyle, Mode = BindingMode.OneWay });
        name.Bind(TextBlock.ForegroundProperty, new Binding(nameof(DiskRow.IsDenied)) { Converter = DeniedBrush, Mode = BindingMode.OneWay });
        dock.Children.Add(name);
        return dock;
    }

    // =====================================================================
    // Skanowanie i odświeżanie
    // =====================================================================

    void StartScan(DiskNode node)
    {
        if (_scanner.IsRunning) return;
        try
        {
            if (!_started)
            {
                _started = true;
                _ = _scanner.StartAsync();
            }
            else
            {
                // Ponownie: tylko ta gałąź (albo całość), bez skanowania reszty.
                _tree.ForgetContents(node);
                _ = _scanner.RescanAsync(node);
            }
        }
        catch (InvalidOperationException)
        {
            return;
        }
        _stop.Content = L.T("Zatrzymaj");
        _report.IsEnabled = false;
        _busy.IsVisible = true;
        _tick = 0;
        _timer.Start();
        OnTick();
    }

    void OnTick()
    {
        if (_closed) return;
        RefreshTree();
        UpdateStatus();
        // Listy pod drzewem co ok. 3 s (liczenie idzie w tle).
        if (_tick++ % 9 == 0) RefreshLists();
    }

    void OnFinished()
    {
        if (_closed || _scanner.IsRunning) return; // w międzyczasie ruszyło ponowne skanowanie
        _timer.Stop();
        _stop.Content = L.T("Skanuj ponownie");
        _report.IsEnabled = true;
        _busy.IsVisible = false;
        RefreshTree();
        UpdateStatus();
        RefreshLists();
    }

    /// <summary>Przelicza drzewo, zachowując zaznaczenie (po Resecie listy DataGrid je gubi).</summary>
    void RefreshTree()
    {
        var sel = _grid.SelectedItem as DiskRow;
        bool focused = _grid.IsKeyboardFocusWithin;
        _tree.Update();
        if (sel != null && !ReferenceEquals(_grid.SelectedItem, sel) && _tree.Rows.Contains(sel)) Select(sel, scroll: false);
        // Wiersz z fokusem mógł zniknąć z listy przy przestawianiu - fokus wraca do listy, żeby strzałki działały dalej.
        if (focused && !_grid.IsKeyboardFocusWithin) _grid.Focus();
        UpdateCrumbs();
    }

    void UpdateStatus()
    {
        var p = _scanner.Progress;
        var root = _scanner.Root;
        int denied = root.DeniedInside;
        string extra = (denied > 0 ? L.T($" · brak dostępu: {denied:N0}") : "")
                       + (p.Skipped > 0 ? L.T($" · pominięte dowiązania i inne systemy plików: {p.Skipped:N0}") : "");
        if (p.Running)
        {
            _progress.Text = L.T($"Skanuję… {p.Files:N0} {DiskRow.Pl((int)Math.Min(p.Files, int.MaxValue), "plik", "pliki", "plików")} · {p.Folders:N0} {DiskRow.Pl((int)Math.Min(p.Folders, int.MaxValue), "folder", "foldery", "folderów")} · {Fmt.Size(p.Bytes)}{extra} · {p.Elapsed:m\\:ss}");
            _current.Text = p.CurrentPath;
            return;
        }
        string head = p.Cancelled ? L.T("Zatrzymano (wyniki niepełne):") : L.T($"Gotowe w {p.Elapsed.TotalSeconds:0.0} s:");
        _progress.Text = L.T($"{head} {Fmt.Size(root.Size)} w {root.Files:N0} {DiskRow.Pl(root.Files, "pliku", "plikach", "plikach")} i {root.Folders:N0} {DiskRow.Pl(root.Folders, "folderze", "folderach", "folderach")}, na dysku {Fmt.Size(root.Allocated)}")
                         + (_scanner.AllocatedIsEstimate ? L.T(" (≈ rozmiar)") : "") + extra;
        _current.Text = L.T("Dwuklik na folderze pokazuje go jako korzeń · → / ← rozwija i zwija · Backspace wraca wyżej · prawy klik: więcej opcji");
    }

    static string? ParentOf(string path)
    {
        var trimmed = path.Length > 1 ? path.TrimEnd('/') : path;
        var parent = Path.GetDirectoryName(trimmed);
        return string.IsNullOrEmpty(parent) ? null : parent;
    }

    /// <summary>Analiza folderu ponad miejscem startu: nowe skanowanie w tym samym miejscu ekranu.</summary>
    void AnalyzeOther(string path)
    {
        if (!Directory.Exists(path)) return;
        var w = new DiskUsageWindow(path)
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Position = Position,
            Width = Width,
            Height = Height,
            WindowState = WindowState == WindowState.Maximized ? WindowState.Maximized : WindowState.Normal,
        };
        w.Show();
        Close();
    }

    void UpdateCrumbs()
    {
        if (ReferenceEquals(_crumbsFor, _tree.ViewRoot)) return;
        _crumbsFor = _tree.ViewRoot;
        _crumbs.Children.Clear();
        // Foldery nad miejscem startu analizy: klik zaczyna nową analizę od tego folderu.
        var above = new List<string>();
        for (var p = ParentOf(_scanner.Root.FullPath); p != null; p = ParentOf(p)) above.Insert(0, p);
        foreach (var p in above)
        {
            var up = new Button
            {
                Content = p == "/" ? "/" : Path.GetFileName(p),
                Padding = new Thickness(2, 0),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = Look.Accent,
                Opacity = 0.75,
                Cursor = new Cursor(StandardCursorType.Hand),
                VerticalAlignment = VerticalAlignment.Center,
            };
            ToolTip.SetTip(up, L.T($"Analizuj {p} (nowe skanowanie)"));
            string target = p;
            up.Click += (_, _) => AnalyzeOther(target);
            _crumbs.Children.Add(up);
            _crumbs.Children.Add(Look.Text("  ›  ", 14, muted: true));
        }
        var chain = _tree.Breadcrumb;
        for (int i = 0; i < chain.Count; i++)
        {
            var node = chain[i];
            var name = i == 0 ? (above.Count > 0 ? node.Name : node.FullPath) : node.Name;
            if (i > 0) _crumbs.Children.Add(Look.Text("  ›  ", 14, muted: true));
            if (i == chain.Count - 1)
            {
                var last = Look.Text(name, 14, bold: true);
                last.TextWrapping = TextWrapping.NoWrap;
                _crumbs.Children.Add(last);
                continue;
            }
            var link = new Button
            {
                Content = name,
                Padding = new Thickness(2, 0),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = Look.Accent,
                Cursor = new Cursor(StandardCursorType.Hand),
                VerticalAlignment = VerticalAlignment.Center,
            };
            ToolTip.SetTip(link, node.FullPath);
            link.Click += (_, _) => SetViewRoot(node);
            _crumbs.Children.Add(link);
        }
    }

    async void RefreshLists()
    {
        if (_listsBusy) return;
        _listsBusy = true;
        var root = _tree.ViewRoot;
        try
        {
            var (topFiles, exts) = await Task.Run(() => (DiskUsageScanner.TopFiles(root, 100), DiskUsageScanner.Extensions(root)));
            if (_closed) return;
            // Lista sama zaznacza pierwszy wiersz po podmianie: bez tej blokady zaznaczenie w drzewie przeskakiwało
            // na największy plik (co kilka sekund i po usunięciu), a następny Delete wyrzucał go do kosza.
            _filling = true;
            try
            {
                _topView = new DataGridCollectionView(topFiles);
                _topGrid.ItemsSource = _topView;
                _topSort.Apply();
                _topGrid.SelectedItem = null;
            }
            finally
            {
                _filling = false;
            }
            _extView = new DataGridCollectionView(exts);
            _extGrid.ItemsSource = _extView;
            _extSort.Apply();
            _listsNote.Text = L.T($"Największe pliki i typy plików w: {root.FullPath}");
        }
        finally
        {
            _listsBusy = false;
        }
    }

    void SetViewRoot(DiskNode node)
    {
        _tree.SetViewRoot(node);
        UpdateCrumbs();
        if (_tree.Rows.Count > 0) Select(_tree.Rows[0]);
        RefreshLists();
    }

    void Select(DiskRow row, bool scroll = true)
    {
        _grid.SelectedItem = row;
        if (scroll) _grid.ScrollIntoView(row, null);
    }

    void RevealInTree(DiskRow? row)
    {
        if (row == null) return;
        UpdateCrumbs();
        Select(row);
    }

    // =====================================================================
    // Mysz i klawiatura
    // =====================================================================

    static DiskRow? RowOf(object? source) =>
        (source as Visual)?.FindAncestorOfType<DataGridRow>(includeSelf: true)?.DataContext as DiskRow;

    void Grid_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var props = e.GetCurrentPoint(_grid).Properties;
        if (RowOf(e.Source) is not { } row) return;
        if (props.IsRightButtonPressed)
        {
            e.Handled = true;
            Select(row, scroll: false);
            _grid.Focus();
            ShowMenu(row);
            return;
        }
        if (props.IsLeftButtonPressed && e.Source is TextBlock { Tag: "toggle" })
        {
            e.Handled = true;
            Select(row, scroll: false);
            _tree.Toggle(row);
            _grid.Focus();
        }
    }

    /// <summary>Dwuklik / Enter: folder staje się korzeniem widoku, grupa plików się rozwija, plik się otwiera.</summary>
    void Activate(DiskRow row)
    {
        switch (row.Kind)
        {
            case DiskRowKind.Folder when !ReferenceEquals(row.Node, _tree.ViewRoot):
                SetViewRoot(row.Node);
                break;
            case DiskRowKind.FileGroup:
                _tree.Toggle(row);
                break;
            case DiskRowKind.File:
                OpenFile(row.FullPath);
                break;
        }
    }

    /// <summary>Miejsce usuniętego wiersza, gdy po usunięciu nic nie jest zaznaczone.</summary>
    int _deletedAt = -1;

    void Grid_KeyDown(object? sender, KeyEventArgs e)
    {
        if (_grid.SelectedItem == null && _deletedAt >= 0 && _tree.Rows.Count > 0 && e.Key is Key.Up or Key.Down)
        {
            SelectAt(Math.Clamp(e.Key == Key.Up ? _deletedAt - 1 : _deletedAt, 0, _tree.Rows.Count - 1));
            _deletedAt = -1;
            e.Handled = true;
            return;
        }
        if (_grid.SelectedItem is not DiskRow row)
        {
            if (e.Key == Key.Back)
            {
                if (_tree.ViewUp()) { UpdateCrumbs(); RefreshLists(); }
                else if (ParentOf(_scanner.Root.FullPath) is { } parent) AnalyzeOther(parent);
                e.Handled = true;
            }
            return;
        }
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        switch (e.Key)
        {
            case Key.Right:
                if (row.CanExpand && !row.IsExpanded) _tree.Expand(row);
                else if (row.IsExpanded) SelectAt(_tree.Rows.IndexOf(row) + 1);
                break;
            case Key.Left:
                if (row.IsExpanded) _tree.Collapse(row);
                else if (_tree.ParentRow(row) is { } parent) Select(parent);
                break;
            case Key.Enter:
                Activate(row);
                break;
            case Key.Back:
                if (_tree.ViewUp())
                {
                    UpdateCrumbs();
                    RefreshLists();
                }
                else if (ParentOf(_scanner.Root.FullPath) is { } parent)
                    AnalyzeOther(parent); // ponad folder startu: nowa analiza folderu nadrzędnego
                break;
            case Key.Delete:
                if (CanDelete(row)) _ = DeleteAsync(row);
                break;
            case Key.F5:
                if (row.IsFolder || row.IsGroup) StartScan(row.Node);
                break;
            case Key.C when ctrl:
                _ = CopyPath(row.FullPath);
                break;
            case Key.Apps:
                ShowMenu(row);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    void SelectAt(int index)
    {
        if (index >= 0 && index < _tree.Rows.Count) Select(_tree.Rows[index]);
    }

    // =====================================================================
    // Menu kontekstowe i akcje
    // =====================================================================

    void ShowMenu(DiskRow row)
    {
        var cm = new ContextMenu();
        void Add(string header, Action action, bool enabled = true, string? gesture = null)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            if (gesture != null)
            {
                try { mi.InputGesture = KeyGesture.Parse(gesture); } catch { }
            }
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }
        var path = row.FullPath;
        Add(L.T("Otwórz w panelu"), () => RevealInPanel(row));
        if (row.IsFile) Add(L.T("Otwórz"), () => OpenFile(path), gesture: "Enter");
        if (row.IsFolder && !ReferenceEquals(row.Node, _tree.ViewRoot)) Add(L.T("Pokaż jako korzeń"), () => SetViewRoot(row.Node), gesture: "Enter");
        Add(L.T("Kopiuj ścieżkę"), () => _ = CopyPath(path), gesture: "Ctrl+C");
        cm.Items.Add(new Separator());
        if (!row.IsGroup) Add(L.T("Przenieś do kosza"), () => _ = DeleteAsync(row), CanDelete(row), "Delete");
        if (!row.IsFile) Add(L.T("Przeskanuj ponownie"), () => StartScan(row.Node), !_scanner.IsRunning, "F5");
        if (row.IsFolder) Add(L.T("Eksportuj jako Markdown do analizy przez LLM…"), () => ShowReport(row.Node), !_scanner.IsRunning);
        cm.Open(_grid);
    }

    /// <summary>Raport dla LLM z folderu tej analizy (bez ponownego skanowania).</summary>
    void ShowReport(DiskNode node)
    {
        if (!_scanner.IsRunning) new DiskReportWindow(_scanner, node).Show(this);
    }

    /// <summary>Usuwać można plik albo w pełni przeskanowany folder (poza korzeniem skanowania).</summary>
    bool CanDelete(DiskRow row) => row.Kind switch
    {
        DiskRowKind.File => true,
        DiskRowKind.Folder => row.Node.Parent != null && row.Node.IsComplete && !ReferenceEquals(row.Node, _scanner.Root),
        _ => false,
    };

    async Task DeleteAsync(DiskRow row)
    {
        var path = row.FullPath;
        int index = _tree.Rows.IndexOf(row);
        await App.Ops.DeleteAsync(new[] { path }, permanent: false);
        if (_closed || PathUtil.Exists(path)) return; // anulowano albo się nie udało

        // Bez ponownego skanowania: odejmij rozmiar w górę drzewa.
        if (row.File is { } file)
        {
            DiskUsageScanner.RemoveFile(file);
            _tree.Forget(file);
        }
        else
        {
            DiskUsageScanner.Remove(row.Node);
            _tree.Forget(row.Node);
        }
        RefreshTree();
        UpdateStatus();
        RefreshLists();
        // Bez zaznaczania sąsiada: drugi Delete wyrzuciłby do kosza także jego. Strzałka idzie dalej od tego miejsca.
        _grid.SelectedItem = null;
        _deletedAt = index;
    }

    static void RevealInPanel(DiskRow row)
    {
        var path = row.FullPath;
        if (path == "/" || Path.GetDirectoryName(path.TrimEnd('/')) == null)
        {
            // Korzeń systemu plików: pokaż jego zawartość (zaznaczony największy folder albo pierwszy element).
            var inside = row.Node.Children.OrderByDescending(c => c.Size).FirstOrDefault()?.FullPath
                         ?? row.Node.FileList.FirstOrDefault()?.FullPath;
            if (inside != null) MainWindow.Reveal(inside);
            return;
        }
        MainWindow.Reveal(path);
    }

    static void OpenFile(string path)
    {
        _ = OpenWith.OpenAsync(path);
    }

    async Task CopyPath(string path)
    {
        var clip = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clip == null) return;
        await clip.SetTextAsync(path);
        App.Ops.Status(L.T("Skopiowano ścieżkę"));
    }
}
