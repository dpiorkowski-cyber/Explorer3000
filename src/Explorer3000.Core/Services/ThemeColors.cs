using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>Kolory programu, które można podmienić. Nazwy trafiają do <c>config.json</c>: nie zmieniaj ich, nowe dopisuj.</summary>
public enum ThemeSlot
{
    // okno
    Window, Card, Menu, Stroke, Hover, Text, TextMuted,
    // wyróżnienia i kontrolki
    Accent, AccentText, OnAccent, Selection, Drop, Button, ButtonHover, ButtonBorder, Field, FieldFocus, FieldBorder,
    // ikony plików
    Folder, File, Document, Image, Media, Archive, CodeFile, Program,
    // stany
    Ok, Connected, Warning, Alert, Held, Error, Prompt, AdminBar,
    // synchronizacja, porównanie, wykresy, raporty
    SyncCopy, SyncUpdate, SyncDelete, CompareLeft, CompareRight, CompareDifferent, GroupRun, GraphData, GraphFiles, GraphBack, GraphGrid, CodeBlock,
}

/// <summary>
/// Gotowy zestaw kolorów jednego wyglądu (ciemnego albo jasnego): kolory motywu, reszta wyliczona z nich albo domyślna.
/// </summary>
public sealed class ThemePalette
{
    readonly Dictionary<ThemeSlot, Argb> _own, _all = new();

    internal ThemePalette(bool dark, Dictionary<ThemeSlot, Argb> own, bool windows)
    {
        IsDark = dark;
        _own = own;
        foreach (var slot in Enum.GetValues<ThemeSlot>())
            _all[slot] = own.TryGetValue(slot, out var c) ? c : ThemeColors.Derive(slot, this, dark, windows) ?? ThemeColors.Default(slot, dark, windows);
    }

    public bool IsDark { get; }

    /// <summary>Motyw domyślny: żaden kolor nie jest podmieniony, kontrolki zostają przy kolorach swojej biblioteki.</summary>
    public bool IsDefault => _own.Count == 0;

    public Argb this[ThemeSlot slot] => _all[slot];

    /// <summary>Kolor podany w motywie (a nie wyliczony ani domyślny).</summary>
    public bool IsOwn(ThemeSlot slot) => _own.ContainsKey(slot);

    /// <summary>Czytelny napis na tle, które bywa przezroczyste (np. zaznaczenie na karcie na oknie).</summary>
    public Argb Solid(ThemeSlot slot) => this[slot].Over(this[ThemeSlot.Window].Over(IsDark ? Argb.Black : Argb.White));
}

