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
public sealed class Sidebar : UserControl
{
    public event Action<string>? NavigateRequested;
    public event Action<string>? OpenInNewWorkspaceRequested;
    public event Action? ConfigChanged;

    readonly AppConfig _cfg;
    readonly StackPanel _rows = new() { Margin = new Thickness(4, 6, 4, 6) };
    readonly StackPanel _pinRows = new() { Margin = new Thickness(4, 0, 4, 6) };
    readonly Grid _layout = new();
    readonly GridSplitter _splitter;
    readonly ScrollViewer _pinScroll;
    readonly TextBlock _pinChevron = new() { FontSize = 11, Width = 14, VerticalAlignment = VerticalAlignment.Center, Foreground = Look.Muted };
    List<MountInfo> _mounts = new();
    List<GvfsMount> _gvfs = new();
    string _mountsSignature = "";

    public Sidebar(AppConfig cfg)
    {
        _cfg = cfg;

        // Dwa okienka jedno nad drugim: sekcje | belka | Przypięte (zwijane do nagłówka na dole).
        _layout.RowDefinitions.Add(new RowDefinition(GridLength.Star));
        _layout.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        _layout.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        // Nagłówek „Miejsca” nad sekcjami, jak „Przypięte” niżej i „Ulubione” / „Synchronizacja” po prawej.
        var placesHeader = Look.Text("Miejsca", 13, bold: true, muted: true);
        placesHeader.Margin = new Thickness(12, 6, 6, 4);
        var placesBlock = new DockPanel();
        DockPanel.SetDock(placesHeader, Dock.Top);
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
        ToolTip.SetTip(_splitter, "Przeciągnij, żeby zmienić podział");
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
        pinBlock.Children.Add(_pinScroll);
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
        Rebuild();
        RefreshMounts();
    }

    /// <summary>Rozwinięta: podział według belki. Zwinięta: tylko nagłówek „Przypięte” na dole paska.</summary>
    void ApplyPinnedLayout()
    {
        bool open = !_cfg.SidebarPinnedCollapsed;
        _layout.RowDefinitions[0].Height = new GridLength(open ? 1 - _cfg.SidebarPinnedRatio : 1, GridUnitType.Star);
        _layout.RowDefinitions[2].Height = open ? new GridLength(_cfg.SidebarPinnedRatio, GridUnitType.Star) : GridLength.Auto;
        _splitter.IsVisible = open;
        _pinScroll.IsVisible = open;
        _pinChevron.Text = open ? "▾" : "▸";
    }

