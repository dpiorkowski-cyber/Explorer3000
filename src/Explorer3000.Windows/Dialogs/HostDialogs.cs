using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Explorer3000.Models;
using Explorer3000.Services;
using Microsoft.Win32;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using ListBox = System.Windows.Controls.ListBox;
using MessageBox = System.Windows.MessageBox;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;

namespace Explorer3000.Dialogs;

/// <summary>
/// Host z sekcji „Hosty”: nazwa, adres, grupa, użytkownik, klucz, notatki i lista sposobów połączenia
/// (terminal SSH, pliki SFTP/FTP/FTPS, RDP, VNC, WWW, własny program). Haseł tu nie ma.
/// </summary>
public sealed class HostDialog : DialogBase
{
    readonly HostEntry _h;
    readonly HostEntry? _before;
    readonly TextBox _name = new();
    readonly TextBox _address = new();
    readonly ComboBox _group = new() { IsEditable = true };
    readonly TextBox _user = new();
    readonly TextBox _key = new();
    readonly TextBox _notes = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 52, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    readonly ListBox _methods = new() { Height = 184 }; // 4 sposoby naraz, przy 5+ przewijanie

    public HostEntry Result => _h;

    /// <param name="selectMethodId">Sposób zaznaczony na liście (menu sposobu w pasku → „Edytuj host…”); null = pierwszy.</param>
    public HostDialog(HostEntry host, bool isNew, IEnumerable<string> groups, string? selectMethodId = null) : base(isNew ? L.T("Nowy host") : "Host", 600)
    {
        _h = host.Clone();
        _before = isNew ? null : host.Clone();
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;

        _name.Text = _h.Name;
        _address.Text = _h.Address;
        foreach (var g in groups) _group.Items.Add(g);
        _group.Text = _h.Group;
        _user.Text = _h.User;
        _key.Text = _h.KeyPath ?? "";
        _notes.Text = _h.Notes;

        var grid = RemoteUi.Form(out var row);
        row(L.T("Nazwa"), _name, null);
        row(L.T("Adres"), _address, null);
        row(L.T("Grupa"), _group, null);
        row(L.T("Użytkownik"), _user, null);
        var keyButtons = new StackPanel { Orientation = Orientation.Horizontal };
        var browse = new Button { Content = L.T("Przeglądaj…") };
        var keys = new Button { Content = L.T("Klucze…"), Margin = new Thickness(6, 0, 0, 0), ToolTip = L.T("Klucze SSH: nowy, import, eksport, instalacja na serwerze") };
        keyButtons.Children.Add(browse);
        keyButtons.Children.Add(keys);
        row(L.T("Plik klucza"), _key, keyButtons);
        if (HostEdit.MissingKeyNote(_h.KeyPath) is { } missing)
        {
            // Zostaje w oknie do końca (najwyżej niewidoczna), żeby okno nie zmieniało rozmiaru.
            var note = new TextBlock { Text = missing, FontSize = 12, Foreground = Look.Warning, TextWrapping = TextWrapping.Wrap };
            row("", note, null);
            Grid.SetColumnSpan(note, 2); // także pod przyciskami obok pola: mniej wierszy
            _key.TextChanged += (_, _) => note.Opacity = HostEdit.MissingKeyNote(_key.Text) != null ? 1 : 0;
        }
        row(L.T("Notatki"), _notes, null);
        _address.ToolTip = L.T("Nazwa DNS albo adres IP, bez portu (port ma każdy sposób połączenia)");
        _group.ToolTip = L.T("Ukośnik tworzy podgrupę, np. Klienci/ACME");
        _key.ToolTip = L.T("Klucz prywatny SSH dla terminala i plików SFTP (puste = bez klucza)");

        browse.Click += (_, _) =>
        {
            var dlg = new OpenFileDialog { Title = L.T("Wybierz klucz prywatny"), Filter = L.T("Wszystkie pliki|*.*"), InitialDirectory = Directory.Exists(SshKeys.Folder) ? SshKeys.Folder : "" };
            if (dlg.ShowDialog(this) == true) _key.Text = dlg.FileName;
        };
        keys.Click += (_, _) =>
        {
            // Zapisany host jest od razu zaznaczony w oknie instalacji klucza.
            bool saved = !App.Hosts.IsLocked && App.Hosts.Database.Hosts.Any(x => x.Id == _h.Id);
            var dlg = new SshKeysDialog(saved ? _h.Id : null, pick: true, selectPath: _key.Text.Trim().Length > 0 ? _key.Text.Trim() : null) { Owner = this };
            if (dlg.ShowDialog() != true || dlg.SelectedKeyPath == null) return;
            _key.Text = dlg.SelectedKeyPath;
            // Jak w oknie połączenia: wybrany klucz = logowanie kluczem dla plików SFTP.
            HostEdit.PasswordToKey(_h, _user.Text);
            RefreshMethods(_methods.SelectedIndex);
        };

        var methodsTitle = Label(L.T("Sposoby połączenia"), size: 13);
        methodsTitle.FontWeight = FontWeights.SemiBold;
        methodsTitle.Margin = new Thickness(0, 12, 0, 4);
        _methods.MouseDoubleClick += (_, _) => EditMethod();
        var buttons = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        var add = Small(L.T("Dodaj ▾"), () => { });
        add.Click += (_, _) => ShowAddMenu(add);
        buttons.Children.Add(add);
        buttons.Children.Add(Small(L.T("Edytuj…"), EditMethod));
        buttons.Children.Add(Small(L.T("Usuń"), RemoveMethod));
        buttons.Children.Add(Small(L.T("W górę"), () => MoveMethod(-1)));
        buttons.Children.Add(Small(L.T("W dół"), () => MoveMethod(1)));
        var setDefault = Small(L.T("Domyślny"), () =>
        {
            if (Selected is not { } m) return;
            HostEdit.SetDefault(_h, m);
            RefreshMethods(_methods.SelectedIndex);
        });
        setDefault.ToolTip = L.T("Kliknięcie hosta w pasku otworzy zaznaczony sposób. Ponowne kliknięcie przy domyślnym wraca do wyboru automatycznego.");
        buttons.Children.Add(setDefault);
        var serverKeys = Small(L.T("Klucze serwerów…"), () =>
        {
            new ServerKeysDialog(_h) { Owner = this }.ShowDialog();
            RefreshMethods(_methods.SelectedIndex);
        });
        serverKeys.ToolTip = L.T("Zaufane klucze serwerów SSH i certyfikaty FTPS tego hosta: podgląd odcisków i zapominanie (np. po reinstalacji serwera)");
        buttons.Children.Add(serverKeys);
        var forget = Small(L.T("Zapomnij hasło"), () =>
        {
            if (Selected is not { } m) return;
            if (!HostActions.CanForgetPassword(_h, m))
            {
                MessageBox.Show(this, L.T($"Sposób „{m.DisplayName}” nie ma zapamiętanego hasła."), L.T("Zapomnij hasło"), MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            HostActions.ForgetPassword(_h, m);
            MessageBox.Show(this, L.T($"Zapomniano hasło: {m.DisplayName}. Przy następnym połączeniu program zapyta o nie od nowa."), L.T("Zapomnij hasło"), MessageBoxButton.OK, MessageBoxImage.Information);
        });
        forget.ToolTip = L.T("Usuwa zapamiętane hasło zaznaczonego sposobu połączenia (pliki: hasło albo hasło klucza, pulpit zdalny: hasło RDP)");
        buttons.Children.Add(forget);

        var help = Label(App.Hosts?.IsEncrypted == true
            ? L.T("Kliknięcie hosta w pasku otwiera sposób oznaczony ★. Bez wybranego („automatycznie”) to pliki, a bez nich terminal SSH; inne sposoby są w menu hosta (prawy klik). Hasła podasz przy połączeniu (zapamiętane trafiają do bazy hostów zaszyfrowanej hasłem głównym).")
            : L.T("Kliknięcie hosta w pasku otwiera sposób oznaczony ★. Bez wybranego („automatycznie”) to pliki, a bez nich terminal SSH; inne sposoby są w menu hosta (prawy klik). Hasła podasz przy połączeniu (zapamiętane trafiają do Menedżera poświadczeń Windows, nigdy do pliku hostów)."), secondary: true, size: 12);
        help.Margin = new Thickness(0, 8, 0, 0);

        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        body.Children.Add(grid);
        body.Children.Add(methodsTitle);
        body.Children.Add(Card(_methods));
        body.Children.Add(buttons);
        body.Children.Add(help);
        body.Children.Add(RemoteUi.Footer(L.T("Zapisz"), Save));
        SetBody(body);
        RefreshMethods(Math.Max(0, _h.Methods.FindIndex(x => x.Id == selectMethodId)));
        Loaded += (_, _) =>
        {
            if (selectMethodId != null && _methods.SelectedItem != null)
            {
                _methods.ScrollIntoView(_methods.SelectedItem);
                _methods.Focus();
            }
            else (string.IsNullOrEmpty(_address.Text) ? _address : _name).Focus();
        };
    }

    static Button Small(string text, Action action)
    {
        var b = new Button { Content = text, Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(10, 4, 10, 4) };
        b.Click += (_, _) => action();
        return b;
    }

    void RefreshMethods(int select)
    {
        _methods.Items.Clear();
        foreach (var m in _h.Methods)
        {
            var name = new TextBlock { Text = m.DisplayName, FontWeight = FontWeights.SemiBold };
            name.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            var info = new TextBlock { Text = HostEdit.Describe(_h, m), FontSize = 12, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            info.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            var line = new StackPanel { Orientation = Orientation.Horizontal, Tag = m, Margin = new Thickness(2, 2, 2, 2) };
            line.Children.Add(name);
            line.Children.Add(info);
            if (HostEdit.DefaultBadge(_h, m) is { } badge)
            {
                var star = new TextBlock { Text = badge, FontSize = 12, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                star.SetResourceReference(TextBlock.ForegroundProperty, m.IsDefault ? "AccentTextFillColorPrimaryBrush" : "TextFillColorTertiaryBrush");
                line.Children.Add(star);
            }
            _methods.Items.Add(line);
        }
        if (_h.Methods.Count > 0) _methods.SelectedIndex = Math.Clamp(select, 0, _h.Methods.Count - 1);
    }

    HostMethod? Selected => (_methods.SelectedItem as FrameworkElement)?.Tag as HostMethod;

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

    void ShowAddMenu(FrameworkElement anchor)
    {
        var cm = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };
        foreach (var (kind, protocol, label) in AddKinds)
        {
            var mi = new MenuItem { Header = label };
            mi.Click += (_, _) =>
            {
                var m = new HostMethod { Kind = kind };
                if (kind == HostMethodKind.Files)
                    m.Connection = new RemoteConnection
                    {
                        Protocol = protocol, Port = RemoteConnection.DefaultPort(protocol, false),
                        Auth = protocol == RemoteProtocol.Sftp && _key.Text.Trim().Length > 0 ? RemoteAuth.Key : RemoteConnection.DefaultAuth(protocol),
                    };
                var dlg = new HostMethodDialog(m, CurrentHostForMethods(), isNew: true) { Owner = this };
                if (dlg.ShowDialog() != true) return;
                _h.Methods.Add(dlg.Result);
                RefreshMethods(_h.Methods.Count - 1);
            };
            cm.Items.Add(mi);
        }
        // Własne rodzaje połączeń z „Programy połączeń” (ustawienia tego komputera): sposób trzyma tylko odwołanie.
        var launchers = HostLaunchers.Current?.Launchers ?? new List<HostLauncher>();
        cm.Items.Add(new Separator());
        foreach (var l in launchers)
        {
            var mi = new MenuItem { Header = l.Name, ToolTip = $"{HostLauncher.BaseKindName(l.BaseKind)} · {l.Program} {l.Arguments}" };
            mi.Click += (_, _) =>
            {
                var m = new HostMethod { Kind = HostMethodKind.Custom };
                HostLaunchers.Assign(m, l);
                var dlg = new HostMethodDialog(m, CurrentHostForMethods(), isNew: true) { Owner = this };
                if (dlg.ShowDialog() != true) return;
                _h.Methods.Add(dlg.Result);
                RefreshMethods(_h.Methods.Count - 1);
            };
            cm.Items.Add(mi);
        }
        var manage = new MenuItem { Header = launchers.Count == 0 ? L.T("Własne rodzaje (TightVNC, PuTTY…)…") : L.T("Programy połączeń…") };
        manage.Click += (_, _) =>
        {
            if (HostLaunch.ShowSettings(this)) RefreshMethods(_methods.SelectedIndex);
        };
        cm.Items.Add(manage);
        cm.IsOpen = true;
    }

    /// <summary>Host z bieżącymi polami okna (podpowiedzi w oknie sposobu: użytkownik, adres, klucz).</summary>
    HostEntry CurrentHostForMethods()
    {
        var h = _h.Clone();
        h.Address = _address.Text.Trim();
        h.User = _user.Text.Trim();
        h.KeyPath = _key.Text.Trim().Length > 0 ? _key.Text.Trim() : null;
        return h;
    }

    void EditMethod()
    {
        if (Selected is not { } m) return;
        int i = _h.Methods.IndexOf(m);
        var dlg = new HostMethodDialog(m, CurrentHostForMethods(), isNew: false) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        _h.Methods[i] = dlg.Result;
        RefreshMethods(i);
    }

    void RemoveMethod()
    {
        if (Selected is not { } m) return;
        int i = _h.Methods.IndexOf(m);
        _h.Methods.RemoveAt(i);
        RefreshMethods(i);
    }

    void MoveMethod(int delta)
    {
        if (Selected is not { } m) return;
        int i = _h.Methods.IndexOf(m), j = i + delta;
        if (j < 0 || j >= _h.Methods.Count) return;
        (_h.Methods[i], _h.Methods[j]) = (_h.Methods[j], _h.Methods[i]);
        RefreshMethods(j);
    }

    async void Save()
    {
        // Baza mogła się zablokować przy otwartym oknie (bezczynność, Win+L, uśpienie): bez hasła głównego okno zostaje
        // z wpisanymi danymi, zamiast je zamknąć i zgubić przy zapisie.
        if (!await HostsVaultUi.EnsureUnlockedAsync(this)) return;
        _h.Name = _name.Text;
        _h.Address = _address.Text;
        _h.Group = _group.Text;
        _h.User = _user.Text;
        _h.KeyPath = _key.Text;
        _h.Notes = _notes.Text.Trim();
        HostEdit.Prepare(_h, _before);
        // Instalacja klucza z tego okna zapisała w bazie zaufany klucz serwera - „Zapisz” go nie usuwa.
        if (_before != null && App.Hosts.Database.Hosts.FirstOrDefault(x => x.Id == _h.Id) is { } stored) HostEdit.KeepLearnedTrust(_h, _before, stored);
        if (HostEdit.Problem(_h, _before) is { } problem)
        {
            MessageBox.Show(this, problem, Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        DialogResult = true;
    }
}

/// <summary>
/// Okno hosta → „Klucze serwerów…”: zaufane klucze SSH i certyfikaty FTPS sposobów połączenia z przyciskiem „Zapomnij”.
/// Zmienia edytowaną kopię hosta - wchodzi do bazy po „Zapisz” w oknie hosta (wtedy też sesje plików są łączone od nowa).
/// </summary>
public sealed class ServerKeysDialog : DialogBase
{
    readonly HostEntry _h;
    readonly StackPanel _list = new();
    readonly StackPanel _system = new();
    readonly string? _keygen = HostActions.SshKeygenExe();

    public ServerKeysDialog(HostEntry host) : base(L.T("Klucze serwerów"), 640)
    {
        _h = host;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        body.Children.Add(Label(L.T("Odciski zapamiętane przy pierwszym połączeniu. Zapomnij wpis tylko wtedy, gdy wiesz, że serwer zmienił klucz albo certyfikat (np. po reinstalacji) - przy następnym połączeniu znowu zobaczysz odcisk do sprawdzenia."), secondary: true, size: 12));
        body.Children.Add(Header(L.T("Explorer3000 (pliki SFTP/FTPS, instalacja kluczy)")));
        body.Children.Add(Label(L.T("Zmiany wchodzą po „Zapisz” w oknie hosta."), secondary: true, size: 12));
        _list.Margin = new Thickness(0, 6, 0, 0);
        body.Children.Add(_list);
        if (SshTargets().Count > 0)
        {
            body.Children.Add(Header(L.T("Terminal SSH (known_hosts systemu)")));
            body.Children.Add(Label(L.T($"Terminal używa systemowego ssh i jego pliku known_hosts ({Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh", "known_hosts")}). Zapomnienie działa od razu (ssh-keygen -R, kopia w known_hosts.old)."), secondary: true, size: 12));
            _system.Margin = new Thickness(0, 6, 0, 0);
            body.Children.Add(_system);
        }
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        var all = new Button { Content = L.T("Zapomnij wszystkie w Explorer3000"), Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(10, 4, 10, 4) };
        all.Click += (_, _) =>
        {
            var keys = HostEdit.TrustedServerKeys(_h);
            if (keys.Count == 0 || MessageBox.Show(this, L.T($"Zapomnieć wszystkie klucze i certyfikaty zapamiętane przez Explorer3000 dla tego hosta ({keys.Count})?"), Title,
                    MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            foreach (var k in keys) k.Forget();
            Refresh();
        };
        footer.Children.Add(all);
        var close = new Button { Content = L.T("Zamknij"), IsCancel = true, IsDefault = true, MinWidth = 90 };
        close.Click += (_, _) => Close();
        footer.Children.Add(close);
        body.Children.Add(footer);
        SetBody(body);
        Refresh();
        _ = RefreshSystemAsync();
    }

    static TextBlock Header(string text)
    {
        var t = Label(text, size: 14);
        t.FontWeight = FontWeights.SemiBold;
        t.Margin = new Thickness(0, 14, 0, 2);
        return t;
    }

    /// <summary>Adres i port sposobów „Terminal SSH” (bez powtórzeń).</summary>
    List<(string Methods, int Port)> SshTargets() =>
        _h.Methods.Where(m => m.Kind == HostMethodKind.Ssh)
            .GroupBy(m => _h.PortFor(m))
            .Select(g => (string.Join(", ", g.Select(m => m.DisplayName).Distinct()), g.Key))
            .ToList();

    Grid Row(string where, string what, string fingerprint, string buttonText, Action forget)
    {
        var grid = new Grid { Margin = new Thickness(0, 4, 0, 4) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel();
        var w = Label(where, size: 13);
        w.FontWeight = FontWeights.SemiBold;
        text.Children.Add(w);
        text.Children.Add(Label(what, secondary: true, size: 12));
        text.Children.Add(new TextBox { Text = fingerprint, IsReadOnly = true, FontFamily = new FontFamily("Consolas"), FontSize = 12, Margin = new Thickness(0, 2, 0, 0) });
        grid.Children.Add(text);
        var b = new Button { Content = buttonText, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        b.Click += (_, _) => forget();
        Grid.SetColumn(b, 1);
        grid.Children.Add(b);
        return grid;
    }

    void Refresh()
    {
        _list.Children.Clear();
        var keys = HostEdit.TrustedServerKeys(_h);
        if (keys.Count == 0)
            _list.Children.Add(Label(L.T("Brak zapamiętanych kluczy i certyfikatów."), secondary: true, size: 13));
        foreach (var k in keys)
            _list.Children.Add(Row(k.Where, k.What, k.Fingerprint, L.T("Zapomnij"), () =>
            {
                if (MessageBox.Show(this, L.T($"Zapomnieć: {k.What}\n{k.Where}\n{k.Fingerprint}\n\nPrzy następnym połączeniu trzeba będzie ponownie sprawdzić odcisk."),
                        Title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                k.Forget();
                Refresh();
            }));
    }

    /// <summary>known_hosts przez ssh-keygen -l -F (w tle), osobno dla każdego portu sposobów „Terminal SSH”.</summary>
    async Task RefreshSystemAsync()
    {
        var targets = SshTargets();
        if (targets.Count == 0) return;
        _system.Children.Clear();
        if (_keygen == null)
        {
            _system.Children.Add(Label(L.T("Nie znaleziono ssh-keygen.exe (Klient OpenSSH) - nie da się odczytać known_hosts."), secondary: true, size: 13));
            return;
        }
        _system.Children.Add(Label(L.T("Sprawdzanie…"), secondary: true, size: 13));
        var address = _h.Address;
        var found = await Task.Run(() => targets.Select(t => (t.Methods, t.Port, Keys: SafeLookup(address, t.Port))).ToList());
        _system.Children.Clear();
        foreach (var (methods, port, keys) in found)
        {
            var where = $"{methods} · {SshCommand.KnownHostsName(address, port)}";
            if (keys == null || keys.Count == 0)
            {
                _system.Children.Add(Label(L.T($"{where}: brak wpisu - przy pierwszym połączeniu ssh zapyta o odcisk."), secondary: true, size: 13));
                continue;
            }
            var all = string.Join("\n", keys.Select(k => $"{k.Type} {k.Fingerprint}"));
            var label = keys.Count == 1 ? L.T($"Klucz serwera ({keys[0].Type})") : L.T($"Klucze serwera ({keys.Count}: {string.Join(", ", keys.Select(k => k.Type))})");
            _system.Children.Add(Row(where, label, all, L.T("Zapomnij"), () => _ = ForgetSystemAsync(address, port, all)));
        }
    }

    List<(string Type, string Fingerprint)>? SafeLookup(string address, int port)
    {
        try { return SshCommand.KnownHostKeys(_keygen, address, port); }
        catch { return null; }
    }

    async Task ForgetSystemAsync(string address, int port, string fingerprints)
    {
        var name = SshCommand.KnownHostsName(address, port);
        if (MessageBox.Show(this, L.T($"Usunąć z known_hosts wszystkie klucze „{name}”?\n{fingerprints}\n\nDziała od razu, także dla ssh poza Explorer3000. ") +
                L.T("Przy następnym połączeniu ssh zapyta o odcisk."), Title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        var keygen = _keygen!;
        var error = await Task.Run(() => SshCommand.ForgetKnownHost(keygen, address, port));
        if (error != null) MessageBox.Show(this, L.T($"Nie udało się usunąć wpisu:\n{error}"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        else App.Ops.Status(L.T($"Usunięto klucze {name} z known_hosts"));
        await RefreshSystemAsync();
    }
}
/// <summary>Jeden sposób połączenia hosta: rodzaj, nazwa, port, użytkownik i pola zależne od rodzaju.</summary>
public sealed class HostMethodDialog : DialogBase
{
    readonly HostMethod _m;
    readonly HostEntry _host;
    readonly ComboBox _kind = new();
    readonly TextBox _name = new();
    // Bez HorizontalAlignment.Left: szablon WPF-UI przenosi je na obramowanie, które kurczy się do tekstu
    // (reszta pola nie łapie kliknięć). Do lewej trzyma je poziomy StackPanel niżej.
    readonly TextBox _port = new() { Width = 80 };
    readonly TextBlock _portHint = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
    readonly TextBox _user = new();
    // pliki
    readonly ComboBox _protocol = new();
    readonly CheckBox _implicit = new() { Content = L.T("FTPS niejawne (TLS od razu, zwykle port 990)"), Margin = new Thickness(0, 6, 0, 0) };
    readonly ComboBox _auth = new();
    readonly TextBox _start = new();
    // plik klucza sposobu (pusty = klucz hosta; przy „Automatycznie” agent i klucze z .ssh) i stan ~/.ssh/config + agenta
    readonly Wpf.Ui.Controls.TextBox _keyFile = new();
    readonly FrameworkElement _keyRow;
    readonly TextBlock _sshInfo = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, MinHeight = 32, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
    string? _sshInfoFor;
    // terminal SSH: klucz hosta albo hasło
    readonly ComboBox _sshAuth = new();
    readonly FrameworkElement _sshRow;
    // udział SMB
    readonly TextBox _share = new();
    readonly FrameworkElement _smbBox;
    // WWW i własny program
    readonly TextBox _url = new();
    readonly TextBox _program = new();
    readonly TextBox _args = new();
    // RDP / VNC / własny: program z „Programy połączeń” (rodzaj), domyślny z ustawień albo wpisany w sposobie
    readonly ComboBox _launch = new();
    readonly FrameworkElement _launchRow;
    readonly HostMethod _original;
    const string MissingTag = "missing", LegacyTag = "legacy";
    readonly TextBlock _ftpWarning = new()
    {
        Text = L.T("FTP bez szyfrowania: hasło i pliki idą przez sieć jawnym tekstem i każdy po drodze może je odczytać. Jeśli serwer to umie (np. TrueNAS), wybierz FTPS albo SFTP."),
        TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 8, 0, 0),
        Foreground = Look.Warning,
    };

    static readonly HostMethodKind[] Kinds = [HostMethodKind.Ssh, HostMethodKind.Files, HostMethodKind.Smb, HostMethodKind.Rdp, HostMethodKind.Vnc, HostMethodKind.Web, HostMethodKind.Custom];
    static readonly RemoteProtocol[] Protocols = [RemoteProtocol.Sftp, RemoteProtocol.Ftps, RemoteProtocol.Ftp, RemoteProtocol.WebDav, RemoteProtocol.WebDavHttp];
    // WebDAV: gdzie wpisać ścieżkę (Nextcloud…) i ostrzeżenie dla zwykłego HTTP
    readonly TextBlock _davHint = new() { Text = WebDavHints.PathHint, TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 8, 0, 0) };
    readonly TextBlock _httpWarning = new()
    {
        Text = WebDavHints.HttpWarning,
        TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 8, 0, 0),
        Foreground = Look.Warning,
    };

    public HostMethod Result => _m;
    /// <summary>„Usuń połączenie” (tylko z <c>hostActions</c>): wywołujący usuwa sposób z hosta zamiast go zapisać.</summary>
    public bool Removed { get; private set; }
    /// <summary>Stan pola „domyślny” (tylko z <c>hostActions</c> i przy kilku sposobach); null = pola nie było.</summary>
    public bool? MakeDefault => _default?.IsChecked;
    CheckBox? _default;

    HostMethodKind Kind => Kinds[Math.Max(0, _kind.SelectedIndex)];
    RemoteProtocol Protocol => Protocols[Math.Max(0, _protocol.SelectedIndex)];
    RemoteAuth Auth => RemoteConnection.AuthChoices[Math.Max(0, _auth.SelectedIndex)];
    bool Implicit => Protocol == RemoteProtocol.Ftps && _implicit.IsChecked == true;
    int DefaultPort => Kind == HostMethodKind.Files ? RemoteConnection.DefaultPort(Protocol, Implicit)
        : Kind == HostMethodKind.Custom && SelectedLauncher is { } l ? l.DefaultPort
        : HostMethod.DefaultPort(Kind);

    /// <summary>Okno otwarte prosto z paska (nie z okna hosta): po zamknięciu wynik idzie od razu do bazy.</summary>
    readonly bool _savesToDatabase;

    object? LaunchTag => (_launch.SelectedItem as ComboBoxItem)?.Tag;
    HostLauncher? SelectedLauncher => LaunchTag as HostLauncher;
    bool ShowsLaunch => Kind is HostMethodKind.Custom or HostMethodKind.Rdp or HostMethodKind.Vnc;

    public HostMethodDialog(HostMethod method, HostEntry host, bool isNew, string? title = null, bool hostActions = false)
        : base(title ?? (isNew ? L.T("Nowy sposób połączenia") : L.T("Sposób połączenia")), 560)
    {
        _original = method.Clone();
        _m = method.Clone();
        _host = host;
        _savesToDatabase = hostActions || title != null;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        var c = _m.Connection ?? new RemoteConnection();

        foreach (var k in Kinds) _kind.Items.Add(HostMethod.KindChoiceName(k));
        _kind.SelectedIndex = Array.IndexOf(Kinds, _m.Kind);
        _name.Text = _m.Name ?? "";
        _name.ToolTip = L.T("Nazwa w menu hosta; puste = nazwa rodzaju");
        _user.Text = _m.User ?? "";
        _user.ToolTip = L.T("Puste = użytkownik hosta");
        _protocol.Items.Add("SFTP (SSH)");
        _protocol.Items.Add(L.T("FTPS (FTP z szyfrowaniem TLS)"));
        _protocol.Items.Add(L.T("FTP (bez szyfrowania)"));
        _protocol.Items.Add(L.T("WebDAV (HTTPS - Nextcloud, Synology…)"));
        _protocol.Items.Add(L.T("WebDAV po HTTP (bez szyfrowania)"));
        _protocol.SelectedIndex = Array.IndexOf(Protocols, c.Protocol);
        _implicit.IsChecked = c.FtpsImplicit;
        // Pozycje jak RemoteConnection.AuthChoices: automatycznie, agent, klucz z pliku (tylko SFTP), hasło, anonimowo (bez SFTP).
        foreach (var a in RemoteConnection.AuthChoices) _auth.Items.Add(new ComboBoxItem { Content = RemoteConnection.AuthName(a) });
        _auth.SelectedIndex = Math.Max(0, Array.IndexOf(RemoteConnection.AuthChoices, c.Auth));
        _auth.ToolTip = L.T("Automatycznie: jak ssh - ~/.ssh/config, klucze z agenta SSH, klucze z .ssh, na końcu hasło. Hasła do kluczy i hasła kont nie trafiają do plików programu.");
        _keyFile.Text = _m.KeyPath ?? "";
        _sshInfo.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        _start.Text = c.StartPath;
        _start.ToolTip = L.T("Folder otwierany po połączeniu; puste = katalog domowy");
        _url.Text = _m.Url ?? "";
        _share.Text = _m.Share ?? "";
        _program.Text = _m.Program ?? "";
        _args.Text = _m.Arguments ?? "";
        int port = _m.Kind == HostMethodKind.Files ? c.Port : host.PortFor(_m);
        _port.Text = port > 0 ? port.ToString() : "";

        var common = RemoteUi.Form(out var row);
        row(L.T("Rodzaj"), _kind, null);
        var launchGrid = RemoteUi.Form(out var lrow);
        var manage = new Button { Content = L.T("Programy…"), ToolTip = L.T("Programy połączeń: własne rodzaje (TightVNC, RealVNC, PuTTY…) na tym komputerze") };
        lrow(L.T("Program"), _launch, manage);
        _launchRow = launchGrid;
        var commonRest = RemoteUi.Form(out row);
        row(L.T("Nazwa (opcjonalna)"), _name, null);
        var portLine = new StackPanel { Orientation = Orientation.Horizontal };
        portLine.Children.Add(_port);
        _portHint.Margin = new Thickness(10, 0, 0, 0);
        _portHint.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        portLine.Children.Add(_portHint);
        row(L.T("Port"), portLine, null);
        row(L.T("Użytkownik"), _user, null);

        _sshAuth.Items.Add(_host.KeyPath != null ? L.T($"Klucz prywatny ({Path.GetFileName(_host.KeyPath)})") : L.T("Automatycznie (klucze z .ssh i agenta, potem hasło)"));
        _sshAuth.Items.Add(L.T("Hasło (ssh zapyta w terminalu)"));
        _sshAuth.SelectedIndex = _m.PasswordLogin ? 1 : 0;
        _sshAuth.ToolTip = L.T("Hasło: ssh pomija klucze i pyta o hasło w oknie terminala - program go nie zapisuje ani nie przekazuje.");
        var sshGrid = RemoteUi.Form(out var srow);
        srow(L.T("Logowanie"), _sshAuth, null);
        _sshRow = sshGrid;

        var files = RemoteUi.Form(out var frow);
        var detect = new Button { Content = L.T("Wykryj"), VerticalAlignment = VerticalAlignment.Top, ToolTip = L.T("Sprawdza, jaka usługa działa na podanym porcie hosta (bez logowania), i ustawia protokół") };
        var detectResult = Label("", secondary: true, size: 12);
        detectResult.TextWrapping = TextWrapping.Wrap;
        detectResult.Visibility = Visibility.Collapsed;
        detect.Click += async (_, _) =>
        {
            int p = int.TryParse(_port.Text.Trim(), out var v) && v is > 0 and < 65536 ? v : DefaultPort;
            var address = _host.Address.Trim();
            if (address.Length == 0)
            {
                detectResult.Text = L.T("Najpierw wpisz adres hosta.");
                detectResult.Visibility = Visibility.Visible;
                return;
            }
            detect.IsEnabled = false;
            detectResult.Text = L.T($"Sprawdzam port {p}…");
            detectResult.Visibility = Visibility.Visible;
            try
            {
                var r = await RemoteProbe.DetectAsync(address, p);
                var current = new RemoteConnection { Protocol = Protocol, FtpsImplicit = Implicit };
                if (RemoteProbe.SuggestFor(r, current) is { } s)
                {
                    _protocol.SelectedIndex = Array.IndexOf(Protocols, s.Protocol);
                    _implicit.IsChecked = s.FtpsImplicit;
                    _port.Text = p.ToString(); // zmiana protokołu nie może podmienić sprawdzonego portu na domyślny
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
        frow(L.T("Protokół"), new StackPanel { Children = { _protocol, _implicit, detectResult } }, detect);
        frow(L.T("Logowanie"), _auth, null);
        var keyGrid = RemoteUi.Form(out var krow);
        var keyBrowse = new Button { Content = L.T("Przeglądaj…"), ToolTip = L.T("Wybierz plik klucza prywatnego (zwykle w .ssh)") };
        krow(L.T("Plik klucza"), _keyFile, keyBrowse);
        _keyRow = keyGrid;
        keyBrowse.Click += (_, _) =>
        {
            var dlg = new OpenFileDialog { Title = L.T("Wybierz klucz prywatny"), Filter = L.T("Wszystkie pliki|*.*"), InitialDirectory = Directory.Exists(SshKeys.Folder) ? SshKeys.Folder : "" };
            if (dlg.ShowDialog(this) == true) _keyFile.Text = dlg.FileName;
        };
        _auth.SelectionChanged += (_, _) => UpdateProtocol();
        frow(L.T("Folder startowy"), _start, null);
        var filesBox = new StackPanel();
        filesBox.Children.Add(files);
        filesBox.Children.Add(keyGrid);
        filesBox.Children.Add(_sshInfo);
        filesBox.Children.Add(_ftpWarning);
        filesBox.Children.Add(_toFtps);
        _davHint.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        filesBox.Children.Add(_davHint);
        filesBox.Children.Add(_httpWarning);
        _toFtps.Click += (_, _) =>
        {
            int p = int.TryParse(_port.Text.Trim(), out var v) && v is > 0 and < 65536 ? v : DefaultPort;
            _protocol.SelectedIndex = Array.IndexOf(Protocols, RemoteProtocol.Ftps);
            _implicit.IsChecked = false;
            _port.Text = p.ToString(); // ten sam port, tylko z szyfrowaniem
        };
        // Wpisany port: sprawdzenie po chwili bez pisania (nie przy każdym znaku).
        _port.TextChanged += async (_, _) =>
        {
            var typed = _port.Text;
            await Task.Delay(600);
            if (typed == _port.Text) CheckFtpTls();
        };
        string? trusted = c.HostKeySha256 != null ? L.T($"Zaufany klucz serwera: {c.HostKeyAlgorithm} {c.HostKeySha256}")
            : c.CertificateSha256 != null ? L.T($"Zaufany certyfikat serwera (SHA256): {c.CertificateSha256}") : null;
        if (trusted != null) filesBox.Children.Add(Label(trusted + L.T("\nZmiana adresu, portu albo protokołu go skasuje."), secondary: true, size: 12));

        var web = RemoteUi.Form(out var wrow);
        wrow(L.T("Adres strony"), _url, null);
        _url.ToolTip = L.T("Puste = https://adres hosta");

        var smbForm = RemoteUi.Form(out var brow);
        brow(L.T("Udział"), _share, null);
        _share.ToolTip = L.T("Nazwa udziału, np. dane albo dane/zdjęcia; puste = lista udziałów serwera");
        var smbBox = new StackPanel();
        smbBox.Children.Add(smbForm);
        smbBox.Children.Add(Label(L.T("Otwiera \\\\adres\\udział w panelu. Hasło pamięta Windows (okno logowania z „Zapamiętaj moje poświadczenia”), użytkownik z hosta albo z tego sposobu jest w nim od razu wpisany."), secondary: true, size: 12));
        _smbBox = smbBox;

        var custom = RemoteUi.Form(out var crow);
        var browse = new Button { Content = L.T("Przeglądaj…") };
        browse.Click += (_, _) =>
        {
            var dlg = new OpenFileDialog { Title = L.T("Wybierz program"), Filter = L.T("Programy|*.exe;*.cmd;*.bat|Wszystkie pliki|*.*") };
            if (dlg.ShowDialog(this) == true) _program.Text = dlg.FileName;
        };
        crow(L.T("Program"), _program, browse);
        crow(L.T("Argumenty"), _args, null);
        var customBox = new StackPanel();
        customBox.Children.Add(custom);
        customBox.Children.Add(Label(L.T("Zmienne w argumentach: {host} i {address} (adres), {name} (nazwa hosta), {port}, {user}, {key} (plik klucza)."), secondary: true, size: 12));

        _launch.ToolTip = L.T("Własne rodzaje połączeń z „Programy połączeń” (ustawienia tego komputera). Program i argumenty bierze z rodzaju.");
        FillLaunch(Initial());
        _launch.SelectionChanged += (_, _) =>
        {
            if (_fillingLaunch) return;
            FollowDefaultPort();
            UpdateVisibility(filesBox, web, customBox);
        };
        manage.Click += (_, _) =>
        {
            var keep = LaunchTag;
            if (!HostLaunch.ShowSettings(this)) return;
            // Rodzaj po zapisie to nowy obiekt: wybór po Id.
            FillLaunch(keep is HostLauncher l ? HostLaunchers.Current?.FindLauncher(l.Id) : keep);
            FollowDefaultPort();
            UpdateVisibility(filesBox, web, customBox);
        };

        _kind.SelectionChanged += (_, _) =>
        {
            FillLaunch(LaunchTag);
            UpdateKind(filesBox, web, customBox);
        };
        var portFor = (c.Protocol, c.FtpsImplicit);
        void FollowPort()
        {
            // Port idzie za protokołem, dopóki użytkownik nie wpisał własnego.
            var now = (Protocol, Implicit);
            var t = _port.Text.Trim();
            // Zmiana na SFTP zawsze stawia 22; „Wykryj” po zmianie protokołu wpisuje z powrotem sprawdzony port.
            // Powrót na SFTP: logowanie jak ssh (hasło zostało wymuszone przez FTP / WebDAV).
            if (now.Item1 == RemoteProtocol.Sftp && portFor.Item1 != RemoteProtocol.Sftp && Auth == RemoteAuth.Password)
                _auth.SelectedIndex = Array.IndexOf(RemoteConnection.AuthChoices, RemoteAuth.Auto);
            if ((now.Item1 == RemoteProtocol.Sftp && portFor.Item1 != RemoteProtocol.Sftp)
                || t.Length == 0 || t == RemoteConnection.DefaultPort(portFor.Item1, portFor.Item2).ToString())
                _port.Text = RemoteConnection.DefaultPort(now.Item1, now.Item2).ToString();
            portFor = now;
            _shownDefault = DefaultPort;
            UpdateHints();
        }
        _protocol.SelectionChanged += (_, _) =>
        {
            UpdateProtocol();
            FollowPort();
        };
        _implicit.Checked += (_, _) => FollowPort();
        _implicit.Unchecked += (_, _) => FollowPort();
        _user.TextChanged += (_, _) => UpdateHints();

        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        body.Children.Add(common);
        body.Children.Add(launchGrid);
        body.Children.Add(commonRest);
        body.Children.Add(sshGrid);
        body.Children.Add(filesBox);
        body.Children.Add(smbBox);
        body.Children.Add(web);
        body.Children.Add(customBox);
        FrameworkElement? left = null;
        if (hostActions && !isNew)
        {
            // Z menu sposobu w pasku: to samo co przyciski okna hosta dla tego jednego sposobu.
            if (host.Methods.Count > 1)
            {
                _default = new CheckBox
                {
                    Content = L.T("Kliknięcie hosta otwiera ten sposób (domyślny)"), IsChecked = _m.IsDefault, Margin = new Thickness(0, 12, 0, 0),
                    ToolTip = L.T("Odznaczone: kliknięcie hosta wybiera sposób automatycznie (pliki, potem terminal SSH)."),
                };
                body.Children.Add(_default);
            }
            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            var remove = new Button { Content = L.T("Usuń połączenie"), MinWidth = 90, Margin = new Thickness(0, 0, 8, 0) };
            remove.Click += (_, _) =>
            {
                if (MessageBox.Show(this, L.T($"Usunąć sposób połączenia „{_original.DisplayName}” z hosta {_host.DisplayName}?"), Title,
                        MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                Removed = true;
                DialogResult = true;
            };
            actions.Children.Add(remove);
            if (_original.Kind is HostMethodKind.Files or HostMethodKind.Rdp)
            {
                var forget = new Button { Content = L.T("Zapomnij hasło"), MinWidth = 90, IsEnabled = HostActions.CanForgetPassword(_host, _original) };
                forget.ToolTip = L.T("Usuwa zapamiętane hasło zaznaczonego sposobu połączenia (pliki: hasło albo hasło klucza, pulpit zdalny: hasło RDP)");
                forget.Click += (_, _) =>
                {
                    HostActions.ForgetPassword(_host, _original);
                    forget.IsEnabled = false;
                    MessageBox.Show(this, L.T($"Zapomniano hasło: {_original.DisplayName}. Przy następnym połączeniu program zapyta o nie od nowa."), L.T("Zapomnij hasło"), MessageBoxButton.OK, MessageBoxImage.Information);
                };
                actions.Children.Add(forget);
            }
            left = actions;
        }
        Reserve(filesBox, _keyRow, _sshInfo, _ftpWarning); // najwyższy z rodzajów
        body.Children.Add(RemoteUi.Footer(title != null ? L.T("Zapisz w Hostach") : isNew ? L.T("Dodaj") : L.T("Zapisz"), Save, left: left));
        SetBody(body);
        _shownDefault = DefaultPort;
        UpdateKind(filesBox, web, customBox);
        UpdateProtocol();
    }

    /// <summary>Port domyślny pokazany ostatnio (zmiana rodzaju, protokołu albo programu podmienia go, dopóki użytkownik nie wpisał własnego).</summary>
    int _shownDefault;
    bool _fillingLaunch;

    void FollowDefaultPort()
    {
        var t = _port.Text.Trim();
        if (t.Length == 0 || t == _shownDefault.ToString())
            _port.Text = DefaultPort > 0 ? DefaultPort.ToString() : "";
        _shownDefault = DefaultPort;
        UpdateHints();
    }

    /// <summary>Wybór programu przy otwarciu okna: rodzaj, brakujący rodzaj, program wpisany w sposobie RDP/VNC albo domyślny / wpisany.</summary>
    object? Initial()
    {
        if (_original.UsesLauncher)
            return HostLaunchers.Find(HostLaunchers.Current, _original) is { } l ? l : MissingTag;
        if (_original.Kind is HostMethodKind.Rdp or HostMethodKind.Vnc && !string.IsNullOrWhiteSpace(_original.Program)) return LegacyTag;
        return null;
    }

    /// <summary>
    /// Lista „Program”: przy własnym programie pierwsza pozycja to „wpisany niżej”, przy RDP/VNC „domyślny z ustawień”;
    /// dalej własne rodzaje (pasujące rodzajem bazowym najpierw), a gdy trzeba - rodzaj, którego tu nie ma, i program zapisany w sposobie.
    /// </summary>
    void FillLaunch(object? select)
    {
        _fillingLaunch = true;
        _launch.Items.Clear();
        var s = HostLaunchers.Current;
        if (Kind == HostMethodKind.Custom) _launch.Items.Add(new ComboBoxItem { Content = L.T("Własny program (wpisany niżej)") });
        else
        {
            var def = Kind == HostMethodKind.Vnc && s?.VncMode == HostViewerSettings.Launcher && s.FindLauncher(s.VncLauncherId) is { } dl ? dl.Name
                : Kind == HostMethodKind.Vnc ? "TightVNC" : L.T("Pulpit zdalny (mstsc)");
            _launch.Items.Add(new ComboBoxItem { Content = L.T($"Domyślny z ustawień ({def})") });
        }
        foreach (var l in HostLaunchers.ForKind(s, Kind))
            _launch.Items.Add(new ComboBoxItem { Content = $"{l.Name}  ({HostLauncher.BaseKindName(l.BaseKind)})", Tag = l });
        if (_original.UsesLauncher && HostLaunchers.Find(s, _original) == null)
            _launch.Items.Add(new ComboBoxItem { Content = L.T($"„{_original.LauncherName ?? "?"}” - brak programu na tym komputerze"), Tag = MissingTag });
        if (Kind is HostMethodKind.Rdp or HostMethodKind.Vnc && !string.IsNullOrWhiteSpace(_original.Program))
            _launch.Items.Add(new ComboBoxItem { Content = L.T($"Zapisany w hoście: {_original.Program}"), Tag = LegacyTag });
        int index = 0;
        for (int i = 1; i < _launch.Items.Count; i++)
        {
            var tag = ((ComboBoxItem)_launch.Items[i]).Tag;
            if (Equals(tag, select) || (tag is HostLauncher a && select is HostLauncher b && a.Id == b.Id)) index = i;
        }
        _launch.SelectedIndex = index;
        _fillingLaunch = false;
    }

    void UpdateKind(FrameworkElement files, FrameworkElement web, FrameworkElement custom)
    {
        // Zmiana rodzaju: port domyślny poprzedniego rodzaju przechodzi na domyślny nowego.
        FollowDefaultPort();
        UpdateVisibility(files, web, custom);
    }

    void UpdateVisibility(FrameworkElement files, FrameworkElement web, FrameworkElement custom)
    {
        files.Visibility = Kind == HostMethodKind.Files ? Visibility.Visible : Visibility.Collapsed;
        web.Visibility = Kind == HostMethodKind.Web ? Visibility.Visible : Visibility.Collapsed;
        _smbBox.Visibility = Kind == HostMethodKind.Smb ? Visibility.Visible : Visibility.Collapsed;
        _port.IsEnabled = Kind != HostMethodKind.Smb; // adres udziału nie ma portu
        _launchRow.Visibility = ShowsLaunch ? Visibility.Visible : Visibility.Collapsed;
        _sshRow.Visibility = Kind == HostMethodKind.Ssh ? Visibility.Visible : Visibility.Collapsed;
        custom.Visibility = Kind == HostMethodKind.Custom && LaunchTag == null ? Visibility.Visible : Visibility.Collapsed;
        UpdateHints();
    }

    void UpdateProtocol()
    {
        bool sftp = Protocol == RemoteProtocol.Sftp;
        for (int i = 0; i < _auth.Items.Count; i++)
            ((ComboBoxItem)_auth.Items[i]).IsEnabled = RemoteConnection.AuthAllowed(Protocol, RemoteConnection.AuthChoices[i]);
        if (_auth.SelectedIndex < 0 || !((ComboBoxItem)_auth.Items[_auth.SelectedIndex]).IsEnabled)
            _auth.SelectedIndex = Array.IndexOf(RemoteConnection.AuthChoices, RemoteConnection.DefaultAuth(Protocol));
        _keyRow.Visibility = sftp && Auth is RemoteAuth.Key or RemoteAuth.Auto ? Visibility.Visible : Visibility.Collapsed;
        _keyFile.PlaceholderText = _host.KeyPath != null ? L.T($"puste = klucz hosta ({Path.GetFileName(_host.KeyPath)})")
            : Auth == RemoteAuth.Auto ? L.T("puste = klucze z agenta i .ssh") : L.T("wybierz plik klucza prywatnego");
        ShowSshInfo();
        _implicit.Visibility = Protocol == RemoteProtocol.Ftps ? Visibility.Visible : Visibility.Collapsed;
        _ftpWarning.Visibility = Kind == HostMethodKind.Files && Protocol == RemoteProtocol.Ftp ? Visibility.Visible : Visibility.Collapsed;
        bool dav = RemoteConnection.IsWebDav(Protocol);
        _davHint.Visibility = dav ? Visibility.Visible : Visibility.Collapsed;
        _httpWarning.Visibility = Protocol == RemoteProtocol.WebDavHttp ? Visibility.Visible : Visibility.Collapsed;
        _start.ToolTip = dav ? L.T("Ścieżka WebDAV na serwerze, np. /remote.php/dav/files/jan (można wkleić cały adres https://…)")
            : L.T("Folder otwierany po połączeniu; puste = katalog domowy");
        CheckFtpTls();
    }

    /// <summary>Co ssh wie o adresie (~/.ssh/config, ssh -G) i stan agenta; alias uzupełnia puste pola jak w terminalu.</summary>
    async void ShowSshInfo()
    {
        bool sftp = Kind == HostMethodKind.Files && Protocol == RemoteProtocol.Sftp;
        var address = _host.Address.Trim();
        var key = sftp && address.Length > 0 ? address : null;
        if (key == null)
        {
            _sshInfo.Visibility = Visibility.Collapsed;
            return;
        }
        if (key == _sshInfoFor)
        {
            _sshInfo.Visibility = string.IsNullOrEmpty(_sshInfo.Text) ? Visibility.Collapsed : Visibility.Visible;
            return;
        }
        _sshInfoFor = key;
        var (cfg, agent) = await Task.Run(() =>
        {
            var info = SshConfig.Resolve(address);
            return (info, SshAgentStatus.Describe(info?.IdentityAgent));
        });
        if (_sshInfoFor != key) return;
        var lines = new List<string>();
        if (cfg is { IsConfigured: true })
        {
            lines.Add(L.T($"Z ~/.ssh/config: {cfg.Describe()}"));
            if (_user.Text.Trim().Length == 0 && _host.User.Trim().Length == 0 && cfg.User.Length > 0) _user.Text = cfg.User;
            if (_port.Text.Trim() is "" or "22" && cfg.Port != 22) _port.Text = cfg.Port.ToString();
            if (_keyFile.Text.Trim().Length == 0 && _host.KeyPath == null && cfg.ExplicitKey is { } k) _keyFile.Text = k;
            if (cfg.Proxy != null) lines.Add(L.T("Uwaga: połączenie przez inny serwer (ProxyJump / ProxyCommand) działa tylko w terminalu SSH i sshfs, nie w panelu plików."));
        }
        lines.Add(agent);
        _sshInfo.Text = string.Join("\n", lines);
        _sshInfo.Visibility = Kind == HostMethodKind.Files && Protocol == RemoteProtocol.Sftp ? Visibility.Visible : Visibility.Collapsed;
    }

    void UpdateHints()
    {
        _portHint.Text = DefaultPort > 0 ? L.T($"domyślnie {DefaultPort}") : "";
        _user.ToolTip = _host.User.Length > 0 ? L.T($"Puste = użytkownik hosta ({_host.User})") : L.T("Puste = użytkownik hosta");
        _ftpWarning.Visibility = Kind == HostMethodKind.Files && Protocol == RemoteProtocol.Ftp ? Visibility.Visible : Visibility.Collapsed;
        CheckFtpTls();
    }

    // Zwykły FTP: okno samo sprawdza port (bez logowania); serwer z AUTH TLS = podpowiedź i przycisk „Przełącz na FTPS”.
    static readonly string FtpWarningText = L.T("FTP bez szyfrowania: hasło i pliki idą przez sieć jawnym tekstem i każdy po drodze może je odczytać. Jeśli serwer to umie (np. TrueNAS), wybierz FTPS albo SFTP.");
    readonly Button _toFtps = new() { Content = L.T("Przełącz na FTPS"), Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Left };
    string? _tlsChecked;

    async void CheckFtpTls()
    {
        bool ftp = Kind == HostMethodKind.Files && Protocol == RemoteProtocol.Ftp;
        int p = int.TryParse(_port.Text.Trim(), out var v) && v is > 0 and < 65536 ? v : DefaultPort;
        var address = _host.Address.Trim();
        var key = ftp && address.Length > 0 ? $"{address}|{p}" : null;
        if (key == null)
        {
            _toFtps.Visibility = Visibility.Collapsed;
            _ftpWarning.Text = FtpWarningText;
        }
        if (key == null || key == _tlsChecked) return;
        _tlsChecked = key;
        _toFtps.Visibility = Visibility.Collapsed;
        _ftpWarning.Text = FtpWarningText;
        ProbeResult r;
        try { r = await RemoteProbe.DetectAsync(address, p); }
        catch { return; }
        if (_tlsChecked != key || Protocol != RemoteProtocol.Ftp) return;
        if (r.Service != ProbedService.FtpWithTls) return;
        _ftpWarning.Text = L.T($"Uwaga: wybrano FTP bez szyfrowania, a serwer na porcie {p} obsługuje FTPS - hasło i pliki pójdą jawnym tekstem. Pewnie chodziło o FTPS.");
        _toFtps.Visibility = Visibility.Visible;
    }

    async void Save()
    {
        if (_savesToDatabase && !await HostsVaultUi.EnsureUnlockedAsync(this)) return; // jak w oknie hosta
        int? port = null;
        var pt = _port.Text.Trim();
        if (pt.Length > 0)
        {
            if (!int.TryParse(pt, out int p) || p is < 1 or > 65535)
            {
                MessageBox.Show(this, L.T("Port musi być liczbą od 1 do 65535 (albo pusty = domyślny)."), Title, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            port = p;
        }
        if (Kind == HostMethodKind.Custom && LaunchTag == null && _program.Text.Trim().Length == 0)
        {
            MessageBox.Show(this, L.T("Podaj program albo wybierz rodzaj z listy „Program”."), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var keyFile = SshConfig.Expand(_keyFile.Text);
        if (Kind == HostMethodKind.Files && Protocol == RemoteProtocol.Sftp && Auth is RemoteAuth.Key or RemoteAuth.Auto)
        {
            var keyProblem = Auth == RemoteAuth.Key && keyFile.Length == 0 && _host.KeyPath == null
                ? L.T("Wskaż plik klucza prywatnego albo wybierz logowanie „Automatycznie” lub „Agent SSH”.")
                : HostEdit.MethodKeyProblem(keyFile, _original.KeyPath);
            if (keyProblem != null)
            {
                MessageBox.Show(this, keyProblem, Title, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
        }
        var user = _user.Text.Trim();
        // Ta sama reguła co przy uruchamianiu: RDP dopuszcza spacje w środku (konta typu „Jan Kowalski”).
        if (HostCommand.CheckUser(user, required: false, allowSpaces: Kind is HostMethodKind.Rdp or HostMethodKind.Smb) is { } userProblem)
        {
            MessageBox.Show(this, userProblem, Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        _m.Kind = Kind;
        _m.Name = _name.Text.Trim().Length > 0 ? _name.Text.Trim() : null;
        _m.User = user.Length > 0 ? user : null;
        _m.Url = Kind == HostMethodKind.Web && _url.Text.Trim().Length > 0 ? _url.Text.Trim() : null;
        _m.Share = Kind == HostMethodKind.Smb && _share.Text.Trim().Trim('\\', '/').Length > 0 ? _share.Text.Trim().Trim('\\', '/') : null;
        _m.PasswordLogin = Kind == HostMethodKind.Ssh && _sshAuth.SelectedIndex == 1;
        _m.Program = _m.Arguments = null;
        _m.LauncherId = _m.LauncherName = null;
        switch (ShowsLaunch ? LaunchTag : null)
        {
            case HostLauncher l:
                HostLaunchers.Assign(_m, l);
                break;
            case MissingTag:
                // Rodzaju tu nie ma: odwołanie zostaje (zadziała na komputerze, który go ma, albo po dodaniu rodzaju o tej nazwie).
                _m.LauncherId = _original.LauncherId;
                _m.LauncherName = _original.LauncherName;
                break;
            case LegacyTag:
                _m.Program = _original.Program;
                _m.Arguments = _original.Arguments;
                break;
            default:
                if (Kind == HostMethodKind.Custom)
                {
                    _m.Program = _program.Text.Trim();
                    _m.Arguments = _args.Text.Trim().Length > 0 ? _args.Text.Trim() : null;
                }
                break;
        }
        if (Kind == HostMethodKind.Files)
        {
            var c = _m.Connection ?? new RemoteConnection();
            c.Protocol = Protocol;
            c.FtpsImplicit = Implicit;
            c.Port = port ?? DefaultPort;
            c.Auth = Auth;
            _m.KeyPath = c.Auth is RemoteAuth.Key or RemoteAuth.Auto && keyFile.Length > 0 ? keyFile : null;
            var s = WebDavHints.StartPath(Protocol, _start.Text);
            c.StartPath = s.Length == 0 ? "" : RemotePath.Normalize(s.StartsWith('/') ? s : "/" + s);
            _m.Connection = c;
            _m.Port = null; // port plików trzyma połączenie
        }
        else
        {
            _m.Connection = null;
            _m.Port = port == null || port == DefaultPort ? null : port;
        }
        DialogResult = true;
    }
}

/// <summary>Podgląd importu: hosty z polami wyboru, uwagi (np. klucz .ppk) i co zrobić z tymi, które już są w bazie.</summary>
public sealed class HostImportDialog : DialogBase
{
    readonly List<(HostImportItem Item, CheckBox Box)> _rows = new();
    readonly ComboBox _policy = new() { MinWidth = 200 };

    public List<HostEntry> Selected { get; } = new();
    public DuplicatePolicy Policy { get; private set; } = DuplicatePolicy.Skip;

    public HostImportDialog(string source, List<HostImportItem> items, HostsDatabase db) : base(L.T($"Import hostów: {source}"), 680)
    {
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        var duplicates = HostsBundle.Duplicates(db, new HostsDatabase { Hosts = items.Select(i => i.Host).ToList() });

        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        body.Children.Add(Label(L.T($"Znaleziono {items.Count} {L.Pl(items.Count, "host", "hosty", "hostów")}. Zaznaczone trafią do grupy „{HostImport.ImportGroup}”. ") +
                                L.T("Hasła nie są importowane - podasz je przy pierwszym połączeniu."), secondary: true, size: 12));
        var list = new StackPanel();
        foreach (var item in items)
        {
            var h = item.Host;
            bool dup = duplicates.Contains(h);
            var text = new StackPanel();
            var name = Label(h.DisplayName + (dup ? L.T("   (już jest w bazie)") : ""), size: 13);
            name.FontWeight = FontWeights.SemiBold;
            text.Children.Add(name);
            var methods = string.Join(", ", h.Methods.Select(m => m.DisplayName + (m.Kind == HostMethodKind.Ssh || m.Port != null ? $" :{h.PortFor(m)}" : "")));
            text.Children.Add(Label($"{(h.User.Length > 0 ? h.User + "@" : "")}{h.Address} · {methods}" +
                                    (h.KeyPath != null ? L.T($" · klucz {Path.GetFileName(h.KeyPath)}") : "") + $" · {item.Source}", secondary: true, size: 12));
            foreach (var note in item.Notes)
            {
                var n = Label("⚠ " + note, size: 12);
                n.Foreground = Look.Warning;
                text.Children.Add(n);
            }
            var box = new CheckBox { Content = text, IsChecked = !dup, Margin = new Thickness(0, 4, 0, 4), VerticalContentAlignment = VerticalAlignment.Top };
            _rows.Add((item, box));
            list.Children.Add(box);
        }
        body.Children.Add(new ScrollViewer { Content = list, MaxHeight = 380, Margin = new Thickness(0, 10, 0, 0), VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

        var all = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        var selAll = new Button { Content = L.T("Zaznacz wszystkie"), Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(10, 4, 10, 4) };
        selAll.Click += (_, _) => { foreach (var (_, b) in _rows) b.IsChecked = true; };
        var selNone = new Button { Content = L.T("Odznacz wszystkie"), Padding = new Thickness(10, 4, 10, 4) };
        selNone.Click += (_, _) => { foreach (var (_, b) in _rows) b.IsChecked = false; };
        all.Children.Add(selAll);
        all.Children.Add(selNone);
        body.Children.Add(all);

        if (duplicates.Count > 0)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            var l = Label(L.T("Hosty, które już są w bazie:"), size: 13);
            l.VerticalAlignment = VerticalAlignment.Center;
            l.Margin = new Thickness(0, 0, 10, 0);
            line.Children.Add(l);
            _policy.Items.Add(L.T("Pomiń"));
            _policy.Items.Add(L.T("Zastąp"));
            _policy.Items.Add(L.T("Zachowaj oba"));
            _policy.SelectedIndex = 0;
            line.Children.Add(_policy);
            body.Children.Add(line);
        }
        body.Children.Add(RemoteUi.Footer(L.T("Importuj"), async () =>
        {
            if (!await HostsVaultUi.EnsureUnlockedAsync(this)) return; // baza mogła się zablokować przy otwartym oknie
            Selected.AddRange(_rows.Where(r => r.Box.IsChecked == true).Select(r => r.Item.Host));
            Policy = (DuplicatePolicy)Math.Max(0, _policy.SelectedIndex);
            DialogResult = true;
        }));
        SetBody(body);
    }
}
