using System.Windows.Media;

namespace Explorer3000.Services;

/// <summary>
/// Kolory motywu dla okien budowanych w kodzie (odpowiednik <c>Look</c> z wersji Linux). Kolory kontrolek WPF-UI i pędzle
/// <c>E3…Brush</c> dla XAML podmienia <see cref="ThemeService"/>.
/// </summary>
public static class Look
{
    // Jeden pędzel na kolor motywu: okna trzymają pędzle, a zmiana motywu podmienia w nich sam kolor. Dlatego nie są
    // zamrożone i nie wolno ich wkładać do zasobów aplikacji (WPF zamraża tam każdy pędzel).
    static readonly Dictionary<ThemeSlot, SolidColorBrush> Slots = Enum.GetValues<ThemeSlot>()
        .ToDictionary(s => s, s => new SolidColorBrush(ToColor(ThemeColors.Default(s, dark: true))));

    /// <summary>Pędzel koloru z motywu; sam się zmienia razem z motywem.</summary>
    public static SolidColorBrush Of(ThemeSlot slot) => Slots[slot];

    public static Color ToColor(Argb c) => Color.FromArgb(c.A, c.R, c.G, c.B);
    public static Argb ToArgb(Color c) => new(c.A, c.R, c.G, c.B);

    public static readonly Brush Accent = Of(ThemeSlot.Accent);
    /// <summary>Napis na tle w kolorze głównym (aktywna zakładka, główny przycisk okna).</summary>
    public static readonly Brush OnAccent = Of(ThemeSlot.OnAccent);
    public static readonly Brush Muted = Of(ThemeSlot.TextMuted);
    public static readonly Brush Ok = Of(ThemeSlot.Ok);
    public static readonly Brush Connected = Of(ThemeSlot.Connected);
    public static readonly Brush Warning = Of(ThemeSlot.Warning);
    public static readonly Brush Alert = Of(ThemeSlot.Alert);
    /// <summary>Wynik „wstrzymano (zabezpieczenie)” w historii i panelu synchronizacji - inny niż błąd.</summary>
    public static readonly Brush Held = Of(ThemeSlot.Held);
    public static readonly Brush Error = Of(ThemeSlot.Error);
    public static readonly Brush Prompt = Of(ThemeSlot.Prompt);
    public static readonly Brush SyncCopy = Of(ThemeSlot.SyncCopy), SyncUpdate = Of(ThemeSlot.SyncUpdate), SyncDelete = Of(ThemeSlot.SyncDelete);
    public static readonly Brush CompareLeft = Of(ThemeSlot.CompareLeft), CompareRight = Of(ThemeSlot.CompareRight), CompareDifferent = Of(ThemeSlot.CompareDifferent);
    public static readonly Brush GroupRun = Of(ThemeSlot.GroupRun);
    public static readonly SolidColorBrush GraphData = Of(ThemeSlot.GraphData), GraphFiles = Of(ThemeSlot.GraphFiles);
    public static readonly Brush GraphBack = Of(ThemeSlot.GraphBack), GraphGrid = Of(ThemeSlot.GraphGrid), CodeBlock = Of(ThemeSlot.CodeBlock);

    /// <summary>
    /// Opis zmieniający się w trakcie pracy (kopiowany plik): zawsze dwie linie, dłuższy kończy się wielokropkiem. Bez
    /// tego pasek i wykresy pod nim skakały przy każdej dłuższej ścieżce. Wyłączone: miejsce zostaje, a tekst jest cały.
    /// </summary>
    public static void TwoLines(System.Windows.Controls.TextBlock text, bool on)
    {
        text.MinHeight = Math.Ceiling(text.FontSize * text.FontFamily.LineSpacing * 2);
        text.MaxHeight = on ? text.MinHeight : double.PositiveInfinity;
        text.TextTrimming = on ? System.Windows.TextTrimming.CharacterEllipsis : System.Windows.TextTrimming.None;
    }

    static readonly SolidColorBrush OnPromptBrush = new(Colors.White), OnAlertBrush = new(Colors.White);
    /// <summary>Napis na pełnym tle stanu: biały albo ciemny, zależnie od tła (nie jest osobnym kolorem motywu).</summary>
    public static readonly Brush OnPrompt = OnPromptBrush, OnAlert = OnAlertBrush;

    /// <summary>Kolory, które są teraz na ekranie.</summary>
    public static ThemePalette Palette { get; private set; } = ThemeColors.Palette(null, dark: true, style: null);

    /// <summary>Kolory się zmieniły: dla tego, co nie jest pędzlem i trzeba je narysować od nowa.</summary>
    public static event Action? Changed;

    public static void ApplyTheme(ThemePalette palette)
    {
        Palette = palette;
        foreach (var (slot, brush) in Slots) brush.Color = ToColor(palette[slot]);
        OnPromptBrush.Color = ToColor(palette[ThemeSlot.Prompt].TextOn());
        OnAlertBrush.Color = ToColor(palette[ThemeSlot.Alert].TextOn());
        Changed?.Invoke();
    }
}