/// <summary>
/// Motywy kolorów: lista kolorów programu z wartościami domyślnymi, wybór motywu z ustawień i zmiany własnych motywów.
/// Wygląd jasny albo ciemny wybiera <see cref="AppConfig.ThemeMode"/>, motyw kolorów ma wersję dla obu.
/// </summary>
public static class ThemeColors
{
    /// <summary>
    /// Wartości domyślne: wyglądu WPF-UI i Fluent, osobno dla Linuksa i Windows, gdy się różnią. Każdy kolor, którym
    /// program pisze, ma na tle panelu kontrast co najmniej 4,5 (pilnuje tego <c>ColorThemeTests</c>).
    /// </summary>
    static readonly Dictionary<ThemeSlot, (string Dark, string Light, string? WinDark, string? WinLight)> Defaults = new()
    {
        [ThemeSlot.Window] = ("#202020", "#F3F3F3", null, "#FAFAFA"),
        [ThemeSlot.Card] = ("#0DFFFFFF", "#B3FFFFFF", null, null),
        [ThemeSlot.Menu] = ("#2B2B2B", "#F2F2F2", "#2C2C2C", "#F9F9F9"),
        [ThemeSlot.Stroke] = ("#14FFFFFF", "#14000000", "#12FFFFFF", "#0F000000"),
        [ThemeSlot.Hover] = ("#0FFFFFFF", "#0A000000", "#1FFFFFFF", "#14000000"),
        [ThemeSlot.Text] = ("#FFFFFF", "#1B1B1B", null, "#E4000000"),
        [ThemeSlot.TextMuted] = ("#9E9E9E", "#6E6E6E", "#C5FFFFFF", "#9E000000"),
        [ThemeSlot.Accent] = ("#0F7F70", "#007063", null, null),
        [ThemeSlot.AccentText] = ("#1FB59F", "#007063", null, null),
        [ThemeSlot.OnAccent] = ("#FFFFFF", "#FFFFFF", null, null),
        [ThemeSlot.Selection] = ("#9912907F", "#66007063", "#8012907F", "#5C007063"),
        [ThemeSlot.Drop] = ("#5512907F", "#5512907F", "#8012907F", "#5C007063"),
        [ThemeSlot.Button] = ("#0FFFFFFF", "#B3FFFFFF", null, null),
        [ThemeSlot.ButtonHover] = ("#15FFFFFF", "#80F9F9F9", null, null),
        [ThemeSlot.ButtonBorder] = ("#12FFFFFF", "#0F000000", null, null),
        [ThemeSlot.Field] = ("#0FFFFFFF", "#B3FFFFFF", null, null),
        [ThemeSlot.FieldFocus] = ("#1F1F1F", "#FFFFFF", "#B31E1E1E", null),
        [ThemeSlot.FieldBorder] = ("#12FFFFFF", "#0F000000", null, null),
        [ThemeSlot.Folder] = ("#E0A23A", "#E0A23A", null, null),
        [ThemeSlot.File] = ("#9AA3AD", "#9AA3AD", null, null),
        [ThemeSlot.Document] = ("#2F6FB5", "#2F6FB5", null, null),
        [ThemeSlot.Image] = ("#9B6BD3", "#9B6BD3", null, null),
        [ThemeSlot.Media] = ("#3BAA5C", "#3BAA5C", null, null),
        [ThemeSlot.Archive] = ("#D2C3EE", "#D2C3EE", null, null),
        [ThemeSlot.CodeFile] = ("#3F8FD8", "#3F8FD8", null, null),
        [ThemeSlot.Program] = ("#D9534F", "#D9534F", null, null),
        [ThemeSlot.Ok] = ("#3CA55C", "#2E7D46", null, null),
        [ThemeSlot.Connected] = ("#3BB273", "#2A7E52", null, null),
        [ThemeSlot.Warning] = ("#E08A2E", "#9D6120", null, null),
        [ThemeSlot.Alert] = ("#EB6D29", "#BE490A", "#D9822B", "#9E5F1F"),
        [ThemeSlot.Held] = ("#B68B05", "#8B6900", null, null),
        [ThemeSlot.Error] = ("#E57373", "#B25050", null, null),
        [ThemeSlot.Prompt] = ("#8B5CF6", "#8B5CF6", null, null),
        [ThemeSlot.AdminBar] = ("#C42B1C", "#C42B1C", null, null),
        [ThemeSlot.SyncCopy] = ("#1FB59F", "#007063", null, null),
        [ThemeSlot.SyncUpdate] = ("#4C97DB", "#3272AD", null, null),
        [ThemeSlot.SyncDelete] = ("#E57373", "#B25050", null, null),
        [ThemeSlot.CompareLeft] = ("#4C97DB", "#3272AD", null, null),
        [ThemeSlot.CompareRight] = ("#1FB59F", "#007063", null, null),
        [ThemeSlot.CompareDifferent] = ("#D9822B", "#9E5F1F", null, null),
        [ThemeSlot.GroupRun] = ("#A77DE4", "#825ABC", null, null),
        [ThemeSlot.GraphData] = ("#1FB59F", "#007063", null, null),
        [ThemeSlot.GraphFiles] = ("#3F8FD8", "#3F8FD8", null, null),
        [ThemeSlot.GraphBack] = ("#14808080", "#14808080", null, null),
        [ThemeSlot.GraphGrid] = ("#30808080", "#30808080", null, null),
        [ThemeSlot.CodeBlock] = ("#22808080", "#22808080", null, null),
    };

    public static Argb Default(ThemeSlot slot, bool dark) => Default(slot, dark, OperatingSystem.IsWindows());