    Control BuildPinnedHeader()
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        line.Children.Add(_pinChevron);
        line.Children.Add(Look.Text("Przypięte", 13, bold: true, muted: true));
        var box = new Border { Child = line, Background = Brushes.Transparent, Padding = new Thickness(8, 6, 6, 4), Cursor = new Cursor(StandardCursorType.Hand) };
        ToolTip.SetTip(box, "Zwiń / rozwiń");
        box.PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            e.Handled = true;
            _cfg.SidebarPinnedCollapsed = !_cfg.SidebarPinnedCollapsed;
            ApplyPinnedLayout();
            ConfigChanged?.Invoke();
        };
        AttachPinDrop(box);
        return box;
    }

    /// <summary>Ścieżka zdalna (gvfs albo udział sieciowy): bez sprawdzania istnienia na wątku okna.</summary>
    bool IsRemote(string path) => Gvfs.Contains(path) || _mounts.Any(m => (m.Network || m.Cloud) &&(path == m.Root.TrimEnd('/') || path.StartsWith(m.Root.TrimEnd('/') + "/", StringComparison.Ordinal)));

    bool Available(string path) => KnownPaths.IsThisPc(path) || IsRemote(path) || Directory.Exists(path);

    // ---------------------------------------------------------- przypięte

    public bool IsPinned(string path) => _cfg.Pinned.Any(p => PathUtil.SamePath(p.Path, path));

    public void Pin(string path)
    {
        if (IsPinned(path) || !Available(path)) return;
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
        if (from < 0 || from >= _cfg.Pinned.Count || to < 0 || to >= _cfg.Pinned.Count) return;
        (_cfg.Pinned[from], _cfg.Pinned[to]) = (_cfg.Pinned[to], _cfg.Pinned[from]);
        Rebuild();
        ConfigChanged?.Invoke();
    }

    /// <summary>Wczytuje punkty montowania w tle. Zwraca true, gdy lista się zmieniła (np. podłączono pendrive).</summary>
    public async void RefreshMounts()
    {
        try
        {
            var (mounts, gvfs) = await Task.Run(() => (Mounts.List(), Gvfs.List()));
            var sig = string.Join("|", mounts.Select(m => m.Root).Concat(gvfs.Select(g => g.Path)));
            if (sig == _mountsSignature && _mounts.Count > 0) return;
            _mountsSignature = sig;
            _mounts = mounts;
            _gvfs = gvfs;
            Rebuild();
            MountsChanged?.Invoke();
        }
        catch { }
    }

    public event Action? MountsChanged;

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
        var up = new MenuItem { Header = "Przesuń wyżej", IsEnabled = i > 0 };
        up.Click += (_, _) => MoveItem(o.Section, o.Key, i - 1);
        var down = new MenuItem { Header = "Przesuń niżej", IsEnabled = i < keys.Count - 1 };
        down.Click += (_, _) => MoveItem(o.Section, o.Key, i + 1);
        cm.Items.Add(up);
        cm.Items.Add(down);
    }

    public void Rebuild()
    {
        _rows.Children.Clear();
        _orderOf.Clear();
        _sectionKeys.Clear();

        // Ten komputer
        bool pcOpen = _cfg.SidebarThisPcExpanded;
        var pc = MakeRow(0, "Ten komputer", Look.Icon(Look.ComputerGeo, Look.Muted), pcOpen, v =>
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
                var row = MakeRow(1, m.Name, Look.Icon(Look.DriveGeo, Look.Muted), null, null, $"{m.Root}\n{Fmt.Size(m.Free)} wolne z {Fmt.Size(m.Total)}");
                AttachNavigation(row, m.Root, pinnable: true);
                AttachFileDrop(row, m.Root, m.Name);
                return row;
            }))));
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
            var dirs = new[]
            {
                KnownPaths.Downloads,
                KnownPaths.XdgUserDir("XDG_DESKTOP_DIR") ?? KnownPaths.Desktop,
                KnownPaths.XdgUserDir("XDG_DOCUMENTS_DIR") ?? KnownPaths.Documents,
                KnownPaths.XdgUserDir("XDG_PICTURES_DIR") ?? KnownPaths.Pictures,
                KnownPaths.XdgUserDir("XDG_MUSIC_DIR") ?? KnownPaths.Music,
                KnownPaths.XdgUserDir("XDG_VIDEOS_DIR") ?? KnownPaths.Videos,
                Path.Combine(KnownPaths.Profile, ".config"),
            };
            AddSection("user", dirs.Where(d => !string.IsNullOrEmpty(d) && Directory.Exists(d)).Distinct().Select(dir => (dir, (Func<Border>)(() =>
            {
                var name = PathUtil.DisplayName(dir);
                var row = MakeRow(1, name, Look.Icon(Look.FolderGeo, Look.BrushFor(new FileItem { Name = name, FullPath = dir, IsDirectory = true })), null, null, dir);
                AttachNavigation(row, dir, pinnable: true);
                AttachFileDrop(row, dir, name);
                return row;
            }))));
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
            var cloud = MakeRow(0, "Chmura", Look.Icon(Look.CloudGeo, Look.Muted), open, Toggle);
            cloud.PointerReleased += (_, e) =>
            {
                if (e.InitialPressMouseButton != MouseButton.Left) return;
                e.Handled = true;
                Toggle(!open);
            };
            _rows.Children.Add(cloud);
            if (open)
            {
                var items = _mounts.Where(m => m.Cloud).Select(m => (m.Root, (Func<Border>)(() =>
                {
                    var tip = $"{m.Root}\n{(m.Source.Length > 0 ? "rclone: " + m.Source : m.Type)}"
                        + (m.Total > 0 ? $"\n{Fmt.Size(m.Free)} wolne z {Fmt.Size(m.Total)}" : "");
                    var row = MakeRow(1, m.Name, Look.Icon(Look.CloudGeo, Look.Accent), null, null, tip);
                    AttachNavigation(row, m.Root, pinnable: true);
                    AttachFileDrop(row, m.Root, m.Name);
                    return row;
                }))).Concat(_gvfs.Where(g => g.Cloud).Select(g => (g.Uri, (Func<Border>)(() =>
                {
                    var row = MakeRow(1, g.Name, Look.Icon(Look.CloudGeo, Look.Accent), null, null, $"{g.Uri}\n{g.Path}\nKonto z „Kont online” (gvfs)");
                    AttachNavigation(row, g.Path, pinnable: true, gvfs: g);
                    AttachFileDrop(row, g.Path, g.Name);
                    return row;
                }))));
                AddSection("cloud", items);
                var guide = MakeRow(1, "Jak podłączyć chmurę…", Look.Icon(Look.CloudGeo, Look.Muted), null, null,
                    "Google Drive, Proton Drive, iCloud Drive, OneDrive na Linuksie - krótki poradnik");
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
            var net = MakeRow(0, "Sieć", Look.Icon(Look.DriveGeo, Look.Muted), open, Toggle);
            net.PointerReleased += (_, e) =>
            {
                if (e.InitialPressMouseButton != MouseButton.Left) return;
                e.Handled = true;
                Toggle(!open);
            };
            _rows.Children.Add(net);
            if (open)
            {
                // Klucz udziału gvfs i dodanego adresu to adres bez użytkownika - podłączony i odłączony trzymają miejsce.
                var items = _mounts.Where(m => m.Network).Select(m => (m.Root, (Func<Border>)(() =>
                {
                    var row = MakeRow(1, m.Name, Look.Icon(Look.DriveGeo, Look.Accent), null, null, $"{m.Root}\nUdział sieciowy");
                    AttachNavigation(row, m.Root, pinnable: true);
                    AttachFileDrop(row, m.Root, m.Name);
                    return row;
                }))).Concat(_gvfs.Where(g => !g.Cloud).Select(g => (g.Uri.Length > 0 ? Gvfs.WithoutUser(g.Uri) : g.Path, (Func<Border>)(() =>
                {
                    var row = MakeRow(1, g.Name, Look.Icon(Look.DriveGeo, Look.Accent), null, null, $"{g.Uri}\n{g.Path}");
                    AttachNavigation(row, g.Path, pinnable: true, gvfs: g);
                    AttachFileDrop(row, g.Path, g.Name);
                    return row;
                })))).Concat(_cfg.NetworkPlaces.Where(u => !_gvfs.Any(g => Gvfs.WithoutUser(g.Uri).Equals(Gvfs.WithoutUser(u), StringComparison.OrdinalIgnoreCase)))
                    .Select(uri => (Gvfs.WithoutUser(uri), (Func<Border>)(() =>
                {
                    // Dodany wcześniej, teraz odłączony: kliknięcie łączy ponownie.
                    var row = MakeRow(1, Gvfs.WithoutUser(uri).Split("://", 2)[^1], Look.Icon(Look.DriveGeo, Look.Muted), null, null, $"{uri}\nOdłączony - kliknij, aby połączyć");
                    row.Opacity = 0.6;
                    AttachPlace(row, uri);
                    return row;
                })))).Concat(_cfg.RemoteConnections.Select(c => ("remote:" + c.Id, (Func<Border>)(() =>
                {
                    var row = MakeRow(1, c.DisplayName, Look.Icon(Look.DriveGeo, Look.Accent), null, null,
                        c.Describe());
                    AddStatusDot(row, c);
                    // Podpowiedź na bieżąco: stan sesji i (po połączeniu) rodzaj wymiany kluczy.
                    row.PointerEntered += (_, _) => ToolTip.SetTip(row, c.Describe() + "\n" + (Remote.IsConnected(c) ? "Połączono" : "Nie połączono"));
                    AttachRemote(row, c);
                    return row;
                }))));
                AddSection("net", items);
                var add = MakeRow(1, "Połącz z serwerem…", Look.Icon(Look.PinGeo, Look.Muted), null, null, "Udział SMB, np. smb://truenas/dane");
                add.Opacity = 0.75;
                add.PointerReleased += (_, e) =>
                {
                    if (e.InitialPressMouseButton != MouseButton.Left) return;
                    e.Handled = true;
                    ConnectToServer(null);
                };
                _rows.Children.Add(add);
                var sftp = MakeRow(1, "Połączenie SFTP / FTP…", Look.Icon(Look.PinGeo, Look.Muted), null, null,
                    "Serwer SSH (SFTP): hasło albo klucz prywatny\nSerwer FTPS albo FTP: hasło albo anonimowo");
                sftp.Opacity = 0.75;
                sftp.PointerReleased += (_, e) =>
                {
                    if (e.InitialPressMouseButton != MouseButton.Left) return;
                    e.Handled = true;
                    EditRemote(null);
                };
                _rows.Children.Add(sftp);
                var keys = MakeRow(1, "Klucze SSH…", Look.Icon(Look.PinGeo, Look.Muted), null, null, "Nowy klucz, import, eksport klucza publicznego, instalacja na serwerze");
                keys.Opacity = 0.75;
                keys.PointerReleased += (_, e) =>
                {
                    if (e.InitialPressMouseButton != MouseButton.Left) return;
                    e.Handled = true;
                    ShowSshKeys(null);
                };
                _rows.Children.Add(keys);
            }
        }

        RebuildPinned();
    }

    /// <summary>Poradnik „Chmura na Linuksie” (docs/linux-chmura.md wbudowany w program).</summary>
    static void ShowCloudGuide()
    {
        string text;
        try
        {
            using var s = typeof(Sidebar).Assembly.GetManifestResourceStream("linux-chmura.md");
            using var r = new StreamReader(s!);
            text = r.ReadToEnd();
        }
        catch
        {
            text = "# Chmura na Linuksie\n\nNie udało się wczytać poradnika. Jest też w repozytorium: docs/linux-chmura.md.";
        }
        new ReportWindow("Chmura na Linuksie", text, guide: true).Show();
    }

    // ---------------------------------------------------------- połączenia SFTP / FTP / FTPS

    /// <summary>Nowe (null) albo edytowane połączenie; po zapisie nowe od razu się otwiera.</summary>
    async void EditRemote(RemoteConnection? existing)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var c = await Dialogs.EditConnection(owner, existing ?? new RemoteConnection(), existing == null);
        if (c == null) return;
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
        if (existing == null) await OpenRemote(c, newWorkspace: false);
    }

    /// <summary>Okno kluczy SSH; z menu połączenia to połączenie jest wybrane do instalacji klucza.</summary>
    async void ShowSshKeys(RemoteConnection? c)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        await new SshKeysWindow(c, pick: false).ShowDialog<bool>(owner);
        ConfigChanged?.Invoke();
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
        Look.OnClick(row, () => _ = OpenRemote(c, newWorkspace: false));
        row.PointerReleased += async (_, e) =>
        {
            if (e.InitialPressMouseButton != MouseButton.Right) return;
            e.Handled = true;
            if (TopLevel.GetTopLevel(this) is not Window owner) return;
            var cm = new ContextMenu();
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
            // secret-tool może chwilę trwać - odczyt poza wątkiem UI.
            bool hasSecret = await Task.Run(() => { try { return Remote.Secrets?.Get(c.CredentialTarget) != null; } catch { return false; } });
            Add(c.Auth == RemoteAuth.Key ? "Zapomnij hasło do klucza" : "Zapomnij hasło", () =>
            {
                try { Remote.Secrets?.Delete(c.CredentialTarget); } catch { }
                App.Ops.Status("Usunięto zapamiętane hasło");
            }, hasSecret);
            if (c.Protocol == RemoteProtocol.Ftps)
                Add("Zapomnij certyfikat serwera…", async () =>
                {
                    if (!await Dialogs.Confirm(owner, "Certyfikat serwera",
                            $"Zapomnieć zaufany certyfikat serwera {c.Host}?\n{c.CertificateSha256}\n\nPrzy następnym połączeniu trzeba będzie ponownie sprawdzić odcisk. " +
                            "Rób to tylko, gdy wiesz, że serwer dostał nowy certyfikat.", "Zapomnij", "Anuluj")) return;
                    Remote.Disconnect(c);
                    c.CertificateSha256 = null;
                    ConfigChanged?.Invoke();
                }, c.CertificateSha256 != null);
            if (c.Protocol == RemoteProtocol.Sftp) Add("Zapomnij klucz serwera…", async () =>
            {
                if (!await Dialogs.Confirm(owner, "Klucz serwera",
                        $"Zapomnieć zaufany klucz serwera {c.Host}?\n{c.HostKeySha256}\n\nPrzy następnym połączeniu trzeba będzie ponownie sprawdzić odcisk. " +
                        "Rób to tylko, gdy wiesz, że serwer zmienił klucz (np. po reinstalacji).", "Zapomnij", "Anuluj")) return;
                Remote.Disconnect(c);
                c.HostKeyAlgorithm = null;
                c.HostKeySha256 = null;
                ConfigChanged?.Invoke();
            }, c.HostKeySha256 != null);
            cm.Items.Add(new Separator());
            Add("Usuń połączenie", async () =>
            {
                if (!await Dialogs.Confirm(owner, "Usuń połączenie", $"Usunąć połączenie {c.DisplayName}?\nZapamiętane hasło też zostanie usunięte.", "Usuń", "Anuluj")) return;
                Remote.Disconnect(c);
                try { Remote.Secrets?.Delete(c.CredentialTarget); } catch { }
                _cfg.RemoteConnections.Remove(c);
                Rebuild();
                ConfigChanged?.Invoke();
            });
            AddOrderMenu(cm, row);
            cm.Open(row);
        };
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
                var connect = new MenuItem { Header = "Połącz…" };
                connect.Click += (_, _) => ConnectToServer(uri);
                var remove = new MenuItem { Header = "Usuń z listy" };
                remove.Click += (_, _) =>
                {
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
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var w = new DialogWindow("Połącz z serwerem", 460);
        var address = new TextBox { Text = preset ?? "smb://", PlaceholderText = "smb://truenas/dane" };
        var user = new TextBox { PlaceholderText = "puste = anonimowo albo zapamiętane hasło" };
        var pass = new TextBox { PasswordChar = '•' };
        var error = Look.Text("", 12);
        error.Foreground = Look.Alert;
        w.Body.Children.Add(Look.Text("Adres udziału", 13));
        w.Body.Children.Add(address);
        w.Body.Children.Add(Look.Text("Użytkownik", 13));
        w.Body.Children.Add(user);
        w.Body.Children.Add(Look.Text("Hasło", 13));
        w.Body.Children.Add(pass);
        w.Body.Children.Add(error);
        Button? ok = null;
        ok = w.AddButton("Połącz", async () =>
        {
            var uri = address.Text?.Trim() ?? "";
            if (!uri.Contains("://")) uri = "smb://" + uri.TrimStart('/', '\\').Replace('\\', '/');
            if (uri.Length <= "smb://".Length)
            {
                error.Text = "Podaj adres, np. smb://truenas/dane";
                return;
            }
            ok!.IsEnabled = false;
            error.Text = "Łączenie…";
            var err = await Gvfs.MountAsync(uri, user.Text?.Trim(), null, pass.Text);
            ok.IsEnabled = true;
            if (err != null)
            {
                error.Text = err;
                return;
            }
            var path = Gvfs.PathFor(uri);
            if (!_cfg.NetworkPlaces.Any(p => Gvfs.WithoutUser(p).Equals(Gvfs.WithoutUser(uri), StringComparison.OrdinalIgnoreCase)))
                _cfg.NetworkPlaces.Add(Gvfs.WithoutUser(uri));
            _cfg.SidebarNetworkExpanded = true;
            ConfigChanged?.Invoke();
            _mountsSignature = "";
            RefreshMounts();
            w.Close(true);
            if (path != null) NavigateRequested?.Invoke(path);
        }, primary: true);
        w.AddButton("Anuluj", () => w.Close(false));
        await w.ShowDialog<bool>(owner);
    }

    void RebuildPinned()
    {
        _pinRows.Children.Clear();
        for (int i = 0; i < _cfg.Pinned.Count; i++)
        {
            var pin = _cfg.Pinned[i];
            bool exists = Available(pin.Path);
            var name = string.IsNullOrWhiteSpace(pin.Name) ? PathUtil.DisplayName(pin.Path) : pin.Name!;
            var row = MakeRow(0, name, Look.Icon(Look.PinGeo, exists ? Look.Accent : Look.Muted), null, null,
                exists ? pin.Path : $"{pin.Path}\n(folder niedostępny)");
            if (!exists) row.Opacity = 0.55;
            AttachNavigation(row, pin.Path, pinnable: true, pin: pin, index: i);
            AttachFileDrop(row, pin.Path, name);
            _pinRows.Children.Add(row);
        }

        var hint = new Border
        {
            Background = Brushes.Transparent,
            MinHeight = 60,
            Padding = new Thickness(8, 6),
            Child = Look.Text(_cfg.Pinned.Count == 0 ? "Przeciągnij tu folder albo użyj prawego kliku → Przypnij do paska" : "Przeciągnij tu folder, aby go przypiąć", 11, muted: true),
        };
        AttachPinDrop(hint);
        _pinRows.Children.Add(hint);
    }

    static readonly IBrush ConnectedBrush = new SolidColorBrush(Color.FromRgb(0x3B, 0xB2, 0x73));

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
        var dock = new DockPanel();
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

    void AttachNavigation(Border row, string path, bool pinnable, PinnedFolder? pin = null, int index = -1, GvfsMount? gvfs = null)
    {
        bool pressed = false;
        row.PointerPressed += (_, e) =>
        {
            var props = e.GetCurrentPoint(row).Properties;
            if (props.IsRightButtonPressed)
            {
                e.Handled = true;
                ShowMenu(row, path, pinnable, pin, index, gvfs);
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
                App.Ops.Warn($"Folder jest niedostępny:\n{path}");
                return;
            }
            NavigateRequested?.Invoke(path);
        };
    }

    void ShowMenu(Control anchor, string path, bool pinnable, PinnedFolder? pin, int index, GvfsMount? gvfs = null)
    {
        var cm = new ContextMenu();
        void Add(string header, Action action, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }
        bool exists = Available(path);
        Add("Otwórz w aktywnym panelu", () => NavigateRequested?.Invoke(path), exists);
        if (!KnownPaths.IsThisPc(path)) Add("Otwórz w nowym obszarze", () => OpenInNewWorkspaceRequested?.Invoke(path), exists);
        if (pin != null)
        {
            cm.Items.Add(new Separator());
            Add("Zmień nazwę wyświetlaną…", () => RenamePin(pin));
            Add("Przesuń wyżej", () => MovePin(index, index - 1), index > 0);
            Add("Przesuń niżej", () => MovePin(index, index + 1), index < _cfg.Pinned.Count - 1);
            Add("Odepnij", () => Unpin(pin.Path));
        }
        else if (pinnable)
        {
            cm.Items.Add(new Separator());
            if (IsPinned(path)) Add("Odepnij z paska", () => Unpin(path));
            else Add("Przypnij do paska", () => Pin(path), exists);
        }
        if (!KnownPaths.IsThisPc(path))
        {
            cm.Items.Add(new Separator());
            Add("Otwórz terminal tutaj", () => Desktop.OpenTerminal(path), exists && gvfs == null);
            Add("Analizuj zajętość…", () => DiskUsageWindow.ShowFor(path), exists);
        }
        if (gvfs != null)
        {
            cm.Items.Add(new Separator());
            Add("Odłącz", async () =>
            {
                string? error = await Gvfs.UnmountAsync(gvfs.Path);
                if (!string.IsNullOrEmpty(error)) App.Ops.Warn($"Nie udało się odłączyć:\n{error}");
                _mountsSignature = "";
                RefreshMounts();
            });
        }
        AddOrderMenu(cm, anchor);
        cm.Open(anchor);
    }

    async void RenamePin(PinnedFolder pin)
    {
        if (TopLevel.GetTopLevel(this) is not Window w) return;
        var current = string.IsNullOrWhiteSpace(pin.Name) ? PathUtil.DisplayName(pin.Path) : pin.Name!;
        var name = (await Dialogs.Input(w, "Nazwa na pasku", "Nazwa wyświetlana (puste = nazwa folderu):", current))?.Trim();
        if (name == null) return;
        pin.Name = name.Length == 0 || name == PathUtil.DisplayName(pin.Path) ? null : name;
        Rebuild();
        ConfigChanged?.Invoke();
    }

    // ---------------------------------------------------------- upuszczanie

    void AttachFileDrop(Border row, string folder, string name)
    {
        DragDrop.SetAllowDrop(row, true);
        void Over(object? sender, DragEventArgs e)
        {
            var allowed = e.DragEffects;
            var paths = FilePane.PathsFrom(e.DataTransfer);
            var effect = paths.Length == 0 ? DragDropEffects.None : FilePane.ComputeEffect(e, allowed, paths, folder);
            e.DragEffects = effect;
            e.Handled = true;
            row.Background = effect == DragDropEffects.None ? Brushes.Transparent : Look.AccentSoft;
            if (effect != DragDropEffects.None)
                App.Ops.Status((effect == DragDropEffects.Copy ? "Kopiuj do: " : "Przenieś do: ") + name);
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
            bool move = effect == DragDropEffects.Move;
            e.DragEffects = (allowed & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy : DragDropEffects.None;
            var list = paths.ToList();
            Dispatcher.UIThread.Post(async () => await App.Ops.TransferAsync(list, folder, move));
        });
    }

    /// <summary>Nagłówek "Przypięte" i pole pod listą: upuszczony folder zostaje przypięty (pliki nie są ruszane).</summary>
    void AttachPinDrop(Border zone)
    {
        DragDrop.SetAllowDrop(zone, true);
        string[] Folders(DragEventArgs e) => FilePane.PathsFrom(e.DataTransfer).Where(Directory.Exists).Where(p => !IsPinned(p)).ToArray();
        void Over(object? sender, DragEventArgs e)
        {
            var allowed = e.DragEffects;
            var folders = Folders(e);
            e.DragEffects = folders.Length > 0 ? ((allowed & DragDropEffects.Link) != 0 ? DragDropEffects.Link : DragDropEffects.Copy) : DragDropEffects.None;
            e.Handled = true;
            zone.Background = folders.Length > 0 ? Look.AccentSoft : Brushes.Transparent;
            if (folders.Length > 0) App.Ops.Status(folders.Length == 1 ? "Przypnij do paska" : $"Przypnij {folders.Length} foldery");
        }
        zone.AddHandler(DragDrop.DragEnterEvent, Over);
        zone.AddHandler(DragDrop.DragOverEvent, Over);
        zone.AddHandler(DragDrop.DragLeaveEvent, (_, _) => zone.Background = Brushes.Transparent);
        zone.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            zone.Background = Brushes.Transparent;
            var allowed = e.DragEffects;
            var folders = Folders(e);
            e.Handled = true;
            if (folders.Length == 0) return;
            e.DragEffects = (allowed & DragDropEffects.Link) != 0 ? DragDropEffects.Link : DragDropEffects.Copy;
            foreach (var f in folders) _cfg.Pinned.Add(new PinnedFolder { Path = PathUtil.Normalize(f) });
            Rebuild();
            ConfigChanged?.Invoke();
        });
    }
}
