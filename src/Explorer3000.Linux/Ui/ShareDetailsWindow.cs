using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sharing;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Szczegóły udostępnienia (jedno okno na udostępnienie). Na wierzchu to, po co się tu przychodzi: adres, hasło i kod QR
/// dla drugiej osoby. Reszta (telewizor, dysk sieciowy, certyfikat, zapora, dziennik) w sekcjach pod spodem.
/// </summary>
public sealed class ShareDetailsWindow : DialogWindow
{
    readonly string _id;
    readonly TextBlock _state = Pieces.Line("", 16, bold: true), _path = Steady.Line(Look.Text("", 13, muted: true));
    readonly TextBlock _rights = Steady.Room(Look.Text("", 13, bold: true), L.T("bez hasła, tylko odczyt"), L.T("tylko wysyłanie do mnie"), L.T("tylko odczyt"), L.T("odczyt i zapis"));
    readonly Button _others = new() { Content = "+1", HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
    readonly TextBlock _qrMissing = Pieces.Empty("");
    readonly Image _qr = new() { Width = 172, Height = 172, Stretch = Stretch.Uniform };
    readonly SelectableTextBlock _tip = new() { FontSize = 13, LineHeight = 18, TextWrapping = TextWrapping.Wrap };
    readonly HelpMark _more = new(L.T("Jak się połączyć"));
    readonly Button _main, _stop;
    readonly ListBox _log = new() { FontFamily = new FontFamily("monospace"), FontSize = 12 };
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    // Zależą od sposobu udostępnienia, więc powstają razem (Build).
    Variants _qrPlace = null!;
    Slot? _othersSlot;
    Button _show = null!;
    CopyRow _address = null!, _user = null!, _password = null!;
    CopyRow? _address2, _fingerprint, _davLinux, _davOther;
    Fold _logFold = null!;
    Fold? _login;
    Button? _tvButton;
    TextBlock? _tvText;
    Control? _tvLink;
    ShareLog? _logSource;
    string? _secret;
    bool _secretShown;
    (ShareState, int)? _shown;
    (ShareProtocol, ShareLogin)? _built;
    (string Code, DateTime UntilUtc)? _tvCode;
    bool _closed;

    SharedFolder? Share => App.Config.SharedFolders.FirstOrDefault(s => s.Id == _id);

    public ShareDetailsWindow(SharedFolder share) : base(L.T($"Udostępnienie: {share.Name}"), 800)
    {
        _id = share.Id;
        ShowInTaskbar = true;
        RenderOptions.SetBitmapInterpolationMode(_qr, Avalonia.Media.Imaging.BitmapInterpolationMode.None);

        // Jeden zielony przycisk: najpierw uruchamia, a gdy folder już jest dostępny, daje następny krok.
        string start = L.T("Uruchom"), all = L.T("Kopiuj adres i hasło do wysłania"), address = L.T("Kopiuj adres do wysłania"), copied = L.T("Skopiowano");
        _main = Steady.Captions(AddButton(start, () => { }, primary: true), start, all, address, copied);
        _main.Click += async (_, _) =>
        {
            if (Share is not { } s) return;
            if (!ShareManager.IsRunning(s.Id))
            {
                ShareUi.Start(s);
                return;
            }
            await Pieces.CopyAsync(this, Message(s));
            _main.Content = copied;
            DispatcherTimer.RunOnce(() => Refresh(force: true), TimeSpan.FromSeconds(2));
        };
        _stop = AddButton(L.T("Zatrzymaj"), () =>
        {
            if (Share is { } s) ShareUi.Stop(s);
        });
        AddButton(L.T("Edytuj…"), () =>
        {
            if (Share is { } s) ShareUi.Edit(s);
        });
        AddButton(L.T("Zamknij"), () => Close());
        _log.Styles.Add(new Avalonia.Styling.Style(x => Avalonia.Styling.Selectors.OfType<ListBoxItem>(x))
        {
            Setters = { new Avalonia.Styling.Setter(PaddingProperty, new Thickness(8, 2)), new Avalonia.Styling.Setter(MinHeightProperty, 0.0) },
        });
        Build(share);
        Refresh();

        ShareManager.Changed += OnChanged;
        ShareUi.ListChanged += OnListChanged;
        _timer.Tick += (_, _) => Refresh();
        Opened += async (_, _) =>
        {
            _timer.Start();
            if (Share is { Login: ShareLogin.Password } s) _secret = await LoadPasswordAsync(s);
            Refresh(force: true);
            // Bez hasła do udziału nikt się nie połączy: droga do niego jest od razu rozwinięta.
            if (_secret == null && _login is { } login && Share is { Login: ShareLogin.Password }) Sections.Open(login);
            if (Share is { Protocol: ShareProtocol.Smb } smb) await ShareManager.RefreshSystemAsync(new[] { smb });
        };
        Closed += (_, _) =>
        {
            _closed = true;
            _timer.Stop();
            ShareManager.Changed -= OnChanged;
            ShareUi.ListChanged -= OnListChanged;
            if (_logSource != null) _logSource.Added -= OnLog;
        };
    }

    Folds Sections { get; set; } = null!;

    /// <summary>Hasło do pokazania: SMB = hasło Samby z kreatora logowania, inne = hasło udostępnienia.</summary>
    static Task<string?> LoadPasswordAsync(SharedFolder s) =>
        Task.Run(() => s.Protocol == ShareProtocol.Smb ? ShareManager.SambaPassword() : ShareManager.Password(s));

    /// <summary>Kto się loguje: SMB = konto Samby, inne = użytkownik udostępnienia, null = bez logowania.</summary>
    static string? User(SharedFolder s) => s.Login == ShareLogin.Guest ? null
        : s.Protocol == ShareProtocol.Smb ? SmbNames.LoginName(App.Config.SambaLogin) : s.User;

    string Message(SharedFolder s) => ShareEdit.Message(s, ShareManager.Addresses(s), User(s), _secret);

    void OnChanged(string id)
    {
        if (id != _id) return;
        Dispatcher.UIThread.Post(() =>
        {
            _tvCode = null; // zmiana stanu = serwer zatrzymany albo od nowa - stary kod już nie działa
            Refresh(force: true);
        });
    }

    void OnListChanged() => Dispatcher.UIThread.Post(async () =>
    {
        if (Share is not { } s)
        {
            Close();
            return;
        }
        Title = L.T($"Udostępnienie: {s.Name}");
        _secret = s.Login == ShareLogin.Password ? await LoadPasswordAsync(s) : null;
        if (_closed) return;
        if (_built != (s.Protocol, s.Login)) Build(s);
        Refresh(force: true);
    });

    void OnLog(ShareEvent e) => Dispatcher.UIThread.Post(() =>
    {
        _log.Items.Add(LogLine(e));
        _log.ScrollIntoView(_log.Items.Count - 1);
        _logFold.About(e.Text);
    });

    static string LogLine(ShareEvent e) => $"{e.Time:HH:mm:ss}  {(e.Client ?? "").PadRight(15)}  {e.Text}";

    /// <summary>Układ okna. Od nowa tylko wtedy, gdy ktoś zmienił w edycji sposób udostępnienia albo logowania.</summary>
    void Build(SharedFolder s)
    {
        _built = (s.Protocol, s.Login);
        _othersSlot = null;
        _tvButton = null;
        _tvText = null;
        _tvLink = null;
        _login = null;
        _address2 = _fingerprint = _davLinux = _davOther = null;
        foreach (var kept in new Control[] { _state, _path, _rights, _tip, _more, _log, _qr, _qrMissing, _others }) Detach(kept);
        Body.Children.Clear(); // układ: przy budowaniu okna albo po zmianie sposobu udostępnienia, wysokość okna jest stała

        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,Auto"), Height = 24, Children = { _state, _path, _rights } };
        _state.VerticalAlignment = _path.VerticalAlignment = _rights.VerticalAlignment = VerticalAlignment.Center;
        _path.TextAlignment = _rights.TextAlignment = TextAlignment.Right;
        Grid.SetColumn(_path, 1);
        Grid.SetColumn(_rights, 2);
        Body.Children.Add(head);

        var show = Steady.Captions(new Button { Content = _secretShown ? L.T("Ukryj") : L.T("Pokaż") }, L.T("Pokaż"), L.T("Ukryj"));
        show.Click += (_, _) =>
        {
            _secretShown = !_secretShown;
            show.Content = _secretShown ? L.T("Ukryj") : L.T("Pokaż");
            Refresh(force: true);
        };
        show.Margin = new Thickness(6, 0, 0, 0);
        _show = show;
        var rows = CopyRow.Grid(s.Protocol == ShareProtocol.Smb ? 150 : 84, extra: true);
        if (s.Protocol == ShareProtocol.Smb)
        {
            _address = new CopyRow(rows, "Windows"); // i18n: bez tłumaczenia
            _address2 = new CopyRow(rows, L.T("Mac, Linux, telefon"));
        }
        else
        {
            // Komputer w dwóch sieciach ma dwa adresy: w polu stoi ten, który jest w kodzie QR, reszta pod „+1”.
            _othersSlot = new Slot(_others) { HorizontalAlignment = HorizontalAlignment.Stretch };
            _address = new CopyRow(rows, L.T("Adres"), extra: _othersSlot);
        }
        _user = new CopyRow(rows, L.T("Użytkownik"));
        _password = new CopyRow(rows, L.T("Hasło"), extra: s.Login == ShareLogin.Password ? show : null);

        var tip = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Height = s.Protocol == ShareProtocol.Smb ? 44 : 76, VerticalAlignment = VerticalAlignment.Bottom };
        tip.Children.Add(new ScrollViewer { Content = _tip, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled });
        _more.Margin = new Thickness(10, 0, 0, 0); // układ: przy budowaniu okna albo po zmianie sposobu udostępnienia
        _more.VerticalAlignment = VerticalAlignment.Top;
        _more.Text = ShareEdit.HowToConnectMore(s);
        Grid.SetColumn(_more, 1);
        tip.Children.Add(_more);

        // Ta sama wysokość przy każdym sposobie: okno nie zmienia wielkości, gdy ktoś go zmieni.
        var right = new DockPanel { Height = 192, LastChildFill = false };
        DockPanel.SetDock(rows, Dock.Top);
        DockPanel.SetDock(tip, Dock.Bottom);
        right.Children.Add(rows);
        right.Children.Add(tip);
        if (s.Protocol == ShareProtocol.Https)
        {
            var code = new Border { Background = Brushes.White, Child = _qr, CornerRadius = new CornerRadius(6), Padding = new Thickness(10) };
            var none = new Border { Child = _qrMissing, CornerRadius = new CornerRadius(6), BorderBrush = Look.Stroke, BorderThickness = new Thickness(1) };
            _qrMissing.Margin = new Thickness(14, 0); // układ: przy budowaniu okna albo po zmianie sposobu udostępnienia
            _qrPlace = new Variants(none, code) { Width = 192, Height = 192 };
            Grid.SetColumn(right, 1);
            right.Margin = new Thickness(20, 0, 0, 0);
            Body.Children.Add(new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Children = { _qrPlace, right } });
        }
        else Body.Children.Add(right);

