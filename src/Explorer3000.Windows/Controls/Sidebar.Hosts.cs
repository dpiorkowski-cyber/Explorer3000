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
        if (tree.Total == 0)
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
        foreach (var m in h.Methods) lines.Add("• " + m.DisplayName + " - " + HostEdit.Describe(h, m));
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
        return row;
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
        foreach (var m in h.Methods)
        {
            bool can = m.Kind is HostMethodKind.Files or HostMethodKind.Ssh || HostLaunch.CanLaunch(m.Kind);
            Add(m.DisplayName, () => OpenHost(h, m, newWorkspace: false), can);
            if (m.Kind == HostMethodKind.Files && m.Connection != null)
                Add("     … w nowym obszarze", () => OpenHost(h, m, newWorkspace: true));
        }
        if (h.Methods.Count == 0) Add("(brak sposobów połączenia)", () => { }, false);
        cm.Items.Add(new Separator());
        Add("Edytuj…", () => EditHost(h));
        Add("Duplikuj", () => DuplicateHost(h));
        Add("Usuń…", () => DeleteHost(h));
        var sftp = HostEdit.FileMethods(h).Select(x => x.Connection).FirstOrDefault(c => c.Protocol == RemoteProtocol.Sftp);
        if (sftp != null || h.Methods.Any(m => m.Kind == HostMethodKind.Ssh)) Add("Klucze SSH…", () => ShowSshKeys(sftp));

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
        cm.IsOpen = true;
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
        cm.Items.Add(new Separator());
        Add("Importuj z ~/.ssh/config…", () => ImportHosts("~/.ssh/config", () => HostImport.FromSshConfig()));
        Add("Importuj z PuTTY…", () => ImportHosts("PuTTY", () => HostImport.FromPuttySessions(HostActions.PuttySessions())));
        cm.Items.Add(new Separator());
        Add("Klucze SSH…", () => ShowSshKeys(null));
        Add("Baza hostów…", () => HostsVaultUi.Show(OwnerWindow));
        Add("Programy RDP/VNC…", () => HostLaunch.ShowSettings(OwnerWindow));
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

    /// <summary>Okno kluczy SSH; z menu hosta jego połączenie SFTP jest wybrane do instalacji klucza.</summary>
    void ShowSshKeys(RemoteConnection? c)
    {
        new SshKeysDialog(c, pick: false) { Owner = OwnerWindow }.ShowDialog();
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
