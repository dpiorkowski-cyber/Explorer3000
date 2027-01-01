using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Explorer3000.Linux.Services;
using Explorer3000.Linux.Services.Portal;
using Explorer3000.Linux.Services.X11;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// „Witaj w Explorer3000”: podstawowe ustawienia w jednym miejscu. Samo okno niczego nie zmienia - wybór stosuje
/// MainWindow (<c>ShowFirstRunAsync</c>) tymi samymi metodami co menu ustawień. Przy pierwszym starcie zaznaczone są
/// wartości domyślne (okna otwierania i zapisu: włączone, decyzja właściciela); otwarte później z ⚙ pokazuje stan bieżący.
/// Opcje niedostępne w tej sesji (Wayland, brak xdg-desktop-portal, pulpit bez obsługi skrótu) są wyszarzone z opisem.
/// Każda opcja ma jedno zdanie, a dłuższe wyjaśnienie jest pod „?”, więc całość widać bez przewijania.
/// </summary>
public sealed class FirstRunWindow : DialogWindow
{
    static readonly (string Mode, string Label)[] Themes = { ("Dark", L.T("Ciemne")), ("Light", L.T("Jasne")), ("System", L.T("Jak w systemie")) };

    readonly RadioButton[] _themes;
    readonly CheckBox _updates;
    readonly CheckBox _defaultFm;
    readonly CheckBox _hotkey;
    readonly CheckBox _background;
    readonly CheckBox _portal;
    readonly CheckBox _folderBar;
    readonly CheckBox _transferAutoClose;

    readonly ComboBox _language;
    readonly (string Setting, string Label)[] _languages = MainWindow.LanguageChoices();

    public string Language => _languages[Math.Max(0, _language.SelectedIndex)].Setting;
    public string ThemeMode => Themes[Math.Max(0, Array.FindIndex(_themes, r => r.IsChecked == true))].Mode;
    public bool CheckUpdates => _updates.IsChecked == true;
    public bool DefaultFileManagerOn => _defaultFm.IsChecked == true;
    public bool RunInBackground => _background.IsChecked == true;
    public bool TransferAutoClose => _transferAutoClose.IsChecked == true;

    /// <summary>Null: opcja niedostępna w tej sesji, nie ruszać.</summary>
    public bool? HotkeyOn => _hotkey.IsEnabled ? _hotkey.IsChecked == true : null;
    public bool? PortalOn => _portal.IsEnabled ? _portal.IsChecked == true : null;
    public bool? FolderBarOn => _folderBar.IsEnabled ? _folderBar.IsChecked == true : null;

    /// <summary>Stan portalu przy otwarciu okna (zmieniamy tylko, gdy wybór jest inny).</summary>
    public bool PortalWasEnabled { get; }

    /// <summary>Stan pokazany przy otwarciu. Porównanie z nowym odczytem wyłączyłoby opcję, gdy pierwszy się nie udał.</summary>
    public bool DefaultFileManagerWasOn { get; }
    public bool HotkeyWasOn { get; }