    internal static Argb Default(ThemeSlot slot, bool dark, bool windows)
    {
        var d = Defaults[slot];
        return Argb.Parse(dark ? (windows ? d.WinDark : null) ?? d.Dark : (windows ? d.WinLight : null) ?? d.Light);
    }

    /// <summary>
    /// Kolor niepodany w motywie, który ma iść za innym: po zmianie samego koloru głównego zmienia się też zaznaczenie,
    /// po zmianie tła okna menu itd. Null = nic, z czego by wynikał, więc zostaje domyślny.
    /// Kolejność w <see cref="ThemeSlot"/>: źródło stoi przed kolorem, który z niego wynika.
    /// </summary>
    internal static Argb? Derive(ThemeSlot slot, ThemePalette p, bool dark, bool windows)
    {
        Argb? From(ThemeSlot source, Func<Argb, Argb> make) => p.IsOwn(source) ? make(p[source]) : null;
        Argb SameAlpha(Argb c) => c.WithAlpha(Default(slot, dark, windows).A);
        return slot switch
        {
            ThemeSlot.Menu => From(ThemeSlot.Window, c => dark ? c.Mix(Argb.White, 0.05) : c.Mix(Argb.White, 0.4)),
            ThemeSlot.FieldFocus => From(ThemeSlot.Window, c => dark ? c.Mix(Argb.Black, 0.12) : c.Mix(Argb.White, 0.85)),
            ThemeSlot.TextMuted => p.IsOwn(ThemeSlot.Text) || p.IsOwn(ThemeSlot.Window) ? p[ThemeSlot.Text].Over(p[ThemeSlot.Window]).Mix(p[ThemeSlot.Window], 0.36) : null,
            ThemeSlot.AccentText => From(ThemeSlot.Accent, c => c), // własny motyw wygląda tak, jak go ułożono
            ThemeSlot.OnAccent => From(ThemeSlot.Accent, c => c.TextOn()),
            ThemeSlot.Selection or ThemeSlot.Drop => From(ThemeSlot.Accent, SameAlpha),
            ThemeSlot.SyncCopy or ThemeSlot.CompareRight or ThemeSlot.GraphData => From(ThemeSlot.AccentText, c => c) ?? From(ThemeSlot.Accent, c => c),
            ThemeSlot.ButtonHover => From(ThemeSlot.Button, c => c.A == 255 ? c.Mix(p[ThemeSlot.Text].WithAlpha(255), 0.08) : c.Fade(1.4)),
            _ => null,
        };
    }

    /// <summary>Kolory wybranego motywu. Nieznany motyw (z nowszej wersji, usunięty) i zepsute wpisy: wartości domyślne.</summary>
    public static ThemePalette Palette(AppConfig? config, bool dark) => Palette(Find(config, config?.ColorTheme), dark);

    /// <param name="style">Kolory z pliku style.css: mają pierwszeństwo przed kolorami motywu.</param>
    /// <param name="background">Co jest w tle okna: nad obrazkiem i wzorem panele przepuszczają je choć trochę. Null = tło z motywu.</param>
    public static ThemePalette Palette(ColorTheme? theme, bool dark, UserStyle? style = null, WindowBackground? background = null) =>
        Palette(theme, dark, OperatingSystem.IsWindows(), style, background);

    internal static ThemePalette Palette(ColorTheme? theme, bool dark, bool windows, UserStyle? style = null, WindowBackground? background = null)
    {
        var own = new Dictionary<ThemeSlot, Argb>();
        if (theme != null)
            foreach (var (name, text) in theme.Colors(dark))
                if (Enum.TryParse<ThemeSlot>(name, out var slot) && Enum.IsDefined(slot) && Argb.TryParse(text, out var color))
                    own[slot] = color;
        if (style != null)
            foreach (var (slot, color) in style.Colors(dark)) own[slot] = color;
        foreach (var slot in own.Keys.Where(Opaque).ToList()) own[slot] = own[slot].WithAlpha(255);
        background ??= WindowBackground.Of(theme);
        byte most = background.HasPicture ? BackgroundPicture.CardAlpha : background.Pattern != WindowPattern.None ? WindowPatterns.CardAlpha : (byte)255;
        if (own.TryGetValue(ThemeSlot.Card, out var card)) own[ThemeSlot.Card] = card.WithAlpha(Math.Min(card.A, most));
        return new ThemePalette(dark, own, windows);
    }

