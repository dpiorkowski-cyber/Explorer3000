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

    readonly DiskUsageScanner _scanner;
    readonly DiskUsageTree _tree;
    readonly DataGrid _grid;
    readonly DataGrid _topGrid;
    readonly DataGrid _extGrid;
    readonly GridSort _topSort;
    readonly GridSort _extSort;
    DataGridCollectionView? _topView, _extView;
    readonly WorkState _work = new() { Margin = new Thickness(20, 0, 20, 8) };
    readonly ItemsControl _crumbs = new() { ItemsPanel = new FuncTemplate<Panel?>(() => new StackPanel { Orientation = Orientation.Horizontal }) };
    readonly TextBlock _here = Steady.Line(Look.Text("", 14, bold: true));
    readonly DockPanel _path = new() { Height = 32, Margin = new Thickness(0, 0, 12, 0) };
    readonly Button _stop = Steady.Captions(new Button(), L.T("Zatrzymaj"), L.T("Skanuj ponownie"));
    readonly Button _report;
    readonly TextBlock _hint = Steady.Line(Look.Text(Hint, 12, muted: true));
    readonly TextBlock _listsNote = Steady.Line(Look.Text("", 12, muted: true));
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    int _tick;
    bool _listsBusy, _closed, _started, _filling;
    DiskNode? _crumbsFor;

    static string Hint => L.T("Dwuklik na folderze pokazuje tylko jego zawartość · → / ← rozwija i zwija · Backspace wraca wyżej · prawy klik: więcej opcji");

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
        MinWidth = 1000;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        _scanner = new DiskUsageScanner(path);
        _tree = new DiskUsageTree(_scanner.Root);

        // ---------------- góra: ścieżka (korzeń widoku) i stan skanowania
        _stop.Click += (_, _) =>
        {
            if (_scanner.IsRunning) _scanner.Cancel();
            else StartScan(_scanner.Root);
        };
        var top = new DockPanel { Margin = new Thickness(20, 12, 20, 6) };
        DockPanel.SetDock(_stop, Dock.Right);
        top.Children.Add(_stop);
        _crumbs.VerticalAlignment = _here.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(_crumbs, Dock.Left);
        _path.Children.Add(_crumbs);
        _path.Children.Add(_here);
        _path.SizeChanged += (_, e) =>
        {
            if (e.WidthChanged) FitCrumbs();
        };
        top.Children.Add(_path);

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
            Width = GridCells.Star(),
            MinWidth = 280,
            CellTemplate = new FuncDataTemplate<DiskRow>((_, _) => NameCell(), supportsRecycling: true),
        });
        _grid.Columns.Add(GridCells.Text(L.T("Rozmiar"), nameof(DiskRow.SizeText), 105, right: true));
        _grid.Columns.Add(GridCells.Text(_scanner.AllocatedIsEstimate ? L.T("Zajęte (≈ rozmiar)") : L.T("Zajęte na dysku"), nameof(DiskRow.AllocatedText), 150, right: true));
        _grid.Columns.Add(GridCells.Text(L.T("Pliki"), nameof(DiskRow.FilesText), 95, right: true));
        _grid.Columns.Add(GridCells.Text(L.T("Foldery"), nameof(DiskRow.FoldersText), 95, right: true));
        _grid.Columns.Add(GridCells.Text(L.T("Zmodyfikowano"), nameof(DiskRow.ModifiedText), 150));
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
        AddCol(_topGrid, _topSort, L.T("Plik"), nameof(DiskFile.Name), nameof(DiskFile.Name), GridCells.Star(), path: true);
        AddCol(_topGrid, _topSort, "Folder", nameof(DiskFile.FolderPath), nameof(DiskFile.FolderPath), GridCells.Star(2), path: true);
        var topSize = AddCol(_topGrid, _topSort, L.T("Rozmiar"), nameof(DiskFile.SizeText), nameof(DiskFile.Size), new DataGridLength(120), right: true);
        AddCol(_topGrid, _topSort, L.T("Zajęte"), nameof(DiskFile.AllocatedText), nameof(DiskFile.Allocated), new DataGridLength(110), right: true);
        AddCol(_topGrid, _topSort, L.T("Zmodyfikowano"), nameof(DiskFile.ModifiedText), nameof(DiskFile.Modified), new DataGridLength(170), desc: true);
        _topSort.Set(topSize, descending: true, markOnly: true);
        GridCells.RowTips(_topGrid, r => r is DiskFile f ? PathUtil.Printable(f.FullPath) : null);
        _topGrid.SelectionChanged += (_, e) =>
        {
            if (!_filling && e.AddedItems.Count > 0 && e.AddedItems[0] is DiskFile f) RevealInTree(_tree.Reveal(f));
        };

        _extGrid = ListGrid();
        _extSort = new GridSort(_extGrid, () => _extView);
        AddCol(_extGrid, _extSort, L.T("Rozszerzenie"), nameof(DiskExtensionStat.Extension), nameof(DiskExtensionStat.Extension), GridCells.Star());
        var extSize = AddCol(_extGrid, _extSort, L.T("Rozmiar"), nameof(DiskExtensionStat.SizeText), nameof(DiskExtensionStat.Size), new DataGridLength(120), right: true);
        AddCol(_extGrid, _extSort, L.T("Zajęte"), nameof(DiskExtensionStat.AllocatedText), nameof(DiskExtensionStat.Allocated), new DataGridLength(110), right: true);
        AddCol(_extGrid, _extSort, L.T("Pliki"), nameof(DiskExtensionStat.CountText), nameof(DiskExtensionStat.Count), new DataGridLength(110), right: true);
        AddCol(_extGrid, _extSort, L.T("Udział"), nameof(DiskExtensionStat.ShareText), nameof(DiskExtensionStat.Share), new DataGridLength(110), right: true);
        _extSort.Set(extSize, descending: true, markOnly: true);

        var tabs = new TabControl();
        tabs.Items.Add(new TabItem { Header = L.T("Największe pliki"), Content = _topGrid });
        tabs.Items.Add(new TabItem { Header = L.T("Typy plików"), Content = _extGrid });
        // Czego dotyczą listy: w wolnym miejscu obok nazw kart, żeby nie zabierać listom wysokości.
        _listsNote.VerticalAlignment = VerticalAlignment.Top;
        _listsNote.HorizontalAlignment = HorizontalAlignment.Stretch;
        _listsNote.TextAlignment = TextAlignment.Right;
        _listsNote.Margin = new Thickness(400, 16, 4, 0);
        var lists = new Panel { Margin = new Thickness(20, 0, 20, 0) };
        lists.Children.Add(tabs);
        lists.Children.Add(_listsNote);

        // ---------------- stopka
        var close = new Button { Content = L.T("Zamknij"), MinWidth = 90, IsCancel = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        close.Click += (_, _) => Close();
        _report = new Button { Content = L.T("Raport do czatu AI…"), Margin = new Thickness(12, 0, 8, 0), IsEnabled = false };
        ToolTip.SetShowOnDisabled(_report, true);
        _report.Click += (_, _) => ShowReport(_tree.ViewRoot);
        var footer = new DockPanel { Margin = new Thickness(20, 8, 20, 14) };
        DockPanel.SetDock(close, Dock.Right);
        DockPanel.SetDock(_report, Dock.Right);
        footer.Children.Add(close);
        footer.Children.Add(_report);
        _hint.VerticalAlignment = VerticalAlignment.Center;
        footer.Children.Add(_hint);

        var body = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,3*,6,1.3*,Auto") };
        body.RowDefinitions[2].MinHeight = 120;
        body.RowDefinitions[4].MinHeight = 90;
        var splitter = new GridSplitter { ResizeDirection = GridResizeDirection.Rows, Background = Brushes.Transparent };
        Place(body, top, 0);
        Place(body, _work, 1);
        Place(body, _grid, 2);
        Place(body, splitter, 3);
        Place(body, lists, 4);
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

    static DataGridColumn AddCol(DataGrid grid, GridSort sort, string header, string binding, string sortPath, DataGridLength width, bool right = false, bool desc = false, bool path = false)
    {
        var col = GridCells.Text(binding, width, right, path);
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

        var size = new TextBlock { Width = 72, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0), FontSize = 11, Foreground = Look.Muted };
        size.Bind(TextBlock.TextProperty, new Binding(nameof(DiskRow.SizeText)) { Mode = BindingMode.OneWay });
        DockPanel.SetDock(size, Dock.Right);
        dock.Children.Add(size);

        // Pasek udziału w folderze nadrzędnym z procentem na nim (2 w 1).
        var fill = new ShareBar();
        fill.Bind(ShareBar.ShareProperty, new Binding(nameof(DiskRow.Share)) { Mode = BindingMode.OneWay });
        var bar = new Grid { Width = DiskRow.BarLength, Height = 17, Margin = new Thickness(10, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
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
        GridCells.Colored(name, nameof(DiskRow.IsDenied), d => d is true ? Look.Alert : Look.TextColor);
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
        SetReport(false);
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
        SetReport(true);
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

    void SetReport(bool ready)
    {
        _report.IsEnabled = ready;
        ToolTip.SetTip(_report, ready
            ? L.T("Tekst do wklejenia w Claude albo innym czacie AI, który podpowie, co można usunąć: drzewo folderów, największe pliki, pliki podręczne programów, kopie i pliki tymczasowe. Najpierw zobaczysz podgląd.")
            : L.T("Będzie dostępne, gdy program skończy"));
    }

    void UpdateStatus()
    {
        var p = _scanner.Progress;
        if (p.Running)
        {
            _work.Progress(DiskUsageText.Running(p), p.CurrentPath);
            return;
        }
        var text = DiskUsageText.Result(_scanner);
        if (_scanner.Root.AccessDenied) _work.Error(text, (L.T("Spróbuj ponownie"), () => StartScan(_scanner.Root)));
        else if (DiskUsageText.IsPartial(_scanner)) _work.Warn(text);
        else _work.Info(text);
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
        FitCrumbs();
    }

    /// <summary>
    /// Ścieżka nad drzewem ma stałą wysokość: foldery, które się w niej nie mieszczą, są pod „…” na początku.
    /// Foldery nad miejscem startu analizy też tu są, klik zaczyna od nich nową analizę.
    /// </summary>
    void FitCrumbs()
    {
        var links = new List<(string Name, string Tip, Action Go, bool Outside)>();
        for (var p = ParentOf(_scanner.Root.FullPath); p != null; p = ParentOf(p))
        {
            string target = p;
            links.Insert(0, (p == "/" ? "/" : Path.GetFileName(p), L.T($"Analizuj {p} (nowe skanowanie)"), () => AnalyzeOther(target), true));
        }
        bool outside = links.Count > 0;
        var chain = _tree.Breadcrumb;
        string NameOf(int i) => i == 0 && outside ? Path.GetFileName(chain[i].FullPath) : chain[i].Name;
        for (int i = 0; i < chain.Count - 1; i++)
        {
            var node = chain[i];
            links.Add((NameOf(i), node.FullPath, () => SetViewRoot(node), false));
        }
        _here.Text = PathUtil.Printable(NameOf(chain.Count - 1));

        // Od końca, bo najbliższe foldery są najważniejsze; bieżący ma dostać co najmniej jedną trzecią miejsca.
        double room = _path.Bounds.Width * 2 / 3 - CrumbWidth("…");
        int first = links.Count;
        while (first > 0 && (room -= CrumbWidth(links[first - 1].Name)) >= 0) first--;
        var shown = new List<Control>();
        if (first > 0)
        {
            var hidden = links[..first];
            var more = Crumb("…", L.T("Pokaż foldery wyżej"));
            more.Click += (_, _) =>
            {
                var menu = new ContextMenu();
                foreach (var h in hidden)
                {
                    var item = new MenuItem { Header = PathUtil.Printable(h.Name).Replace("_", "__") };
                    ToolTip.SetTip(item, h.Tip);
                    item.Click += (_, _) => h.Go();
                    menu.Items.Add(item);
                }
                menu.Open(more);
            };
            Show(more);
        }
        foreach (var link in links[first..])
        {
            var b = Crumb(PathUtil.Printable(link.Name), link.Tip);
            if (link.Outside) b.Opacity = 0.75;
            b.Click += (_, _) => link.Go();
            Show(b);
        }
        _crumbs.ItemsSource = shown;

        void Show(Button b)
        {
            shown.Add(b);
            var arrow = Look.Text("›", CrumbSize, muted: true);
            arrow.VerticalAlignment = VerticalAlignment.Center;
            arrow.Margin = new Thickness(CrumbGap, 0);
            shown.Add(arrow);
        }
    }

    const double CrumbSize = 14, CrumbGap = 7;

    double CrumbWidth(string name)
    {
        using var layout = new Avalonia.Media.TextFormatting.TextLayout(name + "›", new Typeface(_here.FontFamily), CrumbSize, null);
        return Math.Ceiling(layout.WidthIncludingTrailingWhitespace) + 2 * CrumbGap + 4;
    }

    static Button Crumb(string name, string tip)
    {
        var b = new Button
        {
            Content = new TextBlock { Text = name }, // nie napis: podkreślenie w nazwie folderu to nie klawisz skrótu
            FontSize = CrumbSize,
            Padding = new Thickness(2, 0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = Look.AccentText,
            Cursor = new Cursor(StandardCursorType.Hand),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(b, tip);
        return b;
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
            _extGrid.SelectedItem = null;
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
        _hint.Text = Hint;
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
                if (DiskUsageText.WhyNotDelete(row, _scanner) is { } why) _hint.Text = L.T($"Nie można usunąć: {why}");
                else _ = DeleteAsync(row);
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
        bool busy = _scanner.IsRunning;
        string wait = L.T("poczekaj, aż skończy się skanowanie");
        void AddUnless(string? why, string header, Action action, string? gesture = null) => Add(why == null ? header : $"{header} ({why})", action, why == null, gesture);
        Add(L.T("Pokaż w folderze"), () => RevealInPanel(row));
        if (row.IsFile) Add(L.T("Otwórz"), () => OpenFile(path), gesture: "Enter");
        if (row.IsFolder && !ReferenceEquals(row.Node, _tree.ViewRoot)) Add(L.T("Pokaż tylko ten folder"), () => SetViewRoot(row.Node), gesture: "Enter");
        Add(L.T("Kopiuj ścieżkę"), () => _ = CopyPath(path), gesture: "Ctrl+C");
        cm.Items.Add(new Separator());
        if (!row.IsGroup) AddUnless(DiskUsageText.WhyNotDelete(row, _scanner), L.T("Przenieś do kosza"), () => _ = DeleteAsync(row), "Delete");
        if (!row.IsFile) AddUnless(busy ? wait : null, L.T("Skanuj ten folder ponownie"), () => StartScan(row.Node), "F5");
        if (row.IsFolder) AddUnless(busy ? wait : null, L.T("Raport do czatu AI…"), () => ShowReport(row.Node));
        cm.Open(_grid);
    }

    /// <summary>Raport do czatu AI z folderu tej analizy (bez ponownego skanowania).</summary>
    void ShowReport(DiskNode node)
    {
        if (!_scanner.IsRunning) new DiskReportWindow(_scanner, node).Show(this);
    }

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
        _hint.Text = L.T("Skopiowano ścieżkę");
    }
}

/// <summary>Pasek udziału: stały prostokąt, w którym zmienia się tylko wypełnienie.</summary>
sealed class ShareBar : Control
{
    /// <summary>Udział 0-1.</summary>
    public static readonly StyledProperty<double> ShareProperty = AvaloniaProperty.Register<ShareBar, double>(nameof(Share));

    static ShareBar() => AffectsRender<ShareBar>(ShareProperty);

    public double Share
    {
        get => GetValue(ShareProperty);
        set => SetValue(ShareProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        var all = new RoundedRect(new Rect(Bounds.Size), 3);
        context.DrawRectangle(Look.Stroke, null, all);
        using (context.PushClip(new Rect(0, 0, Math.Round(Bounds.Width * Share, 1), Bounds.Height)))
        using (context.PushOpacity(0.75))
            context.DrawRectangle(Look.Accent, null, all);
    }
}
