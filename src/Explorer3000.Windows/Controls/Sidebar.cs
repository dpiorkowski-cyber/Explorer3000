using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Explorer3000.Dialogs;
using Explorer3000.Models;
using Explorer3000.Services;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;
using SymbolIcon = Wpf.Ui.Controls.SymbolIcon;

namespace Explorer3000.Controls;

/// <summary>
/// Pasek po lewej. U góry rozwijane sekcje: Ten komputer (dyski lokalne), folder użytkownika, Chmura
/// (OneDrive, iCloud, Proton Drive, Google Drive…), Sieć (zmapowane dyski i dodane lokalizacje) oraz
/// WSL i kontenery. Na dole, zawsze widoczne i oddzielone belką: Przypięte (zwijane, jak „Synchronizacja”
/// w prawym panelu). Kliknięcie otwiera folder w aktywnym panelu. Na każdy folder można upuszczać pliki.
/// </summary>
public sealed partial class Sidebar : UserControl
{
    public event Action<string>? NavigateRequested;
    public event Action<string>? OpenInNewWorkspaceRequested;
    public event Action? ConfigChanged;

    readonly AppConfig _cfg;
    readonly StackPanel _rows = new();
    readonly StackPanel _pinRows = new();
    readonly Grid _root = new();
    readonly Grid _layout = new();
    readonly RowDefinition _topRow = new();
    readonly RowDefinition _pinRow = new();
    readonly GridSplitter _splitter;
    readonly ScrollViewer _pinScroll;
    readonly TextBlock _pinChevron = new() { FontSize = 11, Width = 14, VerticalAlignment = VerticalAlignment.Center };
    readonly Popup _dragPopup;
    readonly TextBlock _dragText;

    List<DriveList.Drive> _drives = new();
    List<Place> _cloud = new();
    List<Place> _wsl = new();
    List<Network.MappedDrive> _mapped = new();

    /// <summary>
    /// Pasek w oknie wyboru folderu (<see cref="Dialogs.FolderPickerDialog"/>): te same sekcje i zwijanie,
    /// bez menu kontekstowych; klik w host otwiera jego pliki (host bez plików jest wyszarzony).
    /// </summary>
    public bool PickerMode { get; }

    /// <summary>W trybie okna wyboru: czy pokazywać sekcję „Hosty” (wybór folderu na serwerze).</summary>
    readonly bool _showHosts = true;

    public Sidebar(AppConfig cfg) : this(cfg, picker: false, hosts: true) { }

    public Sidebar(AppConfig cfg, bool picker, bool hosts)
    {
        _cfg = cfg;
        PickerMode = picker;
        _showHosts = hosts;
        if (picker) PreviewMouseRightButtonUp += (_, e) =>
        {
            // Menu kontekstowe (usuń, odepnij, mapuj…) nie należą do okna wyboru; pole szukania zachowuje swoje.
            if (e.OriginalSource is not DependencyObject d || Visuals.FindAncestor<TextBox>(d) == null) e.Handled = true;
        };

        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _rows,
            Padding = new Thickness(4, 0, 4, 6),
        };

        // Nagłówek „Miejsca” nad sekcjami, jak „Przypięte” niżej i „Ulubione” / „Synchronizacja” po prawej.
        var placesTitle = new TextBlock { Text = L.T("Miejsca"), FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        placesTitle.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        // Po prawej: zwiń / rozwiń wszystkie sekcje naraz.
        var placesHeader = new DockPanel { Margin = new Thickness(12, 6, 8, 4), LastChildFill = true };
        var expandAll = HeaderIcon(SymbolRegular.ArrowMaximizeVertical24, L.T("Rozwiń wszystkie sekcje"), () => SetAllSections(true));
        var collapseAll = HeaderIcon(SymbolRegular.ArrowMinimizeVertical24, L.T("Zwiń wszystkie sekcje"), () => SetAllSections(false));
        DockPanel.SetDock(expandAll, Dock.Right);
        DockPanel.SetDock(collapseAll, Dock.Right);
        placesHeader.Children.Add(expandAll);
        placesHeader.Children.Add(collapseAll);
        placesHeader.Children.Add(placesTitle);
        // Zielony pasek nad „Miejscami”, jak nad „Ulubionymi”.
        var placesBar = new Border { Height = 5, Margin = new Thickness(6, 6, 6, 0), CornerRadius = new CornerRadius(2) };
        placesBar.SetResourceReference(Border.BackgroundProperty, "E3AccentBrush");
        var placesBlock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(placesBar, Dock.Top);
        DockPanel.SetDock(placesHeader, Dock.Top);
        placesBlock.Children.Add(placesBar);
        placesBlock.Children.Add(placesHeader);
        placesBlock.Children.Add(scroll);

        // Dwa okienka jedno nad drugim: sekcje | belka | Przypięte (zwijane do nagłówka na dole).
        _layout.RowDefinitions.Add(_topRow);
        _layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _layout.RowDefinitions.Add(_pinRow);
        _layout.Children.Add(placesBlock);

        _splitter = new GridSplitter
        {
            Height = 5,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ResizeDirection = GridResizeDirection.Rows,
            ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            Cursor = Cursors.SizeNS,
            Margin = new Thickness(6, 2, 6, 2),
            ToolTip = L.T("Przeciągnij, żeby zmienić podział"),
        };
        _splitter.SetResourceReference(BackgroundProperty, "E3AccentBrush");
        _splitter.DragCompleted += (_, _) =>
        {
            double total = _topRow.ActualHeight + _pinRow.ActualHeight;
            if (total <= 0) return;
            _cfg.SidebarPinnedRatio = Math.Clamp(_pinRow.ActualHeight / total, 0.12, 0.85);
            ApplyPinnedLayout();
            ConfigChanged?.Invoke();
        };
        Grid.SetRow(_splitter, 1);
        _layout.Children.Add(_splitter);

        _pinScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _pinRows,
            Padding = new Thickness(4, 0, 4, 6),
        };
        var pinBlock = new DockPanel { LastChildFill = true };
        var pinHeader = BuildPinnedHeader();
        DockPanel.SetDock(pinHeader, Dock.Top);
        pinBlock.Children.Add(pinHeader);
        pinBlock.Children.Add(_pinScroll);
        Grid.SetRow(pinBlock, 2);
        _layout.Children.Add(pinBlock);
        ApplyPinnedLayout();

        _dragText = new TextBlock { Foreground = Look.OnAccent, FontWeight = FontWeights.SemiBold };
        var labelBorder = new Border { CornerRadius = new CornerRadius(5), Padding = new Thickness(9, 4, 9, 4), Child = _dragText };
        labelBorder.SetResourceReference(Border.BackgroundProperty, "E3AccentBrush");
        _dragPopup = new Popup
        {
            PlacementTarget = _root,
            Placement = PlacementMode.Relative,
            AllowsTransparency = true,
            IsHitTestVisible = false,
            StaysOpen = true,
            Child = labelBorder,
        };

