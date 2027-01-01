using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Explorer3000.Controls;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sharing;
using Button = System.Windows.Controls.Button;
using Image = System.Windows.Controls.Image;
using ListView = System.Windows.Controls.ListView;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Explorer3000.Dialogs;

/// <summary>
/// Szczegóły udostępnienia (jedno okno na udostępnienie). Na wierzchu to, po co się tu przychodzi: adres, hasło i kod QR
/// dla drugiej osoby. Reszta (telewizor, dysk sieciowy, logowanie, certyfikat, dziennik) w sekcjach pod spodem.
/// Linux: <c>ShareDetailsWindow</c>.
/// </summary>
public sealed class ShareDetailsDialog : DialogBase
{
    const double Top1 = 200; // wysokość kodu QR i pól obok niego, ta sama przy każdym sposobie
    readonly string _id;
    readonly StackPanel _body = new() { Margin = new Thickness(20, 4, 20, 20) };
    readonly Button _main, _stop;
    readonly System.Windows.Threading.DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    // Zależą od sposobu udostępnienia, więc powstają razem (Build).
    TextBlock _state = null!, _path = null!, _rights = null!, _tip = null!, _qrMissing = null!;
    Image _qr = null!;
    ListView _log = null!;
    Variants _qrPlace = null!;
    Button _others = null!, _show = null!;
    Slot? _othersSlot, _lockedSlot;
    CopyRow _address = null!, _user = null!, _password = null!;
    CopyRow? _address2, _fingerprint, _davLinux, _davOther;
    Folds _sections = null!;
    Fold _logFold = null!;
    Fold? _login;
    Button? _tvButton, _tvLink;
    TextBlock? _tvText;
    ShareLog? _logSource;
    string? _secret;
    bool _secretShown;
    (ShareState, int, bool)? _shown;
    (ShareProtocol, ShareLogin, bool)? _built;
    (string Code, DateTime UntilUtc)? _tvCode;
    bool _closed;

    SharedFolder? Share => App.Config.SharedFolders.FirstOrDefault(s => s.Id == _id);