        Sections = new Folds(176) { Margin = new Thickness(0, 6, 0, 0) };
        // Zapora i SELinux zatrzymują każdego, kto próbuje się połączyć, więc są pierwsze, żółte i od razu rozwinięte.
        var commands = ShareUi.FirewallCommands(ShareEdit.Ports(s))
            .Select(f => (About: L.T($"Zapora {f.Firewall} jest włączona. Żeby inne urządzenia mogły się połączyć, otwórz port w terminalu (tylko dla sieci lokalnej):"), f.Command)).ToList();
        if (s.Protocol == ShareProtocol.Smb && Explorer3000.Linux.Services.SambaShares.SelinuxHint(s.Path) is { } selinux)
            commands.Insert(0, (L.T("SELinux nie wpuści serwera Samby do tego folderu - inne urządzenia dostaną odmowę dostępu. Wpisz w terminalu:"), selinux));
        Fold? blocked = null;
        if (commands.Count > 0)
        {
            var list = new StackPanel { Spacing = 6 };
            foreach (var (about, command) in commands) CommandRow(list, about, command);
            blocked = Sections.Add(L.T("Zapora"), "", list);
            blocked.About(L.T("może zatrzymać połączenia, trzeba wpisać polecenie"), Look.Warning);
        }
        if (s.Protocol == ShareProtocol.Https)
        {
            Sections.Add(L.T("Telewizor i link bez hasła"), L.T("kod do wpisania pilotem albo adres, który sam loguje"), TvPanel(s));
            Sections.Add(L.T("Dysk sieciowy"), L.T("podłączenie jako dysk w Windows, na Macu i w Linuksie"), DavPanel(s));
        }
        if (s.Protocol == ShareProtocol.Smb && ShareManager.System is { } sys) _login = Sections.Add(L.T("Logowanie"), L.T("użytkownik i hasło do udziałów"), LoginPanel(s, sys));
        if (s.Protocol != ShareProtocol.Smb) Sections.Add(L.T("Certyfikat"), L.T("odcisk do porównania na drugim urządzeniu"), CertificatePanel());
        _log.Height = 158; // układ: przy budowaniu okna albo po zmianie sposobu udostępnienia
        _logFold = Sections.Add(L.T("Dziennik połączeń"), L.T("jeszcze nikt się nie łączył"), Look.Framed(_log), scrolls: false);
        Sections.Open(blocked ?? _logFold);
        Body.Children.Add(Sections);
        _logSource = Unfollow();
    }

    ShareLog? Unfollow()
    {
        if (_logSource != null) _logSource.Added -= OnLog;
        return null;
    }

    static void Detach(Control c)
    {
        switch (c.Parent)
        {
            case Panel p: p.Children.Remove(c); break; // układ: tuż przed zbudowaniem okna od nowa
            case Decorator d: d.Child = null; break;
            case ContentControl o: o.Content = null; break; // układ: tuż przed zbudowaniem okna od nowa
        }
    }

    static void CommandRow(StackPanel list, string about, string command)
    {
        list.Children.Add(Look.Text(about, 13));
        var box = new TextBox { Text = command, IsReadOnly = true, FontFamily = new FontFamily("monospace"), FontSize = 12, TextWrapping = TextWrapping.Wrap };
        var copy = Pieces.CopyButton(() => command);
        copy.Margin = new Thickness(6, 0, 0, 0);
        copy.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(copy, 1);
        list.Children.Add(new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { box, copy } });
    }

    static Control LoginPanel(SharedFolder s, ISystemShares sys)
    {
        var panel = new StackPanel { Spacing = 10, Children = { Look.Text(sys.LoginHelp(s), 13) } };
        if (s.Login != ShareLogin.Password) return panel;
        var set = new Button { Content = L.T("Skonfiguruj logowanie…"), HorizontalAlignment = HorizontalAlignment.Left };
        set.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(set) is ShareDetailsWindow { Share: { } now } w) await ShareUi.ConfigureSambaLoginAsync(w, now);
        };
        panel.Children.Add(set);
        return panel;
    }

    Control CertificatePanel()
    {
        var rows = CopyRow.Grid(120);
        _fingerprint = new CopyRow(rows, "SHA-256", lines: 2); // i18n: bez tłumaczenia
        return new StackPanel
        {
            Spacing = 8,
            Children = { Look.Text(L.T("Przeglądarka albo program na drugim urządzeniu pokaże odcisk certyfikatu. Gdy jest taki sam jak tutaj, łączysz się na pewno z tym komputerem."), 13), rows },
        };
    }

    /// <summary>
    /// Bez wpisywania hasła: 6 cyfr dużą czcionką (10 minut, jednorazowe) do wpisania pilotem na stronie logowania
    /// albo adres z kodu QR, który sam loguje.
    /// </summary>
    Control TvPanel(SharedFolder s)
    {
        string make = L.T("Kod dla telewizora"), again = L.T("Nowy kod");
        _tvButton = Steady.Captions(new Button { Content = make, VerticalAlignment = VerticalAlignment.Center }, make, again);
        _tvText = Steady.Room(new TextBlock { FontSize = 30, FontWeight = FontWeight.SemiBold, FontFamily = new FontFamily("monospace"), VerticalAlignment = VerticalAlignment.Center }, "000 000");
        _tvButton.Click += (_, _) =>
        {
            if (Share is { } now) _tvCode = ShareUi.NewTvCode(now);
            Refresh(force: true);
        };
        _tvLink = Pieces.CopyButton(() => Share is { } now ? ShareManager.QrAddress(now) ?? "" : "", L.T("Kopiuj link, który sam loguje"));
        _tvLink.HorizontalAlignment = HorizontalAlignment.Left;
        return new StackPanel
        {
            Spacing = 6,
            Children =
            {
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Height = 40, Children = { _tvButton, _tvText } },
                Look.Text(L.T("Na telewizorze otwórz adres strony, a w polu „kod dla telewizora” wpisz te cyfry. Kod działa 10 minut i tylko raz."), 13, muted: true),
                _tvLink,
                Look.Text(s.Login == ShareLogin.Password
                    ? L.T("Kto dostanie ten link, wejdzie bez hasła, dopóki nie zatrzymasz udostępnienia.")
                    : L.T("Ta strona i tak jest bez hasła, więc wystarczy sam adres."), 13, muted: true),
            },
        };
    }

    /// <summary>Folder jako dysk sieciowy (WebDAV): adresy dla Linuksa, Windows i innych, certyfikat do zaufania, opis pod „?”.</summary>
    Control DavPanel(SharedFolder s)
    {
        var rows = CopyRow.Grid(150);
        _davLinux = new CopyRow(rows, "Linux"); // i18n: bez tłumaczenia
        new CopyRow(rows, "Windows").Set(ShareManager.DavWindowsAddress(s)); // i18n: bez tłumaczenia
        new CopyRow(rows, L.T("Certyfikat dla Windows")).Set(ShareManager.CertificateAddress(s));
        _davOther = new CopyRow(rows, L.T("macOS, aplikacje"));
        var help = new HelpMark(L.T("Dysk sieciowy (WebDAV) krok po kroku"), ShareEdit.DavHelp(s)) { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(10, 2, 0, 0) };
        Grid.SetColumn(help, 1);
        return new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { rows, help } };
    }

    void Refresh(bool force = false)
    {
        // Po zamknięciu (hasło doczytane za późno) podpięłoby się znowu do dziennika i okno żyłoby dalej.
        if (_closed || Share is not { } s) return;
        var st = ShareManager.Status(s.Id);
        if (!force && _shown == (st.State, st.Connections)) return;
        _shown = (st.State, st.Connections);
        bool running = st.State == ShareState.Running, failed = st.State == ShareState.Failed;

        _state.Text = failed ? L.T("Nie działa") : ShareEdit.StateText(st); // układ: jeden wiersz, dłuższy tekst się skraca
        _state.Foreground = running ? Look.Connected : failed ? Look.Error : Look.Muted;
        _path.Text = s.Path;
        _rights.Text = ShareEdit.RightsText(s);

        bool password = s.Login == ShareLogin.Password;
        _main.Content = !running ? L.T("Uruchom") : password && _secret != null ? L.T("Kopiuj adres i hasło do wysłania") : L.T("Kopiuj adres do wysłania");
        var addresses = running ? ShareManager.Addresses(s) : [];
        Pieces.Enable(_main, st.State != ShareState.Starting && (!running || addresses.Count > 0),
            running ? L.T("Komputer nie ma adresu w sieci lokalnej. Podłącz go do sieci.") : L.T("Udostępnienie właśnie się uruchamia."));
        Pieces.Enable(_stop, running, L.T("Udostępnienie nie jest uruchomione."));

        var none = running ? L.T("brak adresu, podłącz komputer do sieci") : L.T("pojawi się po uruchomieniu");
        if (_address2 != null)
        {
            _address.Set(ShareEdit.WindowsAddress(addresses), ShareEdit.WindowsAddress(addresses) == null ? none : null);
            _address2.Set(ShareEdit.OtherAddress(addresses), ShareEdit.OtherAddress(addresses) == null ? none : null);
        }
        else
        {
            _address.Set(addresses.FirstOrDefault(), addresses.Count > 0 ? null : none);
            ShowOthers(addresses.Skip(1).ToList());
        }
        var why = L.T("Folder jest udostępniony bez hasła.");
        _user.Set(User(s), password ? null : L.T("nie trzeba"), why);
        _password.Set(password ? _secret : null,
            !password ? L.T("nie trzeba") : _secret == null ? (s.Protocol == ShareProtocol.Smb ? L.T("nieznane, ustaw je niżej w „Logowanie”") : L.T("brak, ustaw je w „Edytuj…”"))
            : _secretShown ? null : new string('•', 12), password ? null : why);

        Pieces.Enable(_show, _secret != null, L.T("Program nie zna tego hasła."));

        // Miejsce pod adresem: jak się połączyć, a po nieudanym starcie przyczyna i co zrobić.
        _tip.Text = failed ? L.T($"Popraw przyczynę i kliknij „Uruchom”. {SystemMessages.Explain(st.Error ?? "")}") : ShareEdit.HowToConnect(s); // układ: przewija się w polu o stałej wysokości
        _tip.Foreground = failed ? Look.Error : Look.Muted;

        var qr = running && s.Protocol == ShareProtocol.Https ? ShareManager.QrAddress(s) : null;
        if (s.Protocol == ShareProtocol.Https) ShowQr(qr, running);
        _fingerprint?.Set(running ? ShareCertificate.CurrentFingerprint : null, running ? null : L.T("pojawi się po uruchomieniu"));
        var (https, davs) = running ? ShareManager.DavAddresses(s) : ([], []);
        _davLinux?.Set(davs.FirstOrDefault(), davs.Count > 0 ? null : none);
        _davOther?.Set(https.FirstOrDefault(), https.Count > 0 ? null : none);
        if (_tvButton != null)
        {
            var off = !password ? L.T("Strona jest bez hasła, więc kod nie jest potrzebny.") : L.T("Najpierw uruchom udostępnienie.");
            Pieces.Enable(_tvButton, running && password, off);
            Pieces.Enable(_tvLink!, qr != null && password, off);
            bool valid = _tvCode is { } c && c.UntilUtc > DateTime.UtcNow;
            _tvText!.Text = valid ? _tvCode!.Value.Code[..3] + " " + _tvCode.Value.Code[3..] : "";
            ToolTip.SetTip(_tvText, valid ? L.T($"Ważny do {_tvCode!.Value.UntilUtc.ToLocalTime():HH:mm}") : null);
            _tvButton.Content = valid ? L.T("Nowy kod") : L.T("Kod dla telewizora");
        }

        var log = ShareManager.Log(s.Id);
        if (ReferenceEquals(log, _logSource)) return;
        Unfollow();
        _logSource = log;
        _log.Items.Clear();
        foreach (var e in log.Items) _log.Items.Add(LogLine(e));
        log.Added += OnLog;
        if (_log.Items.Count == 0) return;
        _log.ScrollIntoView(_log.Items.Count - 1);
        _logFold.About(log.Items[^1].Text);
    }

    /// <summary>Pozostałe adresy komputera (druga sieć, VPN): klik kopiuje wybrany.</summary>
    void ShowOthers(IReadOnlyList<string> addresses)
    {
        _othersSlot!.Shown = addresses.Count > 0;
        if (addresses.Count == 0) return;
        _others.Content = $"+{addresses.Count}"; // układ: przycisk ma szerokość kolumny
        ToolTip.SetTip(_others, L.T("Inne adresy tego komputera: kliknij, żeby skopiować"));
        var menu = new MenuFlyout();
        foreach (var a in addresses)
        {
            var item = new MenuItem { Header = a };
            item.Click += async (_, _) => await Pieces.CopyAsync(this, a);
            menu.Items.Add(item);
        }
        _others.Flyout = menu;
    }

    /// <summary>Kod QR strony (przy logowaniu hasłem adres zawiera klucz: logowanie bez wpisywania hasła).</summary>
    void ShowQr(string? address, bool running)
    {
        _qrMissing.Text = running ? L.T("Brak adresu w sieci lokalnej. Podłącz komputer do sieci.") : L.T("Kod QR dla telefonu pojawi się po uruchomieniu"); // układ: napis w ramce o stałej wielkości
        var places = _qrPlace.All.ToList();
        if (address != null)
        {
            using var png = new MemoryStream(ShareQr.Png(address));
            _qr.Source = new Avalonia.Media.Imaging.Bitmap(png); // układ: obrazek ma stałą wielkość
        }
        _qrPlace.Show(places[address != null ? 1 : 0]);
    }
}

