using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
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
    readonly StackPanel _result = new() { Spacing = 6, IsVisible = false };
    readonly StackPanel _list = new() { Spacing = 4 };
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(30) };
    string? _shownId; // link pokazany z adresem i kodem QR

    public ShareLinkWindow(string? path) : base(L.T("Jednorazowe linki"), 660)
    {
        ShowInTaskbar = true;
        Body.MinHeight = 680; // adres z kodem QR i lista linków
        Body.Children.Add(_create);
        Body.Children.Add(_result);
        var head = Look.Text(L.T("Aktywne linki"), 14, bold: true);
        head.Margin = new Thickness(0, 10, 0, 0);
        Body.Children.Add(head);
        Body.Children.Add(_list);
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
        _create.Children.Clear();
        _result.IsVisible = false;
        if (path == null)
        {
            _create.Children.Add(Look.Text(L.T("Link tworzysz prawym kliknięciem na pliku albo folderze → „Udostępnij link…”."), 12, muted: true));
            return;
        }
        var name = Path.GetFileName(path.TrimEnd('/')) is { Length: > 0 } n ? n : path;
        _create.Children.Add(Look.Text(name, 15, bold: true));
        _create.Children.Add(Look.Text(path, 12, muted: true));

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
        _result.IsVisible = true;
        _shownId = link.Id;
        var url = ShareLinks.Url(link);
        if (url == null)
        {
            _result.Children.Add(Look.Text(L.T("Ten komputer nie ma adresu w sieci lokalnej - czy jest podłączony do sieci?"), 12, muted: true));
            return;
        }
        _result.Children.Add(Header(L.T("Link gotowy")));
        // Którego pliku to adres: okno mogło w międzyczasie przejść na inny plik, a „Pokaż” bierze link z listy.
        _result.Children.Add(Look.Text(link.Name, 13, bold: true));
        var row = new DockPanel();
        var copy = new Button { Content = L.T("Kopiuj"), Margin = new Thickness(6, 0, 0, 0) };
        copy.Click += async (_, _) => await Copy(url);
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
        }
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(0, 6, 0, 0) };
        Grid.SetColumn(text, 1);
        grid.Children.Add(Qr(url));
        grid.Children.Add(text);
        _result.Children.Add(grid);
    }

    void RefreshList()
    {
        _list.Children.Clear();
        var links = ShareLinks.Active;
        // Unieważniony, wygasły albo zużyty: adres i kod QR nie mogą dalej wisieć jako gotowe do wysłania.
        if (_result.IsVisible && links.All(l => l.Id != _shownId)) _result.IsVisible = false;
        if (links.Count == 0)
        {
            _list.Children.Add(Look.Text(L.T("Brak aktywnych linków."), 12, muted: true));
            return;
        }
        foreach (var l in links)
        {
            var row = new DockPanel { Margin = new Thickness(0, 2) };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
            string? reason = null;
            if (ShareLinks.Url(l) is { } url)
            {
                var show = new Button { Content = L.T("Pokaż") };
                ToolTip.SetTip(show, L.T("Adres i kod QR"));
                show.Click += (_, _) => ShowResult(l);
                buttons.Children.Add(show);
                var copy = new Button { Content = L.T("Kopiuj") };
                copy.Click += async (_, _) => await Copy(url);
                buttons.Children.Add(copy);
            }
            else if (ShareLinks.CopyUnavailable(l) is { } why)
            {
                reason = why.Text;
                if (why.Locked)
                {
                    var unlock = new Button { Content = L.T("Odblokuj") };
                    ToolTip.SetTip(unlock, L.T("Odblokuj bazę haseł, żeby skopiować adres linku"));
                    unlock.Click += async (_, _) =>
                    {
                        unlock.IsEnabled = false;
                        await Task.Run(() => ShareLinks.LoadSecrets(unlock: true));
                        RefreshList();
                    };
                    buttons.Children.Add(unlock);
                }
                var copy = new Button { Content = L.T("Kopiuj"), IsEnabled = false };
                ToolTip.SetTip(copy, why.Text);
                ToolTip.SetShowOnDisabled(copy, true); // wyszarzony też mówi, czemu
                buttons.Children.Add(copy);
            }
            var revoke = new Button { Content = L.T("Unieważnij") };
            revoke.Click += (_, _) => ShareLinks.Revoke(l.Id);
            buttons.Children.Add(revoke);
            DockPanel.SetDock(buttons, Dock.Right);
            row.Children.Add(buttons);
            var info = new StackPanel();
            var name = Look.Text((l.IsFolder ? "📁 " : "📄 ") + l.Name, 13);
            name.TextWrapping = TextWrapping.NoWrap;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            ToolTip.SetTip(name, l.Path);
            info.Children.Add(name);
            info.Children.Add(Look.Text(Describe(l), 12, muted: true));
            if (reason != null) info.Children.Add(Look.Text(reason, 12, muted: true));
            row.Children.Add(info);
            _list.Children.Add(row);
        }
    }

    async Task Copy(string text)
    {
        if (Clipboard is { } clip) await clip.SetTextAsync(text);
    }

    static string Describe(ShareLink l)
    {
        var until = l.Expires.ToLocalTime();
        var downloads = l.MaxDownloads > 0 ? L.T($"pobrania: {l.Downloads} z {l.MaxDownloads}") : L.T($"pobrania: {l.Downloads} (bez limitu)");
        return L.T($"Ważny do {until:yyyy-MM-dd HH:mm}") + " · " + downloads;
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
