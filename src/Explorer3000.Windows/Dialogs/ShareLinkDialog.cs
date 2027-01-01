using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Explorer3000.Controls;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sharing;
using Button = System.Windows.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;

namespace Explorer3000.Dialogs;

/// <summary>
/// Jednorazowe linki (bez okna modalnego, jedno na program): przy otwarciu z menu pliku / folderu - nowy link z ważnością
/// (1 h / 24 h / 7 dni) i limitem pobrań (1 / bez limitu), potem adres z „Kopiuj” i kodem QR; niżej lista aktywnych
/// linków z „Unieważnij”. Adresy linków sprzed ponownego uruchomienia - z magazynu haseł (D21); gdy niedostępny,
/// „Kopiuj” jest wyszarzone z wyjaśnieniem (przy zablokowanej bazie haseł z „Odblokuj”).
/// </summary>
public sealed class ShareLinkDialog : DialogBase
{
    readonly StackPanel _create = new();
    readonly StackPanel _result = new();
    readonly Variants _top; // formularz nowego linku albo gotowy link, w tym samym miejscu
    readonly ScrollViewer _createScroll, _resultScroll;
    readonly StackPanel _list = new();
    readonly ListMessage _empty = new();
    readonly System.Windows.Threading.DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(30) };
    string? _path;
    string? _shownId; // link pokazany z adresem i kodem QR
    readonly Func<ShareLink, string?> _url = l => ShareLinks.Url(l); // pole: test układu nie ma adresu w sieci lokalnej

    public ShareLinkDialog(string? path) : base(L.T("Jednorazowe linki"), 660)
    {
        SizeToContent = SizeToContent.Height;
        MaxHeight = SystemParameters.WorkArea.Height - 40;
        ResizeMode = ResizeMode.NoResize;
        Status.Clear(); // błąd tworzenia linku
        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        _createScroll = new ScrollViewer { Content = _create, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        _resultScroll = new ScrollViewer { Content = _result, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        _top = new Variants(_createScroll, _resultScroll) { Height = 380 };
        body.Children.Add(_top);
        var head = Label(L.T("Aktywne linki"));
        head.FontWeight = FontWeights.SemiBold;
        head.Margin = new Thickness(0, 10, 0, 6);
        body.Children.Add(head);
        body.Children.Add(Card(new Grid { Height = 180, Children = { new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, _empty } }));
        var close = new Button { Content = L.T("Zamknij"), MinWidth = 100, IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        close.Click += (_, _) => Close();
        body.Children.Add(close);
        SetBody(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

        ForPath(path);
        ShareUi.LinksChanged += OnLinksChanged;
        _timer.Tick += (_, _) => RefreshList(); // „ważny do …” i wygasłe
        Loaded += (_, _) => _timer.Start();
        Closed += (_, _) =>
        {
            _timer.Stop();
            ShareUi.LinksChanged -= OnLinksChanged;
        };
        RefreshList();
        _ = Task.Run(() => ShareLinks.LoadSecrets()); // wczytane = zdarzenie zmiany → odświeżenie listy
    }

    void OnLinksChanged() => Dispatcher.InvokeAsync(RefreshList);

    /// <summary>Okno już otwarte, a użytkownik wybrał „Udostępnij link…” na innym pliku.</summary>
    public void ForPath(string? path)
    {
        _path = path;
        _shownId = null;
        _create.Children.Clear(); // układ: formularz przewija się w miejscu o stałej wysokości
        _createScroll.ScrollToTop();
        _top.Show(_createScroll);
        Status.Clear();
        if (path == null)
        {
            _create.Children.Add(Wrap(L.T("Żeby utworzyć link, kliknij prawym przyciskiem plik albo folder i wybierz „Udostępnij link…”."))); // układ: jak wyżej
            return;
        }
        var name = System.IO.Path.GetFileName(path.TrimEnd('\\')) is { Length: > 0 } n ? n : path;
        _create.Children.Add(Pieces.Line(name, 15, bold: true)); // układ: jak wyżej
        _create.Children.Add(Pieces.Line(path, 12, muted: true)); // układ: jak wyżej

        _create.Children.Add(Header(L.T("Ważny przez"))); // układ: jak wyżej
        var validRow = new StackPanel { Orientation = Orientation.Horizontal };
        var h1 = new RadioButton { Content = L.T("1 godzinę"), GroupName = "valid", Margin = new Thickness(0, 0, 18, 0) };
        var h24 = new RadioButton { Content = L.T("24 godziny"), GroupName = "valid", IsChecked = true, Margin = new Thickness(0, 0, 18, 0) };
        var d7 = new RadioButton { Content = L.T("7 dni"), GroupName = "valid" };
        validRow.Children.Add(h1);
        validRow.Children.Add(h24);
        validRow.Children.Add(d7);
        _create.Children.Add(validRow); // układ: jak wyżej

        _create.Children.Add(Header(L.T("Pobrania"))); // układ: jak wyżej
        var limitRow = new StackPanel { Orientation = Orientation.Horizontal };
        var once = new RadioButton { Content = L.T("Jedno pobranie"), GroupName = "limit", IsChecked = true, Margin = new Thickness(0, 0, 18, 0) };
        var any = new RadioButton { Content = L.T("Bez limitu (do końca ważności)"), GroupName = "limit" };
        limitRow.Children.Add(once);
        limitRow.Children.Add(any);
        _create.Children.Add(limitRow); // układ: jak wyżej
        _create.Children.Add(Wrap(L.T("Link działa bez hasła - każdy, kto go ma, pobierze plik, ale tylko w tej samej sieci lokalnej i tylko gdy Explorer3000 działa. Folder pobiera się jako zip. Samo otwarcie linku nie zużywa pobrania - liczy się dopiero „Pobierz”."))); // układ: jak wyżej

        var create = new Button { Content = L.T("Utwórz link"), MinWidth = 130, Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        create.SetResourceReference(BackgroundProperty, "E3AccentBrush");
        create.Foreground = Look.OnAccent;
        async void Create()
        {
            Pieces.Enable(create, false, L.T("Tworzę link…"));
            Status.Info(L.T("Tworzę link…"));
            var valid = h1.IsChecked == true ? TimeSpan.FromHours(1) : d7.IsChecked == true ? TimeSpan.FromDays(7) : TimeSpan.FromHours(24);
            try
            {
                var link = await ShareUi.CreateLinkAsync(path, valid, once.IsChecked == true ? 1 : 0);
                Status.Clear();
                if (link != null && _path == path) ShowResult(link);
            }
            catch (Exception ex)
            {
                Status.Error(L.T($"Nie udało się utworzyć linku. {SystemMessages.Explain(ex.Message)}"), (L.T("Spróbuj ponownie"), Create));
            }
            Pieces.Enable(create, true, "");
        }
        create.Click += (_, _) => Create();
        _create.Children.Add(create); // układ: jak wyżej
    }

    void ShowResult(ShareLink link)
    {
        _result.Children.Clear(); // układ: wynik przewija się w miejscu o stałej wysokości
        _resultScroll.ScrollToTop();
        _top.Show(_resultScroll);
        _shownId = link.Id;
        var url = _url(link);
        if (url == null)
        {
            _result.Children.Add(Wrap(L.T("Ten komputer nie ma adresu w sieci lokalnej. Podłącz go do sieci i kliknij „Spróbuj ponownie”."))); // układ: jak wyżej
            var again = new Button { Content = L.T("Spróbuj ponownie"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
            again.Click += (_, _) => ShowResult(link);
            _result.Children.Add(again); // układ: jak wyżej
            return;
        }
        // Którego pliku to adres: okno mogło w międzyczasie przejść na inny plik, a „Pokaż” bierze link z listy.
        // Nazwa i ścieżka stoją tam, gdzie w formularzu.
        _result.Children.Add(Pieces.Line(link.Name, 15, bold: true)); // układ: jak wyżej
        _result.Children.Add(Pieces.Line(link.Path, 12, muted: true)); // układ: jak wyżej
        _result.Children.Add(Header(L.T("Link gotowy"))); // układ: jak wyżej
        var row = new DockPanel();
        var copy = Pieces.CopyButton(() => url);
        copy.Margin = new Thickness(6, 0, 0, 0);
        DockPanel.SetDock(copy, Dock.Right);
        row.Children.Add(copy);
        row.Children.Add(new TextBox { Text = url, IsReadOnly = true, FontFamily = new FontFamily("Cascadia Mono, Consolas") });
        _result.Children.Add(row); // układ: jak wyżej

        var grid = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(192) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var qr = Qr(url);
        qr.HorizontalAlignment = HorizontalAlignment.Left;
        grid.Children.Add(qr);
        var text = new StackPanel { Margin = new Thickness(16, 0, 0, 0) };
        text.Children.Add(Wrap(Describe(link)));
        text.Children.Add(Wrap(L.T("Wyślij link komunikatorem albo pokaż kod QR telefonowi. Przeglądarka ostrzeże o certyfikacie z tego komputera - to normalne („Zaawansowane” → „Przejdź dalej”).")));
        text.Children.Add(Wrap(link.SecretStored
            ? L.T("Adres linku jest zapamiętany w magazynie haseł programu (w ustawieniach tylko jego skrót) - po ponownym uruchomieniu skopiujesz go z listy aktywnych linków.")
            : L.T("Adres linku widać tylko teraz (i do zamknięcia programu) - magazyn haseł jest niedostępny, w ustawieniach zostaje tylko skrót. Po ponownym uruchomieniu link dalej działa, ale skopiować go już się nie da.")));
        if (_path != null)
        {
            var another = new Button { Content = L.T("Utwórz następny link"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
            another.Click += (_, _) => ForPath(_path);
            text.Children.Add(another);
        }
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        _result.Children.Add(grid); // układ: jak wyżej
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
        foreach (var l in links) _list.Children.Add(Row(l)); // układ: jak wyżej
    }

    FrameworkElement Row(ShareLink l)
    {
        var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var url = _url(l);
        var why = url == null ? ShareLinks.CopyUnavailable(l) : null;
        string reason = why?.Text ?? "";
        // Zablokowana baza: zamiast „Pokaż” w tym samym miejscu „Odblokuj”.
        var show = Steady.Captions(new Button { Margin = new Thickness(6, 0, 0, 0) }, L.T("Pokaż"), L.T("Odblokuj"));
        if (why is { Locked: true })
        {
            show.Content = L.T("Odblokuj");
            show.ToolTip = L.T("Odblokuj bazę haseł, żeby skopiować adres linku");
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
            show.ToolTip = L.T("Adres i kod QR");
            show.Click += (_, _) => ShowResult(l);
            Pieces.Enable(show, url != null, reason);
        }
        var copy = Pieces.CopyButton(() => url ?? "");
        copy.Margin = new Thickness(6, 0, 0, 0);
        Pieces.Enable(copy, url != null, reason); // wyszarzony też mówi, czemu
        var revoke = new Button { Content = L.T("Unieważnij"), Margin = new Thickness(6, 0, 0, 0) };
        revoke.Click += (_, _) =>
        {
            if (Pieces.Confirm(this, L.T("Jednorazowe linki"), L.T($"Unieważnić link do „{l.Name}”?\n\nKto go ma, już nic przez niego nie pobierze, a tego samego adresu nie da się przywrócić."), L.T("Unieważnij link"), L.T("Anuluj")))
                ShareLinks.Revoke(l.Id);
        };
        buttons.Children.Add(show);
        buttons.Children.Add(copy);
        buttons.Children.Add(revoke);
        DockPanel.SetDock(buttons, Dock.Right);
        row.Children.Add(buttons);
        var info = new StackPanel();
        var name = Pieces.Line((l.IsFolder ? "📁 " : "📄 ") + l.Name, 14);
        name.ToolTip = l.Path;
        info.Children.Add(name);
        info.Children.Add(Pieces.Line(Describe(l), 12, muted: true));
        info.Children.Add(Pieces.Line(reason, 12, muted: true)); // wiersze mają jedną wysokość
        row.Children.Add(info);
        return row;
    }

    static string Describe(ShareLink l)
    {
        var until = l.Expires.ToLocalTime();
        var downloads = l.MaxDownloads > 0 ? L.T($"pobrania: {l.Downloads} z {l.MaxDownloads}") : L.T($"pobrania: {l.Downloads} (bez limitu)");
        return L.T($"Ważny do {Fmt.When(until)}") + " · " + downloads;
    }

    static FrameworkElement Qr(string url)
    {
        var image = new System.Windows.Media.Imaging.BitmapImage();
        image.BeginInit();
        image.StreamSource = new System.IO.MemoryStream(ShareQr.Png(url));
        image.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
        image.EndInit();
        var picture = new System.Windows.Controls.Image { Source = image, Width = 180, Height = 180, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.NearestNeighbor);
        return new Border { Background = Brushes.White, Padding = new Thickness(6), CornerRadius = new CornerRadius(6), Child = picture, VerticalAlignment = VerticalAlignment.Top };
    }

    static TextBlock Header(string text)
    {
        var t = Label(text);
        t.FontWeight = FontWeights.SemiBold;
        t.Margin = new Thickness(0, 12, 0, 6);
        return t;
    }

    static TextBlock Wrap(string t)
    {
        var l = Label(t, secondary: true, size: 12);
        l.TextWrapping = TextWrapping.Wrap;
        l.Margin = new Thickness(0, 4, 0, 0);
        return l;
    }
}
