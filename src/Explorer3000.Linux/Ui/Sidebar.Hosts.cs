using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Explorer3000.Linux.Services;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Sekcja „Hosty”: zapisane serwery z bazy hostów (<see cref="App.Hosts"/>) w zwijanych grupach, z wyszukiwaniem.
/// Kliknięcie otwiera pliki (SFTP/FTP/FTPS), a bez nich terminal SSH albo pierwszy sposób połączenia.
/// Zaszyfrowana i zablokowana baza: jeden wiersz, który prosi o hasło główne.
/// </summary>
public sealed partial class Sidebar
{
    readonly TextBox _hostSearch = new()
    {
        Margin = new Thickness(22, 2, 4, 4), PlaceholderText = L.T("Szukaj hosta…"),
    };
    readonly StackPanel _hostList = new();
    bool _hostsShownLocked;

    static readonly Geometry HostGeo = Geometry.Parse("M2,2 L14,2 L14,6.5 L2,6.5 Z M2,8.5 L14,8.5 L14,13 L2,13 Z");
    static readonly Geometry LockGeo = Geometry.Parse("M4,7 L4,5 C4,2.5 5.8,1 8,1 C10.2,1 12,2.5 12,5 L12,7 L13,7 L13,15 L3,15 L3,7 Z M6,7 L10,7 L10,5 C10,3.8 9.1,3 8,3 C6.9,3 6,3.8 6,5 Z");