    /// <summary>Tło okna i menu nie może być przezroczyste: pod spodem nie ma nic, z czym można by je zmieszać.</summary>
    public static bool Opaque(ThemeSlot slot) => slot is ThemeSlot.Window or ThemeSlot.Menu;

    /// <summary>Gotowe motywy i własne użytkownika; pierwszy jest domyślny (pusty identyfikator).</summary>
    public static List<ColorTheme> All(AppConfig config) => BuiltInThemes.All.Concat(Own(config)).ToList();

    /// <summary>Własne motywy: z katalogu motywów i te, których nie udało się tam przenieść z ustawień.</summary>
    public static IEnumerable<ColorTheme> Own(AppConfig config) => config.ColorThemes.Concat(ThemeStore.All());

    public static ColorTheme? Find(AppConfig? config, string? id) =>
        string.IsNullOrEmpty(id) ? null
        : BuiltInThemes.All.FirstOrDefault(t => t.Id == id) ?? config?.ColorThemes.FirstOrDefault(t => t.Id == id) ?? ThemeStore.Find(id);

    public static bool IsBuiltIn(string? id) => BuiltInThemes.All.Any(t => t.Id == (id ?? ""));

    /// <summary>Nazwa do pokazania (gotowe motywy mają tłumaczenie, własne to, co wpisał użytkownik).</summary>
    public static string NameOf(ColorTheme theme) => BuiltInThemes.NameOf(theme.Id) ?? (theme.Name.Trim().Length > 0 ? theme.Name : L.T("Mój motyw"));

    // ---------------------------------------------------------------- opisy w oknie „Kolory programu”

    /// <summary>
    /// Grupy w kolejności pokazywania. W Windows ikony plików daje system, a cel upuszczania ma kolor zaznaczenia -
    /// tych kolorów tam nie ma, więc lista ich nie pokazuje.
    /// </summary>
    public static List<(string Title, List<ThemeSlot> Slots)> Groups() => Groups(OperatingSystem.IsWindows());

    internal static List<(string Title, List<ThemeSlot> Slots)> Groups(bool windows)
    {
        var groups = new List<(string, List<ThemeSlot>)>
        {
            (L.T("Okno"), new() { ThemeSlot.Window, ThemeSlot.Card, ThemeSlot.Menu, ThemeSlot.Stroke, ThemeSlot.Text, ThemeSlot.TextMuted }),
            (L.T("Wyróżnienia"), new() { ThemeSlot.Accent, ThemeSlot.AccentText, ThemeSlot.OnAccent, ThemeSlot.Selection, ThemeSlot.Hover, ThemeSlot.Drop }),
            (L.T("Przyciski i pola"), new() { ThemeSlot.Button, ThemeSlot.ButtonHover, ThemeSlot.ButtonBorder, ThemeSlot.Field, ThemeSlot.FieldFocus, ThemeSlot.FieldBorder }),
            (L.T("Ikony plików"), new() { ThemeSlot.Folder, ThemeSlot.File, ThemeSlot.Document, ThemeSlot.Image, ThemeSlot.Media, ThemeSlot.Archive, ThemeSlot.CodeFile, ThemeSlot.Program }),
            (L.T("Stany i komunikaty"), new() { ThemeSlot.Ok, ThemeSlot.Connected, ThemeSlot.Warning, ThemeSlot.Alert, ThemeSlot.Held, ThemeSlot.Error, ThemeSlot.Prompt, ThemeSlot.AdminBar }),
            (L.T("Synchronizacja i porównanie"), new() { ThemeSlot.SyncCopy, ThemeSlot.SyncUpdate, ThemeSlot.SyncDelete, ThemeSlot.CompareLeft, ThemeSlot.CompareRight, ThemeSlot.CompareDifferent, ThemeSlot.GroupRun }),
            (L.T("Wykresy i raporty"), new() { ThemeSlot.GraphData, ThemeSlot.GraphFiles, ThemeSlot.GraphBack, ThemeSlot.GraphGrid, ThemeSlot.CodeBlock }),
        };
        if (windows)
            foreach (var (_, slots) in groups)
                slots.RemoveAll(s => s is ThemeSlot.Drop or ThemeSlot.Document or ThemeSlot.Image or ThemeSlot.Media or ThemeSlot.Archive or ThemeSlot.CodeFile or ThemeSlot.Program);
        return groups;
    }

