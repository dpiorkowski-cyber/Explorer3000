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
/// Jednorazowe linki (okno niemodalne, jedno na program) - jak na Windows: przy otwarciu z menu pliku / folderu nowy
/// link z ważnością (1 h / 24 h / 7 dni) i limitem pobrań (1 / bez limitu), potem adres z „Kopiuj” i kodem QR;
/// niżej lista aktywnych linków z „Unieważnij”. Adresy linków sprzed ponownego uruchomienia - z magazynu haseł (D21);
/// gdy niedostępny, „Kopiuj” jest wyszarzone z wyjaśnieniem (przy zablokowanej bazie haseł z „Odblokuj”).
/// </summary>
public sealed class ShareLinkWindow : DialogWindow
{
    readonly StackPanel _create = new() { Spacing = 6 };
    readonly StackPanel _result = new() { Spacing = 6 };
    readonly Variants _top; // formularz nowego linku albo gotowy link, w tym samym miejscu
    readonly StackPanel _list = new() { Spacing = 4 };
    readonly ListMessage _empty = new();
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(30) };
    ScrollViewer _createScroll = null!, _resultScroll = null!;
    string? _shownId; // link pokazany z adresem i kodem QR
    string? _path;
    readonly Func<ShareLink, string?> _url = l => ShareLinks.Url(l); // pole: test układu nie ma adresu w sieci lokalnej

    public ShareLinkWindow(string? path) : base(L.T("Jednorazowe linki"), 660)
    {
        ShowInTaskbar = true;
        Status.Clear(); // błąd tworzenia linku
        _createScroll = new ScrollViewer { Content = _create };
        _resultScroll = new ScrollViewer { Content = _result };
        _top = new Variants(_createScroll, _resultScroll) { Height = 380 };
        Body.Children.Add(_top);
        var head = Look.Text(L.T("Aktywne linki"), 14, bold: true);
        head.Margin = new Thickness(0, 10, 0, 0);
        Body.Children.Add(head);
        Body.Children.Add(Look.Framed(new Grid { Height = 180, Children = { new ScrollViewer { Content = _list, Padding = new Thickness(6, 2) }, _empty } }));
        AddButton(L.T("Zamknij"), Close);

        ForPath(path);
        ShareUi.LinksChanged += OnLinksChanged;
        _timer.Tick += (_, _) => RefreshList(); // „ważny do …” i wygasłe
        Opened += (_, _) => _timer.Start();
        Closed += (_, _) =>
        {
            _timer.Stop();
            ShareUi.LinksChanged -= OnLinksChanged;
        };
        RefreshList();
        _ = Task.Run(() => ShareLinks.LoadSecrets()); // wczytane = zdarzenie zmiany → odświeżenie listy
    }

    void OnLinksChanged() => Dispatcher.UIThread.Post(RefreshList);

    /// <summary>Okno już otwarte, a użytkownik wybrał „Udostępnij link…” na innym pliku.</summary>
    public void ForPath(string? path)
    {
        _path = path;
        _shownId = null;
        _create.Children.Clear(); // układ: formularz przewija się w miejscu o stałej wysokości
        _createScroll.Offset = default;
        _top.Show(_createScroll);
        Status.Clear();
        if (path == null)
        {
            _create.Children.Add(Look.Text(L.T("Żeby utworzyć link, kliknij prawym przyciskiem plik albo folder i wybierz „Udostępnij link…”."), 13, muted: true));
            return;
        }
        var name = Path.GetFileName(path.TrimEnd('/')) is { Length: > 0 } n ? n : path;
        _create.Children.Add(Steady.Line(Look.Text(name, 15, bold: true)));
        _create.Children.Add(Steady.Line(Look.Text(path, 12, muted: true)));

        _create.Children.Add(Header(L.T("Ważny przez")));
        var h1 = new RadioButton { Content = L.T("1 godzinę"), GroupName = "valid" };
        var h24 = new RadioButton { Content = L.T("24 godziny"), GroupName = "valid", IsChecked = true };
        var d7 = new RadioButton { Content = L.T("7 dni"), GroupName = "valid" };
        _create.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18, Children = { h1, h24, d7 } });

        _create.Children.Add(Header(L.T("Pobrania")));
        var once = new RadioButton { Content = L.T("Jedno pobranie"), GroupName = "limit", IsChecked = true };
        var any = new RadioButton { Content = L.T("Bez limitu (do końca ważności)"), GroupName = "limit" };
        _create.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18, Children = { once, any } });
        _create.Children.Add(Look.Text(L.T("Link działa bez hasła - każdy, kto go ma, pobierze plik, ale tylko w tej samej sieci lokalnej i tylko gdy Explorer3000 działa. Folder pobiera się jako zip. Samo otwarcie linku nie zużywa pobrania - liczy się dopiero „Pobierz”."), 12, muted: true));

        var create = new Button { Content = L.T("Utwórz link"), MinWidth = 130, HorizontalContentAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        create.Classes.Add("accent");
        async void Create()
        {
            Pieces.Enable(create, false, L.T("Tworzę link…"));
            Status.Info(L.T("Tworzę link…"));
            var valid = h1.IsChecked == true ? TimeSpan.FromHours(1) : d7.IsChecked == true ? TimeSpan.FromDays(7) : TimeSpan.FromHours(24);
            int limit = once.IsChecked == true ? 1 : 0;
            try
            {
                var link = await Task.Run(() => ShareLinks.CreateAsync(path, valid, limit));
                Status.Clear();
                if (_path == path) ShowResult(link);
            }
            catch (Exception ex)
            {
                Status.Error(L.T($"Nie udało się utworzyć linku. {SystemMessages.Explain(ex.Message)}"), (L.T("Spróbuj ponownie"), Create));
            }
            Pieces.Enable(create, true, "");
        }
        create.Click += (_, _) => Create();
        _create.Children.Add(create);
    }

    void ShowResult(ShareLink link)
    {
        _result.Children.Clear(); // układ: wynik przewija się w miejscu o stałej wysokości
        _resultScroll.Offset = default;
        _top.Show(_resultScroll);
        _shownId = link.Id;
        var another = _path == null ? null : Look.Button(L.T("Utwórz następny link"), () => ForPath(_path));
        var url = _url(link);
        if (url == null)
        {
            _result.Children.Add(Look.Text(L.T("Ten komputer nie ma adresu w sieci lokalnej. Podłącz go do sieci i kliknij „Spróbuj ponownie”."), 13));
            _result.Children.Add(Look.Button(L.T("Spróbuj ponownie"), () => ShowResult(link)));
            return;
        }
        // Którego pliku to adres: okno mogło w międzyczasie przejść na inny plik, a „Pokaż” bierze link z listy.
        // Nazwa i ścieżka stoją tam, gdzie w formularzu.
        _result.Children.Add(Steady.Line(Look.Text(link.Name, 15, bold: true)));
        _result.Children.Add(Steady.Line(Look.Text(link.Path, 12, muted: true)));
        _result.Children.Add(Header(L.T("Link gotowy")));
        var row = new DockPanel();
        var copy = Pieces.CopyButton(() => url);
        copy.Margin = new Thickness(6, 0, 0, 0);
        DockPanel.SetDock(copy, Dock.Right);
        row.Children.Add(copy);
        row.Children.Add(new TextBox { Text = url, IsReadOnly = true, FontFamily = new FontFamily("monospace") });
        _result.Children.Add(row);

        var text = new StackPanel { Spacing = 6, Margin = new Thickness(16, 0, 0, 0) };
        text.Children.Add(Look.Text(Describe(link), 12, muted: true));
        text.Children.Add(Look.Text(L.T("Wyślij link komunikatorem albo pokaż kod QR telefonowi. Przeglądarka ostrzeże o certyfikacie z tego komputera - to normalne („Zaawansowane” → „Przejdź dalej”)."), 12, muted: true));
        text.Children.Add(Look.Text(link.SecretStored
            ? L.T("Adres linku jest zapamiętany w magazynie haseł programu (w ustawieniach tylko jego skrót) - po ponownym uruchomieniu skopiujesz go z listy aktywnych linków.")
            : L.T("Adres linku widać tylko teraz (i do zamknięcia programu) - magazyn haseł jest niedostępny, w ustawieniach zostaje tylko skrót. Po ponownym uruchomieniu link dalej działa, ale skopiować go już się nie da."), 12, muted: true));
        foreach (var (firewall, command) in ShareUi.FirewallCommands(ShareLinks.Port.ToString()))
        {
            text.Children.Add(Look.Text(L.T($"Zapora {firewall} jest włączona - otwórz port w terminalu (tylko dla sieci lokalnej):"), 12, muted: true));
            text.Children.Add(new TextBox { Text = command, IsReadOnly = true, FontFamily = new FontFamily("monospace"), FontSize = 12, TextWrapping = TextWrapping.Wrap }); // do zaznaczenia i skopiowania
            var copyCommand = Pieces.CopyButton(() => command, L.T("Kopiuj polecenie"));
            text.Children.Add(copyCommand);
        }
        if (another != null) text.Children.Add(another);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("192,*"), Margin = new Thickness(0, 6, 0, 0) };
        Grid.SetColumn(text, 1);
        grid.Children.Add(Qr(url));
        grid.Children.Add(text);
        _result.Children.Add(grid);
    }

    void RefreshList()
    {
        _list.Children.Clear(); // układ: lista przewija się w ramce o stałej wysokości
        var links = ShareLinks.Active;
        // Unieważniony, wygasły albo zużyty: adres i kod QR nie mogą dalej wisieć jako gotowe do wysłania.
        if (_shownId != null && links.All(l => l.Id != _shownId)) ForPath(_path);
        if (links.Count == 0)
        {
            _empty.Show(L.T("Brak aktywnych linków"));
            return;
        }
        _empty.Hide();
        foreach (var l in links) _list.Children.Add(Row(l));
    }

    Control Row(ShareLink l)
    {
        var row = new DockPanel { Margin = new Thickness(0, 2) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
        var url = _url(l);
        var why = url == null ? ShareLinks.CopyUnavailable(l) : null;
        string reason = why?.Text ?? "";
        // Zablokowana baza: zamiast „Pokaż” w tym samym miejscu „Odblokuj”.
        var show = Steady.Captions(new Button(), L.T("Pokaż"), L.T("Odblokuj"));
        if (why is { Locked: true })
        {
            show.Content = L.T("Odblokuj");
            ToolTip.SetTip(show, L.T("Odblokuj bazę haseł, żeby skopiować adres linku"));
            show.Click += async (_, _) =>
            {
                Pieces.Enable(show, false, L.T("Odblokowuję…"));
                await Task.Run(() => ShareLinks.LoadSecrets(unlock: true));
                RefreshList();
            };
        }
        else
        {
            show.Content = L.T("Pokaż");
            ToolTip.SetTip(show, L.T("Adres i kod QR"));
            show.Click += (_, _) => ShowResult(l);
            Pieces.Enable(show, url != null, reason);
        }
        var copy = Pieces.CopyButton(() => url ?? "");
        Pieces.Enable(copy, url != null, reason); // wyszarzony też mówi, czemu
        var revoke = new Button { Content = L.T("Unieważnij") };
        revoke.Click += async (_, _) =>
        {
            if (await Dialogs.Confirm(this, L.T("Jednorazowe linki"), L.T($"Unieważnić link do „{l.Name}”?\n\nKto go ma, już nic przez niego nie pobierze, a tego samego adresu nie da się przywrócić."), L.T("Unieważnij link"), L.T("Anuluj")))
                ShareLinks.Revoke(l.Id);
        };
        buttons.Children.Add(show);
        buttons.Children.Add(copy);
        buttons.Children.Add(revoke);
        DockPanel.SetDock(buttons, Dock.Right);
        row.Children.Add(buttons);
        var info = new StackPanel();
        var name = Steady.Line(Look.Text((l.IsFolder ? "📁 " : "📄 ") + l.Name, 13));
        ToolTip.SetTip(name, l.Path);
        info.Children.Add(name);
        info.Children.Add(Steady.Line(Look.Text(Describe(l), 12, muted: true)));
        info.Children.Add(Steady.Line(Look.Text(reason, 12, muted: true))); // wiersze mają jedną wysokość
        row.Children.Add(info);
        return row;
    }

    static string Describe(ShareLink l)
    {
        var until = l.Expires.ToLocalTime();
        var downloads = l.MaxDownloads > 0 ? L.T($"pobrania: {l.Downloads} z {l.MaxDownloads}") : L.T($"pobrania: {l.Downloads} (bez limitu)");
        return L.T($"Ważny do {Fmt.When(until)}") + " · " + downloads;
    }

    static Control Qr(string url)
    {
        using var png = new MemoryStream(ShareQr.Png(url));
        var picture = new Image { Source = new Avalonia.Media.Imaging.Bitmap(png), Width = 180, Height = 180, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapInterpolationMode(picture, Avalonia.Media.Imaging.BitmapInterpolationMode.None);
        return new Border { Background = Brushes.White, Padding = new Thickness(6), CornerRadius = new CornerRadius(6), Child = picture, VerticalAlignment = VerticalAlignment.Top };
    }

    static TextBlock Header(string text)
    {
        var t = Look.Text(text, 14, bold: true);
        t.Margin = new Thickness(0, 6, 0, 0);
        return t;
    }
}