    void InitHosts()
    {
        ToolTip.SetTip(_hostSearch, L.T("Szukaj w nazwie, adresie, użytkowniku, grupie i notatkach (Esc czyści)"));
        _hostSearch.TextChanged += (_, _) => RebuildHostList();
        _hostSearch.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            _hostSearch.Text = "";
        };
        App.Hosts.Changed += OnHostsChanged;
        // Nowe / zmienione / usunięte własne rodzaje: nazwy sposobów i „brak programu” w podpowiedziach.
        HostLaunch.SettingsChanged += OnLaunchersChanged;
    }

    void OnHostsChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (!_cfg.SidebarHostsExpanded || !_showHosts) return;
        if (App.Hosts.IsLocked != _hostsShownLocked) Rebuild();
        else RebuildHostList();
    });

    void OnLaunchersChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (_cfg.SidebarHostsExpanded && _showHosts) RebuildHostList();
    });

    /// <summary>Odpina zdarzenia globalne (pasek w oknie wyboru folderu żyje krócej niż program).</summary>
    void Detach()
    {
        App.Hosts.Changed -= OnHostsChanged;
        HostLaunch.SettingsChanged -= OnLaunchersChanged;
    }

    Window? OwnerWindow => TopLevel.GetTopLevel(this) as Window;

    static void OnLeft(Control c, Action action) => c.PointerReleased += (_, e) =>
    {
        if (e.InitialPressMouseButton != MouseButton.Left) return;
        e.Handled = true;
        action();
    };

    static void OnRight(Control c, Action action) => c.PointerReleased += (_, e) =>
    {
        if (e.InitialPressMouseButton != MouseButton.Right) return;
        e.Handled = true;
        action();
    };

    void AddHostsSection()
    {
        bool open = _cfg.SidebarHostsExpanded;
        void Toggle(bool v)
        {
            _cfg.SidebarHostsExpanded = v;
            Rebuild();
            ConfigChanged?.Invoke();
        }
        var header = MakeRow(0, L.T("Hosty"), Look.Symbol(Look.Sym.Server), open, Toggle,
            L.T("Zapisane serwery: pliki (SFTP, FTP), terminal SSH, pulpit zdalny…\nPrawy klik: nowy host, import, baza hostów"));
        OnLeft(header, () => Toggle(!open));
        OnRight(header, () => ShowHostsMenu(header));
        AddHeaderGear(header, () => ShowHostsMenu(header));
        // „+” w linii nagłówka (jak w Synchronizacji) zamiast wiersza „Nowy host…” pod listą.
        AddHeaderIcon(header, Look.Sym.Add, L.T("Nowy host: pliki (SFTP, FTPS, FTP), terminal SSH, pulpit zdalny…\nImport z ~/.ssh/config i Remminy: zębatka albo prawy klik"), () => NewHost(null));
        if (!App.Hosts.IsLocked) HostDropTarget(header, HostDrop.Header, "");
        _rows.Children.Add(header);
        if (!open) return;

        _hostsShownLocked = App.Hosts.IsLocked;
        if (_hostsShownLocked)
        {
            var locked = MakeRow(1, L.T("Baza zablokowana - kliknij, aby odblokować"), Look.Symbol(Look.Sym.Lock), null, null,
                L.T("Baza hostów jest zaszyfrowana hasłem głównym"));
            locked.Opacity = 0.8;
            OnLeft(locked, async () =>
            {
                if (await HostsVaultUi.EnsureUnlockedAsync(OwnerWindow)) Rebuild();
            });
            _rows.Children.Add(locked);
            return;
        }

        if (App.Hosts.Database.Hosts.Count > 0 || !string.IsNullOrEmpty(_hostSearch.Text)) _rows.Children.Add(_hostSearch);
        _rows.Children.Add(_hostList);
        RebuildHostList();
    }

    /// <summary>Same wiersze grup i hostów (bez nagłówka i pola szukania - nie traci fokusu przy pisaniu).</summary>
    void RebuildHostList()
    {
        _hostList.Children.Clear();
        if (App.Hosts.IsLocked) return;
        var db = App.Hosts.Database;
        var filter = (_hostSearch.Text ?? "").Trim();
        bool filtering = filter.Length > 0;
        var tree = HostsTree.Build(db, filter);
        if (tree.Total == 0 && tree.Groups.Count == 0)
        {
            if (!filtering && db.Hosts.Count > 0) return;
            var hint = Look.Text(filtering ? L.T("Brak hostów pasujących do wyszukiwania") : L.T("Brak hostów. Dodaj host (+) albo zaimportuj (zębatka)."), 11, muted: true);
            hint.TextWrapping = TextWrapping.Wrap;
            hint.Margin = new Thickness(26, 2, 8, 4);
            _hostList.Children.Add(hint);
            return;
        }

        void AddNode(HostGroupNode node, int level)
        {
            foreach (var g in node.Groups)
            {
                bool collapsed = !filtering && db.CollapsedGroups.Contains(g.Path);
                var row = MakeRow(level, g.Name, Look.Icon(Look.FolderGeo, Look.Muted), !collapsed, v => SetGroupCollapsed(g.Path, !v),
                    $"{g.Path}\n{g.Total} {L.Pl(g.Total, "host", "hosty", "hostów")}");
                OnLeft(row, () =>
                {
                    if (!filtering) SetGroupCollapsed(g.Path, !collapsed);
                });
                OnRight(row, () => ShowGroupMenu(row, g.Path));
                HostDragSource(row, "g:" + g.Path);
                HostDropTarget(row, HostDrop.Group, g.Path);
                _hostList.Children.Add(row);
                if (!collapsed) AddNode(g, level + 1);
            }
            foreach (var h in node.Hosts) _hostList.Children.Add(HostRow(h, level));
        }
        AddNode(tree, 1);
    }

    void SetGroupCollapsed(string path, bool collapsed) => HostActions.Save(db =>
    {
        db.CollapsedGroups.RemoveAll(g => g == path);
        if (collapsed) db.CollapsedGroups.Add(path);
    });

    /// <summary>Podpowiedź hosta: adres, sposoby połączenia, wymiana kluczy z ostatniego połączenia SFTP, notatki.</summary>
    static string HostTooltip(HostEntry h)
    {
        var lines = new List<string> { (h.User.Length > 0 ? h.User + "@" : "") + h.Address };
        var def = HostEdit.DefaultMethod(h);
        foreach (var m in h.Methods)
            lines.Add((ReferenceEquals(m, def) ? "★ " : "• ") + m.DisplayName + " - " + HostEdit.Describe(h, m) + (ReferenceEquals(m, def) ? L.T(" (kliknięcie)") : ""));
        foreach (var (_, c) in HostEdit.FileMethods(h))
        {
            if (c.KeyExchangeSummary is { } kex) lines.Add(kex);
            lines.Add(Remote.IsConnected(c) ? L.T("Połączono") : L.T("Nie połączono"));
            break;
        }
        if (h.Notes.Length > 0) lines.Add("\n" + (h.Notes.Length > 300 ? h.Notes[..300] + "…" : h.Notes));
        return string.Join("\n", lines);
    }

    Border HostRow(HostEntry h, int level)
    {
        var row = MakeRow(level, h.DisplayName, Look.Symbol(Look.Sym.Server, 16, Look.Accent), null, null, HostTooltip(h));
        var files = HostEdit.FileMethods(h).Select(x => x.Connection).FirstOrDefault();
        if (files != null)
        {
            AddStatusDot(row, files);
            row.PointerEntered += (_, _) => ToolTip.SetTip(row, HostTooltip(h)); // stan sesji na bieżąco
        }
        if (PickerMode)
        {
            // Okno wyboru folderu: tylko pliki (SFTP / FTP / FTPS), bez terminala i pulpitu zdalnego.
            if (files == null)
            {
                row.Opacity = 0.45;
                ToolTip.SetTip(row, HostTooltip(h) + "\n\n" + L.T("Ten host nie ma połączenia z plikami (SFTP, FTP, FTPS)."));
            }
            Look.OnClick(row, () =>
            {
                if (files != null) _ = OpenRemote(files, newWorkspace: false);
            });
            return row;
        }
        Look.OnClick(row, () => OpenHost(h, HostEdit.DefaultMethod(h), newWorkspace: false));
        OnRight(row, () => ShowHostMenu(row, h));
        HostDragSource(row, "h:" + h.Id);
        HostDropTarget(row, HostDrop.Host, HostsTree.NormalizeGroup(h.Group));
        return row;
    }

    /// <summary>
    /// Zębatka po prawej stronie nagłówka sekcji: to samo menu co prawy klik (nowy host, grupa, import, baza…),
    /// żeby było widać, że nagłówek ma opcje. Klik w zębatkę nie zwija sekcji.
    /// </summary>
    static void AddHeaderGear(Border header, Action open) =>
        AddHeaderIcon(header, Look.Sym.Settings, L.T("Opcje: nowy host, nowa grupa, import, klucze SSH, baza hostów…"), open);

    /// <summary>
    /// Ikona po prawej w wierszu nagłówka sekcji (zębatka, „+” jak w Synchronizacji). Każda kolejna staje na lewo
    /// od poprzedniej. Klik w ikonę nie zwija sekcji.
    /// </summary>
    static void AddHeaderIcon(Border header, char symbol, string tip, Action open)
    {
        var text = Look.Symbol(symbol, 15, Look.Muted);
        var gear = new Border
        {
            Child = text, Background = Brushes.Transparent, Padding = new Thickness(6, 0, 4, 0),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, Cursor = new Cursor(StandardCursorType.Hand),
        };
        ToolTip.SetTip(gear, tip);
        gear.PointerEntered += (_, _) => text.Foreground = Look.Accent;
        gear.PointerExited += (_, _) => text.Foreground = Look.Muted;
        gear.PointerPressed += (_, e) => e.Handled = true;
        gear.PointerReleased += (_, e) =>
        {
            e.Handled = true;
            if (e.InitialPressMouseButton == MouseButton.Left) open();
        };
        var dock = (DockPanel)header.Child!;
        DockPanel.SetDock(gear, Dock.Right);
        dock.Children.Insert(dock.Children.Count - 1, gear); // ostatnie dziecko (nazwa) wypełnia resztę
    }

    // ---- Przeciąganie: host do grupy, grupa przed / za inną grupą (też pod innego rodzica), na nagłówek = najwyższy poziom ----

    static readonly DataFormat<string> HostDragFormat = DataFormat.CreateInProcessFormat<string>("explorer3000-host-drag");

    enum HostDrop { Header, Group, Host }

    /// <summary>Wiersz hosta („h:id”) albo grupy („g:ścieżka”) da się przeciągnąć. Po przeciągnięciu puszczenie nie liczy się jako kliknięcie.</summary>
    static void HostDragSource(Border row, string payload)
    {
        PointerPressedEventArgs? press = null;
        Point start = default;
        bool dragged = false;
        row.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            if (!e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) return;
            press = e;
            start = e.GetPosition(row);
            dragged = false;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel | Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        row.PointerMoved += async (_, e) =>
        {
            if (press == null || !e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) return;
            var p = e.GetPosition(row);
            if (Math.Abs(p.X - start.X) < 4 && Math.Abs(p.Y - start.Y) < 4) return;
            var pe = press;
            press = null;
            dragged = true;
            var data = new DataTransfer();
            data.Add(DataTransferItem.Create(HostDragFormat, payload));
            try { await DragDrop.DoDragDropAsync(pe, data, DragDropEffects.Move); }
            catch { }
        };
        // Tunel idzie przed OnLeft / Look.OnClick: puszczenie po przeciągnięciu nie otwiera hosta ani nie zwija grupy.
        row.AddHandler(InputElement.PointerReleasedEvent, (_, e) =>
        {
            press = null;
            if (!dragged) return;
            dragged = false;
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    /// <summary>
    /// Cel upuszczenia. Host: na grupę = do niej, na host = do jego grupy, na nagłówek = bez grupy (ramka wokół wiersza).
    /// Grupa: na grupę = przed nią albo za nią (kreska; górna / dolna połowa wiersza), na nagłówek = najwyższy poziom.
    /// Opis ruchu w podpowiedzi wiersza nie działa w trakcie przeciągania, więc wystarcza znak: ramka albo kreska.
    /// </summary>
    static void HostDropTarget(Border row, HostDrop kind, string path)
    {
        DragDrop.SetAllowDrop(row, true);
        var basePadding = row.Padding;

        void Mark(int mode) // 0 nic, 1 kreska nad, 2 kreska pod, 3 ramka
        {
            if (mode == 0)
            {
                row.BorderThickness = new Thickness(0);
                row.Padding = basePadding;
                return;
            }
            row.BorderBrush = Look.Accent;
            var t = mode switch { 1 => new Thickness(0, 2, 0, 0), 2 => new Thickness(0, 0, 0, 2), _ => new Thickness(1) };
            row.BorderThickness = t;
            row.Padding = new Thickness(Math.Max(0, basePadding.Left - t.Left), Math.Max(0, basePadding.Top - t.Top),
                                        Math.Max(0, basePadding.Right - t.Right), Math.Max(0, basePadding.Bottom - t.Bottom));
        }

        (int Mark, Action<HostsDatabase> Apply)? Plan(DragEventArgs e)
        {
            if (e.DataTransfer.TryGetValue(HostDragFormat) is not { Length: > 2 } s) return null;
            var value = s[2..];
            if (s.StartsWith("h:"))
            {
                var host = App.Hosts.Database.Hosts.FirstOrDefault(x => x.Id == value);
                if (host == null || HostsTree.NormalizeGroup(host.Group).Equals(path, StringComparison.CurrentCultureIgnoreCase)) return null;
                var dest = path;
                return (3, db =>
                {
                    if (!HostsTree.MoveHost(db, value, dest)) return;
                    db.CollapsedGroups.RemoveAll(g => dest == g || dest.StartsWith(g + "/", StringComparison.Ordinal)); // widać, gdzie trafił
                });
            }
            if (!s.StartsWith("g:")) return null;
            if (kind == HostDrop.Header)
            {
                if (!value.Contains('/') && HostsTree.SiblingPosition(App.Hosts.Database, value) is var (i, n) && i == n - 1) return null;
                return (3, db => HostsTree.MoveGroupToTop(db, value));
            }
            if (kind != HostDrop.Group || !HostsTree.CanPlaceGroup(value, path)) return null;
            // Górne 30% wiersza = przed, dolne 30% = za, środek = do środka (podgrupa).
            double y = e.GetPosition(row).Y, height = Math.Max(1, row.Bounds.Height);
            if (y > height * 0.3 && y < height * 0.7)
                return HostsTree.CanPlaceGroupInto(value, path) ? (3, db => HostsTree.PlaceGroupInto(db, value, path)) : null;
            bool after = y >= height * 0.7;
            return (after ? 2 : 1, db => HostsTree.PlaceGroup(db, value, path, after));
        }

        void Over(object? sender, DragEventArgs e)
        {
            if (e.DataTransfer.TryGetValue(HostDragFormat) == null) return;
            e.Handled = true;
            if (Plan(e) is not { } plan)
            {
                e.DragEffects = DragDropEffects.None;
                Mark(0);
                return;
            }
            e.DragEffects = DragDropEffects.Move;
            Mark(plan.Mark);
        }
        row.AddHandler(DragDrop.DragEnterEvent, Over);
        row.AddHandler(DragDrop.DragOverEvent, Over);
        row.AddHandler(DragDrop.DragLeaveEvent, (_, _) => Mark(0));
        row.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            if (e.DataTransfer.TryGetValue(HostDragFormat) == null) return;
            e.Handled = true;
            Mark(0);
            if (Plan(e) is { } plan) Dispatcher.UIThread.Post(() => HostActions.Save(plan.Apply));
        });
    }

    void OpenHost(HostEntry h, HostMethod? m, bool newWorkspace)
    {
        if (m == null)
        {
            EditHost(h);
            return;
        }
        switch (m.Kind)
        {
            case HostMethodKind.Files when m.Connection != null:
                _ = OpenRemote(m.Connection, newWorkspace);
                break;
            case HostMethodKind.Ssh:
                HostActions.OpenSsh(h, m);
                break;
            case HostMethodKind.Smb:
                _ = OpenSmbAsync(h, m, newWorkspace);
                break;
            default:
                _ = HostLaunch.LaunchAsync(OwnerWindow, h, m);
                break;
        }
    }

    /// <summary>
    /// Udział SMB hosta przez gvfs: najpierw bez pytań (pęk kluczy, gość), potem okno „Połącz z serwerem”
    /// z użytkownikiem hosta; po podłączeniu folder udziału (z podfolderem) w panelu.
    /// </summary>
    async Task OpenSmbAsync(HostEntry h, HostMethod m, bool newWorkspace)
    {
        if (!TypedAddress.TryParseSmb(HostEdit.SmbUri(h, m, withUser: true), out var share, out var sub)) return;
        var root = await MountTypedAsync(share);
        if (root == null) return;
        var target = sub.Length > 0 ? Path.Combine(root, sub) : root;
        if (newWorkspace) OpenInNewWorkspaceRequested?.Invoke(target);
        else NavigateRequested?.Invoke(target);
    }

    async void ShowHostMenu(Border row, HostEntry h)
    {
        if (OwnerWindow is not { } owner) return;
        var cm = new ContextMenu();
        void Add(string header, Action action, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }
        var def = HostEdit.DefaultMethod(h);
        foreach (var m in h.Methods)
        {
            // Brak programu (np. rodzaj z innego komputera): pozycja z dopiskiem, kliknięcie wyjaśnia i proponuje „Programy połączeń”.
            var missing = HostLaunch.MissingNote(m);
            Add(m.DisplayName + (missing != null ? $"  ({missing})" : ""), () => OpenHost(h, m, newWorkspace: false));
            if (missing != null) ((MenuItem)cm.Items[^1]!).Opacity = 0.6;
            if (ReferenceEquals(m, def)) ((MenuItem)cm.Items[^1]!).FontWeight = Avalonia.Media.FontWeight.SemiBold;
            if (m.Kind == HostMethodKind.Files && m.Connection != null || m.Kind == HostMethodKind.Smb)
                Add(L.T("     … w nowym obszarze"), () => OpenHost(h, m, newWorkspace: true));
        }
        if (h.Methods.Count == 0) Add(L.T("(brak sposobów połączenia)"), () => { }, false);
        if (h.Methods.Count > 1)
        {
            // Kliknięcie hosta: wybór bez otwierania okna edycji (✓ = obecny wybór).
            var sub = new MenuItem { Header = L.T("Kliknięcie otwiera") };
            bool none = !h.Methods.Any(x => x.IsDefault);
            var auto = new MenuItem { Header = (none ? "✓ " : "    ") + L.T("Automatycznie (pliki, potem terminal SSH)") };
            auto.Click += (_, _) => SetDefaultMethod(h, null);
            sub.Items.Add(auto);
            sub.Items.Add(new Separator());
            foreach (var m in h.Methods)
            {
                var mi = new MenuItem { Header = (m.IsDefault ? "✓ " : "    ") + m.DisplayName };
                mi.Click += (_, _) => SetDefaultMethod(h, m);
                sub.Items.Add(mi);
            }
            cm.Items.Add(sub);
        }
        cm.Items.Add(new Separator());
        Add(L.T("Edytuj…"), () => EditHost(h));
        Add(L.T("Duplikuj"), () => DuplicateHost(h));
        Add(L.T("Usuń…"), () => DeleteHost(h));
        if (SshKeyTarget.For(h) != null) Add(L.T("Klucze SSH…"), () => ShowSshKeys(h.Id));
        // Zaufane klucze serwerów i certyfikaty: okno hosta → „Klucze serwerów…” (w menu było ich za dużo).

        // RDP (xfreerdp): hasło zapamiętane w pęku kluczy pod celem metody. Remmina trzyma swoje hasła sama.
        var rdps = h.Methods.Where(m => m.Kind == HostMethodKind.Rdp).ToList();
        foreach (var m in rdps)
        {
            var target = h.SecretTarget(m);
            Add(L.T("Zapomnij hasło RDP") + (rdps.Count > 1 ? $" ({m.DisplayName})" : ""), () =>
            {
                _ = Task.Run(() => { try { Remote.Secrets?.Delete(target); } catch { } });
                App.Ops.Status(L.T($"Usunięto hasło RDP dla {h.DisplayName}"));
            });
        }

        var files = HostEdit.FileMethods(h).ToList();
        // secret-tool może chwilę trwać - odczyt poza wątkiem UI.
        var targets = files.Select(x => x.Connection.CredentialTarget).ToList();
        var withSecret = await Task.Run(() => targets.Where(t =>
        {
            try { return Remote.Secrets?.Get(t) != null; }
            catch { return false; }
        }).ToHashSet());
        foreach (var (m, c) in files)
        {
            var suffix = files.Count > 1 ? $" ({m.DisplayName})" : "";
            cm.Items.Add(new Separator());
            Add(L.T("Rozłącz") + suffix, () =>
            {
                Remote.Disconnect(c);
                App.Ops.Status(L.T($"Rozłączono {c.DisplayName}"));
            }, Remote.IsConnected(c));
            if (c.Auth != RemoteAuth.Anonymous)
                Add((c.Auth == RemoteAuth.Key ? L.T("Zapomnij hasło do klucza prywatnego (SFTP)") : L.T("Zapomnij hasło (SFTP)")) + suffix, () =>
                {
                    try { Remote.Secrets?.Delete(c.CredentialTarget); } catch { }
                    App.Ops.Status(L.T("Usunięto zapamiętane hasło"));
                }, withSecret.Contains(c.CredentialTarget));
        }
        cm.Open(row);
    }

    void ShowGroupMenu(Border row, string path)
    {
        var cm = new ContextMenu();
        void Add(string header, Action action, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }
        Add(L.T("Nowy host w tej grupie…"), () => NewHost(path));
        Add(L.T("Nowa podgrupa…"), () => NewGroup(path));
        Add(L.T("Zmień nazwę grupy…"), async () =>
        {
            if (OwnerWindow is not { } owner) return;
            var name = HostsTree.NormalizeGroup(await Dialogs.Input(owner, L.T("Grupa"), L.T("Nazwa grupy (ukośnik = podgrupa, np. Klienci/ACME):"), path));
            if (name.Length == 0 || name == path) return;
            HostActions.Save(db => HostsTree.RenameGroup(db, path, name));
        });
        var (i, n) = HostsTree.SiblingPosition(App.Hosts.Database, path);
        if (n > 1)
        {
            cm.Items.Add(new Separator());
            Add(L.T("Przesuń wyżej"), () => HostActions.Save(db => HostsTree.MoveGroup(db, path, -1)), i > 0);
            Add(L.T("Przesuń niżej"), () => HostActions.Save(db => HostsTree.MoveGroup(db, path, 1)), i < n - 1);
        }
        cm.Items.Add(new Separator());
        Add(L.T("Usuń grupę…"), async () =>
        {
            if (OwnerWindow is not { } owner) return;
            int hosts = HostsTree.HostCount(App.Hosts.Database, path);
            var parent = path.Contains('/') ? path[..path.LastIndexOf('/')] : "";
            var where = parent.Length == 0 ? L.T("poza grupy") : L.T($"do grupy {parent}");
            var text = hosts == 0
                ? L.T($"Usunąć pustą grupę {path}?")
                : hosts == 1
                    ? L.T($"Usunąć grupę {path}?\n1 host przejdzie (razem z podgrupami) {where}. Hosty nie zostaną usunięte.")
                    : L.T($"Usunąć grupę {path}?\n{hosts} hostów przejdzie (razem z podgrupami) {where}. Hosty nie zostaną usunięte.");
            if (!await Dialogs.Confirm(owner, L.T("Usuń grupę"), text)) return;
            HostActions.Save(db => HostsTree.DeleteGroup(db, path));
        });
        cm.Open(row);
    }

    /// <summary>Nowa pusta grupa (albo podgrupa <paramref name="parent"/>); hosty trafiają do niej przeciąganiem albo w oknie hosta.</summary>
    async void NewGroup(string? parent)
    {
        if (!await Unlocked() || OwnerWindow is not { } owner) return;
        var name = HostsTree.NormalizeGroup(await Dialogs.Input(owner, parent == null ? L.T("Nowa grupa") : L.T("Nowa podgrupa"),
            parent == null ? L.T("Nazwa grupy (ukośnik = podgrupa, np. Klienci/ACME):") : L.T($"Nazwa podgrupy w {parent}:"), ""));
        if (name.Length == 0) return;
        var path = parent == null ? name : parent + "/" + name;
        bool added = false;
        HostActions.Save(db =>
        {
            added = HostsTree.AddGroup(db, path);
            if (added) db.CollapsedGroups.RemoveAll(g => path.StartsWith(g + "/", StringComparison.Ordinal));
        });
        if (!added) await Dialogs.Info(owner, L.T("Nowa grupa"), L.T($"Grupa {path} już istnieje."));
    }

    void ShowHostsMenu(Control anchor)
    {
        var cm = new ContextMenu();
        void Add(string header, Action action)
        {
            var mi = new MenuItem { Header = header };
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }
        // Baza hostów na górze i pogrubiona: hasło główne i kopie zapasowe nie mogą umknąć.
        Add(HostsVaultUi.MenuHeader, () => _ = HostsVaultUi.ShowAsync(OwnerWindow));
        ((MenuItem)cm.Items[^1]!).FontWeight = Avalonia.Media.FontWeight.SemiBold;
        cm.Items.Add(new Separator());
        Add(L.T("Nowy host…"), () => NewHost(null));
        Add(L.T("Nowa grupa…"), () => NewGroup(null));
        cm.Items.Add(new Separator());
        Add(L.T("Importuj z ~/.ssh/config…"), () => ImportHosts("~/.ssh/config", () => HostImport.FromSshConfig()));
        Add(L.T("Importuj z Remminy…"), () => ImportHosts("Remmina", () => HostImport.FromRemmina()));
        cm.Items.Add(new Separator());
        Add(L.T("Klucze SSH…"), () => ShowSshKeys(null));
        Add(L.T("Programy połączeń…"), () => _ = HostLaunch.ShowSettingsAsync(OwnerWindow));
        cm.Open(anchor);
    }

    /// <summary>Zaszyfrowana baza: najpierw hasło główne. False = zablokowana dalej (anulowano).</summary>
    async Task<bool> Unlocked() => !App.Hosts.IsLocked || await HostsVaultUi.EnsureUnlockedAsync(OwnerWindow);

    async void NewHost(string? group)
    {
        if (!await Unlocked() || OwnerWindow is not { } owner) return;
        var h = new HostEntry { Group = group ?? "" };
        h.Methods.Add(new HostMethod { Kind = HostMethodKind.Files, Connection = new RemoteConnection() });
        h.Methods.Add(new HostMethod { Kind = HostMethodKind.Ssh });
        if (await HostDialogs.EditHost(owner, h, isNew: true, HostsTree.AllGroups(App.Hosts.Database)) is not { } result) return;
        _cfg.SidebarHostsExpanded = true;
        if (!HostActions.Save(db =>
            {
                db.Hosts.Add(result);
                db.CollapsedGroups.RemoveAll(g => result.Group == g || result.Group.StartsWith(g + "/", StringComparison.Ordinal));
            })) return;
        ConfigChanged?.Invoke();
        if (HostEdit.FileMethods(result).Select(x => x.Connection).FirstOrDefault() is { } c) await OpenRemote(c, newWorkspace: false);
    }

    async void EditHost(HostEntry h)
    {
        if (!await Unlocked() || OwnerWindow is not { } owner) return;
        if (await HostDialogs.EditHost(owner, h, isNew: false, HostsTree.AllGroups(App.Hosts.Database)) is not { } result) return;
        foreach (var (_, c) in HostEdit.FileMethods(h)) Remote.Disconnect(c); // nowe ustawienia = nowe sesje
        HostActions.Save(db =>
        {
            int i = db.Hosts.FindIndex(x => x.Id == h.Id);
            if (i >= 0) db.Hosts[i] = result;
            else db.Hosts.Add(result);
        });
    }

    /// <summary>Menu hosta → „Kliknięcie otwiera”: null = automatycznie; zaznaczony ponownie = też automatycznie.</summary>
    static void SetDefaultMethod(HostEntry h, HostMethod? m) => HostActions.Save(db =>
    {
        if (db.Hosts.FirstOrDefault(x => x.Id == h.Id) is not { } host) return;
        HostEdit.SetDefault(host, m == null ? null : host.Methods.FirstOrDefault(x => x.Id == m.Id));
    });

    void DuplicateHost(HostEntry h)
    {
        var copy = HostEdit.Duplicate(h);
        HostActions.Save(db =>
        {
            int i = db.Hosts.FindIndex(x => x.Id == h.Id);
            db.Hosts.Insert(i < 0 ? db.Hosts.Count : i + 1, copy);
        });
        EditHost(copy);
    }

    async void DeleteHost(HostEntry h)
    {
        if (OwnerWindow is not { } owner) return;
        if (!await Dialogs.Confirm(owner, L.T("Usuń host"), L.T($"Usunąć host {h.DisplayName}?\nZapamiętane hasła jego połączeń plikowych też zostaną usunięte."), L.T("Usuń"), L.T("Anuluj"))) return;
        var files = HostEdit.FileMethods(h).Select(x => x.Connection).ToList();
        if (!HostActions.Save(db => db.Hosts.RemoveAll(x => x.Id == h.Id))) return;
        var remaining = App.Hosts.Connections;
        foreach (var c in files)
        {
            Remote.Disconnect(c);
            // Ten sam wpis magazynu może mieć inny host (np. duplikat) - wtedy zostaje.
            if (!remaining.Any(r => r.CredentialTarget == c.CredentialTarget))
            {
                var target = c.CredentialTarget;
                _ = Task.Run(() =>
                {
                    try { Remote.Secrets?.Delete(target); }
                    catch { }
                });
            }
        }
    }

    async void ImportHosts(string source, Func<List<HostImportItem>> read)
    {
        if (!await Unlocked() || OwnerWindow is not { } owner) return;
        List<HostImportItem> items;
        try { items = read(); }
        catch (Exception ex)
        {
            App.Ops.Warn(L.T($"Nie udało się odczytać {source}:\n{ex.Message}"));
            return;
        }
        if (items.Count == 0)
        {
            await Dialogs.Info(owner, L.T("Import hostów"), L.T($"Nie znaleziono hostów do importu ({source})."));
            return;
        }
        if (await HostDialogs.ImportPreview(owner, source, items, App.Hosts.Database) is not { } chosen || chosen.Hosts.Count == 0) return;
        var incoming = new HostsDatabase { Hosts = chosen.Hosts };
        if (chosen.Policy == DuplicatePolicy.Replace)
            foreach (var old in HostsBundle.Duplicates(new HostsDatabase { Hosts = App.Hosts.Database.Hosts.ToList() }, incoming))
                foreach (var t in App.Hosts.Database.Hosts.Where(t => t.Address.Equals(old.Address, StringComparison.OrdinalIgnoreCase)))
                    foreach (var (_, c) in HostEdit.FileMethods(t)) Remote.Disconnect(c);
        MergeResult? r = null;
        _cfg.SidebarHostsExpanded = true;
        if (!HostActions.Save(db =>
            {
                r = HostsBundle.Merge(db, incoming, chosen.Policy);
                db.CollapsedGroups.RemoveAll(g => g == HostImport.ImportGroup);
            })) return;
        ConfigChanged?.Invoke();
        if (r != null) App.Ops.Status(L.T($"Import hostów: dodano {r.Added}, zastąpiono {r.Replaced}, pominięto {r.Skipped}"));
    }

    // ---------------------------------------------------------- pliki (SFTP / FTP / FTPS) i klucze

    /// <summary>Okno kluczy SSH; z menu hosta jego połączenie SFTP jest wybrane do instalacji klucza.</summary>
    /// <summary>Okno kluczy SSH; z menu hosta ten host jest od razu zaznaczony w oknie instalacji klucza.</summary>
    async void ShowSshKeys(string? hostId)
    {
        if (OwnerWindow is not { } owner) return;
        await new SshKeysWindow(hostId, pick: false).ShowDialog<bool>(owner);
    }

    async Task OpenRemote(RemoteConnection c, bool newWorkspace)
    {
        try
        {
            App.Ops.Status(L.T($"Łączenie z {c.Host}…"));
            var uri = await Remote.StartUriAsync(c);
            App.Ops.Status("");
            if (newWorkspace) OpenInNewWorkspaceRequested?.Invoke(uri);
            else NavigateRequested?.Invoke(uri);
        }
        catch (OperationCanceledException)
        {
            App.Ops.Status("");
        }
        catch (RemoteProtocolMismatchException m) when (m.Suggestion is { } s)
        {
            App.Ops.Status("");
            if (TopLevel.GetTopLevel(this) is not Window owner) return;
            if (!await Dialogs.Confirm(owner, "Explorer3000", L.T($"Nie udało się połączyć z {c.DisplayName}:\n{m.Question}"),
                    L.T($"Zmień na {s.Name} i połącz"), L.T("Anuluj"))) return;
            RemoteProbe.Apply(c, s);
            await OpenRemote(c, newWorkspace);
        }
        catch (Exception ex)
        {
            App.Ops.Status("");
            App.Ops.Warn(L.T($"Nie udało się połączyć z {c.DisplayName}:\n{ex.Message}"));
        }
    }
}
