using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Explorer3000.Linux.Services;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Pasek po lewej. U góry rozwijane sekcje: Ten komputer (punkty montowania), folder domowy z podfolderami XDG
/// i Sieć (udziały cifs/nfs/sshfs, udziały gvfs z menedżera plików, „Połącz z serwerem…”). Na dole, zawsze
/// widoczne i oddzielone belką: Przypięte (zwijane, jak „Synchronizacja” w prawym panelu).
/// </summary>
public sealed partial class Sidebar : UserControl
{
    public event Action<string>? NavigateRequested;
    public event Action<string>? OpenInNewWorkspaceRequested;
    public event Action? ConfigChanged;
    public event Action<SavedSearch>? SavedSearchRequested;

    readonly AppConfig _cfg;
    readonly StackPanel _rows = new() { Margin = new Thickness(4, 6, 4, 6) };
    readonly StackPanel _pinRows = new() { Margin = new Thickness(4, 0, 4, 6) };
    readonly Grid _layout = new();
    readonly GridSplitter _splitter;
    readonly ScrollViewer _pinScroll;
    readonly TextBlock _pinChevron = new() { FontSize = 11, Width = 14, VerticalAlignment = VerticalAlignment.Center, Foreground = Look.Muted };
    List<MountInfo> _mounts = new();
    List<GvfsMount> _gvfs = new();
    List<BlockDevice> _unmounted = new(), _devices = new();
    Dictionary<string, string> _unmountedNames = new();
    CloudRemotesState _cloud = CloudRemotesState.None;
    DateTime _cloudLoaded = DateTime.MinValue;
    bool _cloudLoading;
    string _mountsSignature = "";

