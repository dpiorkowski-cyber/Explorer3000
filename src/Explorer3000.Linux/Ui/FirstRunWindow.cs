using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Explorer3000.Linux.Services;
using Explorer3000.Linux.Services.Portal;
using Explorer3000.Linux.Services.X11;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// „Witaj w Explorer3000”: podstawowe ustawienia w jednym miejscu. Samo okno niczego nie zmienia - wybór stosuje
/// MainWindow (<c>ShowFirstRunAsync</c>) tymi samymi metodami co menu ustawień. Przy pierwszym starcie zaznaczone są
/// wartości domyślne (okna otwierania i zapisu: włączone, decyzja właściciela); otwarte później z ⚙ pokazuje stan bieżący.
/// Opcje niedostępne w tej sesji (Wayland, brak xdg-desktop-portal, pulpit bez obsługi skrótu) są wyszarzone z opisem.
/// </summary>
public sealed class FirstRunWindow : DialogWindow
{
    static readonly (string Mode, string Label)[] Themes = { ("Dark", L.T("Ciemny")), ("Light", L.T("Jasny")), ("System", L.T("Jak w systemie")) };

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
    public string ThemeMode =>Themes[Math.Max(0, Array.FindIndex(_themes, r => r.IsChecked == true))].Mode;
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

    public FirstRunWindow(bool firstRun) : base(firstRun ? L.T("Witaj w Explorer3000") : L.T("Podstawowe ustawienia"), 640)
    {
        var cfg = App.Config;
        if (firstRun) Body.Children.Add(Look.Text(L.T("Witaj w Explorer3000"), 20, bold: true));
        Body.Children.Add(Look.Text(L.T("Wybierz podstawowe ustawienia. Wszystko zmienisz później w ⚙ Ustawienia (także to okno: „Kreator pierwszego uruchomienia…”)."), 13, muted: true));

        // Język na samej górze i w obu językach: ktoś, kto nie zna bieżącego, musi go znaleźć.
        Body.Children.Add(Section(Look.Sym.Eye, "Język / Language")); // i18n: bez tłumaczenia
        _language = new ComboBox { Width = 280, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var (_, label) in _languages) _language.Items.Add(label);
        _language.SelectedIndex = Math.Max(0, Array.FindIndex(_languages, x => x.Setting == cfg.Language));
        Body.Children.Add(_language);
        Body.Children.Add(Look.Text(L.T("Zmiana języka uruchamia program ponownie."), 12, muted: true));

        Body.Children.Add(Section(Look.Sym.Eye, L.T("Wygląd")));
        var themes = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18 };
        _themes = Themes.Select(t => new RadioButton { Content = t.Label, GroupName = "e3theme", IsChecked = cfg.ThemeMode == t.Mode }).ToArray();
        foreach (var r in _themes) themes.Children.Add(r);
        Body.Children.Add(themes);

        Body.Children.Add(Section(Look.Sym.Desktop, L.T("Integracja z pulpitem")));
        _defaultFm = Option(L.T("Ustaw Explorer3000 jako domyślny menedżer plików"),
            L.T("Foldery otwierane z pulpitu, menu i innych programów (xdg-open) otwierają się w Explorer3000. Wyłączysz to w ustawieniach albo poleceniem: explorer3000 --przywroc-menedzer"),
            DefaultFileManagerWasOn = DefaultFileManager.IsEnabled);
        bool hotkeySupported = Hotkey.IsSupported;
        _hotkey = Option(L.T("Super+E otwiera Explorer3000"),
            L.T("Skrót w ustawieniach pulpitu; Super+E przestaje otwierać folder domowy w poprzednim menedżerze. Po wyłączeniu wraca."),
            HotkeyWasOn = hotkeySupported && Hotkey.IsEnabled,
            hotkeySupported ? null : L.T("Skrót umiemy ustawić tylko w Cinnamonie, GNOME i KDE Plasma."));
        _background = Option(L.T("Działaj w tle (start z systemem, ikona w zasobniku)"),
            L.T("Zamknięcie okna chowa je do ikony w zasobniku, więc foldery i Super+E otwierają się od razu. W GNOME ikona wymaga rozszerzenia AppIndicator."),
            cfg.RunInBackground);

