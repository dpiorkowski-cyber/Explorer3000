using System.Text.RegularExpressions;
using Avalonia;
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
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Explorer3000.Linux.Services;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;
using AvPath = Avalonia.Controls.Shapes.Path;

namespace Explorer3000.Linux.Ui;

/// <summary>Panel z listą plików: nawigacja, sortowanie, przeciąganie, wyszukiwanie, widok analityka.</summary>
public sealed partial class FilePane : UserControl
{
    /// <summary>Ścieżki przeciągane wewnątrz aplikacji (inne programy dostają pliki jako <c>DataFormat.File</c>).</summary>
    public static readonly DataFormat<string[]> DragFormat = DataFormat.CreateInProcessFormat<string[]>("explorer3000-paths");

    /// <summary>Które z przeciąganych pozycji serwera są folderami: adres tego nie mówi, a serwera przy ruchu myszy nie pytamy.</summary>
    static readonly DataFormat<string[]> RemoteFoldersFormat = DataFormat.CreateInProcessFormat<string[]>("explorer3000-remote-folders");

    public static event Action? AnyDragFinished;

    public PaneState State { get; }
    public event Action<FilePane>? Activated;
    public event Action? StateChanged;
    public event Action<FilePane>? InfoChanged;

    // --- UI
    readonly Border _frame;
    readonly DataGrid _grid;
    readonly TextBox _pathBox;
    readonly Grid _searchBar;
    /// <summary>Ścieżka albo pole szukania w tym samym wierszu, jak w Nautilusie: otwarcie szukania nie spycha listy.</summary>
    readonly Variants _pathRow;
    readonly TextBox _searchBox;
    readonly ComboBox _searchScope;
    readonly Canvas _overlay;
    readonly Panel _center;
    readonly Slot _listSlot, _thumbSlot;
    readonly Slot _dragLabel;
    readonly TextBlock _dragText;
    readonly Button _analystButton, _backButton, _forwardButton, _upButton, _searchButton, _columnsButton;
    readonly Dictionary<DataGridColumn, string> _keys = new();
    /// <summary>Szerokości początkowe. To, co użytkownik poszerzy myszą, nie chowa mu innych kolumn.</summary>
    readonly Dictionary<string, double> _widths = new();
    readonly Dictionary<DataGridColumn, string> _headers = new();

    static AppConfig Cfg => App.Config;

    static readonly IValueConverter RenamingOpacity = new FuncValueConverter<bool, double>(r => r ? 0 : 1);

    // Wycięte (Ctrl+X) mocniej, ukryte (z „Pokaż ukryte”) lżej przygaszone.
    static readonly IMultiValueConverter RowOpacity = new FuncMultiValueConverter<bool, double>(v =>
    {
        var a = v.ToList();
        return a.Count > 0 && a[0] ? 0.45 : a.Count > 1 && a[1] ? 0.55 : 1.0;
    });
    static readonly IValueConverter DropBackground = new FuncValueConverter<bool, IBrush>(drop => drop ? Look.AccentSoft : Brushes.Transparent);

