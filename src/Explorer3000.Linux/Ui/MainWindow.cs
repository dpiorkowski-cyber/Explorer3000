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
    readonly TextBlock _sortButtonText = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    readonly Button _topmostButton = new() { Padding = new Thickness(8, 3), Margin = new Thickness(0, 0, 6, 0) };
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
    readonly TextBlock _status = Look.Text(L.T("Gotowe"), 12, muted: true);
    readonly TextBlock _info = Look.Text("", 12, muted: true);
    readonly Border _toast;
    readonly TextBlock _toastText = new() { VerticalAlignment = VerticalAlignment.Center };
    readonly Button _toastButton = new() { Margin = new Thickness(14, 0, 0, 0), Padding = new Thickness(12, 4) };
    Action? _toastAction;
    readonly Border _prompt;
    readonly TextBlock _promptText = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 560 };
    readonly StackPanel _promptButtons = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 0, 0, 0), Spacing = 6 };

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
        ToolTip.SetTip(sidebarToggle, L.T("Pokaż / ukryj pasek boczny (Ctrl+B)"));
        sidebarToggle.Click += (_, _) => ToggleSidebar();
        ToolTip.SetTip(_settingsButton, L.T("Ustawienia"));
        _settingsButton.Click += (_, _) => ShowSettings();
        ToolTip.SetTip(_layoutButton, L.T("Układ paneli (Ctrl+Shift+← / →)"));
        ToolTip.SetTip(_favoritesButton, L.T("Pokaż / ukryj ulubione i synchronizację (Ctrl+Shift+B)"));
        _favoritesButton.Click += (_, _) => ToggleFavorites();
        ToolTip.SetTip(_sortButton, L.T("Domyślne sortowanie folderów (foldery posortowane ręcznie nagłówkiem zachowują swoje)"));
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
        // Zakładki obszarów: bez paska przewijania (nachodził na zakładki); przy nadmiarze strzałki po bokach i kółko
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
        // Zmiana szerokości przez pojawienie się / zniknięcie strzałki to nie zmiana okna: bez powrotu do aktywnej
        // zakładki (inaczej strzałki nie dawały przewinąć do końca - pasek wracał do aktywnego obszaru).
        _tabsScroll.SizeChanged += (_, _) =>
        {
            if (_arrowsToggled) _arrowsToggled = false;
            else ShowActiveTab();
        };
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
        _topmostButton.Click += (_, _) =>
        {
            Cfg.AlwaysOnTop = !Cfg.AlwaysOnTop;
            ApplyTopmost();
            ScheduleSave();
        };
        ApplyTopmost();
        // Nazwa programu wyśrodkowana względem okna, jak tytuł w wersji Windows (systemowego paska tytułu na Linuksie
        // nie zmieniamy - rysuje go menedżer okien). Osobna warstwa nad paskiem, bez łapania kliknięć; chowa się,
        // gdy weszłaby na zakładki obszarów albo ikony.
        var title = new TextBlock
        {
            Text = "Explorer3000", FontWeight = FontWeight.Bold, FontSize = 14, Foreground = Look.Accent,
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
        var tabsScroll = tabsRow;
        topBar.Children.Add(tabsRow);
        var topArea = new Grid();
        topArea.Children.Add(topBar);
        topArea.Children.Add(title);
        topArea.LayoutUpdated += (_, _) =>
        {
            // Wolne miejsce: od prawego brzegu zakładek do najbardziej lewej ikony po prawej.
            double width = topArea.Bounds.Width;
            if (width <= 0 || title.Bounds.Width <= 0) return;
            double left = tabsScroll.TranslatePoint(new Point(tabsScroll.Bounds.Width, 0), topArea)?.X ?? 0;
            double right = _diskUsageButton.TranslatePoint(new Point(0, 0), topArea)?.X ?? width;
            double half = title.Bounds.Width / 2 + 12;
            bool fits = width / 2 - half >= left && width / 2 + half <= right;
            if (title.Opacity != (fits ? 1 : 0)) title.Opacity = fits ? 1 : 0;
        };

        // ---------------- pasek stanu
        var statusBar = new DockPanel { Margin = new Thickness(12, 3, 12, 7) };
        DockPanel.SetDock(_info, Dock.Right);
        statusBar.Children.Add(_info);
        statusBar.Children.Add(_status);

        // ---------------- środek: pasek boczny | panele
        _sidebar = new Sidebar(Cfg);
        _sidebar.NavigateRequested += NavigateActivePane;
        FilePane.MountSmb = _sidebar.MountTypedAsync;
        _sidebar.OpenInNewWorkspaceRequested += OpenInNewWorkspace;
        _sidebar.ConfigChanged += ScheduleSave;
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
            Cfg.SidebarWidth = Math.Clamp(_sidebarColumn.ActualWidth, 150, 600);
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

        _toastButton.Click += (_, _) =>
        {
            var a = _toastAction;
            HideToast();
            a?.Invoke();
        };
        var toastContent = new StackPanel { Orientation = Orientation.Horizontal };
        toastContent.Children.Add(_toastText);
        toastContent.Children.Add(_toastButton);
        _toast = new Border
        {
            IsVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 18),
            Padding = new Thickness(16, 8),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            BorderBrush = Look.Accent,
            Child = toastContent,
        };
        _toast.Bind(Border.BackgroundProperty, this.GetResourceObservable("SystemControlBackgroundAltHighBrush"));
        Grid.SetColumnSpan(_toast, 7);
        center.Children.Add(_toast);

        // Karty postępu długich operacji z serwerem (z przyciskiem „Przerwij”), prawy dolny róg.
        Grid.SetColumnSpan(_progressHost, 7);
        center.Children.Add(_progressHost);

        // Pasek pytania (np. dostępna aktualizacja) - jak PromptBar w wersji WPF.
        var promptContent = new StackPanel { Orientation = Orientation.Horizontal };
        promptContent.Children.Add(_promptText);
        promptContent.Children.Add(_promptButtons);
        _prompt = new Border
        {
            IsVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 8, 0, 0),
            Padding = new Thickness(16, 8),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            BorderBrush = Look.Accent,
            Child = promptContent,
        };
        _prompt.Bind(Border.BackgroundProperty, this.GetResourceObservable("SystemControlBackgroundAltHighBrush"));
        Grid.SetColumnSpan(_prompt, 7);
        center.Children.Add(_prompt);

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
        Content = layers;
        // Okno administratora nie wczytuje plików użytkownika, których nie potrzebuje.
        if (!AdminMode.Active)
        {
            _background.Dim = Cfg.BackgroundDim;
            _background.Tiled = Cfg.BackgroundTiled;
            _ = _background.ShowAsync(Cfg.BackgroundPicture);
        }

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
        _toastTimer.Tick += (_, _) => HideToast();
        _mountTimer.Tick += (_, _) => _sidebar.RefreshMounts(); // podłączony / odłączony pendrive
        _mountTimer.Start();
        StaleWatch.Start(); // „kopia nieaktualna” - raz na proces

        AddHandler(KeyDownEvent, Window_KeyDown, RoutingStrategies.Tunnel);
        Closing += (_, e) =>
        {
            if (TryHideInsteadOfClose(e) || AskBeforeInterrupting(e) || TryInstallOnClose(e))
            {
                e.Cancel = true;
                return;
            }
            OnClosingSave();
            StopBackgroundServices();
            StartPendingRestart();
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

    public void SetStatus(string text) => _status.Text = text;

    public void ScheduleSave()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    public void ShowToast(string text, string? actionText, Action? action)
    {
        _toastText.Text = text;
        _toastAction = action;
        _toastButton.Content = actionText;
        _toastButton.IsVisible = action != null;
        _toast.IsVisible = true;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    /// <summary>Pytanie z kilkoma przyciskami u góry okna; znika po wybraniu odpowiedzi.</summary>
    /// <summary>
    /// Pasek pytania u góry okna. <paramref name="emphasis"/> (np. nowa wersja programu): większy, gruba fioletowa
    /// ramka, cień i pierwszy przycisk wyróżniony - żeby nie przeoczyć.
    /// </summary>
    public void ShowPrompt(string text, (string Label, Action Action)[] buttons, bool emphasis = false)
    {
        _promptText.Text = text;
        _promptText.FontSize = emphasis ? 15 : 14;
        _promptText.FontWeight = emphasis ? FontWeight.SemiBold : FontWeight.Normal;
        _promptText.MaxWidth = emphasis ? 640 : 560;
        _prompt.Padding = emphasis ? new Thickness(20, 14) : new Thickness(16, 8);
        _prompt.BorderThickness = new Thickness(emphasis ? 2.5 : 1);
        _prompt.BorderBrush = emphasis ? Look.Prompt : Look.Accent;
        _prompt.BoxShadow = emphasis ? new BoxShadows(new BoxShadow { Blur = 22, Color = Look.PromptGlow }) : default;
        _promptButtons.Children.Clear();
        bool first = true;
        foreach (var (label, action) in buttons)
        {
            var b = new Button { Content = label, Padding = emphasis ? new Thickness(16, 7) : new Thickness(12, 4) };
            if (emphasis && first)
            {
                b.Background = Look.Prompt;
                b.Foreground = Look.OnPrompt;
                b.FontWeight = FontWeight.SemiBold;
            }
            first = false;
            b.Click += (_, _) =>
            {
                _prompt.IsVisible = false;
                action();
            };
            _promptButtons.Children.Add(b);
        }
        _prompt.IsVisible = true;
    }

    readonly StackPanel _progressHost = new() { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 18, 18) };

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
        _toast.IsVisible = false;
        _toastAction = null;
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

    void UpdateSortButton() => _sortButtonText.Text = SortPrefs.ShortLabel(Cfg);

    void ApplyTopmost()
    {
        Topmost = Cfg.AlwaysOnTop;
        // Otwarte okna programu idą razem z głównym, inaczej panel synchronizacji czy historia byłyby pod nim.
        if (Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime life)
            foreach (var w in life.Windows)
                if (!ReferenceEquals(w, this)) w.Topmost = Cfg.AlwaysOnTop;
        _topmostButton.Content = Look.Symbol(Cfg.AlwaysOnTop ? Look.Sym.PinOff : Look.Sym.Pin);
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
        void Toggle(string header, string? gesture, bool on, Action click)
        {
            var mi = new MenuItem { Header = header, ToggleType = MenuItemToggleType.CheckBox, IsChecked = on };
            if (gesture != null) mi.InputGesture = KeyGesture.Parse(gesture);
            mi.Click += (_, _) => click();
            cm.Items.Add(mi);
        }
        Toggle(L.T("Pokaż ukryte pliki i foldery"), "Ctrl+H", Cfg.ShowHidden, ToggleHidden);
        Toggle(L.T("Pokaż rozszerzenia nazw plików"), null, Cfg.ShowExtensions, ToggleExtensions);
        Toggle(L.T("Okienko podglądu"), "Alt+P", Cfg.PreviewVisible, TogglePreview);
        Toggle(L.T("Rozmiary folderów"), null, Cfg.ShowFolderSizes, ToggleFolderSizes);
        cm.Open(_viewButton);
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
            Header = own == 0 ? L.T("Żaden folder nie ma własnego sortowania") : L.T($"Zapomnij własne sortowanie folderów ({own})"),
            IsEnabled = own > 0,
        };
        ToolTip.SetTip(forget, L.T("Foldery posortowane kliknięciem w nagłówek wrócą do domyślnego sortowania"));
        forget.Click += (_, _) =>
        {
            Cfg.FolderSorts.Clear();
            OnSortPrefsChanged(null);
            SetStatus(L.T("Wszystkie foldery sortują się domyślnie"));
        };
        cm.Items.Add(forget);
        cm.Open(_sortButton);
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

    void Window_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers == KeyModifiers.Alt && e.Key == Key.P)
        {
            TogglePreview();
            e.Handled = true;
            return;
        }
        // „Odśwież (F5), żeby spróbować jeszcze raz” - także wtedy, gdy zamiast listy jest ten komunikat.
        if (e.KeyModifiers == KeyModifiers.None && e.Key == Key.F5 && CurrentView?.Active is { ShowsError: true } failed)
        {
            failed.Retry();
            e.Handled = true;
            return;
        }
        if ((e.KeyModifiers & KeyModifiers.Control) == 0) return;
        bool shift = (e.KeyModifiers & KeyModifiers.Shift) != 0;
        bool inText = FocusManager?.GetFocusedElement() is TextBox;
        int n = Cfg.Workspaces.Count;

        if (shift && !inText && e.Key is Key.Left or Key.Right)
        {
            int i = LayoutTemplates.IndexOf(CurrentWorkspace.Template);
            int count = LayoutTemplates.All.Length;
            ApplyTemplate(LayoutTemplates.All[((i + (e.Key == Key.Right ? 1 : -1)) % count + count) % count].Id);
        }
        else if (e.Key == Key.B && !shift && !inText) ToggleSidebar();
        else if (e.Key == Key.B && shift && !inText) ToggleFavorites();
        else if (e.Key == Key.Z && !shift && !inText) App.Ops.Undo();
        else if ((e.Key == Key.Y && !shift || e.Key == Key.Z && shift) && !inText) App.Ops.Redo();
        else if (e.Key == Key.H && !shift && !inText) ToggleHidden();
        else if (e.Key == Key.A && shift && !inText && (CurrentView?.Active ?? CurrentView?.Panes.FirstOrDefault()) is { } analystPane) analystPane.ToggleAnalystView();
        else if (e.Key == Key.Tab) SwitchWorkspace(((Cfg.ActiveWorkspace + (shift ? -1 : 1)) % n + n) % n);
        else if (e.Key >= Key.D1 && e.Key <= Key.D9 && !inText)
        {
            int i = e.Key - Key.D1;
            if (i < n) SwitchWorkspace(i);
        }
        else return;
        e.Handled = true;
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
            _workspaceHost.Children.Remove(old.Root);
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
        _workspaceHost.Children.Remove(view.Root);
        foreach (var p in view.AllPanes.Values) p.Shutdown();
    }

    // =====================================================================
    // Zakładki
    // =====================================================================

    void RebuildTabs()
    {
        _tabs.Children.Clear();
        for (int i = 0; i < Cfg.Workspaces.Count; i++) _tabs.Children.Add(CreateTab(i));
        // Aktywny obszar zawsze widoczny (po ułożeniu nowych zakładek).
        Dispatcher.UIThread.Post(ShowActiveTab, DispatcherPriority.Loaded);
    }

    ScrollViewer _tabsScroll = null!;
    Button _tabsLeft = null!, _tabsRight = null!;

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
        b.Click += (_, _) => ScrollTabsBy(direction * _tabsScroll.Viewport.Width * 0.7);
        return b;
    }

    void ScrollTabsBy(double dx)
    {
        double max = Math.Max(0, _tabsScroll.Extent.Width - _tabsScroll.Viewport.Width);
        _tabsScroll.Offset = new Vector(Math.Clamp(_tabsScroll.Offset.X + dx, 0, max), 0);
    }

    void UpdateTabArrows()
    {
        double max = _tabsScroll.Extent.Width - _tabsScroll.Viewport.Width;
        bool overflow = max > 1;
        bool left = overflow && _tabsScroll.Offset.X > 1, right = overflow && _tabsScroll.Offset.X < max - 1;
        if (left != _tabsLeft.IsVisible || right != _tabsRight.IsVisible) _arrowsToggled = true;
        _tabsLeft.IsVisible = left;
        _tabsRight.IsVisible = right;
    }

    bool _arrowsToggled;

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
            FontWeight = active ? FontWeight.SemiBold : FontWeight.Normal,
        };
        if (active) text.Foreground = Look.OnAccent;
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(text);
        if (ws.IsTemporary)
        {
            var close = new TextBlock { Text = "✕", Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = active ? Look.OnAccent : Look.Muted };
            var hit = new Border { Background = Brushes.Transparent, Child = close };
            hit.PointerPressed += (_, e) =>
            {
                e.Handled = true;
                CloseWorkspace(index);
            };
            content.Children.Add(hit);
        }
        var tab = new Border
        {
            Child = content,
            Padding = new Thickness(16, 6),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            BorderBrush = active ? Look.Accent : Look.Stroke,
            Background = active ? Look.Accent : Look.Card,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        ToolTip.SetTip(tab, L.T($"{ws.Name}  (Ctrl+{index + 1})\nDwuklik: zmień nazwę · Prawy klik: opcje"));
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
        void Add(string header, Action action, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }
        if (ws.IsTemporary)
        {
            Add(L.T("Zachowaj jako obszar"), () => _ = KeepTemporary(index));
            Add(L.T("Zamknij zakładkę"), () => CloseWorkspace(index));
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
        Add(L.T("Przesuń w lewo"), () => MoveWorkspace(index, index - 1), index > 0);
        Add(L.T("Przesuń w prawo"), () => MoveWorkspace(index, index + 1), index < Cfg.Workspaces.Count - 1);
        cm.Items.Add(new Separator());
        Add(L.T("Usuń obszar"), () => _ = DeleteWorkspace(index), Cfg.Workspaces.Count(w => !w.IsTemporary) > 1);
        cm.Open(anchor);
    }

    async Task AddWorkspace()
    {
        var name = await Dialogs.Input(this, L.T("Nowy obszar roboczy"), L.T("Nazwa obszaru:"), L.T($"Obszar Roboczy {Cfg.Workspaces.Count + 1}"));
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
        SetStatus(L.T("Foldery paneli zmienisz nawigując w nich, a potem prawy klik na zakładce → Ustaw obecne foldery jako domowe"));
    }

    async Task RenameWorkspace(int index)
    {
        var ws = Cfg.Workspaces[index];
        var name = await Dialogs.Input(this, L.T("Zmień nazwę obszaru"), L.T("Nazwa:"), ws.Name);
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
        if (!await Dialogs.Confirm(this, L.T("Usuń obszar"), L.T($"Usunąć obszar „{ws.Name}”?\n\nPliki nie zostaną usunięte, tylko zakładka."), L.T("Usuń"), L.T("Anuluj")))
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
            current != null && !KnownPaths.IsVirtualPlace(current) ? PathUtil.DisplayName(current) : L.T("Nowy obszar"));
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
    }

    void OpenInNewWorkspace(string path)
    {
        var ws = new Workspace { Name = PathUtil.DisplayName(path), Template = "1", Panes = new List<PaneState> { PaneState.At(path) } };
        ws.Normalize();
        Cfg.Workspaces.Add(ws);
        SwitchWorkspace(Cfg.Workspaces.Count - 1);
    }

    void NavigateActivePane(string path)
    {
        var view = CurrentView;
        var pane = view?.Active ?? view?.Panes.FirstOrDefault();
        if (pane == null) return;
        if (!pane.NavigateTo(path))
        {
            App.Ops.Warn(L.T($"Nie można otworzyć:\n{path}"));
            return;
        }
        pane.FocusList();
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
        _sidebarColumn.MinWidth = visible ? 150 : 0;
        _sidebarColumn.Width = visible ? new GridLength(Cfg.SidebarWidth) : new GridLength(0);
        _splitterColumn.Width = visible ? new GridLength(6) : new GridLength(0);
        _sidebar.IsVisible = visible;
        _splitter.IsVisible = visible;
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
            _previewHost.Content = _preview;
        }
        _previewColumn.MinWidth = visible ? 200 : 0;
        _previewColumn.Width = visible ? new GridLength(Math.Clamp(Cfg.PreviewWidth, 200, 900)) : new GridLength(0);
        _previewSplitterColumn.Width = visible ? new GridLength(6) : new GridLength(0);
        _previewHost.IsVisible = visible;
        _previewSplitter.IsVisible = visible;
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
        _favorites.IsVisible = visible;
        _favoritesSplitter.IsVisible = visible;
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
        if (added.Count > 0 && !Cfg.FavoritesVisible) ToggleFavorites();
        SetStatus(added.Count switch
        {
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
        Control Row(string text, string? detail, string path, double? usage = null, Action? click = null)
        {
            var line = new DockPanel();
            if (detail != null)
            {
                var d = Look.Text(detail, 11, muted: true);
                d.Margin = new Thickness(12, 0, 0, 0);
                DockPanel.SetDock(d, Dock.Right);
                line.Children.Add(d);
            }
            line.Children.Add(new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 300, HorizontalAlignment = HorizontalAlignment.Left });
            var content = new StackPanel();
            content.Children.Add(line);
            if (usage is double u) content.Children.Add(new ProgressBar { Value = u * 100, Height = 3, MinHeight = 3, Margin = new Thickness(0, 3, 0, 0) });
            var b = new Border { Child = content, Padding = new Thickness(8, 5), CornerRadius = new CornerRadius(4), Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand) };
            ToolTip.SetTip(b, path);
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

        var body = new StackPanel { Width = 420 }; // mieści się w dymku (456 z odstępami), bez poziomego paska
        var box = new TextBox { PlaceholderText = L.T("/ścieżka/do/folderu") };
        var hints = new StackPanel();
        box.TextChanged += (_, _) =>
        {
            hints.Children.Clear();
            var text = (box.Text ?? "").Trim().Trim('"');
            if (text.Length < 2) return;
            try
            {
                string? dir = text.EndsWith('/') ? text : Path.GetDirectoryName(text);
                string prefix = text.EndsWith('/') ? "" : Path.GetFileName(text);
                if (dir == null || !Directory.Exists(dir)) return;
                foreach (var d in Directory.EnumerateDirectories(dir, prefix + "*", new EnumerationOptions { IgnoreInaccessible = true }).Take(8))
                    hints.Children.Add(Row(d, null, d));
            }
            catch { }
        };
        box.KeyDown += (_, ev) =>
        {
            if (ev.Key != Key.Enter) return;
            ev.Handled = true;
            var p = (box.Text ?? "").Trim().Trim('"');
            if (Directory.Exists(p)) Analyze(p);
            else SetStatus(L.T($"Nie ma takiego folderu: {p}"));
        };
        body.Children.Add(Header(L.T("Ścieżka (Enter analizuje)")));
        body.Children.Add(box);
        body.Children.Add(hints);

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
        // Dyski dochodzą po chwili: statvfs zawieszonego udziału zatrzymałby okno.
        var disks = new StackPanel();
        body.Children.Add(disks);
        _ = FillDisks();
        async Task FillDisks()
        {
            var mounts = (await Task.Run(Mounts.List)).Where(m => m.Total > 0 && !m.Network && !m.Cloud).ToList();
            if (mounts.Count == 0) return;
            disks.Children.Add(Header(L.T("Dyski")));
            foreach (var m in mounts)
                disks.Children.Add(Row($"{m.Name} ({m.Root})", L.T($"{Fmt.Size(m.Total - m.Free)} z {Fmt.Size(m.Total)}"), m.Root, 1.0 - (double)m.Free / m.Total));
        }
        // Duplikaty: okno szukania kopii, startuje z folderem aktywnego panelu (więcej folderów dodaje się w oknie).
        body.Children.Add(Header(L.T("Duplikaty")));
        var dupFolder = view?.Active is { IsThisPc: false, IsRemote: false } activePane && FolderProbe.Exists(activePane.State.CurrentPath) ? activePane.State.CurrentPath : null;
        body.Children.Add(Row(dupFolder != null ? L.T($"Znajdź duplikaty w „{PathUtil.DisplayName(dupFolder)}”…") : L.T("Znajdź duplikaty…"), null, dupFolder ?? "", click: () =>
        {
            flyout.Hide();
            if (dupFolder != null) DuplicatesWindow.ShowFor(dupFolder);
            else DuplicatesWindow.ShowFor();
        }));
        flyout.Content = new ScrollViewer { Content = body, MaxHeight = 640 };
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
            SetStatus(L.T("Porównanie potrzebuje dwóch paneli z otwartymi folderami (Układ → 2 kolumny)"));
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
        var hint = new TextBlock { Margin = new Thickness(0, 0, 0, 8), FontSize = 12 };
        var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        FilePane? first = preselected != null && Comparable(preselected) ? preselected : null;
        var tiles = new Dictionary<FilePane, Border>();

        void Paint()
        {
            hint.Text = first == null ? L.T("Wybierz pierwszy panel") : L.T($"„{PathUtil.DisplayName(first.State.CurrentPath)}” z… (wybierz drugi panel)");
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
            ToolTip.SetTip(tile, p.IsThisPc ? L.T("Ten komputer") : p.IsTrash ? L.T("Kosz") : p.State.CurrentPath);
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
        var body = new StackPanel { Margin = new Thickness(4) };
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
        _layoutButton.Content = Thumb(t, 24, 16, true);
        ToolTip.SetTip(_layoutButton, L.T($"Układ: {t.DisplayName}  (Ctrl+Shift+← / →)"));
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
                Padding = new Thickness(8, 8, 8, 6),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                BorderThickness = new Thickness(active ? 2 : 1),
                BorderBrush = active ? Look.Accent : Look.Stroke,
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
        panel.Children.Add(Look.Text(L.T("Ctrl+Shift+← / → przełącza układy po kolei"), 11, muted: true));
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
        MenuItem Add(ItemsControl parent, string header, Action action, bool? isChecked = null)
        {
            var mi = new MenuItem { Header = header };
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
        Add(cm, HostsVaultUi.MenuHeader, () => _ = HostsVaultUi.ShowAsync(this)).FontWeight = Avalonia.Media.FontWeight.SemiBold;
        cm.Items.Add(new Separator());

        // Motyw, język, integracja z pulpitem, okna otwierania i zapisu, okno postępu, własne akcje: jedno okno.
        Add(cm, L.T("Ustawienia programu…"), ShowProgramSettings);
        Add(cm, L.T("Kreator pierwszego uruchomienia…"), () => _ = ShowFirstRunAsync(firstRun: false));
        Add(cm, L.T("Polecane programy…"), () => new RecommendedWindow().ShowDialog(this));

        var analysis = new MenuItem { Header = L.T("Analiza plików") };
        Add(analysis, L.T($"Automatycznie tylko pliki do {Cfg.AnalystMaxFileSizeMb} MB…"), async () =>
        {
            var value = await Dialogs.Input(this, L.T("Limit analizy"), L.T("Pliki większe niż (MB) są liczone tylko na żądanie (F9):"), Cfg.AnalystMaxFileSizeMb.ToString());
            if (int.TryParse(value?.Trim(), out var mb) && mb > 0)
            {
                Cfg.AnalystMaxFileSizeMb = mb;
                ScheduleSave();
            }
        });
        Add(analysis, L.T("Automatycznie na udziałach sieciowych"), () =>
        {
            Cfg.AnalystAutoOnNetwork = !Cfg.AnalystAutoOnNetwork;
            ScheduleSave();
        }, Cfg.AnalystAutoOnNetwork);
        Add(analysis, L.T("Automatycznie na dyskach wymiennych"), () =>
        {
            Cfg.AnalystAutoOnRemovable = !Cfg.AnalystAutoOnRemovable;
            ScheduleSave();
        }, Cfg.AnalystAutoOnRemovable);
        cm.Items.Add(analysis);
        cm.Items.Add(BuildUpdatesMenu());

        cm.Items.Add(new Separator());
        Add(cm, L.T("Otwórz folder konfiguracji"), () =>
        {
            Directory.CreateDirectory(ConfigService.Dir);
            NavigateActivePane(ConfigService.Dir);
        });
        Add(cm, L.T("Zgłoś błąd…"), () => new BugReportWindow().Show(this));
        Add(cm, L.T("Pomoc - jak korzystać…"), () => new HelpWindow().Show(this));
        cm.Open(_settingsButton);
    }

    async Task ToggleDefaultFileManager()
    {
        bool enable = !DefaultFileManager.IsEnabled;
        if (enable && !await Dialogs.Confirm(this, L.T("Domyślny menedżer plików"),
                (Hotkey.IsSupported
                    ? L.T("Foldery otwierane z pulpitu, menu i innych programów (xdg-open) oraz Super+E będą otwierać się w Explorer3000.")
                    : L.T("Foldery otwierane z pulpitu, menu i innych programów (xdg-open) będą otwierać się w Explorer3000.")) + "\n\n" +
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
            App.Ops.Warn(L.T($"Nie udało się zmienić ustawienia:\n{ex.Message}"));
            return false;
        }
    }
}
