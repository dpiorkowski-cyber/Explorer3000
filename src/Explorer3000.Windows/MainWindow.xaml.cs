using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Explorer3000.Controls;
using Explorer3000.Dialogs;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000;

public partial class MainWindow : Wpf.Ui.Controls.FluentWindow
{
    const string TabFormat = "Explorer3000.WorkspaceTab";

    sealed class WorkspaceView
    {
        public required Grid Root { get; init; }
        public required List<FilePane> Panes { get; init; }
        public FilePane? Active { get; set; }

        /// <summary>Panel aktywny przed obecnym (przycisk ⇄ porównuje te dwa).</summary>
        public FilePane? Previous { get; set; }

        /// <summary>Wszystkie panele obszaru, także odłożone przy zmianie na mniejszy układ.</summary>
        public Dictionary<PaneState, FilePane> AllPanes { get; } = new();
    }

    static AppConfig Cfg => App.Config;

    readonly Dictionary<Workspace, WorkspaceView> _views = new();
    readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(8) };
    readonly DispatcherTimer _hoverTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    int _hoverIndex = -1;

    Point _tabDragStart;
    int _tabPressIndex = -1;

    readonly Sidebar _sidebar;
    readonly System.Windows.Threading.DispatcherTimer _remoteTimer = new() { Interval = RemoteAutoRefresh.Interval };
    IDisposable? _syncHistoryWatch;

    /// <summary>Odświeża w tle panele z folderem serwera (tylko połączone - bez pytania o hasło).</summary>
    void RefreshRemotePanes()
    {
        foreach (var v in _views.Values)
            foreach (var p in v.Panes)
                p.RefreshIfRemote();
    }
    readonly FavoritesPanel _favorites;
    readonly DispatcherTimer _deviceTimer = new() { Interval = TimeSpan.FromMilliseconds(800) };
    readonly DispatcherTimer _readinessTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    string? _readinessSignature;
    bool _readinessBusy;
    System.Windows.Controls.Primitives.Popup? _layoutPopup;

    public MainWindow()
    {
        InitializeComponent();
        App.Ops = new Operations(this);
        BuildOverlays();
        Steady.Line(StatusText);
        Steady.Line(InfoText);
        Steady.Room(SortButtonText, SortPrefs.Presets.Select(p => p.Short).ToArray());
        TabsPlace.SizeChanged += (_, _) => FitTabs();

        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            ConfigService.Save(Cfg);
        };
        _toastTimer.Tick += (_, _) =>
        {
            if (!_toast.IsMouseOver) HideToast(); // ktoś właśnie czyta albo celuje w przycisk
        };
        _hoverTimer.Tick += (_, _) =>
        {
            _hoverTimer.Stop();
            if (_hoverIndex >= 0 && _hoverIndex < Cfg.Workspaces.Count && _hoverIndex != Cfg.ActiveWorkspace)
                SwitchWorkspace(_hoverIndex);
        };

        _sidebar = new Sidebar(Cfg);
        _sidebar.NavigateRequested += NavigateActivePane;
        _sidebar.OpenInNewWorkspaceRequested += OpenInNewWorkspace;
        _sidebar.ConfigChanged += ScheduleSave;
        _sidebar.SavedSearchRequested += RunSavedSearch;
        SidebarHost.Content = _sidebar;
        ApplySidebarVisibility();

        _favorites = new FavoritesPanel(Cfg);
        _favorites.ConfigChanged += ScheduleSave;
        SharedSettingsUi.Applied += OnSharedSettings;
        _favorites.ShowInFolderRequested += ShowFileInActivePane;
        FavoritesHost.Content = _favorites;
        FavoritesSplitter.Target = FavoritesColumn;
        FavoritesSplitter.DragCompleted += FavoritesSplitter_DragCompleted;
        ApplyFavoritesVisibility();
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
        _syncHistoryWatch = RemoteAutoRefresh.WatchSyncHistory(() => Dispatcher.InvokeAsync(() =>
        {
            if (Cfg.FavoritesVisible) _favorites.RefreshStatus(); // przebieg z harmonogramu: wynik przy zadaniu
            RefreshRemotePanes();
        }));
        Closed += (_, _) =>
        {
            _remoteTimer.Stop();
            _syncHistoryWatch?.Dispose();
        };
        FilePane.SortPrefsChanged += OnSortPrefsChanged;
        BuildSortButton();
        ApplyTopmost();
        UpdateViewButton();
        ApplyPreviewVisibility();

        _deviceTimer.Tick += (_, _) =>
        {
            _deviceTimer.Stop();
            _sidebar.RefreshDrives();
            foreach (var v in _views.Values)
                foreach (var p in v.Panes)
                    p.RefreshIfThisPc();
        };

        // Odblokowanie dysku BitLockerem nie wysyła WM_DEVICECHANGE (wolumin był cały czas podłączony),
        // więc co kilka sekund sprawdzamy gotowość lokalnych dysków i odświeżamy listy przy zmianie.
        _readinessTimer.Tick += async (_, _) =>
        {
            if (_readinessBusy) return;
            _readinessBusy = true;
            try
            {
                var sig = await Task.Run(DriveList.ReadinessSignature);
                if (_readinessSignature != null && sig != _readinessSignature)
                {
                    _deviceTimer.Stop();
                    _deviceTimer.Start();
                }
                _readinessSignature = sig;
            }
            catch { }
            finally
            {
                _readinessBusy = false;
            }
        };
        _readinessTimer.Start();

        RestoreWindowPlacement();
        RebuildTabs();
        ShowWorkspace();

        InitCommands();
        Closing += (_, e) =>
        {
            if (TryHideInsteadOfClose() || AskBeforeInterrupting())
            {
                e.Cancel = true;
                return;
            }
            OnClosingSave();
            StopBackgroundServices();
            if (!RunPendingInstallOnClose(restart: _restartPending)) StartPendingRestart();
        };
        Loaded += (_, _) =>
        {
            ThemeService.Apply(Cfg.ThemeMode);
            CurrentView?.Active?.FocusList();
            var args = Environment.GetCommandLineArgs();
            bool requested = args.Any(a => a.Equals("--polecane", StringComparison.OrdinalIgnoreCase));
            bool declined = args.Any(a => a.Equals("--bez-polecanych", StringComparison.OrdinalIgnoreCase));
            bool showRecommended = false;
            if (declined && !Cfg.RecommendedShown)
            {
                Cfg.RecommendedShown = true;
                ScheduleSave();
            }
            else if (requested || !Cfg.RecommendedShown)
            {
                Cfg.RecommendedShown = true;
                ScheduleSave();
                showRecommended = true;
            }
            if (!Cfg.FirstRunDone) Cfg.LastRunVersion = Updates.CurrentLabel; // nowa instalacja: bez „Co nowego”
            if (Cfg.FirstRunDone && !showRecommended)
            {
                CheckForUpdatesOnStartup();
                ShowWhatsNewOnStartup();
                return;
            }
            // Nowa instalacja: najpierw okno powitalne, potem polecane programy; aktualizacje dopiero po nich,
            // żeby wybór „Sprawdzaj aktualizacje” z okna powitalnego już obowiązywał.
            Dispatcher.InvokeAsync(() =>
            {
                if (!Cfg.FirstRunDone) ShowFirstRun(firstRun: true);
                if (showRecommended) ShowRecommended();
                CheckForUpdatesOnStartup();
                ShowWhatsNewOnStartup();
            }, DispatcherPriority.ApplicationIdle);
        };
    }

    WorkspaceView? CurrentView =>
        _views.TryGetValue(Cfg.Workspaces[Cfg.ActiveWorkspace], out var v) ? v : null;

    // =====================================================================
    // Okno: pozycja, zapis, motyw
    // =====================================================================

    void RestoreWindowPlacement()
    {
        Width = Cfg.WindowWidth;
        Height = Cfg.WindowHeight;
        if (Cfg.WindowLeft is double l && Cfg.WindowTop is double t &&
            l >= SystemParameters.VirtualScreenLeft - 50 &&
            t >= SystemParameters.VirtualScreenTop - 50 &&
            l < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 100 &&
            t < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 100)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = l;
            Top = t;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        if (Cfg.WindowMaximized) WindowState = WindowState.Maximized;
    }

    void OnClosingSave()
    {
        SaveWindowPlacement();
        _saveTimer.Stop();
        ConfigService.Save(Cfg);

        // Także panele odłożone przy zmianie na mniejszy układ (AllPanes), nie tylko widoczne.
        foreach (var view in _views.Values)
            foreach (var pane in view.AllPanes.Values)
                pane.Shutdown();

        DeleteService.Instance.CommitNow();
    }

    void SaveWindowPlacement()
    {
        if (!IsLoaded) return; // okno nigdy nie pokazane (start w tle) - zostaw zapisaną pozycję
        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        if (!bounds.IsEmpty && bounds.Width > 0)
        {
            Cfg.WindowLeft = bounds.Left;
            Cfg.WindowTop = bounds.Top;
            Cfg.WindowWidth = bounds.Width;
            Cfg.WindowHeight = bounds.Height;
        }
        Cfg.WindowMaximized = WindowState == WindowState.Maximized;
    }

    public void ScheduleSave()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(WndProc);
    }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // Podmenu powłoki ("Wyślij do", "Nowy"...) potrzebują komunikatów rysowania i inicjalizacji.
        if (ShellContextMenu.HandleMenuMessage(msg, wParam, lParam, out var menuResult))
        {
            handled = true;
            return menuResult;
        }
        const int WM_COPYDATA = 0x004A;
        if (msg == WM_COPYDATA && EverythingClient.HandleCopyData(lParam))
        {
            handled = true;
            return new IntPtr(1);
        }

        const int WM_SETTINGCHANGE = 0x001A;
        const int WM_DEVICECHANGE = 0x0219;
        const int DBT_DEVICEARRIVAL = 0x8000;
        const int DBT_DEVICEREMOVECOMPLETE = 0x8004;

        // Podłączony / odłączony pendrive -> odśwież dyski na pasku i w "Ten komputer".
        if (msg == WM_DEVICECHANGE && (wParam.ToInt64() == DBT_DEVICEARRIVAL || wParam.ToInt64() == DBT_DEVICEREMOVECOMPLETE))
            Dispatcher.InvokeAsync(() =>
            {
                _deviceTimer.Stop();
                _deviceTimer.Start();
            });

        // Zmiana jasny/ciemny w ustawieniach Windows -> przełącz motyw (akcent zostaje nasz).
        if (msg == WM_SETTINGCHANGE && ThemeService.Mode == "System" && lParam != IntPtr.Zero &&
            Marshal.PtrToStringUni(lParam) == "ImmersiveColorSet")
            Dispatcher.InvokeAsync(() => ThemeService.Apply("System"));
        return IntPtr.Zero;
    }

    // =====================================================================
    // Pasek stanu i toast
    // =====================================================================

    public void SetStatus(string text) => StatusText.Text = SystemMessages.Explain(text);

    const double OverlayWidth = 640;
    readonly Notice _toastText = new() { BorderThickness = default };
    readonly Notice _problemText = new(3) { BorderThickness = default };
    readonly StackPanel _problemButtons = new() { Orientation = Orientation.Horizontal, Height = 34, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(10, 4, 10, 10) };
    Slot _toast = null!, _problem = null!;

    /// <summary>Powiadomienie i błąd u dołu okna: zawsze tej samej wielkości, dłuższy tekst przewija się w środku.</summary>
    void BuildOverlays()
    {
        Slot AtBottom(UIElement content, Brush frame, VerticalAlignment closeAt)
        {
            var close = new Button
            {
                Content = new Wpf.Ui.Controls.SymbolIcon { Symbol = Wpf.Ui.Controls.SymbolRegular.Dismiss16, FontSize = 12 },
                Padding = new Thickness(8, 6, 8, 6), Background = Brushes.Transparent, BorderThickness = default,
                VerticalAlignment = closeAt, Margin = new Thickness(4, 6, 6, 6), ToolTip = L.T("Zamknij powiadomienie"),
            };
            System.Windows.Automation.AutomationProperties.SetName(close, L.T("Zamknij powiadomienie"));
            close.Click += (_, _) => HideToast();
            DockPanel.SetDock(close, Dock.Right);
            var row = new DockPanel();
            row.Children.Add(close);
            row.Children.Add(content);
            var bar = new Border
            {
                Width = OverlayWidth, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
                CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), BorderBrush = frame, Child = row,
            };
            bar.SetResourceReference(Border.BackgroundProperty, "ApplicationBackgroundBrush");
            bar.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "TextFillColorPrimaryBrush");
            var place = new Slot(bar) { Margin = new Thickness(0, 0, 0, 18) };
            Grid.SetColumnSpan(place, 7);
            return place;
        }
        _toast = AtBottom(_toastText, (Brush)FindResource("E3AccentBrush"), VerticalAlignment.Center);
        // Błąd ma przyciski pod tekstem: obok niego zostawało miejsca na trzy słowa w linii.
        var problem = new StackPanel();
        problem.Children.Add(_problemText);
        problem.Children.Add(_problemButtons);
        _problem = AtBottom(problem, Look.Error, VerticalAlignment.Top);
        CenterGrid.Children.Add(_toast);
        CenterGrid.Children.Add(_problem);
        CenterGrid.SizeChanged += (_, _) =>
        {
            // układ: zależy tylko od szerokości okna. W szerokim karty stają obok powiadomienia, w wąskim nad miejscem na nie.
            ProgressHost.Margin = new Thickness(0, 0, 18, CenterGrid.ActualWidth >= OverlayWidth + 2 * (380 + 18 + 12) ? 18 : 150);
        };
    }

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
        {
            var b = new Button { Content = label, Margin = new Thickness(8, 0, 0, 0) };
            b.Click += (_, _) =>
            {
                HideToast();
                run();
            };
            _problemButtons.Children.Add(b);
        }
        _problem.Shown = true;
    }

    /// <summary>
    /// Pytanie z kilkoma przyciskami u góry okna (np. nowa wersja programu), znika po wybraniu odpowiedzi. Gruba ramka, cień
    /// i wyróżniony pierwszy przycisk, żeby go nie przeoczyć.
    /// </summary>
    public void ShowPrompt(string text, (string Label, Action Action)[] buttons)
    {
        var row = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var (label, action) in buttons)
        {
            var b = new Button { Content = label, Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(6, 6, 0, 0) };
            if (row.Children.Count == 0)
            {
                b.Background = Look.Prompt;
                b.Foreground = Look.OnPrompt;
                b.FontWeight = FontWeights.SemiBold;
            }
            b.Click += (_, _) =>
            {
                HidePrompt();
                action();
            };
            row.Children.Add(b);
        }
        var content = new StackPanel();
        content.Children.Add(new TextBlock { Text = text, FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        content.Children.Add(row);
        var bar = new Border
        {
            Width = OverlayWidth,
            Padding = new Thickness(20, 14, 20, 14),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(2.5),
            BorderBrush = Look.Prompt,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = Look.Of(ThemeSlot.Prompt).Color, BlurRadius = 22, ShadowDepth = 0, Opacity = 0.7 },
            Child = content,
        };
        bar.SetResourceReference(Border.BackgroundProperty, "ApplicationBackgroundBrush");
        bar.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "TextFillColorPrimaryBrush");
        HidePrompt();
        PromptHost.Children.Add(bar);
    }

    // układ: pasek pytania leży nad panelami, powstaje od razu w całości i nic od niego nie zależy
    void HidePrompt() => PromptHost.Children.Clear();

    /// <summary>Karta postępu z „Przerwij” w prawym dolnym rogu; Dispose ją zamyka.</summary>
    public ProgressCard StartProgress(string title, int delayMs = 0)
    {
        var card = new ProgressCard(ProgressHost, title, delayMs);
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
        if (CurrentView is { } view)
            foreach (var pane in view.Panes)
                pane.Refresh();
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
        var ws = Cfg.Workspaces[Cfg.ActiveWorkspace];
        if (!_views.TryGetValue(ws, out var view))
        {
            view = BuildView(ws, null);
            _views[ws] = view;
            WorkspaceHost.Children.Add(view.Root);
        }

        // Przełączanie przez widoczność: bez wyjmowania z drzewa i bez ponownego stylowania tysięcy wierszy.
        foreach (var (otherWs, other) in _views)
        {
            bool visible = ReferenceEquals(other, view);
            other.Root.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            foreach (var p in other.AllPanes.Values)
                p.SetShown(visible && other.Panes.Contains(p));
        }
        SetActivePane(view, view.Active ?? view.Panes.FirstOrDefault());
        UpdateLayoutButton();
        Dispatcher.InvokeAsync(() => view.Active?.FocusList(), DispatcherPriority.Input);
    }

    void SetActivePane(WorkspaceView view, FilePane? pane)
    {
        foreach (var p in view.Panes) p.IsActivePane = p == pane;
        if (view.Active != null && view.Active != pane) view.Previous = view.Active;
        view.Active = pane;
        InfoText.Text = pane?.InfoText ?? "";
        UpdatePreview();
    }

    // =====================================================================
    // Okienko podglądu
    // =====================================================================

    PreviewPanel? _preview;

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
            PreviewHost.Content = _preview; // układ: panel podglądu powstaje raz, w kolumnie o ustalonej szerokości
        }
        PreviewColumn.MinWidth = visible ? 200 : 0;
        PreviewColumn.Width = visible ? new GridLength(Math.Clamp(Cfg.PreviewWidth, 200, 900)) : new GridLength(0);
        PreviewSplitterColumn.Width = visible ? new GridLength(6) : new GridLength(0);
        PreviewHost.Visibility = visible ? Visibility.Visible : Visibility.Collapsed; // układ: kolumnę podglądu włącza i wyłącza użytkownik
        PreviewSplitter.Visibility = visible ? Visibility.Visible : Visibility.Collapsed; // układ: jw.
        UpdatePreview();
    }

    void PreviewSplitter_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        Cfg.PreviewWidth = Math.Clamp(PreviewColumn.ActualWidth, 200, 900);
        ScheduleSave();
    }

    const double PaneMinWidth = 160, PaneMinHeight = 110, SplitterSize = 6;

    static void FitMinSizes(double available, List<ColumnDefinition> defs, int splitters, double preferred)
    {
        double min = LayoutTemplates.FitMin(available, defs.Count, splitters * SplitterSize, preferred);
        foreach (var d in defs) if (d.MinWidth != min) d.MinWidth = min;
    }

    static void FitMinSizes(double available, List<RowDefinition> defs, int splitters, double preferred)
    {
        double min = LayoutTemplates.FitMin(available, defs.Count, splitters * SplitterSize, preferred);
        foreach (var d in defs) if (d.MinHeight != min) d.MinHeight = min;
    }

    WorkspaceView? ViewOf(FilePane pane) => _views.Values.FirstOrDefault(v => v.Panes.Contains(pane));

    /// <summary>
    /// Buduje układ obszaru. Panele z <paramref name="reuse"/> (ten sam PaneState) są przenoszone, a nie tworzone
    /// od nowa: zachowują wczytaną listę, przewinięcie i historię, więc zmiana układu jest natychmiastowa.
    /// </summary>
    WorkspaceView BuildView(Workspace ws, Dictionary<PaneState, FilePane>? reuse)
    {
        ws.Normalize();
        var def = LayoutTemplates.Get(ws.Template);
        var root = new Grid();
        var panes = new List<FilePane>();
        var colDefs = new List<ColumnDefinition>();
        var rowDefs = new List<List<RowDefinition>>();
        int paneIndex = 0;

        void SaveSizes()
        {
            ws.ColumnSizes = colDefs.Select(c => Math.Max(1, c.ActualWidth)).ToList();
            ws.RowSizes = rowDefs.Select(rows => rows.Select(r => Math.Max(1, r.ActualHeight)).ToList()).ToList();
            ScheduleSave();
        }

        for (int c = 0; c < def.RowsPerColumn.Length; c++)
        {
            if (c > 0)
            {
                root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(SplitterSize) });
                int at = root.ColumnDefinitions.Count - 1;
                var splitter = new PaneSplitter(root, columns: true, before: at - 1, after: at + 1);
                splitter.DragCompleted += SaveSizes;
                Grid.SetColumn(splitter, root.ColumnDefinitions.Count - 1);
                root.Children.Add(splitter);
            }

            var cd = new ColumnDefinition { Width = new GridLength(ws.ColumnSizes[c], GridUnitType.Star), MinWidth = PaneMinWidth };
            root.ColumnDefinitions.Add(cd);
            colDefs.Add(cd);

            var colGrid = new Grid();
            Grid.SetColumn(colGrid, root.ColumnDefinitions.Count - 1);
            root.Children.Add(colGrid);

            var rows = new List<RowDefinition>();
            rowDefs.Add(rows);
            for (int r = 0; r < def.RowsPerColumn[c]; r++)
            {
                if (r > 0)
                {
                    colGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(SplitterSize) });
                    int at = colGrid.RowDefinitions.Count - 1;
                    var splitter = new PaneSplitter(colGrid, columns: false, before: at - 1, after: at + 1);
                    splitter.DragCompleted += SaveSizes;
                    Grid.SetRow(splitter, colGrid.RowDefinitions.Count - 1);
                    colGrid.Children.Add(splitter);
                }

                var rd = new RowDefinition { Height = new GridLength(ws.RowSizes[c][r], GridUnitType.Star), MinHeight = PaneMinHeight };
                colGrid.RowDefinitions.Add(rd);
                rows.Add(rd);

                var state = ws.Panes[paneIndex++];
                FilePane pane;
                if (reuse != null && reuse.Remove(state, out var existing))
                {
                    if (existing.Parent is Panel oldParent) oldParent.Children.Remove(existing);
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

        // Minimalna szerokość / wysokość paneli nie może przekroczyć miejsca. Inaczej (6 kolumn, wąskie okno,
        // otwarte ulubione lub podgląd) suma minimów wychodzi poza okno: ostatnia kolumna jest ucięta,
        // a podziałki skaczą albo stoją, bo Grid ustawia kolumny inaczej, niż liczy GridSplitter.
        root.SizeChanged += (_, _) => FitMinSizes(root.ActualWidth, colDefs, root.ColumnDefinitions.Count - colDefs.Count, PaneMinWidth);
        foreach (var (colGrid, rows) in root.Children.OfType<Grid>().Zip(rowDefs))
            colGrid.SizeChanged += (_, _) => FitMinSizes(colGrid.ActualHeight, rows, colGrid.RowDefinitions.Count - rows.Count, PaneMinHeight);

        var view = new WorkspaceView { Root = root, Panes = panes, Active = panes.FirstOrDefault() };
        foreach (var p in panes) view.AllPanes[p.State] = p;

        // Panele odłożone (SparePanes) zostają żywe, ale ukryte - wrócą natychmiast przy większym układzie.
        if (reuse != null)
        {
            foreach (var (state, pane) in reuse)
            {
                if (pane.Parent is Panel oldParent) oldParent.Children.Remove(pane);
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
                InfoText.Text = p.InfoText;
                UpdatePreview();
            }
        };
        return pane;
    }

    /// <summary>Przebudowa układu obszaru z ponownym użyciem istniejących paneli.</summary>
    void RebuildView(Workspace ws)
    {
        Dictionary<PaneState, FilePane>? reuse = null;
        if (_views.Remove(ws, out var old))
        {
            WorkspaceHost.Children.Remove(old.Root); // układ: obszar zajmuje całe miejsce paneli, nic od niego nie zależy
            reuse = new Dictionary<PaneState, FilePane>(old.AllPanes);
        }
        ws.Normalize();
        var view = BuildView(ws, reuse);
        _views[ws] = view;
        WorkspaceHost.Children.Add(view.Root);
        if (ReferenceEquals(ws, CurrentWorkspace)) ShowWorkspace();
        else view.Root.Visibility = Visibility.Collapsed;
    }

    void DropView(Workspace ws)
    {
        if (!_views.Remove(ws, out var view)) return;
        WorkspaceHost.Children.Remove(view.Root); // układ: jw.
        foreach (var pane in view.AllPanes.Values)
            pane.Shutdown();
    }

    // =====================================================================
    // Obszary robocze: zakładki
    // =====================================================================

    void RebuildTabs()
    {
        TabsPanel.Children.Clear(); // układ: równe zakładki, zaraz wracają w te same miejsca
        for (int i = 0; i < Cfg.Workspaces.Count; i++)
            TabsPanel.Children.Add(CreateTab(i)); // układ: zakładki mają równą szerokość, przebudowane stają w tych samych miejscach
        FitTabs();
        // Aktywny obszar zawsze widoczny (po ułożeniu nowych zakładek).
        Dispatcher.BeginInvoke(ShowActiveTab, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    void ShowActiveTab()
    {
        if (Cfg.ActiveWorkspace >= 0 && Cfg.ActiveWorkspace < TabsPanel.Children.Count
            && TabsPanel.Children[Cfg.ActiveWorkspace] is FrameworkElement tab && TabsScroll.ViewportWidth > 0)
        {
            // Własne liczenie zamiast BringIntoView: zakładka cała w widoku z małym zapasem, żeby nie stykała się ze strzałką.
            double left = tab.TranslatePoint(new Point(0, 0), TabsPanel).X, right = left + tab.ActualWidth;
            double off = TabsScroll.HorizontalOffset, view = TabsScroll.ViewportWidth;
            if (left < off) TabsScroll.ScrollToHorizontalOffset(Math.Max(0, left - 8));
            else if (right > off + view) TabsScroll.ScrollToHorizontalOffset(right - view + 8);
        }
        UpdateTabArrows();
    }

    const double TabWidth = 150, TabGap = 4;

    /// <summary>Strzałki po bokach są, gdy zakładki nie mieszczą się w oknie.</summary>
    void FitTabs()
    {
        const double addButton = 60;
        bool arrows = Cfg.Workspaces.Count * (TabWidth + TabGap) + addButton > TabsPlace.ActualWidth;
        // układ: zależą tylko od szerokości okna i liczby obszarów, przewijanie je wyszarza, a nie chowa
        TabsLeftButton.Visibility = TabsRightButton.Visibility = arrows ? Visibility.Visible : Visibility.Collapsed;
    }

    void UpdateTabArrows()
    {
        TabsLeftButton.IsEnabled = TabsScroll.HorizontalOffset > 1;
        TabsRightButton.IsEnabled = TabsScroll.HorizontalOffset < TabsScroll.ScrollableWidth - 1;
    }

    void TabsScroll_ScrollChanged(object sender, ScrollChangedEventArgs e) => UpdateTabArrows();

    void TabsScroll_SizeChanged(object sender, SizeChangedEventArgs e) => ShowActiveTab();

    void TabsScroll_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (TabsScroll.ScrollableWidth <= 0) return;
        TabsScroll.ScrollToHorizontalOffset(TabsScroll.HorizontalOffset - e.Delta * 0.6);
        e.Handled = true;
    }

    void TabsLeft_Click(object sender, RoutedEventArgs e) =>
        TabsScroll.ScrollToHorizontalOffset(TabsScroll.HorizontalOffset - TabsScroll.ViewportWidth * 0.7);

    void TabsRight_Click(object sender, RoutedEventArgs e) =>
        TabsScroll.ScrollToHorizontalOffset(TabsScroll.HorizontalOffset + TabsScroll.ViewportWidth * 0.7);

    Border CreateTab(int index)
    {
        var ws = Cfg.Workspaces[index];
        bool active = index == Cfg.ActiveWorkspace;

        var text = Steady.Line(new TextBlock
        {
            Text = ws.IsTemporary ? "📂 " + ws.Name : ws.Name,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
        });
        var content = new DockPanel();
        TextBlock? close = null;
        if (ws.IsTemporary)
        {
            close = new TextBlock
            {
                Text = "✕",
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand,
                ToolTip = L.T("Zamknij zakładkę"),
            };
            if (!active) close.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            close.MouseLeftButtonDown += (_, e) => e.Handled = true;
            close.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                _tabPressIndex = -1;
                CloseWorkspace(index);
            };
            DockPanel.SetDock(close, Dock.Right);
            content.Children.Add(close);
        }
        content.Children.Add(text);

        var tab = new Border
        {
            Child = content,
            Width = TabWidth,
            Padding = new Thickness(10, 6, 10, 6),
            Margin = new Thickness(0, 0, TabGap, 0),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            AllowDrop = true,
            ToolTip = L.T($"{ws.Name}  (Ctrl+{index + 1})\nDwuklik: zmień nazwę · Prawy klik: opcje · Przeciągnij: zmień kolejność"),
        };

        if (active)
        {
            tab.SetResourceReference(Border.BackgroundProperty, "E3AccentBrush");
            tab.SetResourceReference(Border.BorderBrushProperty, "E3AccentBrush");
            text.Foreground = Look.OnAccent;
            if (close != null) close.Foreground = Look.OnAccent;
        }
        else
        {
            tab.SetResourceReference(Border.BackgroundProperty, "ControlFillColorDefaultBrush");
            tab.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
            text.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        }

        tab.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2)
            {
                _tabPressIndex = -1;
                RenameWorkspace(index);
                e.Handled = true;
                return;
            }
            _tabDragStart = e.GetPosition(this);
            _tabPressIndex = index;
        };
        tab.MouseMove += (_, e) =>
        {
            if (_tabPressIndex != index || e.LeftButton != MouseButtonState.Pressed) return;
            var p = e.GetPosition(this);
            if (Math.Abs(p.X - _tabDragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(p.Y - _tabDragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
                return;
            _tabPressIndex = -1;
            DragDrop.DoDragDrop(tab, new DataObject(TabFormat, index), DragDropEffects.Move);
        };
        tab.MouseLeftButtonUp += (_, _) =>
        {
            if (_tabPressIndex != index) return;
            _tabPressIndex = -1;
            if (index != Cfg.ActiveWorkspace) SwitchWorkspace(index);
        };
        tab.MouseRightButtonUp += (_, e) =>
        {
            ShowTabMenu(index, tab);
            e.Handled = true;
        };

        // Zmiana kolejności zakładek przeciąganiem + przełączanie obszaru, gdy najedziesz plikiem.
        tab.DragEnter += (_, e) =>
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                _hoverIndex = index;
                _hoverTimer.Stop();
                _hoverTimer.Start();
            }
        };
        tab.DragLeave += (_, _) => _hoverTimer.Stop();
        tab.DragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent(TabFormat) ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
        };
        tab.Drop += (_, e) =>
        {
            e.Handled = true;
            if (e.Data.GetData(TabFormat) is int from && from != index)
                MoveWorkspace(from, index);
        };
        return tab;
    }

    void ShowTabMenu(int index, FrameworkElement anchor)
    {
        var ws = Cfg.Workspaces[index];
        var cm = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };

        void Add(string header, Action action, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }

        if (ws.IsTemporary)
        {
            Add(L.T("Zachowaj jako obszar"), () => KeepTemporary(index));
            Add(L.T("Zamknij zakładkę"), () => CloseWorkspace(index));
            cm.IsOpen = true;
            return;
        }
        Add(L.T("Zmień nazwę"), () => RenameWorkspace(index));
        Add(L.T("Edytuj układ i foldery domowe…"), () => EditWorkspace(index));
        Add(L.T("Ustaw obecne foldery jako domowe"), () =>
        {
            foreach (var p in ws.Panes) p.HomePath = p.CurrentPath;
            ScheduleSave();
            SetStatus(L.T($"„{ws.Name}”: obecne foldery są teraz domowe"));
        });
        Add(L.T("Duplikuj obszar"), () => DuplicateWorkspace(index));
        cm.Items.Add(new Separator());
        Add(L.T("Usuń obszar"), () => DeleteWorkspace(index), Cfg.Workspaces.Count(w => !w.IsTemporary) > 1);
        cm.IsOpen = true;
    }

    void AddWorkspace_Click(object sender, RoutedEventArgs e)
    {
        var name = L.T($"Obszar Roboczy {Cfg.Workspaces.Count + 1}");
        var homes = Enumerable.Range(0, 3).Select(KnownPaths.DefaultFor);
        var dlg = new WorkspaceDialog(L.T("Nowy obszar roboczy"), name, "3col", homes) { Owner = this };
        if (dlg.ShowDialog() != true) return;

        var ws = new Workspace
        {
            Name = dlg.WorkspaceName,
            Template = dlg.TemplateId,
            Panes = dlg.Homes.Select(PaneState.At).ToList(),
        };
        ws.Normalize();
        Cfg.Workspaces.Add(ws);
        SwitchWorkspace(Cfg.Workspaces.Count - 1);
    }

    void RenameWorkspace(int index)
    {
        var ws = Cfg.Workspaces[index];
        var dlg = new InputDialog(L.T("Zmień nazwę obszaru"), L.T("Nazwa obszaru:"), ws.Name, ok: L.T("Zmień nazwę"), check: NameRules.Any) { Owner = this };
        if (dlg.ShowDialog() != true || string.IsNullOrWhiteSpace(dlg.Value)) return;
        ws.Name = dlg.Value.Trim();
        RebuildTabs();
        ScheduleSave();
    }

    void EditWorkspace(int index)
    {
        var ws = Cfg.Workspaces[index];
        var dlg = new WorkspaceDialog(L.T("Edytuj obszar roboczy"), ws.Name, ws.Template, ws.Panes.Select(p => p.HomePath))
        {
            Owner = this,
        };
        if (dlg.ShowDialog() != true) return;

        var homes = dlg.Homes;
        var panes = new List<PaneState>();
        for (int i = 0; i < homes.Count; i++)
        {
            var old = i < ws.Panes.Count ? ws.Panes[i] : null;
            if (old != null && PathUtil.SamePath(old.HomePath, homes[i]))
            {
                panes.Add(old); // ten sam dom: zostaw bieżący folder i sortowanie
            }
            else
            {
                var ps = PaneState.At(homes[i]);
                if (old != null)
                {
                    ps.SortBy = old.SortBy;
                    ps.SortDescending = old.SortDescending;
                }
                panes.Add(ps);
            }
        }

        if (ws.Template != dlg.TemplateId)
        {
            ws.ColumnSizes.Clear();
            ws.RowSizes.Clear();
        }
        ws.Name = dlg.WorkspaceName;
        ws.Template = dlg.TemplateId;
        ws.Panes = panes;
        ws.Normalize();

        RebuildView(ws);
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

    void DeleteWorkspace(int index)
    {
        if (Cfg.Workspaces.Count(w => !w.IsTemporary) <= 1) return;
        var ws = Cfg.Workspaces[index];
        if (!Pieces.Confirm(this, L.T("Usuń obszar"),
                L.T($"Usunąć obszar „{ws.Name}”?\n\nZniknie jego układ paneli i zapamiętane foldery domowe. Pliki zostaną na swoich miejscach."),
                L.T("Usuń"), L.T("Anuluj")))
            return;

        var active = Cfg.Workspaces[Cfg.ActiveWorkspace];
        DropView(ws);
        Cfg.Workspaces.RemoveAt(index);
        int newActive = Cfg.Workspaces.IndexOf(active);
        SwitchWorkspace(newActive >= 0 ? newActive : Math.Min(index, Cfg.Workspaces.Count - 1));
    }

    /// <summary>Zamyka obszar bez pytania (zakładka "Otwarte").</summary>
    void CloseWorkspace(int index)
    {
        if (index < 0 || index >= Cfg.Workspaces.Count) return;
        var ws = Cfg.Workspaces[index];
        if (!ws.IsTemporary)
        {
            DeleteWorkspace(index);
            return;
        }
        var active = Cfg.Workspaces[Cfg.ActiveWorkspace];
        DropView(ws);
        Cfg.Workspaces.RemoveAt(index);
        int newActive = active == ws ? -1 : Cfg.Workspaces.IndexOf(active);
        if (newActive < 0)
        {
            var persistent = Cfg.Workspaces.Where(w => !w.IsTemporary).ToList();
            var back = persistent[Math.Clamp(Cfg.LastPersistentActive, 0, persistent.Count - 1)];
            newActive = Cfg.Workspaces.IndexOf(back);
        }
        SwitchWorkspace(newActive);
    }

    void KeepTemporary(int index)
    {
        var ws = Cfg.Workspaces[index];
        var current = ws.Panes.FirstOrDefault()?.CurrentPath;
        var dlg = new InputDialog(L.T("Zachowaj jako obszar"), L.T("Nazwa obszaru:"),
            current != null && !KnownPaths.IsThisPc(current) ? PathUtil.DisplayName(current) : L.T("Nowy obszar"), ok: L.T("Zachowaj"), check: NameRules.Any) { Owner = this };
        if (dlg.ShowDialog() != true || string.IsNullOrWhiteSpace(dlg.Value)) return;
        ws.Name = dlg.Value.Trim();
        ws.IsTemporary = false;
        foreach (var p in ws.Panes) p.HomePath = p.CurrentPath;
        RebuildTabs();
        SwitchWorkspace(index);
    }

    /// <summary>Folder (albo plik) otwarty spoza aplikacji: dwuklik na pulpicie, Win+E, drugi start programu.</summary>
    public void OpenExternal(string message)
    {
        ShellTrace("open-external " + message);
        BringToFront();
        if (string.IsNullOrWhiteSpace(message)) return;

        string folder = message;
        string? select = null;
        if (File.Exists(message))
        {
            folder = Path.GetDirectoryName(message) ?? message;
            select = Path.GetFileName(message);
        }
        // Ścieżka wewnątrz archiwum (…\paczka.zip\folder) - panel wejdzie do archiwum; sam plik archiwum jest tylko zaznaczany.
        if (!Directory.Exists(folder) && !Archives.IsInside(folder)) return;

        int index = Cfg.Workspaces.FindIndex(w => w.IsTemporary);
        if (index < 0)
        {
            var ws = new Workspace
            {
                Name = L.T("Otwarte"),
                Template = "1",
                IsTemporary = true,
                Panes = new List<PaneState> { PaneState.At(folder) },
            };
            ws.Normalize();
            Cfg.Workspaces.Add(ws);
            SwitchWorkspace(Cfg.Workspaces.Count - 1);
            if (select != null && CurrentView?.Panes.FirstOrDefault() is { } p0) p0.NavigateTo(folder, addHistory: false, selectName: select);
            return;
        }

        if (index != Cfg.ActiveWorkspace) SwitchWorkspace(index);
        var pane = CurrentView?.Panes.FirstOrDefault();
        if (CurrentView is { } view && pane != null) SetActivePane(view, pane); // ten panel = folder okna dla „Pokaż w folderze”
        pane?.NavigateTo(folder, selectName: select);
        pane?.FocusList();
    }

    void BringToFront()
    {
        if (WindowState == WindowState.Minimized) WindowState = Cfg.WindowMaximized ? WindowState.Maximized : WindowState.Normal;
        Show();
        Activate();
        // Pierwsze pokazanie okna ukrytego od startu (--w-tle) bywa wolne - ponawiaj przez ~1,5 s.
        var hwnd = new WindowInteropHelper(this).Handle;
        if (!WindowFocus.Force(hwnd))
        {
            int tries = 0;
            var retry = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            retry.Tick += (_, _) =>
            {
                if (WindowFocus.Force(hwnd) || ++tries >= 15) retry.Stop();
            };
            retry.Start();
        }
        Topmost = true;
        Topmost = Cfg.AlwaysOnTop;
        Focus();
    }

    void MoveWorkspace(int from, int to)
    {
        var active = Cfg.Workspaces[Cfg.ActiveWorkspace];
        var ws = Cfg.Workspaces[from];
        Cfg.Workspaces.RemoveAt(from);
        Cfg.Workspaces.Insert(to, ws);
        Cfg.ActiveWorkspace = Cfg.Workspaces.IndexOf(active);
        RebuildTabs();
        ScheduleSave();
    }

    // =====================================================================
    // Pasek boczny i przypięte foldery
    // =====================================================================

    Workspace CurrentWorkspace => Cfg.Workspaces[Cfg.ActiveWorkspace];

    void AddSavedSearch(SavedSearch saved)
    {
        int at = Cfg.SavedSearches.FindIndex(s => string.Equals(s.Name, saved.Name, StringComparison.CurrentCultureIgnoreCase));
        if (at >= 0) Cfg.SavedSearches[at] = saved;
        else Cfg.SavedSearches.Add(saved);
        Cfg.SidebarSearchesExpanded = true;
        ScheduleSave();
        _sidebar.Rebuild();
    }

    void ShowSharedSettings() => new SharedSettingsDialog { Owner = this }.ShowDialog();

    /// <summary>Ulubione, wyszukiwania i motywy z drugiego komputera: odświeżyć to, co je pokazuje.</summary>
    void OnSharedSettings()
    {
        ThemeService.Apply(Cfg.ThemeMode);
        _sidebar.Rebuild();
        _favorites.Rebuild();
    }

    void RunSavedSearch(SavedSearch saved)
    {
        if (ActivePane is { } pane && !pane.RunSaved(saved)) App.Ops.Warn(L.T($"Nie można otworzyć:\n{saved.Folder}"));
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

    void OpenInNewWorkspace(string path)
    {
        var ws = new Workspace
        {
            Name = PathUtil.DisplayName(path),
            Template = "1",
            Panes = new List<PaneState> { PaneState.At(path) },
        };
        ws.Normalize();
        Cfg.Workspaces.Add(ws);
        SwitchWorkspace(Cfg.Workspaces.Count - 1);
    }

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

    /// <summary>Włącza / wyłącza domyślny eksplorator (z Win+E), bez pytania. Wspólne dla menu i okna powitalnego.</summary>
    void SetDefaultExplorer(bool enable)
    {
        try
        {
            if (!enable)
            {
                DefaultExplorer.Disable();
                SetStatus(L.T("Przywrócono Eksplorator Windows jako domyślny"));
            }
            else
            {
                DefaultExplorer.Enable(Environment.ProcessPath ?? "");
                SetStatus(Cfg.RunInBackground
                    ? L.T("Explorer3000 jest teraz domyślnym eksploratorem")
                    : L.T("Explorer3000 jest domyślnym eksploratorem. Żeby Win+E działało zawsze, włącz „Działaj w tle” w ustawieniach."));
            }
        }
        catch (Exception ex)
        {
            App.Ops.Warn(L.T($"Nie udało się zmienić ustawienia:\n{ex.Message}"));
        }
        UpdateWinEHook();
    }

    void ShowRecommended()
    {
        new RecommendedDialog { Owner = this }.ShowDialog();
        AppDetect.Reset();
    }

    void ApplySidebarVisibility()
    {
        bool visible = Cfg.SidebarVisible;
        SidebarColumn.MinWidth = visible ? AppConfig.MinSidebarWidth : 0;
        SidebarColumn.Width = visible ? new GridLength(Cfg.SidebarWidth) : new GridLength(0);
        SidebarSplitterColumn.Width = visible ? new GridLength(6) : new GridLength(0);
        SidebarHost.Visibility = visible ? Visibility.Visible : Visibility.Collapsed; // układ: pasek boczny włącza i wyłącza użytkownik
        SidebarSplitter.Visibility = visible ? Visibility.Visible : Visibility.Collapsed; // układ: jw.
    }

    void ToggleSidebar()
    {
        Cfg.SidebarVisible = !Cfg.SidebarVisible;
        ApplySidebarVisibility();
        ScheduleSave();
    }

    void ToggleSidebar_Click(object sender, RoutedEventArgs e) => ToggleSidebar();

    // =====================================================================
    // Ulubione pliki
    // =====================================================================

    void ApplyFavoritesVisibility()
    {
        bool visible = Cfg.FavoritesVisible;
        // Najwęziej tyle, ile rząd ikon nagłówka Synchronizacji (inaczej ikony i napisy wchodzą na siebie).
        double min = Math.Clamp(_favorites.RequiredWidth, 150, 600);
        FavoritesSplitter.MinTargetWidth = min;
        FavoritesColumn.MinWidth = visible ? min : 0;
        FavoritesColumn.Width = visible ? new GridLength(Math.Max(Cfg.FavoritesWidth, min)) : new GridLength(0);
        FavoritesSplitterColumn.Width = visible ? new GridLength(6) : new GridLength(0);
        FavoritesHost.Visibility = visible ? Visibility.Visible : Visibility.Collapsed; // układ: panel ulubionych włącza i wyłącza użytkownik
        FavoritesSplitter.Visibility = visible ? Visibility.Visible : Visibility.Collapsed; // układ: jw.
        FavoritesIcon.Filled = visible;
        if (visible)
        {
            FavoritesIcon.SetResourceReference(ForegroundProperty, "E3AccentTextBrush");
            _favorites.Refresh();
        }
        else
        {
            FavoritesIcon.ClearValue(ForegroundProperty);
        }
    }

    void ToggleFavorites()
    {
        Cfg.FavoritesVisible = !Cfg.FavoritesVisible;
        ApplyFavoritesVisibility();
        ScheduleSave();
    }

    void ToggleFavorites_Click(object sender, RoutedEventArgs e) => ToggleFavorites();

    // =====================================================================
    // Domyślne sortowanie (lista na górnym pasku)
    // =====================================================================

    void BuildSortButton() => UpdateSortButton();

    void UpdateSortButton() => SortButtonText.Text = SortPrefs.ShortLabel(Cfg);

    void SortButton_Click(object sender, RoutedEventArgs e)
    {
        var cm = new ContextMenu { PlacementTarget = SortButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        cm.Items.Add(new MenuItem { Header = L.T("Domyślne sortowanie folderów"), IsEnabled = false });
        foreach (var p in SortPrefs.Presets)
        {
            var mi = new MenuItem
            {
                Header = p.Label,
                IsCheckable = true,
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
            ToolTip = L.T("Foldery posortowane kliknięciem w nagłówek wrócą do domyślnego sortowania"),
        };
        forget.Click += (_, _) =>
        {
            Cfg.FolderSorts.Clear();
            OnSortPrefsChanged(null);
            SetStatus(L.T("Wszystkie foldery sortują się domyślnie"));
        };
        cm.Items.Add(forget);
        cm.IsOpen = true;
    }

    void FavoritesSplitter_DragCompleted()
    {
        Cfg.FavoritesWidth = Math.Clamp(FavoritesColumn.ActualWidth, 150, 600);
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

    public void RemoveFavorite(string path)
    {
        if (_favorites.Remove(path)) SetStatus(L.T($"Usunięto z ulubionych: {Path.GetFileName(path)}"));
    }

    /// <summary>Otwiera folder pliku w aktywnym panelu i zaznacza plik.</summary>
    // =====================================================================
    // Menu „Widok”: pliki ukryte, rozszerzenia
    // =====================================================================

    void ViewButton_Click(object sender, RoutedEventArgs e)
    {
        var cm = new ContextMenu { PlacementTarget = ViewButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        MenuItem Toggle(string header, string gesture, bool on, Action click)
        {
            var mi = new MenuItem { Header = header, InputGestureText = gesture, IsCheckable = true, IsChecked = on };
            mi.Click += (_, _) => click();
            cm.Items.Add(mi);
            return mi;
        }
        Toggle(L.T("Pokaż ukryte pliki i foldery"), Keys.Label(Cmd.Hidden), Cfg.ShowHidden, ToggleHidden);
        Toggle(L.T("Pokaż rozszerzenia nazw plików"), "", Cfg.ShowExtensions, ToggleExtensions);
        Toggle(L.T("Okienko podglądu"), Keys.Label(Cmd.Preview), Cfg.PreviewVisible, TogglePreview);
        Toggle(L.T("Rozmiary folderów"), "", Cfg.ShowFolderSizes, ToggleFolderSizes);
        cm.IsOpen = true;
    }

    public void ToggleFolderSizes()
    {
        Cfg.ShowFolderSizes = !Cfg.ShowFolderSizes;
        ScheduleSave();
        foreach (var pane in EveryPane) pane.StartFolderSizes();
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

    /// <summary>Przycisk „Widok” w kolorze zaznaczenia, gdy pliki ukryte są widoczne (od razu widać, skąd dodatkowe pliki).</summary>
    void UpdateViewButton()
    {
        if (Cfg.ShowHidden) ViewButton.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "E3SelectionBrush");
        else ViewButton.ClearValue(System.Windows.Controls.Control.BackgroundProperty);
    }

    void TopmostButton_Click(object sender, RoutedEventArgs e)
    {
        Cfg.AlwaysOnTop = !Cfg.AlwaysOnTop;
        ApplyTopmost();
        ScheduleSave();
    }

    /// <summary>„Zawsze na wierzchu”: okno nad innymi programami, przycisk w kolorze akcentu, gdy włączone.</summary>
    void ApplyTopmost()
    {
        Topmost = Cfg.AlwaysOnTop;
        // Otwarte okna programu idą razem z głównym, inaczej panel synchronizacji czy historia byłyby pod nim.
        foreach (var w in Application.Current.Windows.OfType<Window>())
            if (!ReferenceEquals(w, this)) w.Topmost = Cfg.AlwaysOnTop;
        TopmostIcon.Symbol = Cfg.AlwaysOnTop ? Wpf.Ui.Controls.SymbolRegular.PinOff24 : Wpf.Ui.Controls.SymbolRegular.Pin24;
        TopmostIcon.Filled = Cfg.AlwaysOnTop;
        if (Cfg.AlwaysOnTop) TopmostButton.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "E3SelectionBrush");
        else TopmostButton.ClearValue(System.Windows.Controls.Control.BackgroundProperty);
        TopmostButton.ToolTip = Cfg.AlwaysOnTop ? L.T("Zawsze na wierzchu: włączone (kliknij, żeby wyłączyć)") : L.T("Zawsze na wierzchu");
    }

    /// <summary>
    /// Pokazuje plik albo folder w aktywnym panelu Explorer3000 (z okien synchronizacji, raportu i historii),
    /// zamiast w Eksploratorze Windows. Element, którego już nie ma: sam folder nadrzędny.
    /// </summary>
    public static void Reveal(string path)
    {
        if (Application.Current?.MainWindow is not MainWindow mw) return;
        mw.BringToFront();
        mw.ShowFileInActivePane(path.TrimEnd('\\'));
    }

    /// <summary>
    /// Pojedynczy element tego samego rodzaju (folder albo plik) zaznaczony w innym panelu tego samego obszaru
    /// (dla „Porównaj z zaznaczonym w drugim panelu”) albo null.
    /// </summary>
    public static string? OtherPaneSelection(FilePane pane, bool directory)
    {
        if (Application.Current?.MainWindow is not MainWindow mw || mw.ViewOf(pane) is not { } view) return null;
        return view.Panes
            .Where(p => p != pane && !p.IsThisPc && !p.IsRemote && p.IsVisible)
            .Select(p => p.SingleSelected)
            .FirstOrDefault(i => i != null && i.IsDirectory == directory)?.FullPath;
    }

    /// <summary>
    /// Folder „drugiego panelu” (F5 / F6 w stylu Total Commandera, wypakowanie z archiwum): ostatnio aktywny inny panel
    /// tego obszaru (D9), a gdy go nie ma - pierwszy inny widoczny. Null = brak.
    /// </summary>
    public static string? OtherPaneFolder(FilePane pane)
    {
        if (Application.Current?.MainWindow is not MainWindow mw || mw.ViewOf(pane) is not { } view) return null;
        var candidates = view.Panes.Where(p => p != pane && p.IsVisible && !p.IsThisPc).ToList();
        var chosen = view.Previous is { } prev && candidates.Contains(prev) ? prev : candidates.FirstOrDefault();
        return string.IsNullOrEmpty(chosen?.State.CurrentPath) ? null : chosen.State.CurrentPath;
    }

    /// <summary>
    /// Przycisk analizy zajętości: aktywny panel, pozostałe panele, dyski z zajętością albo wpisana ścieżka
    /// (z podpowiedziami podfolderów w trakcie pisania).
    /// </summary>
    void DiskUsageButton_Click(object sender, RoutedEventArgs e)
    {
        var popup = new System.Windows.Controls.Primitives.Popup
        {
            PlacementTarget = DiskUsageButton,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
            StaysOpen = false,
            AllowsTransparency = true,
        };
        void Analyze(string path)
        {
            popup.IsOpen = false;
            DiskUsageDialog.ShowFor(path);
        }
        FrameworkElement Row(ImageSource? icon, string text, string? detail, string path, double? usage = null, Action? click = null)
        {
            var name = Steady.Line(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
            var line = new DockPanel();
            var img = new Image { Source = icon, Width = 16, Height = 16, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(img, Dock.Left);
            line.Children.Add(img);
            if (detail != null)
            {
                var d = new TextBlock { Text = detail, Opacity = 0.6, FontSize = 11, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                DockPanel.SetDock(d, Dock.Right);
                line.Children.Add(d);
            }
            line.Children.Add(name);
            var content = new StackPanel();
            content.Children.Add(line);
            if (usage is double u)
            {
                var bar = new ProgressBar { Value = u * 100, Height = 3, Margin = new Thickness(24, 3, 0, 0) };
                content.Children.Add(bar);
            }
            var b = new Border { Child = content, Padding = new Thickness(8, 5, 8, 5), CornerRadius = new CornerRadius(4), Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = path };
            b.MouseEnter += (_, _) => b.SetResourceReference(Border.BackgroundProperty, "SubtleFillColorSecondaryBrush");
            b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
            Services.Click.On(b, click ?? (() => Analyze(path)));
            return b;
        }
        TextBlock Header(string text) => new() { Text = text, FontWeight = FontWeights.SemiBold, FontSize = 12, Opacity = 0.7, Margin = new Thickness(8, 10, 0, 3) };

        // Miejsca do wyboru albo, w trakcie pisania, pasujące foldery: na zmianę w tej samej liście stałej wysokości.
        var body = new StackPanel();
        var hints = new StackPanel();
        static ScrollViewer List(StackPanel rows) => new() { Content = rows, Height = 400, Margin = new Thickness(0, 4, 0, 0), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        ScrollViewer places = List(body), matching = List(hints);
        var lists = new Variants(places, matching);
        var box = new Wpf.Ui.Controls.TextBox { PlaceholderText = L.T(@"C:\ścieżka\do\folderu") };
        var help = Steady.Line(new TextBlock { FontSize = 12, Margin = new Thickness(8, 4, 8, 0) });
        void Help(string? problem = null)
        {
            help.Text = problem ?? L.T("Enter analizuje wpisany folder. Możesz też wybrać z listy.");
            if (problem == null) help.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            else help.Foreground = Look.Warning;
        }
        Help();
        box.TextChanged += (_, _) =>
        {
            Help();
            // układ: lista pasujących folderów przewija się w miejscu stałej wysokości
            hints.Children.Clear();
            var text = box.Text.Trim().Trim('"');
            matching.ScrollToTop();
            lists.Show(text.Length < 2 ? places : matching);
            if (text.Length < 2) return;
            try
            {
                string? dir = text.EndsWith('\\') ? text : Path.GetDirectoryName(text);
                string prefix = text.EndsWith('\\') ? "" : Path.GetFileName(text);
                if (dir != null && Directory.Exists(dir))
                    foreach (var d in Directory.EnumerateDirectories(dir, prefix + "*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System })
                                 .Take(200).Order(StringComparer.CurrentCultureIgnoreCase).Take(20))
                        hints.Children.Add(Row(ShellPathIcons.Get(d), PathUtil.DisplayName(d), null, d)); // sama nazwa: początek ścieżki stoi w polu, całość w dymku
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { } // niżej: brak pasujących
            if (hints.Children.Count == 0 && !Directory.Exists(text)) Help(L.T("Nie ma folderu, który tak się zaczyna. Popraw ścieżkę."));
        };
        box.KeyDown += (_, ev) =>
        {
            if (ev.Key != Key.Enter) return;
            ev.Handled = true;
            var p = box.Text.Trim().Trim('"');
            if (Directory.Exists(p)) Analyze(p);
            else Help(L.T("Nie ma takiego folderu. Popraw ścieżkę albo wybierz z listy."));
        };

        // Foldery otwarte w panelach, aktywny pierwszy.
        var view = CurrentView;
        var panes = new List<FilePane>();
        if (view?.Active is { } act) panes.Add(act);
        if (view != null) panes.AddRange(view.Panes.Where(p => p != view.Active));
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var open = panes.Where(p => !p.IsThisPc && FolderProbe.Exists(p.State.CurrentPath) && seen.Add(p.State.CurrentPath)).ToList();
        if (open.Count > 0)
        {
            body.Children.Add(Header(L.T("Otwarte w panelach")));
            foreach (var p in open.Take(9))
                body.Children.Add(Row(ShellPathIcons.Get(p.State.CurrentPath), PathUtil.DisplayName(p.State.CurrentPath),
                    p == view?.Active ? L.T("aktywny panel") : null, p.State.CurrentPath));
        }

        // Duplikaty: okno szukania kopii, startuje z folderem aktywnego panelu (więcej folderów dodaje się w oknie).
        body.Children.Add(Header(L.T("Duplikaty")));
        var dupFolder = view?.Active is { IsThisPc: false, IsRemote: false } activePane && FolderProbe.Exists(activePane.State.CurrentPath) ? activePane.State.CurrentPath : null;
        body.Children.Add(Row(null, dupFolder != null ? L.T($"Znajdź duplikaty w „{PathUtil.DisplayName(dupFolder)}”…") : L.T("Znajdź duplikaty…"), null, dupFolder ?? "", click: () =>
        {
            popup.IsOpen = false;
            if (dupFolder != null) DuplicatesDialog.ShowFor(dupFolder);
            else DuplicatesDialog.ShowFor();
        }));

        // Dyski na końcu, bo dochodzą po chwili: odłączony dysk sieciowy odpowiada po kilkunastu sekundach.
        body.Children.Add(Header(L.T("Dyski")));
        var disks = new StackPanel();
        var loading = Steady.Line(new TextBlock { Text = L.T("Wczytywanie…"), Margin = new Thickness(8, 5, 8, 5) });
        loading.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        disks.Children.Add(loading);
        body.Children.Add(disks);
        _ = FillDisks();
        async Task FillDisks()
        {
            var drives = (await Task.Run(DriveList.Get)).Where(d => !d.Locked && d.Total > 0).ToList();
            disks.Children.Clear(); // układ: dyski są ostatnie na liście przewijanej w miejscu stałej wysokości
            foreach (var d in drives)
                disks.Children.Add(Row(ShellPathIcons.Get(d.Root), d.DisplayName, L.T($"{Fmt.Size(d.Total - d.Free)} z {Fmt.Size(d.Total)}"), d.Root, 1.0 - (double)d.Free / d.Total));
        }

        var content = new StackPanel { Width = 440, Margin = new Thickness(8) };
        content.Children.Add(box);
        content.Children.Add(help);
        content.Children.Add(lists);
        var border = new Border { Child = content, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1) };
        border.SetResourceReference(Border.BackgroundProperty, "ApplicationBackgroundBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        border.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "TextFillColorPrimaryBrush");
        popup.Child = border;
        popup.Opened += (_, _) => box.Focus();
        popup.IsOpen = true;
    }

    static bool Comparable(FilePane p) => !p.IsThisPc && p.IsVisible && FolderProbe.Exists(p.State.CurrentPath);

    static void ComparePanes(FilePane a, FilePane b) => FolderCompareDialog.Open(a.State.CurrentPath, b.State.CurrentPath);

    /// <summary>
    /// Przycisk ⇄: dwa panele - od razu; więcej - aktywny panel z panelem aktywnym tuż przed nim
    /// (klik w jeden panel, w drugi, potem ⇄). Bez poprzedniego panelu: miniatura układu do wyboru.
    /// </summary>
    void CompareButton_Click(object sender, RoutedEventArgs e)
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
            ComparePanes(panes[0], panes[1]);
            return;
        }
        if (view!.Active is { } a && view.Previous is { } b && a != b && panes.Contains(a) && panes.Contains(b))
        {
            // Lewy / górny panel po lewej stronie porównania.
            var (l, r) = view.Panes.IndexOf(a) <= view.Panes.IndexOf(b) ? (a, b) : (b, a);
            ComparePanes(l, r);
            return;
        }
        ShowComparePicker(view, view.Active);
    }

    void CompareMenuButton_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentView is { } view) ShowComparePicker(view, null);
    }

    /// <summary>Miniatura układu paneli: kafelki z nazwami folderów, klik w dwa uruchamia porównanie.</summary>
    void ShowComparePicker(WorkspaceView view, FilePane? preselected)
    {
        var panes = view.Panes.Where(p => p.IsVisible && p.ActualWidth > 0).ToList();
        if (panes.Count == 0) return;
        const double maxW = 340, maxH = 220;
        double rw = view.Root.ActualWidth, rh = view.Root.ActualHeight;
        double scale = Math.Min(maxW / Math.Max(1, rw), maxH / Math.Max(1, rh));
        var canvas = new Canvas { Width = rw * scale, Height = rh * scale };
        var hint = Steady.Line(new TextBlock { Margin = new Thickness(0, 0, 0, 8), FontSize = 12 });
        var popup = new System.Windows.Controls.Primitives.Popup
        {
            PlacementTarget = CompareMenuButton,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
            StaysOpen = false,
            AllowsTransparency = true,
        };
        FilePane? first = preselected != null && Comparable(preselected) ? preselected : null;
        var tiles = new Dictionary<FilePane, Border>();

        void Paint()
        {
            hint.Text = first == null ? L.T("Kliknij pierwszy panel do porównania") : L.T("Kliknij drugi panel, porównanie zacznie się od razu");
            foreach (var (p, t) in tiles)
            {
                if (p == first) t.SetResourceReference(Border.BackgroundProperty, "SystemAccentColorPrimaryBrush");
                else t.SetResourceReference(Border.BackgroundProperty, "ControlFillColorDefaultBrush");
            }
        }

        foreach (var p in panes)
        {
            var pos = p.TranslatePoint(new Point(0, 0), view.Root);
            bool ok = Comparable(p);
            var tile = new Border
            {
                Width = Math.Max(20, p.ActualWidth * scale - 4),
                Height = Math.Max(20, p.ActualHeight * scale - 4),
                CornerRadius = new CornerRadius(4),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(4),
                Cursor = ok ? Cursors.Hand : Cursors.Arrow,
                Opacity = ok ? 1 : 0.4,
                ToolTip = ok ? p.State.CurrentPath : L.T("Tu nie ma folderu, który da się porównać. Otwórz w tym panelu zwykły folder."),
                Child = new TextBlock
                {
                    Text = p.IsThisPc ? L.T("Ten komputer") : PathUtil.DisplayName(p.State.CurrentPath),
                    TextWrapping = TextWrapping.Wrap,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    FontSize = 11,
                    FontWeight = p == view.Active ? FontWeights.SemiBold : FontWeights.Normal,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextAlignment = TextAlignment.Center,
                },
            };
            tile.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
            Canvas.SetLeft(tile, pos.X * scale + 2);
            Canvas.SetTop(tile, pos.Y * scale + 2);
            if (ok)
            {
                Services.Click.On(tile, () =>
                {
                    if (first == null || first == p)
                    {
                        first = first == p ? null : p;
                        Paint();
                        return;
                    }
                    popup.IsOpen = false;
                    var (l, r) = view.Panes.IndexOf(first) <= view.Panes.IndexOf(p) ? (first, p) : (p, first);
                    ComparePanes(l, r);
                });
            }
            tiles[p] = tile;
            canvas.Children.Add(tile);
        }
        Paint();

        canvas.HorizontalAlignment = HorizontalAlignment.Center;
        var body = new StackPanel { Margin = new Thickness(12), Width = maxW };
        body.Children.Add(hint);
        body.Children.Add(canvas);
        var border = new Border { Child = body, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1) };
        border.SetResourceReference(Border.BackgroundProperty, "ApplicationBackgroundBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        border.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "TextFillColorPrimaryBrush");
        popup.Child = border;
        popup.IsOpen = true;
    }

    void ShowFileInActivePane(string file)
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
        var view = CurrentView;
        var pane = view?.Active ?? view?.Panes.FirstOrDefault();
        if (pane == null) return;
        pane.NavigateTo(dir, selectName: name);
        pane.FocusList();
    }

    void SidebarSplitter_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        Cfg.SidebarWidth = Math.Clamp(SidebarColumn.ActualWidth, AppConfig.MinSidebarWidth, 600);
        ScheduleSave();
    }

    // =====================================================================
    // Układy paneli
    // =====================================================================

    static FrameworkElement BuildThumb(LayoutTemplate t, double width, double height, bool highlighted)
    {
        var grid = new Grid { Width = width, Height = height };
        for (int c = 0; c < t.RowsPerColumn.Length; c++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            var col = new Grid();
            Grid.SetColumn(col, c);
            for (int r = 0; r < t.RowsPerColumn[c]; r++)
            {
                col.RowDefinitions.Add(new RowDefinition());
                var cell = new Border { CornerRadius = new CornerRadius(1.5), Margin = new Thickness(1) };
                cell.SetResourceReference(Border.BackgroundProperty, highlighted ? "E3AccentBrush" : "TextFillColorSecondaryBrush");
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
        LayoutButton.Content = BuildThumb(t, 24, 16, true); // układ: miniatura układu ma zawsze 24x16
        LayoutButton.ToolTip = LayoutTip(t.DisplayName);
    }

    void LayoutButton_Click(object sender, RoutedEventArgs e)
    {
        var current = CurrentWorkspace.Template;
        var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 4 };
        foreach (var t in LayoutTemplates.All)
        {
            bool active = t.Id == current;
            var stack = new StackPanel();
            stack.Children.Add(BuildThumb(t, 60, 38, active));
            var label = new TextBlock
            {
                Text = t.DisplayName,
                FontSize = 12,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 5, 0, 0),
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            stack.Children.Add(label);

            var btn = new Button
            {
                Content = stack,
                Margin = new Thickness(3),
                Padding = active ? new Thickness(7, 7, 7, 5) : new Thickness(8, 8, 8, 6), // z grubszą ramką kafelek ma tę samą wielkość
                HorizontalAlignment = HorizontalAlignment.Stretch,
                BorderThickness = new Thickness(active ? 2 : 1),
            };
            if (active) btn.SetResourceReference(Control.BorderBrushProperty, "E3AccentTextBrush");
            var id = t.Id;
            btn.Click += (_, _) =>
            {
                if (_layoutPopup != null) _layoutPopup.IsOpen = false;
                ApplyTemplate(id);
            };
            grid.Children.Add(btn);
        }

        var hint = new TextBlock
        {
            Text = L.T("Ctrl+Shift+← / → przełącza układy po kolei"),
            FontSize = 11,
            Margin = new Thickness(4, 8, 4, 0),
        };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");

        var reset = new Button
        {
            Content = L.T("Przywróć domyślne rozmiary paneli"),
            ToolTip = L.T("Równe kolumny i wiersze w bieżącym układzie"),
            Margin = new Thickness(3, 6, 3, 0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        reset.Click += (_, _) =>
        {
            if (_layoutPopup != null) _layoutPopup.IsOpen = false;
            ResetLayoutSizes();
        };

        var panel = new StackPanel();
        panel.Children.Add(grid);
        panel.Children.Add(reset);
        panel.Children.Add(hint);

        var border = new Border
        {
            Child = panel,
            Padding = new Thickness(8),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
        };
        border.SetResourceReference(Border.BackgroundProperty, "ApplicationBackgroundBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");

        _layoutPopup = new System.Windows.Controls.Primitives.Popup
        {
            PlacementTarget = LayoutButton,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
            StaysOpen = false,
            AllowsTransparency = true,
            Child = border,
        };
        _layoutPopup.IsOpen = true;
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

    void ApplyTemplate(string templateId)
    {
        var ws = CurrentWorkspace;
        if (ws.Template == templateId) return;

        int activeIndex = 0;
        if (CurrentView is { } oldView && oldView.Active != null)
            activeIndex = Math.Max(0, oldView.Panes.IndexOf(oldView.Active));

        ws.Template = templateId;
        ws.ColumnSizes.Clear();
        ws.RowSizes.Clear();
        RebuildView(ws);
        if (CurrentView is { } view && view.Panes.Count > 0)
        {
            var pane = view.Panes[Math.Min(activeIndex, view.Panes.Count - 1)];
            SetActivePane(view, pane);
            Dispatcher.InvokeAsync(() => pane.FocusList(), DispatcherPriority.Input);
        }
        ScheduleSave();
        SetStatus(L.T($"Układ: {LayoutTemplates.Get(templateId).DisplayName}"));
    }

    // =====================================================================
    // Ustawienia
    // =====================================================================

    void Settings_Click(object sender, RoutedEventArgs e)
    {
        var cm = new ContextMenu { PlacementTarget = SettingsButton, Placement = PlacementMode.Bottom };
        // Baza hostów na górze i pogrubiona (jak w menu „Hosty”): hasło główne i kopie zapasowe nie mogą umknąć.
        var vault = new MenuItem { Header = HostsVaultUi.MenuHeader, FontWeight = FontWeights.SemiBold };
        vault.Click += (_, _) => HostsVaultUi.Show(this);
        cm.Items.Add(vault);
        cm.Items.Add(new Separator());
        // Motyw, język, integracja z Windows, okno postępu i menu kontekstowe: jedno okno zamiast długiego menu.
        var settings = new MenuItem { Header = L.T("Ustawienia programu…") };
        settings.Click += (_, _) => ShowProgramSettings();
        cm.Items.Add(settings);
        var analysis = new MenuItem { Header = L.T("Widok analityka: co liczyć samo") };
        analysis.Items.Add(new MenuItem { Header = L.T("Sumy kontrolne, podpisy i entropia. Pozostałe pliki policzysz klawiszem F9."), IsEnabled = false });
        var limit = new MenuItem { Header = L.T($"Tylko pliki do {Cfg.AnalystMaxFileSizeMb} MB…") };
        limit.Click += (_, _) =>
        {
            static int? Megabytes(string text) => int.TryParse(text.Trim(), out var n) && n is >= 1 and <= 100_000 ? n : null;
            var dlg = new InputDialog(L.T("Widok analityka"), L.T("Największy plik liczony samoczynnie, w MB. Większe policzysz klawiszem F9:"), Cfg.AnalystMaxFileSizeMb.ToString(),
                ok: L.T("Zapisz"), check: text => Megabytes(text) == null ? L.T("Wpisz liczbę od 1 do 100000.") : null) { Owner = this };
            if (dlg.ShowDialog() != true || Megabytes(dlg.Value) is not { } mb) return;
            Cfg.AnalystMaxFileSizeMb = mb;
            ScheduleSave();
            SetStatus(L.T($"Widok analityka liczy samoczynnie pliki do {mb} MB"));
        };
        var net = new MenuItem { Header = L.T("Także na dyskach sieciowych (pobiera całe pliki przez sieć)"), IsCheckable = true, IsChecked = Cfg.AnalystAutoOnNetwork };
        net.Click += (_, _) =>
        {
            Cfg.AnalystAutoOnNetwork = net.IsChecked;
            ScheduleSave();
        };
        var removable = new MenuItem { Header = L.T("Także na dyskach USB, kartach i płytach (czyta całe pliki)"), IsCheckable = true, IsChecked = Cfg.AnalystAutoOnRemovable };
        removable.Click += (_, _) =>
        {
            Cfg.AnalystAutoOnRemovable = removable.IsChecked;
            ScheduleSave();
        };
        analysis.Items.Add(limit);
        analysis.Items.Add(net);
        analysis.Items.Add(removable);
        cm.Items.Add(analysis);

        var firstRun = new MenuItem { Header = L.T("Kreator pierwszego uruchomienia…") };
        firstRun.Click += (_, _) => ShowFirstRun(firstRun: false);
        cm.Items.Add(firstRun);
        var shortcuts = new MenuItem { Header = L.T("Skróty klawiszowe…"), InputGestureText = Keys.Label(Cmd.Shortcuts) };
        shortcuts.Click += (_, _) => ShortcutsDialog.ShowFor(this, ScheduleSave);
        cm.Items.Add(shortcuts);
        var palette = new MenuItem { Header = L.T("Paleta poleceń"), InputGestureText = Keys.Label(Cmd.Palette) };
        palette.Click += (_, _) => ShowPalette();
        cm.Items.Add(palette);
        var recommended = new MenuItem { Header = L.T("Polecane programy…") };
        recommended.Click += (_, _) => ShowRecommended();
        cm.Items.Add(recommended);
        cm.Items.Add(BuildUpdatesMenu());

        cm.Items.Add(new Separator());
        var open = new MenuItem { Header = L.T("Otwórz folder konfiguracji") };
        open.Click += (_, _) =>
        {
            Directory.CreateDirectory(ConfigService.Dir);
            Process.Start(new ProcessStartInfo(ConfigService.Dir) { UseShellExecute = true });
        };
        cm.Items.Add(open);
        var report = new MenuItem { Header = L.T("Zgłoś błąd…") };
        report.Click += (_, _) => new BugReportDialog { Owner = this }.Show();
        cm.Items.Add(report);
        var help = new MenuItem { Header = L.T("Pomoc - jak korzystać…") };
        help.Click += (_, _) => new HelpDialog { Owner = this }.Show();
        cm.Items.Add(help);
        cm.IsOpen = true;
    }
}
