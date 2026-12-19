using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Explorer3000.Models;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Kolory i ikony. Wygląd jak w wersji Windows (WPF-UI): karty, ramki i podświetlenia to warstwy tych samych
/// barw co w WPF-UI, przestawiane przy zmianie motywu (<see cref="ApplyTheme"/>), ikony z tej samej czcionki
/// Fluent System Icons (<see cref="Symbol"/>).
/// </summary>
public static class Look
{
    public static readonly IBrush Accent = new SolidColorBrush(Color.Parse("#12907F"));
    public static readonly IBrush AccentSoft = new SolidColorBrush(Color.Parse("#5512907F"));
    static readonly SolidColorBrush CardBrush = new(Color.Parse("#0DFFFFFF"));
    static readonly SolidColorBrush StrokeBrush = new(Color.Parse("#14FFFFFF"));
    static readonly SolidColorBrush HoverBrush = new(Color.Parse("#0FFFFFFF"));
    static readonly SolidColorBrush MutedBrush = new(Color.Parse("#9E9E9E"));
    static readonly SolidColorBrush TextBrush = new(Color.Parse("#FFFFFF"));
    /// <summary>Zwykły kolor tekstu bieżącego motywu (tam, gdzie trzeba go podać wprost, np. z konwertera).</summary>
    public static readonly IBrush TextColor = TextBrush;
    /// <summary>Tło karty (panel, pasek boczny): WPF-UI CardBackgroundFillColorDefault.</summary>
    public static readonly IBrush Card = CardBrush;
    /// <summary>Ramka karty i separatory: WPF-UI CardStrokeColorDefault.</summary>
    public static readonly IBrush Stroke = StrokeBrush;
    public static readonly IBrush Hover = HoverBrush;
    public static readonly IBrush Muted = MutedBrush;
    public static readonly IBrush Alert = new SolidColorBrush(Color.Parse("#E8590C"));
    /// <summary>Wynik „wstrzymano (zabezpieczenie)” w historii i panelu synchronizacji - inny niż błąd.</summary>
    public static readonly IBrush Held = new SolidColorBrush(Color.Parse("#B58900"));

    /// <summary>Barwy zależne od motywu (wartości z WPF-UI 3, motyw ciemny i jasny).</summary>
    public static void ApplyTheme(bool dark)
    {
        CardBrush.Color = Color.Parse(dark ? "#0DFFFFFF" : "#B3FFFFFF");
        StrokeBrush.Color = Color.Parse(dark ? "#14FFFFFF" : "#14000000");
        HoverBrush.Color = Color.Parse(dark ? "#0FFFFFFF" : "#0A000000");
        MutedBrush.Color = Color.Parse(dark ? "#9E9E9E" : "#6E6E6E");
        TextBrush.Color = Color.Parse(dark ? "#FFFFFF" : "#1B1B1B");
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

    public static readonly IBrush FolderBrush = new SolidColorBrush(Color.Parse("#E0A23A"));
    static readonly IBrush FileBrush = new SolidColorBrush(Color.Parse("#9AA3AD"));
    static readonly IBrush ImageBrush = new SolidColorBrush(Color.Parse("#9B6BD3"));
    // Jasny, pastelowo fioletowy (wcześniej pomarańczowy, prawie jak folder); jaśniejszy niż obrazy (#9B6BD3).
    static readonly IBrush ArchiveBrush = new SolidColorBrush(Color.Parse("#D2C3EE"));
    static readonly IBrush CodeBrush = new SolidColorBrush(Color.Parse("#3F8FD8"));
    static readonly IBrush ExecBrush = new SolidColorBrush(Color.Parse("#D9534F"));
    static readonly IBrush MediaBrush = new SolidColorBrush(Color.Parse("#3BAA5C"));
    static readonly IBrush DocBrush = new SolidColorBrush(Color.Parse("#2F6FB5"));

    public static readonly Geometry FolderGeo = Geometry.Parse("M1,3 C1,2.4 1.4,2 2,2 L6,2 L7.5,3.5 L14,3.5 C14.6,3.5 15,3.9 15,4.5 L15,13 C15,13.6 14.6,14 14,14 L2,14 C1.4,14 1,13.6 1,13 Z");
    public static readonly Geometry FileGeo = Geometry.Parse("M3,1 L10,1 L13,4 L13,15 L3,15 Z");
    public static readonly Geometry DriveGeo = Geometry.Parse("M1,5 L15,5 L15,11 L1,11 Z");
    public static readonly Geometry ComputerGeo = Geometry.Parse("M1,2 L15,2 L15,11 L1,11 Z M5,13 L11,13 L11,14.5 L5,14.5 Z");
    public static readonly Geometry HomeGeo = Geometry.Parse("M8,1 L15,7.5 L13,7.5 L13,15 L3,15 L3,7.5 L1,7.5 Z");
    public static readonly Geometry CloudGeo = Geometry.Parse("M4.5,13 C2.5,13 1,11.6 1,9.8 C1,8.2 2.2,6.9 3.8,6.7 C4.3,4.6 6,3 8.2,3 C10.4,3 12.2,4.6 12.6,6.7 C14,6.9 15,8.1 15,9.6 C15,11.5 13.6,13 11.7,13 Z");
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

    /// <summary>Ikona dysku w pasku bocznym i w „Ten komputer”: system, dysk wewnętrzny, wymienny, sieciowy, chmura.</summary>
    public static Control DriveIcon(bool system, bool removable, bool network = false, bool cloud = false, double size = 16) =>
        Symbol(cloud ? Sym.Cloud : network ? Sym.MapDrive : removable ? Sym.UsbStick : system ? Sym.Storage : Sym.HardDrive, size);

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

    public static Button Button(string text, Action onClick, string? tip = null)
    {
        var b = new Button { Content = text, Padding = new Thickness(9, 4), VerticalAlignment = VerticalAlignment.Center };
        b.Click += (_, _) => onClick();
        if (tip != null) ToolTip.SetTip(b, tip);
        return b;
    }

    public static string TypeName(FileItem item)
    {
        if (item.IsDirectory) return L.T("Folder");
        var ext = Path.GetExtension(item.Name).TrimStart('.');
        return ext.Length == 0 ? L.T("Plik") : L.T($"Plik {ext.ToUpperInvariant()}");
    }
}
