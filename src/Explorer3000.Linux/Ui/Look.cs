using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Kolory i ikony. Wygląd jak w wersji Windows (WPF-UI): karty, ramki i podświetlenia to warstwy tych samych
/// barw co w WPF-UI, a każdy kolor pochodzi z motywu (<see cref="ThemeSlot"/>, <see cref="ApplyTheme"/>), ikony z tej samej czcionki
/// Fluent System Icons (<see cref="Symbol"/>).
/// </summary>
public static class Look
{
    // Jeden pędzel na kolor motywu: okna trzymają pędzle, a zmiana motywu podmienia w nich sam kolor.
    static readonly Dictionary<ThemeSlot, SolidColorBrush> Slots = Enum.GetValues<ThemeSlot>()
        .ToDictionary(s => s, s => new SolidColorBrush(ToColor(ThemeColors.Default(s, dark: true))));

    /// <summary>Pędzel koloru z motywu; sam się zmienia razem z motywem.</summary>
    public static SolidColorBrush Of(ThemeSlot slot) => Slots[slot];

    public static Color ToColor(Argb c) => Color.FromArgb(c.A, c.R, c.G, c.B);
    public static Argb ToArgb(Color c) => new(c.A, c.R, c.G, c.B);

    /// <summary>Kolor główny jako tło: przyciski, paski, zaznaczona zakładka.</summary>
    public static readonly IBrush Accent = Of(ThemeSlot.Accent);
    /// <summary>Kolor główny jako napis, ikona albo cienka ramka: jaśniejszy, bo na tle panelu musi dać się przeczytać.</summary>
    public static readonly IBrush AccentText = Of(ThemeSlot.AccentText);
    /// <summary>Napis na tle w kolorze głównym (aktywna zakładka, etykieta przeciągania).</summary>
    public static readonly IBrush OnAccent = Of(ThemeSlot.OnAccent);
    /// <summary>Miejsce upuszczenia i włączony przycisk.</summary>
    public static readonly IBrush AccentSoft = Of(ThemeSlot.Drop);
    /// <summary>Zwykły kolor tekstu bieżącego motywu (tam, gdzie trzeba go podać wprost, np. z konwertera).</summary>
    public static readonly IBrush TextColor = Of(ThemeSlot.Text);
    /// <summary>Tło karty (panel, pasek boczny): WPF-UI CardBackgroundFillColorDefault.</summary>
    public static readonly IBrush Card = Of(ThemeSlot.Card);
    /// <summary>Ramka karty i separatory: WPF-UI CardStrokeColorDefault.</summary>
    public static readonly IBrush Stroke = Of(ThemeSlot.Stroke);
    public static readonly IBrush Hover = Of(ThemeSlot.Hover);
    /// <summary>Tło tego, co leży nad oknem (paleta poleceń): nieprzezroczyste jak w menu.</summary>
    public static readonly IBrush MenuBack = Of(ThemeSlot.Menu);
    public static readonly IBrush Muted = Of(ThemeSlot.TextMuted);
    public static readonly IBrush Ok = Of(ThemeSlot.Ok);
    public static readonly IBrush Connected = Of(ThemeSlot.Connected);
    public static readonly IBrush Warning = Of(ThemeSlot.Warning);
    public static readonly IBrush Alert = Of(ThemeSlot.Alert);
    /// <summary>Wynik „wstrzymano (zabezpieczenie)” w historii i panelu synchronizacji - inny niż błąd.</summary>
    public static readonly IBrush Held = Of(ThemeSlot.Held);
    public static readonly IBrush Error = Of(ThemeSlot.Error);
    public static readonly IBrush Prompt = Of(ThemeSlot.Prompt);
    public static readonly IBrush AdminBar = Of(ThemeSlot.AdminBar);
    public static readonly IBrush SyncCopy = Of(ThemeSlot.SyncCopy), SyncUpdate = Of(ThemeSlot.SyncUpdate), SyncDelete = Of(ThemeSlot.SyncDelete);
    public static readonly IBrush CompareLeft = Of(ThemeSlot.CompareLeft), CompareRight = Of(ThemeSlot.CompareRight), CompareDifferent = Of(ThemeSlot.CompareDifferent);
    public static readonly IBrush GroupRun = Of(ThemeSlot.GroupRun);
    public static readonly ISolidColorBrush GraphData = Of(ThemeSlot.GraphData), GraphFiles = Of(ThemeSlot.GraphFiles);
    public static readonly IBrush GraphBack = Of(ThemeSlot.GraphBack), GraphGrid = Of(ThemeSlot.GraphGrid), CodeBlock = Of(ThemeSlot.CodeBlock);

