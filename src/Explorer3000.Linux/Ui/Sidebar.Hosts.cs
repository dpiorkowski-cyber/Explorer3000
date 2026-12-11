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
        Margin = new Thickness(22, 2, 4, 4), PlaceholderText = "Szukaj hosta…",
    };
    readonly StackPanel _hostList = new();
    bool _hostsShownLocked;

    static readonly Geometry HostGeo = Geometry.Parse("M2,2 L14,2 L14,6.5 L2,6.5 Z M2,8.5 L14,8.5 L14,13 L2,13 Z");
    static readonly Geometry LockGeo = Geometry.Parse("M4,7 L4,5 C4,2.5 5.8,1 8,1 C10.2,1 12,2.5 12,5 L12,7 L13,7 L13,15 L3,15 L3,7 Z M6,7 L10,7 L10,5 C10,3.8 9.1,3 8,3 C6.9,3 6,3.8 6,5 Z");

    void InitHosts()
    {
        ToolTip.SetTip(_hostSearch, "Szukaj w nazwie, adresie, użytkowniku, grupie i notatkach (Esc czyści)");
        _hostSearch.TextChanged += (_, _) => RebuildHostList();
        _hostSearch.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            _hostSearch.Text = "";
        };
        App.Hosts.Changed += () => Dispatcher.UIThread.Post(() =>
        {
            if (!_cfg.SidebarHostsExpanded) return;
            if (App.Hosts.IsLocked != _hostsShownLocked) Rebuild();
            else RebuildHostList();
        });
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
        var header = MakeRow(0, "Hosty", Look.Icon(HostGeo, Look.Muted), open, Toggle,
            "Zapisane serwery: pliki (SFTP, FTP), terminal SSH, pulpit zdalny…\nPrawy klik: nowy host, import, baza hostów");
        OnLeft(header, () => Toggle(!open));
        OnRight(header, () => ShowHostsMenu(header));
        _rows.Children.Add(header);
        if (!open) return;

        _hostsShownLocked = App.Hosts.IsLocked;
        if (_hostsShownLocked)
        {
            var locked = MakeRow(1, "Baza zablokowana - kliknij, aby odblokować", Look.Icon(LockGeo, Look.Muted), null, null,
                "Baza hostów jest zaszyfrowana hasłem głównym");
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
        var add = MakeRow(1, "Nowy host…", Look.Icon(Look.PinGeo, Look.Muted), null, null,
            "Serwer z plikami (SFTP, FTPS, FTP), terminalem SSH, pulpitem zdalnym…\nPrawy klik na „Hosty”: import z ~/.ssh/config i Remminy");
        add.Opacity = 0.75;
        OnLeft(add, () => NewHost(null));
        _rows.Children.Add(add);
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
        if (tree.Total == 0)
        {
            if (!filtering && db.Hosts.Count > 0) return;
            var hint = Look.Text(filtering ? "Brak hostów pasujących do wyszukiwania" : "Brak hostów. Dodaj host albo zaimportuj (prawy klik na „Hosty”).", 11, muted: true);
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
                    $"{g.Path}\n{g.Total} {(g.Total == 1 ? "host" : "hostów")}");
                OnLeft(row, () =>
                {
                    if (!filtering) SetGroupCollapsed(g.Path, !collapsed);
                });
                OnRight(row, () => ShowGroupMenu(row, g.Path));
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
        var row = MakeRow(level, h.DisplayName, Look.Icon(HostGeo, Look.Accent), null, null, HostTooltip(h));
        if (HostEdit.FileMethods(h).Select(x => x.Connection).FirstOrDefault() is { } files)
        {
            AddStatusDot(row, files);
            row.PointerEntered += (_, _) => ToolTip.SetTip(row, HostTooltip(h)); // stan sesji na bieżąco
        }
        Look.OnClick(row, () => OpenHost(h, HostEdit.DefaultMethod(h), newWorkspace: false));
        OnRight(row, () => ShowHostMenu(row, h));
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

        // RDP (xfreerdp): hasło zapamiętane w pęku kluczy pod celem metody. Remmina trzyma swoje hasła sama.
        var rdps = h.Methods.Where(m => m.Kind == HostMethodKind.Rdp).ToList();
        foreach (var m in rdps)
        {
            var target = h.SecretTarget(m);
            Add("Zapomnij hasło RDP" + (rdps.Count > 1 ? $" ({m.DisplayName})" : ""), () =>
            {
                _ = Task.Run(() => { try { Remote.Secrets?.Delete(target); } catch { } });
                App.Ops.Status($"Usunięto hasło RDP dla {h.DisplayName}");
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
            Add("Rozłącz" + suffix, () =>
            {
                Remote.Disconnect(c);
                App.Ops.Status($"Rozłączono {c.DisplayName}");
            }, Remote.IsConnected(c));
            if (c.Auth != RemoteAuth.Anonymous)
                Add((c.Auth == RemoteAuth.Key ? "Zapomnij hasło do klucza" : "Zapomnij hasło") + suffix, () =>
                {
                    try { Remote.Secrets?.Delete(c.CredentialTarget); } catch { }
                    App.Ops.Status("Usunięto zapamiętane hasło");
                }, withSecret.Contains(c.CredentialTarget));
            if (c.Protocol == RemoteProtocol.Sftp) Add("Zapomnij klucz serwera…" + suffix, async () =>
            {
                if (!await Dialogs.Confirm(owner, "Klucz serwera",
                        $"Zapomnieć zaufany klucz serwera {c.Host}?\n{c.HostKeySha256}\n\nPrzy następnym połączeniu trzeba będzie ponownie sprawdzić odcisk. " +
                        "Rób to tylko, gdy wiesz, że serwer zmienił klucz (np. po reinstalacji).", "Zapomnij", "Anuluj")) return;
                Remote.Disconnect(c);
                HostActions.Save(_ =>
                {
                    c.HostKeyAlgorithm = null;
                    c.HostKeySha256 = null;
                });
            }, c.HostKeySha256 != null);
            if (c.Protocol == RemoteProtocol.Ftps) Add("Zapomnij certyfikat serwera…" + suffix, async () =>
            {
                if (!await Dialogs.Confirm(owner, "Certyfikat serwera",
                        $"Zapomnieć zaufany certyfikat serwera {c.Host}?\n{c.CertificateSha256}\n\nPrzy następnym połączeniu trzeba będzie ponownie sprawdzić odcisk. " +
                        "Rób to tylko, gdy wiesz, że serwer dostał nowy certyfikat.", "Zapomnij", "Anuluj")) return;
                Remote.Disconnect(c);
                HostActions.Save(_ => c.CertificateSha256 = null);
            }, c.CertificateSha256 != null);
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
        Add("Nowy host w tej grupie…", () => NewHost(path));
        Add("Zmień nazwę grupy…", async () =>
        {
            if (OwnerWindow is not { } owner) return;
            var name = HostsTree.NormalizeGroup(await Dialogs.Input(owner, "Grupa", "Nazwa grupy (ukośnik = podgrupa, np. Klienci/ACME):", path));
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
        cm.Open(row);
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
        Add("Nowy host…", () => NewHost(null));
        cm.Items.Add(new Separator());
        Add("Importuj z ~/.ssh/config…", () => ImportHosts("~/.ssh/config", () => HostImport.FromSshConfig()));
        Add("Importuj z Remminy…", () => ImportHosts("Remmina", () => HostImport.FromRemmina()));
        cm.Items.Add(new Separator());
        Add("Klucze SSH…", () => ShowSshKeys(null));
        Add("Baza hostów…", () => _ = HostsVaultUi.ShowAsync(OwnerWindow));
        Add("Programy RDP/VNC…", () => _ = HostLaunch.ShowSettingsAsync(OwnerWindow));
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
        if (!await Dialogs.Confirm(owner, "Usuń host", $"Usunąć host {h.DisplayName}?\nZapamiętane hasła jego połączeń plikowych też zostaną usunięte.", "Usuń", "Anuluj")) return;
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
            App.Ops.Warn($"Nie udało się odczytać {source}:\n{ex.Message}");
            return;
        }
        if (items.Count == 0)
        {
            await Dialogs.Info(owner, "Import hostów", $"Nie znaleziono hostów do importu ({source}).");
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
        if (r != null) App.Ops.Status($"Import hostów: dodano {r.Added}, zastąpiono {r.Replaced}, pominięto {r.Skipped}");
    }

    // ---------------------------------------------------------- pliki (SFTP / FTP / FTPS) i klucze

    /// <summary>Okno kluczy SSH; z menu hosta jego połączenie SFTP jest wybrane do instalacji klucza.</summary>
    async void ShowSshKeys(RemoteConnection? c)
    {
        if (OwnerWindow is not { } owner) return;
        await new SshKeysWindow(c, pick: false).ShowDialog<bool>(owner);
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