/// <summary>Wiersz „podpis, wartość, Kopiuj”: miejsce ma od początku, wartość dochodzi po uruchomieniu.</summary>
sealed class CopyRow
{
    /// <summary>Kolumny dla wierszy; <paramref name="extra"/> = miejsce na przycisk za „Kopiuj” („Pokaż”, inne adresy).</summary>
    public static Grid Grid(double label, bool extra = false) => new() { ColumnDefinitions = new ColumnDefinitions(extra ? $"{label},*,Auto,Auto" : $"{label},*,Auto") };

    readonly TextBox _box = new() { IsReadOnly = true, BorderThickness = new Thickness(0), FontSize = 13, VerticalContentAlignment = VerticalAlignment.Center };
    readonly Button _copy;
    string? _value;

    public CopyRow(Grid grid, string label, int lines = 1, Control? extra = null)
    {
        int r = grid.RowDefinitions.Count;
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        _copy = Pieces.CopyButton(() => _value ?? "");
        _box.Height = lines > 1 ? 52 : 32;
        _box.MinHeight = 0;
        _box.Margin = new Thickness(0, 2, 6, 2);
        _box.AcceptsReturn = lines > 1; // jeden adres w linii
        if (lines > 1) _box.TextWrapping = TextWrapping.Wrap;
        var name = Look.Text(label, 13, muted: true);
        name.VerticalAlignment = _box.VerticalAlignment = _copy.VerticalAlignment = VerticalAlignment.Center;
        Control[] cells = extra == null ? [name, _box, _copy] : [name, _box, _copy, extra];
        for (int c = 0; c < cells.Length; c++)
        {
            Avalonia.Controls.Grid.SetRow(cells[c], r);
            Avalonia.Controls.Grid.SetColumn(cells[c], c);
            grid.Children.Add(cells[c]); // układ: przy budowaniu okna albo po zmianie sposobu udostępnienia
        }
    }

    /// <param name="value">To, co się kopiuje; null = nie ma czego.</param>
    /// <param name="shown">Napis zamiast wartości: kropki hasła albo powód, dla którego jej nie ma.</param>
    public void Set(string? value, string? shown = null, string? why = null)
    {
        _value = value;
        _box.Text = shown ?? value ?? ""; // układ: pole ma stałą wysokość i szerokość, dłuższy tekst przewija się w środku
        _box.FontFamily = value != null ? new FontFamily("monospace") : FontFamily.Default;
        Pieces.Enable(_copy, value != null, why ?? L.T("Nie ma jeszcze czego skopiować."));
    }
}
