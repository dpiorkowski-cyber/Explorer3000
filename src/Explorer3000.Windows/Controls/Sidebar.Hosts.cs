using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Explorer3000.Dialogs;
using Explorer3000.Models;
using Explorer3000.Services;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;

namespace Explorer3000.Controls;

/// <summary>
/// Sekcja „Hosty”: zapisane serwery z bazy hostów (<see cref="App.Hosts"/>) w zwijanych grupach, z wyszukiwaniem.
/// Kliknięcie otwiera pliki (SFTP/FTP/FTPS), a bez nich terminal SSH albo pierwszy sposób połączenia.
/// Zaszyfrowana i zablokowana baza: jeden wiersz, który prosi o hasło główne.
/// </summary>
public sealed partial class Sidebar
{
    readonly Wpf.Ui.Controls.TextBox _hostSearch = new()
    {
        Margin = new Thickness(22, 2, 4, 4), PlaceholderText = L.T("Szukaj hosta…"), ClearButtonEnabled = true,
        ToolTip = L.T("Szukaj w nazwie, adresie, użytkowniku, grupie i notatkach (Esc czyści)"),
    };
    readonly StackPanel _hostList = new();
    bool _hostsShownLocked;

    void InitHosts()
    {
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

    void OnHostsChanged() => Dispatcher.InvokeAsync(() =>
    {
        if (!_cfg.SidebarHostsExpanded || !_showHosts) return;
        if (App.Hosts.IsLocked != _hostsShownLocked) Rebuild();
        else RebuildHostList();
    });

    void OnLaunchersChanged() => Dispatcher.InvokeAsync(() =>
    {
        if (_cfg.SidebarHostsExpanded && _showHosts) RebuildHostList();
    });

    /// <summary>Odpina zdarzenia globalne (pasek w oknie wyboru folderu żyje krócej niż program).</summary>
    void Detach()
    {
        App.Hosts.Changed -= OnHostsChanged;
        HostLaunch.SettingsChanged -= OnLaunchersChanged;
        FilePane.AnyDragFinished -= HideLabel;
        FolderProbe.Shared.Changed -= OnFoldersChanged;
    }

    Window? OwnerWindow => Window.GetWindow(this);

    void AddHostsSection()
    {
        bool open = _cfg.SidebarHostsExpanded;
        var header = SectionRow(L.T("Hosty"), SymbolRegular.Server24, open, v => _cfg.SidebarHostsExpanded = v);
        header.ToolTip = L.T("Zapisane serwery: pliki (SFTP, FTP, WebDAV), terminal SSH, pulpit zdalny…\nPrawy klik: nowy host, import, baza hostów");
        header.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            ShowHostsMenu(header);
        };
        AddHeaderGear(header, () => ShowHostsMenu(header));
        // „+” w linii nagłówka (jak w Synchronizacji) zamiast wiersza „Nowy host…” pod listą.
        AddHeaderIcon(header, SymbolRegular.Add24, L.T("Nowy host: pliki (SFTP, FTPS, FTP, WebDAV), terminal SSH, pulpit zdalny…\nImport z ~/.ssh/config i PuTTY: zębatka albo prawy klik"), () => NewHost(null));
        AddHeaderIcon(header, SymbolRegular.FolderAdd24, L.T("Nowa grupa…"), () => _ = NewGroup(null));
        if (!App.Hosts.IsLocked) HostDropTarget(header, kind: HostDrop.Header, path: "");
        _rows.Children.Add(header);
        if (!open) return;

        _hostsShownLocked = App.Hosts.IsLocked;
        if (_hostsShownLocked)
        {
            var locked = MakeRow(1, L.T("Baza zablokowana - kliknij, aby odblokować"), null, SymbolRegular.LockClosed24, null, null,
                tooltip: L.T("Baza hostów jest zaszyfrowana hasłem głównym"));
            locked.Opacity = 0.8;
            locked.MouseLeftButtonUp += async (_, e) =>
            {
                e.Handled = true;
                if (await HostsVaultUi.EnsureUnlockedAsync(OwnerWindow)) Rebuild();
            };
            _rows.Children.Add(locked);
            return;
        }

        if (App.Hosts.Database.Hosts.Count > 0 || _hostSearch.Text.Length > 0) _rows.Children.Add(_hostSearch);
        _rows.Children.Add(_hostList);
        RebuildHostList();
    }