    // Napisy na pełnym tle stanu: biały albo czarny, zależnie od tła (nie są osobnym kolorem motywu).
    static readonly SolidColorBrush OnAlertBrush = new(Colors.White), OnPromptBrush = new(Colors.White), OnAdminBarBrush = new(Colors.White);
    public static readonly IBrush OnAlert = OnAlertBrush, OnPrompt = OnPromptBrush, OnAdminBar = OnAdminBarBrush;

    /// <summary>Poświata ważnego pytania u góry okna.</summary>
    public static Color PromptGlow => new(0xB3, Of(ThemeSlot.Prompt).Color.R, Of(ThemeSlot.Prompt).Color.G, Of(ThemeSlot.Prompt).Color.B);

    /// <summary>Kolory, które są teraz na ekranie.</summary>
    public static ThemePalette Palette { get; private set; } = ThemeColors.Palette(null, dark: true, style: null);

    /// <summary>Kolory się zmieniły: dla tego, co nie jest pędzlem i trzeba je narysować od nowa.</summary>
    public static event Action? Changed;

    /// <summary>Podmienia kolory we wszystkich otwartych oknach.</summary>
    public static void ApplyTheme(ThemePalette palette)
    {
        Palette = palette;
        foreach (var (slot, brush) in Slots) brush.Color = ToColor(palette[slot]);
        OnAlertBrush.Color = ToColor(palette[ThemeSlot.Alert].TextOn());
        OnPromptBrush.Color = ToColor(palette[ThemeSlot.Prompt].TextOn());
        OnAdminBarBrush.Color = ToColor(palette[ThemeSlot.AdminBar].TextOn());
        Changed?.Invoke();
    }