    /// <summary>
    /// Pasek w oknie wyboru folderu (<see cref="FolderPickerWindow"/>): te same sekcje i zwijanie,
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
        if (picker)
        {
            // Menu kontekstowe (usuń, odepnij, odłącz…) nie należą do okna wyboru; pole szukania zachowuje swoje.
            static bool InTextBox(object? source) =>
                source is Avalonia.Visual v && Avalonia.VisualTree.VisualExtensions.FindAncestorOfType<TextBox>(v, includeSelf: true) != null;
            AddHandler(PointerPressedEvent, (_, e) =>
            {
                if (e.GetCurrentPoint(this).Properties.IsRightButtonPressed && !InTextBox(e.Source)) e.Handled = true;
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            AddHandler(PointerReleasedEvent, (_, e) =>
            {
                if (e.InitialPressMouseButton == MouseButton.Right && !InTextBox(e.Source)) e.Handled = true;
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            DetachedFromVisualTree += (_, _) => Detach();
        }

        // Dwa okienka jedno nad drugim: sekcje | belka | Przypięte (zwijane do nagłówka na dole).
        _layout.RowDefinitions.Add(new RowDefinition(GridLength.Star));
        _layout.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        _layout.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        // Nagłówek „Miejsca” nad sekcjami, jak „Przypięte” niżej i „Ulubione” / „Synchronizacja” po prawej.
        // Po prawej: zwiń / rozwiń wszystkie sekcje naraz.
        var placesHeader = new DockPanel { Margin = new Thickness(12, 6, 8, 4) };
        var expandAll = HeaderIcon(Look.Sym.ExpandAll, L.T("Rozwiń wszystkie sekcje"), () => SetAllSections(true));
        var collapseAll = HeaderIcon(Look.Sym.CollapseAll, L.T("Zwiń wszystkie sekcje"), () => SetAllSections(false));
        DockPanel.SetDock(expandAll, Dock.Right);
        DockPanel.SetDock(collapseAll, Dock.Right);
        placesHeader.Children.Add(expandAll);
        placesHeader.Children.Add(collapseAll);
        placesHeader.Children.Add(Look.Text(L.T("Miejsca"), 15, bold: true));
        // Zielony pasek nad „Miejscami”, jak nad „Ulubionymi”.
        var placesBar = new Border { Height = 5, Margin = new Thickness(6, 6, 6, 0), CornerRadius = new CornerRadius(2), Background = Look.Accent };
        var placesBlock = new DockPanel();
        DockPanel.SetDock(placesBar, Dock.Top);
        DockPanel.SetDock(placesHeader, Dock.Top);
        placesBlock.Children.Add(placesBar);
        placesBlock.Children.Add(placesHeader);
        placesBlock.Children.Add(new ScrollViewer { Content = _rows });
        _layout.Children.Add(placesBlock);

        _splitter = new GridSplitter
        {
            Height = 5,
            ResizeDirection = GridResizeDirection.Rows,
            Background = Look.Accent,
            Margin = new Thickness(6, 2),
            CornerRadius = new CornerRadius(2),
        };
        ToolTip.SetTip(_splitter, L.T("Przeciągnij, żeby zmienić podział"));
        _splitter.DragCompleted += (_, _) =>
        {
            double top = _layout.RowDefinitions[0].ActualHeight, pin = _layout.RowDefinitions[2].ActualHeight;
            if (top + pin <= 0) return;
            _cfg.SidebarPinnedRatio = Math.Clamp(pin / (top + pin), 0.12, 0.85);
            ApplyPinnedLayout();
            ConfigChanged?.Invoke();
        };
        Grid.SetRow(_splitter, 1);
        _layout.Children.Add(_splitter);

        _pinScroll = new ScrollViewer { Content = _pinRows };
        var pinBlock = new DockPanel();
        var pinHeader = BuildPinnedHeader();
        DockPanel.SetDock(pinHeader, Dock.Top);
        pinBlock.Children.Add(pinHeader);
        // Całe pole listy przyjmuje upuszczenie, nie tylko napis pod nią (wiersze obsługują swoje same).
        var pinZone = new Border { Background = Brushes.Transparent, Child = _pinScroll };
        AttachPinTarget(pinZone, PinDrop.End, "");
        pinBlock.Children.Add(pinZone);
        Grid.SetRow(pinBlock, 2);
        _layout.Children.Add(pinBlock);
        ApplyPinnedLayout();

        Content = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1.5),
            BorderBrush = Look.Stroke,
            Background = Look.Card,
            Margin = new Thickness(3),
            Child = _layout,
        };
        InitHosts();
        FolderProbe.Shared.Changed += OnFoldersChanged;
        if (!picker) InitShares();
        Rebuild();
        RefreshMounts();
    }

    /// <summary>Rozwinięta: podział według belki. Zwinięta: tylko nagłówek „Przypięte” na dole paska.</summary>
    void ApplyPinnedLayout()
    {
        bool open = !_cfg.SidebarPinnedCollapsed;
        _layout.RowDefinitions[0].Height = new GridLength(open ? 1 - _cfg.SidebarPinnedRatio : 1, GridUnitType.Star);
        _layout.RowDefinitions[2].Height = open ? new GridLength(_cfg.SidebarPinnedRatio, GridUnitType.Star) : GridLength.Auto;
        // układ: sekcję zwija i rozwija tylko użytkownik (klik w nagłówek, nowa grupa), nic nad nagłówkiem się nie przesuwa
        _splitter.IsVisible = open;
        _pinScroll.IsVisible = open; // układ: jak wyżej, klik użytkownika w nagłówek
        _pinChevron.Text = open ? "▾" : "▸"; // układ: znaczek ma stałą szerokość 14
    }

    Control BuildPinnedHeader()
    {
        var title = new StackPanel { Orientation = Orientation.Horizontal };
        title.Children.Add(_pinChevron);
        title.Children.Add(Look.Text(L.T("Przypięte"), 15, bold: true));
        // Ikony jak w Synchronizacji i Ulubionych: rozwiń / zwiń wszystkie grupy, nowa grupa.
        var icons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        icons.Children.Add(HeaderIcon(Look.Sym.ExpandAll, L.T("Rozwiń wszystkie grupy"), () => SetAllPinGroups(false)));
        icons.Children.Add(HeaderIcon(Look.Sym.CollapseAll, L.T("Zwiń wszystkie grupy"), () => SetAllPinGroups(true)));
        icons.Children.Add(HeaderIcon(Look.Sym.FolderAdd, L.T("Nowa grupa…"), () => _ = NewPinGroup("")));
        var line = new DockPanel();
        DockPanel.SetDock(icons, Dock.Right);
        line.Children.Add(icons);
        line.Children.Add(title);
        var box = new Border { Child = line, Background = Brushes.Transparent, Padding = new Thickness(8, 6, 6, 4), Cursor = new Cursor(StandardCursorType.Hand) };
        ToolTip.SetTip(box, L.T("Zwiń / rozwiń\nPrawy klik: nowa grupa, zwiń / rozwiń grupy"));
        box.PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton == MouseButton.Right)
            {
                e.Handled = true;
                ShowPinnedHeaderMenu(box);
                return;
            }
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            e.Handled = true;
            _cfg.SidebarPinnedCollapsed = !_cfg.SidebarPinnedCollapsed;
            ApplyPinnedLayout();
            ConfigChanged?.Invoke();
        };
        AttachPinTarget(box, PinDrop.Header, "");
        return box;
    }

    /// <summary>Ścieżka zdalna (gvfs albo udział sieciowy): bez sprawdzania istnienia na wątku okna.</summary>
    bool IsRemote(string path) => Gvfs.Contains(path) || _mounts.Any(m => (m.Network || m.Cloud) &&(path == m.Root.TrimEnd('/') || path.StartsWith(m.Root.TrimEnd('/') + "/", StringComparison.Ordinal)));

    // FolderProbe: dysk pytany w tle (udziału, o którym nie wiemy, że jest sieciowy, okno też nie czeka).
    // Folder na serwerze (sftp://…): łączy się dopiero panel, tam też jest pytanie o hasło i powód, gdy się nie uda.
    bool Available(string path) => KnownPaths.IsVirtualPlace(path) || RemotePath.IsRemote(path) || IsRemote(path) || FolderProbe.Exists(path);

    int _foldersPosted;

    /// <summary>Spóźniona albo zmieniona odpowiedź dysku: pasek rysuje się od nowa (raz na kilka zgłoszeń).</summary>
    void OnFoldersChanged()
    {
        if (Interlocked.Exchange(ref _foldersPosted, 1) != 0) return;
        Dispatcher.UIThread.Post(() =>
        {
            _foldersPosted = 0;
            Rebuild();
        }, DispatcherPriority.Background);
    }

    // ---------------------------------------------------------- przypięte

    public bool IsPinned(string path) => _cfg.Pinned.Any(p => PinnedPath.Same(p.Path, path));

    public void Pin(string path)
    {
        if (IsPinned(path) || !Available(path) || PinnedPath.ForSaving(path) is not { } saved) return;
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

    /// <summary>Wczytuje dyski w tle i przebudowuje pasek, gdy coś się zmieniło (np. podłączono pendrive).</summary>
    /// <param name="now">
    /// Lista właśnie się zmieniła (montowanie, odblokowanie, odłączenie): nowy odczyt od razu, nawet gdy poprzedni jeszcze
    /// czeka na zawieszony udział.
    /// </param>
    public async void RefreshMounts(bool now = false)
    {
        if (DateTime.UtcNow - _cloudLoaded > TimeSpan.FromMinutes(1)) RefreshCloud();
        // Zawieszony udział potrafi trzymać odczyt minutami: bez tego co 3 s przybywałby zablokowany wątek.
        // Po pół minuty kolejna próba (udział mógł zostać odłączony, a stary odczyt nadal wisi).
        if (_mountsLoading && !now && Environment.TickCount64 - _mountsStarted < 30_000) return;
        int run = ++_mountsRun;
        _mountsLoading = true;
        _mountsStarted = Environment.TickCount64;
        try
        {
            // Najpierw niezamontowane: dysk zamontowany w trakcie odczytu jest wtedy na obu listach, a nie na żadnej.
            var (devices, mounts, gvfs) = await Task.Run(() => (Drives.All(), Mounts.List(), Gvfs.List()));
            // Dłużej trwający, starszy odczyt nie może przywrócić kłódki przy dysku, który tymczasem otwarto.
            if (run < _mountsShown) return;
            _mountsShown = run;
            var unmounted = BlockDevices.Unmounted(devices);
            var sources = mounts.Select(m => m.Source).ToHashSet(StringComparer.Ordinal);
            unmounted.RemoveAll(d => sources.Contains(d.Path));
            var names = BlockDevices.DisplayNames(unmounted, Fmt.Size);
            // Nazwy i napęd ⏏ też: świeżo podłączony albo otwarty dysk bywa odczytany, zanim system skończy go opisywać.
            // Zostałby wtedy z nazwą techniczną i nie dałoby się go odłączyć.
            // „|” na początku: odczyt bez żadnego dysku to nie to samo co „jeszcze nie wczytane” (pusty napis). Inaczej
            // pasek budowałby się od nowa co 3 s i zamykał otwarte menu (system z korzeniem na overlayfs, np. z płyty).
            // Źródło i nazwa: w tym samym miejscu może chwilę później stać inny dysk albo obraz z taką samą etykietą.
            var sig = "|" + string.Join("|", mounts.Select(m => $"{m.Root}={m.Source}={m.Name}").Concat(gvfs.Select(g => g.Path)).Concat(unmounted.Select(d => $"{d.Path}={names[d.Path]}"))
                .Concat(mounts.Where(m => DriveEject.For(devices, DeviceOf(devices, m), Fmt.Size) != null).Select(m => "⏏" + m.Source)));
            if (sig == _mountsSignature) return;
            _mountsSignature = sig;
            _mounts = mounts;
            _gvfs = gvfs;
            _unmounted = unmounted;
            _unmountedNames = names;
            _devices = devices;
            Rebuild();
            MountsChanged?.Invoke();
        }
        catch { }
        finally
        {
            if (run == _mountsRun) _mountsLoading = false;
        }
    }

    bool _mountsLoading;
    int _mountsRun, _mountsShown;
    long _mountsStarted;

    public event Action? MountsChanged;

    /// <summary>Lista rclone w tle (do kilku sekund; co minutę i po montowaniu). Przebudowa tylko po zmianie.</summary>
    async void RefreshCloud()
    {
        if (_cloudLoading) return;
        _cloudLoading = true;
        try
        {
            var state = await Task.Run(CloudRemotes.Load);
            _cloudLoaded = DateTime.UtcNow;
            static string Sig(CloudRemotesState c) =>
                $"{c.Installed}|{c.Error}|{string.Join(",", c.Remotes)}|{string.Join(",", c.Bisync)}";
            if (Sig(state) == Sig(_cloud)) return;
            _cloud = state;
            Rebuild();
        }
        catch { }
        finally { _cloudLoading = false; }
    }

    // ---------------------------------------------------------- budowanie

    // ---------------------------------------------------------- kolejność w sekcjach

    /// <summary>Klucze elementów sekcji w kolejności wyświetlania (do przesuwania).</summary>
    readonly Dictionary<string, List<string>> _sectionKeys = new();

    /// <summary>Wiersz → (sekcja, klucz) - dla menu kontekstowego.</summary>
    readonly Dictionary<Control, (string Section, string Key)> _orderOf = new();

    /// <summary>
    /// Elementy sekcji w kolejności użytkownika: najpierw te zapamiętane (w zapisanej kolejności),
    /// potem nowe, w kolejności naturalnej.
    /// </summary>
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
            _orderOf[row] = (section, key);
            _rows.Children.Add(row);
        }
    }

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
    void AddOrderMenu(ContextMenu cm, Control row)
    {
        if (!_orderOf.TryGetValue(row, out var o) || !_sectionKeys.TryGetValue(o.Section, out var keys) || keys.Count < 2) return;
        int i = keys.FindIndex(k => k.Equals(o.Key, StringComparison.OrdinalIgnoreCase));
        cm.Items.Add(new Separator());
        var up = new MenuItem { Header = L.T("Przesuń wyżej"), IsEnabled = i > 0 };
        up.Click += (_, _) => MoveItem(o.Section, o.Key, i - 1);
        var down = new MenuItem { Header = L.T("Przesuń niżej"), IsEnabled = i < keys.Count - 1 };
        down.Click += (_, _) => MoveItem(o.Section, o.Key, i + 1);
        cm.Items.Add(up);
        cm.Items.Add(down);
    }

    /// <summary>Mała ikona w nagłówku „Miejsca” (szara, w kolorze akcentu pod kursorem).</summary>
    internal static Control HeaderIcon(char symbol, string tip, Action click) => HeaderIcon(Look.Symbol(symbol, 16, Look.Muted), tip, click);

    internal static Control HeaderIcon(string glyph, string tip, Action click) => HeaderIcon(Look.Text(glyph, 14, muted: true), tip, click);

    static Control HeaderIcon(TextBlock text, string tip, Action click)
    {
        var icon = new Border
        {
            Child = text, Background = Avalonia.Media.Brushes.Transparent, Padding = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center, Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
        };
        ToolTip.SetTip(icon, tip);
        icon.PointerEntered += (_, _) => text.Foreground = Look.AccentText;
        icon.PointerExited += (_, _) => text.Foreground = Look.Muted;
        icon.PointerPressed += (_, e) => e.Handled = true;
        icon.PointerReleased += (_, e) =>
        {
            e.Handled = true;
            if (e.InitialPressMouseButton == Avalonia.Input.MouseButton.Left) click();
        };
        return icon;
    }

    /// <summary>Zwiń / rozwiń wszystkie sekcje „Miejsc” (Ten komputer, katalog domowy, Chmura, Sieć, Hosty).</summary>
    void SetAllSections(bool open)
    {
        _cfg.SidebarThisPcExpanded = _cfg.SidebarUserExpanded = _cfg.SidebarCloudExpanded =
            _cfg.SidebarNetworkExpanded = _cfg.SidebarHostsExpanded = _cfg.SidebarVirtualExpanded = _cfg.SidebarSharesExpanded = open;
        Rebuild();
        ConfigChanged?.Invoke();
    }

    public void Rebuild()
    {
        // układ: lista stałej wielkości przewijana w środku, wiersze mają jedną wysokość (MakeRow)
        _rows.Children.Clear();
        _orderOf.Clear();
        _sectionKeys.Clear();

        // Ten komputer
        bool pcOpen = _cfg.SidebarThisPcExpanded;
        var pc = MakeRow(0, L.T("Ten komputer"), Look.Icon(Look.ComputerGeo, Look.Muted), pcOpen, v =>
        {
            _cfg.SidebarThisPcExpanded = v;
            Rebuild();
            ConfigChanged?.Invoke();
        });
        AttachNavigation(pc, KnownPaths.ThisPc, pinnable: false);
        _rows.Children.Add(pc);
        if (pcOpen)
        {
            AddSection("pc", _mounts.Where(m => !m.Network && !m.Cloud).Select(m => (m.Root, (Func<Border>)(() => // udziały sieciowe są w „Sieć”
            {
                var tip = L.T($"{m.Root}\n{Fmt.Size(m.Free)} wolne z {Fmt.Size(m.Total)}");
                if (m.Image != null) tip = L.T($"Zawartość pliku {m.Image}, a nie prawdziwy dysk") + "\n" + tip;
                var row = MakeRow(1, m.Name, Look.DriveIcon(m.Root == "/", m.Removable, image: m.Image != null), null, null, tip);
                AttachNavigation(row, m.Root, pinnable: true, drive: m);
                AttachFileDrop(row, m.Root, m.Name);
                if (DeviceOf(_devices, m) is var device && CanEject(device)) AddEjectButton(row, device, m.Image != null);
                return row;
            }))).Concat(_unmounted.Select(d => ("dev:" + d.Path, (Func<Border>)(() => UnmountedRow(d))))));
        }

        // Folder domowy
        bool homeOpen = _cfg.SidebarUserExpanded;
        var home = MakeRow(0, Environment.UserName, Look.Icon(Look.HomeGeo, Look.Muted), homeOpen, v =>
        {
            _cfg.SidebarUserExpanded = v;
            Rebuild();
            ConfigChanged?.Invoke();
        }, KnownPaths.Profile);
        AttachNavigation(home, KnownPaths.Profile, pinnable: true);
        AttachFileDrop(home, KnownPaths.Profile, Environment.UserName);
        _rows.Children.Add(home);
        if (homeOpen)
        {
            // Ta sama lista co w pasku przy oknach otwierania / zapisu (Places).
            AddSection("user", Places.UserDirs(includeConfig: true).Select(dir => (dir, (Func<Border>)(() =>
            {
                var name = PathUtil.DisplayName(dir);
                var row = MakeRow(1, name, Look.Icon(Look.FolderGeo, Look.BrushFor(new FileItem { Name = name, FullPath = dir, IsDirectory = true })), null, null, dir);
                AttachNavigation(row, dir, pinnable: true);
                AttachFileDrop(row, dir, name);
                return row;
            }))).Append((KnownPaths.Trash, (Func<Border>)TrashRow)));
        }

        // Chmura: dyski rclone (i podobne) oraz konta z „Kont online” (gvfs). Zawsze widoczna - z poradnikiem.
        {
            bool open = _cfg.SidebarCloudExpanded;
            void Toggle(bool v)
            {
                _cfg.SidebarCloudExpanded = v;
                Rebuild();
                ConfigChanged?.Invoke();
            }
            var cloud = MakeRow(0, L.T("Chmura"), Look.Icon(Look.CloudGeo, Look.Muted), open, Toggle);
            cloud.PointerReleased += (_, e) =>
            {
                if (e.InitialPressMouseButton != MouseButton.Left) return;
                e.Handled = true;
                Toggle(!open);
            };
            _rows.Children.Add(cloud);
            if (open)
            {
                // rclone: zdalne lokalizacje z konfiguracji (zamontowane albo do zamontowania kliknięciem), pod nimi
                // foldery bisync. Montowania rclone spoza listy i inne chmury FUSE - jak dotąd.
                var remoteMounts = new Dictionary<string, MountInfo>(StringComparer.Ordinal);
                foreach (var r in _cloud.Remotes)
                    if (_mounts.FirstOrDefault(m => m.Cloud && (m.Source == r.Name + ":" || m.Source.StartsWith(r.Name + ":", StringComparison.Ordinal))) is { } mounted)
                        remoteMounts[r.Name] = mounted;
                var rcloneItems = _cloud.Remotes.Select(r => ("rclone:" + r.Name, (Func<Border>)(() => RemoteRow(r, remoteMounts.GetValueOrDefault(r.Name)))));
                var items = rcloneItems.Concat(_mounts.Where(m => m.Cloud && !remoteMounts.ContainsValue(m)).Select(m => (m.Root, (Func<Border>)(() =>
                {
                    var tip = $"{m.Root}\n{(m.Source.Length > 0 ? "rclone: " + m.Source : m.Type)}"
                        + (m.Total > 0 ? L.T($"\n{Fmt.Size(m.Free)} wolne z {Fmt.Size(m.Total)}") : "");
                    var row = MakeRow(1, m.Name, Look.Icon(Look.CloudGeo, Look.AccentText), null, null, tip);
                    AttachNavigation(row, m.Root, pinnable: true);
                    AttachFileDrop(row, m.Root, m.Name);
                    return row;
                }))).Concat(_gvfs.Where(g => g.Cloud).Select(g => (g.Uri, (Func<Border>)(() =>
                {
                    var row = MakeRow(1, g.Name, Look.Icon(Look.CloudGeo, Look.AccentText), null, null, L.T($"{g.Uri}\n{g.Path}\nKonto z „Kont online” (gvfs)"));
                    AttachNavigation(row, g.Path, pinnable: true, gvfs: g);
                    AttachFileDrop(row, g.Path, g.Name);
                    return row;
                })))));
                AddSection("cloud", items);
                if (_cloud.Error != null)
                {
                    var err = MakeRow(1, L.T("rclone: błąd listy"), Look.Symbol(Look.Sym.CloudOff, 16, Look.Muted), null, null,
                        L.T("Nie udało się odczytać listy dysków w chmurze. Kliknij, żeby zobaczyć powód i spróbować ponownie."));
                    err.Opacity = 0.75;
                    Look.OnClick(err, ShowCloudError);
                    _rows.Children.Add(err);
                }
                var guide = MakeRow(1, L.T("Jak podłączyć chmurę…"), Look.Icon(Look.CloudGeo, Look.Muted), null, null,
                    L.T("Google Drive, Proton Drive, iCloud Drive, OneDrive na Linuksie - krótki poradnik"));
                guide.Opacity = 0.75;
                guide.PointerReleased += (_, e) =>
                {
                    if (e.InitialPressMouseButton != MouseButton.Left) return;
                    e.Handled = true;
                    ShowCloudGuide();
                };
                _rows.Children.Add(guide);
            }
        }

        // Sieć
        {
            bool open = _cfg.SidebarNetworkExpanded;
            void Toggle(bool v)
            {
                _cfg.SidebarNetworkExpanded = v;
                Rebuild();
                ConfigChanged?.Invoke();
            }
            var net = MakeRow(0, L.T("Sieć"), Look.Icon(Look.DriveGeo, Look.Muted), open, Toggle);
            net.PointerReleased += (_, e) =>
            {
                if (e.InitialPressMouseButton != MouseButton.Left) return;
                e.Handled = true;
                Toggle(!open);
            };
            // „+” w linii nagłówka (jak w Synchronizacji) zamiast wiersza „Połącz z serwerem…” pod listą.
            AddHeaderIcon(net, Look.Sym.Add, L.T("Połącz z serwerem: udział SMB, np. smb://nas/dane"), () => ConnectToServer(null));
            _rows.Children.Add(net);
            if (open)
            {
                // Klucz udziału gvfs i dodanego adresu to adres bez użytkownika - podłączony i odłączony trzymają miejsce.
                var items = _mounts.Where(m => m.Network).Select(m => (m.Root, (Func<Border>)(() =>
                {
                    bool sshfs = m.FsType == "fuse.sshfs";
                    var row = MakeRow(1, m.Name, Look.Symbol(Look.Sym.MapDrive, 16, Look.AccentText), null, null,
                        sshfs ? L.T($"{m.Root}\nsshfs: {m.Source}") : L.T($"{m.Root}\nUdział sieciowy"));
                    AttachNavigation(row, m.Root, pinnable: true, fuseMount: sshfs ? m.Root : null); // „Odłącz” = fusermount3 -u
                    AttachFileDrop(row, m.Root, m.Name);
                    return row;
                }))).Concat(_gvfs.Where(g => !g.Cloud).Select(g => (g.Uri.Length > 0 ? Gvfs.WithoutUser(g.Uri) : g.Path, (Func<Border>)(() =>
                {
                    var row = MakeRow(1, g.Name, Look.Symbol(Look.Sym.MapDrive, 16, Look.AccentText), null, null, $"{g.Uri}\n{g.Path}");
                    AttachNavigation(row, g.Path, pinnable: true, gvfs: g);
                    AttachFileDrop(row, g.Path, g.Name);
                    return row;
                })))).Concat(_cfg.NetworkPlaces.Where(u => !_gvfs.Any(g => Gvfs.WithoutUser(g.Uri).Equals(Gvfs.WithoutUser(u), StringComparison.OrdinalIgnoreCase)))
                    .Select(uri => (Gvfs.WithoutUser(uri), (Func<Border>)(() =>
                {
                    // Dodany wcześniej, teraz odłączony: kliknięcie łączy ponownie.
                    var row = MakeRow(1, Gvfs.WithoutUser(uri).Split("://", 2)[^1], Look.Icon(Look.DriveGeo, Look.Muted), null, null, L.T($"{uri}\nOdłączony - kliknij, aby połączyć"));
                    row.Opacity = 0.6;
                    AttachPlace(row, uri);
                    return row;
                }))));
                AddSection("net", items);
            }
        }

        // Zapisane wyszukiwania (z menu „Filtry” przy polu szukania); bez nich sekcji nie ma.
        if (!PickerMode) AddSearchesSection();

        // Hosty (serwery SFTP/FTP, terminal SSH, pulpit zdalny…) - Sidebar.Hosts.cs
        if (_showHosts) AddHostsSection();

        // Udostępnione (foldery w sieci lokalnej) - Sidebar.Shares.cs; nie w oknie wyboru folderu
        if (!PickerMode) AddSharesSection();

        RebuildPinned();
    }

    /// <summary>Powód, dla którego nie ma listy dysków z rclone, z ponownym odczytem.</summary>
    void ShowCloudError() => _ = Problem(this, L.T("Chmura"),
        L.T("Nie udało się odczytać listy dysków w chmurze z programu rclone:") + "\n" + _cloud.Error + "\n\n"
        + L.T("Sprawdź konfigurację rclone poleceniem „rclone listremotes” w terminalu, a potem spróbuj ponownie."),
        L.T("Spróbuj ponownie"), () =>
        {
            _cloudLoaded = DateTime.MinValue;
            RefreshCloud();
            App.Ops.Status(L.T("Odczytuję listę dysków w chmurze…"));
        });

    /// <summary>Coś się nie udało: powód i przycisk, który robi następny krok.</summary>
    internal static async Task Problem(Control over, string title, string text, string button, Action run)
    {
        ErrorLog.WriteShown(text);
        if (TopLevel.GetTopLevel(over) is not Window owner)
        {
            App.Ops.Warn(text);
            return;
        }
        if (await Dialogs.Choose(owner, title, text, button, L.T("Zamknij")) == 0) run();
    }

    /// <summary>
    /// Miejsce upuszczenia: kreska nad (1) albo pod (2) wierszem i ramka (3) rysują się na wierzchu, do środka wiersza,
    /// więc wiersz nie zmienia wielkości ani miejsca. 0 = nic.
    /// </summary>
    internal static void DropLine(Border row, int mode)
    {
        var color = ((ISolidColorBrush)Look.AccentText).Color;
        row.BoxShadow = mode switch
        {
            1 => new BoxShadows(new BoxShadow { IsInset = true, OffsetY = 2, Color = color }),
            2 => new BoxShadows(new BoxShadow { IsInset = true, OffsetY = -2, Color = color }),
            3 => new BoxShadows(new BoxShadow { IsInset = true, Spread = 1.5, Color = color }),
            _ => default,
        };
    }

    /// <summary>Poradnik „Chmura na Linuksie” (docs/linux-chmura.md wbudowany w program).</summary>
    static void ShowCloudGuide()
    {
        string text;
        try
        {
            var asm = typeof(Sidebar).Assembly;
            using var s = (L.IsEnglish ? asm.GetManifestResourceStream("linux-cloud.en.md") : null) ?? asm.GetManifestResourceStream("linux-chmura.md");
            using var r = new StreamReader(s!);
            text = r.ReadToEnd();
        }
        catch
        {
            text = L.T("# Chmura na Linuksie\n\nNie udało się wczytać poradnika. Jest też w repozytorium: docs/linux-chmura.md.");
        }
        new ReportWindow(L.T("Chmura na Linuksie"), text, guide: true).Show();
    }

    /// <summary>Dodany adres, który nie jest podłączony: klik łączy, prawy klik pozwala usunąć z listy.</summary>
    void AttachPlace(Border row, string uri)
    {
        row.PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton == MouseButton.Right)
            {
                e.Handled = true;
                var cm = new ContextMenu();
                var connect = new MenuItem { Header = L.T("Połącz…") };
                connect.Click += (_, _) => ConnectToServer(uri);
                var remove = new MenuItem { Header = L.T("Usuń z listy") };
                remove.Click += async (_, _) =>
                {
                    if (OwnerWindow is not { } owner || !await Dialogs.Confirm(owner, L.T("Usuń z listy"),
                            L.T($"Usunąć adres {Gvfs.WithoutUser(uri)} z sekcji Sieć?\nZniknie tylko ten wpis. Pliki na serwerze i zapamiętane hasło zostają."),
                            L.T("Usuń"), L.T("Anuluj"))) return;
                    _cfg.NetworkPlaces.RemoveAll(p => p.Equals(uri, StringComparison.OrdinalIgnoreCase));
                    Rebuild();
                    ConfigChanged?.Invoke();
                };
                cm.Items.Add(connect);
                cm.Items.Add(remove);
                AddOrderMenu(cm, row);
                cm.Open(row);
                return;
            }
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            e.Handled = true;
            ConnectToServer(uri);
        };
    }

    /// <summary>
    /// „Połącz z serwerem”: adres <c>smb://serwer/udział</c>, użytkownik i hasło (puste = anonimowo albo z pęku
    /// kluczy). Łączy przez gvfs (jak menedżer plików Minta), zapamiętuje adres w „Sieć” i otwiera udział.
    /// </summary>
    async void ConnectToServer(string? preset)
    {
        if (await ConnectToServerAsync(preset) is { } path) NavigateRequested?.Invoke(path);
    }

    /// <summary>Okno „Połącz z serwerem”; zwraca katalog podłączonego udziału albo null (anulowano).</summary>
    public async Task<string?> ConnectToServerAsync(string? preset)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return null;
        string? mounted = null;
        // smb://jan@serwer/udział (np. z hosta): użytkownik do swojego pola, w adresie sam serwer i udział.
        string presetUser = "";
        if (preset != null && HostEdit.FromAddress(preset) is { } fromPreset && fromPreset.Methods.FirstOrDefault() is { Kind: HostMethodKind.Smb } pm)
        {
            presetUser = fromPreset.User;
            preset = "smb://" + fromPreset.Address + (pm.Share != null ? "/" + pm.Share : "");
        }
        var w = new DialogWindow(L.T("Połącz z serwerem"), 460) { StatusLines = 4 };
        var address = new TextBox { Text = preset ?? "smb://", PlaceholderText = "smb://nas/dane" };
        var user = new TextBox { Text = presetUser, PlaceholderText = L.T("puste = anonimowo albo zapamiętane hasło") };
        var pass = new TextBox { PasswordChar = '•' };
        // Udział jeszcze nie zapisany w „Hosty”: po podłączeniu okno hosta z tym adresem i użytkownikiem.
        bool Saved(string uri) => App.Hosts.IsLocked
            || HostEdit.FromAddress(uri) is not { } f || f.Methods.FirstOrDefault()?.Share is not { } s
            || HostEdit.FindSmb(App.Hosts.Database, f.Address, s) != null;
        var saveHost = new CheckBox { Content = L.T("Zapisz w Hostach (kliknięcie w pasku bocznym otworzy udział)"), IsChecked = preset == null || !Saved(preset) };
        w.Body.Children.Add(Look.Text(L.T("Adres udziału"), 13));
        w.Body.Children.Add(address);
        w.Body.Children.Add(Look.Text(L.T("Użytkownik"), 13));
        w.Body.Children.Add(user);
        w.Body.Children.Add(Look.Text(L.T("Hasło"), 13));
        w.Body.Children.Add(pass);
        w.Body.Children.Add(saveHost);
        w.Status.Clear(); // miejsce na postęp i błąd zarezerwowane od otwarcia
        Button? ok = null;
        async void Connect()
        {
            var uri = address.Text?.Trim() ?? "";
            if (!uri.Contains("://")) uri = "smb://" + uri.TrimStart('/', '\\').Replace('\\', '/');
            if (uri.Length <= "smb://".Length)
            {
                w.Status.Error(L.T("Podaj adres, np. smb://nas/dane"));
                return;
            }
            Pieces.Enable(ok!, false, L.T("Trwa łączenie. Poczekaj."));
            w.Status.Info(L.T("Łączenie…"));
            var err = await Gvfs.MountAsync(uri, user.Text?.Trim(), null, pass.Text);
            if (err != null)
            {
                string? better = null;
                // Może zła nazwa udziału: lista udziałów serwera z tym samym kontem i poprawiony adres.
                if (Gvfs.SplitShare(uri) is { } split
                    && await Gvfs.SharesAsync(split.Server, user.Text?.Trim(), pass.Text) is { } shares
                    && !shares.Contains(split.Share, StringComparer.OrdinalIgnoreCase))
                {
                    var (message, suggestion) = TypedAddress.MissingShare(split.Server[6..].TrimEnd('/'), split.Share, shares);
                    if (suggestion != null)
                    {
                        address.Text = better = split.Server + Uri.EscapeDataString(suggestion);
                        message += "\n" + L.T("Adres poprawiony - kliknij „Połącz”.");
                    }
                    err = message;
                }
                Pieces.Enable(ok!, true, "");
                w.Status.Error(err, (better != null ? L.T("Połącz") : L.T("Spróbuj ponownie"), Connect));
                return;
            }
            Pieces.Enable(ok!, true, "");
            var path = Gvfs.PathFor(uri);
            if (!_cfg.NetworkPlaces.Any(p => Gvfs.WithoutUser(p).Equals(Gvfs.WithoutUser(uri), StringComparison.OrdinalIgnoreCase)))
                _cfg.NetworkPlaces.Add(Gvfs.WithoutUser(uri));
            _cfg.SidebarNetworkExpanded = true;
            ConfigChanged?.Invoke();
            RefreshMounts(now: true);
            mounted = path;
            w.Close(true);
        }
        ok = w.AddButton(L.T("Połącz"), Connect, primary: true);
        w.AddButton(L.T("Anuluj"), () => w.Close(false));
        await w.ShowDialog<bool>(owner);
        if (mounted != null && saveHost.IsChecked == true)
        {
            var typed = (address.Text ?? "").Trim();
            if (!typed.Contains("://")) typed = "smb://" + typed.TrimStart('/', '\\').Replace('\\', '/');
            if (!Saved(typed) && HostEdit.FromAddress(typed) is { } found)
            {
                var u = user.Text?.Trim() ?? "";
                if (u.Length > 0) found.User = u;
                await HostActions.SaveFoundAsync(owner, found);
            }
        }
        return mounted;
    }

    /// <summary>
    /// Udział wpisany w pasek adresu: najpierw bez pytań (pęk kluczy, gość), potem okno logowania z tym adresem.
    /// Zwraca katalog udziału albo null.
    /// </summary>
    public async Task<string?> MountTypedAsync(string shareUri)
    {
        if (Gvfs.PathFor(shareUri) is { } already) return already;
        App.Ops.Status(L.T($"Łączenie z {shareUri}…"));
        if (await Gvfs.TryMountQuietAsync(shareUri) && Gvfs.PathFor(shareUri) is { } quiet)
        {
            RefreshMounts(now: true);
            return quiet;
        }
        // Serwer pokazuje listę udziałów bez logowania (np. Samba z gościem), a tego udziału na niej nie ma.
        if (Gvfs.SplitShare(shareUri) is { } split && await Gvfs.SharesAsync(split.Server, null, null) is { Count: > 0 } shares
            && !shares.Contains(split.Share, StringComparer.OrdinalIgnoreCase)
            && TopLevel.GetTopLevel(this) is Window owner)
        {
            App.Ops.Status("");
            var (message, suggestion) = TypedAddress.MissingShare(split.Server[6..].TrimEnd('/'), split.Share, shares);
            if (suggestion == null)
            {
                await Dialogs.Info(owner, L.T("Połącz z serwerem"), message);
                return null;
            }
            return await Dialogs.Choose(owner, L.T("Połącz z serwerem"), message, L.T($"Otwórz „{suggestion}”"), L.T("Anuluj")) == 0
                ? await MountTypedAsync(split.Server + Uri.EscapeDataString(suggestion))
                : null;
        }
        return await ConnectToServerAsync(shareUri);
    }

    static readonly IBrush ConnectedBrush = Look.Connected;

    /// <summary>
    /// Kropka stanu na końcu wiersza połączenia: zielona = sesja otwarta, szare kółko = nie połączono.
    /// Sprawdzana co 2 s, póki wiersz jest w oknie (łapie też sesję zamkniętą przez serwer i „Rozłącz”).
    /// </summary>
    static void AddStatusDot(Border row, RemoteConnection c)
    {
        var dot = new Avalonia.Controls.Shapes.Ellipse { Width = 8, Height = 8, StrokeThickness = 1.2, Margin = new Thickness(6, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center };
        var dock = (DockPanel)row.Child!;
        DockPanel.SetDock(dot, Dock.Right);
        dock.Children.Insert(dock.Children.Count - 1, dot); // ostatnie dziecko (nazwa) wypełnia resztę
        bool? shown = null;
        void Update()
        {
            bool on = Remote.IsConnected(c);
            if (shown == on) return;
            shown = on;
            dot.Fill = on ? ConnectedBrush : Brushes.Transparent;
            dot.Stroke = on ? ConnectedBrush : Look.Muted;
        }
        Update();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) => Update();
        row.AttachedToVisualTree += (_, _) => { Update(); timer.Start(); };
        row.DetachedFromVisualTree += (_, _) => timer.Stop();
    }

    Border MakeRow(int level, string text, Control icon, bool? expanded, Action<bool>? onToggle, string? tip = null)
    {
        // Jedna wysokość wszystkich wierszy: znaczek z innej czcionki (⚠, ⏏) nie może podnieść jednego z nich.
        var dock = new DockPanel { Height = 20 };
        Control chevron;
        if (expanded is bool open && onToggle != null)
        {
            var t = new TextBlock { Text = open ? "▾" : "▸", Width = 16, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = Look.Muted };
            var hit = new Border { Background = Brushes.Transparent, Child = t };
            hit.PointerPressed += (_, e) =>
            {
                e.Handled = true;
                onToggle(!open);
            };
            chevron = hit;
        }
        else
        {
            chevron = new Border { Width = 16 };
        }
        DockPanel.SetDock(chevron, Dock.Left);
        dock.Children.Add(chevron);
        icon.Margin = new Thickness(2, 0, 8, 0);
        DockPanel.SetDock(icon, Dock.Left);
        dock.Children.Add(icon);
        dock.Children.Add(new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });

        var row = new Border
        {
            Child = dock,
            Padding = new Thickness(4 + level * 16, 5, 6, 5),
            CornerRadius = new CornerRadius(5),
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        if (tip != null) ToolTip.SetTip(row, tip);
        row.PointerEntered += (_, _) => row.Background = Look.Hover;
        row.PointerExited += (_, _) => row.Background = Brushes.Transparent;
        return row;
    }

    /// <summary>
    /// Zdalna lokalizacja rclone. Zamontowana: zwykły wiersz folderu (menu z „Odłącz”). Niezamontowana: wyszarzona,
    /// klik montuje w ~/Chmura/&lt;nazwa&gt; i otwiera. Foldery bisync tej lokalizacji jako wiersze pod spodem.
    /// </summary>
    Border RemoteRow(RcloneRemote r, MountInfo? mount)
    {
        var type = Rclone.TypeLabel(r.Type);
        var folders = _cloud.Bisync.Where(b => b.Remote == r.Name).ToList();
        Border row;
        if (mount != null)
        {
            var tip = $"rclone: {r.Name}: ({type})\n{mount.Root}" + (mount.Total > 0 ? L.T($"\n{Fmt.Size(mount.Free)} wolne z {Fmt.Size(mount.Total)}") : "");
            row = MakeRow(1, r.Name, Look.Icon(Look.CloudGeo, Look.AccentText), null, null, tip);
            AttachNavigation(row, mount.Root, pinnable: true, fuseMount: mount.Root);
            AttachFileDrop(row, mount.Root, r.Name);
        }
        else
        {
            var dir = CloudRemotes.MountPoint(r.Name);
            row = MakeRow(1, r.Name, Look.Icon(Look.CloudGeo, Look.Muted), null, null,
                L.T($"rclone: {r.Name}: ({type})\nNiepodłączona - kliknij, aby zamontować w {dir}"));
            row.Opacity = 0.75;
            bool pressed = false;
            row.PointerPressed += (_, e) =>
            {
                var props = e.GetCurrentPoint(row).Properties;
                if (props.IsRightButtonPressed)
                {
                    e.Handled = true;
                    var cm = new ContextMenu();
                    var mi = new MenuItem { Header = L.T("Podłącz") };
                    mi.Click += (_, _) => _ = MountRemoteAsync(r.Name, dir);
                    cm.Items.Add(mi);
                    AddOrderMenu(cm, row);
                    cm.Open(row);
                    return;
                }
                pressed = props.IsLeftButtonPressed;
            };
            row.PointerReleased += (_, e) =>
            {
                if (!pressed) return;
                pressed = false;
                e.Handled = true;
                _ = MountRemoteAsync(r.Name, dir);
            };
        }
        if (folders.Count == 0) return row;
        // Wiersz lokalizacji z folderami bisync: jeden blok (kolejność w sekcji przesuwa całość).
        var stack = new StackPanel();
        stack.Children.Add(row);
        _orderOf[row] = ("cloud", "rclone:" + r.Name); // „Przesuń wyżej / niżej” z menu wiersza lokalizacji
        foreach (var f in folders)
        {
            var sub = MakeRow(2, L.T($"{Path.GetFileName(f.LocalPath)} (bisync)"), Look.Symbol(Look.Sym.Sync, 14, Look.AccentText), null, null,
                L.T($"{f.LocalPath}\nFolder synchronizowany z {f.Remote}: (rclone bisync)"));
            AttachNavigation(sub, f.LocalPath, pinnable: true);
            AttachFileDrop(sub, f.LocalPath, Path.GetFileName(f.LocalPath));
            stack.Children.Add(sub);
        }
        return new Border { Child = stack };
    }

    /// <summary>
    /// Przed odłączeniem chmury rclone: pliki, które jeszcze się wysyłają, zostałyby tylko na tym komputerze (do
    /// następnego podłączenia). Czeka do 2 minut ze stanem w pasku, potem pyta. False = nie odłączać.
    /// </summary>
    async Task<bool> WaitForUploadsAsync(string dir)
    {
        var name = Path.GetFileName(dir.TrimEnd('/'));
        var until = DateTime.UtcNow.AddMinutes(2);
        int pending;
        while ((pending = await Task.Run(() => CloudRemotes.PendingUploads(dir))) > 0)
        {
            if (DateTime.UtcNow > until)
            {
                if (TopLevel.GetTopLevel(this) is not Window owner) return false;
                if (await Dialogs.Confirm(owner, L.T("Odłącz"),
                        L.T($"Do {name} wciąż wysyła się plików: {pending}. Jeśli odłączysz teraz, zostaną na tym komputerze i wyślą się dopiero przy następnym podłączeniu."),
                        L.T("Odłącz mimo to"), L.T("Czekaj dalej")))
                    return true;
                until = DateTime.UtcNow.AddMinutes(2);
            }
            App.Ops.Status(L.T($"Czekam na wysłanie plików do {name} przed odłączeniem: {pending}…"));
            await Task.Delay(1000);
        }
        return true;
    }

    async Task MountRemoteAsync(string remote, string dir)
    {
        App.Ops.Status(L.T($"Podłączanie {remote}…"));
        var error = await CloudRemotes.MountAsync(remote, dir);
        if (error != null)
        {
            await Problem(this, L.T("Chmura"), L.T($"Nie udało się podłączyć {remote}:\n{error}") + "\n\n" + L.T("Sprawdź internet i logowanie do tej usługi w rclone, a potem spróbuj ponownie."),
                L.T("Spróbuj ponownie"), () => _ = MountRemoteAsync(remote, dir));
            return;
        }
        App.Ops.Status(L.T($"Podłączono {remote} w {dir}"));
        RefreshMounts(now: true);
        NavigateRequested?.Invoke(dir);
    }

    /// <summary>Niezamontowana partycja: wyszarzona; klik = zamontuj (udisks) i otwórz, prawy klik = menu montowania.</summary>
    Border UnmountedRow(BlockDevice d)
    {
        var name = _unmountedNames.GetValueOrDefault(d.Path) ?? BlockDevices.DisplayName(d, Fmt.Size);
        var tip = d.IsLocked
            ? L.T($"{d.Path} · {Fmt.Size(d.Size)}\nZaszyfrowany (LUKS) - kliknij, aby odblokować")
            : L.T($"{d.Path} · {d.FsType} · {Fmt.Size(d.Size)}\nNiezamontowany - kliknij, aby zamontować");
        var icon = d.IsLocked ? Look.Symbol(Look.Sym.Lock, 16, Look.Muted) : Look.DriveIcon(false, d.Removable, image: d.IsImage);
        icon.Opacity = 0.6;
        var row = MakeRow(1, name, icon, null, null, tip);
        row.Opacity = 0.75;
        bool pressed = false;
        row.PointerPressed += (_, e) =>
        {
            var props = e.GetCurrentPoint(row).Properties;
            if (props.IsRightButtonPressed)
            {
                e.Handled = true;
                var cm = new ContextMenu();
                var mount = new MenuItem { Header = d.IsLocked ? L.T("Odblokuj…") : L.T("Zamontuj") };
                mount.Click += (_, _) => _ = MountAndOpenAsync(d);
                cm.Items.Add(mount);
                if (!d.IsLocked && !d.IsImage)
                {
                    var permanent = new MenuItem { Header = L.T("Zamontuj na stałe…") };
                    permanent.Click += (_, _) => _ = MountPermanentlyAsync(d);
                    cm.Items.Add(permanent);
                }
                if (CanEject(d.Path))
                {
                    var eject = new MenuItem { Header = EjectText(d.IsImage) };
                    eject.Click += (_, _) => _ = EjectAsync(d.Path);
                    cm.Items.Add(eject);
                }
                cm.Open(row);
                return;
            }
            pressed = props.IsLeftButtonPressed;
        };
        row.PointerReleased += (_, e) =>
        {
            if (!pressed) return;
            pressed = false;
            e.Handled = true;
            _ = MountAndOpenAsync(d);
        };
        return row;
    }

    async Task MountAndOpenAsync(BlockDevice d)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var root = await Drives.MountAsync(owner, d);
        RefreshMounts(now: true);
        if (root != null) NavigateRequested?.Invoke(root);
    }

    /// <summary>Dysk na USB albo karta, z którego nie działa system (z ostatniego odczytu listy dysków).</summary>
    bool CanEject(string device) => DriveEject.For(_devices, device, Fmt.Size) != null;

    /// <summary>
    /// Urządzenie tego dysku na liście z lsblk. Jądro podaje czasem inną nazwę niż lsblk (wnętrze LUKS z btrfs:
    /// <c>/dev/dm-0</c> zamiast <c>/dev/mapper/kopie</c>), wtedy wskazuje je punkt montowania.
    /// </summary>
    static string DeviceOf(IReadOnlyList<BlockDevice> devices, MountInfo m) => devices.Any(d => d.Path == m.Source) ? m.Source : m.Root;

    static string EjectText(bool image) => image ? L.T("Odłącz obraz") : L.T("Bezpiecznie odłącz");

    async Task EjectAsync(string device)
    {
        if (TopLevel.GetTopLevel(this) is not MainWindow window) return;
        await Drives.EjectAsync(window, device);
        RefreshMounts(now: true);
    }

    /// <summary>Znak ⏏ na końcu wiersza dysku wymiennego i otwartego obrazu, jak w innych menedżerach plików.</summary>
    void AddEjectButton(Border row, string device, bool image)
    {
        var icon = Look.Icon(Look.EjectGeo, Look.Muted, 11);
        // Przycisk, a nie sam obrazek: tylko wtedy widzą go czytniki ekranu. Klik nie otwiera przy okazji dysku.
        var hit = new Button { Background = Brushes.Transparent, BorderThickness = default, Padding = new Thickness(8, 4), MinHeight = 0, Content = icon, Focusable = false, Name = "Eject" };
        ToolTip.SetTip(hit, EjectText(image));
        Avalonia.Automation.AutomationProperties.SetName(hit, EjectText(image));
        hit.Click += (_, _) => _ = EjectAsync(device);
        DockPanel.SetDock(hit, Dock.Right);
        var dock = (DockPanel)row.Child!;
        dock.Children.Insert(dock.Children.Count - 1, hit); // nazwa jest ostatnia i zajmuje resztę miejsca
    }

    async Task MountPermanentlyAsync(BlockDevice d)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var root = await Drives.MountPermanentlyAsync(owner, d);
        RefreshMounts(now: true);
        if (root != null) NavigateRequested?.Invoke(root);
    }

    void AttachNavigation(Border row, string path, bool pinnable, PinnedFolder? pin = null, GvfsMount? gvfs = null, MountInfo? drive = null, string? fuseMount = null)
    {
        bool pressed = false;
        row.PointerPressed += (_, e) =>
        {
            var props = e.GetCurrentPoint(row).Properties;
            if (props.IsRightButtonPressed)
            {
                e.Handled = true;
                ShowMenu(row, path, pinnable, pin, gvfs, drive, fuseMount);
                return;
            }
            pressed = props.IsLeftButtonPressed;
        };
        row.PointerReleased += (_, e) =>
        {
            if (!pressed) return;
            pressed = false;
            e.Handled = true;
            if (!Available(path))
            {
                App.Ops.Warn(L.T($"Folder jest niedostępny:\n{path}"));
                return;
            }
            NavigateRequested?.Invoke(path);
        };
    }

    void ShowMenu(Control anchor, string path, bool pinnable, PinnedFolder? pin, GvfsMount? gvfs = null, MountInfo? drive = null, string? fuseMount = null)
    {
        var cm = new ContextMenu();
        void Add(string header, Action action, string? blocked = null)
        {
            var mi = new MenuItem { Header = Why(header, blocked), IsEnabled = blocked == null };
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }
        bool exists = Available(path);
        var gone = exists ? null : L.T("folder niedostępny");
        Add(L.T("Otwórz w aktywnym panelu"), () => NavigateRequested?.Invoke(path), gone);
        if (!KnownPaths.IsThisPc(path)) Add(L.T("Otwórz w nowym obszarze"), () => OpenInNewWorkspaceRequested?.Invoke(path), gone);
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
            Add(L.T("Odepnij"), () => Unpin(pin.Path));
        }
        else if (pinnable)
        {
            cm.Items.Add(new Separator());
            if (IsPinned(path)) Add(L.T("Odepnij z paska bocznego"), () => Unpin(path));
            else Add(L.T("Przypnij do paska bocznego"), () => Pin(path), gone);
        }
        if (KnownPaths.IsTrash(path))
        {
            cm.Items.Add(new Separator());
            Add(L.T("Opróżnij kosz"), () => _ = App.Ops.EmptyTrashAsync());
        }
        if (RemotePath.IsRemote(path))
        {
            if (Remote.ConnectionFor(path) is { Protocol: RemoteProtocol.Sftp } ssh)
            {
                cm.Items.Add(new Separator());
                Add(L.T("Terminal SSH tutaj"), () => HostActions.OpenSshHere(ssh, RemotePath.ServerPath(path)));
            }
        }
        else if (!KnownPaths.IsVirtualPlace(path))
        {
            cm.Items.Add(new Separator());
            Add(L.T("Otwórz terminal tutaj"), () => Dialogs.OpenTerminal(this, path), gvfs != null ? L.T("nie działa na koncie sieciowym") : gone);
            if (AdminMode.Available && gvfs == null)
                Add(L.T("Otwórz jako administrator"), () =>
                {
                    if (AdminMode.Launch(path) is { } error && TopLevel.GetTopLevel(this) is Window owner)
                        _ = Dialogs.Info(owner, L.T("Otwórz jako administrator"), error);
                }, gone);
            Add(L.T("Analizuj zajętość…"), () => DiskUsageWindow.ShowFor(path), gone);
            Add(L.T("Znajdź duplikaty…"), () => DuplicatesWindow.ShowFor(path), gone);
            Add(L.T("Porządki…"), () => TidyWindow.ShowFor(path), gone);
        }
        // Zamontowany dysk (nie systemowy): odmontowanie przez udisks i montowanie na stałe (fstab).
        if (drive is { Root: not "/" } && drive.Source.StartsWith("/dev/", StringComparison.Ordinal))
        {
            var device = drive.Source;
            var whole = DeviceOf(_devices, drive);
            bool image = drive.Image != null;
            cm.Items.Add(new Separator());
            if (CanEject(whole)) Add(EjectText(image), () => _ = EjectAsync(whole));
            // Obok „Bezpiecznie odłącz” (całe urządzenie) to samo słowo z dopiskiem: odłącza tylko tę partycję.
            if (!image || !CanEject(whole)) Add(CanEject(whole) ? L.T("Odłącz tylko tę partycję") : L.T("Odłącz"), () => _ = UnmountDriveAsync(device, drive));
            if (!image) Add(L.T("Zamontuj na stałe…"), async () =>
            {
                if (await Task.Run(() => Drives.Find(device)) is { } d) await MountPermanentlyAsync(d);
            });
            // ext4 / btrfs sformatowany jako root: katalog główny bez prawa zapisu dla użytkownika.
            if (!image && DriveTakeoverUi.Candidate(drive.Root) is { } takeover)
                Add(L.T("Przejmij dysk…"), async () =>
                {
                    if (TopLevel.GetTopLevel(this) is Window owner && await DriveTakeoverUi.OfferAsync(owner, takeover))
                        NavigateRequested?.Invoke(takeover.Root);
                });
        }
        if (fuseMount != null)
        {
            cm.Items.Add(new Separator());
            Add(L.T("Odłącz"), () => _ = UnmountFuseAsync(fuseMount));
        }
        if (gvfs != null)
        {
            cm.Items.Add(new Separator());
            Add(L.T("Odłącz"), () => _ = UnmountGvfsAsync(gvfs));
        }
        AddOrderMenu(cm, anchor);
        cm.Open(anchor);
    }

    /// <summary>Niedostępna pozycja menu mówi dlaczego: w menu nie ma gdzie dać dymka, który widać od razu.</summary>
    static string Why(string header, string? blocked) => blocked == null ? header : $"{header} ({blocked})";

    async Task UnmountDriveAsync(string device, MountInfo drive)
    {
        var error = await Drives.UnmountAsync(device);
        var busy = error == null ? null : await Drives.InUseAsync(drive.Name, [drive.Root]);
        RefreshMounts(now: true);
        if (error != null)
            await Problem(this, L.T("Odłącz"), busy ?? L.T($"Nie udało się odłączyć:\n{error}") + "\n\n" + L.T("Zamknij programy, które mają otwarte pliki z tego dysku, i spróbuj ponownie."),
                L.T("Spróbuj ponownie"), () => _ = UnmountDriveAsync(device, drive));
    }

    async Task UnmountGvfsAsync(GvfsMount gvfs)
    {
        var error = await Gvfs.UnmountAsync(gvfs.Path);
        RefreshMounts(now: true);
        if (!string.IsNullOrEmpty(error))
            await Problem(this, L.T("Odłącz"), L.T($"Nie udało się odłączyć:\n{error}") + "\n\n" + L.T("Zamknij programy, które mają otwarte pliki z tego dysku, i spróbuj ponownie."),
                L.T("Spróbuj ponownie"), () => _ = UnmountGvfsAsync(gvfs));
    }

    async Task UnmountFuseAsync(string fuseMount)
    {
        if (!await WaitForUploadsAsync(fuseMount)) return;
        if (await CloudRemotes.UnmountAsync(fuseMount, lazy: false) is { } error
            && TopLevel.GetTopLevel(this) is Window owner && await Dialogs.Confirm(owner, L.T("Odłącz"),
                L.T($"Nie udało się odłączyć {fuseMount}:\n{error}\n\nCzy odłączyć, gdy programy zamkną pliki? Zapisy, które jeszcze trwają, mogą się nie dokończyć."),
                L.T("Odłącz po zamknięciu plików"), L.T("Anuluj"))
            && await CloudRemotes.UnmountAsync(fuseMount, lazy: true) is { } again)
            await Problem(this, L.T("Odłącz"), L.T($"Nie udało się odłączyć:\n{again}") + "\n\n" + L.T("Zamknij programy, które mają otwarte pliki z tego dysku, i spróbuj ponownie."),
                L.T("Spróbuj ponownie"), () => _ = UnmountFuseAsync(fuseMount));
        RefreshMounts(now: true);
    }

    async void RenamePin(PinnedFolder pin)
    {
        if (TopLevel.GetTopLevel(this) is not Window w) return;
        var current = string.IsNullOrWhiteSpace(pin.Name) ? PathUtil.DisplayName(pin.Path) : pin.Name!;
        var name = (await Dialogs.Input(w, L.T("Nazwa na pasku"), L.T("Nazwa wyświetlana (puste = nazwa folderu):"), current, ok: L.T("Zapisz")))?.Trim();
        if (name == null) return;
        pin.Name = name.Length == 0 || name == PathUtil.DisplayName(pin.Path) ? null : name;
        Rebuild();
        ConfigChanged?.Invoke();
    }

    // ---------------------------------------------------------- upuszczanie

    /// <param name="copyOnly">Zawsze kopiuj (np. udostępniony folder - oryginał zostaje na miejscu).</param>
    /// <summary>Kosz (Linux: freedesktop, ten sam co w Dolphinie) - na końcu folderów użytkownika, jak w Dolphinie.</summary>
    Border TrashRow()
    {
        var row = MakeRow(1, L.T("Kosz"), Look.Icon(Look.TrashGeo, Look.Muted), null, null, L.T("Kosz - ten sam co w Dolphinie i innych menedżerach plików"));
        AttachNavigation(row, KnownPaths.Trash, pinnable: false);
        // Upuszczone pliki trafiają do kosza (z „Cofnij”), jak przy Delete.
        DragDrop.SetAllowDrop(row, true);
        void Over(object? sender, DragEventArgs e)
        {
            var paths = FilePane.PathsFrom(e.DataTransfer);
            bool ok = FilePane.CanDropToTrash(paths) && (e.DragEffects & DragDropEffects.Move) != 0;
            e.DragEffects = ok ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
            row.Background = ok ? Look.AccentSoft : Brushes.Transparent;
            if (ok) App.Ops.Status(L.T("Przenieś do kosza"));
        }
        row.AddHandler(DragDrop.DragEnterEvent, Over);
        row.AddHandler(DragDrop.DragOverEvent, Over);
        row.AddHandler(DragDrop.DragLeaveEvent, (_, _) => row.Background = Brushes.Transparent);
        row.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            row.Background = Brushes.Transparent;
            var allowed = e.DragEffects;
            var paths = FilePane.PathsFrom(e.DataTransfer);
            e.Handled = true;
            if (!FilePane.CanDropToTrash(paths) || (allowed & DragDropEffects.Move) == 0)
            {
                e.DragEffects = DragDropEffects.None;
                return;
            }
            e.DragEffects = (allowed & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy : DragDropEffects.None;
            var list = paths.ToList();
            Dispatcher.UIThread.Post(async () => await App.Ops.DeleteAsync(list, permanent: false));
        });
        return row;
    }

    void AttachFileDrop(Border row, string folder, string name, bool copyOnly = false)
    {
        DragDrop.SetAllowDrop(row, true);
        void Over(object? sender, DragEventArgs e)
        {
            var allowed = e.DragEffects;
            var paths = FilePane.PathsFrom(e.DataTransfer);
            var effect = paths.Length == 0 ? DragDropEffects.None : FilePane.ComputeEffect(e, allowed, paths, folder);
            if (copyOnly && effect != DragDropEffects.None) effect = DragDropEffects.Copy;
            e.DragEffects = FilePane.Shown(effect, allowed);
            e.Handled = true;
            row.Background = effect == DragDropEffects.None ? Brushes.Transparent : Look.AccentSoft;
            if (effect != DragDropEffects.None) App.Ops.Status(FilePane.DropText(effect, name));
        }
        row.AddHandler(DragDrop.DragEnterEvent, Over);
        row.AddHandler(DragDrop.DragOverEvent, Over);
        row.AddHandler(DragDrop.DragLeaveEvent, (_, _) => row.Background = Brushes.Transparent);
        row.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            row.Background = Brushes.Transparent;
            var allowed = e.DragEffects;
            var paths = FilePane.PathsFrom(e.DataTransfer);
            if (paths.Length == 0) return;
            var effect = FilePane.ComputeEffect(e, allowed, paths, folder);
            e.Handled = true;
            if (effect == DragDropEffects.None) return;
            e.DragEffects = (allowed & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy : DragDropEffects.None;
            FilePane.Drop(paths, folder, copyOnly ? DragDropEffects.Copy : effect);
        });
    }
}