    /// <summary>Same wiersze grup i hostów (bez nagłówka i pola szukania - nie traci fokusu przy pisaniu).</summary>
    void RebuildHostList()
    {
        // układ: część listy paska (stała wielkość, przewijana w środku), wiersze mają jedną wysokość
        _hostList.Children.Clear();
        if (App.Hosts.IsLocked) return;
        var db = App.Hosts.Database;
        var filter = _hostSearch.Text.Trim();
        bool filtering = filter.Length > 0;
        var tree = HostsTree.Build(db, filter);
        if (tree.Total == 0 && tree.Groups.Count == 0)
        {
            if (!filtering && db.Hosts.Count > 0) return;
            var hint = new TextBlock
            {
                Text = filtering ? L.T("Brak hostów pasujących do wyszukiwania") : L.T("Brak hostów. Dodaj host (+) albo zaimportuj (zębatka)."),
                TextWrapping = TextWrapping.Wrap, FontSize = 11, Margin = new Thickness(26, 2, 8, 4), Opacity = 0.8,
            };
            hint.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
            _hostList.Children.Add(hint);
            return;
        }

        void AddNode(HostGroupNode node, int level)
        {
            foreach (var g in node.Groups)
            {
                bool collapsed = !filtering && db.CollapsedGroups.Contains(g.Path);
                var row = MakeRow(level, g.Name, null, SymbolRegular.Folder24, !collapsed, v => SetGroupCollapsed(g.Path, !v),
                    tooltip: $"{g.Path}\n{g.Total} {L.Pl(g.Total, "host", "hosty", "hostów")}");
                row.MouseLeftButtonUp += (_, e) =>
                {
                    e.Handled = true;
                    if (!filtering) SetGroupCollapsed(g.Path, !collapsed);
                };
                row.MouseRightButtonUp += (_, e) =>
                {
                    e.Handled = true;
                    ShowGroupMenu(row, g.Path);
                };
                HostDragSource(row, "g:" + g.Path);
                HostDropTarget(row, HostDrop.Group, g.Path);
                _hostList.Children.Add(row);
                if (!collapsed) AddNode(g, level + 1);
            }
            for (int i = 0; i < node.Hosts.Count; i++)
            {
                var h = node.Hosts[i];
                _hostList.Children.Add(HostRow(h, level, node.Path, i + 1 < node.Hosts.Count ? node.Hosts[i + 1].Id : null));
                if (IsHostExpanded(h))
                    for (int k = 0; k < h.Methods.Count; k++)
                        if (!PickerMode || OpensInPane(h.Methods[k]))
                            _hostList.Children.Add(MethodRow(h, h.Methods[k], level + 1, k + 1 < h.Methods.Count ? h.Methods[k + 1].Id : null));
            }
        }
        AddNode(tree, 1);
    }

    static bool IsHostExpanded(HostEntry h) => h.Methods.Count > 0 && App.Hosts.Database.ExpandedHosts.Contains(h.Id);

    static void SetHostExpanded(HostEntry h, bool expanded) => HostActions.Save(db =>
    {
        db.ExpandedHosts.RemoveAll(id => id == h.Id);
        if (expanded) db.ExpandedHosts.Add(h.Id);
    });

    static SymbolRegular MethodSymbol(HostMethod m) => m.Kind switch
    {
        HostMethodKind.Files => SymbolRegular.FolderGlobe20,
        HostMethodKind.Ssh => SymbolRegular.WindowConsole20,
        HostMethodKind.Smb => SymbolRegular.FolderPeople24,
        HostMethodKind.Rdp or HostMethodKind.Vnc => SymbolRegular.Desktop24,
        HostMethodKind.Web => SymbolRegular.Globe24,
        _ => SymbolRegular.Box24,
    };

