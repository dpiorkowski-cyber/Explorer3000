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
public sealed class Sidebar : UserControl
{
    const string PinFormat = "Explorer3000.PinnedIndex";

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

    Point _pinPress;
    int _pinPressIndex = -1;

    public Sidebar(AppConfig cfg)
    {
        _cfg = cfg;

        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _rows,
            Padding = new Thickness(4, 0, 4, 6),
        };

        // Nagłówek „Miejsca” nad sekcjami, jak „Przypięte” niżej i „Ulubione” / „Synchronizacja” po prawej.
        var placesHeader = new TextBlock { Text = "Miejsca", FontWeight = FontWeights.SemiBold, Margin = new Thickness(12, 6, 6, 4) };
        placesHeader.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        var placesBlock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(placesHeader, Dock.Top);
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
            ToolTip = "Przeciągnij, żeby zmienić podział",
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

        _dragText = new TextBlock { Foreground = Brushes.White, FontWeight = FontWeights.SemiBold };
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

        Rebuild();
        RefreshDrives();
    }

    // =====================================================================
    // Przypięte - API dla reszty aplikacji
    // =====================================================================

    public bool IsPinned(string path) => _cfg.Pinned.Any(p => PathUtil.SamePath(p.Path, path));

    public void Pin(string path)
    {
        if (IsPinned(path) || !(IsNetwork(path) || Directory.Exists(path))) return;
        _cfg.Pinned.Add(new PinnedFolder { Path = PathUtil.Normalize(path) });
        Rebuild();
        ConfigChanged?.Invoke();
    }

    public void Unpin(string path)
    {
        if (_cfg.Pinned.RemoveAll(p => PathUtil.SamePath(p.Path, path)) > 0)
        {
            Rebuild();
            ConfigChanged?.Invoke();
        }
    }

    void MovePin(int from, int to)
    {
        if (from < 0 || from >= _cfg.Pinned.Count || from == to) return;
        var item = _cfg.Pinned[from];
        _cfg.Pinned.RemoveAt(from);
        to = Math.Clamp(to, 0, _cfg.Pinned.Count);
        _cfg.Pinned.Insert(to, item);
        Rebuild();
        ConfigChanged?.Invoke();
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
    static bool IsNetwork(string path) => path.StartsWith(@"\\", StringComparison.Ordinal);

    static bool Available(string path) => KnownPaths.IsThisPc(path) || IsNetwork(path) || Directory.Exists(path);

    IntPtr OwnerHandle => Window.GetWindow(this) is { } w ? new System.Windows.Interop.WindowInteropHelper(w).Handle : IntPtr.Zero;

    /// <summary>Rozwinięta: podział według belki. Zwinięta: tylko nagłówek „Przypięte” na dole paska.</summary>
    void ApplyPinnedLayout()
    {
        bool open = !_cfg.SidebarPinnedCollapsed;
        _topRow.Height = new GridLength(open ? 1 - _cfg.SidebarPinnedRatio : 1, GridUnitType.Star);
        _pinRow.Height = open ? new GridLength(_cfg.SidebarPinnedRatio, GridUnitType.Star) : GridLength.Auto;
        _splitter.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        _pinScroll.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        _pinChevron.Text = open ? "▾" : "▸";
    }

    /// <summary>Nagłówek „Przypięte”: kliknięcie zwija i rozwija, upuszczony folder zostaje przypięty.</summary>
    FrameworkElement BuildPinnedHeader()
    {
        var header = new TextBlock { Text = "Przypięte", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        header.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        _pinChevron.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        line.Children.Add(_pinChevron);
        line.Children.Add(header);
        var box = new Border { Child = line, Background = Brushes.Transparent, Padding = new Thickness(8, 6, 6, 4), Cursor = Cursors.Hand, ToolTip = "Zwiń / rozwiń" };
        box.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            _cfg.SidebarPinnedCollapsed = !_cfg.SidebarPinnedCollapsed;
            ApplyPinnedLayout();
            ConfigChanged?.Invoke();
        };
        AttachPinDropZone(box, header);
        return box;
    }

    // =====================================================================
    // Budowanie listy
    // =====================================================================

    public void Rebuild()
    {
        _rows.Children.Clear();
        _orderOf.Clear();
        _sectionKeys.Clear();

        // --- Ten komputer + dyski
        bool pcOpen = _cfg.SidebarThisPcExpanded;
        var pcRow = MakeRow(0, "Ten komputer", null, SymbolRegular.Desktop24, pcOpen, v =>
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
                    AttachFileDrop(row, d.Root, d.DisplayName, pinIndex: null);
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
        AttachFileDrop(userRow, KnownPaths.Profile, Environment.UserName, pinIndex: null);
        _rows.Children.Add(userRow);
        if (userOpen)
        {
            var children = new (string Name, string Path)[]
            {
                ("AppData", KnownPaths.AppData),
                ("Pobrane", KnownPaths.Downloads),
                ("Pulpit", KnownPaths.Desktop),
                ("Dokumenty", KnownPaths.Documents),
                ("Obrazy", KnownPaths.Pictures),
                ("Muzyka", KnownPaths.Music),
                ("Wideo", KnownPaths.Videos),
            };
            AddSection("user", children.Where(c => !string.IsNullOrEmpty(c.Path) && Directory.Exists(c.Path))
                .Select(c => (c.Path, (Func<Border>)(() =>
                {
                    var row = MakeRow(1, c.Name, ShellPathIcons.Get(c.Path), null, null, null);
                    AttachNavigation(row, c.Path, pinnable: true);
                    AttachFileDrop(row, c.Path, c.Name, pinIndex: null);
                    return row;
                }))));
        }

        // --- Chmura
        if (_cloud.Count > 0)
        {
            bool open = _cfg.SidebarCloudExpanded;
            _rows.Children.Add(SectionRow("Chmura", SymbolRegular.Cloud24, open, v => _cfg.SidebarCloudExpanded = v));
            if (open)
            {
                AddSection("cloud", _cloud.Select(c => (c.Key, (Func<Border>)(() =>
                {
                    if (c.Offline)
                    {
                        var off = MakeRow(1, c.Name + " (offline)", null, SymbolRegular.CloudOff24, null, null,
                            tooltip: $"{c.Name} nie jest uruchomiony.\nKliknij, aby go uruchomić - dysk pojawi się na liście po chwili.");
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
                            var run = new MenuItem { Header = $"Uruchom {c.Name}" };
                            run.Click += (_, _) => LaunchCloud(c);
                            cm.Items.Add(run);
                            AddOrderMenu(cm, off);
                            cm.IsOpen = true;
                        };
                        return off;
                    }
                    var row = MakeRow(1, c.Name, ShellPathIcons.Get(c.Path), null, null, null, tooltip: c.Path);
                    AttachNavigation(row, c.Path, pinnable: true);
                    AttachFileDrop(row, c.Path, c.Name, pinIndex: null);
                    return row;
                }))));
            }
        }

        // --- Sieć
        {
            bool open = _cfg.SidebarNetworkExpanded;
            var netRow = SectionRow("Sieć", SymbolRegular.Globe24, open, v => _cfg.SidebarNetworkExpanded = v);
            netRow.MouseRightButtonUp += (_, e) =>
            {
                e.Handled = true;
                ShowNetworkAddMenu(netRow);
            };
            _rows.Children.Add(netRow);
            if (open)
            {
                var items = _mapped.Select(m => ("drive:" + m.Letter, (Func<Border>)(() =>
                {
                    var row = MakeRow(1, m.DisplayName, m.Connected ? ShellPathIcons.Get(m.Root) : null,
                        m.Connected ? null : SymbolRegular.PlugDisconnected24, null, null,
                        tooltip: m.Connected ? $"{m.Remote}\nDysk sieciowy {m.Letter}" : $"{m.Remote}\nOdłączony - kliknij, aby połączyć");
                    if (!m.Connected) row.Opacity = 0.6;
                    AttachMappedDrive(row, m);
                    if (m.Connected) AttachFileDrop(row, m.Root, m.DisplayName, pinIndex: null);
                    return row;
                }))).Concat(_cfg.NetworkPlaces.Select(place => (place, (Func<Border>)(() =>
                {
                    var name = Network.IsServerRoot(place) ? place.TrimStart('\\') : Network.ShareName(place);
                    var row = MakeRow(1, name, null, Network.IsServerRoot(place) ? SymbolRegular.Server24 : SymbolRegular.FolderGlobe20, null, null, tooltip: place);
                    AttachNavigation(row, place, pinnable: !Network.IsServerRoot(place), networkPlace: place);
                    if (!Network.IsServerRoot(place)) AttachFileDrop(row, place, name, pinIndex: null);
                    return row;
                })))).Concat(_cfg.RemoteConnections.Select(c => ("remote:" + c.Id, (Func<Border>)(() =>
                {
                    var row = MakeRow(1, c.DisplayName, null, SymbolRegular.Server24, null, null,
                        tooltip: c.Describe());
                    AddStatusDot(row, c);
                    // Podpowiedź na bieżąco: stan sesji i (po połączeniu) rodzaj wymiany kluczy.
                    row.MouseEnter += (_, _) => row.ToolTip = c.Describe() + "\n" + (Remote.IsConnected(c) ? "Połączono" : "Nie połączono");
                    AttachRemote(row, c);
                    return row;
                }))));
                AddSection("net", items);
                var add = MakeRow(1, "Dodaj…", null, SymbolRegular.Add24, null, null,
                    tooltip: "Mapuj dysk sieciowy albo dodaj lokalizację (np. \\\\truenas\\dane)");
                add.Opacity = 0.75;
                add.MouseLeftButtonUp += (_, e) =>
                {
                    e.Handled = true;
                    ShowNetworkAddMenu(add);
                };
                _rows.Children.Add(add);
            }
        }

        // --- WSL i kontenery
        if (_wsl.Count > 0)
        {
            bool open = _cfg.SidebarVirtualExpanded;
            _rows.Children.Add(SectionRow("WSL i kontenery", SymbolRegular.Box24, open, v => _cfg.SidebarVirtualExpanded = v));
            if (open)
            {
                AddSection("wsl", _wsl.Select(w => (w.Path, (Func<Border>)(() =>
                {
                    var row = MakeRow(1, w.Name, null, w.Name.StartsWith("docker", StringComparison.OrdinalIgnoreCase) ? SymbolRegular.Cube24 : SymbolRegular.WindowConsole20, null, null,
                        tooltip: $"{w.Path}\nOtwarcie uruchamia system w WSL, jeśli nie działa");
                    AttachNavigation(row, w.Path, pinnable: true);
                    AttachFileDrop(row, w.Path, w.Name, pinIndex: null);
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
            ("Ten komputer", Ordered("pc", _drives.Where(d => d.Type != DriveType.Network && !_cloud.Any(c => !c.Offline && PathUtil.SamePath(c.Path, d.Root)))
                .Select(d => (d.Root, d.DisplayName, d.Root)))),
            (Environment.UserName, new[]
                {
                    (Environment.UserName, KnownPaths.Profile),
                    ("Pobrane", KnownPaths.Downloads),
                    ("Pulpit", KnownPaths.Desktop),
                    ("Dokumenty", KnownPaths.Documents),
                    ("Obrazy", KnownPaths.Pictures),
                    ("Muzyka", KnownPaths.Music),
                    ("Wideo", KnownPaths.Videos),
                }.Where(c => !string.IsNullOrEmpty(c.Item2) && Directory.Exists(c.Item2)).ToList()),
            ("Chmura", Ordered("cloud", _cloud.Where(c => !c.Offline).Select(c => (c.Key, c.Name, c.Path)))),
            ("Sieć", Ordered("net", _mapped.Where(m => m.Connected).Select(m => ("drive:" + m.Letter, m.DisplayName, m.Root))
                .Concat(_cfg.NetworkPlaces.Where(p => !Network.IsServerRoot(p)).Select(p => (p, Network.ShareName(p), p))))),
            ("WSL i kontenery", Ordered("wsl", _wsl.Select(w => (w.Path, w.Name, w.Path)))),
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
        var up = new MenuItem { Header = "Przesuń wyżej", IsEnabled = i > 0 };
        up.Click += (_, _) => MoveItem(o.Section, o.Key, i - 1);
        var down = new MenuItem { Header = "Przesuń niżej", IsEnabled = i < keys.Count - 1 };
        down.Click += (_, _) => MoveItem(o.Section, o.Key, i + 1);
        cm.Items.Add(up);
        cm.Items.Add(down);
    }

    /// <summary>Przeciąganie elementu w obrębie jego sekcji: kreska nad albo pod wierszem docelowym, jak w panelu ulubionych.</summary>
    void AttachOrder(Border row, string section, string key)
    {
        _orderOf[row] = (section, key);
        row.AllowDrop = true;
        var basePadding = row.Padding;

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
        void Hide()
        {
            row.BorderThickness = new Thickness(0);
            row.Padding = basePadding;
        }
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
            bool up = from > target;
            row.SetResourceReference(Border.BorderBrushProperty, "E3AccentBrush");
            row.BorderThickness = up ? new Thickness(0, 2, 0, 0) : new Thickness(0, 0, 0, 2);
            row.Padding = up
                ? new Thickness(basePadding.Left, Math.Max(0, basePadding.Top - 2), basePadding.Right, basePadding.Bottom)
                : new Thickness(basePadding.Left, basePadding.Top, basePadding.Right, Math.Max(0, basePadding.Bottom - 2));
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
            App.Ops.Warn($"Nie udało się uruchomić {place.Name}:\n{ex.Message}");
            return;
        }
        App.Ops.Status($"Uruchamianie {place.Name}… dysk pojawi się na pasku po zalogowaniu programu.");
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

    static readonly Brush ConnectedBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x3B, 0xB2, 0x73)));
    static Brush Freeze(Brush b) { b.Freeze(); return b; }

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
        var map = new MenuItem { Header = "Mapuj dysk sieciowy…" };
        map.Click += (_, _) =>
        {
            if (Network.ShowMapDialog(OwnerHandle)) RefreshDrives();
        };
        var place = new MenuItem { Header = "Dodaj lokalizację sieciową…" };
        place.Click += (_, _) => AddNetworkPlace();
        var sftp = new MenuItem { Header = "Połączenie SFTP / FTP…" };
        sftp.Click += (_, _) => EditRemote(null);
        var keys = new MenuItem { Header = "Klucze SSH…" };
        keys.Click += (_, _) => ShowSshKeys(null);
        cm.Items.Add(map);
        cm.Items.Add(place);
        cm.Items.Add(sftp);
        cm.Items.Add(keys);
        cm.IsOpen = true;
    }

    /// <summary>Okno kluczy SSH; z menu połączenia to połączenie jest wybrane do instalacji klucza.</summary>
    void ShowSshKeys(RemoteConnection? c)
    {
        new SshKeysDialog(c, pick: false) { Owner = Window.GetWindow(this) }.ShowDialog();
        ConfigChanged?.Invoke();
    }

    // =====================================================================
    // Połączenia SFTP / FTP / FTPS
    // =====================================================================

    /// <summary>Nowe (null) albo edytowane połączenie; po zapisie nowe od razu się otwiera.</summary>
    void EditRemote(RemoteConnection? existing)
    {
        var dlg = new RemoteConnectionDialog(existing ?? new RemoteConnection(), existing == null) { Owner = Window.GetWindow(this) };
        if (dlg.ShowDialog() != true) return;
        var c = dlg.Result;
        int i = existing == null ? -1 : _cfg.RemoteConnections.IndexOf(existing);
        if (i >= 0)
        {
            Remote.Disconnect(existing!);
            _cfg.RemoteConnections[i] = c;
        }
        else
        {
            _cfg.RemoteConnections.Add(c);
            _cfg.SidebarNetworkExpanded = true;
        }
        Rebuild();
        ConfigChanged?.Invoke();
        if (existing == null) _ = OpenRemote(c, newWorkspace: false);
    }

    async Task OpenRemote(RemoteConnection c, bool newWorkspace)
    {
        try
        {
            App.Ops.Status($"Łączenie z {c.Host}…");
            var uri = await Remote.StartUriAsync(c);
            App.Ops.Status("");
            if (newWorkspace) OpenInNewWorkspaceRequested?.Invoke(uri);
            else NavigateRequested?.Invoke(uri);
        }
        catch (OperationCanceledException)
        {
            App.Ops.Status("");
        }
        catch (Exception ex)
        {
            App.Ops.Status("");
            App.Ops.Warn($"Nie udało się połączyć z {c.DisplayName}:\n{ex.Message}");
        }
    }

    void AttachRemote(Border row, RemoteConnection c)
    {
        row.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            _ = OpenRemote(c, newWorkspace: false);
        };
        row.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            var cm = new ContextMenu { PlacementTarget = row, Placement = PlacementMode.MousePoint };
            void Add(string header, Action action, bool enabled = true)
            {
                var mi = new MenuItem { Header = header, IsEnabled = enabled };
                mi.Click += (_, _) => action();
                cm.Items.Add(mi);
            }
            Add("Otwórz w aktywnym panelu", () => _ = OpenRemote(c, newWorkspace: false));
            Add("Otwórz w nowym obszarze", () => _ = OpenRemote(c, newWorkspace: true));
            cm.Items.Add(new Separator());
            Add("Edytuj połączenie…", () => EditRemote(c));
            if (c.Protocol == RemoteProtocol.Sftp) Add("Klucze SSH…", () => ShowSshKeys(c));
            Add("Rozłącz", () =>
            {
                Remote.Disconnect(c);
                App.Ops.Status($"Rozłączono {c.DisplayName}");
            }, Remote.IsConnected(c));
            bool hasSecret = Remote.Secrets?.Get(c.CredentialTarget) != null;
            Add(c.Auth == RemoteAuth.Key ? "Zapomnij hasło do klucza" : "Zapomnij hasło", () =>
            {
                Remote.Secrets?.Delete(c.CredentialTarget);
                App.Ops.Status("Usunięto hasło z Menedżera poświadczeń");
            }, hasSecret);
            if (c.Protocol == RemoteProtocol.Sftp) Add("Zapomnij klucz serwera…", () =>
            {
                if (MessageBox.Show(Window.GetWindow(this),
                        $"Zapomnieć zaufany klucz serwera {c.Host}?\n{c.HostKeySha256}\n\nPrzy następnym połączeniu trzeba będzie ponownie sprawdzić odcisk. " +
                        "Rób to tylko, gdy wiesz, że serwer zmienił klucz (np. po reinstalacji).",
                        "Klucz serwera", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
                Remote.Disconnect(c);
                c.HostKeyAlgorithm = null;
                c.HostKeySha256 = null;
                ConfigChanged?.Invoke();
            }, c.HostKeySha256 != null);
            if (c.Protocol == RemoteProtocol.Ftps)
                Add("Zapomnij certyfikat serwera…", () =>
                {
                    if (MessageBox.Show(Window.GetWindow(this),
                            $"Zapomnieć zaufany certyfikat serwera {c.Host}?\n{c.CertificateSha256}\n\nPrzy następnym połączeniu trzeba będzie ponownie sprawdzić odcisk. " +
                            "Rób to tylko, gdy wiesz, że serwer dostał nowy certyfikat.",
                            "Certyfikat serwera", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
                    Remote.Disconnect(c);
                    c.CertificateSha256 = null;
                    ConfigChanged?.Invoke();
                }, c.CertificateSha256 != null);
            cm.Items.Add(new Separator());
            Add("Usuń połączenie", () =>
            {
                if (MessageBox.Show(Window.GetWindow(this), $"Usunąć połączenie {c.DisplayName}?\nZapamiętane hasło też zostanie usunięte.",
                        "Usuń połączenie", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                Remote.Disconnect(c);
                Remote.Secrets?.Delete(c.CredentialTarget);
                _cfg.RemoteConnections.Remove(c);
                Rebuild();
                ConfigChanged?.Invoke();
            });
            AddOrderMenu(cm, row);
            cm.IsOpen = true;
        };
    }

    /// <summary>
    /// Adres serwera albo udziału (<c>\\truenas</c>, <c>\\truenas\dane</c>, także <c>smb://truenas/dane</c>).
    /// Po dodaniu łączy (z oknem logowania, gdy trzeba) i otwiera w aktywnym panelu.
    /// </summary>
    void AddNetworkPlace()
    {
        var dlg = new InputDialog("Dodaj lokalizację sieciową", "Adres serwera albo udziału, np. \\\\truenas albo \\\\truenas\\dane:", @"\\")
        {
            Owner = Window.GetWindow(this),
        };
        if (dlg.ShowDialog() != true) return;
        var unc = ToUnc(dlg.Value);
        if (unc == null)
        {
            App.Ops.Warn("To nie wygląda na adres sieciowy. Wpisz np. \\\\truenas albo \\\\truenas\\dane.");
            return;
        }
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
                    if (err.Length > 0) App.Ops.Warn($"Nie udało się połączyć z {m.Remote}:\n{err}");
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
            void Add(string header, Action action, bool enabled = true)
            {
                var mi = new MenuItem { Header = header, IsEnabled = enabled };
                mi.Click += (_, _) => action();
                cm.Items.Add(mi);
            }
            Add("Otwórz w aktywnym panelu", () => NavigateRequested?.Invoke(m.Root), m.Connected);
            Add("Otwórz w nowym obszarze", () => OpenInNewWorkspaceRequested?.Invoke(m.Root), m.Connected);
            cm.Items.Add(new Separator());
            if (IsPinned(m.Root)) Add("Odepnij z paska", () => Unpin(m.Root));
            else Add("Przypnij do paska", () => Pin(m.Root), m.Connected);
            cm.Items.Add(new Separator());
            Add($"Odłącz dysk {m.Letter}", () =>
            {
                var err = Network.Disconnect(m.Letter, force: false);
                if (err != null && MessageBox.Show(Window.GetWindow(this),
                        $"Nie udało się odłączyć {m.Letter}:\n{err}\n\nOdłączyć mimo to? Otwarte pliki z tego dysku mogą stracić niezapisane zmiany.",
                        "Odłącz dysk sieciowy", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
                    err = Network.Disconnect(m.Letter, force: true);
                if (err != null) App.Ops.Warn($"Nie udało się odłączyć {m.Letter}:\n{err}");
                RefreshDrives();
            });
            AddOrderMenu(cm, row);
            cm.IsOpen = true;
        };
    }

    void RebuildPinned()
    {
        _pinRows.Children.Clear();
        for (int i = 0; i < _cfg.Pinned.Count; i++)
        {
            var pin = _cfg.Pinned[i];
            bool exists = Available(pin.Path);
            string name = string.IsNullOrWhiteSpace(pin.Name) ? PathUtil.DisplayName(pin.Path) : pin.Name!;
            // Ikona powłoki dla ścieżki sieciowej odpytuje serwer - zamiast niej symbol.
            bool net = IsNetwork(pin.Path);
            var row = MakeRow(0, name, exists && !net ? ShellPathIcons.Get(pin.Path) : null,
                !exists ? SymbolRegular.FolderProhibited24 : net ? SymbolRegular.FolderGlobe20 : null, null, null,
                tooltip: exists ? pin.Path : $"{pin.Path}\n(folder niedostępny)");
            if (!exists) row.Opacity = 0.55;
            AttachNavigation(row, pin.Path, pinnable: true, pin: pin);
            AttachFileDrop(row, pin.Path, name, pinIndex: i);
            AttachPinDrag(row, i);
            _pinRows.Children.Add(row);
        }

        var hint = new TextBlock
        {
            Text = _cfg.Pinned.Count == 0
                ? "Przeciągnij tu folder albo użyj prawego kliku → Przypnij do paska"
                : "Przeciągnij tu folder, aby go przypiąć",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 11,
            Margin = new Thickness(8, 6, 8, 6),
            Opacity = 0.8,
        };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
        var zone = new Border { Child = hint, MinHeight = 60, Background = Brushes.Transparent, CornerRadius = new CornerRadius(5) };
        AttachPinDropZone(zone, null);
        _pinRows.Children.Add(zone);
    }

    Border MakeRow(int level, string text, ImageSource? icon, SymbolRegular? symbol,
        bool? expanded, Action<bool>? onToggle, string? tooltip = null)
    {
        var dock = new DockPanel { LastChildFill = true };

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
                    if (DriveList.Unlock(path)) App.Ops.Status($"Odblokuj dysk {path.TrimEnd('\\')} w oknie BitLockera");
                    else App.Ops.Warn($"Dysk {path.TrimEnd('\\')} jest zablokowany (BitLocker).");
                    return;
                }
                App.Ops.Warn($"Folder jest niedostępny:\n{path}");
                return;
            }
            NavigateRequested?.Invoke(path);
        };

        row.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            var cm = new ContextMenu { PlacementTarget = row, Placement = PlacementMode.MousePoint };

            void Add(string header, Action action, bool enabled = true)
            {
                var mi = new MenuItem { Header = header, IsEnabled = enabled };
                mi.Click += (_, _) => action();
                cm.Items.Add(mi);
            }

            bool exists = Available(path);
            Add("Otwórz w aktywnym panelu", () => NavigateRequested?.Invoke(path), exists);
            if (!KnownPaths.IsThisPc(path))
                Add("Otwórz w nowym obszarze", () => OpenInNewWorkspaceRequested?.Invoke(path), exists);

            if (pin != null)
            {
                cm.Items.Add(new Separator());
                Add("Zmień nazwę wyświetlaną…", () => RenamePin(pin));
                Add("Odepnij", () => Unpin(pin.Path));
            }
            else if (pinnable)
            {
                cm.Items.Add(new Separator());
                if (IsPinned(path)) Add("Odepnij z paska", () => Unpin(path));
                else Add("Przypnij do paska", () => Pin(path), exists);
            }

            if (networkPlace != null)
            {
                cm.Items.Add(new Separator());
                Add("Zaloguj się jako inny użytkownik…", () =>
                {
                    var err = Network.Connect(OwnerHandle, networkPlace, prompt: true);
                    if (err == null) NavigateRequested?.Invoke(networkPlace);
                    else if (err.Length > 0) App.Ops.Warn($"Nie udało się połączyć z {networkPlace}:\n{err}");
                });
                Add("Usuń z listy", () =>
                {
                    _cfg.NetworkPlaces.RemoveAll(p => p.Equals(networkPlace, StringComparison.OrdinalIgnoreCase));
                    Rebuild();
                    ConfigChanged?.Invoke();
                });
            }

            cm.Items.Add(new Separator());
            Add("Pokaż w Eksploratorze Windows", () =>
            {
                try
                {
                    var args = KnownPaths.IsThisPc(path) ? "shell:MyComputerFolder" : $"\"{path}\"";
                    Process.Start(new ProcessStartInfo("explorer.exe", args) { UseShellExecute = true });
                }
                catch { }
            }, exists);
            AddOrderMenu(cm, row);
            cm.IsOpen = true;
        };
    }

    void RenamePin(PinnedFolder pin)
    {
        var current = string.IsNullOrWhiteSpace(pin.Name) ? PathUtil.DisplayName(pin.Path) : pin.Name!;
        var dlg = new InputDialog("Nazwa na pasku", "Nazwa wyświetlana (puste = nazwa folderu):", current)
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

    void AttachFileDrop(Border row, string folder, string name, int? pinIndex)
    {
        row.AllowDrop = true;

        void Over(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(ItemFormat)) return; // zmiana kolejności w sekcji - obsługuje AttachOrder
            e.Handled = true;

            if (e.Data.GetDataPresent(PinFormat))
            {
                // Zmiana kolejności przypiętych: tylko na inne przypięte.
                e.Effects = pinIndex != null ? DragDropEffects.Move : DragDropEffects.None;
                if (pinIndex != null) row.SetResourceReference(Border.BackgroundProperty, "E3SelectionBrush");
                HideLabel();
                return;
            }

            if (e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } paths)
            {
                e.Effects = DragDropEffects.None;
                return;
            }
            var effect = ComputeEffect(e, paths, folder);
            e.Effects = effect;
            if (effect == DragDropEffects.None)
            {
                row.Background = Brushes.Transparent;
                HideLabel();
                return;
            }
            row.SetResourceReference(Border.BackgroundProperty, "E3SelectionBrush");
            ShowLabel(e, (effect == DragDropEffects.Copy ? "Kopiuj do: " : "Przenieś do: ") + name);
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

            if (e.Data.GetData(PinFormat) is int from)
            {
                if (pinIndex is int to) MovePin(from, to);
                return;
            }
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } paths) return;

            var effect = ComputeEffect(e, paths, folder);
            if (effect == DragDropEffects.None)
            {
                e.Effects = DragDropEffects.None;
                return;
            }
            bool move = effect == DragDropEffects.Move;
            e.Effects = (e.AllowedEffects & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy : DragDropEffects.None;
            var list = paths.ToList();
            Dispatcher.InvokeAsync(() => App.Ops.TransferAsync(list, folder, move));
        };
    }

    /// <summary>Nagłówek "Przypięte" i pole pod listą: upuszczony folder zostaje przypięty.</summary>
    void AttachPinDropZone(Border zone, TextBlock? header)
    {
        zone.AllowDrop = true;

        bool Accepts(DragEventArgs e, out string[] folders)
        {
            folders = Array.Empty<string>();
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } paths) return false;
            folders = paths.Where(Directory.Exists).Where(p => !IsPinned(p)).ToArray();
            return folders.Length > 0;
        }

        void Over(object sender, DragEventArgs e)
        {
            e.Handled = true;
            if (e.Data.GetDataPresent(PinFormat))
            {
                e.Effects = DragDropEffects.Move; // przeciągnięcie przypiętego na koniec listy
                zone.SetResourceReference(Border.BackgroundProperty, "E3HoverBrush");
                HideLabel();
                return;
            }
            if (!Accepts(e, out var folders) || (e.AllowedEffects & (DragDropEffects.Copy | DragDropEffects.Link)) == 0)
            {
                e.Effects = DragDropEffects.None;
                HideLabel();
                return;
            }
            e.Effects = (e.AllowedEffects & DragDropEffects.Link) != 0 ? DragDropEffects.Link : DragDropEffects.Copy;
            zone.SetResourceReference(Border.BackgroundProperty, "E3SelectionBrush");
            ShowLabel(e, folders.Length == 1 ? "Przypnij do paska" : $"Przypnij {folders.Length} foldery");
        }

        zone.DragEnter += Over;
        zone.DragOver += Over;
        zone.DragLeave += (_, _) =>
        {
            zone.Background = Brushes.Transparent;
            HideLabel();
        };
        zone.Drop += (_, e) =>
        {
            e.Handled = true;
            zone.Background = Brushes.Transparent;
            HideLabel();
            if (e.Data.GetData(PinFormat) is int from)
            {
                MovePin(from, _cfg.Pinned.Count - 1);
                return;
            }
            if (!Accepts(e, out var folders)) return;
            // Przypinanie nie rusza plików - źródło nie może niczego usuwać.
            e.Effects = (e.AllowedEffects & DragDropEffects.Link) != 0 ? DragDropEffects.Link : DragDropEffects.Copy;
            foreach (var f in folders)
                _cfg.Pinned.Add(new PinnedFolder { Path = PathUtil.Normalize(f) });
            Rebuild();
            ConfigChanged?.Invoke();
        };
    }

    void AttachPinDrag(Border row, int index)
    {
        row.MouseLeftButtonDown += (_, e) =>
        {
            _pinPress = e.GetPosition(this);
            _pinPressIndex = index;
        };
        row.MouseMove += (_, e) =>
        {
            if (_pinPressIndex != index || e.LeftButton != MouseButtonState.Pressed) return;
            var p = e.GetPosition(this);
            if (Math.Abs(p.X - _pinPress.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(p.Y - _pinPress.Y) < SystemParameters.MinimumVerticalDragDistance)
                return;
            _pinPressIndex = -1;
            try
            {
                // Tylko własny format - przeciągnięcie przypiętego na panel niczego nie przeniesie.
                DragDrop.DoDragDrop(row, new DataObject(PinFormat, index), DragDropEffects.Move);
            }
            finally
            {
                HideLabel();
            }
        };
        row.MouseLeftButtonUp += (_, _) => _pinPressIndex = -1;
    }

    static DragDropEffects ComputeEffect(DragEventArgs e, string[] paths, string target)
    {
        if (!Available(target)) return DragDropEffects.None; // sieć: sprawdzi kopiowanie, nie każde poruszenie myszą
        if (paths.Any(p => PathUtil.SamePath(p, target))) return DragDropEffects.None;

        bool copy = (e.KeyStates & DragDropKeyStates.ControlKey) != 0;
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
        _dragText.Text = text;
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
