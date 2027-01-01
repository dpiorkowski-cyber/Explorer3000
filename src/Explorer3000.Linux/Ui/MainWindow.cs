using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Explorer3000.Linux.Services;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

public sealed partial class MainWindow : Window
{
    sealed class WorkspaceView
    {
        public required Grid Root { get; init; }
        public required List<FilePane> Panes { get; init; }
        public FilePane? Active { get; set; }
        /// <summary>Panel aktywny przed obecnym (przycisk ⇄ porównuje te dwa).</summary>
        public FilePane? Previous { get; set; }
        public Dictionary<PaneState, FilePane> AllPanes { get; } = new();
    }

    static AppConfig Cfg => App.Config;

    readonly Dictionary<Workspace, WorkspaceView> _views = new();
    readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal, Spacing = 4 };
    readonly Button _layoutButton = new() { Padding = new Thickness(9, 7), Margin = new Thickness(0, 0, 6, 0) };
    readonly Button _sortButton = new() { Padding = new Thickness(10, 3), Margin = new Thickness(0, 0, 6, 0) };
    readonly TextBlock _sortButtonText = Steady.Room(new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center }, SortPrefs.Presets.Select(p => p.Short).ToArray());
    readonly Button _topmostButton = new() { Padding = new Thickness(8, 3), Margin = new Thickness(0, 0, 6, 0) };
    readonly Control _pinIcon = Look.Symbol(Look.Sym.Pin), _unpinIcon = Look.Symbol(Look.Sym.PinOff);
    readonly Variants _topmostIcon;
    readonly Button _viewButton = new() { Padding = new Thickness(8, 3), Margin = new Thickness(0, 0, 6, 0) };
    readonly Button _compareButton = new() { Padding = new Thickness(8, 3) };
    readonly Button _diskUsageButton = new() { Padding = new Thickness(8, 3), Margin = new Thickness(0, 0, 6, 0) };
    readonly Button _compareMenuButton = new() { Padding = new Thickness(3, 3), Margin = new Thickness(1, 0, 6, 0) };
    readonly BackgroundLayer _background = new();
    readonly Button _settingsButton = new() { Content = "⚙", FontSize = 16, Padding = new Thickness(10, 3) };
    readonly Grid _workspaceHost = new();
    readonly Sidebar _sidebar;
    readonly DispatcherTimer _remoteTimer = new() { Interval = RemoteAutoRefresh.Interval };
    IDisposable? _syncHistoryWatch;

    /// <summary>Odświeża w tle panele z folderem serwera (tylko połączone - bez pytania o hasło).</summary>
    void RefreshRemotePanes()
    {
        foreach (var v in _views.Values)
            foreach (var p in v.Panes)
                p.RefreshIfRemote();
    }
    readonly ColumnDefinition _sidebarColumn;
    readonly ColumnDefinition _splitterColumn;
    readonly GridSplitter _splitter;
    readonly FavoritesPanel _favorites;
    readonly ColumnDefinition _favoritesColumn;
    readonly ColumnDefinition _previewColumn, _previewSplitterColumn;
    readonly GridSplitter _previewSplitter;
    readonly ContentControl _previewHost = new();
    PreviewPanel? _preview;
    readonly ColumnDefinition _favoritesSplitterColumn;
    readonly EdgeSplitter _favoritesSplitter;
    readonly Button _favoritesButton = new() { Content = "★", FontSize = 15, Padding = new Thickness(10, 3), Margin = new Thickness(6, 0, 0, 0) };
    readonly TextBlock _status = Steady.Line(Look.Text(L.T("Gotowe"), 12, muted: true));
    readonly TextBlock _info = Steady.Line(Look.Text("", 12, muted: true));
    readonly Notice _toastText = new() { BorderThickness = default };
    readonly Notice _problemText = new(3) { BorderThickness = default };
    readonly StackPanel _problemButtons = new() { Orientation = Orientation.Horizontal, Spacing = 8, Height = 34, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(10, 4, 10, 10) };
    readonly Slot _toast, _problem;
    readonly Panel _promptHost = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 8, 0, 0) };

    readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(8) };
    readonly DispatcherTimer _mountTimer = new() { Interval = TimeSpan.FromSeconds(3) };

    public MainWindow()
    {
        Title = "Explorer3000";
        Width = Cfg.WindowWidth;
        Height = Cfg.WindowHeight;
        MinWidth = 700;
        MinHeight = 450;
        Icon = App.AppIcon;
        if (Cfg.WindowLeft is double l && Cfg.WindowTop is double t)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = new PixelPoint((int)l, (int)t);
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        if (Cfg.WindowMaximized) WindowState = WindowState.Maximized;

        App.Ops = new Ops(this);

        // ---------------- pasek obszarów
        // Górny pasek jak w Windows: przyciski 40×36 z ikonami Fluent.
        foreach (var b in new[] { _settingsButton, _favoritesButton, _layoutButton, _topmostButton, _compareButton, _diskUsageButton })
        {
            b.MinWidth = 40;
            b.Height = 36;
            b.Padding = new Thickness(10, 0);
            b.HorizontalContentAlignment = HorizontalAlignment.Center;
            b.VerticalContentAlignment = VerticalAlignment.Center;
        }
        foreach (var b in new[] { _sortButton, _viewButton, _compareMenuButton })
        {
            b.Height = 36;
            b.VerticalContentAlignment = VerticalAlignment.Center;
        }
        _settingsButton.Content = Look.Symbol(Look.Sym.Settings);
        _favoritesButton.Content = Look.Symbol(Look.Sym.Star);
        var sidebarToggle = new Button
        {
            Content = Look.Symbol(Look.Sym.Navigation),
            MinWidth = 40,
            Height = 36,
            Padding = new Thickness(10, 0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0),
        };
        Keys.SetTip(sidebarToggle, L.T("Pokaż / ukryj pasek boczny"), Cmd.Sidebar);
        sidebarToggle.Click += (_, _) => ToggleSidebar();
        ToolTip.SetTip(_settingsButton, L.T("Ustawienia"));
        _settingsButton.Click += (_, _) => ShowSettings();
        Keys.SetTip(_favoritesButton, L.T("Pokaż / ukryj ulubione i synchronizację"), Cmd.Favorites);
        _favoritesButton.Click += (_, _) => ToggleFavorites();
        _sortButton.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children =
            {
                Look.Symbol(Look.Sym.Sort),
                _sortButtonText,
                Look.Symbol(Look.Sym.ChevronDown, 10),
            },
        };
        _sortButton.Click += (_, _) => ShowSortMenu();
        FilePane.SortPrefsChanged += OnSortPrefsChanged;
        UpdateSortButton();
        var flyout = new Flyout { Placement = PlacementMode.Bottom };
        flyout.Opening += (_, _) => flyout.Content = BuildLayoutPicker(flyout);
        FocusWhenOpened(flyout);
        _layoutButton.Flyout = flyout;

        var add = new Button
        {
            Content = Look.Symbol(Look.Sym.Add),
            MinWidth = 40,
            Height = 36,
            Padding = new Thickness(10, 0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 14, 0),
        };
        ToolTip.SetTip(add, L.T("Nowy obszar roboczy"));
        add.Click += async (_, _) => await AddWorkspace();
        // Zakładki obszarów: bez paska przewijania (nachodził na zakładki); gdy się nie mieszczą, strzałki po bokach i kółko
        // myszy, „+” zawsze widoczny. Blok wyrównany do lewej: przy kilku obszarach „+” zaraz za zakładkami.
        _tabsScroll = new ScrollViewer
        {
            Content = _tabs,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        _tabsLeft = TabArrow(Look.Sym.ChevronLeft, L.T("Przewiń obszary w lewo"), -1, new Thickness(0, 0, 2, 0));
        _tabsRight = TabArrow(Look.Sym.ChevronRight, L.T("Przewiń obszary w prawo"), 1, new Thickness(2, 0, 8, 0));
        DockPanel.SetDock(_tabsLeft, Dock.Left);
        DockPanel.SetDock(add, Dock.Right);
        DockPanel.SetDock(_tabsRight, Dock.Right);
        _tabsScroll.ScrollChanged += (_, _) => UpdateTabArrows();
        _tabsScroll.SizeChanged += (_, _) => ShowActiveTab();
        _tabsScroll.AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            if (_tabsScroll.Extent.Width <= _tabsScroll.Viewport.Width) return;
            ScrollTabsBy(-(e.Delta.Y + e.Delta.X) * 60);
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        var tabsRow = new DockPanel { HorizontalAlignment = HorizontalAlignment.Left };
        tabsRow.Children.Add(_tabsLeft);
        tabsRow.Children.Add(add);
        tabsRow.Children.Add(_tabsRight);
        tabsRow.Children.Add(_tabsScroll);
        _tabsPlace = new Panel { Children = { tabsRow } };
        _tabsPlace.SizeChanged += (_, _) => FitTabs();

        var topBar = new DockPanel { Margin = new Thickness(8, 8, 8, 6) };
        DockPanel.SetDock(sidebarToggle, Dock.Left);
        DockPanel.SetDock(_settingsButton, Dock.Right);
        DockPanel.SetDock(_layoutButton, Dock.Right);
        DockPanel.SetDock(_favoritesButton, Dock.Right);
        DockPanel.SetDock(_sortButton, Dock.Right);
        DockPanel.SetDock(_topmostButton, Dock.Right);
        DockPanel.SetDock(_viewButton, Dock.Right);
        _viewButton.Content = Look.SymbolWithText(Look.Sym.Eye, null, chevron: true);
        ToolTip.SetTip(_viewButton, L.T("Widok: pliki ukryte, rozszerzenia, okienko podglądu"));
        _viewButton.Click += (_, _) => ShowViewMenu();
        DockPanel.SetDock(_compareButton, Dock.Right);
        DockPanel.SetDock(_compareMenuButton, Dock.Right);
        _compareButton.Content = Look.Symbol(Look.Sym.Swap);
        ToolTip.SetTip(_compareButton, L.T("Porównaj foldery dwóch ostatnio używanych paneli"));
        _compareButton.Click += (_, _) => CompareOpenPanes();
        _compareMenuButton.Content = Look.Symbol(Look.Sym.ChevronDown, 10);
        ToolTip.SetTip(_compareMenuButton, L.T("Wybierz dwa panele do porównania"));
        _compareMenuButton.Click += (_, _) => { if (CurrentView is { } v) ShowComparePicker(v, null); };
        DockPanel.SetDock(_diskUsageButton, Dock.Right);
        _diskUsageButton.Content = Look.Symbol(Look.Sym.DataPie);
        ToolTip.SetTip(_diskUsageButton, L.T("Analizuj zajętość: aktywny panel, dysk albo wybrana ścieżka"));
        _diskUsageButton.Click += (_, _) => ShowDiskUsagePicker();
        UpdateViewButton();
        _topmostButton.Content = _topmostIcon = new Variants(_pinIcon, _unpinIcon);
        _topmostButton.Click += (_, _) => ToggleTopmost();
        ApplyTopmost();
        // Nazwa programu wyśrodkowana względem okna, jak tytuł w wersji Windows (systemowego paska tytułu na Linuksie
        // nie zmieniamy - rysuje go menedżer okien). Osobna warstwa nad paskiem, bez łapania kliknięć; chowa się,
        // gdy weszłaby na zakładki obszarów albo ikony.
        var title = new TextBlock
        {
            Text = "Explorer3000", FontWeight = FontWeight.Bold, FontSize = 14, Foreground = Look.AccentText,
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
            IsHitTestVisible = false, Margin = new Thickness(0, 8, 0, 6),
        };
        // Od prawej: ★ (ulubione i synchronizacja), układ paneli, ⚙, sortowanie, zawsze na wierzchu.
        topBar.Children.Add(sidebarToggle);
        topBar.Children.Add(_favoritesButton);
        topBar.Children.Add(_layoutButton);
        topBar.Children.Add(_settingsButton);
        topBar.Children.Add(_sortButton);
        topBar.Children.Add(_topmostButton);
        topBar.Children.Add(_viewButton);
        topBar.Children.Add(_compareMenuButton);
        topBar.Children.Add(_compareButton);
        topBar.Children.Add(_diskUsageButton);
        topBar.Children.Add(_tabsPlace);
        var topArea = new Grid();
        topArea.Children.Add(topBar);
        topArea.Children.Add(title);
        // układ: zależy tylko od szerokości okna. W wąskim zakładki obszarów potrzebują tego miejsca bardziej niż napis.
        topArea.SizeChanged += (_, _) => _sortButtonText.IsVisible = topArea.Bounds.Width >= 900;
        topArea.LayoutUpdated += (_, _) =>
        {
            // Wolne miejsce: od prawego brzegu zakładek do najbardziej lewej ikony po prawej.
            double width = topArea.Bounds.Width;
            if (width <= 0 || title.Bounds.Width <= 0) return;
            double left = tabsRow.TranslatePoint(new Point(tabsRow.Bounds.Width, 0), topArea)?.X ?? 0;
            double right = _diskUsageButton.TranslatePoint(new Point(0, 0), topArea)?.X ?? width;
            double half = title.Bounds.Width / 2 + 12;
            bool fits = width / 2 - half >= left && width / 2 + half <= right;
            if (title.Opacity != (fits ? 1 : 0)) title.Opacity = fits ? 1 : 0;
        };

        // ---------------- pasek stanu
        // Stałe części: długi komunikat nie zjada liczby plików, a liczba nie przesuwa się przy zaznaczaniu.
        var statusBar = new Grid { ColumnDefinitions = new ColumnDefinitions("3*,2*"), ColumnSpacing = 16, Margin = new Thickness(12, 3, 12, 7) };
        _info.TextAlignment = TextAlignment.Right;
        Grid.SetColumn(_info, 1);
        statusBar.Children.Add(_status);
        statusBar.Children.Add(_info);

        // ---------------- środek: pasek boczny | panele
        _sidebar = new Sidebar(Cfg);
        _sidebar.NavigateRequested += NavigateActivePane;
        FilePane.MountSmb = _sidebar.MountTypedAsync;
        _sidebar.OpenInNewWorkspaceRequested += OpenInNewWorkspace;
        _sidebar.ConfigChanged += ScheduleSave;
        _sidebar.SavedSearchRequested += RunSavedSearch;
        _sidebar.MountsChanged += () =>
        {
            foreach (var v in _views.Values)
                foreach (var p in v.Panes)
                    p.RefreshIfThisPc();
        };

        _sidebarColumn = new ColumnDefinition(new GridLength(Cfg.SidebarWidth)) { MaxWidth = 600 };
        _splitterColumn = new ColumnDefinition(new GridLength(6));
        var center = new Grid { Margin = new Thickness(5, 0, 5, 0) };
        center.ColumnDefinitions.Add(_sidebarColumn);
        center.ColumnDefinitions.Add(_splitterColumn);
        center.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));

        // Okienko podglądu (menu Widok, Alt+P) między panelami a ulubionymi.
        _previewSplitterColumn = new ColumnDefinition(new GridLength(0));
        _previewColumn = new ColumnDefinition(new GridLength(0)) { MaxWidth = 900 };
        center.ColumnDefinitions.Add(_previewSplitterColumn);
        center.ColumnDefinitions.Add(_previewColumn);
        _previewSplitter = new GridSplitter { ResizeDirection = GridResizeDirection.Columns, Background = Brushes.Transparent, IsVisible = false };
        _previewSplitter.DragCompleted += (_, _) =>
        {
            Cfg.PreviewWidth = Math.Clamp(_previewColumn.ActualWidth, 200, 900);
            ScheduleSave();
        };
        Grid.SetColumn(_previewSplitter, 3);
        Grid.SetColumn(_previewHost, 4);
        _previewHost.IsVisible = false;

        // Panel ulubionych po prawej (zwijany).
        _favorites = new FavoritesPanel(Cfg);
        _favorites.ConfigChanged += ScheduleSave;
        _favorites.ShowInFolderRequested += ShowFileInActivePane;
        _favoritesSplitterColumn = new ColumnDefinition(new GridLength(6));
        _favoritesColumn = new ColumnDefinition(new GridLength(Cfg.FavoritesWidth)) { MaxWidth = 600 };
        center.ColumnDefinitions.Add(_favoritesSplitterColumn);
        center.ColumnDefinitions.Add(_favoritesColumn);
        _favoritesSplitter = new EdgeSplitter { Target = _favoritesColumn };
        _favoritesSplitter.DragCompleted += () =>
        {
            Cfg.FavoritesWidth = Math.Clamp(_favoritesColumn.ActualWidth, 150, 600);
            ScheduleSave();
        };
        Grid.SetColumn(_favoritesSplitter, 5);
        Grid.SetColumn(_favorites, 6);
        _splitter = new GridSplitter { ResizeDirection = GridResizeDirection.Columns, Background = Brushes.Transparent };
        _splitter.DragCompleted += (_, _) =>
        {
            Cfg.SidebarWidth = Math.Clamp(_sidebarColumn.ActualWidth, AppConfig.MinSidebarWidth, 600);
            ScheduleSave();
        };
        Grid.SetColumn(_splitter, 1);
        Grid.SetColumn(_workspaceHost, 2);
        center.Children.Add(_sidebar);
        center.Children.Add(_splitter);
        center.Children.Add(_workspaceHost);
        center.Children.Add(_previewSplitter);
        center.Children.Add(_previewHost);
        center.Children.Add(_favoritesSplitter);
        center.Children.Add(_favorites);

        // Powiadomienie i błąd u dołu okna: zawsze tej samej wielkości, dłuższy tekst przewija się w środku.
        Slot AtBottom(Control content, IBrush frame, VerticalAlignment closeAt)
        {
            var close = new Button { Content = Look.Symbol(Look.Sym.Dismiss, 12), Padding = new Thickness(8, 6), Background = Brushes.Transparent, VerticalAlignment = closeAt, Margin = new Thickness(4, 6, 6, 6) };
            ToolTip.SetTip(close, L.T("Zamknij powiadomienie"));
            Avalonia.Automation.AutomationProperties.SetName(close, L.T("Zamknij powiadomienie"));
            close.Click += (_, _) => HideToast();
            DockPanel.SetDock(close, Dock.Right);
            var bar = new Border
            {
                Width = OverlayWidth,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                BorderBrush = frame,
                Child = new DockPanel { Children = { close, content } },
            };
            bar.Bind(Border.BackgroundProperty, this.GetResourceObservable("SystemControlBackgroundAltHighBrush"));
            var place = new Slot(bar) { Margin = new Thickness(0, 0, 0, 18) };
            Grid.SetColumnSpan(place, 7);
            return place;
        }
        _toast = AtBottom(_toastText, Look.AccentText, VerticalAlignment.Center);
        // Błąd ma przyciski pod tekstem: obok niego zostawało miejsca na trzy słowa w linii.
        _problem = AtBottom(new StackPanel { Children = { _problemText, _problemButtons } }, Look.Error, VerticalAlignment.Top);

        // Karty postępu długich operacji z serwerem (z przyciskiem „Przerwij”), prawy dolny róg.
        Grid.SetColumnSpan(_progressHost, 7);
        center.Children.Add(_progressHost);
        center.Children.Add(_toast);
        center.Children.Add(_problem);
        center.SizeChanged += (_, _) =>
        {
            // układ: zależy tylko od szerokości okna. W szerokim karty stają obok powiadomienia, w wąskim nad miejscem na nie.
            _progressHost.Margin = new Thickness(0, 0, 18, center.Bounds.Width >= OverlayWidth + 2 * (380 + 18 + 12) ? 18 : 150);
        };

        // Pasek pytania (np. dostępna aktualizacja) - jak PromptBar w wersji WPF.
        Grid.SetColumnSpan(_promptHost, 7);
        center.Children.Add(_promptHost);

        var root = new DockPanel();
        // Okno administratora (pkexec): czerwony pasek na górze, jak w Nemo - zmiany idą jako root.
        if (AdminMode.Active)
        {
            Title = L.T("Explorer3000 - administrator");
            var banner = new Border
            {
                Background = Look.AdminBar,
                Padding = new Thickness(12, 6),
                Child = new TextBlock
                {
                    Text = L.T("Tryb administratora: zmiany w plikach są wykonywane jako root. Uważaj. Ustawienia zmienione w tym oknie nie są zapamiętywane."),
                    Foreground = Look.OnAdminBar,
                    FontWeight = FontWeight.SemiBold,
                    TextWrapping = TextWrapping.Wrap,
                },
            };
            DockPanel.SetDock(banner, Dock.Top);
            root.Children.Add(banner);
        }
        DockPanel.SetDock(topArea, Dock.Top);
        DockPanel.SetDock(statusBar, Dock.Bottom);
        root.Children.Add(topArea);
        root.Children.Add(statusBar);
        root.Children.Add(center);
        var layers = new Panel();
        layers.Children.Add(_background);
        layers.Children.Add(root);
        layers.Children.Add(_palette);
        layers.Children.Add(_quickLook);
        Content = layers;

        ApplySidebarVisibility();
        ApplyFavoritesVisibility();
        ApplyPreviewVisibility();
        RebuildTabs();
        ShowWorkspace();

        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            ConfigService.Save(Cfg);
        };
        _toastTimer.Tick += (_, _) =>
        {
            if (!_toast.IsPointerOver) HideToast(); // ktoś właśnie czyta albo celuje w przycisk
        };
        _mountTimer.Tick += (_, _) => _sidebar.RefreshMounts(); // podłączony / odłączony pendrive
        _mountTimer.Start();
        void MountsChanged() => _sidebar.RefreshMounts(now: true); // zamontowany, także przez inny program
        MountTableWatch.Start();
        MountTableWatch.Changed += MountsChanged;
        StaleWatch.Start(); // „kopia nieaktualna” - raz na proces

        AddHandler(KeyDownEvent, Window_KeyDown, RoutingStrategies.Tunnel);
        Keys.Changed += () => Keys.RefreshTips(this);
        Closing += (_, e) =>
        {
            if (TryHideInsteadOfClose(e) || AskBeforeInterrupting(e) || TryInstallOnClose(e))
            {
                e.Cancel = true;
                return;
            }
            OnClosingSave();
            StartPendingRestart(); // przed zatrzymaniem usług: nowy proces przejmuje od nas „Pokaż w folderze”
            StopBackgroundServices();
        };
        // Powrót do okna: plik mógł zniknąć albo się zmienić (kopia zapasowa do odświeżenia).
        Activated += (_, _) =>
        {
            if (Cfg.FavoritesVisible) _favorites.Refresh(windowActivated: true);
            App.Ops.CheckClipboard();
            RefreshRemotePanes();
        };
        // Panele serwera: co 30 s przy aktywnym oknie i po każdej synchronizacji (też z harmonogramu, inny proces).
        _remoteTimer.Tick += (_, _) =>
        {
            if (IsActive) RefreshRemotePanes();
        };
        _remoteTimer.Start();
        _syncHistoryWatch = RemoteAutoRefresh.WatchSyncHistory(() => Dispatcher.UIThread.Post(() =>
        {
            if (Cfg.FavoritesVisible) _favorites.RefreshStatus(); // przebieg z harmonogramu: wynik przy zadaniu
            RefreshRemotePanes();
        }));
        Closed += (_, _) =>
        {
            _remoteTimer.Stop();
            MountTableWatch.Changed -= MountsChanged;
            _syncHistoryWatch?.Dispose();
        };
        Opened += (_, _) =>
        {
            _shown = true;
            CurrentView?.Active?.FocusList();
            if (_firstOpen)
            {
                _firstOpen = false;
                _ = FirstOpenAsync();
            }
        };
    }

    WorkspaceView? CurrentView => _views.TryGetValue(CurrentWorkspace, out var v) ? v : null;
    Workspace CurrentWorkspace => Cfg.Workspaces[Cfg.ActiveWorkspace];

    // =====================================================================
    // Stan, zapis, toast
    // =====================================================================

    public void SetStatus(string text) => _status.Text = SystemMessages.Explain(text);

    public void ScheduleSave()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    /// <summary>Szerokość powiadomienia i paska pytania: mieszczą się w najwęższym oknie (700).</summary>
    const double OverlayWidth = 640;

    /// <summary>Powiadomienie u dołu okna, samo znika. Z przyciskiem, gdy jest co dalej zrobić.</summary>
    public void ShowToast(string text, string? actionText, Action? action)
    {
        HideToast();
        _toastText.Info(SystemMessages.Explain(text), action == null ? [] : [(actionText!, () =>
        {
            HideToast();
            action();
        })]);
        _toastText.Background = null; // tło daje cały pasek
        _toast.Shown = true;
        _toastTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(text.Length / 12.0, 8, 20));
        _toastTimer.Start();
    }

    /// <summary>Coś się nie udało: komunikat zostaje, aż ktoś go zamknie albo wybierze, co dalej.</summary>
    public void ShowProblem(string text, params (string Label, Action Run)[] actions)
    {
        HideToast();
        _problemText.Error(text);
        _problemText.Background = null;
        _problemButtons.Children.Clear(); // układ: rząd przycisków ma stałą wysokość, a pasek stałą szerokość
        foreach (var (label, run) in actions.DefaultIfEmpty((L.T("OK"), () => { })))
            _problemButtons.Children.Add(Look.Button(label, () =>
            {
                HideToast();
                run();
            }));
        _problem.Shown = true;
    }

    /// <summary>
    /// Pytanie z kilkoma przyciskami u góry okna (np. nowa wersja programu), znika po wybraniu odpowiedzi. Gruba ramka, cień
    /// i wyróżniony pierwszy przycisk, żeby go nie przeoczyć.
    /// </summary>
    public void ShowPrompt(string text, (string Label, Action Action)[] buttons)
    {
        var row = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, ItemSpacing = 6, LineSpacing = 6 };
        foreach (var (label, action) in buttons)
        {
            var b = new Button { Content = label, Padding = new Thickness(12, 7) };
            if (row.Children.Count == 0)
            {
                b.Background = Look.Prompt;
                b.Foreground = Look.OnPrompt;
                b.FontWeight = FontWeight.SemiBold;
            }
            b.Click += (_, _) =>
            {
                HidePrompt();
                action();
            };
            row.Children.Add(b);
        }
        var bar = new Border
        {
            Width = OverlayWidth,
            Padding = new Thickness(20, 14),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(2.5),
            BorderBrush = Look.Prompt,
            BoxShadow = new BoxShadows(new BoxShadow { Blur = 22, Color = Look.PromptGlow }),
            Child = new StackPanel
            {
                Spacing = 12,
                Children = { new TextBlock { Text = text, FontSize = 15, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap }, row },
            },
        };
        bar.Bind(Border.BackgroundProperty, this.GetResourceObservable("SystemControlBackgroundAltHighBrush"));
        HidePrompt();
        _promptHost.Children.Add(bar);
    }

    // układ: pasek pytania leży nad panelami, powstaje od razu w całości i nic od niego nie zależy
    void HidePrompt() => _promptHost.Children.Clear();

    readonly CardStack _progressHost = new();

    /// <summary>Prawy dolny róg okna: karty tego, co trwa.</summary>
    public Panel ProgressHost => _progressHost;

    /// <summary>Karta postępu z „Przerwij” w prawym dolnym rogu; Dispose ją zamyka.</summary>
    public ProgressCard StartProgress(string title, int delayMs = 0)
    {
        var card = new ProgressCard(_progressHost, title, delayMs);
        card.Closed = App.Ops.Busy(card.Cancel).Dispose;
        return card;
    }

    void HideToast()
    {
        _toastTimer.Stop();
        _toast.Shown = _problem.Shown = false;
    }

    public void RefreshVisiblePanes()
    {
        if (CurrentView is { } v)
            foreach (var p in v.Panes) p.Refresh();
    }

    /// <summary>Wszystkie żywe panele, ze wszystkich obszarów (także odłożone).</summary>
    IEnumerable<FilePane> EveryPane => _views.Values.SelectMany(v => v.AllPanes.Values);

    /// <summary>Wycięte pliki zmieniły się - przeszarz / odszarz je w każdym panelu.</summary>
    public void UpdateCutMarks()
    {
        foreach (var pane in EveryPane) pane.UpdateCutMarks();
    }

    void OnSortPrefsChanged(FilePane? source)
    {
        foreach (var pane in EveryPane)
            if (!ReferenceEquals(pane, source)) pane.ReapplySortPrefs();
        ScheduleSave();
        UpdateSortButton();
    }

    // =====================================================================
    // Domyślne sortowanie (lista na górnym pasku)
    // =====================================================================

    void UpdateSortButton()
    {
        _sortButtonText.Text = SortPrefs.ShortLabel(Cfg);
        ToolTip.SetTip(_sortButton, L.T($"Domyślne sortowanie folderów: {_sortButtonText.Text}") + "\n" + L.T("Folder posortowany kliknięciem w nagłówek listy zachowuje swoje."));
    }

    void ApplyTopmost()
    {
        Topmost = Cfg.AlwaysOnTop;
        // Otwarte okna programu idą razem z głównym, inaczej panel synchronizacji czy historia byłyby pod nim.
        if (Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime life)
            foreach (var w in life.Windows)
                if (!ReferenceEquals(w, this)) w.Topmost = Cfg.AlwaysOnTop;
        _topmostIcon.Show(Cfg.AlwaysOnTop ? _unpinIcon : _pinIcon);
        if (Cfg.AlwaysOnTop) _topmostButton.Background = Look.AccentSoft;
        else _topmostButton.ClearValue(BackgroundProperty);
        ToolTip.SetTip(_topmostButton, Cfg.AlwaysOnTop ? L.T("Zawsze na wierzchu: włączone (kliknij, aby wyłączyć)") : L.T("Zawsze na wierzchu: wyłączone (kliknij, aby włączyć)"));
    }

    // =====================================================================
    // Menu „Widok”: pliki ukryte, rozszerzenia
    // =====================================================================

    void ShowViewMenu()
    {
        var cm = new ContextMenu();
        void Toggle(string header, string command, bool on, Action click, string? tip = null)
        {
            var mi = new MenuItem { Header = header, ToggleType = MenuItemToggleType.CheckBox, IsChecked = on };
            mi.InputGesture = Keys.Gesture(command);
            if (tip != null) ToolTip.SetTip(mi, tip);
            mi.Click += (_, _) => click();
            cm.Items.Add(mi);
        }
        Toggle(L.T("Pokaż ukryte pliki i foldery"), Cmd.Hidden, Cfg.ShowHidden, ToggleHidden);
        Toggle(L.T("Pokaż rozszerzenia nazw plików"), Cmd.Extensions, Cfg.ShowExtensions, ToggleExtensions, L.T("Końcówki nazw, np. „.pdf” albo „.jpg”"));
        Toggle(L.T("Okienko podglądu"), Cmd.Preview, Cfg.PreviewVisible, TogglePreview, L.T("Zawartość zaznaczonego pliku obok listy"));
        Toggle(L.T("Rozmiary folderów"), Cmd.FolderSizes, Cfg.ShowFolderSizes, ToggleFolderSizes, L.T("Liczy w tle, ile miejsca zajmuje każdy folder, i pokazuje to w kolumnie „Rozmiar”"));
        OpenUnder(cm, _viewButton);
    }

    /// <summary>Menu pod swoim przyciskiem, a nie tam, gdzie akurat stoi kursor (przycisk naciska się też klawiaturą).</summary>
    static void OpenUnder(ContextMenu menu, Control button)
    {
        menu.Placement = PlacementMode.BottomEdgeAlignedRight;
        menu.Open(button);
    }

    public void ToggleFolderSizes()
    {
        Cfg.ShowFolderSizes = !Cfg.ShowFolderSizes;
        ScheduleSave();
        foreach (var pane in _views.Values.SelectMany(v => v.AllPanes.Values)) pane.StartFolderSizes();
        SetStatus(Cfg.ShowFolderSizes ? L.T("Rozmiary folderów są liczone w tle (F5 liczy od nowa)") : L.T("Rozmiary folderów wyłączone"));
    }

    public void ToggleHidden()
    {
        Cfg.ShowHidden = !Cfg.ShowHidden;
        UpdateViewButton();
        ScheduleSave();
        foreach (var pane in EveryPane) pane.Refresh();
        SetStatus(Cfg.ShowHidden ? L.T("Pliki ukryte są widoczne (wyszarzone)") : L.T("Pliki ukryte są schowane"));
    }

    public void ToggleExtensions()
    {
        Cfg.ShowExtensions = !Cfg.ShowExtensions;
        FileItem.ShowExtensions = Cfg.ShowExtensions;
        ScheduleSave();
        foreach (var pane in EveryPane) pane.Refresh();
        SetStatus(Cfg.ShowExtensions ? L.T("Rozszerzenia nazw są widoczne") : L.T("Rozszerzenia nazw są schowane"));
    }

    /// <summary>Przycisk „Widok” podświetlony, gdy pliki ukryte są widoczne (od razu widać, skąd dodatkowe pliki).</summary>
    void UpdateViewButton()
    {
        if (Cfg.ShowHidden) _viewButton.Background = Look.AccentSoft;
        else _viewButton.ClearValue(BackgroundProperty);
    }

    void ShowSortMenu()
    {
        var cm = new ContextMenu();
        cm.Items.Add(new MenuItem { Header = L.T("Domyślne sortowanie folderów"), IsEnabled = false });
        foreach (var p in SortPrefs.Presets)
        {
            var mi = new MenuItem
            {
                Header = p.Label,
                ToggleType = MenuItemToggleType.Radio,
                IsChecked = p.By == Cfg.DefaultSortBy && p.Descending == Cfg.DefaultSortDescending,
            };
            mi.Click += (_, _) =>
            {
                SortPrefs.SetDefault(Cfg, p.By, p.Descending);
                OnSortPrefsChanged(null);
                SetStatus(L.T($"Domyślne sortowanie: {p.Label}"));
            };
            cm.Items.Add(mi);
        }
        cm.Items.Add(new Separator());
        int own = Cfg.FolderSorts.Count;
        var forget = new MenuItem
        {
            Header = own == 0 ? L.T("Żaden folder nie ma własnego sortowania") : L.T($"Zapomnij własne sortowanie folderów ({own})…"),
            IsEnabled = own > 0,
        };
        ToolTip.SetTip(forget, L.T("Foldery posortowane kliknięciem w nagłówek wrócą do domyślnego sortowania"));
        forget.Click += async (_, _) =>
        {
            var list = string.Join("\n", Cfg.FolderSorts.Keys.Order(StringComparer.CurrentCultureIgnoreCase));
            if (!await Dialogs.Confirm(this, L.T("Własne sortowanie folderów"),
                    L.T($"Foldery z listy ({own}) stracą sortowanie, które mają zapamiętane, i będą sortowane domyślnie ({SortPrefs.ShortLabel(Cfg)}). Tego nie da się cofnąć."),
                    L.T("Zapomnij"), L.T("Anuluj"), list)) return;
            Cfg.FolderSorts.Clear();
            OnSortPrefsChanged(null);
            SetStatus(L.T("Wszystkie foldery sortują się domyślnie"));
        };
        cm.Items.Add(forget);
        OpenUnder(cm, _sortButton);
    }

    void OnClosingSave()
    {
        SaveWindowPlacement();
        _saveTimer.Stop();
        ConfigService.Save(Cfg);
        foreach (var v in _views.Values)
            foreach (var p in v.AllPanes.Values)
                p.Shutdown();
    }

    /// <summary>Położenie okna - tylko gdy było pokazane (okno ukryte od startu z --w-tle nie ma jeszcze pozycji).</summary>
    void SaveWindowPlacement()
    {
        if (!_shown) return;
        Cfg.WindowMaximized = WindowState == WindowState.Maximized;
        if (WindowState == WindowState.Normal)
        {
            Cfg.WindowLeft = Position.X;
            Cfg.WindowTop = Position.Y;
            Cfg.WindowWidth = Width;
            Cfg.WindowHeight = Height;
        }
    }

    // =====================================================================
    // Obszary robocze: widoki
    // =====================================================================

    void SwitchWorkspace(int index)
    {
        if (index < 0 || index >= Cfg.Workspaces.Count) return;
        Cfg.ActiveWorkspace = index;
        if (!Cfg.Workspaces[index].IsTemporary)
            Cfg.LastPersistentActive = Cfg.Workspaces.Where(w => !w.IsTemporary).ToList().IndexOf(Cfg.Workspaces[index]);
        ShowWorkspace();
        RebuildTabs();
        ScheduleSave();
    }

    void ShowWorkspace()
    {
        var ws = CurrentWorkspace;
        if (!_views.TryGetValue(ws, out var view))
        {
            view = BuildView(ws, null);
            _views[ws] = view;
            _workspaceHost.Children.Add(view.Root);
        }
        foreach (var other in _views.Values)
        {
            bool visible = ReferenceEquals(other, view);
            other.Root.IsVisible = visible;
            foreach (var p in other.AllPanes.Values) p.SetShown(visible && other.Panes.Contains(p));
        }
        SetActivePane(view, view.Active ?? view.Panes.FirstOrDefault());
        UpdateLayoutButton();
        Dispatcher.UIThread.Post(() => view.Active?.FocusList(), DispatcherPriority.Input);
    }

    void SetActivePane(WorkspaceView view, FilePane? pane)
    {
        foreach (var p in view.Panes) p.IsActivePane = p == pane;
        if (view.Active != null && view.Active != pane) view.Previous = view.Active;
        view.Active = pane;
        _info.Text = pane?.InfoText ?? "";
        UpdatePreview();
    }

    WorkspaceView? ViewOf(FilePane pane) => _views.Values.FirstOrDefault(v => v.Panes.Contains(pane));

    const double PaneMinWidth = 160, PaneMinHeight = 110, SplitterSize = 6;

    static void FitMinSizes(double available, List<ColumnDefinition> defs, int splitters)
    {
        double min = LayoutTemplates.FitMin(available, defs.Count, splitters * SplitterSize, PaneMinWidth);
        foreach (var d in defs) if (d.MinWidth != min) d.MinWidth = min;
    }

    static void FitMinSizes(double available, List<RowDefinition> defs, int splitters)
    {
        double min = LayoutTemplates.FitMin(available, defs.Count, splitters * SplitterSize, PaneMinHeight);
        foreach (var d in defs) if (d.MinHeight != min) d.MinHeight = min;
    }

    WorkspaceView BuildView(Workspace ws, Dictionary<PaneState, FilePane>? reuse)
    {
        ws.Normalize();
        var def = LayoutTemplates.Get(ws.Template);
        var root = new Grid();
        var panes = new List<FilePane>();
        var cols = new List<ColumnDefinition>();
        var rows = new List<List<RowDefinition>>();
        int index = 0;

        void SaveSizes()
        {
            ws.ColumnSizes = cols.Select(c => Math.Max(1, c.ActualWidth)).ToList();
            ws.RowSizes = rows.Select(r => r.Select(x => Math.Max(1, x.ActualHeight)).ToList()).ToList();
            ScheduleSave();
        }

        for (int c = 0; c < def.RowsPerColumn.Length; c++)
        {
            if (c > 0)
            {
                root.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(SplitterSize)));
                int at = root.ColumnDefinitions.Count - 1;
                var splitter = new PaneSplitter(root, columns: true, before: at - 1, after: at + 1);
                splitter.DragCompleted += SaveSizes;
                Grid.SetColumn(splitter, root.ColumnDefinitions.Count - 1);
                root.Children.Add(splitter);
            }
            var cd = new ColumnDefinition(ws.ColumnSizes[c], GridUnitType.Star) { MinWidth = PaneMinWidth };
            root.ColumnDefinitions.Add(cd);
            cols.Add(cd);

            var colGrid = new Grid();
            Grid.SetColumn(colGrid, root.ColumnDefinitions.Count - 1);
            root.Children.Add(colGrid);
            var rowDefs = new List<RowDefinition>();
            rows.Add(rowDefs);

            for (int r = 0; r < def.RowsPerColumn[c]; r++)
            {
                if (r > 0)
                {
                    colGrid.RowDefinitions.Add(new RowDefinition(new GridLength(SplitterSize)));
                    int at = colGrid.RowDefinitions.Count - 1;
                    var splitter = new PaneSplitter(colGrid, columns: false, before: at - 1, after: at + 1);
                    splitter.DragCompleted += SaveSizes;
                    Grid.SetRow(splitter, colGrid.RowDefinitions.Count - 1);
                    colGrid.Children.Add(splitter);
                }
                var rd = new RowDefinition(ws.RowSizes[c][r], GridUnitType.Star) { MinHeight = PaneMinHeight };
                colGrid.RowDefinitions.Add(rd);
                rowDefs.Add(rd);

                var state = ws.Panes[index++];
                FilePane pane;
                if (reuse != null && reuse.Remove(state, out var existing))
                {
                    if (existing.Parent is Panel old) old.Children.Remove(existing);
                    pane = existing;
                }
                else
                {
                    pane = CreatePane(state);
                }
                Grid.SetRow(pane, colGrid.RowDefinitions.Count - 1);
                colGrid.Children.Add(pane);
                panes.Add(pane);
            }
        }

        // Minimum paneli nie może przekroczyć miejsca (6 kolumn, wąskie okno, otwarte ulubione / podgląd),
        // inaczej ostatnia kolumna wychodzi poza okno, a podziałki stoją.
        root.SizeChanged += (_, _) => FitMinSizes(root.Bounds.Width, cols, root.ColumnDefinitions.Count - cols.Count);
        foreach (var (colGrid, rowDefs) in root.Children.OfType<Grid>().Zip(rows))
            colGrid.SizeChanged += (_, _) => FitMinSizes(colGrid.Bounds.Height, rowDefs, colGrid.RowDefinitions.Count - rowDefs.Count);

        var view = new WorkspaceView { Root = root, Panes = panes, Active = panes.FirstOrDefault() };
        foreach (var p in panes) view.AllPanes[p.State] = p;
        if (reuse != null)
        {
            foreach (var (state, pane) in reuse)
            {
                if (pane.Parent is Panel old) old.Children.Remove(pane);
                if (ws.SparePanes.Contains(state))
                {
                    pane.SetShown(false);
                    view.AllPanes[state] = pane;
                }
                else
                {
                    pane.Shutdown();
                }
            }
        }
        return view;
    }

    FilePane CreatePane(PaneState state)
    {
        var pane = new FilePane(state);
        pane.Activated += p =>
        {
            if (ViewOf(p) is { } v) SetActivePane(v, p);
        };
        pane.StateChanged += ScheduleSave;
        pane.SaveSearchRequested += AddSavedSearch;
        pane.InfoChanged += p =>
        {
            if (CurrentView is { } v && v.Active == p)
            {
                _info.Text = p.InfoText;
                UpdatePreview();
            }
        };
        return pane;
    }

    void RebuildView(Workspace ws)
    {
        Dictionary<PaneState, FilePane>? reuse = null;
        if (_views.Remove(ws, out var old))
        {
            _workspaceHost.Children.Remove(old.Root); // układ: widoki obszarów leżą jeden na drugim, każdy na całym miejscu
            reuse = new Dictionary<PaneState, FilePane>(old.AllPanes);
        }
        var view = BuildView(ws, reuse);
        _views[ws] = view;
        _workspaceHost.Children.Add(view.Root);
        if (ReferenceEquals(ws, CurrentWorkspace)) ShowWorkspace();
        else view.Root.IsVisible = false;
    }

    void DropView(Workspace ws)
    {
        if (!_views.Remove(ws, out var view)) return;
        _workspaceHost.Children.Remove(view.Root); // układ: widoki obszarów leżą jeden na drugim, każdy na całym miejscu
        foreach (var p in view.AllPanes.Values) p.Shutdown();
    }

    // =====================================================================
    // Zakładki
    // =====================================================================

    /// <summary>Wszystkie równe, jak karty w przeglądarce: długa nazwa ani pogrubienie wybranej nie przesuwają reszty.</summary>
    const double TabWidth = 150;

    void RebuildTabs()
    {
        // układ: zakładki mają równą szerokość, więc przebudowane stają w tych samych miejscach
        _tabs.Children.Clear();
        for (int i = 0; i < Cfg.Workspaces.Count; i++) _tabs.Children.Add(CreateTab(i));
        FitTabs();
        // Aktywny obszar zawsze widoczny (po ułożeniu nowych zakładek).
        Dispatcher.UIThread.Post(ShowActiveTab, DispatcherPriority.Loaded);
    }

    ScrollViewer _tabsScroll = null!;
    Button _tabsLeft = null!, _tabsRight = null!;
    Panel _tabsPlace = null!;

    Button TabArrow(char symbol, string tip, int direction, Thickness margin)
    {
        var b = new Button
        {
            Content = Look.Symbol(symbol, 12),
            Height = 36,
            Padding = new Thickness(5, 0),
            VerticalContentAlignment = VerticalAlignment.Center,
            Margin = margin,
            IsVisible = false,
        };
        ToolTip.SetTip(b, tip);
        ToolTip.SetShowOnDisabled(b, true);
        b.Click += (_, _) => ScrollTabsBy(direction * _tabsScroll.Viewport.Width * 0.7);
        return b;
    }

    void ScrollTabsBy(double dx)
    {
        double max = Math.Max(0, _tabsScroll.Extent.Width - _tabsScroll.Viewport.Width);
        _tabsScroll.Offset = new Vector(Math.Clamp(_tabsScroll.Offset.X + dx, 0, max), 0);
    }

    /// <summary>Strzałki po bokach są, gdy zakładki nie mieszczą się w oknie.</summary>
    void FitTabs()
    {
        const double addButton = 60;
        bool arrows = Cfg.Workspaces.Count * (TabWidth + _tabs.Spacing) + addButton > _tabsPlace.Bounds.Width;
        // układ: zależą tylko od szerokości okna i liczby obszarów, przewijanie je wyszarza, a nie chowa
        _tabsLeft.IsVisible = _tabsRight.IsVisible = arrows;
    }

    void UpdateTabArrows()
    {
        double max = _tabsScroll.Extent.Width - _tabsScroll.Viewport.Width;
        _tabsLeft.IsEnabled = _tabsScroll.Offset.X > 1;
        _tabsRight.IsEnabled = _tabsScroll.Offset.X < max - 1;
    }

    void ShowActiveTab()
    {
        int i = Cfg.ActiveWorkspace;
        if (i >= 0 && i < _tabs.Children.Count && _tabsScroll.Viewport.Width > 0)
        {
            // Zakładka cała w widoku z małym zapasem, żeby nie stykała się ze strzałką.
            var tab = _tabs.Children[i];
            double left = tab.Bounds.X, right = left + tab.Bounds.Width;
            double off = _tabsScroll.Offset.X, view = _tabsScroll.Viewport.Width;
            if (left < off) ScrollTabsBy(left - 8 - off);
            else if (right > off + view) ScrollTabsBy(right - view + 8 - off);
        }
        UpdateTabArrows();
    }

    Control CreateTab(int index)
    {
        var ws = Cfg.Workspaces[index];
        bool active = index == Cfg.ActiveWorkspace;
        var text = new TextBlock
        {
            Text = ws.IsTemporary ? "📂 " + ws.Name : ws.Name,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            FontWeight = active ? FontWeight.SemiBold : FontWeight.Normal,
        };
        Steady.Line(text);
        if (active) text.Foreground = Look.OnAccent;
        var content = new DockPanel();
        if (ws.IsTemporary)
        {
            var close = Look.Symbol(Look.Sym.Dismiss, 12, active ? Look.OnAccent : Look.Muted);
            var hit = new Border { Background = Brushes.Transparent, Child = close, Padding = new Thickness(6, 4), Margin = new Thickness(4, 0, -8, 0) };
            ToolTip.SetTip(hit, L.T("Zamknij obszar"));
            DockPanel.SetDock(hit, Dock.Right);
            hit.PointerPressed += (_, e) =>
            {
                e.Handled = true;
                CloseWorkspace(index);
            };
            content.Children.Add(hit);
        }
        content.Children.Add(text);
        var tab = new Border
        {
            Child = content,
            Width = TabWidth,
            Padding = new Thickness(10, 6),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            BorderBrush = active ? Look.Accent : Look.Stroke,
            Background = active ? Look.Accent : Look.Card,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        Keys.SetTip(tab, () => (Keys.Map.First(Cmd.WorkspaceNumber + (index + 1)) is { } key ? $"{ws.Name}  ({key.Label})" : ws.Name) + "\n" + L.T("Dwuklik: zmień nazwę · Prawy klik: opcje"));
        tab.PointerPressed += async (_, e) =>
        {
            var props = e.GetCurrentPoint(tab).Properties;
            if (props.IsRightButtonPressed)
            {
                ShowTabMenu(index, tab);
                e.Handled = true;
                return;
            }
            if (!props.IsLeftButtonPressed) return;
            if (e.ClickCount == 2 && !ws.IsTemporary)
            {
                e.Handled = true;
                await RenameWorkspace(index);
                return;
            }
            if (index != Cfg.ActiveWorkspace) SwitchWorkspace(index);
        };

        // Najechanie przeciąganym plikiem na zakładkę przełącza obszar.
        DragDrop.SetAllowDrop(tab, true);
        DispatcherTimer? hover = null;
        tab.AddHandler(DragDrop.DragEnterEvent, (_, _) =>
        {
            hover?.Stop();
            hover = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            hover.Tick += (_, _) =>
            {
                hover?.Stop();
                if (index != Cfg.ActiveWorkspace && index < Cfg.Workspaces.Count) SwitchWorkspace(index);
            };
            hover.Start();
        });
        tab.AddHandler(DragDrop.DragLeaveEvent, (_, _) => hover?.Stop());
        return tab;
    }

    void ShowTabMenu(int index, Control anchor)
    {
        var ws = Cfg.Workspaces[index];
        var cm = new ContextMenu();
        void Add(string header, Action action, string? unavailable = null)
        {
            var mi = new MenuItem { Header = header };
            mi.Click += (_, _) => action();
            cm.Items.Add(mi.Off(unavailable));
        }
        if (ws.IsTemporary)
        {
            Add(L.T("Zachowaj jako obszar"), () => _ = KeepTemporary(index));
            Add(L.T("Zamknij obszar"), () => CloseWorkspace(index));
            cm.Open(anchor);
            return;
        }
        Add(L.T("Zmień nazwę"), () => _ = RenameWorkspace(index));
        Add(L.T("Ustaw obecne foldery jako domowe"), () =>
        {
            foreach (var p in ws.Panes) p.HomePath = p.CurrentPath;
            ScheduleSave();
            SetStatus(L.T($"„{ws.Name}”: obecne foldery są teraz domowe"));
        });
        Add(L.T("Duplikuj obszar"), () => DuplicateWorkspace(index));
        Add(L.T("Przesuń w lewo"), () => MoveWorkspace(index, index - 1), index > 0 ? null : L.T("jest pierwszy"));
        Add(L.T("Przesuń w prawo"), () => MoveWorkspace(index, index + 1), index < Cfg.Workspaces.Count - 1 ? null : L.T("jest ostatni"));
        cm.Items.Add(new Separator());
        Add(L.T("Usuń obszar"), () => _ = DeleteWorkspace(index), Cfg.Workspaces.Count(w => !w.IsTemporary) > 1 ? null : L.T("to jedyny obszar"));
        cm.Open(anchor);
    }

    async Task AddWorkspace()
    {
        var name = await Dialogs.Input(this, L.T("Nowy obszar roboczy"), L.T("Nazwa obszaru:"), L.T($"Obszar Roboczy {Cfg.Workspaces.Count + 1}"), ok: L.T("Utwórz"), check: NameRules.Any);
        if (string.IsNullOrWhiteSpace(name)) return;
        var ws = new Workspace
        {
            Name = name.Trim(),
            Template = "3col",
            Panes = Enumerable.Range(0, 3).Select(i => PaneState.At(KnownPaths.DefaultFor(i))).ToList(),
        };
        ws.Normalize();
        Cfg.Workspaces.Add(ws);
        SwitchWorkspace(Cfg.Workspaces.Count - 1);
        SetStatus(L.T("Otwórz w panelach swoje foldery, a potem prawy klik na nazwie obszaru → Ustaw obecne foldery jako domowe"));
    }

    async Task RenameWorkspace(int index)
    {
        var ws = Cfg.Workspaces[index];
        var name = await Dialogs.Input(this, L.T("Zmień nazwę obszaru"), L.T("Nazwa obszaru:"), ws.Name, ok: L.T("Zmień nazwę"), check: NameRules.Any);
        if (string.IsNullOrWhiteSpace(name)) return;
        ws.Name = name.Trim();
        RebuildTabs();
        ScheduleSave();
    }

    void DuplicateWorkspace(int index)
    {
        var src = Cfg.Workspaces[index];
        var copy = new Workspace
        {
            Name = L.T($"{src.Name} (kopia)"),
            Template = src.Template,
            ColumnSizes = src.ColumnSizes.ToList(),
            RowSizes = src.RowSizes.Select(r => r.ToList()).ToList(),
            Panes = src.Panes.Select(p => new PaneState
            {
                HomePath = p.HomePath,
                CurrentPath = p.CurrentPath,
                SortBy = p.SortBy,
                SortDescending = p.SortDescending,
            }).ToList(),
        };
        Cfg.Workspaces.Insert(index + 1, copy);
        SwitchWorkspace(index + 1);
    }

    async Task DeleteWorkspace(int index)
    {
        if (Cfg.Workspaces.Count(w => !w.IsTemporary) <= 1) return;
        var ws = Cfg.Workspaces[index];
        if (!await Dialogs.Confirm(this, L.T("Usuń obszar"), L.T($"Usunąć obszar „{ws.Name}”?\n\nZniknie jego układ paneli i zapamiętane foldery domowe. Pliki zostaną na swoich miejscach."), L.T("Usuń"), L.T("Anuluj")))
            return;
        var active = CurrentWorkspace;
        DropView(ws);
        Cfg.Workspaces.RemoveAt(index);
        int i = Cfg.Workspaces.IndexOf(active);
        SwitchWorkspace(i >= 0 ? i : Math.Min(index, Cfg.Workspaces.Count - 1));
    }

    void CloseWorkspace(int index)
    {
        if (index < 0 || index >= Cfg.Workspaces.Count) return;
        var ws = Cfg.Workspaces[index];
        if (!ws.IsTemporary)
        {
            _ = DeleteWorkspace(index);
            return;
        }
        var active = CurrentWorkspace;
        DropView(ws);
        Cfg.Workspaces.RemoveAt(index);
        int i = active == ws ? -1 : Cfg.Workspaces.IndexOf(active);
        if (i < 0)
        {
            var persistent = Cfg.Workspaces.Where(w => !w.IsTemporary).ToList();
            i = Cfg.Workspaces.IndexOf(persistent[Math.Clamp(Cfg.LastPersistentActive, 0, persistent.Count - 1)]);
        }
        SwitchWorkspace(i);
    }

    async Task KeepTemporary(int index)
    {
        var ws = Cfg.Workspaces[index];
        var current = ws.Panes.FirstOrDefault()?.CurrentPath;
        var name = await Dialogs.Input(this, L.T("Zachowaj jako obszar"), L.T("Nazwa obszaru:"),
            current != null && !KnownPaths.IsVirtualPlace(current) ? PathUtil.DisplayName(current) : L.T("Nowy obszar"), ok: L.T("Zachowaj"), check: NameRules.Any);
        if (string.IsNullOrWhiteSpace(name)) return;
        ws.Name = name.Trim();
        ws.IsTemporary = false;
        foreach (var p in ws.Panes) p.HomePath = p.CurrentPath;
        SwitchWorkspace(index);
    }

    void MoveWorkspace(int from, int to)
    {
        if (to < 0 || to >= Cfg.Workspaces.Count) return;
        var active = CurrentWorkspace;
        var ws = Cfg.Workspaces[from];
        Cfg.Workspaces.RemoveAt(from);
        Cfg.Workspaces.Insert(to, ws);
        Cfg.ActiveWorkspace = Cfg.Workspaces.IndexOf(active);
        RebuildTabs();
        ScheduleSave();
    }

    // =====================================================================
    // Otwieranie z zewnątrz (menedżer plików, xdg-open, druga instancja)
    // =====================================================================

    public void OpenExternal(string message)
    {
        BringToFront();
        if (string.IsNullOrWhiteSpace(message)) return;
        string folder = message;
        string? select = null;
        if (File.Exists(message))
        {
            folder = Path.GetDirectoryName(message) ?? message;
            select = Path.GetFileName(message);
        }
        if (!Directory.Exists(folder) && !Archives.IsInside(folder)) return; // ścieżka wewnątrz archiwum - panel wejdzie do środka

        int index = Cfg.Workspaces.FindIndex(w => w.IsTemporary);
        if (index < 0)
        {
            var ws = new Workspace { Name = L.T("Otwarte"), Template = "1", IsTemporary = true, Panes = new List<PaneState> { PaneState.At(folder) } };
            ws.Normalize();
            Cfg.Workspaces.Add(ws);
            SwitchWorkspace(Cfg.Workspaces.Count - 1);
            if (select != null && CurrentView?.Panes.FirstOrDefault() is { } first) first.NavigateTo(folder, addHistory: false, selectName: select);
            return;
        }
        if (index != Cfg.ActiveWorkspace) SwitchWorkspace(index);
        var pane = CurrentView?.Panes.FirstOrDefault();
        pane?.NavigateTo(folder, selectName: select);
        pane?.FocusList();
    }

    void BringToFront()
    {
        if (WindowState == WindowState.Minimized) WindowState = Cfg.WindowMaximized ? WindowState.Maximized : WindowState.Normal;
        Show();
        Activate();
        Topmost = true;
        Topmost = Cfg.AlwaysOnTop;
        if (NativeWayland.Requested) WindowRaise.Self();
    }

    void OpenInNewWorkspace(string path)
    {
        var ws = new Workspace { Name = PathUtil.DisplayName(path), Template = "1", Panes = new List<PaneState> { PaneState.At(path) } };
        ws.Normalize();
        Cfg.Workspaces.Add(ws);
        SwitchWorkspace(Cfg.Workspaces.Count - 1);
    }

    void AddSavedSearch(SavedSearch saved)
    {
        int at = Cfg.SavedSearches.FindIndex(s => string.Equals(s.Name, saved.Name, StringComparison.CurrentCultureIgnoreCase));
        if (at >= 0) Cfg.SavedSearches[at] = saved;
        else Cfg.SavedSearches.Add(saved);
        Cfg.SidebarSearchesExpanded = true;
        ScheduleSave();
        _sidebar.Rebuild();
    }

    void RunSavedSearch(SavedSearch saved)
    {
        var view = CurrentView;
        var pane = view?.Active ?? view?.Panes.FirstOrDefault();
        if (pane != null && !pane.RunSaved(saved)) ShowMissing(saved.Folder, () => RunSavedSearch(saved));
    }

    void NavigateActivePane(string path)
    {
        var view = CurrentView;
        var pane = view?.Active ?? view?.Panes.FirstOrDefault();
        if (pane == null) return;
        if (!pane.NavigateTo(path))
        {
            ShowMissing(path, () => NavigateActivePane(path));
            return;
        }
        pane.FocusList();
    }

    /// <summary>Miejsce z paska bocznego, którego nie da się otworzyć: co się mogło stać i najbliższy folder, który jest.</summary>
    void ShowMissing(string path, Action retry)
    {
        if (RemotePath.IsRemote(path))
        {
            ShowProblem(L.T($"„{path}” nie jest poprawnym adresem serwera. Popraw go w miejscu, w którym jest zapisany (prawy klik)."));
            return;
        }
        var parent = Path.GetDirectoryName(path);
        while (parent != null && !FolderProbe.Exists(parent)) parent = Path.GetDirectoryName(parent);
        var text = L.T($"Nie można otworzyć „{path}”. Folder został usunięty albo przeniesiony, dysk jest odłączony albo nie masz do niego dostępu.");
        if (parent is null or "/") ShowProblem(text, (L.T("Spróbuj ponownie"), retry));
        else ShowProblem(text, (L.T("Spróbuj ponownie"), retry), (L.T("Otwórz folder wyżej"), () => NavigateActivePane(parent)));
    }

    // =====================================================================
    // Pasek boczny, przypięte, własne akcje
    // =====================================================================

    public bool IsPinned(string path) => _sidebar.IsPinned(path);

    public void PinFolder(string path)
    {
        _sidebar.Pin(path);
        SetStatus(L.T($"Przypięto: {PathUtil.DisplayName(path)}"));
    }

    public void UnpinFolder(string path)
    {
        _sidebar.Unpin(path);
        SetStatus(L.T($"Odpięto: {PathUtil.DisplayName(path)}"));
    }

    public async void EditCustomActions()
    {
        var copy = Cfg.Menu.Clone();
        if (await new CustomActionsWindow(copy).ShowDialog<bool>(this))
        {
            Cfg.Menu = copy;
            Cfg.Menu.Normalize();
            ScheduleSave();
            SetStatus(L.T("Zapisano własne akcje"));
        }
    }

    void ApplySidebarVisibility()
    {
        bool visible = Cfg.SidebarVisible;
        _sidebarColumn.MinWidth = visible ? AppConfig.MinSidebarWidth : 0;
        _sidebarColumn.Width = visible ? new GridLength(Cfg.SidebarWidth) : new GridLength(0);
        _splitterColumn.Width = visible ? new GridLength(6) : new GridLength(0);
        // układ: cały pasek pokazuje i chowa tylko użytkownik (przycisk ☰, skrót)
        _sidebar.IsVisible = _splitter.IsVisible = visible;
    }

    void ToggleSidebar()
    {
        Cfg.SidebarVisible = !Cfg.SidebarVisible;
        ApplySidebarVisibility();
        ScheduleSave();
    }

    // =====================================================================
    // Ulubione
    // =====================================================================

    void UpdatePreview()
    {
        if (_preview == null || !Cfg.PreviewVisible) return;
        var pane = CurrentView?.Active;
        // Plików z serwera nie pobieramy dla samego podglądu.
        if (pane?.IsVirtual == true) _preview.Show(null, 0);
        else _preview.Show(pane?.SingleSelected, pane?.SelectedCount ?? 0);
    }

    public void TogglePreview()
    {
        Cfg.PreviewVisible = !Cfg.PreviewVisible;
        ApplyPreviewVisibility();
        ScheduleSave();
    }

    void ApplyPreviewVisibility()
    {
        bool visible = Cfg.PreviewVisible;
        if (visible && _preview == null)
        {
            _preview = new PreviewPanel();
            _preview.CloseRequested += TogglePreview;
            _previewHost.Content = _preview; // układ: raz, przy pierwszym włączeniu okienka
        }
        _previewColumn.MinWidth = visible ? 200 : 0;
        _previewColumn.Width = visible ? new GridLength(Math.Clamp(Cfg.PreviewWidth, 200, 900)) : new GridLength(0);
        _previewSplitterColumn.Width = visible ? new GridLength(6) : new GridLength(0);
        // układ: całe okienko pokazuje i chowa tylko użytkownik (menu Widok, skrót, ✕)
        _previewHost.IsVisible = _previewSplitter.IsVisible = visible;
        UpdatePreview();
    }

    void ApplyFavoritesVisibility()
    {
        bool visible = Cfg.FavoritesVisible;
        // Najwęziej tyle, ile rząd ikon nagłówka Synchronizacji (inaczej ikony i napisy wchodzą na siebie).
        double min = Math.Clamp(_favorites.RequiredWidth, 150, 600);
        _favoritesSplitter.MinTargetWidth = min;
        _favoritesColumn.MinWidth = visible ? min : 0;
        _favoritesColumn.Width = visible ? new GridLength(Math.Max(Cfg.FavoritesWidth, min)) : new GridLength(0);
        _favoritesSplitterColumn.Width = visible ? new GridLength(6) : new GridLength(0);
        // układ: cały panel pokazuje i chowa tylko użytkownik (przycisk ★, skrót)
        _favorites.IsVisible = _favoritesSplitter.IsVisible = visible;
        _favoritesButton.Classes.Set("accent", visible);
        if (visible) _favorites.Refresh();
    }

    void ToggleFavorites()
    {
        Cfg.FavoritesVisible = !Cfg.FavoritesVisible;
        ApplyFavoritesVisibility();
        ScheduleSave();
    }

    public bool IsFavorite(string path) => _favorites.IsFavorite(path);

    /// <summary>Z menu folderu: kreator zadania synchronizacji z tym folderem jako źródłem (panel się pokazuje).</summary>
    public void AddToSync(string folder)
    {
        if (!Cfg.FavoritesVisible) ToggleFavorites();
        _favorites.AddSyncFor(folder);
    }

    public void AddFavorites(IReadOnlyList<string> paths)
    {
        var added = _favorites.Add(paths);
        var there = added.Count == 0 ? paths.Select(p => FavoritesStore.Find(Cfg, p)).OfType<FavoriteFile>().ToList() : [];
        if (added.Count + there.Count > 0 && !Cfg.FavoritesVisible) ToggleFavorites();
        if (there.Count > 0) _favorites.Show(there[0]);
        SetStatus(added.Count switch
        {
            0 when there.Count == 1 => FavoritesStore.AlreadyThere(there[0]),
            0 => paths.Any(File.Exists) ? L.T("Te pliki już są w ulubionych") : L.T("Do ulubionych można dodać tylko pliki"),
            1 => L.T($"Dodano do ulubionych: {Path.GetFileName(added[0])}"),
            _ => L.T($"Dodano do ulubionych: {Fmt.Count(added.Count)}"),
        });
    }

    public async void RemoveFavorite(string path)
    {
        if (await _favorites.Remove(path)) SetStatus(L.T($"Usunięto z ulubionych: {Path.GetFileName(path)}"));
    }

    /// <summary>Otwiera folder pliku w aktywnym panelu i zaznacza plik.</summary>
    /// <summary>
    /// Pokazuje plik albo folder w aktywnym panelu Explorer3000 (z okien synchronizacji, raportu i historii),
    /// zamiast w innym menedżerze plików. Element, którego już nie ma: sam folder nadrzędny.
    /// </summary>
    public static void Reveal(string path)
    {
        if ((Avalonia.Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow is not MainWindow mw)
            return;
        mw.BringToFront();
        mw.ShowFileInActivePane(path.Length > 1 ? path.TrimEnd('/') : path);
    }

    /// <summary>Folder pierwszego innego widocznego panelu tego samego obszaru (cel „do drugiego panelu”) albo null.</summary>
    public static string? OtherPaneFolder(FilePane pane)
    {
        if ((Avalonia.Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow is not MainWindow mw
            || mw.ViewOf(pane) is not { } view)
            return null;
        // Ostatnio aktywny inny panel (D9), a gdy go nie ma - pierwszy inny widoczny.
        var candidates = view.Panes.Where(p => p != pane && p.IsVisible && !p.IsPlace).ToList();
        var chosen = view.Previous is { } prev && candidates.Contains(prev) ? prev : candidates.FirstOrDefault();
        return string.IsNullOrEmpty(chosen?.State.CurrentPath) ? null : chosen.State.CurrentPath;
    }

    /// <summary>Pojedynczy element tego samego rodzaju zaznaczony w innym panelu tego samego obszaru (dla „Porównaj z…”) albo null.</summary>
    public static string? OtherPaneSelection(FilePane pane, bool directory)
    {
        if ((Avalonia.Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow is not MainWindow mw
            || mw.ViewOf(pane) is not { } view)
            return null;
        return view.Panes
            .Where(p => p != pane && !p.IsPlace && !p.IsRemote && p.IsVisible)
            .Select(p => p.SingleSelected)
            .FirstOrDefault(i => i != null && i.IsDirectory == directory)?.FullPath;
    }

    /// <summary>Przycisk analizy zajętości: wpisana ścieżka z podpowiedziami, foldery paneli, dyski.</summary>
    void ShowDiskUsagePicker()
    {
        var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        void Analyze(string path)
        {
            flyout.Hide();
            DiskUsageWindow.ShowFor(path);
        }
        Control Row(string text, string? detail, string path, double? usage = null, Action? click = null, string? tip = null)
        {
            var line = new DockPanel();
            if (detail != null)
            {
                var d = Look.Text(detail, 11, muted: true);
                d.Margin = new Thickness(12, 0, 0, 0);
                DockPanel.SetDock(d, Dock.Right);
                line.Children.Add(d);
            }
            line.Children.Add(Steady.Line(new TextBlock { Text = text }));
            var content = new StackPanel();
            content.Children.Add(line);
            if (usage is double u) content.Children.Add(new ProgressBar { Value = u * 100, Height = 3, MinHeight = 3, Margin = new Thickness(0, 3, 0, 0) });
            var b = new Border { Child = content, Padding = new Thickness(8, 5), CornerRadius = new CornerRadius(4), Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand) };
            ToolTip.SetTip(b, tip ?? path);
            b.PointerEntered += (_, _) => b.Background = Look.Hover;
            b.PointerExited += (_, _) => b.Background = Brushes.Transparent;
            Look.OnClick(b, click ?? (() => Analyze(path)));
            return b;
        }
        TextBlock Header(string text)
        {
            var t = Look.Text(text, 12, bold: true, muted: true);
            t.Margin = new Thickness(8, 10, 0, 3);
            return t;
        }

        // Miejsca do wyboru albo, w trakcie pisania, pasujące foldery: na zmianę w tej samej liście stałej wysokości.
        var body = new StackPanel { Width = 408 };
        var hints = new StackPanel { Width = 408 };
        static ScrollViewer List(StackPanel rows) => new() { Content = rows, Height = 400, Margin = new Thickness(0, 4, 0, 0) };
        ScrollViewer places = List(body), matching = List(hints);
        var lists = new Variants(places, matching);
        var box = new TextBox { PlaceholderText = L.T("/ścieżka/do/folderu") };
        var help = Steady.Line(Look.Text("", 12, muted: true));
        help.Margin = new Thickness(8, 4, 8, 0);
        void Help(string? problem = null)
        {
            help.Text = problem ?? L.T("Enter analizuje wpisany folder. Możesz też wybrać z listy.");
            help.Foreground = problem == null ? Look.Muted : Look.Warning;
        }
        Help();
        box.TextChanged += (_, _) =>
        {
            Help();
            // układ: lista pasujących folderów przewija się w miejscu stałej wysokości
            hints.Children.Clear();
            var text = (box.Text ?? "").Trim().Trim('"');
            matching.Offset = default;
            lists.Show(text.Length < 2 ? places : matching);
            if (text.Length < 2) return;
            try
            {
                string? dir = text.EndsWith('/') ? text : Path.GetDirectoryName(text);
                string prefix = text.EndsWith('/') ? "" : Path.GetFileName(text);
                if (dir != null && Directory.Exists(dir))
                    foreach (var d in Directory.EnumerateDirectories(dir, prefix + "*", new EnumerationOptions { IgnoreInaccessible = true }).Take(200).Order(StringComparer.CurrentCultureIgnoreCase).Take(20))
                        hints.Children.Add(Row(PathUtil.DisplayName(d), null, d)); // sama nazwa: początek ścieżki stoi w polu, całość w dymku
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { } // niżej: brak pasujących
            if (hints.Children.Count == 0 && !Directory.Exists(text)) Help(L.T("Nie ma folderu, który tak się zaczyna. Popraw ścieżkę."));
        };
        box.KeyDown += (_, ev) =>
        {
            if (ev.Key != Key.Enter) return;
            ev.Handled = true;
            var p = (box.Text ?? "").Trim().Trim('"');
            if (Directory.Exists(p)) Analyze(p);
            else Help(L.T("Nie ma takiego folderu. Popraw ścieżkę albo wybierz z listy."));
        };

        var view = CurrentView;
        var panes = new List<FilePane>();
        if (view?.Active is { } act) panes.Add(act);
        if (view != null) panes.AddRange(view.Panes.Where(p => p != view.Active));
        var seen = new HashSet<string>(PathUtil.Comparer);
        var open = panes.Where(p => !p.IsThisPc && FolderProbe.Exists(p.State.CurrentPath) && seen.Add(p.State.CurrentPath)).ToList();
        if (open.Count > 0)
        {
            body.Children.Add(Header(L.T("Otwarte w panelach")));
            foreach (var p in open.Take(9))
                body.Children.Add(Row(PathUtil.DisplayName(p.State.CurrentPath), p == view?.Active ? L.T("aktywny panel") : null, p.State.CurrentPath));
        }
        // Duplikaty: okno szukania kopii, startuje z folderem aktywnego panelu (więcej folderów dodaje się w oknie).
        body.Children.Add(Header(L.T("Duplikaty")));
        var dupFolder = view?.Active is { IsThisPc: false, IsRemote: false } activePane && FolderProbe.Exists(activePane.State.CurrentPath) ? activePane.State.CurrentPath : null;
        body.Children.Add(Row(dupFolder != null ? L.T($"Znajdź duplikaty w „{PathUtil.DisplayName(dupFolder)}”…") : L.T("Znajdź duplikaty…"), null, dupFolder ?? "", click: () =>
        {
            flyout.Hide();
            if (dupFolder != null) DuplicatesWindow.ShowFor(dupFolder);
            else DuplicatesWindow.ShowFor();
        }, tip: L.T("Pliki o identycznej treści i ile miejsca zajmują")));
        // Dyski na końcu, bo dochodzą po chwili: pytanie o zajętość zawieszonego dysku zatrzymałoby okno.
        body.Children.Add(Header(L.T("Dyski")));
        var loading = Steady.Line(Look.Text(L.T("Wczytywanie…"), muted: true));
        loading.Margin = new Thickness(8, 5);
        body.Children.Add(loading);
        _ = FillDisks();
        async Task FillDisks()
        {
            var mounts = (await Task.Run(Mounts.List)).Where(m => m.Total > 0 && !m.Network && !m.Cloud).ToList();
            if (mounts.Count == 0)
            {
                loading.Text = L.T("Nie udało się odczytać dysków. Wpisz ścieżkę u góry.");
                return;
            }
            body.Children.Remove(loading); // układ: ostatnia rzecz na liście, pod nią nic nie ma, a dyski wchodzą na jej miejsce
            foreach (var m in mounts)
                body.Children.Add(Row(m.Name.Contains($"({m.Root})") ? m.Name : $"{m.Name} ({m.Root})", L.T($"{Fmt.Size(m.Total - m.Free)} z {Fmt.Size(m.Total)}"), m.Root, 1.0 - (double)m.Free / m.Total));
        }
        var content = new StackPanel { Width = 420 }; // mieści się w dymku (456 z odstępami), bez poziomego paska
        content.Children.Add(Header(L.T("Analizuj zajętość folderu")));
        content.Children.Add(box);
        content.Children.Add(help);
        content.Children.Add(lists);
        flyout.Content = content;
        flyout.Opened += (_, _) => box.Focus();
        flyout.ShowAt(_diskUsageButton);
    }

    static bool Comparable(FilePane p) => !p.IsThisPc && p.IsVisible && FolderProbe.Exists(p.State.CurrentPath);

    static void ComparePanes(WorkspaceView view, FilePane a, FilePane b)
    {
        var (l, r) = view.Panes.IndexOf(a) <= view.Panes.IndexOf(b) ? (a, b) : (b, a);
        FolderCompareWindow.Open(l.State.CurrentPath, r.State.CurrentPath);
    }

    /// <summary>
    /// Przycisk ⇄: dwa panele - od razu; więcej - aktywny panel z panelem aktywnym tuż przed nim
    /// (klik w jeden panel, w drugi, potem ⇄). Bez poprzedniego panelu: miniatura układu do wyboru.
    /// </summary>
    void CompareOpenPanes()
    {
        var view = CurrentView;
        var panes = view?.Panes.Where(Comparable).ToList() ?? new();
        if (panes.Count < 2)
        {
            ShowToast(L.T("Do porównania potrzebne są dwa panele z otwartymi folderami."), L.T("Wybierz układ…"), () => _layoutButton.Flyout!.ShowAt(_layoutButton));
            return;
        }
        if (panes.Count == 2)
        {
            ComparePanes(view!, panes[0], panes[1]);
            return;
        }
        if (view!.Active is { } a && view.Previous is { } b && a != b && panes.Contains(a) && panes.Contains(b))
        {
            ComparePanes(view, a, b);
            return;
        }
        ShowComparePicker(view, view.Active);
    }

    /// <summary>Fokus w dymku: bez niego Esc trafiał do panelu pod spodem, a dymek zostawał i zjadał następne kliknięcie.</summary>
    static void FocusWhenOpened(Flyout flyout) => flyout.Opened += (_, _) =>
    {
        if (flyout.Content is not Control c || c.IsKeyboardFocusWithin) return;
        c.Focusable = true;
        c.Focus();
    };

    /// <summary>Miniatura układu paneli: kafelki z nazwami folderów, klik w dwa uruchamia porównanie.</summary>
    void ShowComparePicker(WorkspaceView view, FilePane? preselected)
    {
        var panes = view.Panes.Where(p => p.IsVisible && p.Bounds.Width > 0).ToList();
        if (panes.Count == 0) return;
        const double maxW = 340, maxH = 220;
        double rw = view.Root.Bounds.Width, rh = view.Root.Bounds.Height;
        double scale = Math.Min(maxW / Math.Max(1, rw), maxH / Math.Max(1, rh));
        var canvas = new Canvas { Width = rw * scale, Height = rh * scale };
        var hint = Steady.Line(new TextBlock { Margin = new Thickness(0, 0, 0, 8), FontSize = 12 });
        var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        FilePane? first = preselected != null && Comparable(preselected) ? preselected : null;
        var tiles = new Dictionary<FilePane, Border>();

        void Paint()
        {
            hint.Text = first == null ? L.T("Kliknij pierwszy panel do porównania") : L.T("Kliknij drugi panel, porównanie zacznie się od razu");
            foreach (var (p, t) in tiles) t.Background = p == first ? Look.AccentSoft : Look.Card;
        }

        foreach (var p in panes)
        {
            var pos = p.TranslatePoint(new Point(0, 0), view.Root) ?? new Point(0, 0);
            bool ok = Comparable(p);
            var tile = new Border
            {
                Width = Math.Max(20, p.Bounds.Width * scale - 4),
                Height = Math.Max(20, p.Bounds.Height * scale - 4),
                CornerRadius = new CornerRadius(4),
                BorderThickness = new Thickness(1),
                BorderBrush = Look.Stroke,
                Padding = new Thickness(4),
                Cursor = ok ? new Cursor(StandardCursorType.Hand) : Cursor.Default,
                Opacity = ok ? 1 : 0.4,
                Child = new TextBlock
                {
                    Text = p.IsThisPc ? L.T("Ten komputer") : p.IsTrash ? L.T("Kosz") : PathUtil.DisplayName(p.State.CurrentPath),
                    TextWrapping = TextWrapping.Wrap,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    FontSize = 11,
                    FontWeight = p == view.Active ? FontWeight.SemiBold : FontWeight.Normal,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextAlignment = TextAlignment.Center,
                },
            };
            ToolTip.SetTip(tile, ok ? p.State.CurrentPath : L.T("Tu nie ma folderu, który da się porównać. Otwórz w tym panelu zwykły folder."));
            Canvas.SetLeft(tile, pos.X * scale + 2);
            Canvas.SetTop(tile, pos.Y * scale + 2);
            if (ok)
            {
                Look.OnClick(tile, () =>
                {
                    if (first == null || first == p)
                    {
                        first = first == p ? null : p;
                        Paint();
                        return;
                    }
                    flyout.Hide();
                    ComparePanes(view, first, p);
                });
            }
            tiles[p] = tile;
            canvas.Children.Add(tile);
        }
        Paint();
        canvas.HorizontalAlignment = HorizontalAlignment.Center;
        var body = new StackPanel { Margin = new Thickness(4), Width = maxW };
        body.Children.Add(hint);
        body.Children.Add(canvas);
        flyout.Content = body;
        FocusWhenOpened(flyout);
        flyout.ShowAt(_compareMenuButton);
    }

    public void ShowFileInActivePane(string file)
    {
        string? dir, name;
        if (RemotePath.IsRemote(file))
        {
            // Folder na serwerze (z panelu synchronizacji): ukośnik na końcu = sam folder, bez zaznaczania.
            bool folder = file.EndsWith('/');
            var trimmed = folder ? file.TrimEnd('/') : file;
            dir = folder ? trimmed : RemotePath.Parent(trimmed);
            name = folder ? null : RemotePath.Name(trimmed);
        }
        else
        {
            dir = Path.GetDirectoryName(file);
            name = Path.GetFileName(file);
            if (dir == null || !Directory.Exists(dir)) return;
        }
        if (dir == null) return;
        var pane = CurrentView?.Active ?? CurrentView?.Panes.FirstOrDefault();
        if (pane == null) return;
        pane.NavigateTo(dir, selectName: name);
        pane.FocusList();
    }

    // =====================================================================
    // Układy
    // =====================================================================

    static Control Thumb(LayoutTemplate t, double width, double height, bool highlighted)
    {
        var grid = new Grid { Width = width, Height = height };
        for (int c = 0; c < t.RowsPerColumn.Length; c++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            var col = new Grid();
            Grid.SetColumn(col, c);
            for (int r = 0; r < t.RowsPerColumn[c]; r++)
            {
                col.RowDefinitions.Add(new RowDefinition(1, GridUnitType.Star));
                var cell = new Border { CornerRadius = new CornerRadius(1.5), Margin = new Thickness(1), Background = highlighted ? Look.Accent : Look.Muted };
                Grid.SetRow(cell, r);
                col.Children.Add(cell);
            }
            grid.Children.Add(col);
        }
        return grid;
    }

    void UpdateLayoutButton()
    {
        var t = LayoutTemplates.Get(CurrentWorkspace.Template);
        _layoutButton.Content = Thumb(t, 24, 16, true); // układ: miniatura każdego układu ma 24×16
        Keys.SetTip(_layoutButton, () => LayoutTip(t.DisplayName));
    }

    Control BuildLayoutPicker(Flyout flyout)
    {
        var current = CurrentWorkspace.Template;
        var grid = new UniformGrid { Columns = 4 };
        foreach (var t in LayoutTemplates.All)
        {
            bool active = t.Id == current;
            var stack = new StackPanel();
            stack.Children.Add(Thumb(t, 60, 38, active));
            stack.Children.Add(new TextBlock { Text = t.DisplayName, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 5, 0, 0) });
            var b = new Button
            {
                Content = stack,
                Margin = new Thickness(3),
                Padding = active ? new Thickness(7, 7, 7, 5) : new Thickness(8, 8, 8, 6), // z grubszą ramką kafelek ma tę samą wielkość
                HorizontalAlignment = HorizontalAlignment.Stretch,
                BorderThickness = new Thickness(active ? 2 : 1),
                BorderBrush = active ? Look.AccentText : Look.Stroke,
            };
            var id = t.Id;
            b.Click += (_, _) =>
            {
                flyout.Hide();
                ApplyTemplate(id);
            };
            grid.Children.Add(b);
        }
        var reset = new Button
        {
            Content = L.T("Przywróć domyślne rozmiary paneli"),
            Margin = new Thickness(3, 6, 3, 6),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        ToolTip.SetTip(reset, L.T("Równe kolumny i wiersze w bieżącym układzie"));
        reset.Click += (_, _) =>
        {
            flyout.Hide();
            ResetLayoutSizes();
        };
        var panel = new StackPanel();
        panel.Children.Add(grid);
        panel.Children.Add(reset);
        if (Keys.Map.First(Cmd.LayoutPrevious) is { } previous && Keys.Map.First(Cmd.LayoutNext) is { } next)
            panel.Children.Add(Look.Text(L.T($"{previous.Label} i {next.Label} przełączają układy po kolei"), 11, muted: true));
        return panel;
    }

    void ResetLayoutSizes()
    {
        var ws = CurrentWorkspace;
        int activeIndex = CurrentView is { Active: { } a } v ? Math.Max(0, v.Panes.IndexOf(a)) : 0;
        ws.ColumnSizes.Clear();
        ws.RowSizes.Clear();
        RebuildView(ws);
        if (CurrentView is { } view && view.Panes.Count > 0)
            SetActivePane(view, view.Panes[Math.Min(activeIndex, view.Panes.Count - 1)]);
        ScheduleSave();
        SetStatus(L.T("Przywrócono domyślne rozmiary paneli"));
    }

    void ApplyTemplate(string id)
    {
        var ws = CurrentWorkspace;
        if (ws.Template == id) return;
        int activeIndex = 0;
        if (CurrentView is { Active: { } a } old) activeIndex = Math.Max(0, old.Panes.IndexOf(a));
        ws.Template = id;
        ws.ColumnSizes.Clear();
        ws.RowSizes.Clear();
        RebuildView(ws);
        if (CurrentView is { } view && view.Panes.Count > 0)
        {
            var pane = view.Panes[Math.Min(activeIndex, view.Panes.Count - 1)];
            SetActivePane(view, pane);
            Dispatcher.UIThread.Post(pane.FocusList, DispatcherPriority.Input);
        }
        ScheduleSave();
        SetStatus(L.T($"Układ: {LayoutTemplates.Get(id).DisplayName}"));
    }

    // =====================================================================
    // Ustawienia
    // =====================================================================

    void ShowSettings()
    {
        var cm = new ContextMenu();
        MenuItem Add(ItemsControl parent, string header, Action action, bool? isChecked = null, string? command = null)
        {
            var mi = new MenuItem { Header = header };
            if (command != null) mi.InputGesture = Keys.Gesture(command);
            if (isChecked is bool c)
            {
                mi.ToggleType = MenuItemToggleType.CheckBox;
                mi.IsChecked = c;
            }
            mi.Click += (_, _) => action();
            parent.Items.Add(mi);
            return mi;
        }

        // Baza hostów na górze i pogrubiona (jak w menu „Hosty”): hasło główne i kopie zapasowe nie mogą umknąć.
        Add(cm, HostsVaultUi.MenuHeader, () => _ = HostsVaultUi.ShowAsync(this)).FontWeight = FontWeight.SemiBold; // układ: menu powstaje od nowa przy każdym otwarciu
        cm.Items.Add(new Separator());

        // Motyw, język, integracja z pulpitem, okna otwierania i zapisu, okno postępu, własne akcje: jedno okno.
        Add(cm, L.T("Ustawienia programu…"), ShowProgramSettings);
        Add(cm, L.T("Skróty klawiszowe…"), () => RunCommand(Cmd.Shortcuts), command: Cmd.Shortcuts);
        Add(cm, L.T("Paleta poleceń"), ShowPalette, command: Cmd.Palette);
        Add(cm, L.T("Kreator pierwszego uruchomienia…"), () => _ = ShowFirstRunAsync(firstRun: false));
        Add(cm, L.T("Polecane programy…"), () => new RecommendedWindow().ShowDialog(this));

        // Dotyczy tylko kolumn widoku analityka: bez tego zdania „analiza” brzmi jak analiza zajętości dysku.
        var analysis = new MenuItem { Header = L.T("Widok analityka: co liczyć samo") };
        analysis.Items.Add(new MenuItem { Header = L.T("Sumy kontrolne, podpisy i entropia. Pozostałe pliki policzysz klawiszem F9."), IsEnabled = false });
        Add(analysis, L.T($"Tylko pliki do {Cfg.AnalystMaxFileSizeMb} MB…"), async () =>
        {
            var value = await Dialogs.Input(this, L.T("Widok analityka"), L.T("Największy plik liczony samoczynnie, w MB. Większe policzysz klawiszem F9:"), Cfg.AnalystMaxFileSizeMb.ToString(),
                ok: L.T("Zapisz"), check: text => Megabytes(text) == null ? L.T("Wpisz liczbę od 1 do 100000.") : null);
            if (value == null || Megabytes(value) is not { } mb) return;
            Cfg.AnalystMaxFileSizeMb = mb;
            ScheduleSave();
            SetStatus(L.T($"Widok analityka liczy samoczynnie pliki do {mb} MB"));

            static int? Megabytes(string text) => int.TryParse(text.Trim(), out var mb) && mb is >= 1 and <= 100_000 ? mb : null;
        });
        Add(analysis, L.T("Także na dyskach sieciowych (pobiera całe pliki przez sieć)"), () =>
        {
            Cfg.AnalystAutoOnNetwork = !Cfg.AnalystAutoOnNetwork;
            ScheduleSave();
            SetStatus(Cfg.AnalystAutoOnNetwork ? L.T("Widok analityka liczy też pliki na dyskach sieciowych") : L.T("Widok analityka nie liczy sam plików na dyskach sieciowych"));
        }, Cfg.AnalystAutoOnNetwork);
        Add(analysis, L.T("Także na dyskach USB, kartach i płytach (czyta całe pliki)"), () =>
        {
            Cfg.AnalystAutoOnRemovable = !Cfg.AnalystAutoOnRemovable;
            ScheduleSave();
            SetStatus(Cfg.AnalystAutoOnRemovable ? L.T("Widok analityka liczy też pliki na dyskach USB, kartach i płytach") : L.T("Widok analityka nie liczy sam plików na dyskach USB, kartach i płytach"));
        }, Cfg.AnalystAutoOnRemovable);
        cm.Items.Add(analysis);
        cm.Items.Add(BuildUpdatesMenu());

        cm.Items.Add(new Separator());
        Add(cm, L.T("Otwórz folder konfiguracji"), OpenConfigFolder);
        Add(cm, L.T("Zgłoś błąd…"), () => new BugReportWindow().Show(this));
        Add(cm, L.T("Pomoc - jak korzystać…"), () => new HelpWindow().Show(this));
        OpenUnder(cm, _settingsButton);
    }

    async Task ToggleDefaultFileManager()
    {
        bool enable = !DefaultFileManager.IsEnabled;
        if (enable && !await Dialogs.Confirm(this, L.T("Domyślny menedżer plików"),
                (Hotkey.IsSupported
                    ? L.T("Foldery otwierane z pulpitu, menu i innych programów oraz Super+E będą otwierać się w Explorer3000.")
                    : L.T("Foldery otwierane z pulpitu, menu i innych programów będą otwierać się w Explorer3000.")) + "\n\n" +
                L.T("Wyłączysz to tutaj albo poleceniem: explorer3000 --przywroc-menedzer\n\nWłączyć?"), L.T("Włącz"), L.T("Anuluj")))
            return;
        if (SetDefaultFileManager(enable)) TrySetHotkey(enable);
    }

    /// <summary>Domyślny menedżer plików (xdg-mime), bez pytania. Wspólne dla menu i okna powitalnego; Super+E osobno.</summary>
    bool SetDefaultFileManager(bool enable)
    {
        try
        {
            if (!enable)
            {
                DefaultFileManager.Disable(Cfg);
                SetStatus(L.T("Przywrócono poprzedni menedżer plików"));
            }
            else
            {
                DefaultFileManager.Enable(Cfg);
                SetStatus(L.T("Explorer3000 jest teraz domyślnym menedżerem plików"));
            }
            UpdateFileManagerBus(enable);
            ScheduleSave();
            return true;
        }
        catch (Exception ex)
        {
            App.Ops.Warn(L.T($"Nie udało się zmienić domyślnego menedżera plików:\n{ex.Message}"));
            return false;
        }
    }
}
