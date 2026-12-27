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
    static Grid Form(out Action<string, Control, Control?> row)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("140,*,Auto") };
        row = (label, control, extra) =>
        {
            int r = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var l = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 10, 4), Opacity = 0.75 };
            control.Margin = new Thickness(0, 3);
            Grid.SetRow(l, r);
            Grid.SetRow(control, r);
            Grid.SetColumn(control, 1);
            grid.Children.Add(l);
            grid.Children.Add(control);
            if (extra != null)
            {
                extra.Margin = new Thickness(6, 3, 0, 3);
                Grid.SetRow(extra, r);
                Grid.SetColumn(extra, 2);
                grid.Children.Add(extra);
            }
        };
        return grid;
    }

    static TextBlock Error() => new() { Foreground = Look.Error, IsVisible = false, TextWrapping = TextWrapping.Wrap };

    static void Show(TextBlock error, string text)
    {
        error.Text = text;
        error.IsVisible = true;
    }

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
    static Task<bool> UnlockedForSave(Window w) => Linux.Services.HostsVaultUi.EnsureUnlockedAsync(w);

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

    /// <summary>Nowy albo edytowany host; null = anulowano. Wynik jest kopią (po <see cref="HostEdit.Prepare"/>).</summary>
    /// <summary>
    /// Okno hosta → „Klucze serwerów…”: zaufane klucze SSH i certyfikaty FTPS z przyciskiem „Zapomnij”.
    /// Zmienia edytowaną kopię hosta - do bazy trafia po „Zapisz” w oknie hosta.
    /// </summary>
    static async Task ServerKeys(Window owner, HostEntry h)
    {
        var w = new DialogWindow(L.T("Klucze serwerów"), 640);
        w.Body.Children.Add(Look.Text(L.T("Odciski zapamiętane przy pierwszym połączeniu. Zapomnij wpis tylko wtedy, gdy wiesz, że serwer zmienił klucz albo certyfikat (np. po reinstalacji) - przy następnym połączeniu znowu zobaczysz odcisk do sprawdzenia."), 12, muted: true));
        w.Body.Children.Add(Look.Text(L.T("Explorer3000 (pliki SFTP/FTPS, instalacja kluczy)"), 14, bold: true));
        w.Body.Children.Add(Look.Text(L.T("Zmiany wchodzą po „Zapisz” w oknie hosta."), 12, muted: true));
        var listBox = new StackPanel { Spacing = 8 };
        w.Body.Children.Add(listBox);

        Grid Row(string where, string what, string fingerprint, Func<Task> forget)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            var text = new StackPanel { Spacing = 2 };
            text.Children.Add(Look.Text(where, 13, bold: true));
            text.Children.Add(Look.Text(what, 12, muted: true));
            text.Children.Add(new TextBox { Text = fingerprint, IsReadOnly = true, AcceptsReturn = true, FontFamily = new Avalonia.Media.FontFamily("monospace"), FontSize = 12 });
            grid.Children.Add(text);
            var b = Look.Button(L.T("Zapomnij"), async () => await forget());
            b.Margin = new Thickness(10, 0, 0, 0);
            b.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
            Grid.SetColumn(b, 1);
            grid.Children.Add(b);
            return grid;
        }

        void Fill()
        {
            listBox.Children.Clear();
            var keys = HostEdit.TrustedServerKeys(h);
            if (keys.Count == 0) listBox.Children.Add(Look.Text(L.T("Brak zapamiętanych kluczy i certyfikatów."), 13, muted: true));
            foreach (var k in keys)
                listBox.Children.Add(Row(k.Where, k.What, k.Fingerprint, async () =>
                {
                    if (!await Dialogs.Confirm(w, L.T("Klucze serwerów"), L.T($"Zapomnieć: {k.What}\n{k.Where}\n{k.Fingerprint}\n\n") +
                            L.T("Przy następnym połączeniu trzeba będzie ponownie sprawdzić odcisk."), L.T("Zapomnij"), L.T("Anuluj"))) return;
                    k.Forget();
                    Fill();
                }));
        }
        Fill();

        // Terminal SSH: systemowe ssh i jego known_hosts (odczyt i usuwanie przez ssh-keygen).
        var sshTargets = h.Methods.Where(m => m.Kind == HostMethodKind.Ssh).GroupBy(m => h.PortFor(m))
            .Select(g => (Methods: string.Join(", ", g.Select(m => m.DisplayName).Distinct()), Port: g.Key)).ToList();
        var systemBox = new StackPanel { Spacing = 8 };
        var keygen = Explorer3000.Linux.Services.Desktop.Which("ssh-keygen");
        var address = h.Address;
        async Task FillSystem()
        {
            systemBox.Children.Clear();
            if (keygen == null)
            {
                systemBox.Children.Add(Look.Text(L.T($"Nie znaleziono ssh-keygen (pakiet {SystemPackages.OpenSshClient.Name(SystemPackages.Current)}) - nie da się odczytać known_hosts."), 13, muted: true));
                return;
            }
            systemBox.Children.Add(Look.Text(L.T("Sprawdzanie…"), 13, muted: true));
            var found = await Task.Run(() => sshTargets.Select(t =>
            {
                List<(string Type, string Fingerprint)>? keys;
                try { keys = SshCommand.KnownHostKeys(keygen, address, t.Port); }
                catch { keys = null; }
                return (t.Methods, t.Port, Keys: keys);
            }).ToList());
            systemBox.Children.Clear();
            foreach (var t in found)
            {
                var (methods, port, keys) = (t.Methods, t.Port, t.Keys);
                var name = SshCommand.KnownHostsName(address, port);
                var where = $"{methods} · {name}";
                if (keys == null || keys.Count == 0)
                {
                    systemBox.Children.Add(Look.Text(L.T($"{where}: brak wpisu - przy pierwszym połączeniu ssh zapyta o odcisk."), 13, muted: true));
                    continue;
                }
                var all = string.Join("\n", keys.Select(k => $"{k.Type} {k.Fingerprint}"));
                var label = keys.Count == 1 ? L.T($"Klucz serwera ({keys[0].Type})") : L.T($"Klucze serwera ({keys.Count}: {string.Join(", ", keys.Select(k => k.Type))})");
                systemBox.Children.Add(Row(where, label, all, async () =>
                {
                    if (!await Dialogs.Confirm(w, L.T("Klucze serwerów"), L.T($"Usunąć z known_hosts wszystkie klucze „{name}”?\n{all}\n\n") +
                            L.T("Działa od razu, także dla ssh poza Explorer3000. Przy następnym połączeniu ssh zapyta o odcisk."), L.T("Usuń"), L.T("Anuluj"))) return;
                    var error = await Task.Run(() => SshCommand.ForgetKnownHost(keygen, address, port));
                    if (error != null) await Dialogs.Info(w, L.T("Klucze serwerów"), L.T($"Nie udało się usunąć wpisu:\n{error}"));
                    else App.Ops.Status(L.T($"Usunięto klucze {name} z known_hosts"));
                    await FillSystem();
                }));
            }
        }
        if (sshTargets.Count > 0)
        {
            w.Body.Children.Add(Look.Text(L.T("Terminal SSH (known_hosts systemu)"), 14, bold: true));
            w.Body.Children.Add(Look.Text(L.T("Terminal używa systemowego ssh i pliku ~/.ssh/known_hosts. Zapomnienie działa od razu (ssh-keygen -R, kopia w known_hosts.old)."), 12, muted: true));
            w.Body.Children.Add(systemBox);
            w.Opened += async (_, _) => await FillSystem();
        }

        w.AddButton(L.T("Zapomnij wszystkie w Explorer3000"), async () =>
        {
            var keys = HostEdit.TrustedServerKeys(h);
            if (keys.Count == 0 || !await Dialogs.Confirm(w, L.T("Klucze serwerów"),
                    L.T($"Zapomnieć wszystkie klucze i certyfikaty zapamiętane przez Explorer3000 dla tego hosta ({keys.Count})?"), L.T("Zapomnij"), L.T("Anuluj"))) return;
            foreach (var k in keys) k.Forget();
            Fill();
        });
        w.AddButton(L.T("Zamknij"), () => w.Close(true), primary: true);
        await w.ShowDialog<bool>(owner);
    }

    public static async Task<HostEntry?> EditHost(Window owner, HostEntry host, bool isNew, IEnumerable<string> groups, string? selectMethodId = null)
    {
        var h = host.Clone();
        var before = isNew ? null : host.Clone();
        var w = new DialogWindow(isNew ? L.T("Nowy host") : "Host", 600);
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
        var grid = Form(out var row);
        row(L.T("Nazwa"), name, null);
        row(L.T("Adres"), address, null);
        row(L.T("Grupa"), group, null);
        row(L.T("Użytkownik"), user, null);
        row(L.T("Plik klucza"), key, keyButtons);
        if (HostEdit.MissingKeyNote(h.KeyPath) is { } missing)
        {
            // Zostaje w oknie do końca (najwyżej niewidoczna), żeby okno nie zmieniało rozmiaru.
            var note = new TextBlock { Text = missing, FontSize = 12, Foreground = Look.Warning, TextWrapping = TextWrapping.Wrap };
            row("", note, null);
            Grid.SetColumnSpan(note, 2); // także pod przyciskami obok pola: mniej wierszy
            key.TextChanged += (_, _) => note.Opacity = HostEdit.MissingKeyNote(key.Text) != null ? 1 : 0;
        }
        row(L.T("Notatki"), notes, null);

        var list = new ListBox { Height = 184 }; // 4 sposoby naraz, przy 5+ przewijanie
        void Refresh(int select)
        {
            list.ItemsSource = h.Methods.Select(m =>
            {
                var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
                line.Children.Add(Look.Text(m.DisplayName, 13, bold: true));
                line.Children.Add(Look.Text(HostEdit.Describe(h, m), 12, muted: true));
                if (HostEdit.DefaultBadge(h, m) is { } badge)
                {
                    var star = Look.Text(badge, 12, muted: !m.IsDefault);
                    if (m.IsDefault) star.Foreground = Look.Accent;
                    line.Children.Add(star);
                }
                return line;
            }).ToList();
            if (h.Methods.Count > 0) list.SelectedIndex = Math.Clamp(select, 0, h.Methods.Count - 1);
        }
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
                if (await Linux.Services.HostLaunch.ShowSettingsAsync(w)) Refresh(list.SelectedIndex);
            };
            addMenu.Items.Add(manage);
            addMenu.Open(add);
        };
        var buttons = new WrapPanel();
        void Btn(Control b)
        {
            b.Margin = new Thickness(0, 0, 6, 6);
            buttons.Children.Add(b);
        }
        Btn(add);
        Btn(Look.Button(L.T("Edytuj…"), async () => await EditSelected()));
        Btn(Look.Button(L.T("Usuń"), () =>
        {
            int i = list.SelectedIndex;
            if (i < 0 || i >= h.Methods.Count) return;
            h.Methods.RemoveAt(i);
            Refresh(i);
        }));
        void Move(int d)
        {
            int i = list.SelectedIndex, j = i + d;
            if (i < 0 || j < 0 || j >= h.Methods.Count) return;
            (h.Methods[i], h.Methods[j]) = (h.Methods[j], h.Methods[i]);
            Refresh(j);
        }
        Btn(Look.Button(L.T("W górę"), () => Move(-1)));
        Btn(Look.Button(L.T("W dół"), () => Move(1)));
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
        Btn(serverKeys);
        var forget = Look.Button(L.T("Zapomnij hasło"), async () =>
        {
            int i = list.SelectedIndex;
            if (i < 0 || i >= h.Methods.Count) return;
            var m = h.Methods[i];
            if (!await Linux.Services.HostActions.CanForgetPasswordAsync(h, m))
            {
                await Dialogs.Info(w, L.T("Zapomnij hasło"), L.T($"Sposób „{m.DisplayName}” nie ma zapamiętanego hasła."));
                return;
            }
            Linux.Services.HostActions.ForgetPassword(h, m);
            await Dialogs.Info(w, L.T("Zapomnij hasło"), L.T($"Zapomniano hasło: {m.DisplayName}. Przy następnym połączeniu program zapyta o nie od nowa."));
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
        w.Body.Children.Add(Look.Text(L.T("Sposoby połączenia"), 13, bold: true));
        w.Body.Children.Add(Look.Framed(list));
        w.Body.Children.Add(buttons);
        w.Body.Children.Add(Look.Text(App.Hosts?.IsEncrypted == true
            ? L.T("Kliknięcie hosta w pasku otwiera sposób oznaczony ★. Bez wybranego („automatycznie”) to pliki, a bez nich terminal SSH; inne sposoby są w menu hosta (prawy klik). Hasła podasz przy połączeniu (zapamiętane trafiają do bazy hostów zaszyfrowanej hasłem głównym).")
            : L.T("Kliknięcie hosta w pasku otwiera sposób oznaczony ★. Bez wybranego („automatycznie”) to pliki, a bez nich terminal SSH; inne sposoby są w menu hosta (prawy klik). Hasła podasz przy połączeniu (zapamiętane trafiają do pęku kluczy systemu, nigdy do pliku hostów)."), 12, muted: true));
        var error = Error();
        w.Body.Children.Add(error);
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
            HostEdit.Prepare(h, before);
            // Instalacja klucza z tego okna zapisała w bazie zaufany klucz serwera - „Zapisz” go nie usuwa.
            if (before != null && App.Hosts.Database.Hosts.FirstOrDefault(x => x.Id == h.Id) is { } stored) HostEdit.KeepLearnedTrust(h, before, stored);
            if (HostEdit.Problem(h, before) is { } problem)
            {
                Show(error, problem);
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
    static readonly RemoteProtocol[] Protocols = [RemoteProtocol.Sftp, RemoteProtocol.Ftps, RemoteProtocol.Ftp, RemoteProtocol.WebDav, RemoteProtocol.WebDavHttp];

    /// <summary>Jeden sposób połączenia; null = anulowano. Pola zależne od rodzaju; port i logowanie jak w oknie połączenia.</summary>
    /// <param name="extras">Z menu sposobu w pasku: pokazuje „Usuń połączenie”, „Zapomnij hasło” i „domyślny”; wynik trafia do tego obiektu.</param>
    public static async Task<HostMethod?> EditMethod(Window owner, HostMethod method, HostEntry host, bool isNew, string? title = null, MethodExtras? extras = null)
    {
        var m = method.Clone();
        var c = m.Connection ?? new RemoteConnection();
        var w = new DialogWindow(title ?? (isNew ? L.T("Nowy sposób połączenia") : L.T("Sposób połączenia")), 560);
        var kind = new ComboBox { ItemsSource = Kinds.Select(k => HostMethod.KindChoiceName(k)).ToList(), SelectedIndex = Array.IndexOf(Kinds, m.Kind), HorizontalAlignment = HorizontalAlignment.Stretch };
        var name = new TextBox { Text = m.Name ?? "", PlaceholderText = L.T("puste = nazwa rodzaju") };
        var port = new TextBox { Width = 90, HorizontalAlignment = HorizontalAlignment.Left };
        var portHint = Look.Text("", 12, muted: true);
        portHint.VerticalAlignment = VerticalAlignment.Center;
        var portLine = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        portLine.Children.Add(port);
        portLine.Children.Add(portHint);
        var user = new TextBox { Text = m.User ?? "", PlaceholderText = host.User.Length > 0 ? L.T($"puste = użytkownik hosta ({host.User})") : L.T("puste = użytkownik hosta") };
        var protocol = new ComboBox
        {
            ItemsSource = new[] { "SFTP (SSH)", L.T("FTPS (FTP z szyfrowaniem TLS)"), L.T("FTP (bez szyfrowania)"),
                L.T("WebDAV (HTTPS - Nextcloud, Synology…)"), L.T("WebDAV po HTTP (bez szyfrowania)") },
            SelectedIndex = Array.IndexOf(Protocols, c.Protocol), HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var implicitTls = new CheckBox { Content = L.T("FTPS niejawne (TLS od razu, zwykle port 990)"), IsChecked = c.FtpsImplicit, Margin = new Thickness(0, 4, 0, 0) };
        // Pozycje jak RemoteConnection.AuthChoices: automatycznie, agent, klucz z pliku (te trzy tylko SFTP), hasło, anonimowo (bez SFTP).
        var authItems = RemoteConnection.AuthChoices.Select(a => new ComboBoxItem { Content = RemoteConnection.AuthName(a) }).ToArray();
        var auth = new ComboBox { ItemsSource = authItems, SelectedIndex = Math.Max(0, Array.IndexOf(RemoteConnection.AuthChoices, c.Auth)), HorizontalAlignment = HorizontalAlignment.Stretch };
        RemoteAuth Auth() => RemoteConnection.AuthChoices[Math.Max(0, auth.SelectedIndex)];
        // Plik klucza sposobu (pusty = klucz hosta, a przy „Automatycznie” - agent i klucze z ~/.ssh).
        var keyFile = new TextBox { Text = m.KeyPath ?? "" };
        var keyBrowse = new Button { Content = L.T("Przeglądaj…") };
        ToolTip.SetTip(keyBrowse, L.T("Wybierz plik klucza prywatnego (zwykle w ~/.ssh)"));
        // Co ssh wie o tym adresie (~/.ssh/config) i stan agenta SSH - widać, skąd program weźmie klucz.
        var sshInfo = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Look.Muted, IsVisible = false, MinHeight = 32 };
        var start = new TextBox { Text = c.StartPath, PlaceholderText = L.T("puste = katalog domowy") };
        var url = new TextBox { Text = m.Url ?? "", PlaceholderText = L.T("puste = ") + "https://" + host.Address };
        var share = new TextBox { Text = m.Share ?? "", PlaceholderText = L.T("np. dane albo dane/zdjęcia; puste = lista udziałów serwera") };
        var program = new TextBox { Text = m.Program ?? "" };
        var args = new TextBox { Text = m.Arguments ?? "" };
        var ftpWarning = new TextBlock
        {
            Text = L.T("FTP bez szyfrowania: hasło i pliki idą przez sieć jawnym tekstem i każdy po drodze może je odczytać. Jeśli serwer to umie (np. TrueNAS), wybierz FTPS albo SFTP."),
            TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Look.Warning,
        };
        // WebDAV: gdzie wpisać ścieżkę (Nextcloud…) i ostrzeżenie dla zwykłego HTTP.
        var davHint = new TextBlock { Text = WebDavHints.PathHint, TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Look.Muted };
        var httpWarning = new TextBlock { Text = WebDavHints.HttpWarning, TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Look.Warning };

        // RDP / VNC / własny: program z „Programy połączeń” (rodzaj), domyślny z ustawień albo wpisany w sposobie.
        var original = method.Clone();
        const string missingTag = "missing", legacyTag = "legacy";
        var launch = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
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
        var launchGrid = Form(out var lrow);
        lrow(L.T("Program"), launch, manageLaunchers);

        var common = Form(out var row);
        row(L.T("Rodzaj"), kind, null);
        var commonRest = Form(out row);
        row(L.T("Nazwa (opcjonalna)"), name, null);
        row(L.T("Port"), portLine, null);
        row(L.T("Użytkownik"), user, null);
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
        var sshGrid = Form(out var srow);
        srow(L.T("Logowanie"), sshAuth, null);
        var filesGrid = Form(out var frow);
        var detect = new Button { Content = L.T("Wykryj"), VerticalAlignment = VerticalAlignment.Top };
        ToolTip.SetTip(detect, L.T("Sprawdza, jaka usługa działa na podanym porcie hosta (bez logowania), i ustawia protokół"));
        var detectResult = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Look.Muted, IsVisible = false, Margin = new Thickness(0, 4, 0, 0) };
        detect.Click += async (_, _) =>
        {
            int p = int.TryParse(port.Text?.Trim(), out var v) && v is > 0 and < 65536 ? v : DefaultFor(Kind());
            var address = host.Address.Trim();
            detectResult.IsVisible = true;
            if (address.Length == 0)
            {
                detectResult.Text = L.T("Najpierw wpisz adres hosta.");
                return;
            }
            detect.IsEnabled = false;
            detectResult.Text = L.T($"Sprawdzam port {p}…");
            try
            {
                var r = await RemoteProbe.DetectAsync(address, p);
                var current = new RemoteConnection { Protocol = Protocol(), FtpsImplicit = Implicit() };
                if (RemoteProbe.SuggestFor(r, current) is { } s)
                {
                    protocol.SelectedIndex = Array.IndexOf(Protocols, s.Protocol);
                    implicitTls.IsChecked = s.FtpsImplicit;
                    port.Text = p.ToString(); // zmiana protokołu nie może podmienić sprawdzonego portu na domyślny
                    detectResult.Text = L.T($"Na porcie {p} działa {r.Describe()}. Ustawiono: {s.Name}.");
                }
                else detectResult.Text = L.T($"Na porcie {p} jest {r.Describe()}. To nie wygląda na serwer plików - sprawdź port.");
            }
            catch (Exception ex)
            {
                detectResult.Text = L.T($"Nie udało się sprawdzić portu: {ex.Message}");
            }
            finally
            {
                detect.IsEnabled = true;
            }
        };
        frow(L.T("Protokół"), new StackPanel { Children = { protocol, implicitTls, detectResult } }, detect);
        frow(L.T("Logowanie"), auth, null);
        var keyRow = Form(out var krow);
        krow(L.T("Plik klucza"), keyFile, keyBrowse);
        frow(L.T("Folder startowy"), start, null);
        var filesBox = new StackPanel { Spacing = 8 };
        filesBox.Children.Add(filesGrid);
        filesBox.Children.Add(keyRow);
        filesBox.Children.Add(sshInfo);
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
            if (key == null)
            {
                sshInfo.IsVisible = false;
                return;
            }
            if (key == sshInfoFor)
            {
                sshInfo.IsVisible = !string.IsNullOrEmpty(sshInfo.Text);
                return;
            }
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
            sshInfo.IsVisible = Kind() == HostMethodKind.Files && Protocol() == RemoteProtocol.Sftp;
        }
        filesBox.Children.Add(ftpWarning);
        filesBox.Children.Add(davHint);
        filesBox.Children.Add(httpWarning);
        // Zwykły FTP: okno samo sprawdza port (bez logowania); serwer z AUTH TLS = podpowiedź i „Przełącz na FTPS”.
        var ftpWarningText = ftpWarning.Text;
        var toFtps = new Button { Content = L.T("Przełącz na FTPS"), IsVisible = false };
        filesBox.Children.Add(toFtps);
        toFtps.Click += (_, _) =>
        {
            int p = int.TryParse(port.Text?.Trim(), out var v) && v is > 0 and < 65536 ? v : DefaultFor(Kind());
            protocol.SelectedIndex = Array.IndexOf(Protocols, RemoteProtocol.Ftps);
            implicitTls.IsChecked = false;
            port.Text = p.ToString(); // ten sam port, tylko z szyfrowaniem
        };
        string? tlsChecked = null;
        async void CheckFtpTls()
        {
            bool ftp = Kind() == HostMethodKind.Files && Protocol() == RemoteProtocol.Ftp;
            int p = int.TryParse(port.Text?.Trim(), out var v) && v is > 0 and < 65536 ? v : DefaultFor(Kind());
            var address = host.Address.Trim();
            var key = ftp && address.Length > 0 ? $"{address}|{p}" : null;
            if (key == null)
            {
                toFtps.IsVisible = false;
                ftpWarning.Text = ftpWarningText;
            }
            if (key == null || key == tlsChecked) return;
            tlsChecked = key;
            toFtps.IsVisible = false;
            ftpWarning.Text = ftpWarningText;
            ProbeResult r;
            try { r = await RemoteProbe.DetectAsync(address, p); }
            catch { return; }
            if (tlsChecked != key || Protocol() != RemoteProtocol.Ftp || r.Service != ProbedService.FtpWithTls) return;
            ftpWarning.Text = L.T($"Uwaga: wybrano FTP bez szyfrowania, a serwer na porcie {p} obsługuje FTPS - hasło i pliki pójdą jawnym tekstem. Pewnie chodziło o FTPS.");
            toFtps.IsVisible = true;
        }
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
        var webGrid = Form(out var wrow);
        wrow(L.T("Adres strony"), url, null);
        var smbGrid = Form(out var brow);
        brow(L.T("Udział"), share, null);
        var smbBox = new StackPanel { Spacing = 6 };
        smbBox.Children.Add(smbGrid);
        smbBox.Children.Add(Look.Text(L.T("Otwiera smb://adres/udział w panelu (przez gvfs, jak menedżer plików). Hasło pamięta pęk kluczy systemu po pierwszym logowaniu."), 12, muted: true));
        var browse = new Button { Content = L.T("Przeglądaj…") };
        var customGrid = Form(out var crow);
        crow(L.T("Program"), program, browse);
        crow(L.T("Argumenty"), args, null);
        var customBox = new StackPanel { Spacing = 6 };
        customBox.Children.Add(customGrid);
        customBox.Children.Add(Look.Text(L.T("Zmienne w argumentach: {host} i {address} (adres), {name} (nazwa hosta), {port}, {user}, {key} (plik klucza)."), 12, muted: true));
        browse.Click += async (_, _) =>
        {
            if (await PickFile(w, L.T("Wybierz program"), null) is { } p) program.Text = p;
        };

        void UpdateAll()
        {
            var k = Kind();
            bool sftp = Protocol() == RemoteProtocol.Sftp;
            for (int i = 0; i < authItems.Length; i++) authItems[i].IsEnabled = RemoteConnection.AuthAllowed(Protocol(), RemoteConnection.AuthChoices[i]);
            if (auth.SelectedIndex < 0 || !authItems[auth.SelectedIndex].IsEnabled)
                auth.SelectedIndex = Array.IndexOf(RemoteConnection.AuthChoices, RemoteConnection.DefaultAuth(Protocol()));
            keyRow.IsVisible = sftp && Auth() is RemoteAuth.Key or RemoteAuth.Auto;
            keyFile.PlaceholderText = host.KeyPath != null ? L.T($"puste = klucz hosta ({Path.GetFileName(host.KeyPath)})")
                : Auth() == RemoteAuth.Auto ? L.T("puste = klucze z agenta i ~/.ssh") : L.T("wybierz plik klucza prywatnego");
            ShowSshInfo();
            implicitTls.IsVisible = Protocol() == RemoteProtocol.Ftps;
            ftpWarning.IsVisible = Protocol() == RemoteProtocol.Ftp;
            davHint.IsVisible = RemoteConnection.IsWebDav(Protocol());
            httpWarning.IsVisible = Protocol() == RemoteProtocol.WebDavHttp;
            start.PlaceholderText = RemoteConnection.IsWebDav(Protocol()) ? L.T("np. /remote.php/dav/files/jan albo cały adres https://…") : L.T("puste = katalog domowy");
            filesBox.IsVisible = k == HostMethodKind.Files;
            webGrid.IsVisible = k == HostMethodKind.Web;
            smbBox.IsVisible = k == HostMethodKind.Smb;
            port.IsEnabled = k != HostMethodKind.Smb; // adres udziału nie ma portu
            sshGrid.IsVisible = k == HostMethodKind.Ssh;
            launchGrid.IsVisible = k is HostMethodKind.Custom or HostMethodKind.Rdp or HostMethodKind.Vnc;
            customBox.IsVisible = k == HostMethodKind.Custom && LaunchTag() == null;
            portHint.Text = DefaultFor(k) > 0 ? L.T($"domyślnie {DefaultFor(k)}") : "";
            CheckFtpTls();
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
        };
        launch.SelectionChanged += (_, _) =>
        {
            if (!fillingLaunch) FollowDefaultPort();
        };
        manageLaunchers.Click += async (_, _) =>
        {
            var keep = LaunchTag();
            if (!await Linux.Services.HostLaunch.ShowSettingsAsync(w)) return;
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
        protocol.SelectionChanged += (_, _) => FollowPort();
        implicitTls.IsCheckedChanged += (_, _) => FollowPort();
        auth.SelectionChanged += (_, _) => UpdateAll();
        ToolTip.SetTip(auth, L.T("Automatycznie: jak ssh i Dolphin - ~/.ssh/config, klucze z agenta SSH, klucze z ~/.ssh, na końcu hasło. Hasła do kluczy i hasła kont nie trafiają do plików programu."));
        UpdateAll();

        w.Body.Children.Add(common);
        w.Body.Children.Add(launchGrid);
        w.Body.Children.Add(commonRest);
        w.Body.Children.Add(sshGrid);
        w.Body.Children.Add(filesBox);
        w.Body.Children.Add(smbBox);
        w.Body.Children.Add(webGrid);
        w.Body.Children.Add(customBox);
        w.Reserve(filesBox, keyRow, sshInfo, ftpWarning); // najwyższy z rodzajów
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
                if (!await Dialogs.Confirm(w, L.T("Usuń połączenie"), L.T($"Usunąć sposób połączenia „{method.DisplayName}” z hosta {host.DisplayName}?"))) return;
                extras.Removed = true;
                w.Close(true);
            }));
            if (method.Kind is HostMethodKind.Files or HostMethodKind.Rdp)
            {
                Button? forget = null;
                forget = Look.Button(L.T("Zapomnij hasło"), async () =>
                {
                    Linux.Services.HostActions.ForgetPassword(host, method);
                    forget!.IsEnabled = false;
                    await Dialogs.Info(w, L.T("Zapomnij hasło"), L.T($"Zapomniano hasło: {method.DisplayName}. Przy następnym połączeniu program zapyta o nie od nowa."));
                });
                ToolTip.SetTip(forget, L.T("Usuwa zapamiętane hasło zaznaczonego sposobu połączenia (pliki: hasło albo hasło klucza, pulpit zdalny: hasło RDP)"));
                forget.IsEnabled = false;
                _ = Task.Run(async () =>
                {
                    bool can = await Linux.Services.HostActions.CanForgetPasswordAsync(host, method);
                    Avalonia.Threading.Dispatcher.UIThread.Post(() => forget.IsEnabled = can);
                });
                actions.Children.Add(forget);
            }
            w.Body.Children.Add(actions);
        }
        var error = Error();
        w.Body.Children.Add(error);
        bool saved = false;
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
                    Show(error, L.T("Port musi być liczbą od 1 do 65535 (albo pusty = domyślny)."));
                    return;
                }
                portValue = p;
            }
            var k = Kind();
            if (k == HostMethodKind.Custom && LaunchTag() == null && (program.Text ?? "").Trim().Length == 0)
            {
                Show(error, L.T("Podaj program albo wybierz rodzaj z listy „Program”."));
                return;
            }
            var kf = SshConfig.Expand(keyFile.Text ?? "");
            if (k == HostMethodKind.Files && Protocol() == RemoteProtocol.Sftp && Auth() is RemoteAuth.Key or RemoteAuth.Auto)
            {
                if (Auth() == RemoteAuth.Key && kf.Length == 0 && host.KeyPath == null)
                {
                    Show(error, L.T("Wskaż plik klucza prywatnego albo wybierz logowanie „Automatycznie” lub „Agent SSH”."));
                    return;
                }
                if (HostEdit.MethodKeyProblem(kf, original.KeyPath) is { } keyProblem)
                {
                    Show(error, keyProblem);
                    return;
                }
            }
            var u = (user.Text ?? "").Trim();
            // Ta sama reguła co przy uruchamianiu: RDP dopuszcza spacje w środku (konta typu „Jan Kowalski”).
            if (HostCommand.CheckUser(u, required: false, allowSpaces: k is HostMethodKind.Rdp or HostMethodKind.Smb) is { } userProblem)
            {
                Show(error, userProblem);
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
        var list = new StackPanel { Spacing = 4 };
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
            rows.Add((item, box));
            list.Children.Add(box);
        }
        w.Body.Children.Add(new ScrollViewer { Content = list, MaxHeight = 380 });
        var all = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        all.Children.Add(Look.Button(L.T("Zaznacz wszystkie"), () => { foreach (var (_, b) in rows) b.IsChecked = true; }));
        all.Children.Add(Look.Button(L.T("Odznacz wszystkie"), () => { foreach (var (_, b) in rows) b.IsChecked = false; }));
        w.Body.Children.Add(all);
        var policy = new ComboBox { ItemsSource = new[] { L.T("Pomiń"), L.T("Zastąp"), L.T("Zachowaj oba") }, SelectedIndex = 0, MinWidth = 180 };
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
        w.AddButton(L.T("Importuj"), async () =>
        {
            if (!await UnlockedForSave(w)) return;
            result = (rows.Where(r => r.Box.IsChecked == true).Select(r => r.Item.Host).ToList(), (DuplicatePolicy)Math.Max(0, policy.SelectedIndex));
            w.Close(true);
        }, primary: true);
        w.AddButton(L.T("Anuluj"), () => w.Close(false));
        await w.ShowDialog<bool>(owner);
        return result;
    }
}