    public ShareDetailsDialog(SharedFolder share) : base(L.T($"Udostępnienie: {share.Name}"), 800)
    {
        _id = share.Id;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;

        // Jeden zielony przycisk: najpierw uruchamia, a gdy folder już jest dostępny, daje następny krok.
        string start = L.T("Uruchom"), all = L.T("Kopiuj adres i hasło do wysłania"), address = L.T("Kopiuj adres do wysłania"), copied = L.T("Skopiowano");
        _main = Steady.Captions(Primary(start, () => { }), start, all, address, copied);
        _main.Click += (_, _) =>
        {
            if (Share is not { } s) return;
            if (!ShareManager.IsRunning(s.Id))
            {
                ShareUi.Start(s);
                return;
            }
            Pieces.Copy(ShareEdit.Message(s, ShareManager.Addresses(s), User(s), _secret));
            _main.Content = copied;
            var back = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            back.Tick += (_, _) => { back.Stop(); Refresh(force: true); };
            back.Start();
        };
        _stop = Button(L.T("Zatrzymaj"), () =>
        {
            if (Share is { } s) ShareUi.Stop(s);
        });
        var edit = Button(L.T("Edytuj…"), () =>
        {
            if (Share is { } s) ShareUi.Edit(s);
        });
        var close = Cancel(L.T("Zamknij"));
        close.Click += (_, _) => Close();
        Build(share);
        SetBody(new StackPanel { Children = { _body, new Border { Margin = new Thickness(20, 0, 20, 20), Child = Buttons(_main, _stop, edit, close) } } });
        Refresh();

        ShareManager.Changed += OnChanged;
        ShareUi.ListChanged += OnListChanged;
        _timer.Tick += (_, _) => Refresh(); // liczba połączonych zmienia się bez zdarzenia
        Loaded += async (_, _) =>
        {
            _timer.Start();
            if (Share is { Login: ShareLogin.Password } s) _secret = await LoadPasswordAsync(s);
            Refresh(force: true);
            // Bez konta albo hasła nikt się nie połączy: droga do nich jest od razu rozwinięta.
            if (_secret == null && _login is { } login && Share is { Login: ShareLogin.Password, SeparateAccount: true }) _sections.Open(login);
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

    /// <summary>Hasło do pokazania: osobnego konta do udziałów (SMB) albo udostępnienia. Hasła konta Windows program nie zna.</summary>
    static Task<string?> LoadPasswordAsync(SharedFolder s) =>
        Task.Run(() => s.Protocol == ShareProtocol.Smb ? (s.SeparateAccount ? ShareManager.SambaPassword() : null) : ShareManager.Password(s));

    /// <summary>Kto się loguje: przy SMB osobne konto do udziałów albo konto tego komputera; null = bez logowania albo konta jeszcze nie ma.</summary>
    static string? User(SharedFolder s) => s.Login == ShareLogin.Guest ? null
        : s.Protocol != ShareProtocol.Smb ? s.User
        : s.SeparateAccount ? WindowsSmb.SeparateAccountFull : Environment.UserDomainName + "\\" + Environment.UserName;

    void OnChanged(string id)
    {
        if (id != _id) return;
        Dispatcher.InvokeAsync(() =>
        {
            _tvCode = null; // zmiana stanu = serwer zatrzymany albo od nowa - stary kod już nie działa
            Refresh(force: true);
        });
    }

    void OnListChanged() => Dispatcher.InvokeAsync(async () =>
    {
        if (Share is not { } s)
        {
            Close(); // usunięte
            return;
        }
        Title = L.T($"Udostępnienie: {s.Name}");
        _secret = s.Login == ShareLogin.Password ? await LoadPasswordAsync(s) : null;
        if (_closed) return;
        if (_built != (s.Protocol, s.Login, s.SeparateAccount)) Build(s);
        Refresh(force: true);
    });

    void OnLog(ShareEvent e) => Dispatcher.InvokeAsync(() =>
    {
        _log.Items.Add(LogItem(e));
        _log.ScrollIntoView(_log.Items[^1]);
        _logFold.About(e.Text);
    });

    /// <summary>
    /// Wiersz dziennika z kolorem tekstu z motywu: zwykły napis w ListView WPF-UI dostawał ciemny kolor na ciemnym tle.
    /// </summary>
    static TextBlock LogItem(ShareEvent e)
    {
        var t = new TextBlock { Text = $"{e.Time:HH:mm:ss}  {(e.Client ?? "").PadRight(15)}  {e.Text}" };
        t.SetResourceReference(TextBlock.ForegroundProperty, e.Kind is ShareEventKind.Error or ShareEventKind.LoginFailed or ShareEventKind.Blocked or ShareEventKind.Rejected
            ? "SystemFillColorCriticalBrush"
            : "TextFillColorPrimaryBrush");
        return t;
    }

    static Grid Columns(params GridLength[] widths)
    {
        var grid = new Grid();
        foreach (var w in widths) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        return grid;
    }

    static readonly GridLength Star = new(1, GridUnitType.Star);

    static T At<T>(Grid grid, int column, T child) where T : UIElement
    {
        Grid.SetColumn(child, column);
        grid.Children.Add(child); // układ: przy budowaniu okna
        return child;
    }

    /// <summary>Układ okna. Od nowa tylko wtedy, gdy ktoś zmienił w edycji sposób udostępnienia albo logowania.</summary>
    void Build(SharedFolder s)
    {
        _built = (s.Protocol, s.Login, s.SeparateAccount);
        _othersSlot = _lockedSlot = null;
        _tvButton = _tvLink = null;
        _tvText = null;
        _login = null;
        _address2 = _fingerprint = _davLinux = _davOther = null;
        if (_logSource != null) _logSource.Added -= OnLog;
        _logSource = null;
        _body.Children.Clear(); // układ: przy budowaniu okna albo po zmianie sposobu udostępnienia, wysokość okna jest stała

        var head = Columns(Star, Star, GridLength.Auto);
        head.Height = 26;
        _state = At(head, 0, Pieces.Line("", 16, bold: true));
        _path = At(head, 1, Pieces.Line("", 13, muted: true));
        _rights = At(head, 2, Steady.Room(Pieces.Text("", 13, bold: true), L.T("bez hasła, tylko odczyt"), L.T("tylko wysyłanie do mnie"), L.T("tylko odczyt"), L.T("odczyt i zapis")));
        _state.VerticalAlignment = _path.VerticalAlignment = _rights.VerticalAlignment = VerticalAlignment.Center;
        _path.TextAlignment = _rights.TextAlignment = TextAlignment.Right;
        _body.Children.Add(head);

        _show = Steady.Captions(new Button { Content = _secretShown ? L.T("Ukryj") : L.T("Pokaż"), Margin = new Thickness(6, 0, 0, 0) }, L.T("Pokaż"), L.T("Ukryj"));
        _show.Click += (_, _) =>
        {
            _secretShown = !_secretShown;
            _show.Content = _secretShown ? L.T("Ukryj") : L.T("Pokaż");
            Refresh(force: true);
        };
        var rows = CopyRow.Grid(s.Protocol == ShareProtocol.Smb ? 150 : 84, extra: true);
        if (s.Protocol == ShareProtocol.Smb)
        {
            _address = new CopyRow(rows, "Windows"); // i18n: bez tłumaczenia
            _address2 = new CopyRow(rows, L.T("Mac, Linux, telefon"));
        }
        else
        {
            // Komputer w dwóch sieciach ma dwa adresy: w polu stoi ten, który jest w kodzie QR, reszta pod „+1”.
            _others = new Button { Content = "+1", HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
            _othersSlot = new Slot(_others);
            _address = new CopyRow(rows, L.T("Adres"), extra: _othersSlot);
        }
        _user = new CopyRow(rows, L.T("Użytkownik"));
        _password = new CopyRow(rows, L.T("Hasło"), extra: s.Login == ShareLogin.Password ? _show : null);

        var tip = Columns(Star, GridLength.Auto);
        tip.Height = s.Protocol == ShareProtocol.Smb ? 44 : 80;
        _tip = Pieces.Text("", 13, muted: true);
        At(tip, 0, new ScrollViewer { Content = _tip, Focusable = false, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        At(tip, 1, new HelpMark(L.T("Jak się połączyć"), ShareEdit.HowToConnectMore(s)) { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top });

        var right = new DockPanel { Height = Top1, LastChildFill = false };
        DockPanel.SetDock(rows, Dock.Top);
        DockPanel.SetDock(tip, Dock.Bottom);
        right.Children.Add(rows);
        right.Children.Add(tip);
        if (s.Protocol == ShareProtocol.Https)
        {
            _qr = new Image { Width = Top1 - 20, Height = Top1 - 20, Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(_qr, BitmapScalingMode.NearestNeighbor);
            _qrMissing = Pieces.Empty("");
            var code = new Border { Background = Brushes.White, Child = _qr, CornerRadius = new CornerRadius(6), Padding = new Thickness(10) };
            var none = new Border { Child = _qrMissing, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1) };
            none.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
            _qrPlace = new Variants(none, code) { Width = Top1, Height = Top1 };
            right.Margin = new Thickness(20, 0, 0, 0);
            var both = Columns(GridLength.Auto, Star);
            At(both, 0, _qrPlace);
            At(both, 1, right);
            both.Margin = new Thickness(0, 10, 0, 0);
            _body.Children.Add(both);
        }
        else
        {
            right.Margin = new Thickness(0, 10, 0, 0);
            _body.Children.Add(right);
        }

        _sections = new Folds(184) { Margin = new Thickness(0, 14, 0, 0) };
        if (s.Protocol == ShareProtocol.Https)
        {
            _sections.Add(L.T("Telewizor i link bez hasła"), L.T("kod do wpisania pilotem albo adres, który sam loguje"), TvPanel(s));
            _sections.Add(L.T("Dysk sieciowy"), L.T("podłączenie jako dysk w Windows, na Macu i w Linuksie"), DavPanel(s));
        }
        if (s.Protocol == ShareProtocol.Smb && ShareManager.System is { } sys) _login = _sections.Add(L.T("Logowanie"), L.T("użytkownik i hasło do udziałów"), LoginPanel(s, sys));
        if (s.Protocol != ShareProtocol.Smb) _sections.Add(L.T("Certyfikat"), L.T("odcisk do porównania na drugim urządzeniu"), CertificatePanel());
        _log = new ListView { FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12, Height = 158 };
        _logFold = _sections.Add(L.T("Dziennik połączeń"), L.T("jeszcze nikt się nie łączył"), Card(_log), scrolls: false);
        _sections.Open(_logFold);
        _body.Children.Add(_sections);
    }

    static TextBlock Explain(string text, bool muted = false, double below = 8)
    {
        var t = Pieces.Text(text, 13, muted: muted);
        t.Margin = new Thickness(0, 0, 0, below);
        return t;
    }

    FrameworkElement LoginPanel(SharedFolder s, ISystemShares sys)
    {
        var panel = new StackPanel { Children = { Explain(sys.LoginHelp(s)) } };
        if (s.Login != ShareLogin.Password || !s.SeparateAccount) return panel;
        var set = new Button { Content = L.T("Skonfiguruj konto…"), HorizontalAlignment = HorizontalAlignment.Left };
        set.Click += async (_, _) => await ShareUi.ConfigureAccountAsync();
        panel.Children.Add(set);
        // Osobne konto zablokowane po złych hasłach (np. inny komputer próbuje starym po zmianie hasła).
        var unlock = new Button { Content = L.T("Odblokuj"), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(12, 0, 0, 0) };
        unlock.Click += async (_, _) =>
        {
            if (WindowsSmb.SeparateAccountName is not { } name) return;
            Pieces.Enable(unlock, false, L.T("Odblokowuję…"));
            while (true)
            {
                try { await Task.Run(() => WindowsSmb.Unlock(name)); break; }
                catch (Exception ex)
                {
                    if (!ChoiceDialog.Retry(this, Title, ex.Message)) break;
                }
            }
            Pieces.Enable(unlock, true, "");
            Refresh(force: true);
        };
        var locked = Columns(Star, GridLength.Auto);
        var why = At(locked, 0, Pieces.Text(L.T("Konto jest zablokowane po zbyt wielu złych hasłach. Windows odblokuje je samo po ok. 10 minutach. Najpierw odłącz komputery, które próbują starym hasłem."), 13));
        why.Foreground = Look.Warning;
        At(locked, 1, unlock);
        _lockedSlot = new Slot(locked) { Margin = new Thickness(0, 10, 0, 0) };
        panel.Children.Add(_lockedSlot);
        return panel;
    }

    FrameworkElement CertificatePanel()
    {
        var rows = CopyRow.Grid(120);
        _fingerprint = new CopyRow(rows, "SHA-256", lines: 2); // i18n: bez tłumaczenia
        return new StackPanel
        {
            Children = { Explain(L.T("Przeglądarka albo program na drugim urządzeniu pokaże odcisk certyfikatu. Gdy jest taki sam jak tutaj, łączysz się na pewno z tym komputerem.")), rows },
        };
    }

    /// <summary>
    /// Bez wpisywania hasła: 6 cyfr dużą czcionką (10 minut, jednorazowe) do wpisania pilotem na stronie logowania
    /// albo adres z kodu QR, który sam loguje.
    /// </summary>
    FrameworkElement TvPanel(SharedFolder s)
    {
        string make = L.T("Kod dla telewizora"), again = L.T("Nowy kod");
        _tvButton = Steady.Captions(new Button { Content = make, VerticalAlignment = VerticalAlignment.Center }, make, again);
        _tvText = Pieces.Text("", 30, bold: true);
        _tvText.FontFamily = new FontFamily("Cascadia Mono, Consolas");
        Steady.Room(_tvText, "000 000");
        _tvText.VerticalAlignment = VerticalAlignment.Center;
        _tvText.Margin = new Thickness(16, 0, 0, 0); // układ: przy budowaniu okna albo po zmianie sposobu udostępnienia
        _tvButton.Click += (_, _) =>
        {
            if (Share is { } now) _tvCode = ShareUi.NewTvCode(now);
            Refresh(force: true);
        };
        _tvLink = Pieces.CopyButton(() => Share is { } now ? ShareManager.QrAddress(now) ?? "" : "", L.T("Kopiuj link, który sam loguje"));
        _tvLink.HorizontalAlignment = HorizontalAlignment.Left;
        _tvLink.Margin = new Thickness(0, 0, 0, 6); // układ: przy budowaniu okna albo po zmianie sposobu udostępnienia
        return new StackPanel
        {
            Children =
            {
                new StackPanel { Orientation = Orientation.Horizontal, Height = 44, Children = { _tvButton, _tvText } },
                Explain(L.T("Na telewizorze otwórz adres strony, a w polu „kod dla telewizora” wpisz te cyfry. Kod działa 10 minut i tylko raz."), muted: true),
                _tvLink,
                Explain(s.Login == ShareLogin.Password
                    ? L.T("Kto dostanie ten link, wejdzie bez hasła, dopóki nie zatrzymasz udostępnienia.")
                    : L.T("Ta strona i tak jest bez hasła, więc wystarczy sam adres."), muted: true, below: 0),
            },
        };
    }

    /// <summary>Folder jako dysk sieciowy (WebDAV): adresy dla Windows, Linuksa i innych, certyfikat do zaufania, opis pod „?”.</summary>
    FrameworkElement DavPanel(SharedFolder s)
    {
        var rows = CopyRow.Grid(150);
        new CopyRow(rows, "Windows").Set(ShareManager.DavWindowsAddress(s)); // i18n: bez tłumaczenia
        new CopyRow(rows, L.T("Certyfikat dla Windows")).Set(ShareManager.CertificateAddress(s));
        _davLinux = new CopyRow(rows, "Linux"); // i18n: bez tłumaczenia
        _davOther = new CopyRow(rows, L.T("macOS, aplikacje"));
        var both = Columns(Star, GridLength.Auto);
        At(both, 0, rows);
        At(both, 1, new HelpMark(L.T("Dysk sieciowy (WebDAV) krok po kroku"), ShareEdit.DavHelp(s)) { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(10, 2, 0, 0) });
        return both;
    }

    void Refresh(bool force = false)
    {
        // Po zamknięciu (hasło doczytane za późno) podpięłoby się znowu do dziennika i okno żyłoby dalej.
        if (_closed || Share is not { } s) return;
        var st = ShareManager.Status(s.Id);
        bool separate = s.Protocol == ShareProtocol.Smb && s.SeparateAccount, password = s.Login == ShareLogin.Password;
        bool locked = separate && password && WindowsSmb.SeparateAccountName is { } account && WindowsSmb.IsLockedOut(account);
        if (!force && _shown == (st.State, st.Connections, locked)) return;
        _shown = (st.State, st.Connections, locked);
        bool running = st.State == ShareState.Running, failed = st.State == ShareState.Failed;

        _state.Text = failed ? L.T("Nie działa") : ShareEdit.StateText(st); // układ: jeden wiersz, dłuższy tekst się skraca
        _state.Foreground = running ? Look.Connected : failed ? Look.Error : Look.Muted;
        _path.Text = s.Path; // układ: jeden wiersz, dłuższy tekst się skraca
        _rights.Text = ShareEdit.RightsText(s);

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
        var user = User(s);
        _user.Set(user, !password ? L.T("nie trzeba") : user == null ? L.T("konto jeszcze nie założone") : null, password ? null : why);
        _password.Set(password ? _secret : null,
            !password ? L.T("nie trzeba")
            : _secret != null ? (_secretShown ? null : new string('•', 12))
            : s.Protocol != ShareProtocol.Smb ? L.T("brak, ustaw je w „Edytuj…”")
            : separate ? L.T("nieznane, ustaw je niżej w „Logowanie”") : L.T("hasło Twojego konta Windows"),
            !password ? why : s.Protocol == ShareProtocol.Smb && !separate ? L.T("Program nie zna hasła konta Windows.") : null);
        Pieces.Enable(_show, _secret != null, L.T("Program nie zna tego hasła."));

        // Miejsce pod adresem: jak się połączyć, a po nieudanym starcie przyczyna i co zrobić.
        _tip.Text = failed ? L.T($"Popraw przyczynę i kliknij „Uruchom”. {SystemMessages.Explain(st.Error ?? "")}") : ShareEdit.HowToConnect(s); // układ: przewija się w polu o stałej wysokości
        _tip.Foreground = failed ? Look.Error : Look.Muted;
        if (_lockedSlot != null)
        {
            _lockedSlot.Shown = locked;
            _login!.About(locked ? L.T("konto zablokowane po złych hasłach") : L.T("użytkownik i hasło do udziałów"), locked ? Look.Warning : null);
        }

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
            _tvText.ToolTip = valid ? L.T($"Ważny do {_tvCode!.Value.UntilUtc.ToLocalTime():HH:mm}") : null;
            _tvButton.Content = valid ? L.T("Nowy kod") : L.T("Kod dla telewizora");
        }

        var log = ShareManager.Log(s.Id);
        if (ReferenceEquals(log, _logSource)) return;
        if (_logSource != null) _logSource.Added -= OnLog;
        _logSource = log;
        _log.Items.Clear();
        foreach (var e in log.Items) _log.Items.Add(LogItem(e));
        log.Added += OnLog;
        if (_log.Items.Count == 0) return;
        _log.ScrollIntoView(_log.Items[^1]);
        _logFold.About(log.Items[^1].Text);
    }

    /// <summary>Pozostałe adresy komputera (druga sieć, VPN): klik kopiuje wybrany.</summary>
    void ShowOthers(IReadOnlyList<string> addresses)
    {
        _othersSlot!.Shown = addresses.Count > 0;
        if (addresses.Count == 0) return;
        _others.Content = $"+{addresses.Count}"; // układ: przycisk ma szerokość kolumny
        _others.ToolTip = L.T("Inne adresy tego komputera: kliknij, żeby skopiować");
        var menu = new ContextMenu { PlacementTarget = _others, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var a in addresses)
        {
            var item = new System.Windows.Controls.MenuItem { Header = a.Replace("_", "__") };
            item.Click += (_, _) => Pieces.Copy(a);
            menu.Items.Add(item);
        }
        _others.Click -= OpenOthers;
        _others.Click += OpenOthers;
        _others.ContextMenu = menu;
    }

    void OpenOthers(object sender, RoutedEventArgs e) => _others.ContextMenu!.IsOpen = true;

    /// <summary>Kod QR strony (przy logowaniu hasłem adres zawiera klucz: logowanie bez wpisywania hasła).</summary>
    void ShowQr(string? address, bool running)
    {
        _qrMissing.Text = running ? L.T("Brak adresu w sieci lokalnej. Podłącz komputer do sieci.") : L.T("Kod QR dla telefonu pojawi się po uruchomieniu"); // układ: napis w ramce o stałej wielkości
        var places = _qrPlace.All.ToList();
        if (address != null)
        {
            var image = new System.Windows.Media.Imaging.BitmapImage();
            image.BeginInit();
            image.StreamSource = new System.IO.MemoryStream(ShareQr.Png(address));
            image.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            image.EndInit();
            _qr.Source = image; // układ: obrazek ma stałą wielkość
        }
        _qrPlace.Show(places[address != null ? 1 : 0]);
    }
}
