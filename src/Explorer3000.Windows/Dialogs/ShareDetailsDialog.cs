using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sharing;
using Button = System.Windows.Controls.Button;
using ListView = System.Windows.Controls.ListView;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;

namespace Explorer3000.Dialogs;

/// <summary>
/// Szczegóły udostępnienia (bez okna modalnego, jedno na udostępnienie): stan, adresy do skopiowania, użytkownik
/// i hasło, odcisk certyfikatu, zapora, dziennik połączeń na bieżąco; uruchom / zatrzymaj / edytuj.
/// </summary>
public sealed class ShareDetailsDialog : DialogBase
{
    readonly string _id;
    readonly TextBlock _state = Label("");
    readonly StackPanel _info = new();
    readonly Button _toggle = new() { MinWidth = 110 };
    readonly ListView _log = new() { MinHeight = 160, MaxHeight = 260 };
    readonly System.Windows.Threading.DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    ShareLog? _logSource;
    string? _password;
    bool _passwordShown;
    ShareState? _shownState;
    int _shownConnections = -1;
    bool _shownLocked;
    bool _closed;

    SharedFolder? Share => App.Config.SharedFolders.FirstOrDefault(s => s.Id == _id);

    public ShareDetailsDialog(SharedFolder share) : base(L.T($"Udostępnienie: {share.Name}"), 680)
    {
        _id = share.Id;
        SizeToContent = SizeToContent.Height;
        MaxHeight = SystemParameters.WorkArea.Height - 40;
        ResizeMode = ResizeMode.CanResize;

        // Adresy, hasło i kody dochodzą po otwarciu.
        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20), MinHeight = share.Protocol == ShareProtocol.Https ? 700 : 520 };
        _state.FontWeight = FontWeights.SemiBold;
        _state.FontSize = 15;
        body.Children.Add(_state);
        body.Children.Add(_info);

        var logHead = Label(L.T("Dziennik połączeń (od uruchomienia programu)"));
        logHead.FontWeight = FontWeights.SemiBold;
        logHead.Margin = new Thickness(0, 16, 0, 6);
        body.Children.Add(logHead);
        _log.FontFamily = new FontFamily("Cascadia Mono, Consolas");
        _log.FontSize = 12;
        body.Children.Add(Card(_log));

        var buttons = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        var close = new Button { Content = L.T("Zamknij"), MinWidth = 100, IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        close.Click += (_, _) => Close();
        DockPanel.SetDock(close, Dock.Right);
        buttons.Children.Add(close);
        var left = new StackPanel { Orientation = Orientation.Horizontal };
        _toggle.Click += (_, _) =>
        {
            if (Share is not { } s) return;
            if (ShareManager.IsRunning(s.Id)) ShareUi.Stop(s);
            else ShareUi.Start(s);
        };
        var edit = new Button { Content = L.T("Edytuj…"), MinWidth = 100, Margin = new Thickness(8, 0, 0, 0) };
        edit.Click += (_, _) =>
        {
            if (Share is { } s) ShareUi.Edit(s);
        };
        left.Children.Add(_toggle);
        left.Children.Add(edit);
        buttons.Children.Add(left);
        body.Children.Add(buttons);

        SetBody(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

        ShareManager.Changed += OnChanged;
        ShareUi.ListChanged += OnListChanged;
        _timer.Tick += (_, _) => Refresh(); // liczba połączonych zmienia się bez zdarzenia
        Loaded += async (_, _) =>
        {
            _timer.Start();
            if (Share is { Login: ShareLogin.Password } s) _password = await LoadPasswordAsync(s);
            Refresh(force: true);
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
        if (s.Login == ShareLogin.Password) _password = await LoadPasswordAsync(s);
        Refresh(force: true);
    });

    /// <summary>Hasło do pokazania: osobnego konta do udziałów (SMB) albo udostępnienia.</summary>
    static Task<string?> LoadPasswordAsync(SharedFolder s) =>
        Task.Run(() => s.Protocol == ShareProtocol.Smb ? (s.SeparateAccount ? ShareManager.SambaPassword() : null) : ShareManager.Password(s));

    void OnLog(ShareEvent e) => Dispatcher.InvokeAsync(() =>
    {
        _log.Items.Add(LogItem(e));
        _log.ScrollIntoView(_log.Items[^1]);
    });

    /// <summary>
    /// Wiersz dziennika z kolorem tekstu z motywu: zwykły napis w ListView WPF-UI dostawał ciemny kolor na ciemnym tle.
    /// </summary>
    static TextBlock LogItem(ShareEvent e)
    {
        var t = new TextBlock { Text = LogLine(e) };
        t.SetResourceReference(TextBlock.ForegroundProperty, e.Kind is ShareEventKind.Error or ShareEventKind.LoginFailed or ShareEventKind.Blocked or ShareEventKind.Rejected
            ? "SystemFillColorCriticalBrush"
            : "TextFillColorPrimaryBrush");
        return t;
    }

    static string LogLine(ShareEvent e) =>
        $"{e.Time:HH:mm:ss}  {(e.Client ?? "").PadRight(15)}  {e.Text}";

    /// <summary>Kod QR strony HTTPS z opisem (przy logowaniu hasłem adres zawiera klucz - logowanie bez wpisywania hasła).</summary>
    static FrameworkElement QrPanel(SharedFolder s, string address)
    {
        var image = new System.Windows.Media.Imaging.BitmapImage();
        image.BeginInit();
        image.StreamSource = new System.IO.MemoryStream(ShareQr.Png(address));
        image.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
        image.EndInit();
        var picture = new System.Windows.Controls.Image { Source = image, Width = 200, Height = 200, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.NearestNeighbor);
        var frame = new Border { Background = Brushes.White, Padding = new Thickness(6), CornerRadius = new CornerRadius(6), Child = picture, VerticalAlignment = VerticalAlignment.Top };

        var text = new StackPanel { Margin = new Thickness(16, 0, 0, 0) };
        var head = Label(L.T("Kod QR dla telefonu"));
        head.FontWeight = FontWeights.SemiBold;
        text.Children.Add(head);
        text.Children.Add(Wrap(s.Login == ShareLogin.Password
            ? L.T("Zeskanuj aparatem telefonu - strona otworzy się od razu zalogowana. Kod działa do zatrzymania udostępnienia; pokazuj go tylko osobom, którym dajesz dostęp. Telewizor: wpisz adres powyżej i zaloguj się użytkownikiem i hasłem.")
            : L.T("Zeskanuj aparatem telefonu albo wpisz adres powyżej w przeglądarce telewizora.")));
        text.Children.Add(Wrap(L.T("Przeglądarka ostrzeże, że połączenie nie jest prywatne - to normalne przy certyfikacie z tego komputera (nie z urzędu certyfikacji). Wybierz „Zaawansowane” → „Przejdź dalej”; połączenie i tak jest szyfrowane. Odcisk certyfikatu powyżej pozwala sprawdzić, że to ten komputer.")));
        var copy = new Button { Content = L.T("Kopiuj adres z kodu"), Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        copy.Click += (_, _) =>
        {
            if (App.Ops.SetClipboardText(address)) App.Ops.Status(L.T("Skopiowano"));
        };
        text.Children.Add(copy);

        var grid = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(text, 1);
        grid.Children.Add(frame);
        grid.Children.Add(text);
        return grid;

        static TextBlock Wrap(string t)
        {
            var l = Label(t, secondary: true, size: 12);
            l.TextWrapping = TextWrapping.Wrap;
            l.Margin = new Thickness(0, 6, 0, 0);
            return l;
        }
    }

    (string Code, DateTime UntilUtc)? _tvCode;

    /// <summary>
    /// Telewizor: przycisk „Kod dla telewizora” → 6 cyfr dużą czcionką (10 minut, jednorazowy) do wpisania pilotem
    /// na stronie logowania zamiast hasła.
    /// </summary>
    FrameworkElement TvPanel(SharedFolder s)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
        var head = Label(L.T("Telewizor"));
        head.FontWeight = FontWeights.SemiBold;
        panel.Children.Add(head);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        var button = new Button { Content = L.T("Kod dla telewizora"), VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(button);
        var code = Label("");
        code.FontSize = 30;
        code.FontWeight = FontWeights.SemiBold;
        code.FontFamily = new FontFamily("Cascadia Mono, Consolas");
        code.Margin = new Thickness(16, 0, 0, 0);
        code.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(code);
        panel.Children.Add(row);
        var hint = Label(L.T("Wpisz w przeglądarce telewizora adres strony (wyżej), a na stronie logowania - kod w polu „kod dla telewizora”. Kod działa 10 minut i tylko raz; złe kody liczą się jak złe hasła."), secondary: true, size: 12);
        hint.Margin = new Thickness(0, 6, 0, 0);
        panel.Children.Add(hint);
        void Show()
        {
            if (_tvCode is { } c && c.UntilUtc > DateTime.UtcNow)
            {
                code.Text = c.Code[..3] + " " + c.Code[3..];
                code.ToolTip = L.T($"Ważny do {c.UntilUtc.ToLocalTime():HH:mm}");
                button.Content = L.T("Nowy kod");
            }
        }
        button.Click += (_, _) =>
        {
            _tvCode = ShareUi.NewTvCode(s);
            Show();
        };
        Show();
        return panel;
    }

    /// <summary>Folder jako dysk sieciowy (WebDAV): adresy dla Windows, Linuksa i innych, certyfikat do zaufania, opis.</summary>
    FrameworkElement DavPanel(SharedFolder s)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
        var head = Label(L.T("Dysk sieciowy (WebDAV)"));
        head.FontWeight = FontWeights.SemiBold;
        panel.Children.Add(head);
        var grid = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        void Row(string label, string value)
        {
            int r = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var l = Label(label, secondary: true, size: 13);
            l.VerticalAlignment = VerticalAlignment.Center;
            var v = new TextBox { Text = value, IsReadOnly = true, Margin = new Thickness(0, 3, 0, 3), BorderThickness = new Thickness(0), FontFamily = new FontFamily("Cascadia Mono, Consolas") };
            var b = new Button { Content = L.T("Kopiuj"), Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            b.Click += (_, _) => ShareUi.CopyText(value, L.T("Skopiowano"));
            Grid.SetRow(l, r);
            Grid.SetRow(v, r);
            Grid.SetColumn(v, 1);
            Grid.SetRow(b, r);
            Grid.SetColumn(b, 2);
            grid.Children.Add(l);
            grid.Children.Add(v);
            grid.Children.Add(b);
        }
        var (https, davs) = ShareManager.DavAddresses(s);
        Row(L.T("Windows"), ShareManager.DavWindowsAddress(s));
        Row(L.T("Certyfikat (Windows)"), ShareManager.CertificateAddress(s));
        if (davs.Count > 0) Row(L.T("Linux"), davs[0]);
        if (https.Count > 0) Row(L.T("macOS, aplikacje"), https[0]);
        panel.Children.Add(grid);
        var help = Label(ShareEdit.DavHelp(s), secondary: true, size: 12);
        help.Margin = new Thickness(0, 6, 0, 0);
        panel.Children.Add(help);
        return panel;
    }

    void Refresh(bool force = false)
    {
        // Po zamknięciu (hasło doczytane za późno) podpięłoby się znowu do dziennika i okno żyłoby dalej.
        if (_closed || Share is not { } s) return;
        var st = ShareManager.Status(s.Id);
        // Osobne konto do udziałów zablokowane po złych hasłach (np. inny komputer próbuje starym po zmianie hasła).
        bool locked = s.Protocol == ShareProtocol.Smb && s.SeparateAccount && s.Login == ShareLogin.Password
            && WindowsSmb.SeparateAccountName is { } account && WindowsSmb.IsLockedOut(account);
        if (!force && st.State == _shownState && st.Connections == _shownConnections && locked == _shownLocked) return;
        _shownState = st.State;
        _shownConnections = st.Connections;
        _shownLocked = locked;

        _state.Text = ShareEdit.StateText(st);
        _state.Foreground = st.State switch
        {
            ShareState.Running => Look.Connected,
            ShareState.Failed => Look.Error,
            _ => Look.Muted,
        };
        bool running = st.State == ShareState.Running;
        _toggle.Content = running ? L.T("Zatrzymaj") : L.T("Uruchom");
        _toggle.IsEnabled = st.State != ShareState.Starting;

        // Dziennik: przy pierwszym pokazaniu cały, potem dopisywanie.
        var log = ShareManager.Log(s.Id);
        if (!ReferenceEquals(log, _logSource))
        {
            if (_logSource != null) _logSource.Added -= OnLog;
            _logSource = log;
            _log.Items.Clear();
            foreach (var e in log.Items) _log.Items.Add(LogItem(e));
            log.Added += OnLog;
            if (_log.Items.Count > 0) _log.ScrollIntoView(_log.Items[^1]);
        }

        _info.Children.Clear();
        var grid = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        void Row(string label, string value, string? copy = null, Button? extra = null, bool mono = true)
        {
            int r = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var l = Label(label, secondary: true, size: 13);
            l.VerticalAlignment = VerticalAlignment.Center;
            l.Margin = new Thickness(0, 4, 10, 4);
            var v = new TextBox { Text = value, IsReadOnly = true, Margin = new Thickness(0, 3, 0, 3), BorderThickness = new Thickness(0) };
            if (mono) v.FontFamily = new FontFamily("Cascadia Mono, Consolas");
            else v.TextWrapping = TextWrapping.Wrap;
            Grid.SetRow(l, r);
            Grid.SetRow(v, r);
            Grid.SetColumn(v, 1);
            grid.Children.Add(l);
            grid.Children.Add(v);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (extra != null) buttons.Children.Add(extra);
            if (copy != null)
            {
                var b = new Button { Content = L.T("Kopiuj"), Margin = new Thickness(6, 0, 0, 0) };
                b.Click += (_, _) =>
                {
                    if (App.Ops.SetClipboardText(copy)) App.Ops.Status(L.T("Skopiowano"));
                };
                buttons.Children.Add(b);
            }
            Grid.SetRow(buttons, r);
            Grid.SetColumn(buttons, 2);
            grid.Children.Add(buttons);
        }

        Row(L.T("Folder"), s.Path, mono: false);
        Row(L.T("Dostęp"), $"{ShareEdit.ProtocolName(s.Protocol)} - {ShareEdit.AccessText(s)}", mono: false);
        if (running)
        {
            var addresses = ShareManager.Addresses(s);
            if (addresses.Count == 0)
                Row(L.T("Adres"), L.T("brak adresu w sieci lokalnej - czy komputer jest podłączony do sieci?"), mono: false);
            for (int i = 0; i < addresses.Count; i++)
                Row(i == 0 ? L.T("Adres") : "", addresses[i], addresses[i]);
        }
        else if (s.Protocol != ShareProtocol.Smb) Row(L.T("Port"), s.EffectivePort.ToString());
        if (s.Login == ShareLogin.Password && s.Protocol != ShareProtocol.Smb)
        {
            Row(L.T("Użytkownik"), s.User, s.User);
            if (_password != null)
            {
                var show = new Button { Content = _passwordShown ? L.T("Ukryj") : L.T("Pokaż") };
                show.Click += (_, _) =>
                {
                    _passwordShown = !_passwordShown;
                    Refresh(force: true);
                };
                Row(L.T("Hasło"), _passwordShown ? _password : new string('•', 12), _password, show);
            }
            else Row(L.T("Hasło"), L.T("brak - ustaw je w „Edytuj…”"), mono: false);
        }
        else if (s.Login == ShareLogin.Password && s.Protocol == ShareProtocol.Smb && s.SeparateAccount)
        {
            // Osobne konto do udziałów: nazwa do wpisania na innym komputerze, hasło (gdy zapamiętane) i kreator.
            var configure = new Button { Content = L.T("Skonfiguruj konto…") };
            configure.Click += async (_, _) =>
            {
                if (Share is { } cur) await ShareUi.ConfigureAccountAsync(cur);
            };
            if (WindowsSmb.SeparateAccountFull is { } who) Row(L.T("Użytkownik"), who, who, configure);
            else Row(L.T("Użytkownik"), L.T("konto jeszcze nie założone"), extra: configure, mono: false);
            if (_password != null)
            {
                var show = new Button { Content = _passwordShown ? L.T("Ukryj") : L.T("Pokaż") };
                show.Click += (_, _) =>
                {
                    _passwordShown = !_passwordShown;
                    Refresh(force: true);
                };
                Row(L.T("Hasło"), _passwordShown ? _password : new string('•', 12), _password, show);
            }
            else if (WindowsSmb.SeparateAccountName != null)
                Row(L.T("Hasło"), L.T("nieznane - ustaw je w „Skonfiguruj konto…”"), mono: false);
            if (locked && WindowsSmb.SeparateAccountName is { } lockedName)
            {
                var unlock = new Button { Content = L.T("Odblokuj") };
                unlock.Click += async (_, _) =>
                {
                    unlock.IsEnabled = false;
                    try { await Task.Run(() => WindowsSmb.Unlock(lockedName)); }
                    catch (Exception ex) { MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning); }
                    Refresh(force: true);
                };
                Row(L.T("Stan konta"), L.T("zablokowane po zbyt wielu złych hasłach - Windows odblokuje je samo po ok. 10 minutach. Najpierw odłącz komputery, które próbują starym hasłem."), extra: unlock, mono: false);
            }
        }
        if (running && s.Protocol != ShareProtocol.Smb && ShareCertificate.CurrentFingerprint is { } fp)
            Row(L.T("Certyfikat SHA-256"), fp, fp);
        _info.Children.Add(grid);

        if (running && s.Protocol == ShareProtocol.Https && ShareManager.QrAddress(s) is { } qr)
            _info.Children.Add(QrPanel(s, qr));
        if (running && s.Protocol == ShareProtocol.Https)
        {
            if (s.Login == ShareLogin.Password) _info.Children.Add(TvPanel(s));
            _info.Children.Add(DavPanel(s));
        }

        if (s.Protocol == ShareProtocol.Smb && s.Login == ShareLogin.Password && ShareManager.System is { } sys)
        {
            var help = Label(sys.LoginHelp(s), secondary: true, size: 12);
            help.Margin = new Thickness(0, 8, 0, 0);
            _info.Children.Add(help);
        }
        else if (running && s.Protocol == ShareProtocol.Ftps)
        {
            var note = Label(L.T("Przy pierwszym połączeniu klient (FileZilla, Explorer3000, WinSCP) pokaże certyfikat tego komputera - porównaj odcisk z tym powyżej i zaakceptuj. Działa tylko w sieci lokalnej i tylko z szyfrowaniem (FTPS jawny, AUTH TLS)."), secondary: true, size: 12);
            note.Margin = new Thickness(0, 8, 0, 0);
            _info.Children.Add(note);
        }
    }
}