    public FirstRunWindow(bool firstRun) : base(firstRun ? L.T("Witaj w Explorer3000") : L.T("Podstawowe ustawienia"), 960)
    {
        var cfg = App.Config;
        var hello = new StackPanel { Spacing = 2 };
        if (firstRun) hello.Children.Add(Look.Text(L.T("Witaj w Explorer3000"), 20, bold: true));
        hello.Children.Add(Look.Text(L.T("Wszystko zmienisz później w ustawieniach (⚙)."), 13, muted: true));
        Body.Children.Add(hello);
        StackPanel left = new() { Spacing = 10 }, right = new() { Spacing = 10 };
        Grid.SetColumn(right, 2);
        Body.Children.Add(new Grid { ColumnDefinitions = new ColumnDefinitions("*,32,*"), Margin = new Thickness(0, 8, 0, 4), Children = { left, right } });

        left.Children.Add(Look.Text(L.T("Wygląd"), 15, bold: true));
        var look = Pieces.Form(out var row, 90);
        // Język na samej górze i w obu językach: ktoś, kto nie zna bieżącego, musi go znaleźć.
        _language = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var (_, label) in _languages) _language.Items.Add(label);
        _language.SelectedIndex = Math.Max(0, Array.FindIndex(_languages, x => x.Setting == cfg.Language));
        row("Język\nLanguage", _language, new HelpMark("Język / Language", L.T("Zmiana języka uruchamia program ponownie."))); // i18n: bez tłumaczenia
        var themes = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18 };
        _themes = Themes.Select(t => new RadioButton { Content = t.Label, GroupName = "e3theme", IsChecked = cfg.ThemeMode == t.Mode }).ToArray();
        foreach (var r in _themes) themes.Children.Add(r);
        row(L.T("Kolory"), themes, null);
        left.Children.Add(look);

        left.Children.Add(Section(L.T("Kopiowanie i aktualizacje")));
        _transferAutoClose = Option(left, L.T("Zamykaj okno kopiowania, gdy skończy"), L.T("Przy błędach zostanie otwarte."),
            L.T("Bez tego okno zostaje z podsumowaniem i przyciskiem „Zamknij”. Kiedy w ogóle się pokazuje (rozmiar, liczba plików, zawsze, nigdy), ustawisz w ⚙ → „Ustawienia programu…” → „Okno postępu kopiowania…”."),
            cfg.TransferAutoClose);
        _updates = Option(left, L.T("Sprawdzaj aktualizacje"), L.T("Raz dziennie. Nic nie instaluje się samo."),
            L.T("Program zagląda najwyżej raz na dobę na swoją stronę w serwisie GitHub. O nowej wersji mówi pasek u góry okna, a instaluje ją dopiero Twoje kliknięcie."),
            cfg.CheckUpdatesOnStartup);

        right.Children.Add(Look.Text(L.T("Zamiast programu z systemu"), 15, bold: true));
        _defaultFm = Option(right, L.T("Otwieraj foldery w Explorer3000"), L.T("Także z pulpitu i z innych programów."),
            L.T("Explorer3000 zostaje domyślnym menedżerem plików. Poprzedni wróci, gdy wyłączysz tę opcję w ustawieniach albo wpiszesz w terminalu: explorer3000 --przywroc-menedzer"),
            DefaultFileManagerWasOn = DefaultFileManager.IsEnabled);
        bool hotkeySupported = Hotkey.IsSupported;
        _hotkey = Option(right, L.T("Super+E otwiera Explorer3000"), L.T("Zamiast obecnego menedżera plików."),
            L.T("Super to klawisz z logo Windows. Program zmienia skrót w ustawieniach pulpitu, a po wyłączeniu tej opcji wraca poprzedni."),
            HotkeyWasOn = hotkeySupported && Hotkey.IsEnabled,
            hotkeySupported ? null : L.T("Działa tylko w Cinnamonie, GNOME i KDE Plasma."));
        _background = Option(right, L.T("Działaj w tle"), L.T("Foldery otwierają się od razu."),
            L.T("Program startuje razem z systemem, a zamknięcie okna chowa je do ikony w zasobniku. W GNOME ikona wymaga rozszerzenia AppIndicator."),
            cfg.RunInBackground);
        var portal = SafeStatus();
        PortalWasEnabled = portal?.Enabled == true;
        bool xdp = portal?.XdpInstalled == true;
        _portal = Option(right, L.T("Okno „Prześlij plik” z Explorer3000"), L.T("W przeglądarce i większości programów."),
            L.T("Gdy program prosi o wybór albo zapis pliku, pokaże się okno Explorer3000 z folderami z paneli, przypiętymi i ulubionymi. Działa w Chrome, Firefoksie i większości nowych programów. Zajmuje się tym pakiet systemowy xdg-desktop-portal, pośrednik między programami a oknem wyboru pliku."),
            xdp && (firstRun || PortalWasEnabled),
            xdp ? null : L.T("Brakuje do tego pakietu xdg-desktop-portal."));
        if (!xdp) PortalHelp(portal == null);
        bool x11 = Xlib.IsX11Session;
        _folderBar = Option(right, L.T("Pasek folderów przy innych oknach"), L.T("Obok okna „Otwórz / Zapisz” w innych programach."),
            L.T("Programy, które mają własne okno wyboru pliku, dostają obok mały pasek z folderami Explorer3000. Klawisze idą tylko po kliknięciu w pasek i tylko do tego okna. W sesji Wayland system nie pozwala programom widzieć cudzych okien, więc pasek działa tylko w X11."),
            x11 && (firstRun || cfg.FolderBarEnabled),
            x11 ? null : L.T("Nie działa w sesji Wayland, czyli w Twojej."));

        AddButton(firstRun ? L.T("Zaczynamy") : L.T("Zapisz"), () => Close(true), primary: true);
        AddButton(firstRun ? L.T("Pomiń") : L.T("Anuluj"), () => Close(false));
    }

    /// <summary>Brak portalu: instalacja przyciskiem, a po niej opcja da się włączyć od razu, bez ponownego otwierania okna.</summary>
    void PortalHelp(bool unknown)
    {
        var note = Status;
        void Check()
        {
            var now = SafeStatus();
            if (now?.XdpInstalled != true)
            {
                if (now == null) note.Warn(L.T("Nie udało się sprawdzić xdg-desktop-portal. Szczegóły: ⚙ → Ustawienia programu → Okna otwierania i zapisu…"), (L.T("Sprawdź ponownie"), Check));
                else Pieces.MissingPackage(note, this, L.T("Okno „Prześlij plik” potrzebuje pakietu xdg-desktop-portal, a nie ma go w systemie."), SystemPackages.XdgPortal, Check);
                return;
            }
            _portal.IsEnabled = true;
            note.Ok(L.T("Gotowe, możesz teraz włączyć okno „Prześlij plik”."));
        }
        if (unknown) Check();
        else Pieces.MissingPackage(note, this, L.T("Okno „Prześlij plik” potrzebuje pakietu xdg-desktop-portal, a nie ma go w systemie."), SystemPackages.XdgPortal, Check);
    }

    static PortalStatus? SafeStatus()
    {
        try { return PortalSetup.Status(); }
        catch { return null; }
    }

    static Control Section(string text)
    {
        var t = Look.Text(text, 15, bold: true);
        t.Margin = new Thickness(0, 10, 0, 0);
        return t;
    }

    /// <summary>Pole wyboru, jedno zdanie i „?”; <paramref name="unavailable"/> wyszarza pole, a zamiast zdania mówi dlaczego.</summary>
    static CheckBox Option(Panel column, string title, string sentence, string more, bool isChecked, string? unavailable = null)
    {
        var box = new CheckBox { Content = title, IsChecked = isChecked, IsEnabled = unavailable == null, MinHeight = 0, VerticalAlignment = VerticalAlignment.Top };
        // Zdanie poza polem: wyszarzone pole przygasza całą swoją treść, a powód ma być czytelny.
        var line = Pieces.Line(unavailable ?? sentence, 13, muted: true);
        line.Margin = new Thickness(28, 0, 0, 0);
        if (unavailable == null) Look.OnClick(line, () => box.IsChecked = box.IsChecked != true);
        var help = new HelpMark(title, more) { VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(help, 1);
        column.Children.Add(new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { new StackPanel { Children = { box, line } }, help } });
        return box;
    }
}
