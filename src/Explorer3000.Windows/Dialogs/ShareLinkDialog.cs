using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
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
    readonly StackPanel _result = new() { Visibility = Visibility.Collapsed };
    readonly StackPanel _list = new();
    readonly System.Windows.Threading.DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(30) };
    string? _path;
    string? _shownId; // link pokazany z adresem i kodem QR

    public ShareLinkDialog(string? path) : base(L.T("Jednorazowe linki"), 640)
    {
        SizeToContent = SizeToContent.Height;
        MaxHeight = SystemParameters.WorkArea.Height - 40;
        ResizeMode = ResizeMode.CanResize;
        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20), MinHeight = 680 }; // adres z kodem QR i lista linków
        body.Children.Add(_create);
        body.Children.Add(_result);
        var head = Label(L.T("Aktywne linki"));
        head.FontWeight = FontWeights.SemiBold;
        head.Margin = new Thickness(0, 16, 0, 6);
        body.Children.Add(head);
        body.Children.Add(_list);
        var close = new Button { Content = L.T("Zamknij"), MinWidth = 100, IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        close.Click += (_, _) => Close();
        body.Children.Add(close);
        SetBody(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

        ForPath(path);
        ShareUi.LinksChanged += OnLinksChanged;
        _timer.Tick += (_, _) => RefreshList(); // „ważny jeszcze …” i wygasłe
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
        _create.Children.Clear();
        _result.Visibility = Visibility.Collapsed;
        if (path == null)
        {
            _create.Children.Add(Wrap(L.T("Link tworzysz prawym kliknięciem na pliku albo folderze → „Udostępnij link…”.")));
            return;
        }
        var name = Label(System.IO.Path.GetFileName(path.TrimEnd('\\')) is { Length: > 0 } n ? n : path);
        name.FontWeight = FontWeights.SemiBold;
        name.FontSize = 15;
        _create.Children.Add(name);
        _create.Children.Add(Wrap(path));

        _create.Children.Add(Header(L.T("Ważny przez")));
        var validRow = new StackPanel { Orientation = Orientation.Horizontal };
        var h1 = new RadioButton { Content = L.T("1 godzinę"), GroupName = "valid", Margin = new Thickness(0, 0, 18, 0) };
        var h24 = new RadioButton { Content = L.T("24 godziny"), GroupName = "valid", IsChecked = true, Margin = new Thickness(0, 0, 18, 0) };
        var d7 = new RadioButton { Content = L.T("7 dni"), GroupName = "valid" };
        validRow.Children.Add(h1);
        validRow.Children.Add(h24);
        validRow.Children.Add(d7);
        _create.Children.Add(validRow);

        _create.Children.Add(Header(L.T("Pobrania")));
        var limitRow = new StackPanel { Orientation = Orientation.Horizontal };
        var once = new RadioButton { Content = L.T("Jedno pobranie"), GroupName = "limit", IsChecked = true, Margin = new Thickness(0, 0, 18, 0) };
        var any = new RadioButton { Content = L.T("Bez limitu (do końca ważności)"), GroupName = "limit" };
        limitRow.Children.Add(once);
        limitRow.Children.Add(any);
        _create.Children.Add(limitRow);
        _create.Children.Add(Wrap(L.T("Link działa bez hasła - każdy, kto go ma, pobierze plik, ale tylko w tej samej sieci lokalnej i tylko gdy Explorer3000 działa. Folder pobiera się jako zip. Samo otwarcie linku nie zużywa pobrania - liczy się dopiero „Pobierz”.")));

        var create = new Button { Content = L.T("Utwórz link"), MinWidth = 130, Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        create.SetResourceReference(BackgroundProperty, "E3AccentBrush");
        create.Foreground = Look.OnAccent;
        create.Click += async (_, _) =>
        {
            create.IsEnabled = false;
            var valid = h1.IsChecked == true ? TimeSpan.FromHours(1) : d7.IsChecked == true ? TimeSpan.FromDays(7) : TimeSpan.FromHours(24);
            var link = await ShareUi.CreateLinkAsync(path, valid, once.IsChecked == true ? 1 : 0);
            create.IsEnabled = true;
            if (link != null) ShowResult(link);
        };
        _create.Children.Add(create);
    }

    void ShowResult(ShareLink link)
    {
        _result.Children.Clear();
        _shownId = link.Id;
        var url = ShareLinks.Url(link);
        if (url == null)
        {
            _result.Children.Add(Wrap(L.T("Ten komputer nie ma adresu w sieci lokalnej - czy jest podłączony do sieci?")));
            _result.Visibility = Visibility.Visible;
            return;
        }
        var head = Label(L.T("Link gotowy"));
        head.FontWeight = FontWeights.SemiBold;
        head.Margin = new Thickness(0, 16, 0, 6);
        _result.Children.Add(head);
        // Którego pliku to adres: okno mogło w międzyczasie przejść na inny plik, a „Pokaż” bierze link z listy.
        var of = Label(link.Name, size: 13);
        of.FontWeight = FontWeights.SemiBold;
        of.Margin = new Thickness(0, 0, 0, 4);
        _result.Children.Add(of);
        var row = new DockPanel();
        var copy = new Button { Content = L.T("Kopiuj"), Margin = new Thickness(6, 0, 0, 0) };
        copy.Click += (_, _) => ShareUi.CopyText(url, L.T("Skopiowano link"));
        DockPanel.SetDock(copy, Dock.Right);
        row.Children.Add(copy);
        row.Children.Add(new TextBox { Text = url, IsReadOnly = true, FontFamily = new FontFamily("Cascadia Mono, Consolas") });
        _result.Children.Add(row);

        var grid = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(Qr(url));
        var text = new StackPanel { Margin = new Thickness(16, 0, 0, 0) };
        text.Children.Add(Wrap(Describe(link)));
        text.Children.Add(Wrap(L.T("Wyślij link komunikatorem albo pokaż kod QR telefonowi. Przeglądarka ostrzeże o certyfikacie z tego komputera - to normalne („Zaawansowane” → „Przejdź dalej”).")));
        text.Children.Add(Wrap(link.SecretStored
            ? L.T("Adres linku jest zapamiętany w magazynie haseł programu (w ustawieniach tylko jego skrót) - po ponownym uruchomieniu skopiujesz go z listy aktywnych linków.")
            : L.T("Adres linku widać tylko teraz (i do zamknięcia programu) - magazyn haseł jest niedostępny, w ustawieniach zostaje tylko skrót. Po ponownym uruchomieniu link dalej działa, ale skopiować go już się nie da.")));
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        _result.Children.Add(grid);
        _result.Visibility = Visibility.Visible;
    }

    void RefreshList()
    {
        _list.Children.Clear();
        var links = ShareLinks.Active;
        // Unieważniony, wygasły albo zużyty: adres i kod QR nie mogą dalej wisieć jako gotowe do wysłania.
        if (_result.Visibility == Visibility.Visible && links.All(l => l.Id != _shownId)) _result.Visibility = Visibility.Collapsed;
        if (links.Count == 0)
        {
            _list.Children.Add(Wrap(L.T("Brak aktywnych linków.")));
            return;
        }
        foreach (var l in links)
        {
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            string? reason = null;
            if (ShareLinks.Url(l) is { } url)
            {
                var show = new Button { Content = L.T("Pokaż"), Margin = new Thickness(6, 0, 0, 0), ToolTip = L.T("Adres i kod QR") };
                show.Click += (_, _) => ShowResult(l);
                buttons.Children.Add(show);
                var copy = new Button { Content = L.T("Kopiuj"), Margin = new Thickness(6, 0, 0, 0) };
                copy.Click += (_, _) => ShareUi.CopyText(url, L.T("Skopiowano link"));
                buttons.Children.Add(copy);
            }
            else if (ShareLinks.CopyUnavailable(l) is { } why)
            {
                reason = why.Text;
                if (why.Locked)
                {
                    var unlock = new Button { Content = L.T("Odblokuj"), Margin = new Thickness(6, 0, 0, 0), ToolTip = L.T("Odblokuj bazę haseł, żeby skopiować adres linku") };
                    unlock.Click += async (_, _) =>
                    {
                        unlock.IsEnabled = false;
                        await Task.Run(() => ShareLinks.LoadSecrets(unlock: true));
                        RefreshList();
                    };
                    buttons.Children.Add(unlock);
                }
                var copy = new Button { Content = L.T("Kopiuj"), Margin = new Thickness(6, 0, 0, 0), IsEnabled = false, ToolTip = why.Text };
                ToolTipService.SetShowOnDisabled(copy, true); // wyszarzony też mówi, czemu
                buttons.Children.Add(copy);
            }
            var revoke = new Button { Content = L.T("Unieważnij"), Margin = new Thickness(6, 0, 0, 0) };
            revoke.Click += (_, _) => ShareLinks.Revoke(l.Id);
            buttons.Children.Add(revoke);
            DockPanel.SetDock(buttons, Dock.Right);
            row.Children.Add(buttons);
            var info = new StackPanel();
            var name = Label((l.IsFolder ? "📁 " : "📄 ") + l.Name);
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            name.ToolTip = l.Path;
            info.Children.Add(name);
            info.Children.Add(Label(Describe(l), secondary: true, size: 12));
            if (reason != null)
            {
                var note = Label(reason, secondary: true, size: 12);
                note.TextWrapping = TextWrapping.Wrap;
                info.Children.Add(note);
            }
            row.Children.Add(info);
            _list.Children.Add(row);
        }
    }

    static string Describe(ShareLink l)
    {
        var until = l.Expires.ToLocalTime();
        var downloads = l.MaxDownloads > 0 ? L.T($"pobrania: {l.Downloads} z {l.MaxDownloads}") : L.T($"pobrania: {l.Downloads} (bez limitu)");
        return L.T($"Ważny do {until:yyyy-MM-dd HH:mm}") + " · " + downloads;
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