        Body.Children.Add(Section(Look.Sym.FolderOpen, L.T("Okna otwierania i zapisu")));
        var portal = SafeStatus();
        PortalWasEnabled = portal?.Enabled == true;
        bool xdp = portal?.XdpInstalled == true;
        _portal = Option(L.T("Explorer3000 jako okno otwierania i zapisu plików"),
            L.T("Gdy program prosi o wybór pliku (np. „Prześlij plik” w przeglądarce), pokaże się okno Explorer3000 z folderami z paneli, przypiętymi i ulubionymi. Działa w programach korzystających z portalu XDG (Chrome, Flatpak, GTK4, nowsze Qt)."),
            xdp && (firstRun || PortalWasEnabled),
            xdp ? null : portal == null
                ? L.T("Nie udało się sprawdzić xdg-desktop-portal. Szczegóły: ⚙ → Okna otwierania i zapisu…")
                : L.T("Brak xdg-desktop-portal w systemie: zainstaluj pakiet xdg-desktop-portal, potem włączysz to w ⚙ → Okna otwierania i zapisu…"));
        bool x11 = Xlib.IsX11Session;
        _folderBar = Option(L.T("Pasek folderów przy oknach innych programów"),
            L.T("Programy z własnym oknem „Otwórz / Zapisz” dostają obok mały pasek z folderami Explorer3000. Klawisze idą tylko po kliknięciu w pasek i tylko do tego okna."),
            x11 && (firstRun || cfg.FolderBarEnabled),
            x11 ? null : L.T("Niedostępne w sesji Wayland: system nie pozwala programom obserwować ani sterować cudzymi oknami."));

        Body.Children.Add(Section(Look.Sym.Document, L.T("Kopiowanie")));
        _transferAutoClose = Option(L.T("Zamykaj okno postępu kopiowania automatycznie po zakończeniu"),
            L.T("Bez tego okno zostaje z podsumowaniem i przyciskiem „Zamknij”. Przy błędach zostaje zawsze. Kiedy okno się pokazuje (rozmiar, liczba plików, zawsze, nigdy): ⚙ → „Ustawienia programu…” → „Okno postępu kopiowania…”."),
            cfg.TransferAutoClose);

        Body.Children.Add(Section(Look.Sym.Refresh, L.T("Aktualizacje")));
        _updates = Option(L.T("Sprawdzaj aktualizacje przy uruchomieniu"),
            L.T("Najwyżej raz na dobę, w GitHub Releases. Nic nie instaluje się bez Twojej zgody."),
            cfg.CheckUpdatesOnStartup);

        AddButton(L.T("Zastosuj"), () => Close(true), primary: true);
        AddButton(firstRun ? L.T("Pomiń") : L.T("Anuluj"), () => Close(false));
    }

    static PortalStatus? SafeStatus()
    {
        try { return PortalSetup.Status(); }
        catch { return null; }
    }

    static Control Section(char symbol, string text)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
        sp.Children.Add(Look.Symbol(symbol, 18));
        sp.Children.Add(Look.Text(text, 15, bold: true));
        return sp;
    }

    /// <summary>Pole wyboru z opisem; <paramref name="unavailable"/> wyszarza je i dopisuje powód.</summary>
    CheckBox Option(string title, string help, bool isChecked, string? unavailable = null)
    {
        var content = new StackPanel { Spacing = 2 };
        content.Children.Add(Look.Text(title, 14));
        content.Children.Add(Look.Text(help, 12, muted: true));
        var box = new CheckBox { Content = content, IsChecked = isChecked, IsEnabled = unavailable == null, VerticalContentAlignment = VerticalAlignment.Top };
        Body.Children.Add(box);
        // Powód poza polem: wyszarzone pole przygasza całą swoją treść, a ten tekst ma być czytelny.
        if (unavailable != null)
        {
            var note = Look.Text(unavailable, 12);
            note.Foreground = Look.Alert;
            note.Margin = new Thickness(28, -6, 0, 0);
            Body.Children.Add(note);
        }
        return box;
    }
}
