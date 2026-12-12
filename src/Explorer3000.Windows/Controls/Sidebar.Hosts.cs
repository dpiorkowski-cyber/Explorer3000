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
        Margin = new Thickness(22, 2, 4, 4), PlaceholderText = "Szukaj hosta…", ClearButtonEnabled = true,
        ToolTip = "Szukaj w nazwie, adresie, użytkowniku, grupie i notatkach (Esc czyści)",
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
        App.Hosts.Changed += () => Dispatcher.InvokeAsync(() =>
        {
            if (!_cfg.SidebarHostsExpanded) return;
            if (App.Hosts.IsLocked != _hostsShownLocked) Rebuild();
            else RebuildHostList();
        });
        // Nowe / zmienione / usunięte własne rodzaje: nazwy sposobów i „brak programu” w podpowiedziach.
        HostLaunch.SettingsChanged += () => Dispatcher.InvokeAsync(() =>
        {
            if (_cfg.SidebarHostsExpanded) RebuildHostList();
        });
    }

    Window? OwnerWindow => Window.GetWindow(this);

    void AddHostsSection()
    {
        bool open = _cfg.SidebarHostsExpanded;
        var header = SectionRow("Hosty", SymbolRegular.Server24, open, v => _cfg.SidebarHostsExpanded = v);
        header.ToolTip = "Zapisane serwery: pliki (SFTP, FTP), terminal SSH, pulpit zdalny…\nPrawy klik: nowy host, import, baza hostów";
        header.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            ShowHostsMenu(header);
        };
        AddHeaderGear(header, () => ShowHostsMenu(header));
        if (!App.Hosts.IsLocked) HostDropTarget(header, kind: HostDrop.Header, path: "");
        _rows.Children.Add(header);
        if (!open) return;

        _hostsShownLocked = App.Hosts.IsLocked;
        if (_hostsShownLocked)
        {
            var locked = MakeRow(1, "Baza zablokowana - kliknij, aby odblokować", null, SymbolRegular.LockClosed24, null, null,
                tooltip: "Baza hostów jest zaszyfrowana hasłem głównym");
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
        var add = MakeRow(1, "Nowy host…", null, SymbolRegular.Add24, null, null,
            tooltip: "Serwer z plikami (SFTP, FTPS, FTP), terminalem SSH, pulpitem zdalnym…\nPrawy klik na „Hosty”: import z ~/.ssh/config i PuTTY");
        add.Opacity = 0.75;
        add.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            NewHost(null);
        };
        _rows.Children.Add(add);
    }

    /// <summary>Same wiersze grup i hostów (bez nagłówka i pola szukania - nie traci fokusu przy pisaniu).</summary>
    void RebuildHostList()
    {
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
                Text = filtering ? "Brak hostów pasujących do wyszukiwania" : "Brak hostów. Dodaj host albo zaimportuj (prawy klik na „Hosty”).",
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
                    tooltip: $"{g.Path}\n{g.Total} {(g.Total == 1 ? "host" : "hostów")}");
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
            lines.Add((ReferenceEquals(m, def) ? "★ " : "• ") + m.DisplayName + " - " + HostEdit.Describe(h, m) + (ReferenceEquals(m, def) ? " (kliknięcie)" : ""));
        foreach (var (_, c) in HostEdit.FileMethods(h))
        {
            if (c.KeyExchangeSummary is { } kex) lines.Add(kex);
            lines.Add(Remote.IsConnected(c) ? "Połączono" : "Nie połączono");
            break;
        }
        if (h.Notes.Length > 0) lines.Add("\n" + (h.Notes.Length > 300 ? h.Notes[..300] + "…" : h.Notes));
        return string.Join("\n", lines);
    }

    Border HostRow(HostEntry h, int level)
    {
        var row = MakeRow(level, h.DisplayName, null, SymbolRegular.Server24, null, null, tooltip: HostTooltip(h));
        if (HostEdit.FileMethods(h).Select(x => x.Connection).FirstOrDefault() is { } files)
        {
            AddStatusDot(row, files);
            row.MouseEnter += (_, _) => row.ToolTip = HostTooltip(h); // stan sesji na bieżąco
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
        HostDropTarget(row, HostDrop.Host, HostsTree.NormalizeGroup(h.Group));
        return row;
    }

    /// <summary>
    /// Zębatka po prawej stronie nagłówka sekcji: to samo menu co prawy klik (nowy host, grupa, import, baza…),
    /// żeby było widać, że nagłówek ma opcje. Klik w zębatkę nie zwija sekcji.
    /// </summary>
    static void AddHeaderGear(Border header, Action open)
    {
        var gear = new Wpf.Ui.Controls.SymbolIcon
        {
            Symbol = SymbolRegular.Settings24, FontSize = 14, Margin = new Thickness(6, 0, 4, 0),
            VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand,
            ToolTip = "Opcje: nowy host, nowa grupa, import, klucze SSH, baza hostów…",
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

    enum HostDrop { Header, Group, Host }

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
    void HostDropTarget(Border row, HostDrop kind, string path)
    {
        row.AllowDrop = true;
        var basePadding = row.Padding;

        void Mark(int mode) // 0 nic, 1 kreska nad, 2 kreska pod, 3 ramka
        {
            if (mode == 0)
            {
                row.BorderThickness = new Thickness(0);
                row.Padding = basePadding;
                return;
            }
            row.SetResourceReference(Border.BorderBrushProperty, "E3AccentBrush");
            var t = mode switch { 1 => new Thickness(0, 2, 0, 0), 2 => new Thickness(0, 0, 0, 2), _ => new Thickness(1) };
            row.BorderThickness = t;
            row.Padding = new Thickness(Math.Max(0, basePadding.Left - t.Left), Math.Max(0, basePadding.Top - t.Top),
                                        Math.Max(0, basePadding.Right - t.Right), Math.Max(0, basePadding.Bottom - t.Bottom));
        }

        // Co zrobi upuszczenie: opis do etykiety i zmiana bazy; null = tu nie wolno.
        (string Label, int Mark, Action<HostsDatabase> Apply)? Plan(DragEventArgs e)
        {
            if (e.Data.GetData(HostDragFormat) is not string s || s.Length < 3) return null;
            var value = s[2..];
            if (s.StartsWith("h:"))
            {
                var host = App.Hosts.Database.Hosts.FirstOrDefault(x => x.Id == value);
                if (host == null || HostsTree.NormalizeGroup(host.Group).Equals(path, StringComparison.CurrentCultureIgnoreCase)) return null;
                var dest = path;
                return (dest.Length == 0 ? "Bez grupy" : "Do grupy " + dest, 3, db =>
                {
                    if (!HostsTree.MoveHost(db, value, dest)) return;
                    db.CollapsedGroups.RemoveAll(g => dest == g || dest.StartsWith(g + "/", StringComparison.Ordinal)); // widać, gdzie trafił
                });
            }
            if (!s.StartsWith("g:")) return null;
            if (kind == HostDrop.Header)
            {
                if (!value.Contains('/') && HostsTree.SiblingPosition(App.Hosts.Database, value) is var (i, n) && i == n - 1) return null;
                return ("Na najwyższy poziom", 3, db => HostsTree.MoveGroupToTop(db, value));
            }
            if (kind != HostDrop.Group || !HostsTree.CanPlaceGroup(value, path)) return null;
            // Górne 30% wiersza = przed, dolne 30% = za, środek = do środka (podgrupa).
            double y = e.GetPosition(row).Y, height = Math.Max(1, row.ActualHeight);
            if (y > height * 0.3 && y < height * 0.7)
                return HostsTree.CanPlaceGroupInto(value, path)
                    ? ("Do grupy " + path, 3, db => HostsTree.PlaceGroupInto(db, value, path))
                    : null;
            bool after = y >= height * 0.7;
            var parent = path.Contains('/') ? path[..path.LastIndexOf('/')] : "";
            var valueParent = value.Contains('/') ? value[..value.LastIndexOf('/')] : "";
            var label = (after ? "Za " : "Przed ") + path[(path.LastIndexOf('/') + 1)..]
                        + (parent.Equals(valueParent, StringComparison.CurrentCultureIgnoreCase) ? "" : parent.Length == 0 ? " (najwyższy poziom)" : $" (w grupie {parent})");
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
            default:
                _ = HostLaunch.LaunchAsync(OwnerWindow, h, m);
                break;
        }
    }

    void ShowHostMenu(Border row, HostEntry h)
    {
        var cm = new ContextMenu { PlacementTarget = row, Placement = PlacementMode.MousePoint };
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
            if (missing != null) ((MenuItem)cm.Items[^1]).Opacity = 0.6;
            if (ReferenceEquals(m, def)) ((MenuItem)cm.Items[^1]).FontWeight = FontWeights.SemiBold;
            if (m.Kind == HostMethodKind.Files && m.Connection != null)
                Add("     … w nowym obszarze", () => OpenHost(h, m, newWorkspace: true));
        }
        if (h.Methods.Count == 0) Add("(brak sposobów połączenia)", () => { }, false);
        if (h.Methods.Count > 1)
        {
            // Kliknięcie hosta: wybór bez otwierania okna edycji.
            var sub = new MenuItem { Header = "Kliknięcie otwiera" };
            var auto = new MenuItem { Header = "Automatycznie (pliki, potem terminal SSH)", IsCheckable = true, IsChecked = !h.Methods.Any(x => x.IsDefault) };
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
        Add("Edytuj…", () => EditHost(h));
        Add("Duplikuj", () => DuplicateHost(h));
        Add("Usuń…", () => DeleteHost(h));
        if (SshKeyTarget.For(h) != null) Add("Klucze SSH…", () => ShowSshKeys(h.Id));
        // Terminal SSH: klucz serwera zapamiętany przy instalacji klucza (jednorazowe SFTP na porcie SSH).
        foreach (var m in h.Methods.Where(m => m.Kind == HostMethodKind.Ssh && m.HostKeySha256 != null))
            Add("Zapomnij klucz serwera (terminal SSH)…", () =>
            {
                if (MessageBox.Show(OwnerWindow!,
                        $"Zapomnieć klucz serwera {h.Address}:{h.PortFor(m)} zapamiętany przy instalacji klucza SSH?\n{m.HostKeySha256}\n\n" +
                        "Przy następnej instalacji trzeba będzie ponownie sprawdzić odcisk. Systemowy known_hosts (terminal) się nie zmienia.",
                        "Klucz serwera", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
                HostActions.Save(db =>
                {
                    if (db.Hosts.FirstOrDefault(x => x.Id == h.Id)?.Methods.FirstOrDefault(x => x.Id == m.Id) is not { } sm) return;
                    sm.HostKeyAlgorithm = null;
                    sm.HostKeySha256 = null;
                });
            });

        // RDP: hasło w magazynie programu i poświadczenie TERMSRV/<host> dla mstsc.
        var rdps = h.Methods.Where(m => m.Kind == HostMethodKind.Rdp).ToList();
        if (rdps.Count > 0) cm.Items.Add(new Separator());
        foreach (var m in rdps)
        {
            Add("Zapomnij hasło RDP" + (rdps.Count > 1 ? $" ({m.DisplayName})" : ""), () =>
            {
                HostLaunch.ForgetRdpPassword(h, m);
                App.Ops.Status($"Usunięto hasło RDP dla {h.DisplayName}");
            });
        }
        var files = HostEdit.FileMethods(h).ToList();
        foreach (var (m, c) in files)
        {
            var suffix = files.Count > 1 ? $" ({m.DisplayName})" : "";
            cm.Items.Add(new Separator());
            Add("Rozłącz" + suffix, () =>
            {
                Remote.Disconnect(c);
                App.Ops.Status($"Rozłączono {c.DisplayName}");
            }, Remote.IsConnected(c));
            bool hasSecret = false;
            try { hasSecret = Remote.Secrets?.Get(c.CredentialTarget) != null; }
            catch { }
            if (c.Auth != RemoteAuth.Anonymous)
                Add((c.Auth == RemoteAuth.Key ? "Zapomnij hasło do klucza" : "Zapomnij hasło") + suffix, () =>
                {
                    Remote.Secrets?.Delete(c.CredentialTarget);
                    App.Ops.Status("Usunięto hasło z Menedżera poświadczeń");
                }, hasSecret);
            if (c.Protocol == RemoteProtocol.Sftp) Add("Zapomnij klucz serwera…" + suffix, () =>
            {
                if (MessageBox.Show(OwnerWindow!,
                        $"Zapomnieć zaufany klucz serwera {c.Host}?\n{c.HostKeySha256}\n\nPrzy następnym połączeniu trzeba będzie ponownie sprawdzić odcisk. " +
                        "Rób to tylko, gdy wiesz, że serwer zmienił klucz (np. po reinstalacji).",
                        "Klucz serwera", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
                Remote.Disconnect(c);
                HostActions.Save(_ =>
                {
                    c.HostKeyAlgorithm = null;
                    c.HostKeySha256 = null;
                });
            }, c.HostKeySha256 != null);
            if (c.Protocol == RemoteProtocol.Ftps) Add("Zapomnij certyfikat serwera…" + suffix, () =>
            {
                if (MessageBox.Show(OwnerWindow!,
                        $"Zapomnieć zaufany certyfikat serwera {c.Host}?\n{c.CertificateSha256}\n\nPrzy następnym połączeniu trzeba będzie ponownie sprawdzić odcisk. " +
                        "Rób to tylko, gdy wiesz, że serwer dostał nowy certyfikat.",
                        "Certyfikat serwera", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
                Remote.Disconnect(c);
                HostActions.Save(_ => c.CertificateSha256 = null);
            }, c.CertificateSha256 != null);
        }
        cm.IsOpen = true;
    }

    void ShowGroupMenu(Border row, string path)
    {
        var cm = new ContextMenu { PlacementTarget = row, Placement = PlacementMode.MousePoint };
        void Add(string header, Action action, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }
        Add("Nowy host w tej grupie…", () => NewHost(path));
        Add("Nowa podgrupa…", () => NewGroup(path));
        Add("Zmień nazwę grupy…", () =>
        {
            var dlg = new InputDialog("Grupa", "Nazwa grupy (ukośnik = podgrupa, np. Klienci/ACME):", path) { Owner = OwnerWindow };
            if (dlg.ShowDialog() != true) return;
            var name = HostsTree.NormalizeGroup(dlg.Value);
            if (name.Length == 0 || name == path) return;
            HostActions.Save(db => HostsTree.RenameGroup(db, path, name));
        });
        var (i, n) = HostsTree.SiblingPosition(App.Hosts.Database, path);
        if (n > 1)
        {
            cm.Items.Add(new Separator());
            Add("Przesuń wyżej", () => HostActions.Save(db => HostsTree.MoveGroup(db, path, -1)), i > 0);
            Add("Przesuń niżej", () => HostActions.Save(db => HostsTree.MoveGroup(db, path, 1)), i < n - 1);
        }
        cm.Items.Add(new Separator());
        Add("Usuń grupę…", () =>
        {
            int hosts = HostsTree.HostCount(App.Hosts.Database, path);
            var parent = path.Contains('/') ? path[..path.LastIndexOf('/')] : "";
            var where = parent.Length == 0 ? "poza grupy" : $"do grupy {parent}";
            var text = hosts == 0
                ? $"Usunąć pustą grupę {path}?"
                : $"Usunąć grupę {path}?\n{hosts} {(hosts == 1 ? "host przejdzie" : "hostów przejdzie")} (razem z podgrupami) {where}. Hosty nie zostaną usunięte.";
            if (MessageBox.Show(OwnerWindow!, text, "Usuń grupę", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            HostActions.Save(db => HostsTree.DeleteGroup(db, path));
        });
        cm.IsOpen = true;
    }

    /// <summary>Nowa pusta grupa (albo podgrupa <paramref name="parent"/>); hosty trafiają do niej przeciąganiem albo w oknie hosta.</summary>
    async void NewGroup(string? parent)
    {
        if (!await Unlocked()) return;
        var dlg = new InputDialog(parent == null ? "Nowa grupa" : "Nowa podgrupa",
            parent == null ? "Nazwa grupy (ukośnik = podgrupa, np. Klienci/ACME):" : $"Nazwa podgrupy w {parent}:", "") { Owner = OwnerWindow };
        if (dlg.ShowDialog() != true) return;
        var name = HostsTree.NormalizeGroup(dlg.Value);
        if (name.Length == 0) return;
        var path = parent == null ? name : parent + "/" + name;
        bool added = false;
        HostActions.Save(db =>
        {
            added = HostsTree.AddGroup(db, path);
            if (added) db.CollapsedGroups.RemoveAll(g => path.StartsWith(g + "/", StringComparison.Ordinal));
        });
        if (!added) MessageBox.Show(OwnerWindow!, $"Grupa {path} już istnieje.", "Nowa grupa", MessageBoxButton.OK, MessageBoxImage.Information);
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
        Add("Nowy host…", () => NewHost(null));
        Add("Nowa grupa…", () => NewGroup(null));
        cm.Items.Add(new Separator());
        Add("Importuj z ~/.ssh/config…", () => ImportHosts("~/.ssh/config", () => HostImport.FromSshConfig()));
        Add("Importuj z PuTTY…", () => ImportHosts("PuTTY", () => HostImport.FromPuttySessions(HostActions.PuttySessions())));
        cm.Items.Add(new Separator());
        Add("Klucze SSH…", () => ShowSshKeys(null));
        Add("Baza hostów…", () => HostsVaultUi.Show(OwnerWindow));
        Add("Programy połączeń…", () => HostLaunch.ShowSettings(OwnerWindow));
        cm.IsOpen = true;
    }

    /// <summary>Zaszyfrowana baza: najpierw hasło główne. False = zablokowana dalej (anulowano).</summary>
    async Task<bool> Unlocked() => !App.Hosts.IsLocked || await HostsVaultUi.EnsureUnlockedAsync(OwnerWindow);

    async void NewHost(string? group)
    {
        if (!await Unlocked()) return;
        var h = new HostEntry { Group = group ?? "" };
        h.Methods.Add(new HostMethod { Kind = HostMethodKind.Files, Connection = new RemoteConnection() });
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
        if (HostEdit.FileMethods(result).Select(x => x.Connection).FirstOrDefault() is { } c) _ = OpenRemote(c, newWorkspace: false);
    }

    async void EditHost(HostEntry h)
    {
        if (!await Unlocked()) return;
        var dlg = new HostDialog(h, isNew: false, HostsTree.AllGroups(App.Hosts.Database)) { Owner = OwnerWindow };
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
        if (MessageBox.Show(OwnerWindow!, $"Usunąć host {h.DisplayName}?\nZapamiętane hasła jego połączeń plikowych też zostaną usunięte.",
                "Usuń host", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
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
            App.Ops.Warn($"Nie udało się odczytać {source}:\n{ex.Message}");
            return;
        }
        if (items.Count == 0)
        {
            MessageBox.Show(OwnerWindow!, $"Nie znaleziono hostów do importu ({source}).", "Import hostów", MessageBoxButton.OK, MessageBoxImage.Information);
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
        if (r != null) App.Ops.Status($"Import hostów: dodano {r.Added}, zastąpiono {r.Replaced}, pominięto {r.Skipped}");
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
}
