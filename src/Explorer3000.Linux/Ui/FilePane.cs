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
    readonly Border _saveHostBar;
    readonly TextBlock _saveHostText;
    readonly Button _saveHostButton;
    string? _barKey;
    Action? _barAction;
    readonly TextBox _searchBox;
    readonly ComboBox _searchScope;
    readonly TextBlock _searchStatus;
    readonly TextBlock _error;
    readonly StackPanel _errorBox;
    /// <summary>Przycisk pod komunikatem: okno administratora (brak uprawnień) albo zmiana protokołu połączenia.</summary>
    readonly Button _errorAdmin = new() { HorizontalAlignment = HorizontalAlignment.Center, IsVisible = false };
    readonly Canvas _overlay;
    readonly Border _dragLabel;
    readonly TextBlock _dragText;
    readonly Button _analystButton;
    readonly Dictionary<DataGridColumn, string> _keys = new();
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
    readonly TextBlock _unreadableText;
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
        Button IconButton(char symbol, string tip, Action action)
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
            ToolTip.SetTip(b, tip);
            b.Click += (_, _) => action();
            return b;
        }

        // Dwa wiersze: ścieżka na całą szerokość, pod nią przyciski.
        var header = new DockPanel { LastChildFill = false };
        _pathBox.Margin = new Thickness(0, 0, 0, 6);
        var headerWrap = new StackPanel { Margin = new Thickness(8, 8, 8, 6), Children = { _pathBox, header } };
        var left = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 4, 0) };
        left.Children.Add(IconButton(Look.Sym.ArrowLeft, L.T("Wstecz (Alt+←)"), GoBack));
        left.Children.Add(IconButton(Look.Sym.ArrowRight, L.T("Dalej (Alt+→)"), GoForward));
        left.Children.Add(IconButton(Look.Sym.ArrowUp, L.T("W górę (Backspace)"), GoUp));
        var homeButton = IconButton(Look.Sym.Home, L.T("Folder domowy panelu"), GoHome);
        left.Children.Add(homeButton);
        DockPanel.SetDock(left, Dock.Left);
        header.Children.Add(left);

        var right = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4, 0, 0, 0) };
        var searchButton = IconButton(Look.Sym.Search, L.T("Szukaj (Ctrl+F albo zacznij pisać)"), ToggleSearch);
        right.Children.Add(searchButton);
        BuildThumbControls(right);
        Button? columnsButton = null;
        columnsButton = IconButton(Look.Sym.Columns, L.T("Kolumny w tym panelu (też prawy klik na nagłówku listy)"), () => ShowColumnMenu(columnsButton));
        right.Children.Add(columnsButton);
        _analystButton = IconButton(Look.Sym.Shield, L.T("Widok analityka (Ctrl+Shift+A)"), ToggleAnalystView);
        right.Children.Add(_analystButton);
        var refreshButton = IconButton(Look.Sym.Refresh, L.T("Odśwież (F5)"), HardRefresh);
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
            (refreshButton, HardRefresh), (homeButton, GoHome), (searchButton, ToggleSearch),
            (columnsButton, () => ShowColumnMenu(_moreButton)), (_analystButton, ToggleAnalystView), (_viewButton, ToggleThumbs),
        };
        _moreButton = IconButton(Look.Sym.Navigation, L.T("Więcej"), () =>
        {
            var cm = new ContextMenu();
            foreach (var (button, run) in overflow.Reverse())
            {
                if (!_overflow.Contains(button)) continue;
                var mi = new MenuItem { Header = ToolTip.GetTip(button) };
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
        _searchBox = new TextBox { PlaceholderText = L.T("Szukaj… (działają * i ?)") };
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
            ItemsSource = new[] { L.T("Ten folder"), L.T("Z podfolderami"), L.T("Cały komputer (plocate)"), L.T("W treści plików") },
            SelectedIndex = 0,
            MaxWidth = 210,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            Margin = new Thickness(6, 0, 0, 0),
        };
        _searchScope.SelectionChanged += (_, _) =>
        {
            if (_searchBar != null && _searchBar.IsVisible) RunSearch();
        };
        _searchStatus = Look.Text("", 12, muted: true);
        _searchStatus.Margin = new Thickness(2, 2, 0, 0);
        _searchStatus.IsVisible = false;
        _searchStatus.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBlock.TextProperty) _searchStatus.IsVisible = !string.IsNullOrEmpty(_searchStatus.Text);
        };
        var closeSearch = new Button { Content = "✕", Padding = new Thickness(9, 4), Margin = new Thickness(6, 0, 0, 0) };
        closeSearch.Click += (_, _) => CloseSearch(reload: true);
        // W wąskim panelu pole i zakres dzielą się miejscem (stała szerokość zakresu zostawiała na wpisywanie kilka pikseli).
        _searchBar = new Grid { Margin = new Thickness(6, 0, 6, 4), IsVisible = false, ColumnDefinitions = new ColumnDefinitions("*,*,Auto"), RowDefinitions = new RowDefinitions("Auto,Auto") };
        _searchBar.ColumnDefinitions[1].MaxWidth = 216;
        Grid.SetColumn(_searchScope, 1);
        Grid.SetColumn(closeSearch, 2);
        Grid.SetRow(_searchStatus, 1);
        Grid.SetColumnSpan(_searchStatus, 3);
        _searchBar.Children.Add(_searchBox);
        _searchBar.Children.Add(_searchStatus);
        _searchBar.Children.Add(_searchScope);
        _searchBar.Children.Add(closeSearch);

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
            Margin = new Thickness(4, 0, 4, 4),
            Padding = new Thickness(8, 2, 8, 16),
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
        _grid.SelectionChanged += (_, _) => InfoChanged?.Invoke(this);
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

        _error = new TextBlock
        {
            IsVisible = false,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(24),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = Look.Muted,
        };
        _errorAdmin.Click += (_, _) => _errorActionHandler?.Invoke();
        _errorBox = new StackPanel
        {
            IsVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _error, _errorAdmin },
        };
        _error.IsVisible = true;

        // ---------------- etykieta przeciągania
        _dragText = new TextBlock { Foreground = Look.OnAccent, FontWeight = FontWeight.SemiBold };
        _dragLabel = new Border { Background = Look.Accent, CornerRadius = new CornerRadius(5), Padding = new Thickness(9, 4), Child = _dragText, IsVisible = false };
        _overlay = new Canvas { IsHitTestVisible = false };
        _overlay.Children.Add(_dragLabel);

        // ---------------- baner „Zapisz połączenie w Hostach” (udział SMB spoza Hostów)
        _saveHostText = Look.Text("", 12.5);
        _saveHostText.TextWrapping = TextWrapping.Wrap;
        _saveHostText.VerticalAlignment = VerticalAlignment.Center;
        var saveHost = new Button { Background = Look.Accent, Foreground = Look.OnAccent, Padding = new Thickness(12, 5), Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        _saveHostButton = saveHost;
        saveHost.Click += (_, _) => _barAction?.Invoke();
        var closeSaveHost = new Button { Content = "✕", Padding = new Thickness(9, 4), Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(closeSaveHost, L.T("Nie teraz (do ponownego uruchomienia programu)"));
        closeSaveHost.Click += (_, _) =>
        {
            if (_barKey != null) SaveHostDismissed.Add(_barKey);
            UpdateSaveHostBar();
        };
        // Szeroki panel: tekst, przycisk i ✕ w jednym wierszu; wąski: przycisk pod tekstem (inaczej tekst dostaje
        // kilka pikseli i łamie się po jednej literze).
        var saveHostRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), RowDefinitions = new RowDefinitions("Auto,Auto") };
        Grid.SetColumn(saveHost, 1);
        Grid.SetColumn(closeSaveHost, 2);
        saveHostRow.Children.Add(_saveHostText);
        saveHostRow.Children.Add(saveHost);
        saveHostRow.Children.Add(closeSaveHost);
        saveHostRow.SizeChanged += (_, e) =>
        {
            bool narrow = e.NewSize.Width < 520;
            Grid.SetRow(saveHost, narrow ? 1 : 0);
            Grid.SetColumn(saveHost, narrow ? 0 : 1);
            saveHost.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
            saveHost.Margin = narrow ? new Thickness(0, 6, 0, 0) : new Thickness(10, 0, 0, 0);
        };
        _saveHostBar = new Border
        {
            BorderBrush = Look.Accent,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 6),
            Margin = new Thickness(6, 0, 6, 4),
            Child = saveHostRow,
            IsVisible = false,
        };

        _unreadableText = Look.Text("", 12, muted: true);
        _unreadableText.Margin = new Thickness(12, 0, 12, 6);
        _unreadableText.TextWrapping = TextWrapping.Wrap;
        _unreadableText.HorizontalAlignment = HorizontalAlignment.Left;
        _unreadableText.Background = Brushes.Transparent; // dymek także między literami
        _unreadableText.IsVisible = false;
        ToolTip.SetTip(_unreadableText, UnreadableNames.Explanation);

        var body = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*,Auto") };
        Grid.SetRow(_unreadableText, 4);
        Grid.SetRow(_saveHostBar, 1);
        Grid.SetRow(_searchBar, 2);
        var thumbs = BuildThumbList(gridHost);
        Grid.SetRow(gridHost, 3);
        Grid.SetRow(thumbs, 3);
        Grid.SetRow(_errorBox, 3);
        Grid.SetRowSpan(_overlay, 5);
        Grid.SetRowSpan(_renameCanvas, 5);
        body.Children.Add(headerWrap);
        body.Children.Add(_saveHostBar);
        body.Children.Add(_searchBar);
        body.Children.Add(gridHost);
        body.Children.Add(thumbs);
        body.Children.Add(_errorBox);
        body.Children.Add(_unreadableText);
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
            MinWidth = 140,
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
                var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                sp.Children.Add(icon);
                sp.Children.Add(texts);
                return sp;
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
        Text("Modified", L.T("Data modyfikacji"), nameof(FileItem.ModifiedText), 160);
        Text("Created", L.T("Data utworzenia"), nameof(FileItem.CreatedText), 135);
        Text("Type", L.T("Typ"), nameof(FileItem.TypeName), 110);
        Text("Size", L.T("Rozmiar"), nameof(FileItem.SizeText), 105);

        var perms = new DataGridTemplateColumn
        {
            Header = L.T("Uprawnienia"),
            Width = new DataGridLength(105),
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
        Text("Ads", "xattr", "A?.AdsText", 60);
        Text("Entropy", L.T("Entropia"), "A?.EntropyText", 80);

        void Add(DataGridColumn c, string key, string header)
        {
            _keys[c] = key;
            _headers[c] = header;
            _grid.Columns.Add(c);
        }
    }

    readonly Dictionary<Control, double> _buttonWidths = new();
    readonly HashSet<Control> _overflow = new(); // przyciski nagłówka schowane do „⋯”
    Button _moreButton = null!;
    Action? _fitHeader;

    void FitHeader(DockPanel header, Panel left, Panel right, Control[] optional)
    {
        double FullWidth(Control c)
        {
            if (c.IsVisible && c.Bounds.Width > 0) _buttonWidths[c] = c.Bounds.Width + c.Margin.Left + c.Margin.Right;
            return _buttonWidths.TryGetValue(c, out var w) ? w : 36;
        }
        bool Wanted(Control c) => c != _viewButton || !IsPlace;
        // Szerokość przycisków, które powinny być widoczne (także schowanych z braku miejsca), i marginesów obu grup.
        double all = left.Children.Concat(right.Children)
            .Where(c => c != _moreButton && Wanted(c) && (c != _thumbSlider || c.IsVisible))
            .Sum(FullWidth) + left.Margin.Left + left.Margin.Right + right.Margin.Left + right.Margin.Right;
        double free = header.Bounds.Width - all;
        if (free < 0) free -= FullWidth(_moreButton);
        _overflow.Clear();
        foreach (var c in optional.Where(Wanted))
        {
            bool hide = free < 0;
            if (hide)
            {
                free += FullWidth(c);
                _overflow.Add(c);
            }
            c.IsVisible = !hide;
        }
        _moreButton.IsVisible = _overflow.Count > 0;
    }

    void UpdateColumns()
    {
        bool pc = IsThisPc;
        bool trash = IsTrash;
        var visible = State.GetActiveColumns();
        double w = Bounds.Width;
        bool changed = w != _columnsWidth;
        _columnsWidth = w;
        foreach (var (col, key) in _keys)
        {
            bool show = key switch
            {
                "Name" => true,
                "Folder" => _resultsMode || trash,
                "Match" => _resultsMode && _searchScope.SelectedIndex == ContentScope,
                _ => visible.Contains(key),
            };
            if (pc) show = key is "Name" or "Type" or "Size";
            else if (trash) show = key is "Name" or "Folder" or "Modified" or "Size" || key == "Type" && (w <= 0 || w >= 700);
            else if (!State.AnalystView && w > 0)
            {
                if (key == "Modified" && w < 430) show = false;
                if (key == "Type" && w < 560) show = false;
            }
            if (col.IsVisible != show) changed = true;
            col.IsVisible = show;
            if (key == "Size") col.Width = new DataGridLength(pc ? 190 : 105);
            var header = key == "Size" && pc ? L.T("Wolne miejsce")
                : trash && key == "Folder" ? L.T("Oryginalne miejsce")
                : trash && key == "Modified" ? L.T("Data usunięcia")
                : _headers[col];
            if (!pc && key == State.SortBy)
            {
                // Kolumna, po której sortujemy: kolor akcentu, pogrubienie i strzałka.
                // Strzałka osobno, żeby przy wąskiej kolumnie obcinała się nazwa, a nie strzałka.
                var arrow = new TextBlock { Text = State.SortDescending ? "▼" : "▲", FontSize = 9, Foreground = Look.Accent, Margin = new Thickness(5, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                DockPanel.SetDock(arrow, Dock.Right);
                col.Header = new DockPanel
                {
                    Children =
                    {
                        arrow,
                        new TextBlock { Text = header, Foreground = Look.Accent, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center },
                    },
                };
            }
            else col.Header = header;
        }
        // Jak w Windows: włączony widok = ramka w kolorze akcentu, 2 px.
        if (State.AnalystView)
        {
            _analystButton.BorderBrush = Look.Accent;
            _analystButton.BorderThickness = new Thickness(2);
        }
        else
        {
            _analystButton.ClearValue(BorderBrushProperty);
            _analystButton.ClearValue(BorderThicknessProperty);
        }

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
        double w = Math.Max(name.MinWidth, Math.Floor(avail - others - 14)); // 14: pasek przewijania nad listą
        _nameAutoWidth = w;
        name.Width = new DataGridLength(w);
    }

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
            _frame.BorderBrush = value ? Look.Accent : Look.Stroke;
        }
    }

    void Activate()
    {
        if (!_isActive) Activated?.Invoke(this);
    }

    public void FocusList()
    {
        if (_thumbMode) _thumbs.Focus();
        else _grid.Focus();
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
            return !_errorBox.IsVisible && RemotePath.LoginInfo(State.CurrentPath) is { } login ? $"{login} · {text}" : text;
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

    /// <summary>Komunikat zamiast listy (błąd, brak połączenia) - lista jest ukryta i nie dostaje klawiszy.</summary>
    public bool ShowsError => _errorBox.IsVisible;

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
                return;
            }
    }

    public void GoUp()
    {
        if (IsPlace) return;
        if (IsRemote)
        {
            if (RemotePath.Parent(State.CurrentPath) is { } up)
                NavigateTo(up, selectName: RemotePath.Name(State.CurrentPath));
            return;
        }
        var parent = Directory.GetParent(State.CurrentPath)?.FullName;
        if (parent != null) NavigateTo(parent, selectName: Path.GetFileName(State.CurrentPath));
        else NavigateTo(KnownPaths.ThisPc, selectName: State.CurrentPath);
    }

    public void GoHome()
    {
        if (!NavigateTo(State.HomePath)) App.Ops.Warn(L.T($"Folder domowy panelu nie istnieje:\n{State.HomePath}"));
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
        UpdateSaveHostBar();
    }

    /// <summary>Udziały, przy których zamknięto baner „Zapisz połączenie” (do ponownego uruchomienia programu).</summary>
    static readonly HashSet<string> SaveHostDismissed = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>„serwer/udział” bieżącego folderu SMB; null poza udziałem.</summary>
    string? ShareKey() =>
        HostActions.ShareFromGvfsPath(State.CurrentPath) is { } h && h.Methods.FirstOrDefault() is { Share: { } share }
            ? $"{h.Address}/{share}" : null;

    /// <summary>
    /// Baner nad listą (jeden naraz): FTP bez szyfrowania, choć serwer umie FTPS → „Przełącz na FTPS”;
    /// udział SMB, którego nie ma w „Hosty” → „Zapisz połączenie w Hostach…”. Zamknięty krzyżykiem nie wraca.
    /// </summary>
    void UpdateSaveHostBar()
    {
        var path = State.CurrentPath;
        (string Key, string Text, string Button, Action Act)? bar = null;
        if (RemotePath.IsRemote(path) && Remote.ConnectionFor(path) is { } c && RemoteProbe.OffersTls(c))
            bar = ($"ftp:{c.Host}:{c.Port}",
                L.T($"Połączenie z {c.Host} idzie zwykłym FTP - hasło i pliki są przesyłane jawnym tekstem. Ten serwer obsługuje szyfrowanie (FTPS)."),
                L.T("Przełącz na FTPS"),
                () => { NavigateTo(RemoteProbe.Apply(c, RemoteProbe.FtpsSuggestion, State.CurrentPath)); });
        else if (!AdminMode.Active && ShareKey() is { } key && UnsavedShare() is { } unsaved)
            bar = App.Hosts.IsLocked || HostEdit.SaveTarget(App.Hosts.Database, unsaved) is not { } host
                ? (key, L.T($"smb://{key} nie jest zapisany w Hostach - po zapisie otworzysz go jednym kliknięciem z paska bocznego."),
                    L.T("Zapisz połączenie w Hostach…"), SaveShareToHosts)
                : (key, L.T($"smb://{key} nie jest zapisany w hoście {host.DisplayName} - po dodaniu otworzysz go jednym kliknięciem z paska bocznego."),
                    L.T($"Dodaj do hosta {host.DisplayName}…"), SaveShareToHosts);
        if (bar is not { } b || SaveHostDismissed.Contains(b.Key))
        {
            _saveHostBar.IsVisible = false;
            _barKey = null;
            _barAction = null;
            return;
        }
        _barKey = b.Key;
        _barAction = b.Act;
        _saveHostText.Text = b.Text;
        _saveHostButton.Content = b.Button;
        _saveHostBar.IsVisible = true;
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
        var path = State.CurrentPath;
        bool first = _firstLoad;
        _firstLoad = false;
        if (RemotePath.IsRemote(path) && (first || _awaitingConnect && !navigation)
            && Remote.ConnectionFor(path) is { } waiting && Remote.WouldAskSecret(waiting))
        {
            _awaitingConnect = true;
            ShowError(L.T($"Połączenie z {waiting.User}@{waiting.Host} wymaga hasła.\n{path}"), L.T("Połącz"), () =>
            {
                _awaitingConnect = false;
                _ = LoadAsync(navigation: true);
            });
            return;
        }
        _awaitingConnect = false;
        _lockedShown = false;
        if (navigation) _sizesCts?.Cancel();
        // Zaszyfrowana, zablokowana baza: połączenie jest, tylko go nie widać - bez „Brak zapisanego połączenia”.
        if (RemotePath.IsRemote(path) && App.Hosts.IsLocked && Remote.ConnectionFor(path) == null)
        {
            _lockedShown = true;
            ShowError(L.T($"Baza hostów jest zablokowana.\n{path}"), L.T("Odblokuj…"), async () =>
            {
                if (await HostsVaultUi.EnsureUnlockedAsync(TopLevel.GetTopLevel(this) as Window)) _ = LoadAsync(navigation: true);
            });
            return;
        }

        List<FileItem> items;
        // Liczy tylko zwykłe wczytanie folderu (nie kosz, dyski, archiwum ani serwer).
        var unreadable = new UnreadableNames(path);
        try
        {
            items = RemotePath.IsRemote(path)
                ? await EnumerateRemote(path, cts.Token)
                : await Task.Run(() => KnownPaths.IsThisPc(path) ? EnumerateDrives()
                    : KnownPaths.IsTrash(path) ? EnumerateTrash()
                    : Archives.IsInside(path) ? Archives.ListItems(path, App.Config?.ShowHidden == true)
                    : Enumerate(path, unreadable, cts.Token), cts.Token);
        }
        catch (ArchivePasswordException)
        {
            // Zaszyfrowana lista (7z z szyfrowanymi nagłówkami): okno hasła, potem wczytanie jeszcze raz.
            if (cts.IsCancellationRequested || !PathUtil.SamePath(path, State.CurrentPath)) return;
            if (await ArchiveUi.WithPasswordAsync(() => Task.Run(() => Archives.ListItems(path, true))))
                await LoadAsync(navigation, selectName);
            else ShowError(L.T($"Archiwum jest zaszyfrowane.\n{path}"), L.T("Podaj hasło"), () => _ = LoadAsync(navigation: true));
            return;
        }
        catch (RemoteCancelledException)
        {
            if (!cts.IsCancellationRequested && PathUtil.SamePath(path, State.CurrentPath))
                ShowError(L.T($"Nie połączono z serwerem.\n{path}\n\nOdśwież (F5), żeby spróbować jeszcze raz."));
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
                    ShowError(m.Message, L.T($"Zmień na {s.Name} i połącz"), () => NavigateTo(RemoteProbe.Apply(m.Connection, s, path)));
                else ShowError(m.Message);
            }
            return;
        }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested && PathUtil.SamePath(path, State.CurrentPath))
            {
                bool denied = ex is UnauthorizedAccessException;
                var stale = Gvfs.Contains(path) ? await Gvfs.ExplainStaleShareAsync(ex.Message, path) : null;
                if (stale != null)
                {
                    if (PathUtil.SamePath(path, State.CurrentPath)) ShowError(stale);
                    return;
                }
                ShowError(denied
                    ? L.T($"Brak uprawnień do tego folderu.\n{path}")
                    : L.T($"Nie można otworzyć folderu.\n{ex.Message}"),
                    denied && AdminMode.Available ? L.T("Otwórz jako administrator") : null,
                    denied && AdminMode.Available ? () => OpenAsAdmin(path) : null);
            }
            return;
        }
        if (cts.IsCancellationRequested || !PathUtil.SamePath(path, State.CurrentPath)) return;

        // Przed porównaniem z listą: nowy plik z nieczytelną nazwą zmienia tylko ten licznik.
        _unreadable = unreadable.Count;
        ShowUnreadable();

        // Odświeżenie bez zmian na dysku: nic nie przebudowuj. Przy wynikach wyszukiwania nie: usunięty plik z
        // podfolderu nie zmienia listy tego folderu, a ma zniknąć z wyników.
        if (!navigation && !ListIsStale && selectName == null && !_resultsMode && _grid.IsVisible && SameListing(_folderItems, items)) return;

        foreach (var item in items)
        {
            if (!item.IsDrive) item.TypeName = Look.TypeName(item);
            if (!item.IsDirectory && !RemotePath.IsRemote(path) && !Archives.IsInside(path) && AnalysisWorker.Instance.TryGetCached(item, out var r)) item.A = r;
        }

        if (App.Ops.HasCut)
            foreach (var item in items) item.IsCut = App.Ops.IsCut(item.FullPath);

        bool wasHidden = !_grid.IsVisible;
        _errorBox.IsVisible = false;
        _grid.IsVisible = true;
        // Lista ukryta od startu (komunikat) nie miała szerokości - kolumnę Nazwa trzeba dopasować teraz,
        // inaczej wypycha Rozmiar i resztę poza panel.
        if (wasHidden) Dispatcher.UIThread.Post(FitNameColumn, DispatcherPriority.Background);
        UpdateViewHosts();
        if (navigation) UpdateSaveHostBar();
        // Zaznaczenie z tej chwili (nie sprzed wczytywania): kliknięte w międzyczasie nie wraca do starego.
        var keep = navigation ? new HashSet<string>(PathUtil.Comparer) : SelectedPaths.ToHashSet(PathUtil.Comparer);
        _folderItems = items;
        _listedPath = path;
        if (_resultsMode)
        {
            await DropVanishedResultsAsync();
            return;
        }
        _items = items;
        if (selectName != null) keep.Add(Path.Combine(path, selectName));
        if (selectName != null && KnownPaths.IsThisPc(path)) keep.Add(selectName);
        ApplySort(keep, scrollToSelection: selectName != null);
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
        _searchStatus.Text = L.T($"wyniki: {present.Count}");
    }

    void ShowUnreadable()
    {
        bool show = _unreadable > 0 && !_resultsMode && !_errorBox.IsVisible;
        if (show) _unreadableText.Text = UnreadableNames.Text(_unreadable);
        _unreadableText.IsVisible = show;
    }

    static List<FileItem> Enumerate(string path, UnreadableNames unreadable, CancellationToken ct)
    {
        var list = new List<FileItem>();
        // Na Linuksie .NET oznacza pliki od kropki jako Hidden - jedno ustawienie dla obu systemów.
        // IgnoreInaccessible = false: bez rekurencji dotyczy tylko samego folderu, a przy true folder bez
        // uprawnień wyglądał jak pusty (zamiast komunikatu o braku dostępu).
        var opts = new EnumerationOptions { IgnoreInaccessible = false, AttributesToSkip = App.Config?.ShowHidden == true ? 0 : FileAttributes.Hidden | FileAttributes.System };
        foreach (var fsi in new DirectoryInfo(path).EnumerateFileSystemInfos("*", opts))
        {
            ct.ThrowIfCancellationRequested();
            if (unreadable.Check(fsi.Name, fsi.FullName)) continue;
            var item = ToItem(fsi);
            if (item != null) list.Add(item);
        }
        return list;
    }

    /// <summary>Folder na serwerze SFTP. Pliki z kropką na początku są ukryte, jak lokalnie.</summary>
    static async Task<List<FileItem>> EnumerateRemote(string uri, CancellationToken ct)
    {
        var entries = await Remote.ListAsync(uri, ct);
        bool showHidden = App.Config?.ShowHidden == true;
        var list = new List<FileItem>(entries.Count);
        foreach (var e in entries)
        {
            bool hidden = e.Name.StartsWith('.');
            if (hidden && !showHidden) continue;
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

    static List<FileItem> EnumerateDrives() => Mounts.List().Select(m => new FileItem
    {
        Name = m.Name,
        FullPath = m.Root,
        IsDirectory = true,
        IsDrive = true,
        TypeName = m.Type,
        DriveUsage = m.Total > 0 ? 1.0 - (double)m.Free / m.Total : 0,
        DriveSpaceText = L.T($"{Fmt.Size(m.Free)} wolne z {Fmt.Size(m.Total)}"),
    }).Concat(Drives.Unmounted().Select(d => new FileItem
    {
        // Niezamontowana partycja: ścieżka urządzenia, dwuklik montuje (OpenItem).
        Name = BlockDevices.DisplayName(d, Fmt.Size),
        FullPath = d.Path,
        IsDirectory = true,
        IsDrive = true,
        TypeName = d.IsLocked ? L.T("Zaszyfrowany (LUKS)") : L.T($"Niezamontowany ({d.FsType})"),
        DriveSpaceText = Fmt.Size(d.Size),
    })).ToList();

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
        ShowUnreadable(); // znika przy wynikach wyszukiwania, wraca z listą folderu
        string key = State.SortBy;
        bool desc = State.SortDescending;
        var source = _items;
        if (!_resultsMode && _filter.Length > 0)
        {
            var match = SearchMatcher(_filter);
            source = source.Where(i => match(i.Name)).ToList();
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

    /// <summary>Akcja przycisku pod komunikatem (null = bez przycisku).</summary>
    Action? _errorActionHandler;

    void ShowError(string text, string? actionLabel = null, Action? action = null)
    {
        _items = new List<FileItem>();
        _folderItems = _items;
        _shown = _items;
        _shownSet = new HashSet<FileItem>();
        _grid.ItemsSource = null;
        _grid.IsVisible = false;
        _thumbs.ItemsSource = null;
        UpdateViewHosts();
        _error.Text = text;
        _saveHostBar.IsVisible = false;
        _errorActionHandler = action;
        _errorAdmin.Content = actionLabel;
        _errorAdmin.IsVisible = action != null;
        _errorBox.IsVisible = true;
        _unreadable = 0;
        ShowUnreadable();
        InfoChanged?.Invoke(this);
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

    bool NeedsAnalysis => IsShown && !IsThisPc && !IsVirtual && !_thumbMode && _grid.IsVisible && State.GetActiveColumns().Any(FileItem.AnalystKeys.Contains);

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
        App.Ops.Status(State.AnalystView ? L.T("Widok analityka (Ctrl+Shift+A wraca do zwykłego)") : L.T("Zwykły widok"));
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
            // Zaznaczona, ale schowana, bo panel jest za wąski (Data modyfikacji, Typ w zwykłym widoku).
            string Label() => cols.Contains(key) && !col.IsVisible && !_resultsMode ? _headers[col] + " " + L.T("(ukryta - panel za wąski)") : _headers[col];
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
        var data = DragData(paths);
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
    DataTransfer DragData(IReadOnlyList<string> paths)
    {
        var data = new DataTransfer();
        var own = new DataTransferItem();
        own.Set(DragFormat, paths.ToArray());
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

    void Grid_KeyDown(object? sender, KeyEventArgs e)
    {
        bool ctrl = (e.KeyModifiers & KeyModifiers.Control) != 0;
        bool shift = (e.KeyModifiers & KeyModifiers.Shift) != 0;
        bool alt = (e.KeyModifiers & KeyModifiers.Alt) != 0;
        bool files = !IsPlace;

        if (App.Config.TotalCommanderKeys && HandleCommanderKey(e.Key, e.KeyModifiers))
        {
            e.Handled = true;
            return;
        }

        switch (e.Key)
        {
            case Key.Home or Key.End when !ctrl && !alt && sender == _grid:
                MoveToEdge(e.Key, e.KeyModifiers);
                break;
            // Alt+Enter: właściwości (jak w menu kontekstowym i w Windows) - wcześniej otwierał plik jak sam Enter.
            case Key.Enter when alt:
                if (!IsThisPc && TopLevel.GetTopLevel(this) is Window owner && OperatingSystem.IsLinux())
                    PropertiesWindow.ShowFor(owner, SelectedFileItems, State.CurrentPath);
                break;
            case Key.Enter: OpenSelected(); break;
            case Key.Back: GoUp(); break;
            case Key.Left when alt: GoBack(); break;
            case Key.Right when alt: GoForward(); break;
            case Key.Up when alt: GoUp(); break;
            case Key.F5: HardRefresh(); break;
            case Key.F9: AnalyzeSelectedNow(); break;
            case Key.F2 when files: _ = RenameSelected(); break;
            case Key.Delete when files: _ = App.Ops.DeleteAsync(SelectedPaths, permanent: shift); break;
            // Kosz: Delete usuwa na zawsze (z pytaniem), jak w Dolphinie.
            case Key.Delete when IsTrash: _ = DeleteFromTrashAsync(); break;
            case Key.F when ctrl && !shift: ShowSearch(""); break;
            case Key.C when ctrl && shift: CopyPathsAsText(); break;
            case Key.C when ctrl && (files || IsTrash): App.Ops.CopyToClipboard(SelectedPaths, cut: false); break;
            case Key.X when ctrl && files: App.Ops.CopyToClipboard(SelectedPaths, cut: true); break;
            case Key.V when ctrl && files: _ = App.Ops.PasteAsync(State.CurrentPath); break;
            case Key.M when ctrl && files: _ = shift ? App.Ops.PasteShortcutsAsync(State.CurrentPath) : CreateShortcut(); break;
            case Key.N when ctrl && shift && files: _ = NewFolder(); break;
            case Key.D when ctrl && !shift && files && !IsVirtual:
                var favPaths = SelectedFileItems.Where(i => !i.IsDirectory).Select(i => i.FullPath).ToList();
                if (favPaths.Count > 0) App.Ops.AddFavorites(favPaths);
                break;
            case Key.Escape when _filter.Length > 0 || _resultsMode: CloseSearch(reload: true); break;
            case Key.Apps: ShowContextMenu(); break;
            default: return;
        }
        e.Handled = true;
    }

    /// <summary>
    /// Home / End jak w Eksploratorze: na pierwszy albo ostatni wiersz (Shift zaznacza zakres). Siatka sama robi to
    /// tylko z Ctrl (bez niego chodzi po kolumnach), więc dostaje ten klawisz z Ctrl.
    /// </summary>
    void MoveToEdge(Key key, KeyModifiers mods)
    {
        if (_shown.Count == 0) return;
        _grid.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = key, KeyModifiers = mods | KeyModifiers.Control });
        // Ctrl+End przewija też do ostatniej kolumny - nazwa ma zostać na widoku.
        var first = _grid.Columns.Where(c => c.IsVisible).OrderBy(c => c.DisplayIndex).FirstOrDefault();
        _grid.ScrollIntoView(key == Key.End ? _shown[^1] : _shown[0], first);
    }

    /// <summary>
    /// Skróty w stylu Total Commandera (opcja w „Ustawieniach programu”, D9). F5 kopiuje zamiast odświeżać - odświeżanie Ctrl+R.
    /// Kopiowanie i przenoszenie bez pytania, jak przeciąganie: konflikty, postęp i Cofnij jak zwykle.
    /// F4 otwiera plik domyślnym programem (Linux nie ma osobnego czasownika „edytuj”).
    /// </summary>
    bool HandleCommanderKey(Key key, KeyModifiers mods)
    {
        bool none = mods == KeyModifiers.None;
        switch (key)
        {
            case Key.R when mods == KeyModifiers.Control:
                HardRefresh();
                return true;
            case Key.F3 when none:
                (TopLevel.GetTopLevel(this) as MainWindow)?.TogglePreview();
                return true;
            case Key.F4 when none:
                if (SingleSelected is { IsDirectory: false, IsDrive: false } item)
                {
                    if (!IsRemote && !IsArchive && !PathUtil.IsSpecialFile(item.FullPath) && DesktopApps.LooksLikeText(item.FullPath)) _ = Editors.EditAsync(item.FullPath);
                    else OpenItem(item);
                }
                return true;
            case Key.F5 when none:
            case Key.F6 when none:
                if (IsThisPc) return true;
                // Z kosza tylko kopia: przeniesienie zostawiłoby w koszu opis bez pliku (do tego jest „Przywróć”).
                if (IsTrash && key == Key.F6)
                {
                    App.Ops.Status(L.T("Z kosza: kopiowanie (F5) albo „Przywróć” w menu"));
                    return true;
                }
                var paths = SelectedPaths;
                if (paths.Count == 0)
                {
                    App.Ops.Status(L.T("Zaznacz pliki do skopiowania albo przeniesienia"));
                    return true;
                }
                if (MainWindow.OtherPaneFolder(this) is not { } target)
                {
                    App.Ops.Status(L.T("Nie ma drugiego panelu - otwórz układ z co najmniej dwoma panelami"));
                    return true;
                }
                _ = App.Ops.TransferAsync(paths, target, isMove: key == Key.F6);
                return true;
            case Key.F6 when mods == KeyModifiers.Shift:
                if (!IsPlace) _ = RenameSelected();
                return true;
            case Key.F7 when none:
                if (!IsPlace) _ = NewFolder();
                return true;
            case Key.F8 when none || mods == KeyModifiers.Shift:
                if (IsTrash) _ = DeleteFromTrashAsync();
                else if (!IsThisPc) _ = App.Ops.DeleteAsync(SelectedPaths, permanent: mods == KeyModifiers.Shift);
                return true;
        }
        return false;
    }

    void Grid_TextInput(object? sender, TextInputEventArgs e)
    {
        if (IsPlace || string.IsNullOrEmpty(e.Text)) return;
        char c = e.Text[0];
        if (char.IsControl(c) || char.IsWhiteSpace(c)) return;
        ShowSearch(_searchBar.IsVisible ? (_searchBox.Text ?? "") + e.Text : e.Text);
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
            _dragText.Text = L.T("Przenieś do kosza");
            var at = e.GetPosition(_overlay);
            Canvas.SetLeft(_dragLabel, at.X + 16);
            Canvas.SetTop(_dragLabel, at.Y + 22);
            _dragLabel.IsVisible = true;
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
        _dragText.Text = DropText(effect, name);
        var p = e.GetPosition(_overlay);
        Canvas.SetLeft(_dragLabel, p.X + 16);
        Canvas.SetTop(_dragLabel, p.Y + 22);
        _dragLabel.IsVisible = true;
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
        _dragLabel.IsVisible = false;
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
        void Add(string header, Action action, string? gesture = null, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            if (gesture != null)
            {
                try { mi.InputGesture = KeyGesture.Parse(gesture); } catch { }
            }
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }
        bool any = selected.Count > 0;
        if (any)
        {
            Add(L.T("Otwórz"), OpenSelected, "Enter");
            cm.Items.Add(new Separator());
            Add(L.T("Wytnij"), () => App.Ops.CopyToClipboard(SelectedPaths, cut: true), "Ctrl+X");
            Add(L.T("Kopiuj"), () => App.Ops.CopyToClipboard(SelectedPaths, cut: false), "Ctrl+C");
        }
        Add(L.T("Wklej"), () => _ = App.Ops.PasteAsync(State.CurrentPath), "Ctrl+V", App.Ops.CanPaste);
        var conn = Remote.ConnectionFor(State.CurrentPath);
        bool sftp = conn is { Protocol: RemoteProtocol.Sftp };
        if (sftp) Add(L.T("Wklej skrót"), () => _ = App.Ops.PasteShortcutsAsync(State.CurrentPath), "Ctrl+Shift+M", Ops.CanPasteShortcut);
        cm.Items.Add(new Separator());
        if (any)
        {
            Add(L.T("Zmień nazwę"), () => _ = RenameSelected(), "F2", selected.Count == 1);
            if (sftp) Add(L.T("Utwórz skrót"), () => _ = CreateShortcut(), "Ctrl+M");
            Add(L.T("Usuń z serwera…"), () => _ = App.Ops.DeleteAsync(SelectedPaths, permanent: true), "Delete");
            cm.Items.Add(new Separator());
        }
        Add(L.T("Nowy folder"), () => _ = NewFolder(), "Ctrl+Shift+N");
        Add(selected.Count > 1 ? L.T("Kopiuj ścieżki") : L.T("Kopiuj ścieżkę"), CopyPathsAsText, "Ctrl+Shift+C");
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
        Add(L.T("Odśwież"), HardRefresh, "F5");
        cm.Open(_grid);
    }

    /// <summary>Menu wewnątrz archiwum (tylko odczyt): otwieranie, kopiowanie (= wypakowanie), wypakowanie do drugiego panelu.</summary>
    void ShowArchiveContextMenu()
    {
        var selected = SelectedFileItems;
        var cm = new ContextMenu();
        void Add(string header, Action action, string? gesture = null)
        {
            var mi = new MenuItem { Header = header };
            if (gesture != null)
            {
                try { mi.InputGesture = KeyGesture.Parse(gesture); } catch { }
            }
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }
        if (selected.Count > 0)
        {
            Add(L.T("Otwórz"), OpenSelected, "Enter");
            Add(L.T("Kopiuj"), () => App.Ops.CopyToClipboard(SelectedPaths, cut: false), "Ctrl+C");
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
        Add(L.T("Kopiuj ścieżkę"), CopyPathsAsText, "Ctrl+Shift+C");
        Add(L.T("Odśwież"), HardRefresh, "F5");
        cm.Open(_grid);
    }

    /// <summary>Menu w koszu: przywracanie, usuwanie na zawsze, kopiowanie, opróżnianie.</summary>
    void ShowTrashContextMenu()
    {
        var selected = SelectedFileItems;
        var cm = new ContextMenu();
        void Add(string header, Action action, string? gesture = null, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            if (gesture != null)
            {
                try { mi.InputGesture = KeyGesture.Parse(gesture); } catch { }
            }
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }
        if (selected.Count > 0)
        {
            Add(L.T("Przywróć"), () => _ = RestoreFromTrashAsync());
            Add(L.T("Otwórz"), OpenSelected, "Enter");
            Add(L.T("Kopiuj"), () => App.Ops.CopyToClipboard(SelectedPaths, cut: false), "Ctrl+C");
            if (MainWindow.OtherPaneFolder(this) is { } other && !Archives.IsInside(other) && !KnownPaths.IsVirtualPlace(other))
                Add(L.T($"Kopiuj do „{PathUtil.DisplayName(other)}” (drugi panel)"), () => _ = App.Ops.TransferAsync(SelectedPaths, other, isMove: false));
            cm.Items.Add(new Separator());
            Add(L.T("Usuń trwale"), () => _ = DeleteFromTrashAsync(), "Delete");
            cm.Items.Add(new Separator());
        }
        Add(L.T("Opróżnij kosz"), () => _ = App.Ops.EmptyTrashAsync(), enabled: _folderItems.Count > 0);
        Add(L.T("Pokaż w systemowym menedżerze plików"), () =>
        {
            // KDE (kioclient) i GNOME (gio) otwierają trash:/// w swoim menedżerze.
            if (!Desktop.Open("trash:///")) App.Ops.Warn(L.T("Nie udało się otworzyć kosza w systemowym menedżerze plików."));
        });
        Add(L.T("Odśwież"), HardRefresh, "F5");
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

        MenuItem Add(ItemsControl parent, string header, Action action, string? gesture = null, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            if (gesture != null)
            {
                try { mi.InputGesture = KeyGesture.Parse(gesture); } catch { }
            }
            mi.Click += (_, _) => action();
            parent.Items.Add(mi);
            return mi;
        }
        void Sep() => cm.Items.Add(new Separator());

        if (!background)
        {
            Add(cm, L.T("Otwórz"), OpenSelected, "Enter");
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
                Add(cm, L.T("Wytnij"), () => App.Ops.CopyToClipboard(SelectedPaths, cut: true), "Ctrl+X");
                Add(cm, L.T("Kopiuj"), () => App.Ops.CopyToClipboard(SelectedPaths, cut: false), "Ctrl+C");
            }
            Add(cm, L.T("Wklej"), () => _ = App.Ops.PasteAsync(folderTarget ?? State.CurrentPath), "Ctrl+V", Ops.ClipboardHasFiles);
            Add(cm, L.T("Wklej skrót"), () => _ = App.Ops.PasteShortcutsAsync(folderTarget ?? State.CurrentPath), "Ctrl+Shift+M", Ops.CanPasteShortcut);
            if (single != null) Add(cm, L.T("Zmień nazwę"), () => _ = RenameSelected(), "F2");
            else if (!background && selected.Count > 1) Add(cm, L.T($"Zmień nazwy ({selected.Count})…"), () => _ = RenameSelected(), "F2");
            if (!background)
            {
                Add(cm, L.T("Utwórz skrót"), () => _ = CreateShortcut(), "Ctrl+M");
                Add(cm, L.T("Przenieś do kosza"), () => _ = App.Ops.DeleteAsync(SelectedPaths, permanent: false), "Delete");
                Add(cm, L.T("Usuń trwale"), () => _ = App.Ops.DeleteAsync(SelectedPaths, permanent: true), "Shift+Delete");
            }
        }
        Add(cm, selected.Count > 1 ? L.T("Kopiuj ścieżki") : L.T("Kopiuj ścieżkę"), CopyPathsAsText, "Ctrl+Shift+C");

        // Ulubione: tylko pliki (foldery przypina się na pasku bocznym).
        var favFiles = background ? new List<string>() : selected.Where(i => !i.IsDirectory).Select(i => i.FullPath).ToList();
        if (favFiles.Count > 0)
        {
            Sep();
            if (favFiles.Count == 1 && App.Ops.IsFavorite(favFiles[0])) Add(cm, L.T("Usuń z ulubionych"), () => App.Ops.RemoveFavorite(favFiles[0]));
            else Add(cm, L.T("Dodaj do ulubionych"), () => App.Ops.AddFavorites(favFiles), "Ctrl+D", favFiles.Any(f => !App.Ops.IsFavorite(f)));
        }

        if (folderTarget != null)
        {
            Sep();
            var target = folderTarget;
            if (App.Ops.IsPinned(target)) Add(cm, L.T("Odepnij z paska"), () => App.Ops.Unpin(target));
            else Add(cm, background ? L.T("Przypnij ten folder do paska") : L.T("Przypnij do paska"), () => App.Ops.Pin(target));
            Add(cm, L.T("Otwórz terminal tutaj"), () => Dialogs.OpenTerminal(this, target));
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
            Add(analyst, L.T("Oblicz hash"), () => App.Ops.ShowHashes(path));
            Add(analyst, L.T("Sprawdź w VirusTotal"), () => _ = App.Ops.OpenVirusTotalAsync(single));
            Add(analyst, L.T("Pochodzenie pliku"), () => App.Ops.ShowOrigin(path));
            Add(analyst, L.T("Rozszerzone atrybuty (xattr)"), () => App.Ops.ShowXattrs(path));
            cm.Items.Add(analyst);
        }

        if (files)
        {
            Sep();
            if (!background) Add(cm, L.T("Spakuj…"), () => _ = App.Ops.ZipAsync(SelectedPaths, State.CurrentPath));
            if (!background && selected.All(i => !i.IsDirectory && Archives.CanBrowse(i.Name)))
                Add(cm, L.T("Wypakuj do folderu"), () => _ = App.Ops.UnzipAsync(SelectedPaths, State.CurrentPath));
            if (singleFile && Checksums.IsList(single!.Name)) Add(cm, L.T("Sprawdź sumy…"), () => _ = OpenChecksumsAsync(single.FullPath));
            else if (!background && TopLevel.GetTopLevel(this) is MainWindow window) Add(cm, L.T("Utwórz listę sum"), () => _ = ChecksumUi.CreateAsync(window, SelectedPaths));
            // Porównaj: dwa zaznaczone foldery / pliki albo element zaznaczony tu z elementem zaznaczonym w drugim panelu.
            if (selected.Count == 2 && selected[0].IsDirectory == selected[1].IsDirectory)
                Add(cm, L.T("Porównaj…"), () => FolderCompareWindow.Open(selected[0].FullPath, selected[1].FullPath));
            else if (single != null && MainWindow.OtherPaneSelection(this, single.IsDirectory) is { } other && !PathUtil.SamePath(other, single.FullPath))
                Add(cm, L.T($"Porównaj z „{PathUtil.DisplayName(other)}” (zaznaczony w drugim panelu)…"), () => FolderCompareWindow.Open(single.FullPath, other));
            if (background)
            {
                Add(cm, L.T("Nowy folder"), () => _ = NewFolder(), "Ctrl+Shift+N");
                Add(cm, L.T("Nowy dokument tekstowy"), () => _ = NewTextFile());
                Add(cm, L.T("Ustaw ten folder jako domowy panelu"), SetCurrentAsHome);
            }
        }

        Sep();
        // Foldery i pliki z prawem wykonywania, np. skopiowane dawniej z dysku Windows. Nie w oknie administratora: system.
        if (files && !AdminMode.Active && (background || selected.Any(i => i.IsDirectory || Executables.IsExecutable(i.FullPath))))
            Add(cm, L.T("Napraw uprawnienia…"), () => _ = App.Ops.RepairPermissionsAsync(background ? [State.CurrentPath] : SelectedPaths, opened: background));
        if (!IsThisPc && TopLevel.GetTopLevel(this) is Window owner && OperatingSystem.IsLinux())
            Add(cm, L.T("Właściwości"), () => PropertiesWindow.ShowFor(owner, background ? Array.Empty<FileItem>() : selected, State.CurrentPath), "Alt+Enter");
        Add(cm, L.T("Pokaż w systemowym menedżerze plików"), ShowInSystemFileManager);
        Add(cm, L.T("Odśwież"), HardRefresh, "F5");
        Add(cm, L.T("Własne akcje…"), () => App.Ops.EditCustomActions());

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

    /// <summary>Lista sum sprawdza swój folder; zwykły plik o takiej nazwie otwiera się jak każdy inny.</summary>
    static async Task OpenChecksumsAsync(string path)
    {
        if (!await ChecksumWindow.TryOpenAsync(path)) await OpenWith.OpenAsync(path);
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
        if (App.Config.TotalCommanderKeys) try { edit.InputGesture = KeyGesture.Parse("F4"); } catch { }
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
    readonly TextBox _renameBox = new() { IsVisible = false, Padding = new Thickness(3, 0), MinHeight = 0, VerticalContentAlignment = VerticalAlignment.Center, BorderBrush = Look.Accent, BorderThickness = new Thickness(1) };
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
        _renameBox.FontSize = _grid.FontSize;
        _renameBox.Height = row.Bounds.Height;
        _renameBox.Width = Math.Max(120, _grid.Columns[0].ActualWidth - textLeft);
        Canvas.SetLeft(_renameBox, origin.X + textLeft - 4);
        Canvas.SetTop(_renameBox, origin.Y);
        _renameBox.Text = item.Name;
        _inlineItem = item;
        item.IsRenaming = true;
        _renameBox.IsVisible = true;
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
        _renameBox.IsVisible = false;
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
        App.Ops.Status(L.T($"Folder domowy panelu: {State.CurrentPath}"));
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
        if (_searchBar.IsVisible) CloseSearch(reload: true);
        else ShowSearch("");
    }

    void ShowSearch(string initial)
    {
        if (IsPlace) return;
        _searchBar.IsVisible = true;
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
        _searchStatus.Text = "";
        _searchBar.IsVisible = false;
        if (!reload) return;
        if (active)
        {
            _items = _folderItems;
            ApplySort();
        }
        _grid.Focus();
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
            _grid.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Down)
        {
            _grid.Focus();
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
        ToolTip.SetTip(_searchStatus, null);

        if (text.Length == 0)
        {
            if (_resultsMode || _filter.Length > 0)
            {
                _filter = "";
                _resultsMode = false;
                _items = _folderItems;
                ApplySort();
            }
            _searchStatus.Text = "";
            return;
        }

        if (scope == 0)
        {
            _resultsMode = false;
            _filter = text;
            _items = _folderItems;
            ApplySort();
            _searchStatus.Text = L.T($"pasuje: {_shown.Count}");
            return;
        }

        if (IsArchive)
        {
            _searchStatus.Text = L.T("w archiwum: tylko filtr bieżącego folderu (zasięg „Ten folder”)");
            return;
        }

        if (scope == ContentScope)
        {
            if (!immediate && text.Length < ContentSearchMinChars)
            {
                // D19: na żywo dopiero od 3 znaków; wcześniejsze wyniki nie pasują już do tekstu.
                _filter = "";
                _resultsMode = true;
                _items = new List<FileItem>();
                ApplySort();
                _searchStatus.Text = L.T("Wpisz co najmniej 3 znaki albo naciśnij Enter");
                return;
            }
            await RunContentSearch(text, cts);
            return;
        }

        if (scope == 2 && Locate.Tool == null)
        {
            _searchStatus.Text = L.T($"brak plocate ({SystemPackages.Hint(SystemPackages.Plocate)})");
            return;
        }

        _filter = "";
        _resultsMode = true;
        _items = new List<FileItem>();
        ApplySort();

        try
        {
            List<FileItem> results;
            if (scope == 2)
            {
                _searchStatus.Text = L.T("szukam (plocate)…");
                var raw = await Locate.SearchAsync(text, MaxResults, cts.Token);
                if (cts.IsCancellationRequested) return;
                results = await Task.Run(() => raw.Select(MakeItem).OfType<FileItem>().ToList(), cts.Token);
            }
            else
            {
                _searchStatus.Text = L.T("szukam…");
                var bag = new List<FileItem>();
                var root = State.CurrentPath;
                var task = Task.Run(() => SearchRecursive(root, text, bag, cts.Token), cts.Token);
                while (!task.IsCompleted)
                {
                    await Task.WhenAny(task, Task.Delay(500));
                    if (cts.IsCancellationRequested) return;
                    List<FileItem> snapshot;
                    lock (bag) snapshot = bag.ToList();
                    if (snapshot.Count != _items.Count)
                    {
                        SetResults(snapshot);
                        _searchStatus.Text = L.T($"szukam… {snapshot.Count}");
                    }
                }
                await task;
                lock (bag) results = bag.ToList();
            }
            if (cts.IsCancellationRequested) return;
            SetResults(results);
            _searchStatus.Text = (results.Count >= MaxResults ? L.T($"wyniki: {results.Count} (pierwsze {MaxResults})") : L.T($"wyniki: {results.Count}")) + (scope == 2 ? " · plocate" : "");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested) _searchStatus.Text = L.T($"błąd: {ex.Message}");
        }
    }

    /// <summary>Pozycja „W treści plików” na liście zasięgu szukania.</summary>
    const int ContentScope = 3;
    /// <summary>D19: „W treści plików” na żywo od tylu znaków, po dłuższej pauzie; Enter startuje od razu.</summary>
    const int ContentSearchMinChars = 3;
    const int ContentSearchDelayMs = 800, NameSearchDelayMs = 220;

    /// <summary>Szukanie tekstu w zawartości plików folderu i podfolderów (Core ContentSearch); wyniki dochodzą w trakcie.</summary>
    async Task RunContentSearch(string text, CancellationTokenSource cts)
    {
        var root = State.CurrentPath;
        ToolTip.SetTip(_searchStatus, null);
        if (!ContentSearch.Supported(root) || IsRemote)
        {
            _searchStatus.Text = ContentSearch.UnsupportedReason;
            return;
        }
        _filter = "";
        _resultsMode = true;
        _items = new List<FileItem>();
        ApplySort();

        var bag = new List<FileItem>();
        var search = new ContentSearch(root, text, new ContentSearchOptions { SkipHidden = !App.Config.ShowHidden, MaxHits = MaxResults });
        try
        {
            _searchStatus.Text = L.T("szukam w treści…");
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
                _searchStatus.Text = L.T($"szukam w treści… {snapshot.Count} · przejrzano {search.Progress.Searched:N0}");
            }
            await task;
            if (cts.IsCancellationRequested) return;
            List<FileItem> results;
            lock (bag) results = bag.ToList();
            SetResults(results);
            var p = search.Progress;
            _searchStatus.Text = (results.Count >= MaxResults ? L.T($"wyniki: {results.Count} (pierwsze {MaxResults})") : L.T($"wyniki: {results.Count}"))
                                 + L.T($" · przejrzano {p.Searched:N0}") + (p.Binary + p.TooLarge > 0 ? L.T($" · pominięte binarne i duże: {p.Binary + p.TooLarge:N0}") : "");
            ToolTip.SetTip(_searchStatus, L.T($"Przejrzane pliki tekstowe: {p.Searched:N0}\nPominięte binarne: {p.Binary:N0}\nPominięte większe niż 20 MB: {p.TooLarge:N0}\nBłędy odczytu: {p.Errors:N0}"));
        }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested) _searchStatus.Text = L.T($"błąd: {ex.Message}");
        }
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
    }

    static void SearchRecursive(string root, string text, List<FileItem> bag, CancellationToken ct)
    {
        var skip = App.Config?.ShowHidden == true ? 0 : FileAttributes.Hidden | FileAttributes.System;
        foreach (var fsi in NameSearch.Find(root, text, skip, ct))
        {
            var item = ToItem(fsi);
            if (item == null) continue;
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