    /// <summary>
    /// Karta jak panele głównego okna (tło <see cref="Card"/>, ramka, zaokrąglenie 8): lista w oknie odcina się od tła.
    /// Lista w środku dostaje przezroczyste tło i bez własnej ramki.
    /// </summary>
    public static Border Framed(Control child, Thickness? padding = null)
    {
        if (child is TemplatedControl t)
        {
            t.Background = Brushes.Transparent;
            t.BorderThickness = new Thickness(0);
        }
        return new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1.5),
            Background = Card,
            BorderBrush = Stroke,
            Padding = padding ?? new Thickness(4),
            Child = child,
        };
    }

    /// <summary>Czcionka ikon wersji Windows (Fluent UI System Icons, MIT).</summary>
    public static readonly FontFamily SymbolFont = new("avares://explorer3000/Assets/Fonts#FluentSystemIcons-Regular");

    /// <summary>Kody symboli jak w WPF-UI <c>SymbolRegular</c> (te same nazwy z sufiksem rozmiaru).</summary>
    public static class Sym
    {
        public const char Share = '', FolderPeople = ''; // Share24, FolderPeople24 (udostępnianie)
        public const char ChevronLeft = ''; // ChevronLeft16 (para do ChevronRight)
        public const char Storage = '', UsbStick = '', MapDrive = ''; // dyski w pasku bocznym
        public const char Disc = '\uF0BA'; // Cd16 (otwarty obraz dysku)
        public const char Comment = '\uF2FE', Tag = '\uEC70'; // Comment16, Tag16 (komentarz i etykiety pliku)
        public const char ArrowRight = '', ArrowLeft ='', ArrowUp = '', Home = '', Refresh = '', Shield = '',
            Search = '', Navigation = '', Star = '', Settings = '', Sort = '', Pin = '',
            PinOff = '', Eye = '', Swap = '', DataPie = '', Add = '', ChevronDown = '',
            ChevronRight = '', History = '', CalendarClock = '', Folder = '', FolderOpen = '',
            Clock = '', ExpandAll = '', CollapseAll = '', FolderAdd = '', Document = '',
            Server = '', Lock = '', Desktop = '', Cloud = '', CloudOff = '', Globe = '',
            PlugDisconnected = '', FolderGlobe = '', Box = '', Cube = '', Console = '',
            HardDrive = '', Dismiss = '', Play = '', Sync = '', Grid = '', List = '', Columns = '';
    }

    /// <summary>Ikona z czcionki symboli (jak <c>SymbolIcon</c> w WPF-UI). Bez <paramref name="fill"/> - kolor tekstu z motywu.</summary>
    public static TextBlock Symbol(char symbol, double size = 16, IBrush? fill = null)
    {
        var t = new TextBlock
        {
            Text = symbol.ToString(),
            FontFamily = SymbolFont,
            FontSize = size,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        if (fill != null) t.Foreground = fill;
        return t;
    }

    /// <summary>Ikona i tekst obok siebie (przycisk sortowania, widoku).</summary>
    public static StackPanel SymbolWithText(char symbol, string? text, bool chevron, double size = 16)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        sp.Children.Add(Symbol(symbol, size));
        if (text != null) sp.Children.Add(new TextBlock { Text = text, FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
        if (chevron) sp.Children.Add(Symbol(Sym.ChevronDown, 10));
        return sp;
    }

    public static readonly IBrush FolderBrush = Of(ThemeSlot.Folder);
    public static readonly IBrush FileBrush = Of(ThemeSlot.File);
    static readonly IBrush ImageBrush = Of(ThemeSlot.Image);
    static readonly IBrush ArchiveBrush = Of(ThemeSlot.Archive);
    static readonly IBrush CodeBrush = Of(ThemeSlot.CodeFile);
    static readonly IBrush ExecBrush = Of(ThemeSlot.Program);
    static readonly IBrush MediaBrush = Of(ThemeSlot.Media);
    static readonly IBrush DocBrush = Of(ThemeSlot.Document);

    public static readonly Geometry FolderGeo = Geometry.Parse("M1,3 C1,2.4 1.4,2 2,2 L6,2 L7.5,3.5 L14,3.5 C14.6,3.5 15,3.9 15,4.5 L15,13 C15,13.6 14.6,14 14,14 L2,14 C1.4,14 1,13.6 1,13 Z");
    public static readonly Geometry FileGeo = Geometry.Parse("M3,1 L10,1 L13,4 L13,15 L3,15 Z");
    public static readonly Geometry DriveGeo = Geometry.Parse("M1,5 L15,5 L15,11 L1,11 Z");
    public static readonly Geometry ComputerGeo = Geometry.Parse("M1,2 L15,2 L15,11 L1,11 Z M5,13 L11,13 L11,14.5 L5,14.5 Z");
    public static readonly Geometry TrashGeo = Geometry.Parse("M2,3 L14,3 L14,4.5 L2,4.5 Z M6,1 L10,1 L10,3 L6,3 Z M3.2,5.5 L12.8,5.5 L12,15 L4,15 Z");
    public static readonly Geometry HomeGeo = Geometry.Parse("M8,1 L15,7.5 L13,7.5 L13,15 L3,15 L3,7.5 L1,7.5 Z");
    public static readonly Geometry CloudGeo = Geometry.Parse("M4.5,13 C2.5,13 1,11.6 1,9.8 C1,8.2 2.2,6.9 3.8,6.7 C4.3,4.6 6,3 8.2,3 C10.4,3 12.2,4.6 12.6,6.7 C14,6.9 15,8.1 15,9.6 C15,11.5 13.6,13 11.7,13 Z");
    public static readonly Geometry EjectGeo = Geometry.Parse("M8,2 L15,9.5 L1,9.5 Z M1,11.5 L15,11.5 L15,14 L1,14 Z");
    public static readonly Geometry PinGeo = Geometry.Parse("M5,1 L11,1 L10,6 L12.5,8.5 L8.6,8.5 L8,15 L7.4,8.5 L3.5,8.5 L6,6 Z");

    static readonly HashSet<string> Images = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".svg", ".ico", ".tif", ".tiff", ".heic", ".raw" };
    static HashSet<string> Archives => Explorer3000.Services.FileKinds.Archives;
    static readonly HashSet<string> Code = new(StringComparer.OrdinalIgnoreCase) { ".cs", ".py", ".js", ".ts", ".json", ".xml", ".yml", ".yaml", ".sh", ".ps1", ".c", ".h", ".cpp", ".rs", ".go", ".java", ".html", ".css", ".md", ".txt", ".log", ".conf", ".ini", ".toml", ".kql", ".sql" };
    static readonly HashSet<string> Exec = new(StringComparer.OrdinalIgnoreCase) { ".exe", ".dll", ".msi", ".bat", ".cmd", ".bin", ".run", ".elf", ".so", ".jar" };
    static readonly HashSet<string> Media = new(StringComparer.OrdinalIgnoreCase) { ".mp3", ".flac", ".ogg", ".wav", ".m4a", ".mp4", ".mkv", ".avi", ".mov", ".webm" };
    static readonly HashSet<string> Docs = new(StringComparer.OrdinalIgnoreCase) { ".pdf", ".doc", ".docx", ".odt", ".xls", ".xlsx", ".ods", ".ppt", ".pptx", ".odp", ".rtf", ".epub" };

    public static IBrush BrushFor(FileItem? item)
    {
        if (item == null) return FileBrush;
        if (item.IsDrive) return Muted;
        if (item.IsDirectory) return FolderBrush;
        var ext = Path.GetExtension(item.Name);
        if (Images.Contains(ext)) return ImageBrush;
        if (Archives.Contains(ext)) return ArchiveBrush;
        if (Exec.Contains(ext)) return ExecBrush;
        if (Media.Contains(ext)) return MediaBrush;
        if (Docs.Contains(ext)) return DocBrush;
        if (Code.Contains(ext)) return CodeBrush;
        return FileBrush;
    }

    /// <summary>Ikona dysku w pasku bocznym i w „Ten komputer”: system, dysk wewnętrzny, wymienny, obraz dysku, sieciowy, chmura.</summary>
    public static Control DriveIcon(bool system, bool removable, bool network = false, bool cloud = false, double size = 16, bool image = false) =>
        Symbol(image ? Sym.Disc : cloud ? Sym.Cloud : network ? Sym.MapDrive : removable ? Sym.UsbStick : system ? Sym.Storage : Sym.HardDrive, size);

    public static Geometry GeometryFor(FileItem? item) =>
        item == null ? FileGeo : item.IsDrive ? DriveGeo : item.IsDirectory ? FolderGeo : FileGeo;

    /// <summary>
    /// Ikona dla kształtu. Komputer, dysk, dom, chmura i pinezka - symbole Fluent jak w wersji Windows (tam w pasku
    /// bocznym są ikony systemu, tu najbliższe im symbole); folder i plik zostają wypełnionymi kształtami w kolorze typu.
    /// </summary>
    public static Control Icon(Geometry geometry, IBrush fill, double size = 16)
    {
        char? symbol = ReferenceEquals(geometry, ComputerGeo) ? Sym.Desktop
            : ReferenceEquals(geometry, DriveGeo) ? Sym.HardDrive
            : ReferenceEquals(geometry, HomeGeo) ? Sym.Home
            : ReferenceEquals(geometry, CloudGeo) ? Sym.Cloud
            : ReferenceEquals(geometry, PinGeo) ? Sym.Pin
            : null;
        if (symbol is char s) return Symbol(s, size, ReferenceEquals(fill, Muted) ? null : fill);
        return Shape(geometry, fill, size);
    }

    static Control Shape(Geometry geometry, IBrush fill, double size) => new Avalonia.Controls.Shapes.Path
    {
        Data = geometry,
        Fill = fill,
        Width = size,
        Height = size,
        Stretch = Stretch.Uniform,
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>
    /// Klik w element bez przycisku (wiersz, kafelek): tylko wciśnięcie i puszczenie lewego przycisku na tym samym
    /// elemencie. Samo puszczenie (np. kliknięcie, które otworzyło panel pod kursorem) niczego nie uruchamia.
    /// </summary>
    public static void OnClick(Control c, Action action)
    {
        bool pressed = false;
        c.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(c).Properties.IsLeftButtonPressed) return;
            pressed = true;
            e.Handled = true;
        };
        c.PointerExited += (_, _) => pressed = false;
        c.PointerReleased += (_, e) =>
        {
            if (!pressed) return;
            pressed = false;
            e.Handled = true;
            action();
        };
    }

    public static TextBlock Text(string text, double size = 14, bool bold = false, bool muted = false)
    {
        var t = new TextBlock
        {
            Text = text,
            FontSize = size,
            FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        // Bez ustawiania null: lokalna wartość null wyłącza dziedziczenie koloru z motywu.
        if (muted) t.Foreground = Muted;
        return t;
    }

    /// <summary>
    /// Opis zmieniający się w trakcie pracy (kopiowany plik): zawsze dwie linie, dłuższy kończy się wielokropkiem. Bez
    /// tego pasek i wykresy pod nim skakały przy każdej dłuższej ścieżce. Wyłączone: miejsce zostaje, a tekst jest cały.
    /// </summary>
    public static void TwoLines(TextBlock text, bool on)
    {
        text.MinHeight = Math.Ceiling(text.FontSize * 2.5);
        text.MaxLines = on ? 2 : 0;
        text.TextTrimming = on ? TextTrimming.CharacterEllipsis : TextTrimming.None;
    }

    public static Button Button(string text, Action onClick, string? tip = null)
    {
        var b = new Button { Content = text, Padding = new Thickness(9, 4), VerticalAlignment = VerticalAlignment.Center };
        b.Click += (_, _) => onClick();
        if (tip != null) ToolTip.SetTip(b, tip);
        return b;
    }

    public static string TypeName(FileItem item)
    {
        var ext = Path.GetExtension(item.Name).TrimStart('.');
        var type = item.IsDirectory ? L.T("Folder") : ext.Length == 0 ? L.T("Plik") : L.T($"Plik {ext.ToUpperInvariant()}");
        return (item.Attributes & FileAttributes.ReparsePoint) != 0 ? L.T($"Skrót: {type}") : type;
    }
}