        _root.Children.Add(_layout);
        _root.Children.Add(_dragPopup);

        var frame = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1.5),
            Margin = new Thickness(3),
            Child = _root,
        };
        frame.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        frame.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        Content = frame;

        DragLeave += (_, _) => HideLabel();
        FilePane.AnyDragFinished += HideLabel;
        InitHosts();
        FolderProbe.Shared.Changed += OnFoldersChanged;
        if (!picker) InitShares();
        if (picker) Unloaded += (_, _) => Detach();

        Rebuild();
        RefreshDrives();
    }

    // =====================================================================
    // Przypięte - API dla reszty aplikacji
    // =====================================================================

    public bool IsPinned(string path) => _cfg.Pinned.Any(p => PinnedPath.Same(p.Path, path));

    public void Pin(string path)
    {
        if (IsPinned(path) || !(IsNetwork(path) || FolderProbe.Exists(path)) || PinnedPath.ForSaving(path) is not { } saved) return;
        _cfg.Pinned.Add(new PinnedFolder { Path = saved });
        Rebuild();
        ConfigChanged?.Invoke();
    }

    public void Unpin(string path)
    {
        if (_cfg.Pinned.RemoveAll(p => PinnedPath.Same(p.Path, path)) > 0)
        {
            Rebuild();
            ConfigChanged?.Invoke();
        }
    }

    /// <summary>Wczytuje dyski, chmury, WSL i dyski sieciowe w tle (dyski sieciowe potrafią odpowiadać wolno).</summary>
    public async void RefreshDrives()
    {
        try
        {
            (_drives, _cloud, _wsl, _mapped) = await Task.Run(() => (DriveList.Get(), Places.Cloud(), Places.Wsl(), Network.MappedDrives()));
            foreach (var d in _drives) ShellPathIcons.Forget(d.Root);
            Rebuild();
        }
        catch { }
    }

    /// <summary>
    /// Ścieżka sieciowa (UNC, także WSL). Nie sprawdzamy jej istnienia przy budowaniu paska ani przed
    /// nawigacją: niedostępny serwer odpowiada po kilkunastu sekundach, a <c>\\wsl.localhost</c> uruchamia WSL.
    /// Panel sprawdza ją sam w tle i w razie potrzeby prosi o zalogowanie.
    /// </summary>
    // Także folder na serwerze (sftp://…): łączy się dopiero panel, tam też jest pytanie o hasło i powód, gdy się nie uda.
    static bool IsNetwork(string path) => path.StartsWith(@"\\", StringComparison.Ordinal) || RemotePath.IsRemote(path);

    // FolderProbe: dysk pytany w tle - odłączony dysk sieciowy z literą też potrafi trzymać odpowiedź.
    static bool Available(string path) => KnownPaths.IsThisPc(path) || IsNetwork(path) || FolderProbe.Exists(path);

    int _foldersPosted;

    /// <summary>Spóźniona albo zmieniona odpowiedź dysku: pasek rysuje się od nowa (raz na kilka zgłoszeń).</summary>
    void OnFoldersChanged()
    {
        if (System.Threading.Interlocked.Exchange(ref _foldersPosted, 1) != 0) return;
        Dispatcher.InvokeAsync(() =>
        {
            _foldersPosted = 0;
            Rebuild();
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    /// <summary>Niedostępna pozycja menu mówi dlaczego.</summary>
    static string Why(string header, string? blocked) => blocked == null ? header : $"{header} ({blocked})";

    /// <summary>Coś się nie udało: powód i przycisk, który robi następny krok.</summary>
    internal static void Problem(FrameworkElement over, string title, string text, string button, Action run)
    {
        ErrorLog.WriteShown(text);
        if (Window.GetWindow(over) is not { } owner) App.Ops.Warn(text);
        else if (Dialogs.ChoiceDialog.Ask(owner, title, SystemMessages.Explain(text), button, L.T("Zamknij")) == 0) run();
    }

    IntPtr OwnerHandle => Window.GetWindow(this) is { } w ? new System.Windows.Interop.WindowInteropHelper(w).Handle : IntPtr.Zero;

    /// <summary>Mała ikona w nagłówku „Miejsca” (szara, jaśniejsza pod kursorem).</summary>
    internal static FrameworkElement HeaderIcon(SymbolRegular symbol, string tip, Action click)
    {
        var icon = new Wpf.Ui.Controls.SymbolIcon
        {
            Symbol = symbol, FontSize = 14, Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand, ToolTip = tip,
        };
        icon.SetResourceReference(Control.ForegroundProperty, "TextFillColorSecondaryBrush");
        icon.MouseEnter += (_, _) => icon.SetResourceReference(Control.ForegroundProperty, "TextFillColorPrimaryBrush");
        icon.MouseLeave += (_, _) => icon.SetResourceReference(Control.ForegroundProperty, "TextFillColorSecondaryBrush");
        icon.MouseLeftButtonDown += (_, e) => e.Handled = true;
        icon.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            click();
        };
        return icon;
    }

    /// <summary>Zwiń / rozwiń wszystkie sekcje „Miejsc” (Ten komputer, folder użytkownika, Chmura, Sieć, Hosty, WSL).</summary>
    void SetAllSections(bool open)
    {
        _cfg.SidebarThisPcExpanded = _cfg.SidebarUserExpanded = _cfg.SidebarCloudExpanded =
            _cfg.SidebarNetworkExpanded = _cfg.SidebarHostsExpanded = _cfg.SidebarVirtualExpanded = _cfg.SidebarSharesExpanded = open;
        Rebuild();
        ConfigChanged?.Invoke();
    }

    /// <summary>Rozwinięta: podział według belki. Zwinięta: tylko nagłówek „Przypięte” na dole paska.</summary>
    void ApplyPinnedLayout()
    {
        bool open = !_cfg.SidebarPinnedCollapsed;
        _topRow.Height = new GridLength(open ? 1 - _cfg.SidebarPinnedRatio : 1, GridUnitType.Star);
        _pinRow.Height = open ? new GridLength(_cfg.SidebarPinnedRatio, GridUnitType.Star) : GridLength.Auto;
        // układ: sekcję zwija i rozwija tylko użytkownik (klik w nagłówek, „Nowa grupa”), nic nad nagłówkiem się nie przesuwa
        _splitter.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        _pinScroll.Visibility = open ? Visibility.Visible : Visibility.Collapsed; // układ: jak wyżej, klik użytkownika w nagłówek
        _pinChevron.Text = open ? "▾" : "▸"; // układ: znaczek ma stałą szerokość 14
    }

    /// <summary>
    /// Nagłówek „Przypięte”: kliknięcie zwija i rozwija, prawy klik - nowa grupa i zwijanie grup,
    /// upuszczony folder zostaje przypięty (bez grupy), przeciągnięty przypięty / grupa idzie na najwyższy poziom.
    /// </summary>
    FrameworkElement BuildPinnedHeader()
    {
        var header = new TextBlock { Text = L.T("Przypięte"), FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        header.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        _pinChevron.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        var title = new StackPanel { Orientation = Orientation.Horizontal };
        title.Children.Add(_pinChevron);
        title.Children.Add(header);
        // Ikony jak w Synchronizacji i Ulubionych: rozwiń / zwiń wszystkie grupy, nowa grupa.
        var icons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Arrow };
        foreach (var icon in new[]
                 {
                     HeaderIcon(SymbolRegular.ArrowMaximizeVertical24, L.T("Rozwiń wszystkie grupy"), () => SetAllPinGroups(false)),
                     HeaderIcon(SymbolRegular.ArrowMinimizeVertical24, L.T("Zwiń wszystkie grupy"), () => SetAllPinGroups(true)),
                     HeaderIcon(SymbolRegular.FolderAdd24, L.T("Nowa grupa…"), () => NewPinGroup("")),
                 })
        {
            icon.Margin = new Thickness(4, 0, 4, 0);
            icons.Children.Add(icon);
        }
        var line = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(icons, Dock.Right);
        line.Children.Add(icons);
        line.Children.Add(title);
        var box = new Border { Child = line, Background = Brushes.Transparent, Padding = new Thickness(8, 6, 6, 4), Cursor = Cursors.Hand, ToolTip = L.T("Zwiń / rozwiń\nPrawy klik: nowa grupa, zwiń / rozwiń grupy") };
        box.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            _cfg.SidebarPinnedCollapsed = !_cfg.SidebarPinnedCollapsed;
            ApplyPinnedLayout();
            ConfigChanged?.Invoke();
        };
        box.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            ShowPinnedHeaderMenu(box);
        };
        AttachPinTarget(box, PinDrop.Header, "");
        return box;
    }

    // =====================================================================
    // Budowanie listy
    // =====================================================================

    public void Rebuild()
    {
        // układ: lista stałej wielkości przewijana w środku, wiersze mają jedną wysokość
        _rows.Children.Clear();
        _orderOf.Clear();
        _sectionKeys.Clear();

        // --- Ten komputer + dyski
        bool pcOpen = _cfg.SidebarThisPcExpanded;
        var pcRow = MakeRow(0, L.T("Ten komputer"), null, SymbolRegular.Desktop24, pcOpen, v =>
        {
            _cfg.SidebarThisPcExpanded = v;
            Rebuild();
            ConfigChanged?.Invoke();
        });
        AttachNavigation(pcRow, KnownPaths.ThisPc, pinnable: false);
        _rows.Children.Add(pcRow);
        if (pcOpen)
        {
            // Dyski sieciowe są w „Sieć”, a dysk Google Drive w „Chmura” (w widoku „Ten komputer” są wszystkie).
            AddSection("pc", _drives.Where(d => d.Type != DriveType.Network && !_cloud.Any(c => !c.Offline && PathUtil.SamePath(c.Path, d.Root)))
                .Select(d => (d.Root, (Func<Border>)(() =>
                {
                    var row = MakeRow(1, d.DisplayName, ShellPathIcons.Get(d.Root), null, null, null);
                    AttachNavigation(row, d.Root, pinnable: true);
                    AttachFileDrop(row, d.Root, d.DisplayName);
                    return row;
                }))));
        }

        // --- Folder użytkownika
        bool userOpen = _cfg.SidebarUserExpanded;
        var userRow = MakeRow(0, Environment.UserName, ShellPathIcons.Get(KnownPaths.Profile), null, userOpen, v =>
        {
            _cfg.SidebarUserExpanded = v;
            Rebuild();
            ConfigChanged?.Invoke();
        });
        AttachNavigation(userRow, KnownPaths.Profile, pinnable: true);
        AttachFileDrop(userRow, KnownPaths.Profile, Environment.UserName);
        _rows.Children.Add(userRow);
        if (userOpen)
        {
            var children = new (string Name, string Path)[]
            {
                ("AppData", KnownPaths.AppData),
                (L.T("Pobrane"), KnownPaths.Downloads),
                (L.T("Pulpit"), KnownPaths.Desktop),
                (L.T("Dokumenty"), KnownPaths.Documents),
                (L.T("Obrazy"), KnownPaths.Pictures),
                (L.T("Muzyka"), KnownPaths.Music),
                (L.T("Wideo"), KnownPaths.Videos),
            };
            AddSection("user", children.Where(c => !string.IsNullOrEmpty(c.Path) && FolderProbe.Exists(c.Path))
                .Select(c => (c.Path, (Func<Border>)(() =>
                {
                    var row = MakeRow(1, c.Name, ShellPathIcons.Get(c.Path), null, null, null);
                    AttachNavigation(row, c.Path, pinnable: true);
                    AttachFileDrop(row, c.Path, c.Name);
                    return row;
                }))));
        }

        // --- Chmura
        if (_cloud.Count > 0)
        {
            bool open = _cfg.SidebarCloudExpanded;
            _rows.Children.Add(SectionRow(L.T("Chmura"), SymbolRegular.Cloud24, open, v => _cfg.SidebarCloudExpanded = v));
            if (open)
            {
                AddSection("cloud", _cloud.Select(c => (c.Key, (Func<Border>)(() =>
                {
                    if (c.Offline)
                    {
                        var off = MakeRow(1, c.Name + " (offline)", null, SymbolRegular.CloudOff24, null, null,
                            tooltip: L.T($"{c.Name} nie jest uruchomiony.\nKliknij, aby go uruchomić - dysk pojawi się na liście po chwili."));
                        off.Opacity = 0.55;
                        off.MouseLeftButtonUp += (_, e) =>
                        {
                            e.Handled = true;
                            LaunchCloud(c);
                        };
                        off.MouseRightButtonUp += (_, e) =>
                        {
                            e.Handled = true;
                            var cm = new ContextMenu { PlacementTarget = off, Placement = PlacementMode.MousePoint };
                            var run = new MenuItem { Header = L.T($"Uruchom {c.Name}") };
                            run.Click += (_, _) => LaunchCloud(c);
                            cm.Items.Add(run);
                            AddOrderMenu(cm, off);
                            cm.IsOpen = true;
                        };
                        return off;
                    }
                    var row = MakeRow(1, c.Name, ShellPathIcons.Get(c.Path), null, null, null, tooltip: c.Path);
                    AttachNavigation(row, c.Path, pinnable: true);
                    AttachFileDrop(row, c.Path, c.Name);
                    return row;
                }))));
            }
        }

        // --- Sieć
        {
            bool open = _cfg.SidebarNetworkExpanded;
            var netRow = SectionRow(L.T("Sieć"), SymbolRegular.Globe24, open, v => _cfg.SidebarNetworkExpanded = v);
            netRow.MouseRightButtonUp += (_, e) =>
            {
                e.Handled = true;
                ShowNetworkAddMenu(netRow);
            };
            // „+” w linii nagłówka (jak w Synchronizacji) zamiast wiersza „Dodaj…” pod listą.
            AddHeaderIcon(netRow, SymbolRegular.Add24, L.T("Mapuj dysk sieciowy albo dodaj lokalizację (np. \\\\nas\\dane)"), () => ShowNetworkAddMenu(netRow));
            _rows.Children.Add(netRow);
            if (open)
            {
                var items = _mapped.Select(m => ("drive:" + m.Letter, (Func<Border>)(() =>
                {
                    var row = MakeRow(1, m.DisplayName, m.Connected ? ShellPathIcons.Get(m.Root) : null,
                        m.Connected ? null : SymbolRegular.PlugDisconnected24, null, null,
                        tooltip: m.Connected ? L.T($"{m.Remote}\nDysk sieciowy {m.Letter}") : L.T($"{m.Remote}\nOdłączony - kliknij, aby połączyć"));
                    if (!m.Connected) row.Opacity = 0.6;
                    AttachMappedDrive(row, m);
                    if (m.Connected) AttachFileDrop(row, m.Root, m.DisplayName);
                    return row;
                }))).Concat(_cfg.NetworkPlaces.Select(place => (place, (Func<Border>)(() =>
                {
                    var name = Network.IsServerRoot(place) ? place.TrimStart('\\') : Network.ShareName(place);
                    var row = MakeRow(1, name, null, Network.IsServerRoot(place) ? SymbolRegular.Server24 : SymbolRegular.FolderGlobe20, null, null, tooltip: place);
                    AttachNavigation(row, place, pinnable: !Network.IsServerRoot(place), networkPlace: place);
                    if (!Network.IsServerRoot(place)) AttachFileDrop(row, place, name);
                    return row;
                }))));
                AddSection("net", items);
            }
        }

        // Zapisane wyszukiwania (z menu „Filtry” przy polu szukania); bez nich sekcji nie ma.
        if (!PickerMode) AddSearchesSection();

        // --- Hosty (serwery SFTP/FTP, terminal SSH, pulpit zdalny…) - Sidebar.Hosts.cs
        if (_showHosts) AddHostsSection();

        // --- Udostępnione (foldery w sieci lokalnej) - Sidebar.Shares.cs; nie w oknie wyboru folderu
        if (!PickerMode) AddSharesSection();

        // --- WSL i kontenery
        if (_wsl.Count > 0)
        {
            bool open = _cfg.SidebarVirtualExpanded;
            _rows.Children.Add(SectionRow(L.T("WSL i kontenery"), SymbolRegular.Box24, open, v => _cfg.SidebarVirtualExpanded = v));
            if (open)
            {
                AddSection("wsl", _wsl.Select(w => (w.Path, (Func<Border>)(() =>
                {
                    var row = MakeRow(1, w.Name, null, w.Name.StartsWith("docker", StringComparison.OrdinalIgnoreCase) ? SymbolRegular.Cube24 : SymbolRegular.WindowConsole20, null, null,
                        tooltip: L.T($"{w.Path}\nOtwarcie uruchamia system w WSL, jeśli nie działa"));
                    AttachNavigation(row, w.Path, pinnable: true);
                    AttachFileDrop(row, w.Path, w.Name);
                    return row;
                }))));
            }
        }

        RebuildPinned();
    }

    // =====================================================================
    // Kolejność elementów w sekcjach (przeciąganie i „Przesuń wyżej / niżej”)
    // =====================================================================

    const string ItemFormat = "Explorer3000.SidebarItem";

    /// <summary>Klucze elementów sekcji w kolejności wyświetlania (do przesuwania).</summary>
    readonly Dictionary<string, List<string>> _sectionKeys = new();

    /// <summary>Wiersz → (sekcja, klucz) - dla menu kontekstowego i upuszczania.</summary>
    readonly Dictionary<Border, (string Section, string Key)> _orderOf = new();

    Point _itemPress;
    Border? _itemPressRow;

    /// <summary>
    /// Elementy sekcji w kolejności użytkownika: najpierw te zapamiętane (w zapisanej kolejności),
    /// potem nowe, w kolejności naturalnej.
    /// </summary>
    /// <summary>
    /// Sekcje paska bocznego jako listy folderów (dla paska przy oknach otwierania i zapisu), w kolejności użytkownika,
    /// bez względu na to, czy sekcja jest rozwinięta. Tylko lokalizacje, do których da się przejść.
    /// </summary>
    public IReadOnlyList<(string Title, IReadOnlyList<(string Name, string Path)> Items)> PlaceGroups()
    {
        List<(string Name, string Path)> Ordered(string section, IEnumerable<(string Key, string Name, string Path)> items)
        {
            var list = items.ToList();
            if (_cfg.SidebarOrder.TryGetValue(section, out var saved) && saved.Count > 0)
            {
                int Rank(string key)
                {
                    int i = saved.FindIndex(s => s.Equals(key, StringComparison.OrdinalIgnoreCase));
                    return i < 0 ? int.MaxValue : i;
                }
                list = list.Select((x, i) => (x, i)).OrderBy(t => Rank(t.x.Key)).ThenBy(t => t.i).Select(t => t.x).ToList();
            }
            return list.Select(x => (x.Name, x.Path)).ToList();
        }

        var groups = new List<(string, IReadOnlyList<(string, string)>)>
        {
            (L.T("Ten komputer"), Ordered("pc", _drives.Where(d => d.Type != DriveType.Network && !_cloud.Any(c => !c.Offline && PathUtil.SamePath(c.Path, d.Root)))
                .Select(d => (d.Root, d.DisplayName, d.Root)))),
            (Environment.UserName, new[]
                {
                    (Environment.UserName, KnownPaths.Profile),
                    (L.T("Pobrane"), KnownPaths.Downloads),
                    (L.T("Pulpit"), KnownPaths.Desktop),
                    (L.T("Dokumenty"), KnownPaths.Documents),
                    (L.T("Obrazy"), KnownPaths.Pictures),
                    (L.T("Muzyka"), KnownPaths.Music),
                    (L.T("Wideo"), KnownPaths.Videos),
                }.Where(c => !string.IsNullOrEmpty(c.Item2) && FolderProbe.Exists(c.Item2)).ToList()),
            (L.T("Chmura"), Ordered("cloud", _cloud.Where(c => !c.Offline).Select(c => (c.Key, c.Name, c.Path)))),
            (L.T("Sieć"), Ordered("net", _mapped.Where(m => m.Connected).Select(m => ("drive:" + m.Letter, m.DisplayName, m.Root))
                .Concat(_cfg.NetworkPlaces.Where(p => !Network.IsServerRoot(p)).Select(p => (p, Network.ShareName(p), p))))),
            (L.T("WSL i kontenery"), Ordered("wsl", _wsl.Select(w => (w.Path, w.Name, w.Path)))),
        };
        return groups.Where(g => g.Item2.Count > 0).ToList();
    }

    void AddSection(string section, IEnumerable<(string Key, Func<Border> Build)> items)
    {
        var list = items.ToList();
        if (_cfg.SidebarOrder.TryGetValue(section, out var saved) && saved.Count > 0)
        {
            int Rank(string key)
            {
                int i = saved.FindIndex(s => s.Equals(key, StringComparison.OrdinalIgnoreCase));
                return i < 0 ? int.MaxValue : i;
            }
            list = list.Select((x, i) => (x, i)).OrderBy(t => Rank(t.x.Key)).ThenBy(t => t.i).Select(t => t.x).ToList();
        }
        _sectionKeys[section] = list.Select(x => x.Key).ToList();
        foreach (var (key, build) in list)
        {
            var row = build();
            AttachOrder(row, section, key);
            _rows.Children.Add(row);
        }
    }

    /// <summary>Przenosi element sekcji na miejsce <paramref name="to"/> i zapamiętuje całą kolejność sekcji.</summary>
    void MoveItem(string section, string key, int to)
    {
        if (!_sectionKeys.TryGetValue(section, out var keys)) return;
        int from = keys.FindIndex(k => k.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (from < 0 || to < 0 || to >= keys.Count || from == to) return;
        var order = keys.ToList();
        order.RemoveAt(from);
        order.Insert(to, key);
        _cfg.SidebarOrder[section] = order;
        Rebuild();
        ConfigChanged?.Invoke();
    }

    /// <summary>„Przesuń wyżej / niżej” w menu elementu sekcji (pomija wiersze bez kolejności).</summary>
    void AddOrderMenu(ContextMenu cm, Border row)
    {
        if (!_orderOf.TryGetValue(row, out var o) || !_sectionKeys.TryGetValue(o.Section, out var keys) || keys.Count < 2) return;
        int i = keys.FindIndex(k => k.Equals(o.Key, StringComparison.OrdinalIgnoreCase));
        cm.Items.Add(new Separator());
        var up = new MenuItem { Header = Why(L.T("Przesuń wyżej"), i > 0 ? null : L.T("już pierwszy")), IsEnabled = i > 0 };
        up.Click += (_, _) => MoveItem(o.Section, o.Key, i - 1);
        var down = new MenuItem { Header = Why(L.T("Przesuń niżej"), i < keys.Count - 1 ? null : L.T("już ostatni")), IsEnabled = i < keys.Count - 1 };
        down.Click += (_, _) => MoveItem(o.Section, o.Key, i + 1);
        cm.Items.Add(up);
        cm.Items.Add(down);
    }

    /// <summary>Przeciąganie elementu w obrębie jego sekcji: kreska nad albo pod wierszem docelowym, jak w panelu ulubionych.</summary>
    void AttachOrder(Border row, string section, string key)
    {
        _orderOf[row] = (section, key);
        row.AllowDrop = true;

        row.PreviewMouseLeftButtonDown += (_, e) =>
        {
            _itemPress = e.GetPosition(this);
            _itemPressRow = row;
        };
        row.MouseMove += (_, e) =>
        {
            if (_itemPressRow != row || e.LeftButton != MouseButtonState.Pressed || _sectionKeys[section].Count < 2) return;
            var p = e.GetPosition(this);
            if (Math.Abs(p.X - _itemPress.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(p.Y - _itemPress.Y) < SystemParameters.MinimumVerticalDragDistance)
                return;
            _itemPressRow = null;
            try { DragDrop.DoDragDrop(row, new DataObject(ItemFormat, section + "\n" + key), DragDropEffects.Move); }
            finally { HideLabel(); }
        };
        row.PreviewMouseLeftButtonUp += (_, _) => _itemPressRow = null;

        int? From(DragEventArgs e)
        {
            if (e.Data.GetData(ItemFormat) is not string s) return null;
            var parts = s.Split('\n', 2);
            if (parts.Length != 2 || parts[0] != section) return null;
            int i = _sectionKeys[section].FindIndex(k => k.Equals(parts[1], StringComparison.OrdinalIgnoreCase));
            return i < 0 ? null : i;
        }
        void Hide() => DropLine.Show(row, 0);
        void Over(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(ItemFormat)) return;
            e.Handled = true;
            int target = _sectionKeys[section].FindIndex(k => k.Equals(key, StringComparison.OrdinalIgnoreCase));
            if (From(e) is not int from || from == target)
            {
                e.Effects = DragDropEffects.None;
                Hide();
                return;
            }
            e.Effects = DragDropEffects.Move;
            DropLine.Show(row, from > target ? 1 : 2);
        }
        row.DragEnter += Over;
        row.DragOver += Over;
        row.DragLeave += (_, _) => Hide();
        row.Drop += (_, e) =>
        {
            if (!e.Data.GetDataPresent(ItemFormat)) return;
            e.Handled = true;
            Hide();
            int target = _sectionKeys[section].FindIndex(k => k.Equals(key, StringComparison.OrdinalIgnoreCase));
            if (From(e) is int from && from != target && target >= 0)
            {
                var moved = _sectionKeys[section][from];
                Dispatcher.InvokeAsync(() => MoveItem(section, moved, target));
            }
        };
    }

    /// <summary>Program chmury jest wyłączony: uruchamia go i czeka (do minuty), aż pojawi się jego dysk.</summary>
    async void LaunchCloud(Place place)
    {
        try { Process.Start(new ProcessStartInfo(place.Launch!) { UseShellExecute = true }); }
        catch (Exception ex)
        {
            Problem(this, L.T("Chmura"), L.T($"Nie udało się uruchomić {place.Name}:\n{ex.Message}") + "\n\n" + L.T("Sprawdź, czy ten program jest zainstalowany, a potem spróbuj ponownie."),
                L.T("Spróbuj ponownie"), () => LaunchCloud(place));
            return;
        }
        App.Ops.Status(L.T($"Uruchamianie {place.Name}… dysk pojawi się na pasku po zalogowaniu programu."));
        for (int i = 0; i < 20; i++)
        {
            await Task.Delay(3000);
            var cloud = await Task.Run(Places.Cloud);
            var online = cloud.FirstOrDefault(c => c.Key == place.Key && !c.Offline);
            if (online == null) continue;
            RefreshDrives();
            NavigateRequested?.Invoke(online.Path);
            return;
        }
    }

    /// <summary>Nagłówek sekcji bez własnego folderu: kliknięcie zwija i rozwija.</summary>
    Border SectionRow(string text, SymbolRegular symbol, bool open, Action<bool> set)
    {
        void Toggle(bool v)
        {
            set(v);
            Rebuild();
            ConfigChanged?.Invoke();
        }
        var row = MakeRow(0, text, null, symbol, open, Toggle);
        row.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            Toggle(!open);
        };
        return row;
    }

    static readonly Brush ConnectedBrush = Look.Connected;

    /// <summary>
    /// Kropka stanu na końcu wiersza połączenia: zielona = sesja otwarta, szare kółko = nie połączono.
    /// Sprawdzana co 2 s, póki wiersz jest widoczny (łapie też sesję zamkniętą przez serwer i „Rozłącz”).
    /// </summary>
    static System.Windows.Shapes.Ellipse AddStatusDot(Border row, RemoteConnection c)
    {
        var dot = new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, StrokeThickness = 1.2, Margin = new Thickness(6, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center };
        var dock = (DockPanel)row.Child;
        DockPanel.SetDock(dot, Dock.Right);
        dock.Children.Insert(dock.Children.Count - 1, dot); // ostatnie dziecko (nazwa) wypełnia resztę
        bool? shown = null;
        void Update()
        {
            bool on = Remote.IsConnected(c);
            if (shown == on) return;
            shown = on;
            if (on)
            {
                dot.Fill = ConnectedBrush;
                dot.Stroke = ConnectedBrush;
            }
            else
            {
                dot.Fill = Brushes.Transparent;
                dot.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "TextFillColorTertiaryBrush");
            }
        }
        Update();
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) => Update();
        row.Loaded += (_, _) => { Update(); timer.Start(); };
        row.Unloaded += (_, _) => timer.Stop();
        return dot;
    }

    void ShowNetworkAddMenu(FrameworkElement anchor)
    {
        var cm = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };
        var map = new MenuItem { Header = L.T("Mapuj dysk sieciowy…") };
        map.Click += (_, _) =>
        {
            if (Network.ShowMapDialog(OwnerHandle)) RefreshDrives();
        };
        var place = new MenuItem { Header = L.T("Dodaj lokalizację sieciową…") };
        place.Click += (_, _) => AddNetworkPlace();
        cm.Items.Add(map);
        cm.Items.Add(place);
        cm.IsOpen = true; // serwery SFTP/FTP i klucze SSH są w sekcji „Hosty”
    }

    /// <summary>
    /// Adres serwera albo udziału (<c>\\nas</c>, <c>\\nas\dane</c>, także <c>smb://nas/dane</c>).
    /// Po dodaniu łączy (z oknem logowania, gdy trzeba) i otwiera w aktywnym panelu.
    /// </summary>
    void AddNetworkPlace()
    {
        var dlg = new InputDialog(L.T("Dodaj lokalizację sieciową"), L.T("Adres serwera albo udziału, np. \\\\nas albo \\\\nas\\dane:"), @"\\", ok: L.T("Dodaj"),
            check: text => ToUnc(text) == null ? L.T("To nie wygląda na adres sieciowy. Wpisz np. \\\\nas albo \\\\nas\\dane.") : null)
        {
            Owner = Window.GetWindow(this),
        };
        if (dlg.ShowDialog() != true) return;
        var unc = ToUnc(dlg.Value);
        if (unc == null) return;
        if (!_cfg.NetworkPlaces.Any(p => p.Equals(unc, StringComparison.OrdinalIgnoreCase)))
        {
            _cfg.NetworkPlaces.Add(unc);
            _cfg.SidebarNetworkExpanded = true;
            Rebuild();
            ConfigChanged?.Invoke();
        }
        NavigateRequested?.Invoke(unc);
    }

    /// <summary><c>\\serwer\udział</c>, <c>serwer\udział</c>, <c>smb://serwer/udział</c> → <c>\\serwer\udział</c>.</summary>
    public static string? ToUnc(string text)
    {
        var t = text.Trim().Trim('"');
        if (t.StartsWith("smb://", StringComparison.OrdinalIgnoreCase)) t = t[6..];
        t = t.Replace('/', '\\').TrimStart('\\').TrimEnd('\\');
        if (t.Length == 0 || t.Contains(':') || t.Contains(' ') && !t.Contains('\\')) return null;
        return @"\\" + t;
    }

    void ReconnectDrive(Network.MappedDrive m)
    {
        var err = Network.Reconnect(OwnerHandle, m);
        if (err == null)
        {
            RefreshDrives();
            NavigateRequested?.Invoke(m.Root);
        }
        else if (err.Length > 0)
            Problem(this, L.T("Sieć"), L.T($"Nie udało się połączyć z {m.Remote}:\n{err}") + "\n\n" + L.T("Sprawdź sieć i czy serwer działa, a potem spróbuj ponownie."),
                L.T("Spróbuj ponownie"), () => ReconnectDrive(m));
    }

    void DisconnectDrive(Network.MappedDrive m)
    {
        var err = Network.Disconnect(m.Letter, force: false);
        if (err != null && Window.GetWindow(this) is { } w && Pieces.Confirm(w, L.T("Odłącz dysk sieciowy"),
                L.T($"Nie udało się odłączyć {m.Letter}:\n{err}\n\nOdłączyć mimo to? Otwarte pliki z tego dysku mogą stracić niezapisane zmiany."),
                L.T("Odłącz mimo to"), L.T("Anuluj")))
        {
            err = Network.Disconnect(m.Letter, force: true);
            if (err != null)
                Problem(this, L.T("Odłącz dysk sieciowy"), L.T($"Nie udało się odłączyć {m.Letter}:\n{err}") + "\n\n" + L.T("Zamknij programy, które mają otwarte pliki z tego dysku, i spróbuj ponownie."),
                    L.T("Spróbuj ponownie"), () => DisconnectDrive(m));
        }
        RefreshDrives();
    }

    void AttachMappedDrive(Border row, Network.MappedDrive m)
    {
        row.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (!m.Connected)
            {
                var err = Network.Reconnect(OwnerHandle, m);
                if (err != null)
                {
                    if (err.Length > 0)
                        Problem(this, L.T("Sieć"), L.T($"Nie udało się połączyć z {m.Remote}:\n{err}") + "\n\n" + L.T("Sprawdź sieć i czy serwer działa, a potem spróbuj ponownie."),
                            L.T("Spróbuj ponownie"), () => ReconnectDrive(m));
                    return;
                }
                RefreshDrives();
            }
            NavigateRequested?.Invoke(m.Root);
        };
        row.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            var cm = new ContextMenu { PlacementTarget = row, Placement = PlacementMode.MousePoint };
            void Add(string header, Action action, string? blocked = null)
            {
                var mi = new MenuItem { Header = Why(header, blocked), IsEnabled = blocked == null };
                mi.Click += (_, _) => action();
                cm.Items.Add(mi);
            }
            var off = m.Connected ? null : L.T("nie jest połączone");
            Add(L.T("Otwórz w aktywnym panelu"), () => NavigateRequested?.Invoke(m.Root), off);
            Add(L.T("Otwórz w nowym obszarze"), () => OpenInNewWorkspaceRequested?.Invoke(m.Root), off);
            cm.Items.Add(new Separator());
            if (IsPinned(m.Root)) Add(L.T("Odepnij z paska bocznego"), () => Unpin(m.Root));
            else Add(L.T("Przypnij do paska bocznego"), () => Pin(m.Root), off);
            cm.Items.Add(new Separator());
            Add(L.T($"Odłącz dysk {m.Letter}"), () => DisconnectDrive(m));
            AddOrderMenu(cm, row);
            cm.IsOpen = true;
        };
    }

    Border MakeRow(int level, string text, ImageSource? icon, SymbolRegular? symbol,
        bool? expanded, Action<bool>? onToggle, string? tooltip = null)
    {
        // Jedna wysokość wszystkich wierszy: znaczek z innej czcionki (⚠, ★) nie może podnieść jednego z nich.
        var dock = new DockPanel { Height = 20 };

        FrameworkElement chevron;
        if (expanded is bool open && onToggle != null)
        {
            var tb = new TextBlock
            {
                Text = open ? "▾" : "▸",
                Width = 16,
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand,
            };
            tb.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            tb.MouseLeftButtonDown += (_, e) => e.Handled = true;
            tb.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                onToggle(!open);
            };
            chevron = tb;
        }
        else
        {
            chevron = new FrameworkElement { Width = 16 };
        }
        DockPanel.SetDock(chevron, Dock.Left);
        dock.Children.Add(chevron);

        FrameworkElement iconEl = symbol is SymbolRegular sym
            ? new SymbolIcon { Symbol = sym, FontSize = 16 }
            : new Image { Source = icon, Width = 16, Height = 16 };
        iconEl.Margin = new Thickness(2, 0, 8, 0);
        iconEl.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(iconEl, Dock.Left);
        dock.Children.Add(iconEl);

        var label = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        dock.Children.Add(label);

        var row = new Border
        {
            Child = dock,
            Padding = new Thickness(4 + level * 16, 5, 6, 5),
            CornerRadius = new CornerRadius(5),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            ToolTip = tooltip,
        };
        row.MouseEnter += (_, _) => row.SetResourceReference(Border.BackgroundProperty, "E3HoverBrush");
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
        return row;
    }

    // =====================================================================
    // Klik i menu kontekstowe
    // =====================================================================

    void AttachNavigation(Border row, string path, bool pinnable, PinnedFolder? pin = null, string? networkPlace = null)
    {
        row.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (!Available(path))
            {
                if (DriveList.IsLocked(path))
                {
                    if (DriveList.Unlock(path)) App.Ops.Status(L.T($"Odblokuj dysk {path.TrimEnd('\\')} w oknie BitLockera"));
                    else App.Ops.Warn(L.T($"Dysk {path.TrimEnd('\\')} jest zablokowany (BitLocker)."));
                    return;
                }
                App.Ops.Warn(L.T($"Folder jest niedostępny:\n{path}"));
                return;
            }
            NavigateRequested?.Invoke(path);
        };

        row.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            var cm = new ContextMenu { PlacementTarget = row, Placement = PlacementMode.MousePoint };

            void Add(string header, Action action, string? blocked = null)
            {
                var mi = new MenuItem { Header = Why(header, blocked), IsEnabled = blocked == null };
                mi.Click += (_, _) => action();
                cm.Items.Add(mi);
            }

            bool exists = Available(path);
            var gone = exists ? null : L.T("folder niedostępny");
            Add(L.T("Otwórz w aktywnym panelu"), () => NavigateRequested?.Invoke(path), gone);
            if (!KnownPaths.IsThisPc(path))
                Add(L.T("Otwórz w nowym obszarze"), () => OpenInNewWorkspaceRequested?.Invoke(path), gone);

            if (pin != null)
            {
                cm.Items.Add(new Separator());
                Add(L.T("Zmień nazwę wyświetlaną…"), () => RenamePin(pin));
                // Wyżej / niżej w obrębie grupy folderu (kolejność grup zmienia się przeciąganiem).
                var tree = PinTree;
                Add(L.T("Przesuń wyżej"), () => MovePinWithin(pin, -1), tree.CanMoveWithinGroup(pin, -1) ? null : L.T("już pierwszy"));
                Add(L.T("Przesuń niżej"), () => MovePinWithin(pin, +1), tree.CanMoveWithinGroup(pin, +1) ? null : L.T("już ostatni"));
                cm.Items.Add(PinMoveToGroupMenu(pin));
                cm.Items.Add(new Separator());
                Add(L.T("Odepnij z paska bocznego"), () => Unpin(pin.Path));
            }
            else if (pinnable)
            {
                cm.Items.Add(new Separator());
                if (IsPinned(path)) Add(L.T("Odepnij z paska bocznego"), () => Unpin(path));
                else Add(L.T("Przypnij do paska bocznego"), () => Pin(path), gone);
            }

            if (networkPlace != null)
            {
                cm.Items.Add(new Separator());
                void SignIn()
                {
                    var err = Network.Connect(OwnerHandle, networkPlace, prompt: true);
                    if (err == null) NavigateRequested?.Invoke(networkPlace);
                    else if (err.Length > 0)
                        Problem(this, L.T("Sieć"), L.T($"Nie udało się połączyć z {networkPlace}:\n{err}") + "\n\n" + L.T("Sprawdź sieć i czy serwer działa, a potem spróbuj ponownie."),
                            L.T("Spróbuj ponownie"), SignIn);
                }
                Add(L.T("Zaloguj się jako inny użytkownik…"), SignIn);
                Add(L.T("Usuń z listy"), () =>
                {
                    if (Window.GetWindow(this) is not { } owner || !Pieces.Confirm(owner, L.T("Usuń z listy"),
                            L.T($"Usunąć adres {networkPlace} z sekcji Sieć?\nZniknie tylko ten wpis. Pliki na serwerze i zapamiętane hasło zostają."),
                            L.T("Usuń"), L.T("Anuluj"))) return;
                    _cfg.NetworkPlaces.RemoveAll(p => p.Equals(networkPlace, StringComparison.OrdinalIgnoreCase));
                    Rebuild();
                    ConfigChanged?.Invoke();
                });
            }

            if (RemotePath.IsRemote(path))
            {
                // Eksplorator Windows nie zna adresów sftp://, za to terminal na serwerze - tak.
                if (Remote.ConnectionFor(path) is { Protocol: RemoteProtocol.Sftp } ssh)
                {
                    cm.Items.Add(new Separator());
                    Add(L.T("Terminal SSH tutaj"), () => HostActions.OpenSshHere(ssh, RemotePath.ServerPath(path)));
                }
                AddOrderMenu(cm, row);
                cm.IsOpen = true;
                return;
            }
            cm.Items.Add(new Separator());
            Add(L.T("Pokaż w Eksploratorze Windows"), () =>
            {
                try
                {
                    var args = KnownPaths.IsThisPc(path) ? "shell:MyComputerFolder" : $"\"{path}\"";
                    Process.Start(new ProcessStartInfo("explorer.exe", args) { UseShellExecute = true });
                }
                catch { }
            }, gone);
            AddOrderMenu(cm, row);
            cm.IsOpen = true;
        };
    }

    void RenamePin(PinnedFolder pin)
    {
        var current = string.IsNullOrWhiteSpace(pin.Name) ? PathUtil.DisplayName(pin.Path) : pin.Name!;
        var dlg = new InputDialog(L.T("Nazwa na pasku"), L.T("Nazwa wyświetlana (puste = nazwa folderu):"), current, ok: L.T("Zapisz"))
        {
            Owner = Window.GetWindow(this),
        };
        if (dlg.ShowDialog() != true) return;
        var name = dlg.Value.Trim();
        pin.Name = name.Length == 0 || name == PathUtil.DisplayName(pin.Path) ? null : name;
        Rebuild();
        ConfigChanged?.Invoke();
    }

    // =====================================================================
    // Upuszczanie plików na foldery z paska
    // =====================================================================

    /// <param name="copyOnly">Zawsze kopiuj (np. udostępniony folder - oryginał zostaje na miejscu).</param>
    void AttachFileDrop(Border row, string folder, string name, bool copyOnly = false)
    {
        row.AllowDrop = true;

        void Over(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(ItemFormat)) return; // zmiana kolejności w sekcji - obsługuje AttachOrder
            e.Handled = true;

            if (e.Data.GetDataPresent(PinFormat))
            {
                // Przypięty folder albo grupa poza „Przypiętymi” - nie ma gdzie (na przypiętych obsługuje AttachPinTarget).
                e.Effects = DragDropEffects.None;
                HideLabel();
                return;
            }

            if (e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } paths)
            {
                e.Effects = DragDropEffects.None;
                return;
            }
            var effect = ComputeEffect(e, paths, folder);
            if (copyOnly && effect != DragDropEffects.None) effect = DragDropEffects.Copy;
            e.Effects = FilePane.Shown(effect, e);
            if (effect == DragDropEffects.None)
            {
                row.Background = Brushes.Transparent;
                HideLabel();
                return;
            }
            row.SetResourceReference(Border.BackgroundProperty, "E3SelectionBrush");
            ShowLabel(e, FilePane.DropText(effect, name));
        }

        row.DragEnter += Over;
        row.DragOver += Over;
        row.DragLeave += (_, _) =>
        {
            row.Background = Brushes.Transparent;
            HideLabel();
        };
        row.Drop += (_, e) =>
        {
            if (e.Data.GetDataPresent(ItemFormat)) return;
            e.Handled = true;
            row.Background = Brushes.Transparent;
            HideLabel();

            if (e.Data.GetDataPresent(PinFormat)) return;
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } paths) return;

            var effect = ComputeEffect(e, paths, folder);
            if (effect == DragDropEffects.None)
            {
                e.Effects = DragDropEffects.None;
                return;
            }
            if (copyOnly) effect = DragDropEffects.Copy;
            e.Effects = (e.AllowedEffects & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy : DragDropEffects.None;
            var list = paths.ToList();
            Dispatcher.InvokeAsync(() => FilePane.DropAsync(list, folder, effect));
        };
    }

    static DragDropEffects ComputeEffect(DragEventArgs e, string[] paths, string target)
    {
        if (!Available(target)) return DragDropEffects.None; // sieć: sprawdzi kopiowanie, nie każde poruszenie myszą
        if (paths.Any(p => PathUtil.SamePath(p, target))) return DragDropEffects.None;
        if (FilePane.LinkKeys(e)) return Shortcuts.WhyNot(paths, target) == null ? DragDropEffects.Link : DragDropEffects.None;

        bool copy = (e.KeyStates & DragDropKeyStates.ControlKey) != 0;
        // Na inny dysk / udział domyślnie kopia (przeniesienie z Shift), jak w Eksploratorze.
        if (PathUtil.DragCopiesByDefault(paths, target))
            copy = (e.KeyStates & DragDropKeyStates.ShiftKey) == 0;
        var effect = copy ? DragDropEffects.Copy : DragDropEffects.Move;
        if ((e.AllowedEffects & effect) == 0)
        {
            effect = (e.AllowedEffects & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy
                : (e.AllowedEffects & DragDropEffects.Move) != 0 ? DragDropEffects.Move
                : DragDropEffects.None;
        }
        if (effect == DragDropEffects.Move &&
            paths.All(p => PathUtil.SamePath(Path.GetDirectoryName(p.TrimEnd('\\')), target)))
            effect = DragDropEffects.None;
        return effect;
    }

    void ShowLabel(DragEventArgs e, string text)
    {
        _dragText.Text = text; // układ: dymek przy kursorze w osobnym Popup, leży nad paskiem
        var p = e.GetPosition(_root);
        _dragPopup.HorizontalOffset = p.X + 16;
        _dragPopup.VerticalOffset = p.Y + 22;
        if (!_dragPopup.IsOpen) _dragPopup.IsOpen = true;
    }

    void HideLabel()
    {
        if (_dragPopup.IsOpen) _dragPopup.IsOpen = false;
    }
}