    // --- dane
    readonly Stack<string> _back = new();
    readonly Stack<string> _forward = new();
    List<FileItem> _items = new();
    List<FileItem> _folderItems = new();
    /// <summary>Elementy tego folderu z nieczytelną nazwą (<see cref="UnreadableNames"/>): nie ma ich na liście.</summary>
    int _unreadable;
    List<FileItem> _shown = new();
    HashSet<FileItem> _shownSet = new();
    bool _resultsMode;
    string _filter = "";
    bool _isActive;
    bool _dirty;
    FileSystemWatcher? _watcher;
    CancellationTokenSource? _loadCts, _analysisCts, _deepCts, _searchCts;
    readonly DispatcherTimer _refreshTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(NameSearchDelayMs) };
    readonly DispatcherTimer _resortTimer = new() { Interval = TimeSpan.FromMilliseconds(900) };

    // --- przeciąganie
    Point _pressPoint;
    PointerPressedEventArgs? _pressEvent; // Avalonia 12: przeciąganie startuje od zdarzenia wciśnięcia
    bool _dragCandidate;
    object? _pendingSelectOnly;

    static readonly string[] LinuxColumns = { "Modified", "Created", "Type", "Size", "Attributes", "Owner", "Sha256", "Sha1", "Md5", "Motw", "Ads", "Entropy" };
    static readonly string[] LinuxAnalystDefault = { "Size", "Sha256", "Motw", "Ads", "Entropy" };

    public bool IsShown { get; private set; } = true;
    public bool IsThisPc => KnownPaths.IsThisPc(State.CurrentPath);

    /// <summary>Panel pokazuje kosz: elementy można przywrócić, usunąć na zawsze albo skopiować.</summary>
    public bool IsTrash => KnownPaths.IsTrash(State.CurrentPath);

    /// <summary>„Ten komputer” albo „Kosz” - lista programu, a nie folder, do którego da się coś wkleić.</summary>
    public bool IsPlace => IsThisPc || IsTrash;

    /// <summary>Panel pokazuje folder na serwerze (sftp://…): bez obserwatora, analizy i rozmiarów folderów.</summary>
    public bool IsRemote => RemotePath.IsRemote(State.CurrentPath);

    /// <summary>Panel pokazuje wnętrze archiwum (tylko do odczytu).</summary>
    public bool IsArchive => !IsRemote && !IsPlace && Archives.IsInside(State.CurrentPath);
    /// <summary>Panel na serwerze albo w archiwum: plików nie ma na dysku (bez analizy, podglądu, obserwatora).</summary>
    public bool IsVirtual => IsRemote || IsArchive;
    string DisplayPath => IsThisPc ? L.T("Ten komputer") : IsTrash ? L.T("Kosz") : HomeShort(State.CurrentPath);

    /// <summary>Folder domowy skrócony do "~" jak w Nemo/Nautilusie - krótszy pasek, widać koniec ścieżki.</summary>
    static string HomeShort(string path)
    {
        var home = KnownPaths.Profile.TrimEnd('/');
        if (home.Length > 1 && (path == home || path.StartsWith(home + "/", StringComparison.Ordinal)))
            return "~" + path[home.Length..];
        return path;
    }

    static string ExpandHome(string text)
    {
        text = text.Trim();
        if (text == "~" || text.StartsWith("~/", StringComparison.Ordinal))
            return KnownPaths.Profile.TrimEnd('/') + text[1..];
        return text;
    }

    void ShowPath()
    {
        _pathBox.Text = DisplayPath;
        _pathBox.CaretIndex = _pathBox.Text.Length;
    }

    public FilePane(PaneState state)
    {
        State = state;
        State.AnalystColumns ??= LinuxAnalystDefault.ToList();
        State.NormalColumns ??= PaneState.DefaultNormalColumns.ToList();
        // Uprawnienia widoczne od razu (prośba użytkownika): raz dopisane także do zapisanych układów.
        if (!State.PermissionsShown)
        {
            if (!State.NormalColumns.Contains("Attributes")) State.NormalColumns.Add("Attributes");
            State.PermissionsShown = true;
        }

        Margin = new Thickness(3);

        // ---------------- pasek panelu
        _pathBox = new TextBox { VerticalAlignment = VerticalAlignment.Center };
        _pathBox.KeyDown += PathBox_KeyDown;
        _pathBox.LostFocus += (_, _) => ShowPath();

        // Przyciski jak w wersji Windows: kwadratowe, ikona Fluent 16 px.
        Button IconButton(char symbol, string tip, Action action, string command = "")
        {
            var b = new Button
            {
                Content = Look.Symbol(symbol, 16),
                Width = 34,
                Height = 32,
                Padding = new Thickness(0),
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 4, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            Keys.SetTip(b, tip, command);
            b.Click += (_, _) => action();
            return b;
        }

        // Dwa wiersze: ścieżka na całą szerokość, pod nią przyciski.
        var header = new DockPanel { LastChildFill = false };
        var left = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 4, 0) };
        left.Children.Add(_backButton = IconButton(Look.Sym.ArrowLeft, L.T("Wstecz"), GoBack, Cmd.Back));
        left.Children.Add(_forwardButton = IconButton(Look.Sym.ArrowRight, L.T("Naprzód"), GoForward, Cmd.Forward));
        left.Children.Add(_upButton = IconButton(Look.Sym.ArrowUp, L.T("Folder wyżej"), GoUp, Cmd.Up));
        var homeButton = IconButton(Look.Sym.Home, L.T("Folder startowy panelu"), GoHome, Cmd.Home);
        left.Children.Add(homeButton);
        DockPanel.SetDock(left, Dock.Left);
        header.Children.Add(left);

        var right = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4, 0, 0, 0) };
        _searchButton = IconButton(Look.Sym.Search, "", ToggleSearch);
        right.Children.Add(_searchButton);
        BuildThumbControls(right, IconButton(Look.Sym.Grid, "", ToggleThumbs));
        _columnsButton = IconButton(Look.Sym.Columns, "", () => ShowColumnMenu(_columnsButton));
        right.Children.Add(_columnsButton);
        _analystButton = IconButton(Look.Sym.Shield, L.T("Widok analityka"), ToggleAnalystView, Cmd.Analyst);
        right.Children.Add(_analystButton);
        var refreshButton = IconButton(Look.Sym.Refresh, L.T("Odśwież"), HardRefresh, Cmd.Refresh);
        refreshButton.Margin = new Thickness(0);
        right.Children.Add(refreshButton);
        _pathBox.Height = 32;
        _pathBox.VerticalContentAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(right, Dock.Right);
        header.Children.Add(right);
        // Bardzo wąski panel (np. 3x3 z otwartymi ulubionymi): przyciski, które się nie mieszczą, przechodzą do menu „⋯”
        // (chowane w tej kolejności: najpierw te, które mają też skrót).
        var overflow = new (Control Button, Action Run)[]
        {
            (refreshButton, HardRefresh), (homeButton, GoHome), (_searchButton, ToggleSearch),
            (_columnsButton, () => ShowColumnMenu(_moreButton)), (_analystButton, ToggleAnalystView), (_viewButton, ToggleThumbs),
        };
        _moreButton = IconButton(Look.Sym.Navigation, L.T("Więcej"), () =>
        {
            var cm = new ContextMenu();
            foreach (var (button, run) in overflow.Reverse())
            {
                if (!_overflow.Contains(button)) continue;
                var mi = new MenuItem { Header = ToolTip.GetTip(button), IsEnabled = button.IsEnabled }; // dymek szarego mówi, dlaczego
                mi.Click += (_, _) => Dispatcher.UIThread.Post(run); // po zamknięciu tego menu („Kolumny” otwierają następne)
                cm.Items.Add(mi);
            }
            cm.Open(_moreButton);
        });
        _moreButton.Content = new TextBlock { Text = "⋯", FontSize = 16 };
        _moreButton.Margin = new Thickness(0);
        _moreButton.IsVisible = false;
        right.Children.Add(_moreButton);
        var optional = overflow.Select(o => o.Button).ToArray();
        _fitHeader = () => Dispatcher.UIThread.Post(() => FitHeader(header, left, right, optional), DispatcherPriority.Render);
        header.SizeChanged += (_, e) =>
        {
            if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) >= 1) _fitHeader();
        };

        // ---------------- wyszukiwanie
        var lens = Look.Symbol(Look.Sym.Search, 16, Look.AccentText);
        lens.Margin = new Thickness(8, 0, 0, 0);
        _searchBox = new TextBox { Height = 32, VerticalContentAlignment = VerticalAlignment.Center, InnerLeftContent = lens };
        MarkSearchBox(_searchBox);
        _searchBox.TextChanged += (_, _) =>
        {
            if (_suppressSearch) return;
            _searchTimer.Stop();
            // D19: szukanie w treści czyta pliki z dysku - dłuższa pauza niż przy filtrze nazw.
            _searchTimer.Interval = TimeSpan.FromMilliseconds(_searchScope?.SelectedIndex == ContentScope ? ContentSearchDelayMs : NameSearchDelayMs);
            _searchTimer.Start();
        };
        _searchBox.KeyDown += SearchBox_KeyDown;
        _searchScope = new ComboBox
        {
            ItemsSource = new[] { L.T("Ten folder"), L.T("Z podfolderami"), L.T("Cały komputer"), L.T("W treści plików") },
            SelectedIndex = 0,
            Width = 210,
            Height = 32,
            ItemTemplate = Pieces.ShortText,
            Margin = new Thickness(6, 0, 0, 0),
        };
        _searchScope.SelectionChanged += (_, _) =>
        {
            if (Searching) RunSearch();
        };
        ToolTip.SetTip(_searchScope, L.T("Gdzie szukać"));
        var filters = FilterButton();
        var closeSearch = new Button { Content = "✕", Width = 32, Height = 32, Padding = new Thickness(0), Margin = new Thickness(6, 0, 0, 0), HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(closeSearch, L.T("Zakończ szukanie i pokaż ścieżkę (Esc)"));
        closeSearch.Click += (_, _) => CloseSearch(reload: true);
        // W wąskim panelu pole i zakres dzielą się miejscem (stała szerokość zakresu zostawiała na wpisywanie kilka pikseli).
        _searchBar = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto") };
        // układ: szerokość zakresu zależy tylko od szerokości panelu, nie od treści
        _searchBar.SizeChanged += (_, e) => _searchScope.Width = Math.Clamp(Math.Floor((e.NewSize.Width - 110) / 2), 60, 210); // 110: „Filtry” i „✕”
        Grid.SetColumn(_searchScope, 1);
        Grid.SetColumn(filters, 2);
        Grid.SetColumn(closeSearch, 3);
        _searchBar.Children.Add(_searchBox);
        _searchBar.Children.Add(_searchScope);
        _searchBar.Children.Add(filters);
        _searchBar.Children.Add(closeSearch);
        _pathRow = new Variants(_pathBox, _searchBar) { Height = 32, Margin = new Thickness(0, 0, 0, 6) };
        var headerWrap = new StackPanel { Margin = new Thickness(8, 8, 8, 6), Children = { _pathRow, header } };

        // ---------------- lista
        _grid = new DataGrid
        {
            AutoGenerateColumns = false,
            IsReadOnly = true,
            SelectionMode = DataGridSelectionMode.Extended,
            CanUserSortColumns = true,
            CanUserReorderColumns = false,
            CanUserResizeColumns = true,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            GridLinesVisibility = DataGridGridLinesVisibility.None,
            RowHeight = 28,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
        };
        // Odstęp wokół listy: zawsze jest gdzie kliknąć (PPM = menu bieżącego folderu), nawet przy pełnej liście.
        // Obsługa myszy listy jest na tym obramowaniu (tunel przechodzi przez nie), więc odstęp działa jak puste miejsce.
        var gridHost = new Border
        {
            Background = Brushes.Transparent,
            Margin = new Thickness(4, 0, 4, 0),
            Padding = new Thickness(8, 2, 8, 4),
            Child = _grid,
        };
        BuildColumns();
        // Wycięte (Ctrl+X): wyszarzone do wklejenia. Folder, do którego trafią przeciągane pliki: podświetlony.
        _grid.Styles.Add(new Style(x => x.OfType<DataGridRow>())
        {
            Setters =
            {
                new Setter(Visual.OpacityProperty, new MultiBinding
                {
                    Bindings = { new Binding(nameof(FileItem.IsCut)), new Binding(nameof(FileItem.IsHidden)) },
                    Converter = RowOpacity,
                }),
                new Setter(DataGridRow.BackgroundProperty, new Binding(nameof(FileItem.IsDropTarget)) { Converter = DropBackground }),
            },
        });
        _grid.Sorting += Grid_Sorting;
        _grid.SelectionChanged += (_, _) =>
        {
            if (!_bulkSelection) InfoChanged?.Invoke(this);
        };
        _grid.DoubleTapped += Grid_DoubleTapped;
        _grid.LoadingRow += (_, e) =>
        {
            if (NeedsAnalysis && e.Row.DataContext is FileItem f && _analysisCts != null)
                AnalysisWorker.Instance.Enqueue(f, false, _analysisCts.Token, Post);
        };
        gridHost.AddHandler(PointerPressedEvent, Grid_PointerPressed, RoutingStrategies.Tunnel);
        gridHost.AddHandler(PointerMovedEvent, Grid_PointerMoved, RoutingStrategies.Tunnel);
        gridHost.AddHandler(PointerReleasedEvent, Grid_PointerReleased, RoutingStrategies.Tunnel);
        _grid.AddHandler(KeyDownEvent, Grid_KeyDown, RoutingStrategies.Tunnel);
        _grid.AddHandler(TextInputEvent, Grid_TextInput, RoutingStrategies.Tunnel);

        // ---------------- etykieta przeciągania
        _dragText = new TextBlock { Foreground = Look.OnAccent, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.PathSegmentEllipsis, MaxWidth = 420 };
        _dragLabel = new Slot(new Border { Background = Look.Accent, CornerRadius = new CornerRadius(5), Padding = new Thickness(9, 4), Child = _dragText });
        _overlay = new Canvas { IsHitTestVisible = false };
        _overlay.Children.Add(_dragLabel);

        var body = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        var thumbs = BuildThumbList(gridHost);
        // Lista, miniatury, kolumny boczne i komunikat stoją w tym samym miejscu, więc żadne nie przesuwa pozostałych.
        _listSlot = new Slot(gridHost, shown: true);
        _thumbSlot = new Slot(thumbs);
        BuildColumnView();
        _center = new Panel { Children = { _parentColumns, _childColumn, _listSlot, _thumbSlot, _message } };
        InitMessage();
        var strip = BuildStrip();
        Grid.SetRow(_center, 1);
        Grid.SetRow(strip, 2);
        Grid.SetRowSpan(_overlay, 3);
        Grid.SetRowSpan(_renameCanvas, 3);
        body.Children.Add(headerWrap);
        body.Children.Add(_center);
        body.Children.Add(strip);
        body.Children.Add(_renameCanvas);
        body.Children.Add(_overlay);
        InitInlineRename();

        _frame = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1.5),
            Background = Look.Card,
            BorderBrush = Look.Stroke,
            Child = body,
        };
        Content = _frame;

        // ---------------- zdarzenia panelu
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            Activate();
            var props = e.GetCurrentPoint(this).Properties;
            if (props.IsXButton1Pressed || props.IsXButton2Pressed)
            {
                if (props.IsXButton1Pressed) GoBack(); else GoForward();
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        GotFocus += (_, _) => Activate();
        SizeChanged += (_, _) => UpdateColumns();

        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, Pane_DragOver);
        AddHandler(DragDrop.DragEnterEvent, Pane_DragOver);
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => HideDragLabel());
        AddHandler(DragDrop.DropEvent, Pane_Drop);
        AnyDragFinished += HideDragLabel;

        _refreshTimer.Tick += (_, _) =>
        {
            _refreshTimer.Stop();
            if (_inlineItem != null)
            {
                // Trwa wpisywanie nazwy: odświeżenie przebudowałoby listę pod polem edycji - poczekaj.
                _refreshTimer.Start();
                return;
            }
            if (!IsShown)
            {
                _dirty = true;
                return;
            }
            _ = LoadAsync();
        };
        _searchTimer.Tick += (_, _) =>
        {
            _searchTimer.Stop();
            RunSearch();
        };
        _resortTimer.Tick += (_, _) =>
        {
            _resortTimer.Stop();
            ApplySort(SelectedPaths.ToHashSet());
        };
        AnalysisWorker.Instance.Updated += OnAnalysisUpdated;

        var start = new[] { State.CurrentPath, State.HomePath, KnownPaths.Profile }
            .FirstOrDefault(p => KnownPaths.IsVirtualPlace(p) || RemotePath.IsRemote(p) || (!string.IsNullOrWhiteSpace(p) && (Gvfs.Contains(p) ? Gvfs.IsMounted(p) : Directory.Exists(p) || Archives.IsInside(p)))) ?? KnownPaths.Profile;
        NavigateTo(start, addHistory: false);
    }

    void Post(Action action) => Dispatcher.UIThread.Post(action);

    // =====================================================================
    // Kolumny
    // =====================================================================

    static readonly IValueConverter GeometryConv = new FuncValueConverter<object?, Geometry?>(o => Look.GeometryFor(o as FileItem));
    static readonly IValueConverter BrushConv = new FuncValueConverter<object?, IBrush?>(o => Look.BrushFor(o as FileItem));
    static readonly IValueConverter PermConv = new FuncValueConverter<object?, string?>(o =>
        o is FileItem { IsDrive: false } f ? Desktop.Permissions(f.FullPath) : "");
    static readonly IValueConverter OwnerConv = new FuncValueConverter<object?, string?>(o =>
        o is FileItem { IsDrive: false } f && !RemotePath.IsRemote(f.FullPath) ? UnixOwner.Of(f.FullPath) : "");

    void BuildColumns()
    {
        var name = new DataGridTemplateColumn
        {
            Header = L.T("Nazwa"),
            // Szerokość w pikselach, dopasowywana do panelu w FitNameColumn. Kolumna „*” w Avalonia DataGrid przy
            // przeciąganiu ściskała kolumny po prawej do zera, a przy zwężaniu rozjeżdżała nagłówki z treścią.
            Width = new DataGridLength(300),
            MinWidth = 160, // z miejscem na znacznik gita, które jest zawsze
            CanUserSort = true,
            SortMemberPath = "Name",
            CellTemplate = new FuncDataTemplate<FileItem>((_, _) =>
            {
                var icon = new AvPath { Width = 16, Height = 16, Stretch = Stretch.Uniform, Margin = new Thickness(4, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
                icon.Bind(AvPath.DataProperty, new Binding { Converter = GeometryConv });
                icon.Bind(Avalonia.Controls.Shapes.Shape.FillProperty, new Binding { Converter = BrushConv });
                var text = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
                text.Bind(TextBlock.TextProperty, new Binding(nameof(FileItem.DisplayName)));
                // Pod polem zmiany nazwy w miejscu napis znika, żeby nie prześwitywał.
                text.Bind(Visual.OpacityProperty, new Binding(nameof(FileItem.IsRenaming)) { Converter = RenamingOpacity });
                var bar = new ProgressBar { Height = 3, MinHeight = 3, MinWidth = 140, Minimum = 0, Maximum = 1, Margin = new Thickness(0, 2, 0, 0) };
                bar.Bind(RangeBase.ValueProperty, new Binding(nameof(FileItem.DriveUsage)));
                bar.Bind(IsVisibleProperty, new Binding(nameof(FileItem.IsDrive)));
                var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                texts.Children.Add(text);
                texts.Children.Add(bar);
                // Znacznik gita ma stałe miejsce przy prawym brzegu kolumny, jak w Windows: przychodzi po chwili i nie może skrócić nazwy.
                var git = GitMark();
                DockPanel.SetDock(git, Dock.Right);
                return new DockPanel { VerticalAlignment = VerticalAlignment.Center, Children = { git, new ShrinkRow(texts, icon, texts, LabelMark()) } };
            }, supportsRecycling: true),
        };
        Add(name, "Name", L.T("Nazwa"));

        DataGridTextColumn Text(string key, string header, string binding, double width, bool mono = false)
        {
            var c = new DataGridTextColumn
            {
                Header = header,
                Binding = new Binding(binding),
                Width = new DataGridLength(width),
                CanUserSort = true,
                SortMemberPath = key,
                IsVisible = false,
            };
            if (mono) c.FontFamily = new FontFamily("monospace");
            Add(c, key, header);
            return c;
        }

        Text("Folder", L.T("Folder"), nameof(FileItem.ParentFolderText), 220);
        Text("Match", L.T("Trafienie"), nameof(FileItem.Match), 320);
        _dateColumn = new DateColumn { Width = new DataGridLength(DateColumn.WideWidth), CanUserSort = true, SortMemberPath = "Modified", IsVisible = false };
        Add(_dateColumn, "Modified", L.T("Data modyfikacji"));
        Text("Created", L.T("Data utworzenia"), nameof(FileItem.CreatedText), 135);
        Text("Type", L.T("Typ"), nameof(FileItem.TypeName), 110);
        Text("Size", L.T("Rozmiar"), nameof(FileItem.SizeText), 105);

        var perms = new DataGridTemplateColumn
        {
            Header = L.T("Uprawnienia"),
            Width = new DataGridLength(115),
            CanUserSort = false,
            SortMemberPath = "Attributes",
            IsVisible = false,
            CellTemplate = new FuncDataTemplate<FileItem>((_, _) =>
            {
                var t = new TextBlock { FontFamily = new FontFamily("monospace"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0) };
                t.Bind(TextBlock.TextProperty, new Binding { Converter = PermConv });
                return t;
            }, supportsRecycling: true),
        };
        Add(perms, "Attributes", L.T("Uprawnienia"));
        var owner = new DataGridTemplateColumn
        {
            Header = L.T("Właściciel"),
            Width = new DataGridLength(130),
            CanUserSort = false,
            IsVisible = false,
            CellTemplate = new FuncDataTemplate<FileItem>((_, _) =>
            {
                var t = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0) };
                t.Bind(TextBlock.TextProperty, new Binding { Converter = OwnerConv });
                return t;
            }, supportsRecycling: true),
        };
        Add(owner, "Owner", L.T("Właściciel"));

        // „?.”: bez analizy pliku (A = null) każda komórka zgłaszałaby błąd wiązania do dziennika systemu.
        Text("Sha256", "SHA-256", "A?.Sha256Text", 150, mono: true);
        Text("Sha1", "SHA-1", "A?.Sha1Text", 300, mono: true);
        Text("Md5", "MD5", "A?.Md5Text", 250, mono: true);
        Text("Motw", L.T("Pochodzenie"), "A?.MotwText", 200);
        Text("Ads", L.T("Dodatkowe dane"), "A?.AdsText", 130);
        Text("Entropy", L.T("Entropia"), "A?.EntropyText", 80);

        void Add(DataGridColumn c, string key, string header)
        {
            _keys[c] = key;
            _widths[key] = c.Width.Value;
            _headers[c] = header;
            _grid.Columns.Add(c);
        }
    }

    readonly HashSet<Control> _overflow = new(); // przyciski nagłówka schowane do „⋯”
    Button _moreButton = null!;
    Action? _fitHeader;

    /// <summary>
    /// Które przyciski mieszczą się w nagłówku. Zależy tylko od szerokości panelu: folder, widok i treść listy niczego
    /// tu nie zmieniają (suwak miniatur ma swoje miejsce także na liście).
    /// </summary>
    void FitHeader(DockPanel header, Panel left, Panel right, Control[] optional)
    {
        const double button = 38, slider = 96;
        bool roomForSlider = Bounds.Width > 430;
        double free = header.Bounds.Width - left.Margin.Right - right.Margin.Left
                      - button * (left.Children.Count + right.Children.Count - 2) - (roomForSlider ? slider : 0);
        if (free < 0) free -= button;
        _overflow.Clear();
        foreach (var c in optional)
        {
            bool hide = free < 0;
            if (hide)
            {
                free += button;
                _overflow.Add(c);
            }
            c.IsVisible = !hide; // układ: zależy tylko od szerokości panelu
        }
        _thumbSliderSlot.IsVisible = roomForSlider; // układ: zależy tylko od szerokości panelu
        _moreButton.IsVisible = _overflow.Count > 0; // układ: zależy tylko od szerokości panelu
    }

    /// <summary>Przyciski nagłówka, które teraz nic by nie zrobiły, są szare i mówią dlaczego.</summary>
    void UpdateHeaderButtons()
    {
        var here = IsTrash ? L.T("w Koszu") : L.T("w widoku „Ten komputer”");
        Set(_backButton, _back.Count > 0, () => Keys.Map.Tip(L.T("Wstecz"), Cmd.Back), L.T("Wstecz: nie ma wcześniejszego folderu"));
        Set(_forwardButton, _forward.Count > 0, () => Keys.Map.Tip(L.T("Naprzód"), Cmd.Forward), L.T("Naprzód: nie ma następnego folderu, działa po „Wstecz”"));
        Set(_upButton, UpFolder() != null, () => Keys.Map.Tip(L.T("Folder wyżej"), Cmd.Up), L.T("Folder wyżej: tu go nie ma, to początek"));
        Set(_searchButton, !IsThisPc, () => Keys.Map.First(Cmd.Search) is { } key ? L.T($"Szukaj ({key.Label} albo zacznij pisać)") : L.T("Szukaj (zacznij pisać na liście)"), L.F("Szukanie nie działa {0}. Wejdź do folderu.", here));
        Set(_columnsButton, !IsPlace, () => L.T("Kolumny w tym panelu (też prawy klik na nagłówku listy)"), L.F("Kolumny są {0} stałe.", here));
        Set(_analystButton, !IsPlace, () => Keys.Map.Tip(L.T("Widok analityka"), Cmd.Analyst), L.F("Widok analityka nie działa {0}. Wejdź do folderu.", here));
        Set(_viewButton, !IsPlace, () => _thumbMode ? L.T("Lista szczegółów (zapamiętane dla tego folderu)") : L.T("Miniatury (zapamiętane dla tego folderu)"), L.F("Miniatur nie ma {0}. Wejdź do folderu.", here));

        void Set(Button button, bool works, Func<string> tip, string why)
        {
            // Szary przycisk traci klawiaturę, a po niej milkną strzałki i Backspace: przechodzi na listę.
            bool refocus = !works && button.IsKeyboardFocusWithin;
            button.IsEnabled = works;
            Keys.SetTip(button, () => works ? tip() : why);
            if (refocus) FocusList();
        }
    }

    /// <summary>Jak w Windows: włączony widok i otwarte szukanie = ramka w kolorze akcentu, 2 px.</summary>
    static void MarkButton(Button button, bool on)
    {
        if (on)
        {
            button.BorderBrush = Look.AccentText;
            button.BorderThickness = new Thickness(2); // układ: przycisk ma stałą szerokość i wysokość
        }
        else
        {
            button.ClearValue(BorderBrushProperty);
            button.ClearValue(BorderThicknessProperty);
        }
    }

    /// <summary>W wąskim panelu sam dzień i krótszy nagłówek: miejsce jest potrzebne nazwie, a cała data stoi w dymku.</summary>
    sealed class DateColumn : DataGridTextColumn
    {
        public const double WideWidth = 160, NarrowWidth = 114;
        bool _narrow;

        public DateColumn() => Binding = new Binding(nameof(FileItem.ModifiedText));

        public bool Narrow
        {
            get => _narrow;
            set
            {
                if (_narrow == value) return;
                _narrow = value;
                Width = new DataGridLength(value ? NarrowWidth : WideWidth);
                Binding = new Binding(value ? nameof(FileItem.ModifiedDay) : nameof(FileItem.ModifiedText)); // buduje komórki od nowa
            }
        }

        protected override Control GenerateElement(DataGridCell cell, object dataItem)
        {
            var text = base.GenerateElement(cell, dataItem);
            if (_narrow) text.Bind(ToolTip.TipProperty, new Binding(nameof(FileItem.ModifiedText)));
            return text;
        }
    }

    DateColumn _dateColumn = null!;

    const double SizeWidth = 105, NarrowSizeWidth = 96;

    void UpdateColumns()
    {
        bool pc = IsThisPc;
        bool trash = IsTrash;
        var visible = State.GetActiveColumns();
        double w = Bounds.Width;
        bool changed = w != _columnsWidth;
        _columnsWidth = w;
        bool narrow = !State.AnalystView && w > 0 && w < ColumnFit.Wide;
        _dateColumn.Narrow = narrow;
        double sizeWidth = narrow ? NarrowSizeWidth : SizeWidth;
        double WidthOf(string key) => key switch
        {
            "Size" => sizeWidth,
            "Modified" when narrow => DateColumn.NarrowWidth,
            _ => _widths[key],
        };
        bool content = _searchScope.SelectedIndex == ContentScope;
        // Folder i trafienie to treść wyników szukania: są zawsze, a miejsce oddają im pozostałe kolumny.
        var hidden = pc || trash || State.AnalystView || w <= 0 ? []
            : ColumnFit.Hidden(w - PaneEdge - ListEdge, visible, WidthOf, _resultsMode ? WidthOf("Folder") + (content ? WidthOf("Match") : 0) : 0);
        foreach (var (col, key) in _keys)
        {
            bool show = key switch
            {
                "Name" => true,
                "Folder" => _resultsMode || trash,
                "Match" => _resultsMode && content,
                _ => visible.Contains(key) && !hidden.Contains(key),
            };
            if (ColumnViewActive) show = key == "Name";
            else if (pc) show = key is "Name" or "Type" or "Size";
            else if (trash) show = key is "Name" or "Folder" or "Modified" or "Size" || key == "Type" && (w <= 0 || w >= 700);
            if (col.IsVisible != show) changed = true;
            col.IsVisible = show;
            if (key == "Size") col.Width = new DataGridLength(pc ? 190 : sizeWidth);
            var header = key == "Size" && pc ? L.T("Wolne miejsce")
                : trash && key == "Folder" ? L.T("Oryginalne miejsce")
                : trash && key == "Modified" ? narrow ? L.T("Usunięto") : L.T("Data usunięcia")
                : narrow && key == "Modified" ? L.T("Data")
                : _headers[col];
            col.Header = !pc && key == State.SortBy ? GridSort.Marked(header, State.SortDescending) : header;
        }
        MarkButton(_analystButton, State.AnalystView);

        if (changed && !_refitPending)
        {
            _refitPending = true;
            Dispatcher.UIThread.Post(() =>
            {
                _refitPending = false;
                FitNameColumn();
            }, DispatcherPriority.Background);
        }
    }

    /// <summary>
    /// Nazwa wypełnia miejsce, którego nie zajmują inne kolumny - dopóki użytkownik sam nie zmieni jej szerokości
    /// (wtedy zostaje jego szerokość, a gdy kolumny nie mieszczą się w panelu, lista przewija się w poziomie).
    /// </summary>
    void FitNameColumn()
    {
        var name = _grid.Columns[0];
        if (_nameAutoWidth is double auto && Math.Abs(name.Width.Value - auto) > 0.5) return; // ustawiona ręcznie
        double avail = _grid.Bounds.Width;
        if (avail <= 0) return;
        double others = _grid.Columns.Where(c => c != name && c.IsVisible).Sum(c => c.Width.IsAbsolute ? c.Width.Value : c.ActualWidth);
        double w = Math.Max(name.MinWidth, Math.Floor(avail - others - ListEdge));
        _nameAutoWidth = w;
        name.Width = new DataGridLength(w);
    }

    /// <summary>Ramka i marginesy panelu wokół listy.</summary>
    const double PaneEdge = 28;
    /// <summary>Pasek przewijania nad listą.</summary>
    const double ListEdge = 14;

    /// <summary>Szerokość Nazwy ustawiona ostatnio przez program; null - jeszcze nie dopasowana.</summary>
    double? _nameAutoWidth;

    double _columnsWidth;
    bool _refitPending;


    // =====================================================================
    // Aktywność i widoczność
    // =====================================================================

    public bool IsActivePane
    {
        get => _isActive;
        set
        {
            _isActive = value;
            _frame.BorderBrush = value ? Look.AccentText : Look.Stroke;
        }
    }

    void Activate()
    {
        if (!_isActive) Activated?.Invoke(this);
    }

    public void FocusList()
    {
        if (!_thumbMode)
        {
            _grid.Focus();
            return;
        }
        FocusThumbs();
        // Zaraz po przełączeniu z listy kafelków jeszcze nie ma i nie ma czego wskazać.
        if (!_thumbs.IsKeyboardFocusWithin) Dispatcher.UIThread.Post(FocusThumbs, DispatcherPriority.Loaded);
    }

    void FocusThumbs()
    {
        if (!_thumbMode) return;
        if (_thumbs.ContainerFromIndex(Math.Max(0, _thumbs.SelectedIndex)) is { } tile) tile.Focus();
        else _thumbs.Focus();
    }

    public void SetShown(bool shown)
    {
        if (IsShown == shown) return;
        IsShown = shown;
        if (shown)
        {
            if (_dirty)
            {
                _dirty = false;
                Refresh();
            }
        }
        else
        {
            _refreshTimer.Stop();
            _analysisCts?.Cancel();
            _deepCts?.Cancel();
        }
    }

    /// <summary>Folder, którego zawartość jest na liście.</summary>
    string? _listedPath;

    /// <summary>
    /// Po przejściu do innego folderu, póki się wczytuje (wolny dysk, serwer), widać jeszcze starą listę, a pasek adresu
    /// pokazuje już nowy folder - Delete, F2 czy F6 nie mogą działać na tym, co zaraz zniknie.
    /// </summary>
    bool ListIsStale => _listedPath != null && !PathUtil.SamePath(_listedPath, State.CurrentPath);

    public IReadOnlyList<string> SelectedPaths => SelectedFileItems.Select(i => i.FullPath).ToList();
    List<FileItem> SelectedFileItems => ListIsStale ? new() : _grid.SelectedItems.Cast<FileItem>().ToList();

    /// <summary>Dla okienka podglądu: jedyny zaznaczony element (albo null) i liczba zaznaczonych.</summary>
    public FileItem? SingleSelected => !ListIsStale && _grid.SelectedItems.Count == 1 ? _grid.SelectedItem as FileItem : null;
    public int SelectedCount => ListIsStale ? 0 : _grid.SelectedItems.Count;

    public string InfoText
    {
        get
        {
            var text = Fmt.Count(_shown.Count);
            if (_resultsMode) text = L.T($"Wyniki: {text}");
            else if (_filter.Length > 0) text = L.T($"{text} (z {_folderItems.Count})");
            int sel = _grid.SelectedItems.Count;
            if (sel > 0)
            {
                long size = _grid.SelectedItems.Cast<FileItem>().Sum(i => i.Size ?? 0);
                text = size > 0 ? L.T($"{text} · zaznaczono {sel} ({Fmt.Size(size)})") : L.T($"{text} · zaznaczono {sel}");
            }
            // Komunikat zamiast listy (np. anulowane połączenie) - wtedy nikt nie jest zalogowany.
            return !_failed && RemotePath.LoginInfo(State.CurrentPath) is { } login ? $"{login} · {text}" : text;
        }
    }

    public void Shutdown()
    {
        AnyDragFinished -= HideDragLabel;
        _sizesCts?.Cancel();
        AnalysisWorker.Instance.Updated -= OnAnalysisUpdated;
        _loadCts?.Cancel();
        _analysisCts?.Cancel();
        _deepCts?.Cancel();
        _searchCts?.Cancel();
        _refreshTimer.Stop();
        _searchTimer.Stop();
        _resortTimer.Stop();
        _watcher?.Dispose();
        _watcher = null;
        DisposeTrashWatchers();
    }

    public void Refresh()
    {
        if (!IsShown)
        {
            _dirty = true;
            return;
        }
        _ = LoadAsync();
    }

    /// <summary>Komunikat zamiast listy (błąd, brak połączenia).</summary>
    public bool ShowsError => _failed;

    /// <summary>F5 przy komunikacie: obsługuje okno, bo ukryta lista go nie dostanie.</summary>
    public void Retry() => HardRefresh();

    /// <summary>F5 / przycisk odśwież: także rozmiary folderów liczone od nowa.</summary>
    void HardRefresh()
    {
        _awaitingConnect = false; // F5 łączy, także z pytaniem o hasło
        if (App.Config.ShowFolderSizes && !IsThisPc)
        {
            FolderSizes.Invalidate(State.CurrentPath);
            foreach (var i in _folderItems) i.FolderSize = null;
        }
        Refresh();
        StartFolderSizes();
    }

    CancellationTokenSource? _sizesCts;

    /// <summary>Widok → Rozmiary folderów: liczy w tle rozmiary folderów bieżącej listy (po kolei, przerywane przy zmianie folderu).</summary>
    public void StartFolderSizes()
    {
        _sizesCts?.Cancel();
        _sizesCts = null;
        if (!App.Config.ShowFolderSizes)
        {
            foreach (var i in _folderItems) { i.FolderSize = null; i.SizePending = false; }
            if (State.SortBy == "Size") ApplySort(SelectedPaths.ToHashSet());
            return;
        }
        if (!IsShown || IsThisPc || IsRemote || IsArchive || _resultsMode) return;
        var items = _folderItems;
        if (!items.Any(FolderSizes.Measurable)) return;
        var cts = new CancellationTokenSource();
        _sizesCts = cts;
        _ = Task.Run(async () =>
        {
            await FolderSizes.FillAsync(items, a => Dispatcher.UIThread.Post(a), cts.Token);
            if (cts.IsCancellationRequested) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (!cts.IsCancellationRequested && State.SortBy == "Size" && ReferenceEquals(items, _folderItems)) ApplySort(SelectedPaths.ToHashSet());
            });
        });
    }

    public void RefreshIfThisPc()
    {
        if (IsThisPc) Refresh();
    }

    /// <summary>
    /// Folder serwera nie zgłasza zmian: odświeżenie w tle (co 30 s, po powrocie do okna, po synchronizacji).
    /// Tylko przy otwartej sesji (bez pytania o hasło), przez ten sam licznik co obserwator folderu lokalnego,
    /// więc czeka na koniec wpisywania nazwy, zachowuje zaznaczenie i nie przebudowuje listy bez zmian.
    /// </summary>
    public void RefreshIfRemote()
    {
        if (IsShown && !_resultsMode && RemoteAutoRefresh.CanRefresh(State.CurrentPath)) ScheduleRefresh();
    }

    // =====================================================================
    // Nawigacja
    // =====================================================================

    public bool NavigateTo(string path, bool addHistory = true, string? selectName = null)
    {
        string full;
        var trimmed = path.Trim().Trim('"');
        if (trimmed.StartsWith("~")) trimmed = KnownPaths.Profile + trimmed[1..];
        // Wpisana w pasek adresu nazwa widoku: polska (i18n: bez tłumaczenia) albo w bieżącym języku.
        if (KnownPaths.IsThisPc(trimmed) || trimmed.Equals("Ten komputer", StringComparison.CurrentCultureIgnoreCase)
            || trimmed.Equals(L.T("Ten komputer"), StringComparison.CurrentCultureIgnoreCase))
        {
            full = KnownPaths.ThisPc;
        }
        else if (KnownPaths.IsTrashAddress(trimmed) || trimmed.Equals("Kosz", StringComparison.CurrentCultureIgnoreCase) // i18n: bez tłumaczenia
                 || trimmed.Equals(L.T("Kosz"), StringComparison.CurrentCultureIgnoreCase))
        {
            full = KnownPaths.Trash;
        }
        else if (RemotePath.IsRemote(trimmed))
        {
            // Serwer: sprawdzi LoadAsync (w tle, z pytaniem o hasło albo klucz hosta).
            if (RemotePath.Canonical(trimmed) is not { } canonical) return false;
            full = canonical;
        }
        else
        {
            try { full = PathUtil.Normalize(Environment.ExpandEnvironmentVariables(trimmed)); }
            catch { return false; }
            // gvfs (FUSE) potrafi zawisnąć przy niedostępnym serwerze: nie sprawdzamy w wątku UI, błąd pokaże ładowanie.
            if (!Gvfs.Contains(full) && !Directory.Exists(full) && !Archives.IsInside(full)) return false;
        }

        if (addHistory && !string.IsNullOrEmpty(State.CurrentPath) && !PathUtil.SamePath(State.CurrentPath, full))
        {
            _back.Push(State.CurrentPath);
            _forward.Clear();
        }

        if (_inlineItem != null) EndInlineRename(commit: true, refocus: false); // zmiana nazwy należy do starego folderu
        CloseSearch(reload: false);
        _offer = null; // propozycja dotyczyła starego miejsca
        _deepCts?.Cancel();
        State.CurrentPath = full;
        (State.SortBy, State.SortDescending) = SortPrefs.For(Cfg, full);
        ShowPath();
        if (IsTrash)
        {
            SetupTrashWatchers();
        }
        else if (IsThisPc || IsRemote || IsArchive)
        {
            _watcher?.Dispose();
            _watcher = null;
            DisposeTrashWatchers();
        }
        else
        {
            SetupWatcher(full);
        }
        UpdateColumns();
        UpdateHeaderButtons();
        UpdateStrip();
        _ = LoadAsync(navigation: true, selectName: selectName);
        StateChanged?.Invoke();
        return true;
    }

    public void GoBack() => Step(_back, _forward);

    public void GoForward() => Step(_forward, _back);

    // Wstecz / Dalej: bieżący folder trafia na drugi stos dopiero, gdy przejście się udało (usunięte foldery pomijane).
    void Step(Stack<string> from, Stack<string> to)
    {
        var current = State.CurrentPath;
        while (from.Count > 0)
            if (NavigateTo(from.Pop(), addHistory: false))
            {
                if (!string.IsNullOrEmpty(current)) to.Push(current);
                break;
            }
        UpdateHeaderButtons();
    }

    /// <summary>Folder wyżej: na serwerze i w archiwum też, nad „/” jest „Ten komputer”. Null: wyżej nic nie ma.</summary>
    string? UpFolder()
    {
        if (IsPlace) return null;
        if (IsRemote) return RemotePath.Parent(State.CurrentPath);
        return Directory.GetParent(State.CurrentPath)?.FullName ?? KnownPaths.ThisPc;
    }

    public void GoUp()
    {
        if (UpFolder() is not { } up) return;
        var name = IsRemote ? RemotePath.Name(State.CurrentPath) : KnownPaths.IsThisPc(up) ? State.CurrentPath : Path.GetFileName(State.CurrentPath);
        if (NavigateTo(up, selectName: name) || IsRemote) return;
        // Folder wyżej też zniknął (odłączony dysk, usunięte drzewo): pierwszy, który jeszcze jest.
        var parent = Directory.GetParent(up);
        while (parent != null && !parent.Exists) parent = parent.Parent;
        NavigateTo(parent?.FullName ?? KnownPaths.ThisPc);
    }

    public void GoHome()
    {
        if (!NavigateTo(State.HomePath)) App.Ops.Warn(L.T($"Folder startowy panelu nie istnieje:\n{State.HomePath}\n\nWejdź do innego folderu i wybierz w menu prawego przycisku „Ustaw jako folder startowy panelu”."));
    }

    /// <summary>Podłączenie udziału SMB wpisanego w pasek (ustawia okno główne): adres udziału → katalog gvfs albo null.</summary>
    public static Func<string, Task<string?>>? MountSmb { get; set; }

    void PathBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            var text = _pathBox.Text ?? "";
            // smb://serwer/udział i \\serwer\udział (adres z Windows): podłączenie przez gvfs, jak w Nemo.
            if (TypedAddress.TryParseSmb(text, out var share, out var sub))
            {
                _ = OpenSmbAsync(share, sub);
                return;
            }
            // Serwer plików bez zapisanego hosta: okno nowego hosta z polami z adresu, po zapisie - ten adres.
            if (TypedAddress.UnsavedServer(text, Remote.Connections?.Invoke() ?? Array.Empty<RemoteConnection>()) is { } found)
            {
                _ = SaveServerAndOpenAsync(found, text);
                return;
            }
            text = TypedAddress.Resolve(text, out var unknown);
            if (unknown != null)
            {
                App.Ops.Warn(unknown);
                return;
            }
            if (NavigateTo(ExpandHome(text))) _grid.Focus();
            else App.Ops.Warn(L.T($"Folder nie istnieje:\n{_pathBox.Text}"));
        }
        else if (e.Key == Key.Escape)
        {
            ShowPath();
            _grid.Focus();
            e.Handled = true;
        }
    }

    /// <summary>
    /// Adres serwera bez zapisanego hosta: okno hosta z wypełnionymi polami, po zapisie otwiera wpisany adres
    /// (a gdy w oknie zmieniono użytkownika albo port - folder startowy zapisanego połączenia).
    /// </summary>
    async Task SaveServerAndOpenAsync(HostEntry found, string typed)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var saved = await HostActions.SaveFoundAsync(owner, found);
        ShowPath();
        if (saved == null) return;
        var path = TypedAddress.Resolve(typed, out var unknown);
        if (unknown == null && Remote.ConnectionFor(path) != null)
        {
            NavigateTo(path);
            return;
        }
        if (HostEdit.FileMethods(saved).Select(x => x.Connection).LastOrDefault() is not { } c) return;
        try
        {
            NavigateTo(await Remote.StartUriAsync(c));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Ops.Warn(L.T($"Nie można połączyć z {c.Host}.\n{ex.Message}"));
        }
    }

    /// <summary>Bieżący folder to udział SMB (gvfs) bez hosta w „Hosty”: host do zapisania; inaczej null.</summary>
    HostEntry? UnsavedShare()
    {
        if (HostActions.ShareFromGvfsPath(State.CurrentPath) is not { } h || h.Methods.FirstOrDefault() is not { Share: { } share }) return null;
        return App.Hosts.IsLocked || HostEdit.FindSmb(App.Hosts.Database, h.Address, share) == null ? h : null;
    }

    async void SaveShareToHosts()
    {
        if (UnsavedShare() is { } h && TopLevel.GetTopLevel(this) is Window owner) await HostActions.SaveFoundAsync(owner, h);
        UpdateOffer();
    }

    /// <summary>Propozycje pod listą zamknięte krzyżykiem (do ponownego uruchomienia programu).</summary>
    static readonly HashSet<string> OffersDismissed = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>„serwer/udział” bieżącego folderu SMB; null poza udziałem.</summary>
    string? ShareKey() =>
        HostActions.ShareFromGvfsPath(State.CurrentPath) is { } h && h.Methods.FirstOrDefault() is { Share: { } share }
            ? $"{h.Address}/{share}" : null;

    /// <summary>
    /// Propozycja pod listą (jedna naraz): FTP bez szyfrowania, choć serwer umie FTPS → „Przełącz na FTPS”;
    /// udział SMB, którego nie ma w „Hosty” → „Zapisz połączenie w Hostach…”.
    /// </summary>
    void UpdateOffer()
    {
        var path = State.CurrentPath;
        StripOffer? offer = null;
        if (RemotePath.IsRemote(path) && Remote.ConnectionFor(path) is { } c && RemoteProbe.OffersTls(c))
            offer = new($"ftp:{c.Host}:{c.Port}", L.T("Połączenie nie jest szyfrowane"),
                L.T($"Połączenie z {c.Host} idzie zwykłym FTP - hasło i pliki są przesyłane jawnym tekstem. Ten serwer obsługuje szyfrowanie (FTPS)."),
                L.T("Przełącz na FTPS"),
                () => { NavigateTo(RemoteProbe.Apply(c, RemoteProbe.FtpsSuggestion, State.CurrentPath)); });
        else if (!AdminMode.Active && ShareKey() is { } key && UnsavedShare() is { } unsaved)
            offer = App.Hosts.IsLocked || HostEdit.SaveTarget(App.Hosts.Database, unsaved) is not { } host
                ? new(key, L.T("Tego udziału nie ma w Hostach"),
                    L.T($"smb://{key} nie jest zapisany w Hostach - po zapisie otworzysz go jednym kliknięciem z paska bocznego."),
                    L.T("Zapisz połączenie w Hostach…"), SaveShareToHosts)
                : new(key, L.F("Tego udziału nie ma w hoście {0}", host.DisplayName),
                    L.T($"smb://{key} nie jest zapisany w hoście {host.DisplayName} - po dodaniu otworzysz go jednym kliknięciem z paska bocznego."),
                    L.T($"Dodaj do hosta {host.DisplayName}…"), SaveShareToHosts);
        _offer = offer == null || OffersDismissed.Contains(offer.Key) ? null : offer;
        UpdateStrip();
    }

    async Task OpenSmbAsync(string share, string sub)
    {
        var root = Gvfs.PathFor(share) ?? (MountSmb != null ? await MountSmb(share) : null);
        if (root == null)
        {
            ShowPath();
            return;
        }
        var target = sub.Length > 0 ? Path.Combine(root, sub) : root;
        if (NavigateTo(target)) _grid.Focus();
        else App.Ops.Warn(L.T($"Folder nie istnieje:\n{share + "/" + sub}"));
    }

    // =====================================================================
    // Wczytywanie i sortowanie
    // =====================================================================

    /// <summary>
    /// Pierwsze wczytanie panelu (przywrócony stan przy starcie, nowy obszar): serwer bez zapamiętanego hasła nie
    /// wyskakuje z oknem hasła, tylko czeka na „Połącz” (<see cref="_awaitingConnect"/>; odświeżenia w tle go nie łamią).
    /// </summary>
    bool _firstLoad = true, _awaitingConnect, _lockedShown;

    // Bazę odblokowano gdzie indziej (pasek, udostępnianie): panel z komunikatem o blokadzie wczytuje się sam.
    void ReloadAfterUnlock()
    {
        if (!_lockedShown || App.Hosts.IsLocked) return;
        _lockedShown = false;
        _ = LoadAsync(navigation: true);
    }

    async Task LoadAsync(bool navigation = false, string? selectName = null)
    {
        _loadCts?.Cancel();
        var cts = new CancellationTokenSource();
        _loadCts = cts;
        using var done = new CancellationTokenSource();
        _ = ShowLoadingAsync(navigation, done.Token);
        try
        {
            await ReadFolderAsync(cts, navigation, selectName);
        }
        finally
        {
            done.Cancel();
            if (ReferenceEquals(_loadCts, cts) && _reloading)
            {
                _reloading = false;
                UpdateStrip();
            }
        }
    }

    async Task ReadFolderAsync(CancellationTokenSource cts, bool navigation, string? selectName)
    {
        var path = State.CurrentPath;
        bool first = _firstLoad;
        _firstLoad = false;
        if (RemotePath.IsRemote(path) && (first || _awaitingConnect && !navigation)
            && Remote.ConnectionFor(path) is { } waiting && Remote.WouldAskSecret(waiting))
        {
            _awaitingConnect = true;
            ShowError(L.T("Połączenie wymaga hasła"), $"{waiting.User}@{waiting.Host}\n{path}", (L.T("Połącz"), () =>
            {
                _awaitingConnect = false;
                _ = LoadAsync(navigation: true);
            }));
            return;
        }
        _awaitingConnect = false;
        _lockedShown = false;
        if (navigation) _sizesCts?.Cancel();
        // Zaszyfrowana, zablokowana baza: połączenie jest, tylko go nie widać - bez „Brak zapisanego połączenia”.
        if (RemotePath.IsRemote(path) && App.Hosts.IsLocked && Remote.ConnectionFor(path) == null)
        {
            _lockedShown = true;
            ShowError(L.T("Baza hostów jest zablokowana"), L.F("Dane do połączenia są w zaszyfrowanej bazie.\n{0}", path), (L.T("Odblokuj…"), async () =>
            {
                if (await HostsVaultUi.EnsureUnlockedAsync(TopLevel.GetTopLevel(this) as Window)) _ = LoadAsync(navigation: true);
            }));
            return;
        }

        // Folder z „Przypiętych” albo z poprzedniej sesji, a serwera nie ma już w Hostach: mówimy to od razu, z przyciskiem.
        if (RemotePath.IsRemote(path) && Remote.ConnectionFor(path) == null
            && TypedAddress.UnsavedServer(path, Remote.Connections?.Invoke() ?? Array.Empty<RemoteConnection>()) is { } unsavedHost)
        {
            ShowError(L.T("Tego serwera nie ma w Hostach"), L.F("Zapisz połączenie, a folder się otworzy.\n{0}", path),
                (L.T("Zapisz połączenie w Hostach…"), () => _ = SaveServerAndOpenAsync(unsavedHost, path)));
            return;
        }

        List<FileItem> items;
        // Liczy tylko zwykłe wczytanie folderu (nie kosz, dyski, archiwum ani serwer).
        var unreadable = new UnreadableNames(path);
        var hidden = new Skipped();
        try
        {
            items = RemotePath.IsRemote(path)
                ? await EnumerateRemote(path, cts.Token, hidden)
                : await Task.Run(() => KnownPaths.IsThisPc(path) ? EnumerateDrives()
                    : KnownPaths.IsTrash(path) ? EnumerateTrash()
                    : Archives.IsInside(path) ? Archives.ListItems(path, App.Config?.ShowHidden == true)
                    : Enumerate(path, unreadable, cts.Token, hidden), cts.Token);
        }
        catch (ArchivePasswordException)
        {
            // Zaszyfrowana lista (7z z szyfrowanymi nagłówkami): okno hasła, potem wczytanie jeszcze raz.
            if (cts.IsCancellationRequested || !PathUtil.SamePath(path, State.CurrentPath)) return;
            if (await ArchiveUi.WithPasswordAsync(() => Task.Run(() => Archives.ListItems(path, true))))
                await LoadAsync(navigation, selectName);
            else ShowError(L.T("Archiwum jest zaszyfrowane"), path, (L.T("Podaj hasło"), () => _ = LoadAsync(navigation: true)));
            return;
        }
        catch (RemoteCancelledException)
        {
            if (!cts.IsCancellationRequested && PathUtil.SamePath(path, State.CurrentPath))
                ShowError(L.T("Nie połączono z serwerem"), path);
            return;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (RemoteProtocolMismatchException m)
        {
            if (!cts.IsCancellationRequested && PathUtil.SamePath(path, State.CurrentPath))
            {
                if (m.Suggestion is { } s)
                    ShowError(L.T("Nie połączono z serwerem"), m.Message, (L.T($"Zmień na {s.Name} i połącz"), () => NavigateTo(RemoteProbe.Apply(m.Connection, s, path))));
                else ShowError(L.T("Nie połączono z serwerem"), m.Message);
            }
            return;
        }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested && PathUtil.SamePath(path, State.CurrentPath))
            {
                // Udział z „Przypiętych” po ponownym zalogowaniu: nie zginął, tylko nikt go jeszcze nie podłączył.
                if (ex is DirectoryNotFoundException && Gvfs.ShareOf(path) is { } gone && !await Task.Run(() => Gvfs.PathFor(gone.Share) != null))
                {
                    if (PathUtil.SamePath(path, State.CurrentPath))
                        ShowError(L.T("Udział sieciowy nie jest połączony"), gone.Share + (gone.Sub.Length > 0 ? "/" + gone.Sub : ""), (L.T("Połącz"), () => _ = OpenSmbAsync(gone.Share, gone.Sub)));
                    return;
                }
                bool denied = ex is UnauthorizedAccessException;
                var stale = Gvfs.Contains(path) ? await Gvfs.ExplainStaleShareAsync(ex.Message, path) : null;
                if (stale != null)
                {
                    if (PathUtil.SamePath(path, State.CurrentPath)) ShowError(L.T("Nie można otworzyć folderu"), stale);
                    return;
                }
                if (!denied) ShowError(L.T("Nie można otworzyć folderu"), WhyNotOpened(ex, path));
                else if (AdminMode.Available) ShowError(L.T("Brak uprawnień do tego folderu"), path, (L.T("Otwórz jako administrator"), () => OpenAsAdmin(path)));
                else ShowError(L.T("Brak uprawnień do tego folderu"), path);
            }
            return;
        }
        if (cts.IsCancellationRequested || !PathUtil.SamePath(path, State.CurrentPath)) return;

        // Przed porównaniem z listą: nowy plik z nieczytelną nazwą zmienia tylko ten licznik.
        _unreadable = unreadable.Count;
        _hidden = hidden.Count;
        UpdateStrip();

        // Odświeżenie bez zmian na dysku: nic nie przebudowuj. Przy wynikach wyszukiwania nie: usunięty plik z
        // podfolderu nie zmienia listy tego folderu, a ma zniknąć z wyników.
        // Kolumny obok odświeżają się także wtedy, gdy ten folder się nie zmienił (np. coś upuszczono do nadrzędnego).
        if (!navigation && State.ColumnsView) UpdateColumnView();
        if (!navigation) RefreshGit(); // po commicie lista się nie zmienia, a stan tak
        if (!navigation) RefreshLabels(_folderItems); // etykiety zmienione w innym programie nie zmieniają listy
        if (!navigation && !ListIsStale && selectName == null && !_resultsMode && !_failed && !_loadingShown && SameListing(_folderItems, items))
        {
            UpdateEmptyMessage();
            return;
        }

        foreach (var item in items)
        {
            if (!item.IsDrive) item.TypeName = Look.TypeName(item);
            if (!item.IsDirectory && !RemotePath.IsRemote(path) && !Archives.IsInside(path) && AnalysisWorker.Instance.TryGetCached(item, out var r)) item.A = r;
        }

        if (App.Ops.HasCut)
            foreach (var item in items) item.IsCut = App.Ops.IsCut(item.FullPath);

        ShowList();
        UpdateViewHosts();
        if (navigation) UpdateOffer();
        // Zaznaczenie z tej chwili (nie sprzed wczytywania): kliknięte w międzyczasie nie wraca do starego.
        var keep = navigation ? new HashSet<string>(PathUtil.Comparer) : SelectedPaths.ToHashSet(PathUtil.Comparer);
        _folderItems = items;
        _listedPath = path;
        RefreshGit();
        RefreshLabels(items);
        if (_resultsMode)
        {
            await DropVanishedResultsAsync();
            return;
        }
        _items = items;
        if (selectName != null) keep.Add(Path.Combine(path, selectName));
        if (selectName != null && KnownPaths.IsThisPc(path)) keep.Add(selectName);
        ApplySort(keep, scrollToSelection: selectName != null);
        if (_selectFirstAfterLoad && navigation)
        {
            _selectFirstAfterLoad = false;
            if (_shown.Count > 0) _grid.SelectedItem = _shown[0];
            FocusList();
        }
        StartFolderSizes();
    }

    /// <summary>Po usunięciu albo przeniesieniu z wyników wyszukiwania znikają też z listy wyników.</summary>
    async Task DropVanishedResultsAsync()
    {
        var shown = _items;
        // W tle: tysiące wyników z udziału sieciowego zatrzymałyby okno przy każdej zmianie w folderze.
        var present = await Task.Run(() => shown.Where(i => RemotePath.IsRemote(i.FullPath) || Archives.IsEntry(i.FullPath) || PathUtil.Exists(i.FullPath)).ToList());
        if (present.Count == shown.Count || !_resultsMode || !ReferenceEquals(shown, _items)) return; // w międzyczasie nowe wyniki
        var keep = SelectedPaths.ToHashSet(PathUtil.Comparer);
        _items = present;
        ApplySort(keep);
        SearchNote(L.T($"wyniki: {present.Count}"));
    }

    /// <summary>Ile elementów pominięto, bo są ukryte.</summary>
    sealed class Skipped
    {
        public int Count;
    }

    static List<FileItem> Enumerate(string path, UnreadableNames unreadable, CancellationToken ct, Skipped? hidden = null)
    {
        var list = new List<FileItem>();
        bool showHidden = App.Config?.ShowHidden == true;
        // Na Linuksie .NET oznacza pliki od kropki jako Hidden - jedno ustawienie dla obu systemów.
        // IgnoreInaccessible = false: bez rekurencji dotyczy tylko samego folderu, a przy true folder bez
        // uprawnień wyglądał jak pusty (zamiast komunikatu o braku dostępu).
        var opts = new EnumerationOptions { IgnoreInaccessible = false, AttributesToSkip = 0 };
        foreach (var fsi in new DirectoryInfo(path).EnumerateFileSystemInfos("*", opts))
        {
            ct.ThrowIfCancellationRequested();
            // Liczone tu, a nie pominięte przez .NET: pusta lista mówi, że w folderze są tylko ukryte pliki.
            if (!showHidden && fsi.Name.StartsWith('.'))
            {
                if (hidden != null) hidden.Count++;
                continue;
            }
            if (unreadable.Check(fsi.Name, fsi.FullName)) continue;
            var item = ToItem(fsi);
            if (item != null) list.Add(item);
        }
        return list;
    }

    /// <summary>Folder na serwerze SFTP. Pliki z kropką na początku są ukryte, jak lokalnie.</summary>
    static async Task<List<FileItem>> EnumerateRemote(string uri, CancellationToken ct, Skipped? skipped = null)
    {
        var entries = await Remote.ListAsync(uri, ct);
        bool showHidden = App.Config?.ShowHidden == true;
        var list = new List<FileItem>(entries.Count);
        foreach (var e in entries)
        {
            bool hidden = e.Name.StartsWith('.');
            if (hidden && !showHidden)
            {
                if (skipped != null) skipped.Count++;
                continue;
            }
            var attrs = e.IsDirectory ? FileAttributes.Directory : FileAttributes.Normal;
            if (hidden) attrs |= FileAttributes.Hidden;
            list.Add(new FileItem
            {
                Name = e.Name,
                FullPath = RemotePath.Combine(uri, e.Name),
                IsDirectory = e.IsDirectory,
                Modified = e.Modified,
                Attributes = attrs,
                Size = e.IsDirectory ? null : e.Length,
            });
        }
        return list;
    }

    static FileItem? ToItem(FileSystemInfo fsi)
    {
        try
        {
            bool dir = fsi is DirectoryInfo;
            return new FileItem
            {
                Name = fsi.Name,
                FullPath = fsi.FullName,
                IsDirectory = dir,
                Modified = FileDate.Shown(fsi),
                Created = FileDate.ShownCreated(fsi),
                Attributes = fsi.Attributes,
                Size = dir ? null : ((FileInfo)fsi).Length,
                Mode = fsi.UnixFileMode,
            };
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Kosz: nazwa i miejsce sprzed usunięcia, data usunięcia w kolumnie dat. <see cref="FileItem.FullPath"/> to plik
    /// w koszu - otwieranie, kopiowanie i podgląd działają na nim jak na każdym pliku.
    /// </summary>
    static List<FileItem> EnumerateTrash()
    {
        _trashItems = Trash.List().ToDictionary(t => t.TrashedPath, StringComparer.Ordinal);
        var list = new List<FileItem>(_trashItems.Count);
        foreach (var t in _trashItems.Values)
        {
            FileSystemInfo fsi = t.IsDirectory ? new DirectoryInfo(t.TrashedPath) : new FileInfo(t.TrashedPath);
            long? size = null;
            try { if (fsi is FileInfo fi && fi.Exists) size = fi.Length; } catch { }
            list.Add(new FileItem
            {
                Name = t.Name,
                FullPath = t.TrashedPath,
                OriginalPath = t.OriginalPath,
                IsDirectory = t.IsDirectory,
                Modified = t.DeletedAt ?? SafeTime(fsi),
                Attributes = t.IsDirectory ? FileAttributes.Directory : FileAttributes.Normal,
                Size = size,
            });
        }
        return list;

        static DateTime SafeTime(FileSystemInfo f)
        {
            try { return f.LastWriteTime; } catch { return default; }
        }
    }

    /// <summary>Ostatnio odczytana zawartość kosza (plik w koszu → wpis), wspólna dla paneli.</summary>
    static Dictionary<string, TrashItem> _trashItems = new(StringComparer.Ordinal);

    /// <summary>Wpisy kosza dla zaznaczonych elementów (gdy ktoś inny już je przywrócił - pominięte).</summary>
    List<TrashItem> SelectedTrashItems() =>
        SelectedPaths.Select(p => _trashItems.TryGetValue(p, out var t) ? t : null).OfType<TrashItem>().ToList();

    static List<FileItem> EnumerateDrives()
    {
        // Najpierw niezamontowane, jak w „Miejscach”: dysk zamontowany w trakcie nie wypada z listy.
        var unmounted = Drives.Unmounted();
        var names = BlockDevices.DisplayNames(unmounted, Fmt.Size);
        var mounts = Mounts.List();
        return mounts.Select(m => new FileItem
        {
            Name = m.Name,
            FullPath = m.Root,
            IsDirectory = true,
            IsDrive = true,
            TypeName = m.Type,
            DriveUsage = m.Total > 0 ? 1.0 - (double)m.Free / m.Total : 0,
            DriveSpaceText = L.T($"{Fmt.Size(m.Free)} wolne z {Fmt.Size(m.Total)}"),
        }).Concat(unmounted.Where(d => mounts.All(m => m.Source != d.Path)).Select(d => new FileItem
        {
            // Niezamontowana partycja: ścieżka urządzenia, dwuklik montuje (OpenItem).
            Name = names[d.Path],
            FullPath = d.Path,
            IsDirectory = true,
            IsDrive = true,
            TypeName = d.IsLocked ? L.T("Zaszyfrowany (LUKS)") : L.T($"Niezamontowany ({d.FsType})"),
            DriveSpaceText = Fmt.Size(d.Size),
        })).ToList();
    }

    static bool SameListing(List<FileItem> a, List<FileItem> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
        {
            var x = a[i];
            var y = b[i];
            if (x.Modified != y.Modified || x.Size != y.Size || x.Mode != y.Mode || !string.Equals(x.FullPath, y.FullPath, StringComparison.Ordinal))
                return false;
        }
        return true;
    }

    void ApplySort(HashSet<string>? select = null, bool scrollToSelection = false)
    {
        UpdateStrip(); // uwaga o nieczytelnych nazwach znika przy wynikach wyszukiwania, wraca z listą folderu
        string key = State.SortBy;
        bool desc = State.SortDescending;
        var source = _items;
        if (!_resultsMode && _filter.Length > 0)
        {
            var query = SearchQuery.Parse(_filter);
            var match = query.Text.Length > 0 ? SearchMatcher(query.Text) : null;
            source = source.Where(i => (match?.Invoke(i.Name) ?? true) && query.Matches(i, TagsOf)).ToList();
        }
        var shown = source.ToList();
        if (IsThisPc) shown.Sort((a, b) => string.CompareOrdinal(a.FullPath, b.FullPath));
        else shown.Sort((a, b) => FileItem.Compare(a, b, key, desc));

        _shown = shown;
        _shownSet = shown.ToHashSet();
        _analysisCts?.Cancel();
        _analysisCts = new CancellationTokenSource();
        _grid.ItemsSource = _shown;
        ApplyViewMode(); // lista albo miniatury - po wczytaniu, bo limit elementów liczy się dla tego folderu
        UpdateColumns();

        FileItem? first = null;
        if (select is { Count: > 0 })
        {
            _grid.SelectedItems.Clear();
            foreach (var item in _shown.Where(i => select.Contains(i.FullPath) || select.Contains(i.Name)))
            {
                _grid.SelectedItems.Add(item);
                first ??= item;
            }
        }
        if (first != null && scrollToSelection)
        {
            _grid.ScrollIntoView(first, null);
            if (_thumbMode) _thumbs.ScrollIntoView(first);
        }
        UpdateEmptyMessage();
        InfoChanged?.Invoke(this);
    }

    void Grid_Sorting(object? sender, DataGridColumnEventArgs e)
    {
        e.Handled = true;
        if (IsThisPc || !_keys.TryGetValue(e.Column, out var key) || key is "Attributes" or "Owner") return;
        if (State.SortBy == key) State.SortDescending = !State.SortDescending;
        else
        {
            State.SortBy = key;
            State.SortDescending = SortPrefs.NaturalDescending(key); // daty i rozmiary od największych
        }
        if (FileItem.AnalystKeys.Contains(key)) RequestFullAnalysis();
        ApplySort(SelectedPaths.ToHashSet());
        // Ręczny wybór zapamiętujemy dla tego folderu - także w innych panelach i obszarach roboczych.
        if (!_resultsMode)
        {
            SortPrefs.Remember(Cfg, State.CurrentPath, State.SortBy, State.SortDescending);
            SortPrefsChanged?.Invoke(this);
        }
        StateChanged?.Invoke();
    }

    /// <summary>Zmieniło się sortowanie zapamiętane dla folderu albo domyślne - pozostałe panele mają się dostosować.</summary>
    public static event Action<FilePane?>? SortPrefsChanged;

    /// <summary>Ponownie odczytuje obowiązujące sortowanie bieżącego folderu i przesortowuje, gdy się zmieniło.</summary>
    public void ReapplySortPrefs()
    {
        if (_resultsMode || IsThisPc) return;
        var (by, desc) = SortPrefs.For(Cfg, State.CurrentPath);
        if (by == State.SortBy && desc == State.SortDescending) return;
        State.SortBy = by;
        State.SortDescending = desc;
        if (FileItem.AnalystKeys.Contains(by)) RequestFullAnalysis();
        ApplySort(SelectedPaths.ToHashSet());
        StateChanged?.Invoke();
    }

    /// <summary>Czy bieżący folder ma własne (ręcznie wybrane) sortowanie.</summary>
    public bool HasOwnSort => !IsThisPc && SortPrefs.HasOwn(Cfg, State.CurrentPath);

    /// <summary>Wraca do domyślnego sortowania w tym folderze (zapomina ręczny wybór).</summary>
    public void ResetSortToDefault()
    {
        SortPrefs.Forget(Cfg, State.CurrentPath);
        ReapplySortPrefs();
        SortPrefsChanged?.Invoke(this);
    }

    public void UpdateCutMarks()
    {
        foreach (var item in _folderItems) item.IsCut = App.Ops.IsCut(item.FullPath);
        if (!ReferenceEquals(_items, _folderItems))
            foreach (var item in _items) item.IsCut = App.Ops.IsCut(item.FullPath);
    }

    /// <summary>Nowe okno Explorer3000 jako root w tym folderze; pkexec pyta o hasło w oknie systemowym.</summary>
    void OpenAsAdmin(string folder)
    {
        if (AdminMode.Launch(folder) is { } error && TopLevel.GetTopLevel(this) is Window owner)
            _ = Dialogs.Info(owner, L.T("Otwórz jako administrator"), error);
    }

    // =====================================================================
    // Odświeżanie na żywo
    // =====================================================================

    void SetupWatcher(string path)
    {
        _watcher?.Dispose();
        _watcher = null;
        DisposeTrashWatchers();
        try
        {
            var w = new FileSystemWatcher(path)
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                IncludeSubdirectories = false,
            };
            w.Created += (_, _) => ScheduleRefresh();
            w.Deleted += (_, _) => ScheduleRefresh();
            w.Changed += (_, _) => ScheduleRefresh();
            w.Renamed += (_, _) => ScheduleRefresh();
            w.Error += (_, _) => ScheduleRefresh();
            w.EnableRaisingEvents = true;
            _watcher = w;
        }
        catch
        {
            // np. limit inotify - wtedy tylko ręczne odświeżanie
        }
    }

    readonly List<FileSystemWatcher> _trashWatchers = new();

    /// <summary>
    /// Kosz: obserwujemy foldery <c>info</c> wszystkich koszy - lista odświeża się także po usunięciu albo
    /// przywróceniu w Dolphinie. Kosz domowy, którego jeszcze nie ma, obserwujemy od folderu nadrzędnego.
    /// </summary>
    void SetupTrashWatchers()
    {
        _watcher?.Dispose();
        _watcher = null;
        DisposeTrashWatchers();
        var dirs = Trash.InfoDirs();
        if (dirs.Count == 0) dirs.Add(Path.GetDirectoryName(FreedesktopTrash.System.HomeTrash)!);
        foreach (var dir in dirs)
        {
            try
            {
                var w = new FileSystemWatcher(dir) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName, IncludeSubdirectories = false };
                w.Created += (_, _) => ScheduleRefresh();
                w.Deleted += (_, _) => ScheduleRefresh();
                w.Renamed += (_, _) => ScheduleRefresh();
                w.Error += (_, _) => ScheduleRefresh();
                w.EnableRaisingEvents = true;
                _trashWatchers.Add(w);
            }
            catch { /* limit inotify - zostaje F5 */ }
        }
    }

    void DisposeTrashWatchers()
    {
        foreach (var w in _trashWatchers) w.Dispose();
        _trashWatchers.Clear();
    }

    void ScheduleRefresh() => Dispatcher.UIThread.Post(() =>
    {
        if (!IsShown)
        {
            _dirty = true;
            return;
        }
        if (!_refreshTimer.IsEnabled) _refreshTimer.Start();
    });

    // =====================================================================
    // Analiza
    // =====================================================================

    bool NeedsAnalysis => IsShown && !IsThisPc && !IsVirtual && !_thumbMode && !_failed && State.GetActiveColumns().Any(FileItem.AnalystKeys.Contains);

    void RequestFullAnalysis()
    {
        if (IsThisPc || IsVirtual) return;
        _deepCts?.Cancel();
        var cts = new CancellationTokenSource();
        _deepCts = cts;
        foreach (var item in _shown) AnalysisWorker.Instance.Enqueue(item, false, cts.Token, Post);
    }

    /// <summary>Po włączeniu widoku analityka: pierwsze wiersze od razu (kolejne przez LoadingRow przy przewijaniu).</summary>
    void RequestInitialAnalysis()
    {
        if (!NeedsAnalysis || _analysisCts == null) return;
        foreach (var item in _shown.Take(80)) AnalysisWorker.Instance.Enqueue(item, false, _analysisCts.Token, Post);
    }

    void AnalyzeSelectedNow()
    {
        if (IsVirtual) return;
        var files = SelectedFileItems.Where(i => !i.IsDirectory && !i.IsDrive).ToList();
        foreach (var f in files) AnalysisWorker.Instance.Enqueue(f, true, CancellationToken.None, Post);
        if (files.Count > 0) App.Ops.Status(L.T($"Liczę: {Fmt.Count(files.Count)}"));
    }

    void OnAnalysisUpdated(FileItem item)
    {
        if (_shownSet.Contains(item) && FileItem.AnalystKeys.Contains(State.SortBy))
        {
            _resortTimer.Stop();
            _resortTimer.Start();
        }
    }

    /// <summary>Ctrl+Shift+A obsługuje okno (działa przy fokusie gdziekolwiek, nie tylko na liście).</summary>
    public void ToggleAnalystView()
    {
        if (IsPlace) return;
        State.AnalystView = !State.AnalystView;
        UpdateColumns();
        StateChanged?.Invoke();
        App.Ops.Status(State.AnalystView ? Keys.Map.First(Cmd.Analyst) is { } key ? L.T($"Widok analityka ({key.Label} wraca do zwykłego)") : L.T("Widok analityka") : L.T("Zwykły widok"));
        if (State.AnalystView) RequestInitialAnalysis();
    }

    void ShowColumnMenu(Control? anchor = null)
    {
        if (IsPlace) return;
        var cols = State.GetActiveColumns();
        var cm = new ContextMenu();
        cm.Items.Add(new MenuItem { Header = State.AnalystView ? L.T("Kolumny widoku analityka") : L.T("Kolumny zwykłego widoku"), IsEnabled = false });
        foreach (var (col, key) in _keys)
        {
            if (key is "Name" or "Folder" || !LinuxColumns.Contains(key)) continue;
            // Zaznaczona, ale schowana, bo panel jest za wąski (ColumnFit).
            string Label() => cols.Contains(key) && !col.IsVisible ? _headers[col] + " " + L.T("(ukryta - panel za wąski)") : _headers[col];
            var mi = new MenuItem { Header = Label(), ToggleType = MenuItemToggleType.CheckBox, IsChecked = cols.Contains(key), StaysOpenOnClick = true };
            mi.Click += (_, _) =>
            {
                if (cols.Contains(key)) cols.Remove(key);
                else cols.Add(key);
                mi.IsChecked = cols.Contains(key);
                UpdateColumns();
                mi.Header = Label();
                StateChanged?.Invoke();
                if (FileItem.AnalystKeys.Contains(key)) RequestInitialAnalysis();
            };
            cm.Items.Add(mi);
        }
        cm.Items.Add(new Separator());
        var columnView = new MenuItem { Header = L.T("Widok kolumnowy (foldery obok siebie)"), ToggleType = MenuItemToggleType.CheckBox, IsChecked = State.ColumnsView };
        columnView.Click += (_, _) => ToggleColumnView();
        cm.Items.Add(columnView);
        var resetSort = new MenuItem { Header = L.T("Domyślne sortowanie w tym folderze"), IsEnabled = HasOwnSort && !_resultsMode };
        ToolTip.SetTip(resetSort, L.T("Zapomina sortowanie wybrane kliknięciem w nagłówek; folder znów sortuje się jak na górnym pasku"));
        resetSort.Click += (_, _) => ResetSortToDefault();
        cm.Items.Add(resetSort);
        var toggle = new MenuItem { Header = State.AnalystView ? L.T("Wróć do zwykłego widoku") : L.T("Włącz widok analityka"), InputGesture = new KeyGesture(Key.A, KeyModifiers.Control | KeyModifiers.Shift) };
        toggle.Click += (_, _) => ToggleAnalystView();
        cm.Items.Add(toggle);
        cm.Open(anchor ?? _grid);
    }

    // =====================================================================
    // Mysz i klawiatura
    // =====================================================================

    static FileItem? RowItem(object? source) =>
        ((source as Visual)?.FindAncestorOfType<DataGridRow>(includeSelf: true)?.DataContext
         ?? (source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext) as FileItem;

    void Grid_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var props = e.GetCurrentPoint(_grid).Properties;
        var visual = e.Source as Visual;
        if (visual?.FindAncestorOfType<DataGridColumnHeader>(includeSelf: true) != null)
        {
            if (props.IsRightButtonPressed)
            {
                ShowColumnMenu();
                e.Handled = true;
            }
            return;
        }
        if (visual?.FindAncestorOfType<ScrollBar>(includeSelf: true) != null) return;

        var item = RowItem(e.Source);
        _pendingSelectOnly = null;
        _dragCandidate = false;
        EndMarquee();

        if (props.IsRightButtonPressed)
        {
            if (item == null) _grid.SelectedItems.Clear();
            else if (!_grid.SelectedItems.Contains(item)) _grid.SelectedItem = item;
            _grid.Focus();
            ShowContextMenu();
            e.Handled = true;
            return;
        }
        if (!props.IsLeftButtonPressed) return;

        _pressPoint = e.GetPosition(_grid);
        if (item == null)
        {
            // puste miejsce: odznacz (z Ctrl zostaw), przytrzymanie i przeciągnięcie zaznacza prostokątem
            if (!e.KeyModifiers.HasFlag(KeyModifiers.Control)) _grid.SelectedItems.Clear();
            _grid.Focus();
            _marqueeCandidate = true;
            return;
        }
        if (MarqueeStartsOn(item, visual, e.KeyModifiers))
        {
            // zwykły klik zaznaczy wiersz (obsługa DataGrid), przeciągnięcie zaznaczy prostokątem
            _marqueeCandidate = true;
            return;
        }

        _pressEvent = e;
        _dragCandidate = true;
        if (_grid.SelectedItems.Contains(item) && e.KeyModifiers == KeyModifiers.None && _grid.SelectedItems.Count > 1)
        {
            // Klik w zaznaczony element nie zmienia od razu zaznaczenia - inaczej nie da się przeciągnąć kilku plików.
            _pendingSelectOnly = item;
            _grid.Focus();
            e.Handled = true;
        }
    }

    async void Grid_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (_marquee || _marqueeCandidate)
        {
            if (!e.GetCurrentPoint(_grid).Properties.IsLeftButtonPressed)
            {
                EndMarquee();
                return;
            }
            var mp = e.GetPosition(_grid);
            if (!_marquee)
            {
                if (Math.Abs(mp.X - _pressPoint.X) < 5 && Math.Abs(mp.Y - _pressPoint.Y) < 5) return;
                BeginMarquee(_pressPoint, e.KeyModifiers);
            }
            UpdateMarquee(mp);
            e.Handled = true;
            return;
        }

        if (!_dragCandidate) return;
        if (!e.GetCurrentPoint(_grid).Properties.IsLeftButtonPressed)
        {
            _dragCandidate = false;
            return;
        }
        var p = e.GetPosition(_grid);
        if (Math.Abs(p.X - _pressPoint.X) < 5 && Math.Abs(p.Y - _pressPoint.Y) < 5) return;
        _dragCandidate = false;
        _pendingSelectOnly = null;

        var press = _pressEvent;
        if (press == null) return;
        await StartDragAsync(press);
    }

    /// <summary>Przeciąganie zaznaczonych (z listy albo z siatki miniatur).</summary>
    async Task StartDragAsync(PointerPressedEventArgs press)
    {
        var paths = SelectedPaths;
        if (paths.Count == 0 || IsThisPc) return;
        var data = DragData(SelectedFileItems);
        try
        {
            // Z kosza tylko kopia (przeniesienie zostawiłoby opis bez pliku; do tego jest „Przywróć”).
            var result = await DragDrop.DoDragDropAsync(press, data, IsTrash ? DragDropEffects.Copy : DragDropEffects.Copy | DragDropEffects.Move);
            // Upuszczenie w innym programie (Nemo, przeglądarka): ten program sam kopiuje albo przenosi.
            if (result != DragDropEffects.None) App.Ops.RefreshAfterExternalDrop();
        }
        catch { }
        finally
        {
            _pressEvent = null;
            AnyDragFinished?.Invoke();
        }
    }

    /// <summary>
    /// Dane przeciągania: ścieżki dla paneli tej aplikacji i pliki (<c>text/uri-list</c> przez XDND) dla innych programów -
    /// menedżerów plików, przeglądarek (załącznik), edytorów.
    /// </summary>
    DataTransfer DragData(IReadOnlyList<FileItem> items)
    {
        var paths = items.Select(i => i.FullPath).ToArray();
        var data = new DataTransfer();
        var own = new DataTransferItem();
        own.Set(DragFormat, paths);
        if (paths.Any(RemotePath.IsRemote)) own.Set(RemoteFoldersFormat, items.Where(i => i.IsDirectory).Select(i => i.FullPath).ToArray());
        data.Add(own);
        // Pliki z serwera: tylko dla paneli aplikacji (inne programy nie znają sftp:// tej aplikacji).
        if (!IsVirtual)
            foreach (var p in paths) data.Add(FileClipboard.UriItem(p));
        return data;
    }

    void Grid_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        EndMarquee();
        if (_pendingSelectOnly != null) _grid.SelectedItem = _pendingSelectOnly;
        _pendingSelectOnly = null;
        _dragCandidate = false;
    }

    void Grid_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (RowItem(e.Source) is FileItem item) OpenItem(item);
    }

    /// <summary>
    /// Home / End jak w Eksploratorze: na pierwszy albo ostatni wiersz (Shift zaznacza zakres). Siatka sama robi to
    /// tylko z Ctrl (bez niego chodzi po kolumnach), więc dostaje ten klawisz z Ctrl.
    /// </summary>
    void MoveToEdge(Key key, KeyModifiers mods)
    {
        if (_shown.Count == 0) return;
        Keys.Suspended = true;
        try { _grid.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = key, KeyModifiers = mods | KeyModifiers.Control }); }
        finally { Keys.Suspended = false; }
        // Ctrl+End przewija też do ostatniej kolumny - nazwa ma zostać na widoku.
        var first = _grid.Columns.Where(c => c.IsVisible).OrderBy(c => c.DisplayIndex).FirstOrDefault();
        _grid.ScrollIntoView(key == Key.End ? _shown[^1] : _shown[0], first);
    }

    void Grid_TextInput(object? sender, TextInputEventArgs e)
    {
        if (IsThisPc || string.IsNullOrEmpty(e.Text)) return;
        char c = e.Text[0];
        if (char.IsControl(c) || char.IsWhiteSpace(c)) return;
        ShowSearch(Searching ? (_searchBox.Text ?? "") + e.Text : e.Text);
        e.Handled = true;
    }

    // =====================================================================
    // Upuszczanie
    // =====================================================================

    public static string[] PathsFrom(IDataTransfer data)
    {
        if (data.TryGetValue(DragFormat) is { } own) return own;
        try
        {
            var files = data.TryGetFiles();
            if (files != null)
                return files.Select(f => f.TryGetLocalPath()).Where(p => !string.IsNullOrEmpty(p)).Cast<string>().ToArray();
        }
        catch { }
        return Array.Empty<string>();
    }

    /// <summary>Same foldery z przeciąganych pozycji: z dysku i z serwera (do przypinania).</summary>
    public static string[] FoldersFrom(IDataTransfer data)
    {
        var paths = PathsFrom(data);
        return paths.Any(RemotePath.IsRemote) ? data.TryGetValue(RemoteFoldersFormat) ?? [] : paths.Where(Directory.Exists).ToArray();
    }

    (string Target, string Name) ResolveDropTarget(DragEventArgs e, string[] paths)
    {
        if (IsTrash) return ("", ""); // upuszczenie w koszu obsługuje TrashDrop
        if (RowItem(e.Source) is { IsDirectory: true } dir && !paths.Any(p => PathUtil.SamePath(p, dir.FullPath)))
            return (dir.FullPath, dir.IsDrive ? dir.Name : dir.Name);
        if (IsPlace) return ("", "");
        // Wyniki wyszukiwania to nie folder: własny wynik upuszczony na listę (także drobne, przypadkowe przeciągnięcie)
        // przeniósłby się z podfolderu do folderu, w którym zaczęto szukać.
        if (_resultsMode && _shown.Select(i => i.FullPath).Intersect(paths, PathUtil.Comparer).Any()) return ("", "");
        return (State.CurrentPath, PathUtil.DisplayName(State.CurrentPath));
    }

    public static DragDropEffects ComputeEffect(DragEventArgs e, DragDropEffects allowed, string[] paths, string target)
    {
        bool remote = RemotePath.IsRemote(target) || paths.Any(RemotePath.IsRemote);
        if (string.IsNullOrEmpty(target) || Archives.IsInside(target) || !remote && !Directory.Exists(target)) return DragDropEffects.None; // archiwum tylko do odczytu
        if (paths.Any(p => PathUtil.SamePath(p, target))) return DragDropEffects.None;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control | KeyModifiers.Shift))
            return Shortcuts.WhyNot(paths, target) == null && !paths.Any(IsTrashItem) ? DragDropEffects.Link : DragDropEffects.None;
        bool copy = (e.KeyModifiers & KeyModifiers.Control) != 0;
        // Między serwerem a dyskiem, między serwerami albo na inny dysk / udział domyślnie kopia (przeniesienie z Shift): oryginał nie znika przez przypadek.
        if (PathUtil.DragCopiesByDefault(paths, target)) copy = (e.KeyModifiers & KeyModifiers.Shift) == 0;
        var effect = copy ? DragDropEffects.Copy : DragDropEffects.Move;
        if ((allowed & effect) == 0)
            effect = (allowed & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy
                : (allowed & DragDropEffects.Move) != 0 ? DragDropEffects.Move
                : DragDropEffects.None;
        static string? ParentOf(string p) => RemotePath.IsRemote(p) ? RemotePath.Parent(p) : Path.GetDirectoryName(p.TrimEnd('/'));
        if (effect == DragDropEffects.Move && paths.All(p => PathUtil.SamePath(ParentOf(p), target)))
            effect = DragDropEffects.None;
        return effect;
    }

    /// <summary>Upuszcza pliki zgodnie z <see cref="ComputeEffect"/>; źródło nie usuwa oryginałów, robi to dopiero przeniesienie.</summary>
    public static void Drop(IReadOnlyList<string> paths, string target, DragDropEffects effect) => Dispatcher.UIThread.Post(async () =>
    {
        if (effect == DragDropEffects.Link) await App.Ops.CreateShortcutsAsync(paths, target);
        else await App.Ops.TransferAsync(paths, target, effect == DragDropEffects.Move);
    });

    public static string DropText(DragDropEffects effect, string name) => effect switch
    {
        DragDropEffects.Link => L.T($"Utwórz skrót w: {name}"),
        DragDropEffects.Copy => L.T($"Kopiuj do: {name}"),
        _ => L.T($"Przenieś do: {name}"),
    };

    /// <summary>Kursor dla źródła: program, który nie zna skrótów (przeciąganie z zewnątrz), dostaje kopię.</summary>
    public static DragDropEffects Shown(DragDropEffects effect, DragDropEffects allowed) =>
        effect == DragDropEffects.Link && (allowed & effect) == 0 ? allowed & DragDropEffects.Copy : effect;

    internal static bool IsTrashItem(string path) => _trashItems.ContainsKey(path);

    /// <summary>Pliki z dysku upuszczone na kosz trafiają do kosza (jak w Dolphinie); elementy samego kosza - nic.</summary>
    internal static bool CanDropToTrash(string[] paths) =>
        paths.Length > 0 && paths.All(p => !RemotePath.IsRemote(p) && !Archives.IsEntry(p) && !_trashItems.ContainsKey(p) && PathUtil.Exists(p));

    void Pane_DragOver(object? sender, DragEventArgs e)
    {
        var allowed = e.DragEffects;
        var paths = PathsFrom(e.DataTransfer);
        if (paths.Length == 0)
        {
            e.DragEffects = DragDropEffects.None;
            HideDragLabel();
            return;
        }
        if (IsTrash)
        {
            bool ok = CanDropToTrash(paths) && (allowed & DragDropEffects.Move) != 0;
            e.DragEffects = ok ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
            if (!ok)
            {
                HideDragLabel();
                return;
            }
            ShowDragLabel(L.T("Przenieś do kosza"), e);
            return;
        }
        var (target, name) = ResolveDropTarget(e, paths);
        var effect = ComputeEffect(e, allowed, paths, target);
        e.DragEffects = Shown(effect, allowed);
        e.Handled = true;
        if (effect == DragDropEffects.None)
        {
            HideDragLabel();
            return;
        }
        // Podświetl folder z listy, do którego trafią pliki (przy upuszczaniu w puste miejsce - żaden).
        SetDropTarget(_shown.FirstOrDefault(i => i.IsDirectory && PathUtil.SamePath(i.FullPath, target)));
        ShowDragLabel(DropText(effect, name), e);
    }

    void ShowDragLabel(string text, DragEventArgs e)
    {
        _dragText.Text = text; // układ: etykieta idzie za kursorem na osobnej warstwie, nic obok niej nie stoi
        var at = e.GetPosition(_overlay);
        Canvas.SetLeft(_dragLabel, at.X + 16);
        Canvas.SetTop(_dragLabel, at.Y + 22);
        _dragLabel.Shown = true;
    }

    void Pane_Drop(object? sender, DragEventArgs e)
    {
        HideDragLabel();
        var allowed = e.DragEffects;
        var paths = PathsFrom(e.DataTransfer);
        if (paths.Length == 0) return;
        if (IsTrash)
        {
            e.Handled = true;
            if (!CanDropToTrash(paths) || (allowed & DragDropEffects.Move) == 0)
            {
                e.DragEffects = DragDropEffects.None;
                return;
            }
            // Jak przy zwykłym upuszczeniu: źródłu zgłaszamy kopię, oryginały przenosimy sami (z „Cofnij”).
            e.DragEffects = (allowed & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy : DragDropEffects.None;
            Activate();
            var toTrash = paths.ToList();
            Dispatcher.UIThread.Post(async () => await App.Ops.DeleteAsync(toTrash, permanent: false));
            return;
        }
        var (target, _) = ResolveDropTarget(e, paths);
        var effect = ComputeEffect(e, allowed, paths, target);
        e.Handled = true;
        if (effect == DragDropEffects.None)
        {
            e.DragEffects = DragDropEffects.None;
            return;
        }
        // Operację wykonujemy sami - źródłu zgłaszamy kopię, żeby nie usuwało oryginałów.
        e.DragEffects = (allowed & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy : DragDropEffects.None;
        Activate();
        Drop(paths, target, effect);
    }

    void HideDragLabel()
    {
        _dragLabel.Shown = false;
        SetDropTarget(null);
    }

    FileItem? _dropItem;

    void SetDropTarget(FileItem? item)
    {
        if (ReferenceEquals(_dropItem, item)) return;
        if (_dropItem != null) _dropItem.IsDropTarget = false;
        _dropItem = item;
        if (item != null) item.IsDropTarget = true;
    }

    // =====================================================================
    // Menu kontekstowe i akcje
    // =====================================================================

    /// <summary>Menu dla plików na serwerze: tylko to, co działa przez SFTP.</summary>
    void ShowRemoteContextMenu()
    {
        var selected = SelectedFileItems;
        var cm = new ContextMenu();
        void Add(string header, Action action, string? command = null, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            mi.InputGesture = Keys.Gesture(command);
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }
        bool any = selected.Count > 0;
        if (any)
        {
            Add(L.T("Otwórz"), OpenSelected, Cmd.Open);
            if (!IsVirtual) Add(L.T("Szybki podgląd"), () => (TopLevel.GetTopLevel(this) as MainWindow)?.RunCommand(Cmd.QuickLook), Cmd.QuickLook);
            cm.Items.Add(new Separator());
            Add(L.T("Wytnij"), () => App.Ops.CopyToClipboard(SelectedPaths, cut: true), Cmd.Cut);
            Add(L.T("Kopiuj"), () => App.Ops.CopyToClipboard(SelectedPaths, cut: false), Cmd.Copy);
        }
        Add(Ops.PasteLabel, () => _ = App.Ops.PasteAsync(State.CurrentPath), Cmd.Paste, App.Ops.CanPaste);
        var conn = Remote.ConnectionFor(State.CurrentPath);
        bool sftp = conn is { Protocol: RemoteProtocol.Sftp };
        if (sftp) Add(L.T("Wklej skrót"), () => _ = App.Ops.PasteShortcutsAsync(State.CurrentPath), Cmd.PasteShortcut, Ops.CanPasteShortcut);
        cm.Items.Add(new Separator());
        if (any)
        {
            Add(L.T("Zmień nazwę"), () => _ = RenameSelected(), Cmd.Rename, selected.Count == 1);
            if (sftp) Add(L.T("Utwórz skrót"), () => _ = CreateShortcut(), Cmd.CreateShortcut);
            Add(L.T("Spakuj…"), () => _ = App.Ops.ZipAsync(SelectedPaths, State.CurrentPath), Cmd.Pack);
            Add(L.T("Usuń z serwera…"), () => _ = App.Ops.DeleteAsync(SelectedPaths, permanent: true), Cmd.Delete);
            cm.Items.Add(new Separator());
        }
        Add(L.T("Nowy folder"), () => _ = NewFolder(), Cmd.NewFolder);
        Add(selected.Count > 1 ? L.T("Kopiuj ścieżki") : L.T("Kopiuj ścieżkę"), CopyPathsAsText, Cmd.CopyPath);
        // Zaznaczony folder albo ten, w którym jesteśmy. Zapisuje się sam adres, bez hasła.
        var pinFolder = selected.Count == 1 && selected[0].IsDirectory ? selected[0].FullPath : any ? null : State.CurrentPath;
        if (pinFolder != null && App.Ops.IsPinned(pinFolder)) Add(L.T("Odepnij z paska bocznego"), () => App.Ops.Unpin(pinFolder));
        else if (pinFolder != null) Add(any ? L.T("Przypnij do paska bocznego") : L.T("Przypnij ten folder do paska bocznego"), () => App.Ops.Pin(pinFolder));
        // Tylko SFTP: ssh w terminalu od razu w tym folderze serwera.
        if (sftp)
        {
            var here = RemotePath.ServerPath(State.CurrentPath);
            Add(L.T("Terminal SSH tutaj"), () => HostActions.OpenSshHere(conn!, here));
        }
        // Synchronizacja z folderem serwera: zaznaczony folder albo bieżący.
        var syncFolder = selected.Count == 1 && selected[0].IsDirectory ? selected[0].FullPath : State.CurrentPath;
        if (SyncRunner.CanShowFolder(syncFolder))
            Add(L.T("Dodaj do synchronizacji…"), () => App.Ops.AddToSync(syncFolder));
        if (_thumbMode)
        {
            var thumbsItem = new MenuItem
            {
                Header = L.T("Pobieraj miniatury obrazów w tym folderze"),
                ToggleType = MenuItemToggleType.CheckBox,
                IsChecked = _remoteThumbs,
            };
            ToolTip.SetTip(thumbsItem, L.T($"Każdy obraz do {Fmt.Size(ViewPrefs.MaxRemoteImageBytes)} jest pobierany na miniaturę - przy wolnym łączu i dużych zdjęciach to trwa."));
            thumbsItem.Click += (_, _) => ToggleRemoteThumbs();
            cm.Items.Add(thumbsItem);
        }
        Add(L.T("Odśwież"), HardRefresh, Cmd.Refresh);
        cm.Open(_grid);
    }

    /// <summary>Menu wewnątrz archiwum (tylko odczyt): otwieranie, kopiowanie (= wypakowanie), wypakowanie do drugiego panelu.</summary>
    void ShowArchiveContextMenu()
    {
        var selected = SelectedFileItems;
        var cm = new ContextMenu();
        void Add(string header, Action action, string? command = null)
        {
            var mi = new MenuItem { Header = header };
            mi.InputGesture = Keys.Gesture(command);
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }
        if (selected.Count > 0)
        {
            Add(L.T("Otwórz"), OpenSelected, Cmd.Open);
            Add(L.T("Kopiuj"), () => App.Ops.CopyToClipboard(SelectedPaths, cut: false), Cmd.Copy);
            if (MainWindow.OtherPaneFolder(this) is { } other && !Archives.IsInside(other) && !KnownPaths.IsVirtualPlace(other))
                Add(L.T($"Wypakuj do „{PathUtil.DisplayName(other)}” (drugi panel)"), () => _ = App.Ops.TransferAsync(SelectedPaths, other, isMove: false));
            cm.Items.Add(new Separator());
        }
        if (Archives.TrySplit(State.CurrentPath, out var archive, out _))
        {
            var folder = Path.GetDirectoryName(archive)!;
            Add(L.T("Wypakuj całe archiwum tutaj (obok archiwum)"), () => _ = ArchiveUi.ExtractAllAsync(archive, folder, intoFolder: true));
            Add(L.T("Zamknij archiwum"), () => NavigateTo(folder, selectName: Path.GetFileName(archive)));
        }
        Add(L.T("Kopiuj ścieżkę"), CopyPathsAsText, Cmd.CopyPath);
        Add(L.T("Odśwież"), HardRefresh, Cmd.Refresh);
        cm.Open(_grid);
    }

    /// <summary>Menu w koszu: przywracanie, usuwanie na zawsze, kopiowanie, opróżnianie.</summary>
    void ShowTrashContextMenu()
    {
        var selected = SelectedFileItems;
        var cm = new ContextMenu();
        void Add(string header, Action action, string? command = null, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            mi.InputGesture = Keys.Gesture(command);
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }
        if (selected.Count > 0)
        {
            Add(L.T("Przywróć"), () => _ = RestoreFromTrashAsync(), Cmd.Restore);
            Add(L.T("Otwórz"), OpenSelected, Cmd.Open);
            Add(L.T("Kopiuj"), () => App.Ops.CopyToClipboard(SelectedPaths, cut: false), Cmd.Copy);
            if (MainWindow.OtherPaneFolder(this) is { } other && !Archives.IsInside(other) && !KnownPaths.IsVirtualPlace(other))
                Add(L.T($"Kopiuj do „{PathUtil.DisplayName(other)}” (drugi panel)"), () => _ = App.Ops.TransferAsync(SelectedPaths, other, isMove: false));
            cm.Items.Add(new Separator());
            Add(L.T("Usuń trwale"), () => _ = DeleteFromTrashAsync(), Cmd.Delete);
            cm.Items.Add(new Separator());
        }
        Add(L.T("Opróżnij kosz"), () => _ = App.Ops.EmptyTrashAsync(), Cmd.EmptyTrash, enabled: _folderItems.Count > 0);
        Add(L.T("Pokaż w systemowym menedżerze plików"), () =>
        {
            // KDE (kioclient) i GNOME (gio) otwierają trash:/// w swoim menedżerze.
            if (!Desktop.Open("trash:///")) App.Ops.Warn(L.T("Nie udało się otworzyć kosza w systemowym menedżerze plików."));
        });
        Add(L.T("Odśwież"), HardRefresh, Cmd.Refresh);
        cm.Open(_grid);
    }

    async Task RestoreFromTrashAsync() => await App.Ops.RestoreFromTrashAsync(SelectedTrashItems());

    async Task DeleteFromTrashAsync() => await App.Ops.DeleteFromTrashAsync(SelectedTrashItems());

    void ShowContextMenu()
    {
        if (IsTrash)
        {
            ShowTrashContextMenu();
            return;
        }
        if (IsRemote)
        {
            ShowRemoteContextMenu();
            return;
        }
        if (IsArchive)
        {
            ShowArchiveContextMenu();
            return;
        }
        var selected = SelectedFileItems;
        bool background = selected.Count == 0;
        bool files = !IsThisPc;
        var single = selected.Count == 1 ? selected[0] : null;
        bool singleFile = single is { IsDirectory: false };
        var folderTarget = single is { IsDirectory: true } d ? d.FullPath : background && files ? State.CurrentPath : null;
        var cm = new ContextMenu();

        MenuItem Add(ItemsControl parent, string header, Action action, string? command = null, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            mi.InputGesture = Keys.Gesture(command);
            mi.Click += (_, _) => action();
            parent.Items.Add(mi);
            return mi;
        }
        void Sep() => cm.Items.Add(new Separator());

        if (!background)
        {
            Add(cm, L.T("Otwórz"), OpenSelected, Cmd.Open);
            if (selected.All(i => !i.IsDirectory)) cm.Items.Add(OpenWithMenu(selected.Select(i => i.FullPath).ToList()));
            // W wynikach wyszukiwania „tutaj” to folder pliku, nie folder, w którym zaczęto szukać.
            var besideFile = _resultsMode && singleFile ? Path.GetDirectoryName(single!.FullPath) ?? State.CurrentPath : State.CurrentPath;
            if (singleFile) Add(cm, L.T("Otwórz w terminalu tutaj"), () => Dialogs.OpenTerminal(this, besideFile));
            if (singleFile && !IsRemote && !IsArchive && !PathUtil.IsSpecialFile(single!.FullPath) && DesktopApps.LooksLikeText(single.FullPath)) AddEditItems(cm, single.FullPath);
        }

        // Własne akcje użytkownika (z konfiguracji wspólnej z Windows).
        var custom = App.Config.Menu.CustomActions.Where(a => Ops.CustomApplies(a, selected, background && files)).ToList();
        if (custom.Count > 0)
        {
            Sep();
            var targets = background ? new List<string> { State.CurrentPath } : selected.Select(i => i.FullPath).ToList();
            foreach (var a in custom) Add(cm, a.Name, () => App.Ops.RunCustom(a, targets, IsThisPc ? KnownPaths.Profile : State.CurrentPath));
        }

        if (files)
        {
            Sep();
            if (!background)
            {
                Add(cm, L.T("Wytnij"), () => App.Ops.CopyToClipboard(SelectedPaths, cut: true), Cmd.Cut);
                Add(cm, L.T("Kopiuj"), () => App.Ops.CopyToClipboard(SelectedPaths, cut: false), Cmd.Copy);
            }
            Add(cm, Ops.PasteLabel, () => _ = App.Ops.PasteAsync(folderTarget ?? State.CurrentPath), Cmd.Paste, App.Ops.CanPaste);
            Add(cm, L.T("Wklej skrót"), () => _ = App.Ops.PasteShortcutsAsync(folderTarget ?? State.CurrentPath), Cmd.PasteShortcut, Ops.CanPasteShortcut);
            if (single != null) Add(cm, L.T("Zmień nazwę"), () => _ = RenameSelected(), Cmd.Rename);
            else if (!background && selected.Count > 1) Add(cm, L.T($"Zmień nazwy ({selected.Count})…"), () => _ = RenameSelected(), Cmd.Rename);
            if (!background)
            {
                Add(cm, L.T("Utwórz skrót"), () => _ = CreateShortcut(), Cmd.CreateShortcut);
                Add(cm, L.T("Przenieś do kosza"), () => _ = App.Ops.DeleteAsync(SelectedPaths, permanent: false), Cmd.Delete);
                Add(cm, L.T("Usuń trwale"), () => _ = App.Ops.DeleteAsync(SelectedPaths, permanent: true), Cmd.DeletePermanently);
            }
        }
        Add(cm, selected.Count > 1 ? L.T("Kopiuj ścieżki") : L.T("Kopiuj ścieżkę"), CopyPathsAsText, Cmd.CopyPath);

        // Ulubione: tylko pliki (foldery przypina się na pasku bocznym).
        var favFiles = background ? new List<string>() : selected.Where(i => !i.IsDirectory).Select(i => i.FullPath).ToList();
        if (favFiles.Count > 0)
        {
            Sep();
            if (favFiles.Count == 1 && App.Ops.IsFavorite(favFiles[0])) Add(cm, L.T("Usuń z ulubionych"), () => App.Ops.RemoveFavorite(favFiles[0]));
            else Add(cm, L.T("Dodaj do ulubionych"), () => App.Ops.AddFavorites(favFiles), Cmd.AddFavorite, favFiles.Any(f => !App.Ops.IsFavorite(f)));
        }

        if (folderTarget != null)
        {
            Sep();
            var target = folderTarget;
            if (App.Ops.IsPinned(target)) Add(cm, L.T("Odepnij z paska bocznego"), () => App.Ops.Unpin(target));
            else Add(cm, background ? L.T("Przypnij ten folder do paska bocznego") : L.T("Przypnij do paska bocznego"), () => App.Ops.Pin(target));
            Add(cm, L.T("Otwórz terminal tutaj"), () => Dialogs.OpenTerminal(this, target), Cmd.Terminal);
            if (AdminMode.Available && Directory.Exists(target)) Add(cm, L.T("Otwórz jako administrator"), () => OpenAsAdmin(target));
            if (SyncRunner.CanShowFolder(target)) Add(cm, L.T("Dodaj do synchronizacji…"), () => App.Ops.AddToSync(target));
            if (!AdminMode.Active && Explorer3000.Services.Sharing.ShareEdit.CanShare(target))
                Add(cm, App.Config.SharedFolders.Any(s => PathUtil.SamePath(s.Path, target)) ? L.T("Udostępnione w sieci - szczegóły…") : L.T("Udostępnij w sieci…"),
                    () => ShareUi.New(target));
            if (background && !AdminMode.Active && UnsavedShare() != null) Add(cm, L.T("Zapisz połączenie w Hostach…"), SaveShareToHosts);
            if (Directory.Exists(target)) Add(cm, L.T("Analizuj zajętość…"), () => DiskUsageWindow.ShowFor(target));
            if (Directory.Exists(target))
            {
                // Kilka zaznaczonych folderów naraz albo ten jeden / bieżący.
                var dirs = !background && selected.Count > 1 && selected.All(i => i.IsDirectory) ? selected.Select(i => i.FullPath).ToArray() : new[] { target };
                Add(cm, L.T("Znajdź duplikaty…"), () => DuplicatesWindow.ShowFor(dirs));
                Add(cm, L.T("Porządki…"), () => TidyWindow.ShowFor(target));
            }
        }
        // Jednorazowy link do pliku albo folderu (serwer linków, tylko sieć lokalna).
        if (!background && single != null && !AdminMode.Active && Explorer3000.Services.Sharing.ShareLinks.CanLink(single.FullPath))
        {
            var linkPath = single.FullPath;
            Add(cm, L.T("Udostępnij link…"), () => ShareUi.ShowLinks(linkPath));
        }
        // Taildrop (Tailscale): zaznaczone pliki na inne urządzenie; w tle folderu - odbiór czekających plików.
        if (!AdminMode.Active && !IsRemote && !IsArchive && TaildropLinux.Available)
        {
            if (!background && selected.Count > 0 && selected.All(i => !i.IsDirectory))
                cm.Items.Add(TaildropMenu(selected.Select(i => i.FullPath).ToList()));
            else if (background && Directory.Exists(State.CurrentPath))
            {
                var here = State.CurrentPath;
                Add(cm, L.T("Odbierz pliki z Taildrop tutaj"), () => _ = ReceiveTaildropAsync(here));
            }
        }

        if (singleFile)
        {
            Sep();
            var analyst = new MenuItem { Header = L.T("Akcje analityka") };
            var path = single!.FullPath;
            Add(analyst, L.T("Policz sumę kontrolną"), () => App.Ops.ShowHashes(path), Cmd.Hash);
            Add(analyst, L.T("Sprawdź w VirusTotal"), () => _ = App.Ops.OpenVirusTotalAsync(single));
            Add(analyst, L.T("Pochodzenie pliku"), () => App.Ops.ShowOrigin(path));
            Add(analyst, L.T("Rozszerzone atrybuty (xattr)"), () => App.Ops.ShowXattrs(path));
            cm.Items.Add(analyst);
        }

        if (files)
        {
            Sep();
            if (!background) Add(cm, L.T("Spakuj…"), () => _ = App.Ops.ZipAsync(SelectedPaths, State.CurrentPath), Cmd.Pack);
            if (!background && selected.All(i => !i.IsDirectory && Archives.CanBrowse(i.Name)))
                Add(cm, L.T("Wypakuj do folderu"), () => _ = App.Ops.UnzipAsync(SelectedPaths, State.CurrentPath), Cmd.Unpack);
            if (singleFile && Checksums.IsList(single!.Name)) Add(cm, L.T("Sprawdź sumy…"), () => _ = OpenChecksumsAsync(single.FullPath), Cmd.VerifySums);
            else if (!background) Add(cm, L.T("Utwórz listę sum"), CreateChecksums, Cmd.CreateSums);
            // Porównaj: dwa zaznaczone foldery / pliki albo element zaznaczony tu z elementem zaznaczonym w drugim panelu.
            if (selected.Count == 2 && selected[0].IsDirectory == selected[1].IsDirectory)
                Add(cm, L.T("Porównaj…"), () => FolderCompareWindow.Open(selected[0].FullPath, selected[1].FullPath));
            else if (single != null && MainWindow.OtherPaneSelection(this, single.IsDirectory) is { } other && !PathUtil.SamePath(other, single.FullPath))
                Add(cm, L.T($"Porównaj z „{PathUtil.DisplayName(other)}” (zaznaczony w drugim panelu)…"), () => FolderCompareWindow.Open(single.FullPath, other));
            if (background)
            {
                Add(cm, L.T("Nowy folder"), () => _ = NewFolder(), Cmd.NewFolder);
                Add(cm, L.T("Nowy dokument tekstowy"), () => _ = NewTextFile(), Cmd.NewTextFile);
                Add(cm, L.T("Ustaw jako folder startowy panelu"), SetCurrentAsHome, Cmd.SetHome);
            }
        }

        Sep();
        // Foldery i pliki z prawem wykonywania, np. skopiowane dawniej z dysku Windows. Nie w oknie administratora: system.
        if (files && !AdminMode.Active && (background || selected.Any(i => i.IsDirectory || Executables.IsExecutable(i.FullPath))))
            Add(cm, L.T("Napraw uprawnienia…"), () => _ = App.Ops.RepairPermissionsAsync(background ? [State.CurrentPath] : SelectedPaths, opened: background), Cmd.RepairPermissions);
        if (files && !IsRemote && !IsArchive && selected.Count <= 1)
            Add(cm, L.T("Wcześniejsze wersje…"), () => EarlierVersionsWindow.ShowFor(single?.FullPath ?? State.CurrentPath), Cmd.Versions);
        if (!background && FileLabels.Supported && !IsRemote && !IsArchive && !IsThisPc)
            Add(cm, L.T("Etykiety i komentarz…"), () => _ = EditLabelsAsync(), Cmd.Labels);
        if (!IsThisPc && TopLevel.GetTopLevel(this) is Window owner && OperatingSystem.IsLinux())
            Add(cm, L.T("Właściwości"), () => PropertiesWindow.ShowFor(owner, background ? Array.Empty<FileItem>() : selected, State.CurrentPath), Cmd.Properties);
        Add(cm, L.T("Pokaż w systemowym menedżerze plików"), ShowInSystemFileManager, Cmd.SystemManager);
        Add(cm, L.T("Odśwież"), HardRefresh, Cmd.Refresh);
        Add(cm, L.T("Własne akcje menu…"), () => App.Ops.EditCustomActions());

        // Usuń separatory na początku, końcu i podwójne.
        for (int i = cm.Items.Count - 1; i >= 0; i--)
        {
            bool sep = cm.Items[i] is Separator;
            bool prevSep = i == 0 || cm.Items[i - 1] is Separator;
            bool last = i == cm.Items.Count - 1;
            if (sep && (prevSep || last)) cm.Items.RemoveAt(i);
        }
        cm.Open(_grid);
    }

    public void OpenSelected()
    {
        var selected = SelectedFileItems;
        if (selected.Count == 0) return;
        var dir = selected.FirstOrDefault(i => i.IsDirectory);
        if (selected.Count == 1 || dir != null && selected.All(i => i.IsDirectory))
        {
            OpenItem(dir ?? selected[0]);
            return;
        }
        foreach (var f in selected.Where(i => !i.IsDirectory).Take(15)) OpenItem(f);
    }

    void OpenItem(FileItem item)
    {
        if (item.IsDrive && item.FullPath.StartsWith("/dev/", StringComparison.Ordinal))
        {
            _ = MountDriveAsync(item.FullPath);
            return;
        }
        if (item.IsDirectory)
        {
            if (!NavigateTo(item.FullPath)) Refresh();
            return;
        }
        if (RemotePath.IsRemote(item.FullPath))
        {
            if (Archives.CanBrowse(item.Name)) _ = OpenRemoteArchiveAsync(item.FullPath);
            else _ = RemoteFiles.OpenAsync(item.FullPath);
            return;
        }
        // Archiwum jak folder (także archiwum w archiwum - po wypakowaniu do folderu tymczasowego).
        if (Archives.IsEntry(item.FullPath))
        {
            _ = OpenFromArchiveAsync(item.FullPath);
            return;
        }
        if (Archives.CanBrowse(item.Name))
        {
            if (!NavigateTo(item.FullPath)) Refresh();
            return;
        }
        if (PathUtil.IsSpecialFile(item.FullPath))
        {
            App.Ops.Warn(L.T($"„{item.Name}” to potok, gniazdo albo urządzenie - nie ma czego otworzyć."));
            return;
        }
        if (DiskImages.Detect(item.FullPath) is not DiskImageKind.None and var image)
        {
            _ = OpenDiskImageAsync(item.FullPath, image);
            return;
        }
        // Programy, AppImage i skrypty z prawem wykonywania: xdg-open w KDE / GNOME ich nie uruchamia.
        if (Executables.Detect(item.FullPath) is var kind && kind != ExecKind.None
            && (kind != ExecKind.Script || Executables.IsExecutable(item.FullPath)))
        {
            _ = OpenExecutableAsync(item.FullPath, kind);
            return;
        }
        if (Checksums.IsList(item.Name))
        {
            _ = OpenChecksumsAsync(item.FullPath);
            return;
        }
        _ = OpenWith.OpenAsync(item.FullPath);
    }

    /// <summary>Podmenu „Wyślij przez Taildrop”: urządzenia wczytywane przy otwarciu (tailscale file cp --targets).</summary>
    MenuItem TaildropMenu(IReadOnlyList<string> files)
    {
        var menu = new MenuItem { Header = L.T("Wyślij przez Taildrop") };
        menu.Items.Add(new MenuItem { Header = L.T("Wczytywanie urządzeń…"), IsEnabled = false });
        bool loaded = false;
        menu.SubmenuOpened += async (_, _) =>
        {
            if (loaded) return;
            loaded = true;
            var (targets, error) = await TaildropLinux.TargetsAsync();
            menu.Items.Clear();
            if (error != null)
            {
                menu.Items.Add(new MenuItem { Header = L.T("Taildrop niedostępny"), IsEnabled = false });
                var why = new MenuItem { Header = L.T("Dlaczego?…") };
                why.Click += (_, _) => App.Ops.Warn(error);
                menu.Items.Add(why);
                return;
            }
            if (targets.Count == 0) menu.Items.Add(new MenuItem { Header = L.T("Brak urządzeń, które mogą odebrać pliki"), IsEnabled = false });
            foreach (var t in targets)
            {
                var item = new MenuItem { Header = t.Online ? t.Name : L.T($"{t.Name} (offline)") };
                ToolTip.SetTip(item, $"{t.Address}{(t.Detail.Length > 0 ? "\n" + t.Detail : "")}");
                var target = t;
                item.Click += (_, _) => _ = SendTaildropAsync(files, target);
                menu.Items.Add(item);
            }
        };
        return menu;
    }

    static async Task SendTaildropAsync(IReadOnlyList<string> files, TaildropTarget target)
    {
        App.Ops.Status(L.T($"Taildrop: wysyłanie do {target.Name}…"));
        if (await TaildropLinux.SendAsync(files, target) is { } error) App.Ops.Warn(L.T($"Taildrop do {target.Name} nie powiódł się:\n{error}"));
        else App.Ops.Status(L.T($"Taildrop: wysłano {files.Count} plik(ów) do {target.Name}"));
    }

    async Task ReceiveTaildropAsync(string folder)
    {
        App.Ops.Status(L.T("Taildrop: odbieranie…"));
        var (count, error) = await TaildropLinux.ReceiveAsync(folder);
        if (error != null) App.Ops.Warn(L.T($"Taildrop: nie udało się odebrać plików:\n{error}"));
        else
        {
            App.Ops.Status(count > 0 ? L.T($"Taildrop: odebrano {count} plik(ów)") : L.T("Taildrop: brak czekających plików"));
            Refresh();
        }
    }

    /// <summary>Niezamontowana partycja w „Ten komputer”: zamontuj (udisks) i wejdź.</summary>
    async Task MountDriveAsync(string device)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        if (await Task.Run(() => Drives.Find(device)) is not { } d)
        {
            Refresh();
            return;
        }
        var root = await Drives.MountAsync(owner, d);
        if (root != null) NavigateTo(root);
        else Refresh();
    }

    /// <summary>
    /// „Edytuj” (edytor przypisany do rozszerzenia albo domyślny) i „Edytuj w” (lista zainstalowanych edytorów
    /// z zapamiętaniem wyboru dla rozszerzenia).
    /// </summary>
    /// <summary>„Otwórz za pomocą”: programy dla typu pierwszego pliku (domyślny oznaczony) i „Inny program…”.</summary>
    static MenuItem OpenWithMenu(List<string> files)
    {
        var menu = new MenuItem { Header = L.T("Otwórz za pomocą") };
        var (_, apps, def) = OpenWith.For(files[0]);
        foreach (var app in apps.Take(12))
        {
            var chosen = app;
            var item = new MenuItem { Header = app == def ? L.T($"{app.Name} (domyślny)") : app.Name };
            item.Click += (_, _) => _ = OpenWith.LaunchAsync(chosen, files);
            menu.Items.Add(item);
        }
        if (apps.Count > 0) menu.Items.Add(new Separator());
        var other = new MenuItem { Header = L.T("Inny program…") };
        other.Click += (_, _) => _ = OpenWith.ChooseAsync(files);
        menu.Items.Add(other);
        // Jak „Zawsze używaj tej aplikacji” w Windows: program domyślny dla typu, bez otwierania pliku.
        if (OpenWith.CanChooseDefault(files[0]))
        {
            var ext = Path.GetExtension(files[0]).ToLowerInvariant();
            var setDefault = new MenuItem { Header = ext.Length > 0 ? L.T($"Wybierz program domyślny dla plików {ext}…") : L.T("Wybierz program domyślny dla tego typu…") };
            setDefault.Click += (_, _) => _ = OpenWith.ChooseDefaultAsync(files[0]);
            menu.Items.Add(setDefault);
        }
        return menu;
    }

    void AddEditItems(ContextMenu cm, string path)
    {
        var current = Editors.For(path);
        var edit = new MenuItem { Header = current == null ? L.T("Edytuj") : L.T($"Edytuj ({current.Name})") };
        edit.InputGesture = Keys.Gesture(Cmd.Edit);
        edit.Click += (_, _) => _ = Editors.EditAsync(path);
        cm.Items.Add(edit);

        var installed = Editors.Installed;
        if (installed.Count == 0) return;
        var key = DesktopApps.EditorKey(Path.GetFileName(path));
        var with = new MenuItem { Header = L.T("Edytuj w") };
        foreach (var app in installed)
        {
            var item = new MenuItem { Header = app.Name };
            var chosen = app;
            item.Click += (_, _) => _ = Editors.EditAsync(path, chosen);
            with.Items.Add(item);
        }
        with.Items.Add(new Separator());
        var always = new MenuItem { Header = L.T($"Zawsze edytuj pliki „{key}” w…") };
        always.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is not Window owner) return;
            var options = installed.Select(a => a.Name).Append(L.T("Edytor domyślny (usuń przypisanie)")).Append(L.T("Anuluj")).ToArray();
            int choice = await Dialogs.Choose(owner, L.T("Edytor"), L.T($"Którym edytorem otwierać pliki „{key}”?"), options);
            if (choice < 0 || choice == options.Length - 1) return;
            if (choice < installed.Count) App.Config.Editors[key] = installed[choice].Id;
            else App.Config.Editors.Remove(key);
            (owner as MainWindow)?.ScheduleSave();
        };
        with.Items.Add(always);
        cm.Items.Add(with);
    }

    /// <summary>
    /// Dwuklik na programie: uruchomienie (AppImage / ELF bez prawa wykonywania - najpierw pytanie o nadanie prawa),
    /// skrypt - wybór: w terminalu, bez terminala, otwórz w edytorze.
    /// </summary>
    async Task OpenExecutableAsync(string path, ExecKind kind)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var name = PathUtil.Printable(Path.GetFileName(path)); // znak odwracający kierunek nie udaje innego rozszerzenia
        if (kind == ExecKind.Script)
        {
            int choice = await Dialogs.Choose(owner, L.T("Skrypt"),
                L.T($"„{name}” to skrypt z prawem wykonywania. Co zrobić?"),
                L.T("Uruchom w terminalu"), L.T("Uruchom"), L.T("Otwórz w edytorze"), L.T("Anuluj"));
            switch (choice)
            {
                case 0:
                    if (Desktop.RunInTerminal([path], Path.GetDirectoryName(path)!, name) is { } error) App.Ops.Warn(error);
                    return;
                case 1:
                    break;
                case 2:
                    _ = OpenWith.OpenAsync(path);
                    return;
                default:
                    return;
            }
        }
        else if (!Executables.IsExecutable(path))
        {
            var what = kind == ExecKind.AppImage ? "AppImage" : L.T("program");
            if (!await Dialogs.Confirm(owner, L.T("Uruchomić program?"),
                    L.T($"„{name}” to {what}, ale nie ma prawa wykonywania.\n\nNadać prawo wykonywania (chmod +x) i uruchomić? Uruchamiaj tylko programy z zaufanego źródła."),
                    L.T("Nadaj prawo i uruchom"), L.T("Anuluj")))
                return;
            try { Executables.MakeExecutable(path); }
            catch (Exception ex)
            {
                App.Ops.Warn(L.T($"Nie udało się nadać prawa wykonywania:\n{ex.Message}"));
                return;
            }
        }

        App.Ops.Status(L.T($"Uruchamianie: {name}"));
        var result = await Launcher.StartAsync(path, [], Path.GetDirectoryName(path));
        if (result.Error == null)
        {
            App.Ops.Status(L.T($"Uruchomiono: {name}"));
            return;
        }
        var text = L.T($"Nie udało się uruchomić „{name}”.") + "\n\n" + result.Error;
        if (result.Hint == "fuse2")
            text += "\n\n" + L.T($"AppImage potrzebuje biblioteki FUSE 2. Zainstaluj ją: {SystemPackages.Hint(SystemPackages.Fuse2)}");
        App.Ops.Warn(text);
    }

    /// <summary>Archiwum na serwerze: kopia w folderze tymczasowym (pytanie przy dużym pliku), potem wejście do niej.</summary>
    async Task OpenRemoteArchiveAsync(string uri)
    {
        if (await RemoteFiles.DownloadAsync(uri) is { } local) NavigateTo(local);
    }

    async Task OpenFromArchiveAsync(string path)
    {
        if (await ArchiveUi.ExtractForOpenAsync(path) is not { } local) return;
        if (Archives.CanBrowse(local)) NavigateTo(local);
        else await OpenWith.OpenAsync(local);
    }

    async Task RenameSelected()
    {
        if (SelectedFileItems is not { Count: > 0 } sel || sel.Any(i => i.IsDrive)) return;
        var window = TopLevel.GetTopLevel(this) as Window;
        if (window == null) return;
        if (IsArchive)
        {
            App.Ops.Status(Ops.ArchiveReadOnlyText);
            return;
        }
        if (sel.Count > 1 && IsRemote)
        {
            App.Ops.Warn(L.T("Zmiana nazwy wielu plików naraz działa tylko na dysku lokalnym."));
            return;
        }
        if (sel.Count > 1)
        {
            // Kolejność numeracji = kolejność na liście.
            var ordered = sel.OrderBy(i => _shown.IndexOf(i)).ToList();
            var plan = await BatchRenameWindow.Ask(window, ordered);
            if (plan is { Steps.Count: > 0 } or { ToTrash.Count: > 0 }) await App.Ops.RenameReplacingOlderAsync(plan);
            return;
        }
        BeginInlineRename(sel[0].Name, sel[0]);
    }

    /// <summary>Jak w Eksploratorze: element powstaje od razu z domyślną nazwą, a ta czeka na wpisanie.</summary>
    async Task NewFolder() => await CreateAndRename(L.T("Nowy folder"), directory: true);

    async Task NewTextFile() => await CreateAndRename(L.T("Nowy dokument tekstowy.txt"), directory: false);

    /// <summary>Skróty do zaznaczonych obok nich; nazwa pojedynczego od razu czeka na wpisanie, jak przy nowym folderze.</summary>
    async Task CreateShortcut()
    {
        var paths = SelectedPaths;
        if (paths.Count == 0)
        {
            App.Ops.Status(L.T("Zaznacz pliki albo foldery, do których mają powstać skróty"));
            return;
        }
        var current = State.CurrentPath;
        bool rename = paths.Count == 1 && !_resultsMode; // wyniki wyszukiwania: skrót powstaje w folderze pliku, nie na tej liście
        var created = await App.Ops.CreateShortcutsAsync(paths, null, toast: !rename);
        if (!rename || created.Count == 0 || !PathUtil.SamePath(current, State.CurrentPath)) return;
        var name = PathUtil.DisplayName(created[0]);
        if (_filter.Length > 0) CloseSearch(reload: true);
        _grid.SelectedItems.Clear(); // jak niżej: zaznaczony ma zostać tylko nowy skrót
        await LoadAsync(selectName: name);
        if (PathUtil.SamePath(current, State.CurrentPath)) BeginInlineRename(name);
    }

    async Task CreateAndRename(string defaultName, bool directory)
    {
        if (IsArchive)
        {
            App.Ops.Status(Ops.ArchiveReadOnlyText);
            return;
        }
        if (IsRemote)
        {
            if (!directory) return;
            var folder = State.CurrentPath;
            var taken = _folderItems.Select(i => i.Name).ToHashSet(StringComparer.Ordinal);
            var newName = defaultName;
            for (int n = 2; taken.Contains(newName); n++) newName = $"{defaultName} ({n})";
            try
            {
                await Remote.CreateDirectoryAsync(RemotePath.Combine(folder, newName));
            }
            catch (Exception ex)
            {
                App.Ops.Warn(L.T($"Nie udało się utworzyć folderu:\n{ex.Message}"));
                return;
            }
            if (!PathUtil.SamePath(folder, State.CurrentPath)) return;
            if (_resultsMode || _filter.Length > 0) CloseSearch(reload: true); // jak niżej: nazwa na wynikach to nie ten folder
            _grid.SelectedItems.Clear(); // jak niżej: zaznaczony ma zostać tylko nowy folder
            await LoadAsync(selectName: newName);
            BeginInlineRename(newName);
            return;
        }
        var current = State.CurrentPath;
        var path = Path.Combine(current, defaultName);
        if (PathUtil.Exists(path)) path = PathUtil.UniqueName(path, directory);
        try
        {
            if (directory) Directory.CreateDirectory(path);
            else new FileStream(path, FileMode.CreateNew).Dispose(); // nigdy nie zastąpi istniejącego
        }
        catch (Exception ex)
        {
            App.Ops.Warn(directory ? L.T($"Nie udało się utworzyć folderu:\n{ex.Message}") : L.T($"Nie udało się utworzyć pliku:\n{ex.Message}"));
            return;
        }
        var name = Path.GetFileName(path);
        if (!PathUtil.SamePath(current, State.CurrentPath)) return;
        // Nowy element jest w folderze, nie w wynikach: bez tego zmiana nazwy trafiłaby na wynik o tej samej nazwie.
        if (_resultsMode || _filter.Length > 0) CloseSearch(reload: true);
        // Poprzednie zaznaczenie nie zostaje obok nowego elementu: Esc i Delete zabrałyby też tamte pliki.
        _grid.SelectedItems.Clear();
        await LoadAsync(selectName: name);
        if (PathUtil.SamePath(current, State.CurrentPath)) BeginInlineRename(name);
    }

    // =====================================================================
    // Zmiana nazwy w miejscu
    // =====================================================================

    readonly Canvas _renameCanvas = new();
    readonly TextBox _renameBox = new() { IsVisible = false, Padding = new Thickness(3, 0), MinHeight = 0, VerticalContentAlignment = VerticalAlignment.Center, BorderBrush = Look.AccentText, BorderThickness = new Thickness(1) };
    FileItem? _inlineItem;

    /// <summary>Pole edycji nad nazwą elementu. Enter zatwierdza, Esc zostawia starą nazwę, kliknięcie obok zatwierdza.</summary>
    void BeginInlineRename(string name, FileItem? target = null)
    {
        if (_thumbMode)
        {
            RenameWithDialog(name, target);
            return;
        }
        if (_inlineItem != null) EndInlineRename(commit: true, refocus: false);
        var item = ShownItem(name, target);
        if (item == null) return;
        _grid.SelectedItem = item;
        _grid.ScrollIntoView(item, null);
        _grid.UpdateLayout();
        var row = _grid.GetVisualDescendants().OfType<DataGridRow>().FirstOrDefault(r => ReferenceEquals(r.DataContext, item) && r.IsVisible);
        if (row?.TranslatePoint(new Point(0, 0), _renameCanvas) is not Point origin) return;
        const double textLeft = 28; // ikona 16 z marginesami 4 i 8
        _renameBox.FontSize = _grid.FontSize; // układ: pole nazwy na osobnej warstwie, dokładnie nad nazwą w wierszu
        _renameBox.Height = row.Bounds.Height; // układ: pole nazwy na osobnej warstwie, dokładnie nad nazwą w wierszu
        // układ: pole nazwy na osobnej warstwie, dokładnie nad nazwą w wierszu
        _renameBox.Width = Math.Max(120, _grid.Columns[0].ActualWidth - textLeft);
        Canvas.SetLeft(_renameBox, origin.X + textLeft - 4);
        Canvas.SetTop(_renameBox, origin.Y);
        _renameBox.Text = item.Name;
        _inlineItem = item;
        item.IsRenaming = true;
        _renameBox.IsVisible = true; // układ: pole nazwy na osobnej warstwie, dokładnie nad nazwą w wierszu
        _renameBox.Focus();
        int len = item.IsDirectory ? item.Name.Length : Path.GetFileNameWithoutExtension(item.Name).Length;
        _renameBox.SelectionStart = 0;
        _renameBox.SelectionEnd = len > 0 ? len : item.Name.Length;
    }

    /// <summary>
    /// Element do zmiany nazwy: w wynikach wyszukiwania ta sama nazwa występuje w wielu folderach, więc
    /// zaznaczony rozpoznaje się po pełnej ścieżce (po nazwie tylko nowo utworzony).
    /// </summary>
    FileItem? ShownItem(string name, FileItem? target) =>
        target == null
            ? _shown.FirstOrDefault(i => i.Name == name)
            : _shown.FirstOrDefault(i => string.Equals(i.FullPath, target.FullPath, StringComparison.Ordinal));

    async Task RenameRemote(FileItem item, string newName)
    {
        if (_folderItems.Any(i => i.Name == newName))
        {
            App.Ops.Warn(L.T("Element o tej nazwie już istnieje."));
            return;
        }
        var dest = RemotePath.Combine(RemotePath.Parent(item.FullPath) ?? State.CurrentPath, newName);
        var folder = State.CurrentPath;
        try
        {
            await Remote.RenameAsync(item.FullPath, dest);
        }
        catch (Exception ex)
        {
            App.Ops.Warn(L.T($"Nie udało się zmienić nazwy:\n{ex.Message}"));
            return;
        }
        if (PathUtil.SamePath(folder, State.CurrentPath)) await LoadAsync(selectName: newName);
    }

    void EndInlineRename(bool commit, bool refocus)
    {
        if (_inlineItem is not { } item) return;
        _inlineItem = null;
        item.IsRenaming = false;
        _renameBox.IsVisible = false; // układ: pole nazwy na osobnej warstwie, dokładnie nad nazwą w wierszu
        var newName = Renamer.TypedName(item.Name, _renameBox.Text ?? "");
        if (refocus) _grid.Focus();
        if (!commit || newName.Length == 0 || newName == item.Name) return;
        if (Renamer.Validate(newName) is string error)
        {
            App.Ops.Warn(L.T($"Nie można użyć tej nazwy: {error}."));
            return;
        }
        if (RemotePath.IsRemote(item.FullPath))
        {
            _ = RenameRemote(item, newName);
            return;
        }
        var dest = Path.Combine(Path.GetDirectoryName(item.FullPath)!, newName);
        if (Renamer.Occupied(item.FullPath, dest))
        {
            if (BatchRename.ReplaceOlder(item.FullPath, dest) is { } replace) _ = ReplaceOlderOnRename(replace.Plan, replace.OccupantIsOlder, newName);
            else App.Ops.Warn(L.T("Element o tej nazwie już istnieje."));
            return;
        }
        if (App.Ops.Rename(new[] { new RenameStep(item.FullPath, dest) }) > 0)
        {
            RenameResult(item, dest);
            _ = LoadAsync(selectName: newName);
        }
    }

    /// <summary>Zmiana nazwy na liście wyników: element zostaje na niej pod nową nazwą (inaczej znikał jak usunięty).</summary>
    void RenameResult(FileItem old, string dest)
    {
        if (!_resultsMode) return;
        int i = _items.IndexOf(old);
        if (i < 0 || MakeItem(dest) is not { } item) return;
        item.TypeName = Look.TypeName(item);
        item.Match = old.Match;
        var items = _items.ToList();
        items[i] = item;
        _items = items;
        ApplySort(new(PathUtil.Comparer) { dest });
    }

    /// <summary>
    /// „pc (1).txt” → „pc.txt”, gdy „pc.txt” już jest (przeglądarka dopisała „(1)”): pytanie, czy zastąpić starszy
    /// plik. Starszy idzie do kosza, nowszy zostaje pod tą nazwą; Ctrl+Z cofa całość.
    /// </summary>
    async Task ReplaceOlderOnRename(ReplacePlan plan, bool occupantIsOlder, string newName)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var selected = newName;
        newName = PathUtil.Printable(newName); // dalej tylko do pytania
        var text = occupantIsOlder
            ? L.T($"Plik „{newName}” już istnieje i jest starszy.\n\nZastąpić go? Starszy plik trafi do kosza (Ctrl+Z cofa).")
            : L.T($"Plik „{newName}” już istnieje i jest nowszy.\n\nZostawić nowszy? Ten plik (starszy) trafi do kosza (Ctrl+Z cofa).");
        // Przycisk odpowiada na pytanie z treści: gdy starszy jest zmieniany plik, niczego się tu nie „zastępuje”.
        var yes = occupantIsOlder ? L.T("Zastąp starszy plik") : L.T("Zostaw nowszy");
        if (!await Dialogs.Confirm(owner, L.T("Plik o tej nazwie już istnieje"), text, yes, L.T("Anuluj"))) return;
        await App.Ops.RenameReplacingOlderAsync(plan);
        _ = LoadAsync(selectName: selected);
    }

    void InitInlineRename()
    {
        _renameCanvas.Children.Add(_renameBox);
        _renameBox.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter) { EndInlineRename(commit: true, refocus: true); e.Handled = true; }
            else if (e.Key == Key.Escape) { EndInlineRename(commit: false, refocus: true); e.Handled = true; }
        }, RoutingStrategies.Tunnel);
        _renameBox.LostFocus += (_, _) => EndInlineRename(commit: true, refocus: false);
        // Przewinięcie listy rozjechałoby pole z wierszem - zatwierdź, jak Eksplorator.
        _grid.AddHandler(PointerWheelChangedEvent, (_, _) =>
        {
            if (_inlineItem != null) EndInlineRename(commit: true, refocus: false);
        }, RoutingStrategies.Tunnel);
    }

    async void CopyPathsAsText()
    {
        var paths = SelectedPaths;
        if (paths.Count == 0) paths = new[] { State.CurrentPath };
        var clip = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clip == null) return;
        await clip.SetTextAsync(string.Join("\n", paths));
        App.Ops.Status(paths.Count == 1 ? L.T("Skopiowano ścieżkę") : L.T($"Skopiowano {paths.Count} {L.Pl(paths.Count, "ścieżkę", "ścieżki", "ścieżek")}"));
    }

    void SetCurrentAsHome()
    {
        State.HomePath = State.CurrentPath;
        StateChanged?.Invoke();
        App.Ops.Status(L.T($"Folder startowy panelu: {State.CurrentPath}"));
    }

    void ShowInSystemFileManager()
    {
        var path = SelectedPaths.Count == 1 && Directory.Exists(SelectedPaths[0]) ? SelectedPaths[0]
            : IsThisPc ? "/" : State.CurrentPath;
        if (!Desktop.OpenInSystemFileManager(path)) App.Ops.Warn(L.T("Nie znaleziono systemowego menedżera plików (nemo, nautilus, dolphin…)."));
    }

    // =====================================================================
    // Wyszukiwanie
    // =====================================================================

    const int MaxResults = 5000;
    bool _suppressSearch;

    /// <summary>W wierszu ścieżki jest pole szukania.</summary>
    bool Searching => ReferenceEquals(_pathRow.Current, _searchBar);

    static Func<string, bool> SearchMatcher(string text)
    {
        if (text.Contains('*') || text.Contains('?'))
        {
            var rx = new Regex("^" + Regex.Escape(text).Replace("\\*", ".*").Replace("\\?", ".") + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            return name => rx.IsMatch(name);
        }
        return name => name.Contains(text, StringComparison.CurrentCultureIgnoreCase);
    }

    void ToggleSearch()
    {
        if (Searching) CloseSearch(reload: true);
        else ShowSearch("");
    }

    /// <summary>
    /// Pole szukania stoi w miejscu ścieżki, więc musi się od niej wyraźnie różnić: lupa, ramka w kolorze głównym i lekko
    /// zabarwione tło, takie same niezależnie od tego, gdzie jest klawiatura i mysz.
    /// </summary>
    static void MarkSearchBox(TextBox box)
    {
        foreach (var state in new[] { "", "PointerOver", "Focused" })
        {
            box.Resources["TextControlBorderBrush" + state] = Look.AccentText;
            box.Resources["TextControlBackground" + state] = Look.AccentSoft;
            box.Resources["TextControlPlaceholderForeground" + state] = Look.TextColor;
        }
        box.Resources["TextControlBorderThemeThickness"] = box.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(2);
    }

    void ShowSearch(string initial)
    {
        if (IsThisPc)
        {
            App.Ops.Status(L.T("Tu nie ma czego szukać. Najpierw otwórz dysk albo folder."));
            return;
        }
        if (_failed)
        {
            App.Ops.Status(L.T("Tego folderu nie udało się wczytać, więc nie ma w czym szukać."));
            return;
        }
        // Kosz to jedna lista bez podfolderów na dysku: szuka się tylko po nazwach na niej.
        if (IsTrash) _searchScope.SelectedIndex = 0;
        Pieces.Enable(_searchScope, !IsTrash, L.T("Szuka w całym koszu. Podfolderów i treści plików w koszu nie da się przeszukać."));
        _searchBox.PlaceholderText = IsTrash ? L.T("Szukaj w koszu… (działają * i ?)") : L.T("Szukaj… (działają * i ?)");
        _pathRow.Show(_searchBar);
        MarkButton(_searchButton, true);
        _searchBox.Focus();
        if (initial.Length > 0)
        {
            _searchBox.Text = initial;
            _searchBox.CaretIndex = initial.Length;
        }
        else
        {
            _searchBox.SelectAll();
        }
    }

    void CloseSearch(bool reload)
    {
        _searchCts?.Cancel();
        _searchTimer.Stop();
        bool active = _resultsMode || _filter.Length > 0;
        _filter = "";
        _resultsMode = false;
        if (!string.IsNullOrEmpty(_searchBox.Text))
        {
            _suppressSearch = true;
            _searchBox.Text = "";
            _suppressSearch = false;
        }
        _pathRow.Show(_pathBox);
        MarkButton(_searchButton, false);
        SearchNote("");
        if (!reload) return;
        if (active)
        {
            _items = _folderItems;
            ApplySort();
        }
        else UpdateEmptyMessage();
        FocusList();
    }

    void SearchBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            CloseSearch(reload: true);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            _searchTimer.Stop();
            RunSearch(immediate: true);
            FocusList();
            e.Handled = true;
        }
        else if (e.Key == Key.Down)
        {
            FocusList();
            e.Handled = true;
        }
    }

    /// <param name="immediate">Enter w polu szukania: „W treści plików” startuje także przy krótszym tekście niż 3 znaki (D19).</param>
    async void RunSearch(bool immediate = false)
    {
        _searchCts?.Cancel();
        var cts = new CancellationTokenSource();
        _searchCts = cts;
        var text = (_searchBox.Text ?? "").Trim();
        int scope = Math.Max(0, _searchScope.SelectedIndex);

        if (text.Length == 0)
        {
            bool active = _resultsMode || _filter.Length > 0;
            _filter = "";
            _resultsMode = false;
            _items = _folderItems;
            SearchNote("");
            if (active) ApplySort();
            else UpdateEmptyMessage();
            return;
        }

        var query = SearchQuery.Parse(text);
        var errors = query.Errors.Count == 0 ? "" : L.T($" · nie rozumiem: {string.Join(" ", query.Errors)}");
        if (scope == 0)
        {
            _resultsMode = false;
            _filter = text;
            _items = _folderItems;
            ApplySort();
            SearchNote(L.T($"pasuje: {_shown.Count}") + errors);
            if (_shown.Count > 0) _message.Hide();
            else _message.Show(L.T("Nic tu nie pasuje"), IsTrash ? L.F("W koszu nie ma nic, co pasuje do „{0}”.", text) : L.F("W tym folderze nie ma nic, co pasuje do „{0}”.", text), SearchButtons(scope));
            return;
        }

        // Od tego miejsca lista pokazuje tylko wyniki. Gdy ich nie ma, komunikat mówi dlaczego i co dalej.
        _filter = "";
        _resultsMode = true;
        _items = new List<FileItem>();
        ApplySort();

        if (IsArchive)
        {
            NoResults(L.T("Archiwum można przeszukać tylko w bieżącym folderze"), L.T("Żeby szukać głębiej, wypakuj archiwum do zwykłego folderu."), errors, SearchButtons(scope));
            return;
        }
        if (scope == ContentScope && (IsRemote || !ContentSearch.Supported(State.CurrentPath)))
        {
            NoResults(L.T("Na serwerze nie da się szukać w treści plików"), L.T("Program musiałby najpierw pobrać wszystkie pliki. Szukaj po nazwie albo skopiuj folder na dysk."), errors, SearchButtons(scope));
            return;
        }
        if (scope == ContentScope && query.Text.Length == 0)
        {
            NoResults(L.T("Wpisz tekst do znalezienia w plikach"), L.T("Filtry, np. typ:pdf, zawężają szukanie, ale tekst też jest potrzebny."), errors);
            return;
        }
        if (scope == ContentScope && !immediate && query.Text.Length < ContentSearchMinChars)
        {
            // D19: na żywo dopiero od 3 znaków.
            NoResults(L.T("Wpisz co najmniej 3 znaki albo naciśnij Enter"), "", errors);
            return;
        }
        // plocate dostaje sam fragment nazwy (albo rozszerzenie z filtra), resztę filtrów sprawdzamy na wynikach.
        var needle = query.Text.Length > 0 ? query.Text : query.SingleExtension is { } extension ? "*" + extension : "";
        if (scope == 2 && Locate.Tool == null)
        {
            NoResults(L.T("Do szukania na całym komputerze brakuje programu"),
                L.F("Potrzebny jest pakiet plocate. Po instalacji system tworzy spis wszystkich plików, co może potrwać kilka minut. Polecenie do terminala: {0}", SystemPackages.Hint(SystemPackages.Plocate)), errors,
                [.. ProgramAdvice.Buttons(SystemPackages.Plocate, () => RunSearch(immediate: true), why => NoResults(L.T("Nie udało się zainstalować programu"), why, "", SearchButtons(scope))), .. SearchButtons(scope)]);
            return;
        }
        if (scope == 2 && needle.Length == 0)
        {
            NoResults(L.T("Wpisz też fragment nazwy"), L.T("Na całym komputerze sam filtr nie wystarczy. Dopisz fragment nazwy albo jeden typ, np. typ:pdf."), errors);
            return;
        }

        SearchNote(L.T("szukam…"));
        _message.Show(L.T("Szukam…"), "", Look.Button(L.T("Przerwij"), () =>
        {
            cts.Cancel();
            NoResults(L.T("Przerwano szukanie"), "", "", RetrySearch());
        }));
        try
        {
            if (scope == ContentScope) await RunContentSearch(query, errors, cts);
            else await RunNameSearch(query, scope, needle, errors, cts);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (cts.IsCancellationRequested) return;
            // Spis plocate powstaje raz na dobę: tuż po instalacji jeszcze go nie ma.
            if (ex is Locate.NoDatabaseException)
                NoResults(L.T("System nie ma jeszcze spisu plików"), L.F("Szukanie na całym komputerze czyta spis, który system odnawia raz na dobę. Żeby utworzyć go teraz, wykonaj w terminalu: {0}", Locate.UpdateCommand), "",
                    ProgramAdvice.Copy(Locate.UpdateCommand), RetrySearch());
            else NoResults(L.T("Nie udało się przeszukać"), L.F("Odpowiedź systemu: {0}", SystemMessages.Explain(ex.Message)), "", RetrySearch());
        }
    }

    Button RetrySearch() => Look.Button(L.T("Spróbuj ponownie"), () => RunSearch(immediate: true));

    /// <summary>Lista jest pusta: komunikat zamiast wyników, a pod listą krótko to samo.</summary>
    void NoResults(string title, string text, string errors, params Button[] actions)
    {
        SearchNote((_shown.Count == 0 ? L.T("brak wyników") : L.T($"wyniki: {_shown.Count}")) + errors);
        if (_shown.Count == 0) _message.Show(title, text, actions);
        else _message.Hide();
    }

    /// <summary>Co jeszcze można zrobić, gdy nic nie znaleziono: poszukać szerzej (albo węziej, gdy szerzej się nie da).</summary>
    Button[] SearchButtons(int scope)
    {
        var buttons = new List<Button>();
        if (scope == 0 && !IsArchive && !IsTrash) buttons.Add(Look.Button(L.T("Szukaj w podfolderach"), () => _searchScope.SelectedIndex = 1));
        if (scope != 0 && (IsArchive || scope == ContentScope && IsRemote)) buttons.Add(Look.Button(L.T("Szukaj w tym folderze"), () => _searchScope.SelectedIndex = 0));
        if (scope == 1 && !IsRemote && !IsArchive) buttons.Add(Look.Button(L.T("Szukaj na całym komputerze"), () => _searchScope.SelectedIndex = 2));
        if (scope == 2) buttons.Add(Look.Button(L.T("Szukaj w podfolderach"), () => _searchScope.SelectedIndex = 1));
        buttons.Add(Look.Button(L.T("Wyczyść szukanie"), () => CloseSearch(reload: true)));
        return buttons.ToArray();
    }

    async Task RunNameSearch(SearchQuery query, int scope, string needle, string errors, CancellationTokenSource cts)
    {
        List<FileItem> results;
        bool cut = false;
        if (scope == 2)
        {
            var raw = await Locate.SearchAsync(needle, MaxResults, cts.Token);
            if (cts.IsCancellationRequested) return;
            cut = raw.Count >= MaxResults;
            results = await Task.Run(() => raw.Select(MakeItem).OfType<FileItem>().Where(i => query.Matches(i, TagsOf)).ToList(), cts.Token);
        }
        else
        {
            var bag = new List<FileItem>();
            var root = State.CurrentPath;
            var task = Task.Run(() => SearchRecursive(root, query, bag, cts.Token), cts.Token);
            while (!task.IsCompleted)
            {
                await Task.WhenAny(task, Task.Delay(500));
                if (cts.IsCancellationRequested) return;
                List<FileItem> snapshot;
                lock (bag) snapshot = bag.ToList();
                if (snapshot.Count == _items.Count) continue;
                SetResults(snapshot);
                SearchNote(L.T($"szukam… {snapshot.Count}"));
            }
            await task;
            lock (bag) results = bag.ToList();
        }
        if (cts.IsCancellationRequested) return;
        SetResults(results);
        NothingFound(scope, query);
        SearchNote((cut || results.Count >= MaxResults ? L.T($"wyniki: {results.Count} (pierwsze {MaxResults})") : L.T($"wyniki: {results.Count}")) + errors,
            scope == 2 ? L.T("Spis plików całego komputera (plocate) system odnawia raz na dobę: najnowszych plików może tu jeszcze nie być.") : null);
    }

    void NothingFound(int scope, SearchQuery query)
    {
        if (_shown.Count > 0) return;
        _message.Show(L.T("Nic nie znaleziono"), scope switch
        {
            2 => L.T("Spis plików całego komputera system odnawia raz na dobę, więc najnowszych plików może w nim jeszcze nie być."),
            ContentScope => L.F("Żaden plik w tym folderze i podfolderach nie zawiera „{0}”.", query.Text),
            _ => L.T("W tym folderze i podfolderach nie ma takiej nazwy."),
        } + (App.Config.ShowHidden || scope == 2 ? "" : " " + L.T("Ukryte pliki i foldery są pomijane.")), SearchButtons(scope));
    }

    /// <summary>Pozycja „W treści plików” na liście zasięgu szukania.</summary>
    const int ContentScope = 3;
    /// <summary>D19: „W treści plików” na żywo od tylu znaków, po dłuższej pauzie; Enter startuje od razu.</summary>
    const int ContentSearchMinChars = 3;
    const int ContentSearchDelayMs = 800, NameSearchDelayMs = 220;

    /// <summary>Szukanie tekstu w zawartości plików folderu i podfolderów (Core ContentSearch); wyniki dochodzą w trakcie.</summary>
    async Task RunContentSearch(SearchQuery query, string errors, CancellationTokenSource cts)
    {
        var bag = new List<FileItem>();
        var search = new ContentSearch(State.CurrentPath, query.Text, new ContentSearchOptions
        {
            SkipHidden = !App.Config.ShowHidden,
            MaxHits = MaxResults,
            Filter = query.HasFilters ? f => query.Matches(f.Name, false, f.Size, f.Modified, () => FileLabels.Read(Path.Combine(f.Folder.FullPath, f.Name)).Tags) : null,
        });
        var task = search.RunAsync(hit =>
        {
            if (MakeItem(hit.Path) is not { } item) return;
            item.Match = hit.Text;
            lock (bag) bag.Add(item);
        }, cts.Token);
        while (!task.IsCompleted)
        {
            await Task.WhenAny(task, Task.Delay(500));
            if (cts.IsCancellationRequested) return;
            List<FileItem> snapshot;
            lock (bag) snapshot = bag.ToList();
            if (snapshot.Count != _items.Count) SetResults(snapshot);
            SearchNote(L.T($"szukam w treści… {snapshot.Count} · przejrzano {search.Progress.Searched:N0}"));
        }
        await task;
        if (cts.IsCancellationRequested) return;
        List<FileItem> results;
        lock (bag) results = bag.ToList();
        SetResults(results);
        NothingFound(ContentScope, query);
        var p = search.Progress;
        SearchNote((results.Count >= MaxResults ? L.T($"wyniki: {results.Count} (pierwsze {MaxResults})") : L.T($"wyniki: {results.Count}"))
                   + (p.NoTool == 0 ? "" : L.T($" · pominięte PDF: {p.NoTool:N0}")) + L.T($" · przejrzano {p.Searched:N0}")
                   + (p.Binary + p.TooLarge > 0 ? L.T($" · pominięte binarne i duże: {p.Binary + p.TooLarge:N0}") : "") + errors,
            L.T($"Przejrzane teksty i dokumenty: {p.Searched:N0}\nPominięte binarne: {p.Binary:N0}\nPominięte za duże: {p.TooLarge:N0}\nBłędy odczytu: {p.Errors:N0}"),
            p.NoTool == 0 ? null : new StripOffer("pdf", "", L.T("Program nie może teraz czytać tekstu z plików PDF."), L.T("Jak szukać w PDF…"), ExplainPdfSearch));
    }

    /// <summary>Dlaczego PDF są pomijane i co z tym zrobić: brak programów albo system blokuje piaskownicę.</summary>
    async void ExplainPdfSearch()
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        await new PreviewHelpWindow(L.T("Szukanie w plikach PDF")).ShowOverAsync(owner);
        RunSearch(immediate: true);
    }

    void SetResults(List<FileItem> results)
    {
        foreach (var item in results)
        {
            item.TypeName = Look.TypeName(item);
            if (!item.IsDirectory && AnalysisWorker.Instance.TryGetCached(item, out var r)) item.A = r;
        }
        _items = results;
        ApplySort(SelectedPaths.ToHashSet());
        if (_shown.Count > 0) _message.Hide(); // „Szukam…” nie zostaje na wynikach
        RefreshLabels(results, again: false);
    }

    static void SearchRecursive(string root, SearchQuery query, List<FileItem> bag, CancellationToken ct)
    {
        var skip = App.Config?.ShowHidden == true ? 0 : FileAttributes.Hidden | FileAttributes.System;
        foreach (var fsi in NameSearch.Find(root, query.Text, skip, ct))
        {
            var item = ToItem(fsi);
            if (item == null || !query.Matches(item, TagsOf)) continue;
            lock (bag)
            {
                bag.Add(item);
                if (bag.Count >= MaxResults) return;
            }
        }
    }

    static FileItem? MakeItem(string path)
    {
        try
        {
            FileSystemInfo fsi = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
            return fsi.Exists ? ToItem(fsi) : null;
        }
        catch
        {
            return null;
        }
    }
}
