using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Explorer3000.Linux.Services;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Okna sekcji „Hosty”: host (nazwa, adres, grupa, użytkownik, klucz, notatki, sposoby połączenia),
/// jeden sposób połączenia i podgląd importu. Haseł tu nie ma.
/// </summary>
public static class HostDialogs
{
    static async Task<string?> PickFile(Window w, string title, string? startDir)
    {
        var storage = w.StorageProvider;
        var opts = new FilePickerOpenOptions { Title = title };
        if (startDir != null && Directory.Exists(startDir)) opts.SuggestedStartLocation = await storage.TryGetFolderFromPathAsync(startDir);
        var files = await storage.OpenAsync(opts);
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    /// <summary>
    /// Baza mogła się zablokować przy otwartym oknie (bezczynność, blokada ekranu, uśpienie): przed zapisem hasło główne.
    /// Anulowane = okno zostaje otwarte z wpisanymi danymi, zamiast je zamknąć i zgubić przy zapisie.
    /// </summary>
    static Task<bool> UnlockedForSave(Window w) => HostsVaultUi.EnsureUnlockedAsync(w);

    /// <summary>Pyta i zapomina zapamiętane hasło sposobu. True = zapomniane.</summary>
    static async Task<bool> AskForget(Window w, HostEntry h, HostMethod m)
    {
        if (!await Dialogs.Confirm(w, L.T("Zapomnij hasło"), L.T($"Zapomnieć hasło sposobu „{m.DisplayName}”? Przy następnym połączeniu trzeba będzie je wpisać."),
                L.T("Zapomnij"), L.T("Anuluj"))) return false;
        HostActions.ForgetPassword(h, m);
        return true;
    }

    // =====================================================================
    // Host
    // =====================================================================

    static readonly (HostMethodKind Kind, RemoteProtocol Protocol, string Label)[] AddKinds =
    [
        (HostMethodKind.Ssh, RemoteProtocol.Sftp, L.T("Terminal SSH")),
        (HostMethodKind.Files, RemoteProtocol.Sftp, L.T("Pliki (SFTP)")),
        (HostMethodKind.Files, RemoteProtocol.Ftps, L.T("Pliki (FTPS)")),
        (HostMethodKind.Files, RemoteProtocol.Ftp, L.T("Pliki (FTP)")),
        (HostMethodKind.Files, RemoteProtocol.WebDav, L.T("Pliki (WebDAV)")),
        (HostMethodKind.Smb, RemoteProtocol.Sftp, L.T("Udział sieciowy (SMB)")),
        (HostMethodKind.Rdp, RemoteProtocol.Sftp, L.T("Pulpit zdalny (RDP)")),
        (HostMethodKind.Vnc, RemoteProtocol.Sftp, "VNC"),
        (HostMethodKind.Web, RemoteProtocol.Sftp, L.T("Strona WWW")),
        (HostMethodKind.Custom, RemoteProtocol.Sftp, L.T("Własny program")),
    ];

    /// <summary>
    /// Okno hosta → „Klucze serwerów…”: zaufane klucze SSH i certyfikaty FTPS z przyciskiem „Zapomnij”.
    /// Zmienia edytowaną kopię hosta - do bazy trafia po „Zapisz” w oknie hosta.
    /// </summary>
    static async Task ServerKeys(Window owner, HostEntry h)
    {
        var w = new DialogWindow(L.T("Klucze serwerów"), 720);
        w.Body.Children.Add(Look.Text(L.T("Odciski zapamiętane przy pierwszym połączeniu. Zapomnij wpis tylko wtedy, gdy wiesz, że serwer zmienił klucz albo certyfikat (np. po reinstalacji) - przy następnym połączeniu znowu zobaczysz odcisk do sprawdzenia."), 12, muted: true));
        w.Body.Children.Add(Look.Text(L.T("Explorer3000 (pliki SFTP/FTPS, instalacja kluczy)"), 14, bold: true));
        w.Body.Children.Add(Look.Text(L.T("Zmiany wchodzą po „Zapisz” w oknie hosta."), 12, muted: true));
        var own = Pieces.Rows(200);
        var none = Pieces.Empty(L.T("Brak zapamiętanych kluczy i certyfikatów."));
        var ownArea = new Variants(own, none);
        w.Body.Children.Add(Look.Framed(ownArea));

        Grid Row(string where, string what, string fingerprint, Func<Task> forget)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 2) };
            var text = new StackPanel { Spacing = 2 };
            text.Children.Add(Pieces.Line(where, 13, bold: true));
            var kind = Pieces.Line(what, 12);
            GridCells.ColoredInList(kind, Look.Muted);
            text.Children.Add(kind);
            text.Children.Add(Pieces.Fingerprint(fingerprint));
            grid.Children.Add(text);
            var b = Look.Button(L.T("Zapomnij"), async () => await forget());
            b.Margin = new Thickness(10, 0, 0, 0);
            Grid.SetColumn(b, 1);
            grid.Children.Add(b);
            return grid;
        }

        Button forgetAll = null!;
        void Fill()
        {
            var keys = HostEdit.TrustedServerKeys(h);
            own.ItemsSource = keys.Select(k => Row(k.Where, k.What, k.Fingerprint, async () =>
            {
                if (!await Dialogs.Confirm(w, L.T("Klucze serwerów"), L.T($"Zapomnieć: {k.What}\n{k.Where}\n{k.Fingerprint}\n\n") +
                        L.T("Przy następnym połączeniu trzeba będzie ponownie sprawdzić odcisk."), L.T("Zapomnij"), L.T("Anuluj"))) return;
                k.Forget();
                Fill();
            })).ToList();
            ownArea.Show(keys.Count == 0 ? none : own);
            Pieces.Enable(forgetAll, keys.Count > 0, L.T("Nie ma czego zapominać: program nie pamięta żadnego klucza ani certyfikatu tego hosta."));
        }
        forgetAll = w.AddButton(L.T("Zapomnij wszystkie w Explorer3000"), async () =>
        {
            var keys = HostEdit.TrustedServerKeys(h);
            if (keys.Count == 0 || !await Dialogs.Confirm(w, L.T("Klucze serwerów"),
                    L.T($"Zapomnieć wszystkie klucze i certyfikaty zapamiętane przez Explorer3000 dla tego hosta ({keys.Count})?"), L.T("Zapomnij"), L.T("Anuluj"))) return;
            foreach (var k in keys) k.Forget();
            Fill();
        });
        Fill();

        // Terminal SSH: systemowe ssh i jego known_hosts (odczyt i usuwanie przez ssh-keygen).
        var sshTargets = h.Methods.Where(m => m.Kind == HostMethodKind.Ssh).GroupBy(m => h.PortFor(m))
            .Select(g => (Methods: string.Join(", ", g.Select(m => m.DisplayName).Distinct()), Port: g.Key)).ToList();
        if (sshTargets.Count > 0)
        {
            var address = h.Address;
            var system = Pieces.Rows(130);
            var note = new Notice(3) { VerticalAlignment = VerticalAlignment.Top };
            var systemArea = new Variants(note, system);
            async Task FillSystem()
            {
                systemArea.Show(note);
                if (Desktop.Which("ssh-keygen") is not { } keygen)
                {
                    Pieces.MissingPackage(note, w, L.T("Brakuje programu ssh-keygen, więc nie da się pokazać kluczy zapamiętanych przez terminal."), SystemPackages.OpenSshClient, () => _ = FillSystem());
                    return;
                }
                note.Info(L.T("Sprawdzanie…"));
                var found = await Task.Run(() => sshTargets.Select(t =>
                {
                    List<(string Type, string Fingerprint)>? keys;
                    try { keys = SshCommand.KnownHostKeys(keygen, address, t.Port); }
                    catch { keys = null; }
                    return (t.Methods, t.Port, Keys: keys);
                }).ToList());
                system.ItemsSource = found.Select(t =>
                {
                    var (methods, port, keys) = (t.Methods, t.Port, t.Keys);
                    var name = SshCommand.KnownHostsName(address, port);
                    var where = $"{methods} · {name}";
                    if (keys == null || keys.Count == 0)
                        return (Control)Look.Text(L.T($"{where}: brak wpisu - przy pierwszym połączeniu ssh zapyta o odcisk."), 13, muted: true);
                    var all = string.Join("\n", keys.Select(k => $"{k.Type} {k.Fingerprint}"));
                    var label = keys.Count == 1 ? L.T($"Klucz serwera ({keys[0].Type})") : L.T($"Klucze serwera ({keys.Count}: {string.Join(", ", keys.Select(k => k.Type))})");
                    return Row(where, label, all, async () =>
                    {
                        if (!await Dialogs.Confirm(w, L.T("Klucze serwerów"), L.T($"Zapomnieć klucze serwera „{name}”, które zna terminal (plik known_hosts)?\n{all}\n\n") +
                                L.T("Działa od razu, także dla ssh poza Explorer3000. Przy następnym połączeniu ssh zapyta o odcisk."), L.T("Usuń"), L.T("Anuluj"))) return;
                        var error = await Task.Run(() => SshCommand.ForgetKnownHost(keygen, address, port));
                        if (error != null) await Dialogs.Info(w, L.T("Klucze serwerów"), L.T($"Nie udało się usunąć wpisu:\n{error}"));
                        else App.Ops.Status(L.T($"Terminal nie pamięta już kluczy serwera {name}"));
                        await FillSystem();
                    });
                }).ToList();
                systemArea.Show(system);
            }
            w.Body.Children.Add(Look.Text(L.T("Terminal SSH (known_hosts systemu)"), 14, bold: true));
            w.Body.Children.Add(Look.Text(L.T("Terminal używa systemowego ssh i pliku ~/.ssh/known_hosts. Zapomnienie działa od razu (ssh-keygen -R, kopia w known_hosts.old)."), 12, muted: true));
            w.Body.Children.Add(Look.Framed(systemArea));
            w.Opened += async (_, _) => await FillSystem();
        }

        w.AddButton(L.T("Zamknij"), () => w.Close(true), primary: true);
        await w.ShowDialog<bool>(owner);
    }

    /// <summary>Nowy albo edytowany host; null = anulowano. Wynik jest kopią (po <see cref="HostEdit.Prepare"/>).</summary>
    public static async Task<HostEntry?> EditHost(Window owner, HostEntry host, bool isNew, IEnumerable<string> groups, string? selectMethodId = null)
    {
        var h = host.Clone();
        var before = isNew ? null : host.Clone();
        var w = new DialogWindow(isNew ? L.T("Nowy host") : "Host", 710);
        var name = new TextBox { Text = h.Name };
        var address = new TextBox { Text = h.Address, PlaceholderText = L.T("nazwa DNS albo IP, bez portu") };
        var group = new AutoCompleteBox { Text = h.Group, ItemsSource = groups.ToList(), FilterMode = AutoCompleteFilterMode.ContainsOrdinal, MinimumPrefixLength = 0, PlaceholderText = L.T("np. Klienci/ACME (ukośnik = podgrupa)") };
        var user = new TextBox { Text = h.User };
        var key = new TextBox { Text = h.KeyPath ?? "", PlaceholderText = L.T("puste = bez klucza") };
        var notes = new TextBox { Text = h.Notes, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 54 };
        var browse = new Button { Content = L.T("Przeglądaj…") };
        var keysButton = new Button { Content = L.T("Klucze…"), Margin = new Thickness(6, 0, 0, 0) };
        ToolTip.SetTip(keysButton, L.T("Klucze SSH: nowy, import, eksport, instalacja na serwerze"));
        var keyButtons = new StackPanel { Orientation = Orientation.Horizontal };
        keyButtons.Children.Add(browse);
        keyButtons.Children.Add(keysButton);
        var grid = Pieces.Form(out var row);
        row(L.T("Nazwa"), name, null);
        row(L.T("Adres"), address, null);
        row(L.T("Grupa"), group, null);
        row(L.T("Użytkownik"), user, null);
        row(L.T("Plik klucza"), key, keyButtons);
        var keyNote = Steady.Lines(Look.Text("", 12), 2);
        row("", keyNote, null);
        var ownKey = new CheckBox { Content = HostKeys.OwnLabel, IsChecked = HostKeys.OwnHere(h) };
        ToolTip.SetTip(ownKey, HostKeys.OwnHint);
        bool sharing = HostKeys.Sharing(App.Config), choseOwn = HostKeys.OwnHere(h);
        Pieces.Enable(ownKey, sharing || choseOwn, HostKeys.NoSharing);
        row("", ownKey, null);
        ownKey.Click += (_, _) =>
        {
            choseOwn = true; // odtąd program sam ptaszka nie przestawia
            CheckKey();
        };
        void CheckKey()
        {
            // Klucz stąd zamiast klucza, którego tu nie ma: na drugim komputerze tamten zwykle działa.
            if (!choseOwn && sharing && before != null) ownKey.IsChecked = HostKeys.ReplacesMissing(Current(), before);
            var missing = HostEdit.MissingKeyNote(key.Text);
            keyNote.Text = missing ?? (ownKey.IsChecked == true ? HostKeys.SharedNote(h, before) : null) ?? L.T("Klucz służy do logowania bez hasła: w terminalu SSH i przy plikach przez SFTP. Nowy zrobisz przyciskiem „Klucze…”.");
            keyNote.Foreground = missing != null ? Look.Warning : Look.Muted;
        }
        key.TextChanged += (_, _) => CheckKey();
        CheckKey();
        row(L.T("Notatki"), notes, null);

        var list = Pieces.Rows(184); // 4 sposoby naraz, przy 5+ przewijanie
        var noMethods = Pieces.Empty(L.T("Nie ma jeszcze żadnego sposobu połączenia. Dodaj pierwszy przyciskiem „Dodaj”."));
        var listArea = new Variants(list, noMethods);
        var needMethod = new List<Button>();
        void Refresh(int select)
        {
            list.ItemsSource = h.Methods.Select(m =>
            {
                // Równe kolumny: nazwa, opis i oznaczenie domyślnego w każdym wierszu w tym samym miejscu.
                var line = new Grid { ColumnDefinitions = new ColumnDefinitions("160,*,180") };
                var title = Pieces.Line(m.DisplayName, 13, bold: true);
                title.Margin = new Thickness(0, 0, 10, 0);
                var what = Pieces.Line(HostEdit.Describe(h, m), 12);
                GridCells.ColoredInList(what, Look.Muted);
                Grid.SetColumn(what, 1);
                line.Children.Add(title);
                line.Children.Add(what);
                if (HostEdit.DefaultBadge(h, m) is { } badge)
                {
                    var star = Pieces.Line(badge, 12);
                    GridCells.ColoredInList(star, m.IsDefault ? Look.AccentText : Look.Muted);
                    star.Margin = new Thickness(8, 0, 0, 0);
                    Grid.SetColumn(star, 2);
                    line.Children.Add(star);
                }
                return line;
            }).ToList();
            if (h.Methods.Count > 0) list.SelectedIndex = Math.Clamp(select, 0, h.Methods.Count - 1);
            listArea.Show(h.Methods.Count > 0 ? list : noMethods);
            UpdateButtons();
        }
        Button up = null!, down = null!;
        void UpdateButtons()
        {
            if (down == null) return; // okno jeszcze się buduje
            var add = L.T("Najpierw dodaj sposób połączenia przyciskiem „Dodaj”.");
            bool any = h.Methods.Count > 0;
            foreach (var b in needMethod) Pieces.Enable(b, any, add);
            Pieces.Enable(up, any && list.SelectedIndex > 0, any ? L.T("Ten sposób jest już pierwszy na liście.") : add);
            Pieces.Enable(down, any && list.SelectedIndex < h.Methods.Count - 1, any ? L.T("Ten sposób jest już ostatni na liście.") : add);
        }
        list.SelectionChanged += (_, _) => UpdateButtons();
        HostEntry Current()
        {
            var c = h.Clone();
            c.Address = (address.Text ?? "").Trim();
            c.User = (user.Text ?? "").Trim();
            c.KeyPath = (key.Text ?? "").Trim() is { Length: > 0 } k ? k : null;
            return c;
        }
        async Task EditSelected()
        {
            int i = list.SelectedIndex;
            if (i < 0 || i >= h.Methods.Count) return;
            if (await EditMethod(w, h.Methods[i], Current(), isNew: false) is { } m)
            {
                h.Methods[i] = m;
                Refresh(i);
                CheckKey();
            }
        }
        list.DoubleTapped += async (_, _) => await EditSelected();

        var add = new Button { Content = L.T("Dodaj ▾") };
        async Task AddMethod(HostMethod m)
        {
            if (await EditMethod(w, m, Current(), isNew: true) is { } added)
            {
                h.Methods.Add(added);
                Refresh(h.Methods.Count - 1);
            }
        }
        add.Click += (_, _) =>
        {
            // Budowane przy każdym otwarciu: własne rodzaje mogły się zmienić w „Programy połączeń”.
            var addMenu = new ContextMenu();
            foreach (var (kind, protocol, label) in AddKinds)
            {
                var mi = new MenuItem { Header = label };
                mi.Click += async (_, _) =>
                {
                    var m = new HostMethod { Kind = kind };
                    if (kind == HostMethodKind.Files)
                        m.Connection = new RemoteConnection
                        {
                            Protocol = protocol, Port = RemoteConnection.DefaultPort(protocol, false),
                            Auth = protocol == RemoteProtocol.Sftp && (key.Text ?? "").Trim().Length > 0 ? RemoteAuth.Key : RemoteConnection.DefaultAuth(protocol),
                        };
                    await AddMethod(m);
                };
                addMenu.Items.Add(mi);
            }
            // Własne rodzaje połączeń (ustawienia tego komputera): sposób trzyma tylko odwołanie.
            addMenu.Items.Add(new Separator());
            var launchers = HostLaunchers.Current?.Launchers ?? new List<HostLauncher>();
            foreach (var l in launchers)
            {
                var mi = new MenuItem { Header = l.Name };
                ToolTip.SetTip(mi, $"{HostLauncher.BaseKindName(l.BaseKind)} · {l.Program} {l.Arguments}");
                mi.Click += async (_, _) =>
                {
                    var m = new HostMethod { Kind = HostMethodKind.Custom };
                    HostLaunchers.Assign(m, l);
                    await AddMethod(m);
                };
                addMenu.Items.Add(mi);
            }
            var manage = new MenuItem { Header = launchers.Count == 0 ? L.T("Własne rodzaje (Remmina, vncviewer…)…") : L.T("Programy połączeń…") };
            manage.Click += async (_, _) =>
            {
                if (await HostLaunch.ShowSettingsAsync(w)) Refresh(list.SelectedIndex);
            };
            addMenu.Items.Add(manage);
            addMenu.Open(add);
        };
        var buttons = new WrapPanel();
        void Btn(Button b, bool method = true)
        {
            b.Margin = new Thickness(0, 0, 6, 6);
            buttons.Children.Add(b);
            if (method) needMethod.Add(b);
        }
        Btn(add, method: false);
        Btn(Look.Button(L.T("Edytuj…"), async () => await EditSelected()));
        Btn(Look.Button(L.T("Usuń"), () =>
        {
            int i = list.SelectedIndex;
            if (i < 0 || i >= h.Methods.Count) return;
            var removed = h.Methods[i];
            h.Methods.RemoveAt(i);
            Refresh(i);
            w.Status.Info(L.T($"Usunięto sposób „{removed.DisplayName}”. Zniknie na stałe po „Zapisz”."), (L.T("Cofnij"), () =>
            {
                h.Methods.Insert(Math.Min(i, h.Methods.Count), removed);
                Refresh(i);
                w.Status.Clear();
            }));
        }));
        void Move(int d)
        {
            int i = list.SelectedIndex, j = i + d;
            if (i < 0 || j < 0 || j >= h.Methods.Count) return;
            (h.Methods[i], h.Methods[j]) = (h.Methods[j], h.Methods[i]);
            Refresh(j);
        }
        Btn(up = Look.Button(L.T("W górę"), () => Move(-1)));
        Btn(down = Look.Button(L.T("W dół"), () => Move(1)));
        var setDefault = Look.Button(L.T("Domyślny"), () =>
        {
            int i = list.SelectedIndex;
            if (i < 0 || i >= h.Methods.Count) return;
            HostEdit.SetDefault(h, h.Methods[i]);
            Refresh(i);
        });
        ToolTip.SetTip(setDefault, L.T("Kliknięcie hosta w pasku otworzy zaznaczony sposób. Ponowne kliknięcie przy domyślnym wraca do wyboru automatycznego."));
        Btn(setDefault);
        var serverKeys = Look.Button(L.T("Klucze serwerów…"), async () =>
        {
            await ServerKeys(w, h);
            Refresh(list.SelectedIndex);
        });
        ToolTip.SetTip(serverKeys, L.T("Zaufane klucze serwerów SSH i certyfikaty FTPS tego hosta: podgląd odcisków i zapominanie (np. po reinstalacji serwera)"));
        Btn(serverKeys, method: false);
        var forget = Look.Button(L.T("Zapomnij hasło"), async () =>
        {
            int i = list.SelectedIndex;
            if (i < 0 || i >= h.Methods.Count) return;
            var m = h.Methods[i];
            if (!await HostActions.CanForgetPasswordAsync(h, m)) w.Status.Info(L.T($"Sposób „{m.DisplayName}” nie ma zapamiętanego hasła."));
            else if (await AskForget(w, h, m)) w.Status.Ok(L.T($"Zapomniano hasło: {m.DisplayName}. Przy następnym połączeniu program zapyta o nie od nowa."));
        });
        ToolTip.SetTip(forget, L.T("Usuwa zapamiętane hasło zaznaczonego sposobu połączenia (pliki: hasło albo hasło klucza, pulpit zdalny: hasło RDP)"));
        Btn(forget);

        browse.Click += async (_, _) =>
        {
            if (await PickFile(w, L.T("Wybierz klucz prywatny"), SshKeys.Folder) is { } p) key.Text = p;
        };
        keysButton.Click += async (_, _) =>
        {
            // Zapisany host jest od razu zaznaczony w oknie instalacji klucza.
            bool saved = !App.Hosts.IsLocked && App.Hosts.Database.Hosts.Any(x => x.Id == h.Id);
            var current = (key.Text ?? "").Trim();
            var keys = new SshKeysWindow(saved ? h.Id : null, pick: true, selectPath: current.Length > 0 ? current : null);
            await keys.ShowDialog<bool>(w);
            if (keys.SelectedKeyPath == null) return;
            key.Text = keys.SelectedKeyPath;
            // Jak w oknie połączenia: wybrany klucz = logowanie kluczem dla plików SFTP.
            HostEdit.PasswordToKey(h, user.Text ?? "");
            Refresh(list.SelectedIndex);
        };

        w.Body.Children.Add(grid);
        var help = new HelpMark(L.T("Co otwiera kliknięcie hosta i gdzie są hasła"), App.Hosts?.IsEncrypted == true
            ? L.T("Kliknięcie hosta w pasku otwiera sposób oznaczony ★. Bez wybranego („automatycznie”) to pliki, a bez nich terminal SSH; inne sposoby są w menu hosta (prawy klik). Hasła podasz przy połączeniu (zapamiętane trafiają do bazy hostów zaszyfrowanej hasłem głównym).")
            : L.T("Kliknięcie hosta w pasku otwiera sposób oznaczony ★. Bez wybranego („automatycznie”) to pliki, a bez nich terminal SSH; inne sposoby są w menu hosta (prawy klik). Hasła podasz przy połączeniu (zapamiętane trafiają do pęku kluczy systemu, nigdy do pliku hostów)."));
        DockPanel.SetDock(help, Dock.Right);
        w.Body.Children.Add(new DockPanel { Children = { help, new TextBlock { Text = L.T("Sposoby połączenia"), FontSize = 13, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Bottom } } });
        w.Body.Children.Add(Look.Framed(listArea));
        w.Body.Children.Add(buttons);
        w.Status.Clear(); // miejsce na wynik i błąd
        Refresh(Math.Max(0, h.Methods.FindIndex(x => x.Id == selectMethodId))); // menu sposobu → „Edytuj host…”: ten sposób zaznaczony
        bool saved = false;
        w.AddButton(L.T("Zapisz"), async () =>
        {
            if (!await UnlockedForSave(w)) return;
            h.Name = name.Text ?? "";
            h.Address = address.Text ?? "";
            h.Group = group.Text ?? "";
            h.User = user.Text ?? "";
            h.KeyPath = key.Text;
            h.Notes = (notes.Text ?? "").Trim();
            HostKeys.SetOwn(h, ownKey.IsChecked == true, before);
            HostEdit.Prepare(h, before);
            // Instalacja klucza z tego okna zapisała w bazie zaufany klucz serwera - „Zapisz” go nie usuwa.
            if (before != null && App.Hosts.Database.Hosts.FirstOrDefault(x => x.Id == h.Id) is { } stored) HostEdit.KeepLearnedTrust(h, before, stored);
            if (HostEdit.Problem(h, before) is { } problem)
            {
                w.Status.Error(problem);
                return;
            }
            saved = true;
            w.Close(true);
        }, primary: true);
        w.AddButton(L.T("Anuluj"), () => w.Close(false));
        w.Opened += (_, _) =>
        {
            if (selectMethodId != null && list.SelectedItem != null)
            {
                list.ScrollIntoView(list.SelectedIndex);
                list.Focus();
            }
            else (string.IsNullOrEmpty(address.Text) ? address : name).Focus();
        };
        await w.ShowDialog<bool>(owner);
        return saved ? h : null;
    }

    // =====================================================================
    // Sposób połączenia
    // =====================================================================

    static readonly HostMethodKind[] Kinds = [HostMethodKind.Ssh, HostMethodKind.Files, HostMethodKind.Smb, HostMethodKind.Rdp, HostMethodKind.Vnc, HostMethodKind.Web, HostMethodKind.Custom];
    /// <summary>Podpisy pod „Więcej” są wcięte o 26, a pola stoją równo z tymi na wierzchu.</summary>
    const double InMore = 114;
    static readonly RemoteProtocol[] Protocols = [RemoteProtocol.Sftp, RemoteProtocol.Ftps, RemoteProtocol.Ftp, RemoteProtocol.WebDav, RemoteProtocol.WebDavHttp];

    /// <summary>
    /// Jeden sposób połączenia; null = anulowano. Na wierzchu trzy pola: rodzaj, to, co go wskazuje (protokół, udział, adres, program),
    /// i użytkownik. Reszta ma dobre wartości przyjęte z góry i jest pod „Więcej”, które mówi jakie; gdy ktoś ma tam coś
    /// własnego, jest od razu rozwinięte.
    /// </summary>
    /// <param name="extras">Z menu sposobu w pasku: pokazuje „Usuń połączenie”, „Zapomnij hasło” i „domyślny”; wynik trafia do tego obiektu.</param>
    public static async Task<HostMethod?> EditMethod(Window owner, HostMethod method, HostEntry host, bool isNew, string? title = null, MethodExtras? extras = null)
    {
        var m = method.Clone();
        var c = m.Connection ?? new RemoteConnection();
        var w = new DialogWindow(title ?? (isNew ? L.T("Nowy sposób połączenia") : L.T("Sposób połączenia")), 620) { StatusLines = 3 };
        var kind = new ComboBox { ItemsSource = Kinds.Select(k => HostMethod.KindChoiceName(k)).ToList(), SelectedIndex = Array.IndexOf(Kinds, m.Kind), HorizontalAlignment = HorizontalAlignment.Stretch };
        var name = new TextBox { Text = m.Name ?? "", PlaceholderText = L.T("puste = nazwa rodzaju") };
        var port = new TextBox { Width = 90, HorizontalAlignment = HorizontalAlignment.Left };
        var portHint = Steady.Line(Look.Text("", 12, muted: true));
        portHint.Margin = new Thickness(10, 0, 0, 0);
        var portLine = new DockPanel();
        portLine.Children.Add(port);
        portLine.Children.Add(portHint);
        var user = new TextBox { Text = m.User ?? "", PlaceholderText = MethodText.UserHint(m.Kind, host.User) };
        var protocol = new ComboBox
        {
            ItemsSource = new[] { "SFTP (SSH)", L.T("FTPS (FTP z szyfrowaniem TLS)"), L.T("FTP (bez szyfrowania)"),
                L.T("WebDAV (HTTPS - Nextcloud, Synology…)"), L.T("WebDAV po HTTP (bez szyfrowania)") },
            SelectedIndex = Array.IndexOf(Protocols, c.Protocol), HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var implicitTls = new CheckBox { Content = L.T("FTPS niejawne (TLS od razu, zwykle port 990)"), IsChecked = c.FtpsImplicit };
        // Pozycje jak RemoteConnection.AuthChoices: automatycznie, agent, klucz z pliku (te trzy tylko SFTP), hasło, anonimowo (bez SFTP).
        var authItems = RemoteConnection.AuthChoices.Select(a => new ComboBoxItem { Content = RemoteConnection.AuthName(a) }).ToArray();
        var auth = new ComboBox { ItemsSource = authItems, SelectedIndex = Math.Max(0, Array.IndexOf(RemoteConnection.AuthChoices, c.Auth)), HorizontalAlignment = HorizontalAlignment.Stretch };
        RemoteAuth Auth() => RemoteConnection.AuthChoices[Math.Max(0, auth.SelectedIndex)];
        // Plik klucza sposobu (pusty = klucz hosta, a przy „Automatycznie” - agent i klucze z ~/.ssh).
        var keyFile = new TextBox { Text = m.KeyPath ?? "" };
        var keyBrowse = new Button { Content = L.T("Przeglądaj…") };
        ToolTip.SetTip(keyBrowse, L.T("Wybierz plik klucza prywatnego (zwykle w ~/.ssh)"));
        // Co ssh wie o tym adresie (~/.ssh/config) i stan agenta SSH - widać, skąd program weźmie klucz.
        var sshInfo = Steady.Lines(Look.Text("", 12, muted: true), 4);
        var start = new TextBox { Text = c.StartPath, PlaceholderText = L.T("puste = katalog domowy") };
        var url = new TextBox { Text = m.Url ?? "", PlaceholderText = L.T("puste = ") + "https://" + host.Address };
        var share = new TextBox { Text = m.Share ?? "", PlaceholderText = L.T("np. dane albo dane/zdjęcia; puste = lista udziałów serwera") };
        var program = new TextBox { Text = m.Program ?? "" };
        var args = new TextBox { Text = m.Arguments ?? "" };

        // RDP / VNC / własny: program z „Programy połączeń” (rodzaj), domyślny z ustawień albo wpisany w sposobie.
        var original = method.Clone();
        const string missingTag = "missing", legacyTag = "legacy";
        var launch = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, ItemTemplate = Pieces.ShortText };
        ToolTip.SetTip(launch, L.T("Własne rodzaje połączeń z „Programy połączeń” (ustawienia tego komputera). Program i argumenty bierze z rodzaju."));
        var launchTags = new List<object?>();
        object? LaunchTag() => launch.SelectedIndex >= 0 && launch.SelectedIndex < launchTags.Count ? launchTags[launch.SelectedIndex] : null;
        bool fillingLaunch = false;

        HostMethodKind Kind() => Kinds[Math.Max(0, kind.SelectedIndex)];
        RemoteProtocol Protocol() => Protocols[Math.Max(0, protocol.SelectedIndex)];
        bool Implicit() => Protocol() == RemoteProtocol.Ftps && implicitTls.IsChecked == true;
        int DefaultFor(HostMethodKind k) => k == HostMethodKind.Files ? RemoteConnection.DefaultPort(Protocol(), Implicit())
            : k == HostMethodKind.Custom && LaunchTag() is HostLauncher hl ? hl.DefaultPort
            : HostMethod.DefaultPort(k);
        int PortOrDefault() => int.TryParse(port.Text?.Trim(), out var v) && v is > 0 and < 65536 ? v : DefaultFor(Kind());
        int p0 = m.Kind == HostMethodKind.Files ? c.Port : host.PortFor(m);
        port.Text = p0 > 0 ? p0.ToString() : "";

        // Lista „Program”: przy własnym programie pierwsza pozycja to „wpisany niżej”, przy RDP/VNC „domyślny z ustawień”;
        // dalej własne rodzaje, a gdy trzeba - rodzaj, którego tu nie ma, i program zapisany w sposobie.
        void FillLaunch(object? select)
        {
            fillingLaunch = true;
            var s = HostLaunchers.Current;
            var k = Kind();
            var labels = new List<string>();
            launchTags.Clear();
            if (k == HostMethodKind.Custom) labels.Add(L.T("Własny program (wpisany niżej)"));
            else
            {
                var def = k == HostMethodKind.Vnc && s?.VncMode == HostViewerSettings.Launcher && s.FindLauncher(s.VncLauncherId) is { } dl ? dl.Name
                    : k == HostMethodKind.Vnc ? L.T("automatycznie: Remmina, vncviewer, gvncviewer") : "Remmina / xfreerdp";
                labels.Add(L.T($"Domyślny z ustawień ({def})"));
            }
            launchTags.Add(null);
            foreach (var l in HostLaunchers.ForKind(s, k))
            {
                labels.Add($"{l.Name}  ({HostLauncher.BaseKindName(l.BaseKind)})");
                launchTags.Add(l);
            }
            if (original.UsesLauncher && HostLaunchers.Find(s, original) == null)
            {
                labels.Add(L.T($"„{original.LauncherName ?? "?"}” - brak programu na tym komputerze"));
                launchTags.Add(missingTag);
            }
            if (k is HostMethodKind.Rdp or HostMethodKind.Vnc && !string.IsNullOrWhiteSpace(original.Program))
            {
                labels.Add(L.T($"Zapisany w hoście: {original.Program}"));
                launchTags.Add(legacyTag);
            }
            int index = 0;
            for (int i = 1; i < launchTags.Count; i++)
                if (Equals(launchTags[i], select) || (launchTags[i] is HostLauncher a && select is HostLauncher b && a.Id == b.Id)) index = i;
            launch.ItemsSource = labels;
            launch.SelectedIndex = index;
            fillingLaunch = false;
        }
        object? initial = original.UsesLauncher
            ? HostLaunchers.Find(HostLaunchers.Current, original) is { } found ? found : missingTag
            : original.Kind is HostMethodKind.Rdp or HostMethodKind.Vnc && !string.IsNullOrWhiteSpace(original.Program) ? legacyTag : null;
        FillLaunch(initial);
        var manageLaunchers = new Button { Content = L.T("Programy…") };
        ToolTip.SetTip(manageLaunchers, L.T("Programy połączeń: własne rodzaje (Remmina, vncviewer…) na tym komputerze"));
        var launchGrid = Pieces.Form(out var lrow);
        lrow(L.T("Program"), launch, manageLaunchers);

        var kindForm = Pieces.Form(out var row);
        row(L.T("Rodzaj"), kind, null);
        var userForm = Pieces.Form(out row);
        row(L.T("Użytkownik"), user, null);
        var moreForm = Pieces.Form(out row, InMore);
        row(L.T("Nazwa"), name, null);
        row(L.T("Port"), portLine, null);
        // Terminal SSH: klucz hosta albo hasło (ssh zapyta w terminalu).
        var sshAuth = new ComboBox
        {
            ItemsSource = new[]
            {
                host.KeyPath != null ? L.T($"Klucz prywatny ({Path.GetFileName(host.KeyPath)})") : L.T("Automatycznie (klucze z ~/.ssh i agenta, potem hasło)"),
                L.T("Hasło (ssh zapyta w terminalu)"),
            },
            SelectedIndex = method.PasswordLogin ? 1 : 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        ToolTip.SetTip(sshAuth, L.T("Hasło: ssh pomija klucze i pyta o hasło w oknie terminala - program go nie zapisuje ani nie przekazuje."));
        var sshForm = Pieces.Form(out var srow);
        srow("", new Border { Height = 30, Child = Pieces.Line(L.T("Otwiera terminal i łączy się z tym hostem poleceniem ssh."), 12, muted: true) }, null);
        var sshLogin = Pieces.Form(out srow, InMore);
        srow(L.T("Logowanie"), sshAuth, null);
        var sshGrid = new StackPanel { Children = { sshLogin } };
        var protocolForm = Pieces.Form(out var frow);
        var detect = new Button { Content = L.T("Wykryj") };
        ToolTip.SetTip(detect, L.T("Sprawdza, jaka usługa działa na podanym porcie hosta (bez logowania), i ustawia protokół"));
        detect.Click += async (_, _) => await Detect();
        async Task Detect()
        {
            int p = PortOrDefault();
            var address = host.Address.Trim();
            if (address.Length == 0)
            {
                w.Status.Warn(L.T("Najpierw wpisz adres hosta."));
                return;
            }
            detect.IsEnabled = false;
            w.Status.Info(L.T($"Sprawdzam port {p}…"));
            try
            {
                var r = await RemoteProbe.DetectAsync(address, p);
                var current = new RemoteConnection { Protocol = Protocol(), FtpsImplicit = Implicit() };
                if (RemoteProbe.SuggestFor(r, current) is { } s)
                {
                    protocol.SelectedIndex = Array.IndexOf(Protocols, s.Protocol);
                    implicitTls.IsChecked = s.FtpsImplicit;
                    port.Text = p.ToString(); // zmiana protokołu nie może podmienić sprawdzonego portu na domyślny
                    var found = L.T($"Na porcie {p} działa {r.Describe()}. Ustawiono: {s.Name}.");
                    if (Unsafe() is { } warning) w.Status.Warn(found + " " + warning);
                    else w.Status.Ok(found);
                }
                else w.Status.Warn(RemoteProbe.NoFileServer(r, address, p), (L.T("Spróbuj ponownie"), () => _ = Detect()));
            }
            catch (Exception ex)
            {
                w.Status.Error(L.T($"Nie udało się sprawdzić portu: {ex.Message}"), (L.T("Spróbuj ponownie"), () => _ = Detect()));
            }
            finally
            {
                detect.IsEnabled = true;
            }
        }
        frow(L.T("Protokół"), protocol, detect);
        var filesGrid = Pieces.Form(out frow, InMore);
        frow(L.T("Logowanie"), auth, null);
        var keyRow = Pieces.Form(out var krow, InMore);
        krow(L.T("Plik klucza"), keyFile, keyBrowse);
        frow(L.T("Folder startowy"), start, null);
        // Pola i wskazówki protokołu: jedno miejsce, wielkie na najdłuższe z nich.
        TextBlock Hint(string text, IBrush color) => new() { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = color };
        var sftpBox = new StackPanel { Spacing = 8, Children = { keyRow, sshInfo } };
        var davBox = new StackPanel { Children = { Hint(WebDavHints.PathHint, Look.Muted) } };
        var ftpsBox = new StackPanel { Spacing = 4, Children = { implicitTls, Hint(L.T("Zaznacz tylko wtedy, gdy tak ustawiono serwer. Zwykle serwer przechodzi na szyfrowanie sam, na porcie 21. Gdy nie wiesz, użyj „Wykryj”."), Look.Muted) } };
        var protocolBox = new Variants(sftpBox, ftpsBox, davBox);
        var filesBox = new StackPanel { Spacing = 8, Children = { filesGrid, protocolBox } };
        keyBrowse.Click += async (_, _) =>
        {
            if (await PickFile(w, L.T("Wybierz klucz prywatny"), SshKeys.Folder) is { } p) keyFile.Text = p;
        };
        // ~/.ssh/config i agent: odczyt w tle (ssh -G trwa chwilę); alias uzupełnia puste pola jak w terminalu.
        string? sshInfoFor = null;
        async void ShowSshInfo()
        {
            bool sftp = Kind() == HostMethodKind.Files && Protocol() == RemoteProtocol.Sftp;
            var address = host.Address.Trim();
            var key = sftp && address.Length > 0 ? address : null;
            if (key == null || key == sshInfoFor) return;
            sshInfoFor = key;
            var (cfg, agent) = await Task.Run(() => (SshConfig.Resolve(address), SshAgentStatus.Describe(SshConfig.Resolve(address)?.IdentityAgent)));
            if (sshInfoFor != key) return;
            var lines = new List<string>();
            if (cfg is { IsConfigured: true })
            {
                lines.Add(L.T($"Z ~/.ssh/config: {cfg.Describe()}"));
                if (string.IsNullOrWhiteSpace(user.Text) && host.User.Trim().Length == 0 && cfg.User.Length > 0) user.Text = cfg.User;
                if ((port.Text ?? "").Trim() is "" or "22" && cfg.Port != 22) port.Text = cfg.Port.ToString();
                if (string.IsNullOrWhiteSpace(keyFile.Text) && host.KeyPath == null && cfg.ExplicitKey is { } k) keyFile.Text = k;
                if (cfg.Proxy != null) lines.Add(L.T("Uwaga: połączenie przez inny serwer (ProxyJump / ProxyCommand) działa tylko w terminalu SSH i sshfs, nie w panelu plików."));
            }
            lines.Add(agent);
            sshInfo.Text = string.Join("\n", lines);
        }
        // Zwykły FTP: okno samo sprawdza port (bez logowania); serwer z AUTH TLS = podpowiedź i „Przełącz na FTPS”.
        void ToFtps()
        {
            int p = PortOrDefault();
            protocol.SelectedIndex = Array.IndexOf(Protocols, RemoteProtocol.Ftps);
            implicitTls.IsChecked = false;
            port.Text = p.ToString(); // ten sam port, tylko z szyfrowaniem
        }
        string? tlsChecked = null;
        async void CheckFtpTls()
        {
            bool ftp = Kind() == HostMethodKind.Files && Protocol() == RemoteProtocol.Ftp;
            int p = PortOrDefault();
            var address = host.Address.Trim();
            var key = ftp && address.Length > 0 ? $"{address}|{p}" : null;
            if (key == null || key == tlsChecked) return;
            tlsChecked = key;
            ProbeResult r;
            try { r = await RemoteProbe.DetectAsync(address, p); }
            catch { return; }
            if (tlsChecked != key || Protocol() != RemoteProtocol.Ftp || r.Service != ProbedService.FtpWithTls) return;
            w.Status.Warn(L.T($"Wybrano FTP bez szyfrowania, a serwer na porcie {p} umie FTPS, czyli to samo z szyfrowaniem hasła i plików."), (L.T("Przełącz na FTPS"), ToFtps));
        }
        // Protokół bez szyfrowania: ostrzeżenie widać także przy zwiniętym „Więcej”.
        string? Unsafe() => Kind() != HostMethodKind.Files ? null : Protocol() switch
        {
            RemoteProtocol.Ftp => L.T("FTP nie szyfruje: hasło i pliki może po drodze odczytać każdy. Jeśli serwer to umie, wybierz FTPS albo SFTP."),
            RemoteProtocol.WebDavHttp => L.T("Bez szyfrowania pliki, a czasem i hasło, może po drodze odczytać każdy. Jeśli serwer to umie, wybierz WebDAV (HTTPS)."),
            _ => null,
        };
        void Idle()
        {
            if (Unsafe() is { } warning) w.Status.Warn(warning);
            else w.Status.Clear();
        }
        // Wynik „Wykryj” dotyczył poprzedniego portu i protokołu.
        port.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty) Idle();
        };
        protocol.SelectionChanged += (_, _) => Idle();
        kind.SelectionChanged += (_, _) => Idle();
        // Wpisany port: sprawdzenie po chwili bez pisania (nie przy każdym znaku).
        port.TextChanged += async (_, _) =>
        {
            var typed = port.Text;
            await Task.Delay(600);
            if (typed == port.Text) CheckFtpTls();
        };
        string? trusted = c.HostKeySha256 != null ? L.T($"Zaufany klucz serwera: {c.HostKeyAlgorithm} {c.HostKeySha256}")
            : c.CertificateSha256 != null ? L.T($"Zaufany certyfikat serwera (SHA256): {c.CertificateSha256}") : null;
        if (trusted != null) filesBox.Children.Add(Look.Text(trusted + L.T("\nZmiana adresu, portu albo protokołu go skasuje."), 12, muted: true));
        var webGrid = Pieces.Form(out var wrow);
        wrow(L.T("Adres strony"), url, null);
        var smbGrid = Pieces.Form(out var brow);
        brow(L.T("Udział"), share, null);
        var smbNote = Hint(L.T("Otwiera smb://adres/udział w panelu (przez gvfs, jak menedżer plików). Hasło pamięta pęk kluczy systemu po pierwszym logowaniu."), Look.Muted);
        var browse = new Button { Content = L.T("Przeglądaj…") };
        var customGrid = Pieces.Form(out var crow, InMore);
        crow(L.T("Plik programu"), program, browse);
        crow(L.T("Argumenty"), args, null);
        var customBox = new StackPanel { Spacing = 6, Children = { customGrid, Hint(L.T("Zmienne w argumentach: {host} i {address} (adres), {name} (nazwa hosta), {port}, {user}, {key} (plik klucza)."), Look.Muted) } };
        var launchNote = Hint(L.T("Połączenie otwiera się w osobnym programie. Listę programów na tym komputerze zmienisz przyciskiem „Programy…”."), Look.Muted);
        smbNote.Margin = launchNote.Margin = new Thickness(0, 6, 0, 0);

        var target = new Variants(sshForm, protocolForm, smbGrid, webGrid, launchGrid);
        var moreArea = new Variants(sshGrid, filesBox, smbNote, launchNote, customBox);
        var folds = new Folds(trusted == null ? 282 : 340, nameWidth: 60);
        var more = folds.Add(L.T("Więcej"), "", new StackPanel { Children = { moreForm, moreArea } });
        void About() => more.About(Kind() switch
        {
            HostMethodKind.Files => MethodText.Files(Protocol(), name.Text ?? "", PortOrDefault(), Auth(), start.Text ?? "", keyFile.Text ?? "", host.KeyPath),
            HostMethodKind.Ssh => MethodText.Ssh(name.Text ?? "", PortOrDefault(), sshAuth.SelectedIndex == 1, host.KeyPath),
            HostMethodKind.Custom when LaunchTag() == null => MethodText.Other(name.Text ?? "", PortOrDefault(), program.Text ?? ""),
            _ => MethodText.Other(name.Text ?? "", port.IsEnabled ? PortOrDefault() : 0),
        });
        foreach (var box in new[] { name, port, start, keyFile, program, url }) box.TextChanged += (_, _) => About();
        sshAuth.SelectionChanged += (_, _) => About();
        // Bez tego się nie połączy, a wartości z góry nie ma.
        bool Needed() => Kind() switch
        {
            HostMethodKind.Custom => LaunchTag() == null && string.IsNullOrWhiteSpace(program.Text),
            HostMethodKind.Files => RemoteConnection.IsWebDav(Protocol()) && string.IsNullOrWhiteSpace(start.Text)
                || Auth() == RemoteAuth.Key && string.IsNullOrWhiteSpace(keyFile.Text) && host.KeyPath == null,
            _ => false,
        };
        bool Own() => !string.IsNullOrWhiteSpace(name.Text) || PortOrDefault() != DefaultFor(Kind()) || Kind() switch
        {
            HostMethodKind.Files => Implicit() || Auth() != RemoteConnection.DefaultAuth(Protocol()) || !string.IsNullOrWhiteSpace(start.Text) || !string.IsNullOrWhiteSpace(keyFile.Text),
            HostMethodKind.Custom => LaunchTag() == null,
            HostMethodKind.Ssh => sshAuth.SelectedIndex == 1,
            _ => false,
        };
        void OpenIfNeeded()
        {
            if (Needed()) folds.Open(more);
        }
        browse.Click += async (_, _) =>
        {
            if (await PickFile(w, L.T("Wybierz program"), null) is { } p) program.Text = p;
        };
        url.TextChanged += (_, _) => UpdateAll();

        void UpdateAll()
        {
            var k = Kind();
            for (int i = 0; i < authItems.Length; i++)
                Pieces.Enable(authItems[i], RemoteConnection.AuthAllowed(Protocol(), RemoteConnection.AuthChoices[i]),
                    RemoteConnection.AuthChoices[i] == RemoteAuth.Anonymous ? L.T("SFTP nie ma logowania bez hasła i bez klucza.") : L.T("Klucze SSH działają tylko przy SFTP."));
            if (auth.SelectedIndex < 0 || !authItems[auth.SelectedIndex].IsEnabled)
                auth.SelectedIndex = Array.IndexOf(RemoteConnection.AuthChoices, RemoteConnection.DefaultAuth(Protocol()));
            keyFile.IsEnabled = keyBrowse.IsEnabled = Auth() is RemoteAuth.Key or RemoteAuth.Auto;
            keyFile.PlaceholderText = Auth() == RemoteAuth.Agent ? L.T("niepotrzebny: klucze ma agent SSH")
                : Auth() is not (RemoteAuth.Key or RemoteAuth.Auto) ? L.T("niepotrzebny przy logowaniu hasłem")
                : host.KeyPath != null ? L.T($"puste = klucz hosta ({Path.GetFileName(host.KeyPath)})")
                : Auth() == RemoteAuth.Auto ? L.T("puste = klucze z agenta i ~/.ssh") : L.T("wybierz plik klucza prywatnego");
            ShowSshInfo();
            protocolBox.Show(Protocol() switch
            {
                RemoteProtocol.Ftps => ftpsBox,
                RemoteProtocol.Ftp => null,
                RemoteProtocol.WebDav or RemoteProtocol.WebDavHttp => davBox,
                _ => sftpBox,
            });
            start.PlaceholderText = RemoteConnection.IsWebDav(Protocol()) ? L.T("np. /remote.php/dav/files/jan albo cały adres https://…") : L.T("puste = katalog domowy");
            target.Show(k switch
            {
                HostMethodKind.Files => protocolForm,
                HostMethodKind.Web => webGrid,
                HostMethodKind.Smb => smbGrid,
                HostMethodKind.Ssh => sshForm,
                _ => launchGrid,
            });
            moreArea.Show(k switch
            {
                HostMethodKind.Files => filesBox,
                HostMethodKind.Web => null,
                HostMethodKind.Smb => smbNote,
                HostMethodKind.Ssh => sshGrid,
                HostMethodKind.Custom when LaunchTag() == null => customBox,
                _ => launchNote,
            });
            bool inUrl = k == HostMethodKind.Web && !string.IsNullOrWhiteSpace(url.Text);
            port.IsEnabled = k != HostMethodKind.Smb && !inUrl; // adres udziału nie ma portu, a adres strony ma swój
            portHint.Text = k == HostMethodKind.Smb ? L.T("udział sieciowy nie używa numeru portu") : inUrl ? L.T("port podaje adres strony") : DefaultFor(k) > 0 ? L.T($"domyślnie {DefaultFor(k)}") : "";
            user.IsEnabled = k != HostMethodKind.Web;
            user.PlaceholderText = MethodText.UserHint(k, host.User);
            CheckFtpTls();
            About();
        }
        // Port domyślny pokazany ostatnio: zmiana rodzaju albo programu podmienia go, dopóki użytkownik nie wpisał własnego.
        int shownDefault = DefaultFor(Kind());
        void FollowDefaultPort()
        {
            var t = (port.Text ?? "").Trim();
            if (t.Length == 0 || t == shownDefault.ToString())
                port.Text = DefaultFor(Kind()) > 0 ? DefaultFor(Kind()).ToString() : "";
            shownDefault = DefaultFor(Kind());
            UpdateAll();
        }
        kind.SelectionChanged += (_, _) =>
        {
            FillLaunch(LaunchTag());
            FollowDefaultPort();
            OpenIfNeeded();
        };
        launch.SelectionChanged += (_, _) =>
        {
            if (fillingLaunch) return;
            FollowDefaultPort();
            OpenIfNeeded();
        };
        manageLaunchers.Click += async (_, _) =>
        {
            var keep = LaunchTag();
            if (!await HostLaunch.ShowSettingsAsync(w)) return;
            // Rodzaj po zapisie to nowy obiekt: wybór po Id.
            FillLaunch(keep is HostLauncher kl ? HostLaunchers.Current?.FindLauncher(kl.Id) : keep);
            FollowDefaultPort();
        };
        // Port idzie za protokołem, dopóki użytkownik nie wpisał własnego.
        var portFor = (c.Protocol, c.FtpsImplicit);
        void FollowPort()
        {
            var t = (port.Text ?? "").Trim();
            // Zmiana na SFTP zawsze stawia 22 (port FTP czy WebDAV nie ma sensu dla SSH); poza tym port idzie za protokołem,
            // dopóki użytkownik nie wpisał własnego. „Wykryj” po zmianie protokołu wpisuje z powrotem sprawdzony port.
            // Powrót na SFTP: logowanie jak ssh (hasło zostało wymuszone przez FTP / WebDAV).
            if (Protocol() == RemoteProtocol.Sftp && portFor.Item1 != RemoteProtocol.Sftp && Auth() == RemoteAuth.Password)
                auth.SelectedIndex = Array.IndexOf(RemoteConnection.AuthChoices, RemoteAuth.Auto);
            if ((Protocol() == RemoteProtocol.Sftp && portFor.Item1 != RemoteProtocol.Sftp)
                || t.Length == 0 || t == RemoteConnection.DefaultPort(portFor.Item1, portFor.Item2).ToString())
                port.Text = RemoteConnection.DefaultPort(Protocol(), Implicit()).ToString();
            portFor = (Protocol(), Implicit());
            shownDefault = DefaultFor(Kind());
            UpdateAll();
        }
        protocol.SelectionChanged += (_, _) =>
        {
            FollowPort();
            OpenIfNeeded();
        };
        implicitTls.IsCheckedChanged += (_, _) => FollowPort();
        auth.SelectionChanged += (_, _) => UpdateAll();
        ToolTip.SetTip(auth, L.T("Automatycznie: jak ssh i Dolphin - ~/.ssh/config, klucze z agenta SSH, klucze z ~/.ssh, na końcu hasło. Hasła do kluczy i hasła kont nie trafiają do plików programu."));
        UpdateAll();

        w.Body.Children.Add(new StackPanel { Children = { kindForm, target, userForm } });
        w.Body.Children.Add(folds);
        if (Own() || Needed()) folds.Open(more);
        CheckBox? makeDefault = null;
        if (extras != null && !isNew)
        {
            // Z menu sposobu w pasku: to samo co przyciski okna hosta dla tego jednego sposobu.
            if (host.Methods.Count > 1)
            {
                makeDefault = new CheckBox { Content = L.T("Kliknięcie hosta otwiera ten sposób (domyślny)"), IsChecked = m.IsDefault };
                ToolTip.SetTip(makeDefault, L.T("Odznaczone: kliknięcie hosta wybiera sposób automatycznie (pliki, potem terminal SSH)."));
                w.Body.Children.Add(makeDefault);
            }
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            actions.Children.Add(Look.Button(L.T("Usuń połączenie"), async () =>
            {
                if (!await Dialogs.Confirm(w, L.T("Usuń połączenie"), L.T($"Usunąć sposób połączenia „{method.DisplayName}” z hosta {host.DisplayName}?"), L.T("Usuń"), L.T("Anuluj"))) return;
                extras.Removed = true;
                w.Close(true);
            }));
            if (method.Kind is HostMethodKind.Files or HostMethodKind.Rdp)
            {
                Button? forget = null;
                var nothing = L.T("Program nie pamięta hasła tego sposobu połączenia.");
                forget = Look.Button(L.T("Zapomnij hasło"), async () =>
                {
                    if (!await AskForget(w, host, method)) return;
                    Pieces.Enable(forget!, false, nothing);
                    w.Status.Ok(L.T($"Zapomniano hasło: {method.DisplayName}. Przy następnym połączeniu program zapyta o nie od nowa."));
                });
                ToolTip.SetTip(forget, L.T("Usuwa zapamiętane hasło zaznaczonego sposobu połączenia (pliki: hasło albo hasło klucza, pulpit zdalny: hasło RDP)"));
                Pieces.Enable(forget, false, nothing);
                _ = Task.Run(async () =>
                {
                    bool can = await HostActions.CanForgetPasswordAsync(host, method);
                    Avalonia.Threading.Dispatcher.UIThread.Post(() => Pieces.Enable(forget, can, nothing));
                });
                actions.Children.Add(forget);
            }
            w.Body.Children.Add(actions);
        }
        Idle(); // miejsce na wynik i błąd
        bool saved = false;
        // Błąd w polu pod „Więcej”: sekcja się otwiera, żeby było widać, co poprawić.
        void Problem(string text, TextBox box)
        {
            folds.Open(more);
            box.Focus();
            w.Status.Error(text);
        }
        w.AddButton(title != null ? L.T("Zapisz w Hostach") : isNew ? L.T("Dodaj") : L.T("Zapisz"), async () =>
        {
            // Okno otwarte prosto z paska (nie z okna hosta) zapisuje do bazy od razu po zamknięciu.
            if ((extras != null || title != null) && !await UnlockedForSave(w)) return;
            int? portValue = null;
            var pt = (port.Text ?? "").Trim();
            if (pt.Length > 0)
            {
                if (!int.TryParse(pt, out int p) || p is < 1 or > 65535)
                {
                    Problem(L.T("Port musi być liczbą od 1 do 65535 (albo pusty = domyślny)."), port);
                    return;
                }
                portValue = p;
            }
            var k = Kind();
            if (k == HostMethodKind.Custom && LaunchTag() == null && (program.Text ?? "").Trim().Length == 0)
            {
                Problem(L.T("Podaj program albo wybierz rodzaj z listy „Program”."), program);
                return;
            }
            var kf = SshConfig.Expand(keyFile.Text ?? "");
            if (k == HostMethodKind.Files && Protocol() == RemoteProtocol.Sftp && Auth() is RemoteAuth.Key or RemoteAuth.Auto)
            {
                if (Auth() == RemoteAuth.Key && kf.Length == 0 && host.KeyPath == null)
                {
                    Problem(L.T("Wskaż plik klucza prywatnego albo wybierz logowanie „Automatycznie” lub „Agent SSH”."), keyFile);
                    return;
                }
                if (HostEdit.MethodKeyProblem(kf, original.KeyPath) is { } keyProblem)
                {
                    Problem(keyProblem, keyFile);
                    return;
                }
            }
            var u = (user.Text ?? "").Trim();
            // Ta sama reguła co przy uruchamianiu: RDP dopuszcza spacje w środku (konta typu „Jan Kowalski”).
            if (HostCommand.CheckUser(u, required: false, allowSpaces: k is HostMethodKind.Rdp or HostMethodKind.Smb) is { } userProblem)
            {
                w.Status.Error(userProblem);
                return;
            }
            m.Kind = k;
            m.Name = (name.Text ?? "").Trim() is { Length: > 0 } n ? n : null;
            m.User = u.Length > 0 ? u : null;
            m.PasswordLogin = k == HostMethodKind.Ssh && sshAuth.SelectedIndex == 1;
            m.Url = k == HostMethodKind.Web && (url.Text ?? "").Trim() is { Length: > 0 } ur ? ur : null;
            m.Share = k == HostMethodKind.Smb && (share.Text ?? "").Trim().Trim('\\', '/') is { Length: > 0 } sh ? sh : null;
            m.Program = m.Arguments = null;
            m.LauncherId = m.LauncherName = null;
            switch (k is HostMethodKind.Custom or HostMethodKind.Rdp or HostMethodKind.Vnc ? LaunchTag() : null)
            {
                case HostLauncher l:
                    HostLaunchers.Assign(m, l);
                    break;
                case missingTag:
                    // Rodzaju tu nie ma: odwołanie zostaje (zadziała na komputerze, który go ma, albo po dodaniu rodzaju o tej nazwie).
                    m.LauncherId = original.LauncherId;
                    m.LauncherName = original.LauncherName;
                    break;
                case legacyTag:
                    m.Program = original.Program;
                    m.Arguments = original.Arguments;
                    break;
                default:
                    if (k == HostMethodKind.Custom)
                    {
                        m.Program = (program.Text ?? "").Trim();
                        m.Arguments = (args.Text ?? "").Trim() is { Length: > 0 } a ? a : null;
                    }
                    break;
            }
            if (k == HostMethodKind.Files)
            {
                c.Protocol = Protocol();
                c.FtpsImplicit = Implicit();
                c.Port = portValue ?? DefaultFor(k);
                c.Auth = Auth();
                m.KeyPath = c.Auth is RemoteAuth.Key or RemoteAuth.Auto && kf.Length > 0 ? kf : null;
                var s = WebDavHints.StartPath(Protocol(), start.Text);
                c.StartPath = s.Length == 0 ? "" : RemotePath.Normalize(s.StartsWith('/') ? s : "/" + s);
                m.Connection = c;
                m.Port = null; // port plików trzyma połączenie
            }
            else
            {
                m.Connection = null;
                m.Port = portValue == null || portValue == DefaultFor(k) ? null : portValue;
            }
            saved = true;
            if (extras != null) extras.MakeDefault = makeDefault?.IsChecked;
            w.Close(true);
        }, primary: true);
        w.AddButton(L.T("Anuluj"), () => w.Close(false));
        await w.ShowDialog<bool>(owner);
        return saved ? m : null;
    }

    /// <summary>Wynik dodatkowych opcji okna sposobu (menu sposobu w pasku): usunięcie i pole „domyślny” (null = pola nie było).</summary>
    public sealed class MethodExtras
    {
        public bool Removed;
        public bool? MakeDefault;
    }

    // =====================================================================
    // Podgląd importu
    // =====================================================================

    /// <summary>Hosty z importu z polami wyboru i uwagami; null = anulowano.</summary>
    public static async Task<(List<HostEntry> Hosts, DuplicatePolicy Policy)?> ImportPreview(Window owner, string source, List<HostImportItem> items, HostsDatabase db)
    {
        var w = new DialogWindow(L.T($"Import hostów: {source}"), 680);
        var duplicates = HostsBundle.Duplicates(db, new HostsDatabase { Hosts = items.Select(i => i.Host).ToList() });
        w.Body.Children.Add(Look.Text(L.T($"Znaleziono {items.Count} {L.Pl(items.Count, "host", "hosty", "hostów")}. Zaznaczone trafią do grupy „{HostImport.ImportGroup}”. ") +
                                      L.T("Hasła nie są importowane - podasz je przy pierwszym połączeniu."), 12, muted: true));
        var rows = new List<(HostImportItem Item, CheckBox Box)>();
        var list = new StackPanel { Spacing = 4, Margin = new Thickness(8, 4) };
        var count = Steady.Line(Look.Text("", 13));
        count.Margin = new Thickness(10, 0, 0, 0);
        Button import = null!;
        void Count()
        {
            int n = rows.Count(r => r.Box.IsChecked == true);
            count.Text = L.T($"Zaznaczono: {n} z {rows.Count}");
            Pieces.Enable(import, n > 0, L.T("Zaznacz co najmniej jeden host do zaimportowania."));
        }
        foreach (var item in items)
        {
            var h = item.Host;
            bool dup = duplicates.Contains(h);
            var text = new StackPanel();
            text.Children.Add(Look.Text(h.DisplayName + (dup ? L.T("   (już jest w bazie)") : ""), 13, bold: true));
            var methods = string.Join(", ", h.Methods.Select(m => m.DisplayName + (m.Kind == HostMethodKind.Ssh || m.Port != null ? $" :{h.PortFor(m)}" : "")));
            var info = Look.Text($"{(h.User.Length > 0 ? h.User + "@" : "")}{h.Address} · {methods}" +
                                 (h.KeyPath != null ? L.T($" · klucz {Path.GetFileName(h.KeyPath)}") : "") + $" · {item.Source}", 12, muted: true);
            info.TextWrapping = TextWrapping.Wrap;
            text.Children.Add(info);
            foreach (var note in item.Notes)
            {
                var n = Look.Text("⚠ " + note, 12);
                n.Foreground = Look.Warning;
                n.TextWrapping = TextWrapping.Wrap;
                text.Children.Add(n);
            }
            var box = new CheckBox { Content = text, IsChecked = !dup };
            box.IsCheckedChanged += (_, _) => Count();
            rows.Add((item, box));
            list.Children.Add(box);
        }
        w.Body.Children.Add(Look.Framed(new ScrollViewer { Content = list, MaxHeight = 380 }));
        var all = new DockPanel { HorizontalSpacing = 6 };
        all.Children.Add(Look.Button(L.T("Zaznacz wszystkie"), () => { foreach (var (_, b) in rows) b.IsChecked = true; }));
        all.Children.Add(Look.Button(L.T("Odznacz wszystkie"), () => { foreach (var (_, b) in rows) b.IsChecked = false; }));
        all.Children.Add(count);
        w.Body.Children.Add(all);
        var policy = Steady.Choice(new ComboBox { ItemsSource = new[] { L.T("Pomiń"), L.T("Zastąp"), L.T("Zachowaj oba") }, SelectedIndex = 0, MinWidth = 180 });
        if (duplicates.Count > 0)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            var l = Look.Text(L.T("Hosty, które już są w bazie:"), 13);
            l.VerticalAlignment = VerticalAlignment.Center;
            line.Children.Add(l);
            line.Children.Add(policy);
            w.Body.Children.Add(line);
        }
        (List<HostEntry>, DuplicatePolicy)? result = null;
        import = w.AddButton(L.T("Importuj"), async () =>
        {
            if (!await UnlockedForSave(w)) return;
            result = (rows.Where(r => r.Box.IsChecked == true).Select(r => r.Item.Host).ToList(), (DuplicatePolicy)Math.Max(0, policy.SelectedIndex));
            w.Close(true);
        }, primary: true);
        w.AddButton(L.T("Anuluj"), () => w.Close(false));
        Count();
        await w.ShowDialog<bool>(owner);
        return result;
    }
}
