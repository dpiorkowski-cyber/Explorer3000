using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Explorer3000.Controls;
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
/// (terminal SSH, pliki SFTP/FTP/FTPS, RDP, VNC, WWW, własny program). Haseł tu nie ma. Linux: <c>HostDialogs.EditHost</c>.
/// </summary>
public sealed class HostDialog : DialogBase
{
    readonly HostEntry _h;
    readonly HostEntry? _before;
    readonly TextBox _name = new();
    readonly Wpf.Ui.Controls.TextBox _address = new() { PlaceholderText = L.T("nazwa DNS albo IP, bez portu") };
    readonly ComboBox _group = new() { IsEditable = true };
    readonly TextBox _user = new();
    readonly Wpf.Ui.Controls.TextBox _key = new() { PlaceholderText = L.T("puste = bez klucza") };
    readonly CheckBox _ownKey = new() { Content = HostKeys.OwnLabel, ToolTip = HostKeys.OwnHint };
    readonly TextBlock _keyNote = Steady.Lines(Pieces.Text("", 12), 2);
    readonly bool _sharing = HostKeys.Sharing(App.Config);
    /// <summary>Użytkownik sam wybrał ptaszek: odtąd program go nie przestawia.</summary>
    bool _choseOwn;
    readonly TextBox _notes = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 54, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    readonly ListBox _methods = Pieces.Rows(184); // 4 sposoby naraz, przy 5+ przewijanie
    readonly TextBlock _noMethods = Pieces.Empty(L.T("Nie ma jeszcze żadnego sposobu połączenia. Dodaj pierwszy przyciskiem „Dodaj”."));
    readonly Variants _listArea;
    readonly List<Button> _needMethod = new();
    readonly Button _up, _down;

    public HostEntry Result => _h;

    /// <param name="selectMethodId">Sposób zaznaczony na liście (menu sposobu w pasku → „Edytuj host…”); null = pierwszy.</param>
    public HostDialog(HostEntry host, bool isNew, IEnumerable<string> groups, string? selectMethodId = null) : base(isNew ? L.T("Nowy host") : "Host", 710)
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
        row("", _keyNote, null);
        _ownKey.IsChecked = _choseOwn = HostKeys.OwnHere(_h);
        Pieces.Enable(_ownKey, _sharing || _choseOwn, HostKeys.NoSharing);
        _ownKey.Click += (_, _) =>
        {
            _choseOwn = true;
            CheckKey();
        };
        row("", _ownKey, null);
        _key.TextChanged += (_, _) => CheckKey();
        CheckKey();
        row(L.T("Notatki"), _notes, null);
        _group.ToolTip = L.T("np. Klienci/ACME (ukośnik = podgrupa)");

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

        var methodsTitle = Pieces.Text(L.T("Sposoby połączenia"), 13, bold: true);
        _listArea = new Variants(_methods, _noMethods);
        _methods.MouseDoubleClick += (_, _) => EditMethod();
        var buttons = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        Button Btn(Button b, bool method = true)
        {
            buttons.Children.Add(b);
            if (method) _needMethod.Add(b);
            return b;
        }
        var add = Btn(Small(L.T("Dodaj ▾"), () => { }), method: false);
        add.Click += (_, _) => ShowAddMenu(add);
        Btn(Small(L.T("Edytuj…"), EditMethod));
        Btn(Small(L.T("Usuń"), RemoveMethod));
        _up = Btn(Small(L.T("W górę"), () => MoveMethod(-1)));
        _down = Btn(Small(L.T("W dół"), () => MoveMethod(1)));
        var setDefault = Btn(Small(L.T("Domyślny"), () =>
        {
            if (Selected is not { } m) return;
            HostEdit.SetDefault(_h, m);
            RefreshMethods(_methods.SelectedIndex);
        }));
        setDefault.ToolTip = L.T("Kliknięcie hosta w pasku otworzy zaznaczony sposób. Ponowne kliknięcie przy domyślnym wraca do wyboru automatycznego.");
        var serverKeys = Btn(Small(L.T("Klucze serwerów…"), () =>
        {
            new ServerKeysDialog(_h) { Owner = this }.ShowDialog();
            RefreshMethods(_methods.SelectedIndex);
        }), method: false);
        serverKeys.ToolTip = L.T("Zaufane klucze serwerów SSH i certyfikaty FTPS tego hosta: podgląd odcisków i zapominanie (np. po reinstalacji serwera)");
        var forget = Btn(Small(L.T("Zapomnij hasło"), () =>
        {
            if (Selected is not { } m) return;
            if (!HostActions.CanForgetPassword(_h, m))
            {
                Status.Info(L.T($"Sposób „{m.DisplayName}” nie ma zapamiętanego hasła."));
                return;
            }
            if (!AskForget(this, m)) return;
            HostActions.ForgetPassword(_h, m);
            Status.Ok(L.T($"Zapomniano hasło: {m.DisplayName}. Przy następnym połączeniu program zapyta o nie od nowa."));
        }));
        forget.ToolTip = L.T("Usuwa zapamiętane hasło zaznaczonego sposobu połączenia (pliki: hasło albo hasło klucza, pulpit zdalny: hasło RDP)");
        _methods.SelectionChanged += (_, _) => UpdateButtons();