    public static string Label(ThemeSlot slot) => slot switch
    {
        ThemeSlot.Window => L.T("Tło okna"),
        ThemeSlot.Card => L.T("Tło paneli i kart"),
        ThemeSlot.Menu => L.T("Tło menu i list rozwijanych"),
        ThemeSlot.Stroke => L.T("Ramki i linie"),
        ThemeSlot.Hover => L.T("Wiersz pod kursorem"),
        ThemeSlot.Text => L.T("Tekst"),
        ThemeSlot.TextMuted => L.T("Tekst pomocniczy"),
        ThemeSlot.Accent => L.T("Kolor główny"),
        ThemeSlot.AccentText => L.T("Napisy i ikony w kolorze głównym"),
        ThemeSlot.OnAccent => L.T("Tekst na kolorze głównym"),
        ThemeSlot.Selection => L.T("Zaznaczenie na listach"),
        ThemeSlot.Drop => L.T("Miejsce upuszczenia i włączony przycisk"),
        ThemeSlot.Button => L.T("Przycisk"),
        ThemeSlot.ButtonHover => L.T("Przycisk pod kursorem"),
        ThemeSlot.ButtonBorder => L.T("Ramka przycisku"),
        ThemeSlot.Field => L.T("Pole tekstowe i lista"),
        ThemeSlot.FieldFocus => L.T("Pole tekstowe podczas pisania"),
        ThemeSlot.FieldBorder => L.T("Ramka pola"),
        ThemeSlot.Folder => L.T("Folder"),
        ThemeSlot.File => L.T("Zwykły plik"),
        ThemeSlot.Document => L.T("Dokument"),
        ThemeSlot.Image => L.T("Obraz"),
        ThemeSlot.Media => L.T("Muzyka i wideo"),
        ThemeSlot.Archive => L.T("Archiwum"),
        ThemeSlot.CodeFile => L.T("Tekst i kod"),
        ThemeSlot.Program => L.T("Program"),
        ThemeSlot.Ok => L.T("Udane"),
        ThemeSlot.Connected => L.T("Połączone, działa"),
        ThemeSlot.Warning => L.T("Ostrzeżenie"),
        ThemeSlot.Alert => L.T("Wymaga uwagi"),
        ThemeSlot.Held => L.T("Wstrzymane"),
        ThemeSlot.Error => L.T("Błąd"),
        ThemeSlot.Prompt => L.T("Ważne pytanie u góry okna"),
        ThemeSlot.AdminBar => OperatingSystem.IsWindows() ? L.T("Przycisk „Usuń trwale”") : L.T("Pasek okna administratora i „Usuń trwale”"),
        ThemeSlot.SyncCopy => L.T("Kopiowane"),
        ThemeSlot.SyncUpdate => L.T("Aktualizowane"),
        ThemeSlot.SyncDelete => L.T("Usuwane"),
        ThemeSlot.CompareLeft => L.T("Tylko po lewej"),
        ThemeSlot.CompareRight => L.T("Tylko po prawej"),
        ThemeSlot.CompareDifferent => L.T("Różne po obu stronach"),
        ThemeSlot.GroupRun => L.T("Uruchomienie całej grupy"),
        ThemeSlot.GraphData => L.T("Wykres danych"),
        ThemeSlot.GraphFiles => L.T("Wykres liczby plików"),
        ThemeSlot.GraphBack => L.T("Tło wykresu i paska"),
        ThemeSlot.GraphGrid => L.T("Linie wykresu"),
        ThemeSlot.CodeBlock => L.T("Tło kodu w raporcie"),
        _ => slot.ToString(),
    };
}