    /// <summary>Sposób połączenia pod rozwiniętym hostem: klik otwiera, prawy klik - menu tego sposobu.</summary>
    Border MethodRow(HostEntry h, HostMethod m, int level, string? nextMethodId)
    {
        var missing = HostLaunch.MissingNote(m);
        var row = MakeRow(level, m.DisplayName + (missing != null ? $"  ({missing})" : ""), null, MethodSymbol(m), null, null,
            tooltip: HostEdit.Describe(h, m) + (ReferenceEquals(m, HostEdit.DefaultMethod(h)) ? L.T(" (kliknięcie)") : ""));
        if (missing != null) row.Opacity = 0.6;
        if (ReferenceEquals(m, HostEdit.DefaultMethod(h)) && ((DockPanel)row.Child).Children[^1] is TextBlock label) label.FontWeight = FontWeights.SemiBold;
        if (m.Kind == HostMethodKind.Files && m.Connection != null) AddStatusDot(row, m.Connection);
        row.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            OpenHost(h, m, newWorkspace: false);
        };
        if (PickerMode) return row; // okno wyboru folderu: tylko otwarcie
        row.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            ShowMethodMenu(row, h, m);
        };
        // Przeciąganie: w obrębie hosta (kolejność) i do innego hosta.
        HostDragSource(row, $"m:{h.Id}/{m.Id}");
        HostDropTarget(row, HostDrop.Method, HostsTree.NormalizeGroup(h.Group), h.Id, null, m.Id, nextMethodId);
        return row;
    }

    void ShowMethodMenu(Border row, HostEntry h, HostMethod m)
    {
        var cm = new ContextMenu { PlacementTarget = row, Placement = PlacementMode.MousePoint };
        void Add(string header, Action action, string? blocked = null)
        {
            var mi = new MenuItem { Header = Why(header, blocked), IsEnabled = blocked == null };
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }
        Add(L.T("Otwórz"), () => OpenHost(h, m, newWorkspace: false));
        ((MenuItem)cm.Items[^1]).FontWeight = FontWeights.SemiBold; // układ: menu jeszcze zamknięte
        if (OpensInPane(m)) Add(L.T("Otwórz w nowym obszarze"), () => OpenHost(h, m, newWorkspace: true));
        if (h.Methods.Count > 1)
            Add(m.IsDefault ? L.T("Kliknięcie hosta: automatycznie") : L.T("Kliknięcie hosta otwiera ten sposób"), () => SetDefaultMethod(h, m.IsDefault ? null : m));
        cm.Items.Add(new Separator());
        if (m.Kind == HostMethodKind.Files && m.Connection is { } c)
            Add(L.T("Rozłącz"), () =>
            {
                Remote.Disconnect(c);
                App.Ops.Status(L.T($"Rozłączono {c.DisplayName}"));
            }, Remote.IsConnected(c) ? null : L.T("nie jest połączone"));
        if (m.Kind == HostMethodKind.Files && m.Connection is { } dav && WebDavDrive.Supported(dav))
            Add(L.T("Podłącz jako dysk"), () => _ = WebDavDriveUi.MountAsync(dav, OwnerWindow, p => NavigateRequested?.Invoke(p)));
        if (m.Kind is HostMethodKind.Files or HostMethodKind.Rdp)
            Add(L.T("Zapomnij hasło"), () => HostActions.ForgetPassword(h, m), HostActions.CanForgetPassword(h, m) ? null : L.T("nie ma zapamiętanego hasła"));
        cm.Items.Add(new Separator());
        Add(L.T("Edytuj połączenie…"), () => EditMethod(h, m));
        Add(L.T("Edytuj host…"), () => EditHost(h, m));
        cm.IsOpen = true;
    }

    /// <summary>Okno samego sposobu połączenia (nie całego hosta) z usuwaniem, „Zapomnij hasło” i „domyślny”; zapis od razu do bazy.</summary>
    async void EditMethod(HostEntry h, HostMethod m)
    {
        if (!await Unlocked()) return;
        var before = h.Clone();
        var copy = h.Clone();
        int i = copy.Methods.FindIndex(x => x.Id == m.Id);
        if (i < 0) return;
        var dlg = new HostMethodDialog(copy.Methods[i], copy, isNew: false, hostActions: true) { Owner = OwnerWindow };
        if (dlg.ShowDialog() != true) return;
        if (dlg.Removed) copy.Methods.RemoveAt(i);
        else
        {
            var r = copy.Methods[i] = dlg.Result;
            if (dlg.MakeDefault == true) foreach (var x in copy.Methods) x.IsDefault = ReferenceEquals(x, r);
            else if (dlg.MakeDefault == false) r.IsDefault = false;
        }
        HostEdit.Prepare(copy, before);
        if (HostEdit.Problem(copy, before) is { } problem)
        {
            App.Ops.Warn(problem);
            return;
        }
        foreach (var (_, c) in HostEdit.FileMethods(h)) Remote.Disconnect(c); // nowe ustawienia = nowa sesja
        bool ownKey = HostKeys.KeepOwn(copy, before, HostKeys.Sharing(App.Config));
        if (HostActions.Save(db =>
            {
                int j = db.Hosts.FindIndex(x => x.Id == h.Id);
                if (j >= 0) db.Hosts[j] = copy;
            }) && ownKey) App.Ops.Status(HostKeys.KeptOwn);
    }

    static bool OpensInPane(HostMethod m) => m.Kind == HostMethodKind.Files && m.Connection != null || m.Kind == HostMethodKind.Smb;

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

    Border HostRow(HostEntry h, int level, string group, string? nextId)
    {
        // W oknie wyboru folderu tylko sposoby z plikami (SFTP / FTP / FTPS, udział SMB), bez terminala i pulpitu zdalnego.
        var pane = h.Methods.Where(OpensInPane).ToList();
        bool? expanded = (PickerMode ? pane.Count : h.Methods.Count) == 0 ? null : IsHostExpanded(h);
        var row = MakeRow(level, h.DisplayName, null, SymbolRegular.Server24, expanded, v => SetHostExpanded(h, v), tooltip: HostTooltip(h));
        var files = HostEdit.FileMethods(h).Select(x => x.Connection).FirstOrDefault();
        if (files != null)
        {
            AddStatusDot(row, files);
            row.MouseEnter += (_, _) => row.ToolTip = HostTooltip(h); // stan sesji na bieżąco
        }
        if (PickerMode)
        {
            // Klik: sposób z kliknięcia hosta, jeśli otwiera folder, inaczej pierwszy taki; resztę widać po rozwinięciu.
            var def = HostEdit.DefaultMethod(h);
            var pick = def != null && OpensInPane(def) ? def : pane.FirstOrDefault();
            if (pick == null)
            {
                row.Opacity = 0.45;
                row.ToolTip = HostTooltip(h) + "\n\n" + L.T("Ten host nie ma połączenia z plikami (SFTP, FTP, FTPS, WebDAV) ani udziału SMB.");
            }
            row.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                if (pick != null) OpenHost(h, pick, newWorkspace: false);
            };
            return row;
        }
        row.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            OpenHost(h, HostEdit.DefaultMethod(h), newWorkspace: false);
        };
        row.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            ShowHostMenu(row, h);
        };
        HostDragSource(row, "h:" + h.Id);
        HostDropTarget(row, HostDrop.Host, group, h.Id, nextId);
        return row;
    }

    /// <summary>
    /// Zębatka po prawej stronie nagłówka sekcji: to samo menu co prawy klik (nowy host, grupa, import, baza…),
    /// żeby było widać, że nagłówek ma opcje. Klik w zębatkę nie zwija sekcji.
    /// </summary>
    static void AddHeaderGear(Border header, Action open) =>
        AddHeaderIcon(header, SymbolRegular.Settings24, L.T("Opcje: nowy host, nowa grupa, import, klucze SSH, baza hostów…"), open);

    /// <summary>
    /// Ikona po prawej w wierszu nagłówka sekcji (zębatka, „+” jak w Synchronizacji). Każda kolejna staje na lewo
    /// od poprzedniej.
    /// </summary>
    static void AddHeaderIcon(Border header, SymbolRegular symbol, string tip, Action open)
    {
        var gear = new Wpf.Ui.Controls.SymbolIcon
        {
            Symbol = symbol, FontSize = 14, Margin = new Thickness(6, 0, 4, 0),
            VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand,
            ToolTip = tip,
        };
        gear.SetResourceReference(Control.ForegroundProperty, "TextFillColorSecondaryBrush");
        gear.MouseEnter += (_, _) => gear.SetResourceReference(Control.ForegroundProperty, "TextFillColorPrimaryBrush");
        gear.MouseLeave += (_, _) => gear.SetResourceReference(Control.ForegroundProperty, "TextFillColorSecondaryBrush");
        gear.MouseLeftButtonDown += (_, e) => e.Handled = true;
        gear.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            open();
        };
        var dock = (DockPanel)header.Child;
        DockPanel.SetDock(gear, Dock.Right);
        dock.Children.Insert(dock.Children.Count - 1, gear); // ostatnie dziecko (nazwa) wypełnia resztę
    }

    // ---- Przeciąganie: host do grupy, grupa przed / za inną grupą (też pod innego rodzica), na nagłówek = najwyższy poziom ----

    const string HostDragFormat = "Explorer3000.HostDrag";
    Point _hostPress;
    Border? _hostPressRow;

    enum HostDrop { Header, Group, Host, Method }

    /// <summary>Wiersz hosta („h:id”) albo grupy („g:ścieżka”) da się przeciągnąć.</summary>
    void HostDragSource(Border row, string payload)
    {
        row.PreviewMouseLeftButtonDown += (_, e) =>
        {
            _hostPress = e.GetPosition(this);
            _hostPressRow = row;
        };
        row.MouseMove += (_, e) =>
        {
            if (_hostPressRow != row || e.LeftButton != MouseButtonState.Pressed) return;
            var p = e.GetPosition(this);
            if (Math.Abs(p.X - _hostPress.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(p.Y - _hostPress.Y) < SystemParameters.MinimumVerticalDragDistance)
                return;
            _hostPressRow = null;
            try { DragDrop.DoDragDrop(row, new DataObject(HostDragFormat, payload), DragDropEffects.Move); }
            finally { HideLabel(); }
        };
        row.PreviewMouseLeftButtonUp += (_, _) => _hostPressRow = null;
    }

    /// <summary>
    /// Cel upuszczenia. Host: na grupę = do niej, na host = do jego grupy, na nagłówek = bez grupy (ramka wokół wiersza).
    /// Grupa: na grupę = przed nią albo za nią (kreska; górna / dolna połowa wiersza), na nagłówek = najwyższy poziom.
    /// </summary>
    void HostDropTarget(Border row, HostDrop kind, string path, string? hostId = null, string? nextId = null,
        string? methodId = null, string? nextMethodId = null)
    {
        row.AllowDrop = true;

        void Mark(int mode) => DropLine.Show(row, mode); // 0 nic, 1 kreska nad, 2 kreska pod, 3 ramka

        // Co zrobi upuszczenie: opis do etykiety i zmiana bazy; null = tu nie wolno.
        (string Label, int Mark, Action<HostsDatabase> Apply)? Plan(DragEventArgs e)
        {
            if (e.Data.GetData(HostDragFormat) is not string s || s.Length < 3) return null;
            var value = s[2..];
            if (s.StartsWith("h:"))
            {
                var host = App.Hosts.Database.Hosts.FirstOrDefault(x => x.Id == value);
                if (host == null) return null;
                var dest = path;
                bool sameGroup = HostsTree.NormalizeGroup(host.Group).Equals(dest, StringComparison.CurrentCultureIgnoreCase);
                void Reveal(HostsDatabase db) => db.CollapsedGroups.RemoveAll(g => dest == g || dest.StartsWith(g + "/", StringComparison.Ordinal)); // widać, gdzie trafił
                if (kind == HostDrop.Host)
                {
                    // Na host: przed nim (górna połowa) albo za nim (dolna) - kolejność jak w „Przypięte”.
                    if (value == hostId) return null;
                    bool below = e.GetPosition(row).Y > Math.Max(1, row.ActualHeight) / 2;
                    var before = below ? nextId : hostId;
                    if (before == value) return null; // już tu jest
                    var target = App.Hosts.Database.Hosts.FirstOrDefault(x => x.Id == hostId)?.DisplayName ?? "";
                    var where = (below ? L.T($"Za {target}") : L.T($"Przed {target}"))
                                + (sameGroup ? "" : dest.Length == 0 ? L.T(" (bez grupy)") : L.T($" (w grupie {dest})"));
                    return (where, below ? 2 : 1, db =>
                    {
                        if (HostsTree.PlaceHost(db, value, dest, before)) Reveal(db);
                    });
                }
                if (kind == HostDrop.Method || sameGroup) return null;
                return (dest.Length == 0 ? L.T("Bez grupy") : L.T($"Do grupy {dest}"), 3, db =>
                {
                    if (HostsTree.PlaceHost(db, value, dest, null)) Reveal(db);
                });
            }
            if (s.StartsWith("m:"))
            {
                // Sposób połączenia („m:host/sposób”): na sposób = przed / za nim (też w innym hoście), na host = na koniec jego listy.
                var parts = value.Split('/', 2);
                if (parts.Length != 2 || hostId == null) return null;
                var (fromHost, mid) = (parts[0], parts[1]);
                var db0 = App.Hosts.Database;
                var src = db0.Hosts.FirstOrDefault(x => x.Id == fromHost)?.Methods.FirstOrDefault(x => x.Id == mid);
                var dstHost = db0.Hosts.FirstOrDefault(x => x.Id == hostId);
                if (src == null || dstHost == null) return null;
                bool otherHost = fromHost != hostId;
                var suffix = otherHost ? L.T($" (do hosta {dstHost.DisplayName})") : "";
                Action<HostsDatabase> Move(string? before) => db =>
                {
                    if (otherHost && src.Connection is { } c) Remote.Disconnect(c); // inny host = nowe ustawienia sesji
                    HostsTree.MoveMethod(db, fromHost, mid, hostId, before);
                };
                if (kind == HostDrop.Method)
                {
                    if (methodId == mid) return null;
                    bool below = e.GetPosition(row).Y > Math.Max(1, row.ActualHeight) / 2;
                    var before = below ? nextMethodId : methodId;
                    if (!otherHost && before == mid) return null; // już tu jest
                    var target = dstHost.Methods.FirstOrDefault(x => x.Id == methodId)?.DisplayName ?? "";
                    return ((below ? L.T($"Za {target}") : L.T($"Przed {target}")) + suffix, below ? 2 : 1, Move(before));
                }
                if (kind == HostDrop.Host && otherHost)
                    return (L.T($"Do hosta {dstHost.DisplayName}"), 3, Move(null));
                return null;
            }
            if (!s.StartsWith("g:")) return null;
            if (kind == HostDrop.Header)
            {
                if (!value.Contains('/') && HostsTree.SiblingPosition(App.Hosts.Database, value) is var (i, n) && i == n - 1) return null;
                return (L.T("Na najwyższy poziom"), 3, db => HostsTree.MoveGroupToTop(db, value));
            }
            if (kind != HostDrop.Group || !HostsTree.CanPlaceGroup(value, path)) return null;
            // Górne 30% wiersza = przed, dolne 30% = za, środek = do środka (podgrupa).
            double y = e.GetPosition(row).Y, height = Math.Max(1, row.ActualHeight);
            if (y > height * 0.3 && y < height * 0.7)
                return HostsTree.CanPlaceGroupInto(value, path)
                    ? (L.T($"Do grupy {path}"), 3, db => HostsTree.PlaceGroupInto(db, value, path))
                    : null;
            bool after = y >= height * 0.7;
            var parent = path.Contains('/') ? path[..path.LastIndexOf('/')] : "";
            var valueParent = value.Contains('/') ? value[..value.LastIndexOf('/')] : "";
            var leaf = path[(path.LastIndexOf('/') + 1)..];
            var label = (after ? L.T($"Za {leaf}") : L.T($"Przed {leaf}"))
                        + (parent.Equals(valueParent, StringComparison.CurrentCultureIgnoreCase) ? "" : parent.Length == 0 ? L.T(" (najwyższy poziom)") : L.T($" (w grupie {parent})"));
            return (label, after ? 2 : 1, db => HostsTree.PlaceGroup(db, value, path, after));
        }

        void Over(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(HostDragFormat)) return;
            e.Handled = true;
            if (Plan(e) is not { } plan)
            {
                e.Effects = DragDropEffects.None;
                Mark(0);
                HideLabel();
                return;
            }
            e.Effects = DragDropEffects.Move;
            Mark(plan.Mark);
            ShowLabel(e, plan.Label);
        }
        row.DragEnter += Over;
        row.DragOver += Over;
        row.DragLeave += (_, _) => Mark(0);
        row.Drop += (_, e) =>
        {
            if (!e.Data.GetDataPresent(HostDragFormat)) return;
            e.Handled = true;
            Mark(0);
            HideLabel();
            if (Plan(e) is { } plan) Dispatcher.InvokeAsync(() => HostActions.Save(plan.Apply));
        };
    }

    /// <summary>Host z palety poleceń: domyślna metoda, jak dwuklik w pasku.</summary>
    public void OpenHostById(string id)
    {
        if (!App.Hosts.IsLocked && App.Hosts.Database.Hosts.FirstOrDefault(h => h.Id == id) is { } host) OpenHost(host, HostEdit.DefaultMethod(host), newWorkspace: false);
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
                // \\adres\udział w panelu; logowanie (z kontem hosta wpisanym w oknie) robi panel przy odmowie dostępu.
                var unc = HostEdit.SmbUnc(h, m);
                if (newWorkspace) OpenInNewWorkspaceRequested?.Invoke(unc);
                else NavigateRequested?.Invoke(unc);
                break;
            default:
                _ = HostLaunch.LaunchAsync(OwnerWindow, h, m);
                break;
        }
    }

    void ShowHostMenu(Border row, HostEntry h)
    {
        var cm = new ContextMenu { PlacementTarget = row, Placement = PlacementMode.MousePoint };
        void Add(string header, Action action, string? blocked = null)
        {
            var mi = new MenuItem { Header = Why(header, blocked), IsEnabled = blocked == null };
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }
        // Krótko: otwarcie domyślnym sposobem, reszta sposobów w podmenu (i pod rozwiniętym hostem w pasku).
        var def = HostEdit.DefaultMethod(h);
        if (def != null)
        {
            Add(L.T($"Otwórz: {def.DisplayName}"), () => OpenHost(h, def, newWorkspace: false));
            ((MenuItem)cm.Items[^1]).FontWeight = FontWeights.SemiBold; // układ: menu jeszcze zamknięte
            if (OpensInPane(def)) Add(L.T("Otwórz w nowym obszarze"), () => OpenHost(h, def, newWorkspace: true));
        }
        if (h.Methods.Count == 0) cm.Items.Add(new MenuItem { Header = L.T("Otwórz (ten host nie ma sposobu połączenia: wybierz „Edytuj…”)"), IsEnabled = false });
        if (h.Methods.Count > 1)
        {
            var via = new MenuItem { Header = L.T("Połącz przez") };
            foreach (var m in h.Methods)
            {
                // Brak programu (np. rodzaj z innego komputera): pozycja z dopiskiem, kliknięcie wyjaśnia i proponuje „Programy połączeń”.
                var missing = HostLaunch.MissingNote(m);
                var mi = new MenuItem { Header = new TextBlock { Text = m.DisplayName + (missing != null ? $"  ({missing})" : "") }, Opacity = missing != null ? 0.6 : 1 };
                if (ReferenceEquals(m, def)) mi.FontWeight = FontWeights.SemiBold;
                mi.Click += (_, _) => OpenHost(h, m, newWorkspace: false);
                via.Items.Add(mi);
            }
            var inNew = h.Methods.Where(OpensInPane).ToList();
            if (inNew.Count > 0)
            {
                via.Items.Add(new Separator());
                foreach (var m in inNew)
                {
                    var mi = new MenuItem { Header = new TextBlock { Text = L.T($"{m.DisplayName} w nowym obszarze") } };
                    mi.Click += (_, _) => OpenHost(h, m, newWorkspace: true);
                    via.Items.Add(mi);
                }
            }
            cm.Items.Add(via);
            // Kliknięcie hosta: wybór bez otwierania okna edycji.
            var sub = new MenuItem { Header = L.T("Kliknięcie otwiera") };
            var auto = new MenuItem { Header = L.T("Automatycznie (pliki, potem terminal SSH)"), IsCheckable = true, IsChecked = !h.Methods.Any(x => x.IsDefault) };
            auto.Click += (_, _) => SetDefaultMethod(h, null);
            sub.Items.Add(auto);
            sub.Items.Add(new Separator());
            foreach (var m in h.Methods)
            {
                var mi = new MenuItem { Header = m.DisplayName, IsCheckable = true, IsChecked = m.IsDefault };
                mi.Click += (_, _) => SetDefaultMethod(h, m);
                sub.Items.Add(mi);
            }
            cm.Items.Add(sub);
        }
        cm.Items.Add(new Separator());
        Add(L.T("Edytuj…"), () => EditHost(h));
        Add(L.T("Duplikuj"), () => DuplicateHost(h));
        cm.Items.Add(HostMoveToGroupMenu(h));
        if (SshKeyTarget.For(h) != null) Add(L.T("Klucze SSH…"), () => ShowSshKeys(h.Id));
        // Zaufane klucze serwerów, certyfikaty i „Zapomnij hasło”: okno hosta (Edytuj…) i menu sposobu pod rozwiniętym hostem.

        // Jedno „Rozłącz” dla wszystkich otwartych sesji plików hosta.
        var connected = HostEdit.FileMethods(h).Select(x => x.Connection).Where(Remote.IsConnected).ToList();
        if (connected.Count > 0)
            Add(L.T("Rozłącz"), () =>
            {
                foreach (var c in connected) Remote.Disconnect(c);
                App.Ops.Status(L.T($"Rozłączono {h.DisplayName}"));
            });
        cm.Items.Add(new Separator());
        Add(L.T("Usuń…"), () => DeleteHost(h));
        cm.IsOpen = true;
    }

    /// <summary>„Przenieś do grupy ▸”: „Bez grupy”, wszystkie grupy (wcięte jak w drzewie) i „Nowa grupa…” - jak w „Przypięte”.</summary>
    MenuItem HostMoveToGroupMenu(HostEntry h)
    {
        var parent = new MenuItem { Header = L.T("Przenieś do grupy") };
        var current = HostsTree.NormalizeGroup(h.Group);
        void Item(string header, string group)
        {
            // TextBlock, nie tekst: „_” w nazwie grupy nie może zostać skrótem klawiszowym.
            var mi = new MenuItem
            {
                Header = new TextBlock { Text = header, Margin = new Thickness(12 * group.Count(c => c == '/'), 0, 0, 0) },
                IsEnabled = !current.Equals(group, StringComparison.CurrentCultureIgnoreCase),
            };
            mi.Click += (_, _) => MoveHostTo(h, group);
            parent.Items.Add(mi);
        }
        Item(L.T("Bez grupy"), "");
        var groups = HostsTree.AllGroups(App.Hosts.Database);
        if (groups.Count > 0) parent.Items.Add(new Separator());
        foreach (var g in groups) Item(g.Contains('/') ? g[(g.LastIndexOf('/') + 1)..] : g, g);
        var create = new MenuItem { Header = L.T("Nowa grupa…") };
        create.Click += async (_, _) =>
        {
            if (await NewGroup(null) is { } g) MoveHostTo(h, g);
        };
        parent.Items.Add(new Separator());
        parent.Items.Add(create);
        return parent;
    }

    static void MoveHostTo(HostEntry h, string group) => HostActions.Save(db =>
    {
        if (HostsTree.PlaceHost(db, h.Id, group, null))
            db.CollapsedGroups.RemoveAll(g => group == g || group.StartsWith(g + "/", StringComparison.Ordinal));
    });

    void ShowGroupMenu(Border row, string path)
    {
        var cm = new ContextMenu { PlacementTarget = row, Placement = PlacementMode.MousePoint };
        void Add(string header, Action action, string? blocked = null)
        {
            var mi = new MenuItem { Header = Why(header, blocked), IsEnabled = blocked == null };
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }
        Add(L.T("Nowy host w tej grupie…"), () => NewHost(path));
        Add(L.T("Nowa podgrupa…"), () => _ = NewGroup(path));
        Add(L.T("Zmień nazwę grupy…"), () =>
        {
            var dlg = new InputDialog(L.T("Grupa"), L.T("Nazwa grupy (ukośnik = podgrupa, np. Klienci/ACME):"), path, ok: L.T("Zmień nazwę"), check: NameRules.Any) { Owner = OwnerWindow };
            if (dlg.ShowDialog() != true) return;
            var name = HostsTree.NormalizeGroup(dlg.Value);
            if (name.Length == 0 || name == path) return;
            HostActions.Save(db => HostsTree.RenameGroup(db, path, name));
        });
        var (i, n) = HostsTree.SiblingPosition(App.Hosts.Database, path);
        if (n > 1)
        {
            cm.Items.Add(new Separator());
            Add(L.T("Przesuń wyżej"), () => HostActions.Save(db => HostsTree.MoveGroup(db, path, -1)), i > 0 ? null : L.T("już pierwsza"));
            Add(L.T("Przesuń niżej"), () => HostActions.Save(db => HostsTree.MoveGroup(db, path, 1)), i < n - 1 ? null : L.T("już ostatnia"));
        }
        cm.Items.Add(new Separator());
        Add(L.T("Usuń grupę…"), () =>
        {
            int hosts = HostsTree.HostCount(App.Hosts.Database, path);
            var parent = path.Contains('/') ? path[..path.LastIndexOf('/')] : "";
            var where = parent.Length == 0 ? L.T("poza grupy") : L.T($"do grupy {parent}");
            var text = hosts == 0
                ? L.T($"Usunąć pustą grupę {path}?")
                : hosts == 1
                    ? L.T($"Usunąć grupę {path}?\n1 host przejdzie (razem z podgrupami) {where}. Hosty nie zostaną usunięte.")
                    : L.T($"Usunąć grupę {path}?\n{hosts} hostów przejdzie (razem z podgrupami) {where}. Hosty nie zostaną usunięte.");
            if (OwnerWindow is not { } owner || !Pieces.Confirm(owner, L.T("Usuń grupę"), text, L.T("Usuń"), L.T("Anuluj"))) return;
            HostActions.Save(db => HostsTree.DeleteGroup(db, path));
        });
        cm.IsOpen = true;
    }

    /// <summary>Nowa pusta grupa (albo podgrupa <paramref name="parent"/>); hosty trafiają do niej przeciąganiem albo w oknie hosta.</summary>
    async Task<string?> NewGroup(string? parent)
    {
        if (!await Unlocked()) return null;
        var dlg = new InputDialog(parent == null ? L.T("Nowa grupa") : L.T("Nowa podgrupa"),
            parent == null ? L.T("Nazwa grupy (ukośnik = podgrupa, np. Klienci/ACME):") : L.T($"Nazwa podgrupy w {parent}:"), "", ok: L.T("Utwórz"),
            check: text => NameRules.Any(text) ?? (HostsTree.AllGroups(App.Hosts.Database).Contains(In(text), StringComparer.OrdinalIgnoreCase) ? L.F("Grupa „{0}” już tu jest. Wpisz inną nazwę.", In(text)) : null)) { Owner = OwnerWindow };
        if (dlg.ShowDialog() != true) return null;
        var name = HostsTree.NormalizeGroup(dlg.Value);
        if (name.Length == 0) return null;
        var path = In(name);
        string In(string typed) => parent == null ? HostsTree.NormalizeGroup(typed) : parent + "/" + HostsTree.NormalizeGroup(typed);
        bool added = false;
        HostActions.Save(db =>
        {
            added = HostsTree.AddGroup(db, path);
            if (added) db.CollapsedGroups.RemoveAll(g => path.StartsWith(g + "/", StringComparison.Ordinal));
        });
        return added ? path : null;
    }

    void ShowHostsMenu(FrameworkElement anchor)
    {
        var cm = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.MousePoint };
        void Add(string header, Action action)
        {
            var mi = new MenuItem { Header = header };
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }
        // Baza hostów na górze i pogrubiona: hasło główne i kopie zapasowe nie mogą umknąć.
        Add(HostsVaultUi.MenuHeader, () => HostsVaultUi.Show(OwnerWindow));
        ((MenuItem)cm.Items[^1]).FontWeight = FontWeights.SemiBold; // układ: menu jeszcze zamknięte
        cm.Items.Add(new Separator());
        Add(L.T("Nowy host…"), () => NewHost(null));
        Add(L.T("Nowa grupa…"), () => _ = NewGroup(null));
        cm.Items.Add(new Separator());
        Add(L.T("Importuj z ~/.ssh/config…"), () => ImportHosts("~/.ssh/config", () => HostImport.FromSshConfig(mustRead: true)));
        Add(L.T("Importuj z PuTTY…"), () => ImportHosts("PuTTY", () => HostImport.FromPuttySessions(HostActions.PuttySessions())));
        cm.Items.Add(new Separator());
        Add(L.T("Klucze SSH…"), () => ShowSshKeys(null));
        Add(L.T("Programy połączeń…"), () => HostLaunch.ShowSettings(OwnerWindow));
        cm.IsOpen = true;
    }

    /// <summary>Zaszyfrowana baza: najpierw hasło główne. False = zablokowana dalej (anulowano).</summary>
    async Task<bool> Unlocked() => !App.Hosts.IsLocked || await HostsVaultUi.EnsureUnlockedAsync(OwnerWindow);

    async void NewHost(string? group)
    {
        if (!await Unlocked()) return;
        var h = new HostEntry { Group = group ?? "" };
        h.Methods.Add(new HostMethod { Kind = HostMethodKind.Files, Connection = new RemoteConnection { Auth = RemoteConnection.DefaultAuth(RemoteProtocol.Sftp) } });
        h.Methods.Add(new HostMethod { Kind = HostMethodKind.Ssh });
        var dlg = new HostDialog(h, isNew: true, HostsTree.AllGroups(App.Hosts.Database)) { Owner = OwnerWindow };
        if (dlg.ShowDialog() != true) return;
        var result = dlg.Result;
        _cfg.SidebarHostsExpanded = true;
        if (!HostActions.Save(db =>
            {
                db.Hosts.Add(result);
                db.CollapsedGroups.RemoveAll(g => result.Group == g || result.Group.StartsWith(g + "/", StringComparison.Ordinal));
            })) return;
        ConfigChanged?.Invoke();
        // Od razu łączy tylko to, co otwiera kliknięcie hosta (★): wybrany WebDAV to nie SFTP na porcie 22.
        if (HostEdit.DefaultMethod(result) is { Kind: HostMethodKind.Files, Connection: { } c }) _ = OpenRemote(c, newWorkspace: false);
    }

    async void EditHost(HostEntry h, HostMethod? select = null)
    {
        if (!await Unlocked()) return;
        var dlg = new HostDialog(h, isNew: false, HostsTree.AllGroups(App.Hosts.Database), select?.Id) { Owner = OwnerWindow };
        if (dlg.ShowDialog() != true) return;
        var result = dlg.Result;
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

    void DeleteHost(HostEntry h)
    {
        if (OwnerWindow is not { } owner || !Pieces.Confirm(owner, L.T("Usuń host"),
                L.T($"Usunąć host {h.DisplayName}?\nZapamiętane hasła jego połączeń plikowych też zostaną usunięte."), L.T("Usuń host"), L.T("Anuluj"), danger: true)) return;
        var files = HostEdit.FileMethods(h).Select(x => x.Connection).ToList();
        if (!HostActions.Save(db => db.Hosts.RemoveAll(x => x.Id == h.Id))) return;
        var remaining = App.Hosts.Connections;
        foreach (var c in files)
        {
            Remote.Disconnect(c);
            // Ten sam wpis magazynu może mieć inny host (np. duplikat) - wtedy zostaje.
            if (!remaining.Any(r => r.CredentialTarget == c.CredentialTarget))
            {
                try { Remote.Secrets?.Delete(c.CredentialTarget); }
                catch { }
            }
        }
    }

    async void ImportHosts(string source, Func<List<HostImportItem>> read)
    {
        if (!await Unlocked()) return;
        List<HostImportItem> items;
        try { items = read(); }
        catch (Exception ex)
        {
            Problem(this, L.T("Import hostów"), L.T($"Nie udało się odczytać {source}:\n{ex.Message}") + "\n\n" + L.T("Sprawdź, czy ten plik istnieje i czy możesz go otworzyć, a potem spróbuj ponownie."),
                L.T("Spróbuj ponownie"), () => ImportHosts(source, read));
            return;
        }
        if (items.Count == 0)
        {
            MessageBox.Show(OwnerWindow!, L.T($"Nie znaleziono hostów do importu ({source})."), L.T("Import hostów"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var dlg = new HostImportDialog(source, items, App.Hosts.Database) { Owner = OwnerWindow };
        if (dlg.ShowDialog() != true || dlg.Selected.Count == 0) return;
        var incoming = new HostsDatabase { Hosts = dlg.Selected };
        if (dlg.Policy == DuplicatePolicy.Replace)
            foreach (var old in HostsBundle.Duplicates(new HostsDatabase { Hosts = App.Hosts.Database.Hosts.ToList() }, incoming))
                foreach (var t in App.Hosts.Database.Hosts.Where(t => t.Address.Equals(old.Address, StringComparison.OrdinalIgnoreCase)))
                    foreach (var (_, c) in HostEdit.FileMethods(t)) Remote.Disconnect(c);
        MergeResult? r = null;
        _cfg.SidebarHostsExpanded = true;
        if (!HostActions.Save(db =>
            {
                r = HostsBundle.Merge(db, incoming, dlg.Policy);
                db.CollapsedGroups.RemoveAll(g => g == HostImport.ImportGroup);
            })) return;
        ConfigChanged?.Invoke();
        if (r != null) App.Ops.Status(L.T($"Import hostów: dodano {r.Added}, zastąpiono {r.Replaced}, pominięto {r.Skipped}"));
    }

    // ---------------------------------------------------------- pliki (SFTP / FTP / FTPS) i klucze

    /// <summary>Okno kluczy SSH; z menu hosta ten host jest od razu zaznaczony w oknie instalacji klucza.</summary>
    void ShowSshKeys(string? hostId)
    {
        new SshKeysDialog(hostId, pick: false) { Owner = OwnerWindow }.ShowDialog();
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
            if (OwnerWindow is not { } owner || !Pieces.Confirm(owner, "Explorer3000", L.T($"Nie udało się połączyć z {c.DisplayName}:\n{m.Question}"),
                    L.T($"Zmień na {s.Name} i połącz"), L.T("Anuluj"))) return;
            RemoteProbe.Apply(c, s);
            await OpenRemote(c, newWorkspace);
        }
        catch (Exception ex)
        {
            App.Ops.Status("");
            Problem(this, L.T("Połącz z serwerem"), L.T($"Nie udało się połączyć z {c.DisplayName}:\n{ex.Message}") + "\n\n" + L.T("Sprawdź sieć i czy serwer działa, a potem spróbuj ponownie. Adres i hasło zmienisz w menu hosta → Edytuj…"),
                L.T("Spróbuj ponownie"), () => _ = OpenRemote(c, newWorkspace));
        }
    }
}