        var help = new HelpMark(L.T("Co otwiera kliknięcie hosta i gdzie są hasła"), App.Hosts?.IsEncrypted == true
            ? L.T("Kliknięcie hosta w pasku otwiera sposób oznaczony ★. Bez wybranego („automatycznie”) to pliki, a bez nich terminal SSH; inne sposoby są w menu hosta (prawy klik). Hasła podasz przy połączeniu (zapamiętane trafiają do bazy hostów zaszyfrowanej hasłem głównym).")
            : L.T("Kliknięcie hosta w pasku otwiera sposób oznaczony ★. Bez wybranego („automatycznie”) to pliki, a bez nich terminal SSH; inne sposoby są w menu hosta (prawy klik). Hasła podasz przy połączeniu (zapamiętane trafiają do Menedżera poświadczeń Windows, nigdy do pliku hostów)."));
        methodsTitle.VerticalAlignment = VerticalAlignment.Bottom;
        DockPanel.SetDock(help, Dock.Right);
        var methodsRow = new DockPanel { Margin = new Thickness(0, 12, 0, 4), Children = { help, methodsTitle } };

        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 10) };
        body.Children.Add(grid);
        body.Children.Add(methodsRow);
        body.Children.Add(Card(_listArea));
        body.Children.Add(buttons);
        Status.Clear(); // miejsce na wynik i błąd
        SetBody(new StackPanel { Children = { body, Footer(Buttons(Primary(L.T("Zapisz"), Save), Cancel())) } });
        RefreshMethods(Math.Max(0, _h.Methods.FindIndex(x => x.Id == selectMethodId)));
        Loaded += (_, _) =>
        {
            if (selectMethodId != null && _methods.SelectedItem != null)
            {
                _methods.ScrollIntoView(_methods.SelectedItem);
                _methods.Focus();
            }
            else ((Control)(string.IsNullOrEmpty(_address.Text) ? _address : _name)).Focus();
        };
    }

    void CheckKey()
    {
        // Klucz stąd zamiast klucza, którego tu nie ma: na drugim komputerze tamten zwykle działa.
        if (!_choseOwn && _sharing && _before != null) _ownKey.IsChecked = HostKeys.ReplacesMissing(CurrentHostForMethods(), _before);
        var missing = HostEdit.MissingKeyNote(_key.Text);
        _keyNote.Text = missing ?? (_ownKey.IsChecked == true ? HostKeys.SharedNote(_h, _before) : null)
            ?? L.T("Klucz służy do logowania bez hasła: w terminalu SSH i przy plikach przez SFTP. Nowy zrobisz przyciskiem „Klucze…”.");
        if (missing != null) _keyNote.Foreground = Look.Warning;
        else _keyNote.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
    }

    static System.Windows.Controls.Border Footer(UIElement buttons) => new() { Child = buttons, Padding = new Thickness(20, 0, 20, 20) };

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
            // Równe kolumny: nazwa, opis i oznaczenie domyślnego w każdym wierszu w tym samym miejscu.
            var line = new Grid { Tag = m, Margin = new Thickness(2, 2, 2, 2) };
            foreach (var width in new[] { new GridLength(160), new GridLength(1, GridUnitType.Star), new GridLength(180) })
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
            var name = Pieces.Line(m.DisplayName, 13, bold: true);
            name.Margin = new Thickness(0, 0, 10, 0);
            var info = Pieces.Line(HostEdit.Describe(_h, m), 12, muted: true);
            info.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(info, 1);
            line.Children.Add(name);
            line.Children.Add(info);
            if (HostEdit.DefaultBadge(_h, m) is { } badge)
            {
                var star = Pieces.Line(badge, 12);
                star.Margin = new Thickness(8, 0, 0, 0);
                star.VerticalAlignment = VerticalAlignment.Center;
                star.SetResourceReference(TextBlock.ForegroundProperty, m.IsDefault ? "AccentTextFillColorPrimaryBrush" : "TextFillColorTertiaryBrush");
                Grid.SetColumn(star, 2);
                line.Children.Add(star);
            }
            _methods.Items.Add(line);
        }
        if (_h.Methods.Count > 0) _methods.SelectedIndex = Math.Clamp(select, 0, _h.Methods.Count - 1);
        _listArea.Show(_h.Methods.Count > 0 ? _methods : _noMethods);
        UpdateButtons();
    }

    void UpdateButtons()
    {
        var add = L.T("Najpierw dodaj sposób połączenia przyciskiem „Dodaj”.");
        bool any = _h.Methods.Count > 0;
        foreach (var b in _needMethod) Pieces.Enable(b, any, add);
        Pieces.Enable(_up, any && _methods.SelectedIndex > 0, any ? L.T("Ten sposób jest już pierwszy na liście.") : add);
        Pieces.Enable(_down, any && _methods.SelectedIndex < _h.Methods.Count - 1, any ? L.T("Ten sposób jest już ostatni na liście.") : add);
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

    void Add(HostMethod m)
    {
        var dlg = new HostMethodDialog(m, CurrentHostForMethods(), isNew: true) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        _h.Methods.Add(dlg.Result);
        RefreshMethods(_h.Methods.Count - 1);
    }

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
                Add(m);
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
                Add(m);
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
        CheckKey();
    }

    /// <summary>Pytanie przed zapomnieniem hasła sposobu połączenia.</summary>
    internal static bool AskForget(Window owner, HostMethod m) =>
        Pieces.Confirm(owner, L.T("Zapomnij hasło"), L.T($"Zapomnieć hasło sposobu „{m.DisplayName}”? Przy następnym połączeniu trzeba będzie je wpisać."),
            L.T("Zapomnij"), L.T("Anuluj"));

    void RemoveMethod()
    {
        if (Selected is not { } m) return;
        int i = _h.Methods.IndexOf(m);
        _h.Methods.RemoveAt(i);
        RefreshMethods(i);
        Status.Info(L.T($"Usunięto sposób „{m.DisplayName}”. Zniknie na stałe po „Zapisz”."), (L.T("Cofnij"), () =>
        {
            _h.Methods.Insert(Math.Min(i, _h.Methods.Count), m);
            RefreshMethods(i);
            Status.Clear();
        }));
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
        HostKeys.SetOwn(_h, _ownKey.IsChecked == true, _before);
        HostEdit.Prepare(_h, _before);
        // Instalacja klucza z tego okna zapisała w bazie zaufany klucz serwera - „Zapisz” go nie usuwa.
        if (_before != null && App.Hosts.Database.Hosts.FirstOrDefault(x => x.Id == _h.Id) is { } stored) HostEdit.KeepLearnedTrust(_h, _before, stored);
        if (HostEdit.Problem(_h, _before) is { } problem)
        {
            Status.Error(problem);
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
    readonly ListBox _own = Pieces.Rows(200);
    readonly TextBlock _none = Pieces.Empty(L.T("Brak zapamiętanych kluczy i certyfikatów."));
    readonly Variants _ownArea;
    readonly Button _forgetAll = new() { Content = L.T("Zapomnij wszystkie w Explorer3000") };
    readonly ListBox _system = Pieces.Rows(130);
    readonly Notice _note = new(3) { VerticalAlignment = VerticalAlignment.Top };
    readonly Variants _systemArea;

    public ServerKeysDialog(HostEntry host) : base(L.T("Klucze serwerów"), 720)
    {
        _h = host;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        _ownArea = new Variants(_own, _none);
        _systemArea = new Variants(_note, _system);
        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 10) };
        body.Children.Add(Pieces.Text(L.T("Odciski zapamiętane przy pierwszym połączeniu. Zapomnij wpis tylko wtedy, gdy wiesz, że serwer zmienił klucz albo certyfikat (np. po reinstalacji) - przy następnym połączeniu znowu zobaczysz odcisk do sprawdzenia."), 12, muted: true));
        body.Children.Add(Header(L.T("Explorer3000 (pliki SFTP/FTPS, instalacja kluczy)")));
        body.Children.Add(Pieces.Text(L.T("Zmiany wchodzą po „Zapisz” w oknie hosta."), 12, muted: true));
        body.Children.Add(Card(_ownArea));
        if (SshTargets().Count > 0)
        {
            body.Children.Add(Header(L.T("Terminal SSH (known_hosts systemu)")));
            body.Children.Add(Pieces.Text(L.T($"Terminal używa systemowego ssh i jego pliku known_hosts ({Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh", "known_hosts")}). Zapomnienie działa od razu (ssh-keygen -R, kopia w known_hosts.old)."), 12, muted: true));
            body.Children.Add(Card(_systemArea));
        }
        _forgetAll.Click += (_, _) =>
        {
            var keys = HostEdit.TrustedServerKeys(_h);
            if (keys.Count == 0 || !Pieces.Confirm(this, Title, L.T($"Zapomnieć wszystkie klucze i certyfikaty zapamiętane przez Explorer3000 dla tego hosta ({keys.Count})?"),
                    L.T("Zapomnij"), L.T("Anuluj"))) return;
            foreach (var k in keys) k.Forget();
            Refresh();
        };
        var close = new Button { Content = L.T("Zamknij"), IsCancel = true, IsDefault = true, MinWidth = 90 };
        close.Click += (_, _) => Close();
        Status.Clear(); // miejsce na wynik i błąd
        SetBody(new StackPanel { Children = { body, new System.Windows.Controls.Border { Child = Buttons(_forgetAll, close), Padding = new Thickness(20, 0, 20, 20) } } });
        Refresh();
        Loaded += async (_, _) => await RefreshSystemAsync();
    }

    static TextBlock Header(string text)
    {
        var t = Pieces.Text(text, 14, bold: true);
        t.Margin = new Thickness(0, 12, 0, 2);
        return t;
    }

    /// <summary>Adres i port sposobów „Terminal SSH” (bez powtórzeń).</summary>
    List<(string Methods, int Port)> SshTargets() =>
        _h.Methods.Where(m => m.Kind == HostMethodKind.Ssh)
            .GroupBy(m => _h.PortFor(m))
            .Select(g => (string.Join(", ", g.Select(m => m.DisplayName).Distinct()), g.Key))
            .ToList();

    static Grid Row(string where, string what, string fingerprint, Action forget)
    {
        var grid = new Grid { Margin = new Thickness(0, 2, 0, 2) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { Children = { Pieces.Line(where, 13, bold: true), Pieces.Line(what, 12, muted: true), Pieces.Fingerprint(fingerprint) } };
        grid.Children.Add(text);
        var b = new Button { Content = L.T("Zapomnij"), Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        b.Click += (_, _) => forget();
        Grid.SetColumn(b, 1);
        grid.Children.Add(b);
        return grid;
    }

    void Refresh()
    {
        _own.Items.Clear();
        var keys = HostEdit.TrustedServerKeys(_h);
        foreach (var k in keys)
            _own.Items.Add(Row(k.Where, k.What, k.Fingerprint, () =>
            {
                if (!Pieces.Confirm(this, Title, L.T($"Zapomnieć: {k.What}\n{k.Where}\n{k.Fingerprint}\n\n") +
                        L.T("Przy następnym połączeniu trzeba będzie ponownie sprawdzić odcisk."), L.T("Zapomnij"), L.T("Anuluj"))) return;
                k.Forget();
                Refresh();
            }));
        _ownArea.Show(keys.Count == 0 ? _none : _own);
        Pieces.Enable(_forgetAll, keys.Count > 0, L.T("Nie ma czego zapominać: program nie pamięta żadnego klucza ani certyfikatu tego hosta."));
    }

    /// <summary>known_hosts przez ssh-keygen -l -F (w tle), osobno dla każdego portu sposobów „Terminal SSH”.</summary>
    async Task RefreshSystemAsync()
    {
        var targets = SshTargets();
        if (targets.Count == 0) return;
        _systemArea.Show(_note);
        if (HostActions.SshKeygenExe() is not { } keygen)
        {
            _note.Warn(L.T("Brakuje programu ssh-keygen, więc nie da się pokazać kluczy zapamiętanych przez terminal. Włącz w Windows funkcję „Klient OpenSSH”: Ustawienia → System → Funkcje opcjonalne."),
                (L.T("Spróbuj ponownie"), () => _ = RefreshSystemAsync()));
            return;
        }
        _note.Info(L.T("Sprawdzanie…"));
        var address = _h.Address;
        var found = await Task.Run(() => targets.Select(t =>
        {
            List<(string Type, string Fingerprint)>? keys;
            try { keys = SshCommand.KnownHostKeys(keygen, address, t.Port); }
            catch { keys = null; }
            return (t.Methods, t.Port, Keys: keys);
        }).ToList());
        _system.Items.Clear();
        foreach (var (methods, port, keys) in found)
        {
            var name = SshCommand.KnownHostsName(address, port);
            var where = $"{methods} · {name}";
            if (keys == null || keys.Count == 0)
            {
                _system.Items.Add(Pieces.Text(L.T($"{where}: brak wpisu - przy pierwszym połączeniu ssh zapyta o odcisk."), 13, muted: true));
                continue;
            }
            var all = string.Join("\n", keys.Select(k => $"{k.Type} {k.Fingerprint}"));
            var label = keys.Count == 1 ? L.T($"Klucz serwera ({keys[0].Type})") : L.T($"Klucze serwera ({keys.Count}: {string.Join(", ", keys.Select(k => k.Type))})");
            _system.Items.Add(Row(where, label, all, () => _ = ForgetSystemAsync(keygen, address, port, all)));
        }
        _systemArea.Show(_system);
    }

    async Task ForgetSystemAsync(string keygen, string address, int port, string fingerprints)
    {
        var name = SshCommand.KnownHostsName(address, port);
        if (!Pieces.Confirm(this, Title, L.T($"Zapomnieć klucze serwera „{name}”, które zna terminal (plik known_hosts)?\n{fingerprints}\n\n") +
                L.T("Działa od razu, także dla ssh poza Explorer3000. Przy następnym połączeniu ssh zapyta o odcisk."), L.T("Usuń"), L.T("Anuluj"))) return;
        var error = await Task.Run(() => SshCommand.ForgetKnownHost(keygen, address, port));
        if (error != null) Status.Error(L.T($"Nie udało się usunąć wpisu:\n{error}"));
        else App.Ops.Status(L.T($"Terminal nie pamięta już kluczy serwera {name}"));
        await RefreshSystemAsync();
    }
}

/// <summary>
/// Jeden sposób połączenia hosta. Na wierzchu trzy pola: rodzaj, to, co go wskazuje (protokół, udział, adres, program),
/// i użytkownik. Reszta ma dobre wartości przyjęte z góry i jest pod „Więcej”, które mówi jakie; gdy ktoś ma tam coś
/// własnego, jest od razu rozwinięte. Linux: <c>HostDialogs.EditMethod</c>.
/// </summary>
public sealed class HostMethodDialog : DialogBase
{
    readonly HostMethod _m;
    readonly HostEntry _host;
    readonly RemoteConnection _c;
    readonly ComboBox _kind = new();
    readonly Wpf.Ui.Controls.TextBox _name = new() { PlaceholderText = L.T("puste = nazwa rodzaju") };
    // Bez HorizontalAlignment.Left: szablon WPF-UI przenosi je na obramowanie, które kurczy się do tekstu
    // (reszta pola nie łapie kliknięć). Do lewej trzyma je DockPanel niżej.
    readonly TextBox _port = new() { Width = 90 };
    readonly TextBlock _portHint = Steady.Line(Pieces.Text("", 12, muted: true));
    readonly Wpf.Ui.Controls.TextBox _user = new();
    // pliki
    readonly ComboBox _protocol = new();
    readonly CheckBox _implicit = new() { Content = L.T("FTPS niejawne (TLS od razu, zwykle port 990)") };
    readonly ComboBox _auth = new();
    readonly Wpf.Ui.Controls.TextBox _start = new();
    readonly Button _detect = new() { Content = L.T("Wykryj"), ToolTip = L.T("Sprawdza, jaka usługa działa na podanym porcie hosta (bez logowania), i ustawia protokół") };
    // plik klucza sposobu (pusty = klucz hosta; przy „Automatycznie” agent i klucze z .ssh) i stan ~/.ssh/config + agenta
    readonly Wpf.Ui.Controls.TextBox _keyFile = new();
    readonly Button _keyBrowse = new() { Content = L.T("Przeglądaj…"), ToolTip = L.T("Wybierz plik klucza prywatnego (zwykle w .ssh)") };
    readonly TextBlock _sshInfo = Steady.Lines(Pieces.Text("", 12, muted: true), 4);
    string? _sshInfoFor;
    // terminal SSH: klucz hosta albo hasło
    readonly ComboBox _sshAuth = new();
    // udział SMB, WWW i własny program
    readonly Wpf.Ui.Controls.TextBox _share = new() { PlaceholderText = L.T("np. dane albo dane/zdjęcia; puste = lista udziałów serwera") };
    readonly Wpf.Ui.Controls.TextBox _url = new();
    readonly TextBox _program = new();
    readonly TextBox _args = new();
    // RDP / VNC / własny: program z „Programy połączeń” (rodzaj), domyślny z ustawień albo wpisany w sposobie
    readonly ComboBox _launch = new();
    readonly HostMethod _original;
    const string MissingTag = "missing", LegacyTag = "legacy";
    /// <summary>Podpisy pod „Więcej” są wcięte o 26, a pola stoją równo z tymi na wierzchu.</summary>
    const double InMore = 114;

    static readonly HostMethodKind[] Kinds = [HostMethodKind.Ssh, HostMethodKind.Files, HostMethodKind.Smb, HostMethodKind.Rdp, HostMethodKind.Vnc, HostMethodKind.Web, HostMethodKind.Custom];
    static readonly RemoteProtocol[] Protocols = [RemoteProtocol.Sftp, RemoteProtocol.Ftps, RemoteProtocol.Ftp, RemoteProtocol.WebDav, RemoteProtocol.WebDavHttp];

    readonly Variants _target, _more, _protocolBox;
    readonly FrameworkElement _sshForm, _protocolForm, _smbForm, _webForm, _launchForm;
    readonly FrameworkElement _sshMore, _filesMore, _smbNote, _launchNote, _customMore;
    readonly FrameworkElement _sftpBox, _ftpsBox, _davBox;
    readonly Folds _folds;
    readonly Fold _moreFold;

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
    int PortOrDefault => int.TryParse(_port.Text.Trim(), out var v) && v is > 0 and < 65536 ? v : DefaultPort;

    /// <summary>Okno otwarte prosto z paska (nie z okna hosta): po zamknięciu wynik idzie od razu do bazy.</summary>
    readonly bool _savesToDatabase;

    object? LaunchTag => (_launch.SelectedItem as ComboBoxItem)?.Tag;
    HostLauncher? SelectedLauncher => LaunchTag as HostLauncher;

    public HostMethodDialog(HostMethod method, HostEntry host, bool isNew, string? title = null, bool hostActions = false)
        : base(title ?? (isNew ? L.T("Nowy sposób połączenia") : L.T("Sposób połączenia")), 620)
    {
        _original = method.Clone();
        _m = method.Clone();
        _host = host;
        _savesToDatabase = hostActions || title != null;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        StatusLines = 3;
        var c = _c = _m.Connection ?? new RemoteConnection();

        foreach (var k in Kinds) _kind.Items.Add(HostMethod.KindChoiceName(k));
        _kind.SelectedIndex = Array.IndexOf(Kinds, _m.Kind);
        _name.Text = _m.Name ?? "";
        _user.Text = _m.User ?? "";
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
        _start.Text = c.StartPath;
        _url.Text = _m.Url ?? "";
        _url.PlaceholderText = L.T("puste = ") + "https://" + host.Address;
        _share.Text = _m.Share ?? "";
        _program.Text = _m.Program ?? "";
        _args.Text = _m.Arguments ?? "";
        int port = _m.Kind == HostMethodKind.Files ? c.Port : host.PortFor(_m);
        _port.Text = port > 0 ? port.ToString() : "";

        var kindForm = RemoteUi.Form(out var row);
        row(L.T("Rodzaj"), _kind, null);
        var userForm = RemoteUi.Form(out row);
        row(L.T("Użytkownik"), _user, null);
        var moreForm = RemoteUi.Form(out row, InMore);
        row(L.T("Nazwa"), _name, null);
        var portLine = new DockPanel();
        DockPanel.SetDock(_port, Dock.Left);
        portLine.Children.Add(_port);
        _portHint.Margin = new Thickness(10, 0, 0, 0);
        _portHint.VerticalAlignment = VerticalAlignment.Center;
        portLine.Children.Add(_portHint);
        row(L.T("Port"), portLine, null);

        // Terminal SSH: klucz hosta albo hasło (ssh zapyta w terminalu).
        _sshAuth.Items.Add(_host.KeyPath != null ? L.T($"Klucz prywatny ({Path.GetFileName(_host.KeyPath)})") : L.T("Automatycznie (klucze z .ssh i agenta, potem hasło)"));
        _sshAuth.Items.Add(L.T("Hasło (ssh zapyta w terminalu)"));
        _sshAuth.SelectedIndex = _m.PasswordLogin ? 1 : 0;
        _sshAuth.ToolTip = L.T("Hasło: ssh pomija klucze i pyta o hasło w oknie terminala - program go nie zapisuje ani nie przekazuje.");
        var sshForm = RemoteUi.Form(out var srow);
        var sshNote = new System.Windows.Controls.Border { Child = Pieces.Text(L.T("Otwiera terminal i łączy się z tym hostem poleceniem ssh."), 12, muted: true) };
        sshNote.SetBinding(HeightProperty, new System.Windows.Data.Binding(nameof(ActualHeight)) { Source = _protocol }); // tyle co lista „Protokół”
        srow("", sshNote, null);
        _detect.SetBinding(HeightProperty, new System.Windows.Data.Binding(nameof(ActualHeight)) { Source = _protocol }); // wiersz „Protokół” ma wysokość listy
        var sshLogin = RemoteUi.Form(out srow, InMore);
        srow(L.T("Logowanie"), _sshAuth, null);

        var protocolForm = RemoteUi.Form(out var frow);
        _detect.Click += async (_, _) => await Detect();
        frow(L.T("Protokół"), _protocol, _detect);
        var files = RemoteUi.Form(out frow, InMore);
        frow(L.T("Logowanie"), _auth, null);
        var keyRow = RemoteUi.Form(out var krow, InMore);
        krow(L.T("Plik klucza"), _keyFile, _keyBrowse);
        _keyBrowse.Click += (_, _) =>
        {
            var dlg = new OpenFileDialog { Title = L.T("Wybierz klucz prywatny"), Filter = L.T("Wszystkie pliki|*.*"), InitialDirectory = Directory.Exists(SshKeys.Folder) ? SshKeys.Folder : "" };
            if (dlg.ShowDialog(this) == true) _keyFile.Text = dlg.FileName;
        };
        frow(L.T("Folder startowy"), _start, null);
        // Pola i wskazówki protokołu: jedno miejsce, wielkie na najdłuższe z nich.
        static TextBlock Hint(string text) => Pieces.Text(text, 12, muted: true);
        _sftpBox = new StackPanel { Children = { keyRow, _sshInfo } };
        _davBox = new StackPanel { Children = { Hint(WebDavHints.PathHint) } };
        _ftpsBox = new StackPanel { Children = { _implicit, Hint(L.T("Zaznacz tylko wtedy, gdy tak ustawiono serwer. Zwykle serwer przechodzi na szyfrowanie sam, na porcie 21. Gdy nie wiesz, użyj „Wykryj”.")) } };
        _protocolBox = new Variants(_sftpBox, _ftpsBox, _davBox) { Margin = new Thickness(0, 6, 0, 0) };
        var filesBox = new StackPanel { Children = { files, _protocolBox } };
        string? trusted = c.HostKeySha256 != null ? L.T($"Zaufany klucz serwera: {c.HostKeyAlgorithm} {c.HostKeySha256}")
            : c.CertificateSha256 != null ? L.T($"Zaufany certyfikat serwera (SHA256): {c.CertificateSha256}") : null;
        if (trusted != null) filesBox.Children.Add(Hint(trusted + L.T("\nZmiana adresu, portu albo protokołu go skasuje.")));

        var web = RemoteUi.Form(out var wrow);
        wrow(L.T("Adres strony"), _url, null);

        var smbForm = RemoteUi.Form(out var brow);
        brow(L.T("Udział"), _share, null);
        var smbNote = new StackPanel { Children = { Hint(L.T("Otwiera \\\\adres\\udział w panelu. Hasło pamięta Windows (okno logowania z „Zapamiętaj moje poświadczenia”), użytkownik z hosta albo z tego sposobu jest w nim od razu wpisany.")) } };

        var custom = RemoteUi.Form(out var crow, InMore);
        var browse = new Button { Content = L.T("Przeglądaj…") };
        browse.Click += (_, _) =>
        {
            var dlg = new OpenFileDialog { Title = L.T("Wybierz program"), Filter = L.T("Programy|*.exe;*.cmd;*.bat|Wszystkie pliki|*.*") };
            if (dlg.ShowDialog(this) == true) _program.Text = dlg.FileName;
        };
        crow(L.T("Plik programu"), _program, browse);
        crow(L.T("Argumenty"), _args, null);
        var customBox = new StackPanel { Children = { custom, Hint(L.T("Zmienne w argumentach: {host} i {address} (adres), {name} (nazwa hosta), {port}, {user}, {key} (plik klucza).")) } };

        var launchGrid = RemoteUi.Form(out var lrow);
        var manage = new Button { Content = L.T("Programy…"), ToolTip = L.T("Programy połączeń: własne rodzaje (TightVNC, RealVNC, PuTTY…) na tym komputerze") };
        _launch.ToolTip = L.T("Własne rodzaje połączeń z „Programy połączeń” (ustawienia tego komputera). Program i argumenty bierze z rodzaju.");
        lrow(L.T("Program"), _launch, manage);
        var launchNote = Hint(L.T("Połączenie otwiera się w osobnym programie. Listę programów na tym komputerze zmienisz przyciskiem „Programy…”."));
        smbNote.Margin = launchNote.Margin = new Thickness(0, 6, 0, 0);

        // Od góry: rozciągnięta do wysokości największego wariantu siatka rozkładała zapas na wiersze i przesuwała je o piksel.
        foreach (var variant in new FrameworkElement[] { sshForm, protocolForm, smbForm, web, launchGrid, filesBox, smbNote, launchNote, customBox }) variant.VerticalAlignment = VerticalAlignment.Top;
        (_sshForm, _protocolForm, _smbForm, _webForm, _launchForm) = (sshForm, protocolForm, smbForm, web, launchGrid);
        (_sshMore, _filesMore, _smbNote, _launchNote, _customMore) = (new StackPanel { Children = { sshLogin } }, filesBox, smbNote, launchNote, customBox);
        _target = new Variants(_sshForm, _protocolForm, _smbForm, _webForm, _launchForm);
        _more = new Variants(_sshMore, _filesMore, _smbNote, _launchNote, _customMore);
        _folds = new Folds(trusted == null ? 282 : 340, nameWidth: 60) { Margin = new Thickness(0, 10, 0, 0) };
        _moreFold = _folds.Add(L.T("Więcej"), "", new StackPanel { Margin = new Thickness(0, 0, 14, 0), Children = { moreForm, _more } });

        FillLaunch(Initial());
        _launch.SelectionChanged += (_, _) =>
        {
            if (_fillingLaunch) return;
            FollowDefaultPort();
            OpenIfNeeded();
        };
        manage.Click += (_, _) =>
        {
            var keep = LaunchTag;
            if (!HostLaunch.ShowSettings(this)) return;
            // Rodzaj po zapisie to nowy obiekt: wybór po Id.
            FillLaunch(keep is HostLauncher l ? HostLaunchers.Current?.FindLauncher(l.Id) : keep);
            FollowDefaultPort();
        };
        _kind.SelectionChanged += (_, _) =>
        {
            Idle();
            FillLaunch(LaunchTag);
            FollowDefaultPort();
            OpenIfNeeded();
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
            UpdateAll();
        }
        _protocol.SelectionChanged += (_, _) =>
        {
            Idle();
            FollowPort();
            OpenIfNeeded();
        };
        _implicit.Checked += (_, _) => FollowPort();
        _implicit.Unchecked += (_, _) => FollowPort();
        _auth.SelectionChanged += (_, _) => UpdateAll();
        // Wynik „Wykryj” dotyczył poprzedniego portu i protokołu.
        _port.TextChanged += async (_, _) =>
        {
            Idle();
            // Wpisany port: sprawdzenie po chwili bez pisania (nie przy każdym znaku).
            var typed = _port.Text;
            await Task.Delay(600);
            if (typed == _port.Text) CheckFtpTls();
        };

        foreach (var box in new TextBox[] { _name, _port, _start, _keyFile, _program }) box.TextChanged += (_, _) => About();
        _sshAuth.SelectionChanged += (_, _) => About();
        _url.TextChanged += (_, _) => UpdateAll();

        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 10), Children = { kindForm, _target, userForm, _folds } };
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
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            var remove = new Button { Content = L.T("Usuń połączenie"), MinWidth = 90, Margin = new Thickness(0, 0, 8, 0) };
            remove.Click += (_, _) =>
            {
                if (!Pieces.Confirm(this, L.T("Usuń połączenie"), L.T($"Usunąć sposób połączenia „{_original.DisplayName}” z hosta {_host.DisplayName}?"), L.T("Usuń"), L.T("Anuluj"))) return;
                Removed = true;
                DialogResult = true;
            };
            actions.Children.Add(remove);
            if (_original.Kind is HostMethodKind.Files or HostMethodKind.Rdp)
            {
                var nothing = L.T("Program nie pamięta hasła tego sposobu połączenia.");
                var forget = new Button { Content = L.T("Zapomnij hasło"), MinWidth = 90, ToolTip = L.T("Usuwa zapamiętane hasło zaznaczonego sposobu połączenia (pliki: hasło albo hasło klucza, pulpit zdalny: hasło RDP)") };
                Pieces.Enable(forget, HostActions.CanForgetPassword(_host, _original), nothing);
                forget.Click += (_, _) =>
                {
                    if (!HostDialog.AskForget(this, _original)) return;
                    HostActions.ForgetPassword(_host, _original);
                    Pieces.Enable(forget, false, nothing);
                    Status.Ok(L.T($"Zapomniano hasło: {_original.DisplayName}. Przy następnym połączeniu program zapyta o nie od nowa."));
                };
                actions.Children.Add(forget);
            }
            body.Children.Add(actions);
        }
        Idle(); // miejsce na wynik i błąd
        var save = Primary(title != null ? L.T("Zapisz w Hostach") : isNew ? L.T("Dodaj") : L.T("Zapisz"), Save);
        SetBody(new StackPanel { Children = { body, new System.Windows.Controls.Border { Child = Buttons(save, Cancel()), Padding = new Thickness(20, 0, 20, 20) } } });
        _shownDefault = DefaultPort;
        UpdateAll();
        if (Own() || Needed()) _folds.Open(_moreFold);
    }

    void About() => _moreFold.About(Kind switch
    {
        HostMethodKind.Files => MethodText.Files(Protocol, _name.Text, PortOrDefault, Auth, _start.Text, _keyFile.Text, _host.KeyPath),
        HostMethodKind.Ssh => MethodText.Ssh(_name.Text, PortOrDefault, _sshAuth.SelectedIndex == 1, _host.KeyPath),
        HostMethodKind.Custom when LaunchTag == null => MethodText.Other(_name.Text, PortOrDefault, _program.Text),
        _ => MethodText.Other(_name.Text, _port.IsEnabled ? PortOrDefault : 0),
    });

    /// <summary>Bez tego się nie połączy, a wartości z góry nie ma.</summary>
    bool Needed() => Kind switch
    {
        HostMethodKind.Custom => LaunchTag == null && string.IsNullOrWhiteSpace(_program.Text),
        HostMethodKind.Files => RemoteConnection.IsWebDav(Protocol) && string.IsNullOrWhiteSpace(_start.Text)
            || Auth == RemoteAuth.Key && string.IsNullOrWhiteSpace(_keyFile.Text) && _host.KeyPath == null,
        _ => false,
    };

    /// <summary>Pod „Więcej” jest coś, co ktoś ustawił sam.</summary>
    bool Own() => !string.IsNullOrWhiteSpace(_name.Text) || PortOrDefault != DefaultPort || Kind switch
    {
        HostMethodKind.Files => Implicit || Auth != RemoteConnection.DefaultAuth(Protocol) || !string.IsNullOrWhiteSpace(_start.Text) || !string.IsNullOrWhiteSpace(_keyFile.Text),
        HostMethodKind.Custom => LaunchTag == null,
        HostMethodKind.Ssh => _sshAuth.SelectedIndex == 1,
        _ => false,
    };

    void OpenIfNeeded()
    {
        if (Needed()) _folds.Open(_moreFold);
    }

    /// <summary>Protokół bez szyfrowania: ostrzeżenie widać także przy zwiniętym „Więcej”.</summary>
    string? Unsafe() => Kind != HostMethodKind.Files ? null : Protocol switch
    {
        RemoteProtocol.Ftp => L.T("FTP nie szyfruje: hasło i pliki może po drodze odczytać każdy. Jeśli serwer to umie, wybierz FTPS albo SFTP."),
        RemoteProtocol.WebDavHttp => L.T("Bez szyfrowania pliki, a czasem i hasło, może po drodze odczytać każdy. Jeśli serwer to umie, wybierz WebDAV (HTTPS)."),
        _ => null,
    };

    void Idle()
    {
        if (Unsafe() is { } warning) Status.Warn(warning);
        else Status.Clear();
    }

    /// <summary>Błąd w polu pod „Więcej”: sekcja się otwiera, żeby było widać, co poprawić.</summary>
    void Problem(string text, System.Windows.Controls.Control box)
    {
        _folds.Open(_moreFold);
        box.Focus();
        Status.Error(text);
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
        UpdateAll();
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

    void UpdateAll()
    {
        var k = Kind;
        for (int i = 0; i < _auth.Items.Count; i++)
            Pieces.Enable((ComboBoxItem)_auth.Items[i], RemoteConnection.AuthAllowed(Protocol, RemoteConnection.AuthChoices[i]),
                RemoteConnection.AuthChoices[i] == RemoteAuth.Anonymous ? L.T("SFTP nie ma logowania bez hasła i bez klucza.") : L.T("Klucze SSH działają tylko przy SFTP."));
        if (_auth.SelectedIndex < 0 || !((ComboBoxItem)_auth.Items[_auth.SelectedIndex]).IsEnabled)
            _auth.SelectedIndex = Array.IndexOf(RemoteConnection.AuthChoices, RemoteConnection.DefaultAuth(Protocol));
        _keyFile.IsEnabled = _keyBrowse.IsEnabled = Auth is RemoteAuth.Key or RemoteAuth.Auto;
        _keyFile.PlaceholderText = Auth == RemoteAuth.Agent ? L.T("niepotrzebny: klucze ma agent SSH")
            : Auth is not (RemoteAuth.Key or RemoteAuth.Auto) ? L.T("niepotrzebny przy logowaniu hasłem")
            : _host.KeyPath != null ? L.T($"puste = klucz hosta ({Path.GetFileName(_host.KeyPath)})")
            : Auth == RemoteAuth.Auto ? L.T("puste = klucze z agenta i .ssh") : L.T("wybierz plik klucza prywatnego");
        ShowSshInfo();
        _protocolBox.Show(Protocol switch
        {
            RemoteProtocol.Ftps => _ftpsBox,
            RemoteProtocol.Ftp => null,
            RemoteProtocol.WebDav or RemoteProtocol.WebDavHttp => _davBox,
            _ => _sftpBox,
        });
        _start.PlaceholderText = RemoteConnection.IsWebDav(Protocol) ? L.T("np. /remote.php/dav/files/jan albo cały adres https://…") : L.T("puste = katalog domowy");
        _target.Show(k switch
        {
            HostMethodKind.Files => _protocolForm,
            HostMethodKind.Web => _webForm,
            HostMethodKind.Smb => _smbForm,
            HostMethodKind.Ssh => _sshForm,
            _ => _launchForm,
        });
        _more.Show(k switch
        {
            HostMethodKind.Files => _filesMore,
            HostMethodKind.Web => null,
            HostMethodKind.Smb => _smbNote,
            HostMethodKind.Ssh => _sshMore,
            HostMethodKind.Custom when LaunchTag == null => _customMore,
            _ => _launchNote,
        });
        bool inUrl = k == HostMethodKind.Web && !string.IsNullOrWhiteSpace(_url.Text);
        _port.IsEnabled = k != HostMethodKind.Smb && !inUrl; // adres udziału nie ma portu, a adres strony ma swój
        _portHint.Text = k == HostMethodKind.Smb ? L.T("udział sieciowy nie używa numeru portu") : inUrl ? L.T("port podaje adres strony") : DefaultPort > 0 ? L.T($"domyślnie {DefaultPort}") : "";
        _user.IsEnabled = k != HostMethodKind.Web;
        _user.PlaceholderText = MethodText.UserHint(k, _host.User);
        CheckFtpTls();
        About();
    }

    async Task Detect()
    {
        int p = PortOrDefault;
        var address = _host.Address.Trim();
        if (address.Length == 0)
        {
            Status.Warn(L.T("Najpierw wpisz adres hosta."));
            return;
        }
        _detect.IsEnabled = false;
        Status.Info(L.T($"Sprawdzam port {p}…"));
        try
        {
            var r = await RemoteProbe.DetectAsync(address, p);
            var current = new RemoteConnection { Protocol = Protocol, FtpsImplicit = Implicit };
            if (RemoteProbe.SuggestFor(r, current) is { } s)
            {
                _protocol.SelectedIndex = Array.IndexOf(Protocols, s.Protocol);
                _implicit.IsChecked = s.FtpsImplicit;
                _port.Text = p.ToString(); // zmiana protokołu nie może podmienić sprawdzonego portu na domyślny
                var found = L.T($"Na porcie {p} działa {r.Describe()}. Ustawiono: {s.Name}.");
                if (Unsafe() is { } warning) Status.Warn(found + " " + warning);
                else Status.Ok(found);
            }
            else Status.Warn(RemoteProbe.NoFileServer(r, address, p), (L.T("Spróbuj ponownie"), () => _ = Detect()));
        }
        catch (Exception ex)
        {
            Status.Error(L.T($"Nie udało się sprawdzić portu: {ex.Message}"), (L.T("Spróbuj ponownie"), () => _ = Detect()));
        }
        finally
        {
            _detect.IsEnabled = true;
        }
    }

    /// <summary>Co ssh wie o adresie (~/.ssh/config, ssh -G) i stan agenta; alias uzupełnia puste pola jak w terminalu.</summary>
    async void ShowSshInfo()
    {
        bool sftp = Kind == HostMethodKind.Files && Protocol == RemoteProtocol.Sftp;
        var address = _host.Address.Trim();
        var key = sftp && address.Length > 0 ? address : null;
        if (key == null || key == _sshInfoFor) return;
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
    }

    // Zwykły FTP: okno samo sprawdza port (bez logowania); serwer z AUTH TLS = podpowiedź i przycisk „Przełącz na FTPS”.
    string? _tlsChecked;

    void ToFtps()
    {
        int p = PortOrDefault;
        _protocol.SelectedIndex = Array.IndexOf(Protocols, RemoteProtocol.Ftps);
        _implicit.IsChecked = false;
        _port.Text = p.ToString(); // ten sam port, tylko z szyfrowaniem
    }

    async void CheckFtpTls()
    {
        bool ftp = Kind == HostMethodKind.Files && Protocol == RemoteProtocol.Ftp;
        int p = PortOrDefault;
        var address = _host.Address.Trim();
        var key = ftp && address.Length > 0 ? $"{address}|{p}" : null;
        if (key == null || key == _tlsChecked) return;
        _tlsChecked = key;
        ProbeResult r;
        try { r = await RemoteProbe.DetectAsync(address, p); }
        catch { return; }
        if (_tlsChecked != key || Protocol != RemoteProtocol.Ftp || r.Service != ProbedService.FtpWithTls) return;
        Status.Warn(L.T($"Wybrano FTP bez szyfrowania, a serwer na porcie {p} umie FTPS, czyli to samo z szyfrowaniem hasła i plików."),
            (L.T("Przełącz na FTPS"), ToFtps));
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
                Problem(L.T("Port musi być liczbą od 1 do 65535 (albo pusty = domyślny)."), _port);
                return;
            }
            port = p;
        }
        if (Kind == HostMethodKind.Custom && LaunchTag == null && _program.Text.Trim().Length == 0)
        {
            Problem(L.T("Podaj program albo wybierz rodzaj z listy „Program”."), _program);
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
                Problem(keyProblem, _keyFile);
                return;
            }
        }
        var user = _user.Text.Trim();
        // Ta sama reguła co przy uruchamianiu: RDP dopuszcza spacje w środku (konta typu „Jan Kowalski”).
        if (HostCommand.CheckUser(user, required: false, allowSpaces: Kind is HostMethodKind.Rdp or HostMethodKind.Smb) is { } userProblem)
        {
            Status.Error(userProblem);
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
        switch (Kind is HostMethodKind.Custom or HostMethodKind.Rdp or HostMethodKind.Vnc ? LaunchTag : null)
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
            _c.Protocol = Protocol;
            _c.FtpsImplicit = Implicit;
            _c.Port = port ?? DefaultPort;
            _c.Auth = Auth;
            _m.KeyPath = _c.Auth is RemoteAuth.Key or RemoteAuth.Auto && keyFile.Length > 0 ? keyFile : null;
            var s = WebDavHints.StartPath(Protocol, _start.Text);
            _c.StartPath = s.Length == 0 ? "" : RemotePath.Normalize(s.StartsWith('/') ? s : "/" + s);
            _m.Connection = _c;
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
    readonly ComboBox _policy = new() { MinWidth = 180 };
    readonly TextBlock _count = Steady.Line(Pieces.Text("", 13));
    readonly Button _import;

    public List<HostEntry> Selected { get; } = new();
    public DuplicatePolicy Policy { get; private set; } = DuplicatePolicy.Skip;

    public HostImportDialog(string source, List<HostImportItem> items, HostsDatabase db) : base(L.T($"Import hostów: {source}"), 680)
    {
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        var duplicates = HostsBundle.Duplicates(db, new HostsDatabase { Hosts = items.Select(i => i.Host).ToList() });
        _import = Primary(L.T("Importuj"), async () =>
        {
            if (!await HostsVaultUi.EnsureUnlockedAsync(this)) return; // baza mogła się zablokować przy otwartym oknie
            Selected.AddRange(_rows.Where(r => r.Box.IsChecked == true).Select(r => r.Item.Host));
            Policy = (DuplicatePolicy)Math.Max(0, _policy.SelectedIndex);
            DialogResult = true;
        });

        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 10) };
        body.Children.Add(Pieces.Text(L.T($"Znaleziono {items.Count} {L.Pl(items.Count, "host", "hosty", "hostów")}. Zaznaczone trafią do grupy „{HostImport.ImportGroup}”. ") +
                                      L.T("Hasła nie są importowane - podasz je przy pierwszym połączeniu."), 12, muted: true));
        var list = new StackPanel { Margin = new Thickness(8, 4, 8, 4) };
        foreach (var item in items)
        {
            var h = item.Host;
            bool dup = duplicates.Contains(h);
            var text = new StackPanel();
            text.Children.Add(Pieces.Text(h.DisplayName + (dup ? L.T("   (już jest w bazie)") : ""), 13, bold: true));
            var methods = string.Join(", ", h.Methods.Select(m => m.DisplayName + (m.Kind == HostMethodKind.Ssh || m.Port != null ? $" :{h.PortFor(m)}" : "")));
            text.Children.Add(Pieces.Text($"{(h.User.Length > 0 ? h.User + "@" : "")}{h.Address} · {methods}" +
                                          (h.KeyPath != null ? L.T($" · klucz {Path.GetFileName(h.KeyPath)}") : "") + $" · {item.Source}", 12, muted: true));
            foreach (var note in item.Notes) text.Children.Add(Pieces.Text("⚠ " + note, 12, color: Look.Warning));
            var box = new CheckBox { Content = text, IsChecked = !dup, Margin = new Thickness(0, 4, 0, 4), VerticalContentAlignment = VerticalAlignment.Top };
            box.Checked += (_, _) => Count();
            box.Unchecked += (_, _) => Count();
            _rows.Add((item, box));
            list.Children.Add(box);
        }
        body.Children.Add(Card(new ScrollViewer { Content = list, MaxHeight = 380, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }));

        var all = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        var selAll = new Button { Content = L.T("Zaznacz wszystkie"), Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(10, 4, 10, 4) };
        selAll.Click += (_, _) => { foreach (var (_, b) in _rows) b.IsChecked = true; };
        var selNone = new Button { Content = L.T("Odznacz wszystkie"), Padding = new Thickness(10, 4, 10, 4) };
        selNone.Click += (_, _) => { foreach (var (_, b) in _rows) b.IsChecked = false; };
        _count.Margin = new Thickness(10, 0, 0, 0);
        _count.VerticalAlignment = VerticalAlignment.Center;
        all.Children.Add(selAll);
        all.Children.Add(selNone);
        all.Children.Add(_count);
        body.Children.Add(all);

        if (duplicates.Count > 0)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            var l = Pieces.Text(L.T("Hosty, które już są w bazie:"), 13);
            l.VerticalAlignment = VerticalAlignment.Center;
            l.Margin = new Thickness(0, 0, 10, 0);
            line.Children.Add(l);
            _policy.Items.Add(L.T("Pomiń"));
            _policy.Items.Add(L.T("Zastąp"));
            _policy.Items.Add(L.T("Zachowaj oba"));
            _policy.SelectedIndex = 0;
            line.Children.Add(Steady.Choice(_policy));
            body.Children.Add(line);
        }
        SetBody(new StackPanel { Children = { body, new System.Windows.Controls.Border { Child = Buttons(_import, Cancel()), Padding = new Thickness(20, 0, 20, 20) } } });
        Count();
    }

    void Count()
    {
        int n = _rows.Count(r => r.Box.IsChecked == true);
        _count.Text = L.T($"Zaznaczono: {n} z {_rows.Count}");
        Pieces.Enable(_import, n > 0, L.T("Zaznacz co najmniej jeden host do zaimportowania."));
    }
}
