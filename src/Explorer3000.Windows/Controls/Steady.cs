using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Explorer3000.Services;

namespace Explorer3000.Controls;

/// <summary>
/// Stały układ, jak w Linuksie (<c>Ui/Steady.cs</c>): nic w oknie nie zmienia wielkości ani miejsca dlatego, że zmieniła się
/// treść. Każda treść, która zmienia się przy otwartym oknie, przechodzi przez jedno z tych narzędzi: <see cref="Line"/>
/// i <see cref="Lines"/> (tekst), <see cref="Room"/> (liczba obok innych elementów), <see cref="Captions"/> (przycisk ze zmiennym
/// napisem), <see cref="Choice"/> (lista wyboru), <see cref="Slot"/> (coś, co pojawia się później), <see cref="Variants"/> (jedna z kilku
/// treści), <see cref="Notice"/> (komunikat). Po nich test układu poznaje, co ma podmienić.
/// </summary>
public static class Steady
{
    /// <summary>Element zmienia treść przy otwartym oknie: test układu podstawia mu najkrótszą i najdłuższą.</summary>
    public static readonly DependencyProperty LiveProperty = DependencyProperty.RegisterAttached("Live", typeof(bool), typeof(Steady), new PropertyMetadata(false));

    /// <summary>Wszystkie napisy, jakie przycisk albo tekst może dostać.</summary>
    public static readonly DependencyProperty SamplesProperty = DependencyProperty.RegisterAttached("Samples", typeof(IReadOnlyList<string>), typeof(Steady));

    public static bool IsLive(DependencyObject c) => (bool)c.GetValue(LiveProperty);
    public static IReadOnlyList<string>? SamplesOf(DependencyObject c) => (IReadOnlyList<string>?)c.GetValue(SamplesProperty);

    /// <summary>Wysokość linii: stała, bo znak z innej czcionki (⚠, emoji) podnosił linię o parę pikseli.</summary>
    static double LineHeightOf(TextBlock t) => Math.Ceiling(t.FontSize * 1.35);

    /// <summary>
    /// Tekst w jednej linii, zajmuje ją także pusty. Za długi kończy się wielokropkiem, a całość pokazuje dymek.
    /// Szerokość daje rodzic: kolumna <c>*</c>, <see cref="DockPanel"/> albo <see cref="Room"/>.
    /// </summary>
    public static T Line<T>(T text) where T : TextBlock => Lines(text, 1);

    /// <summary>Tekst na stałą liczbę linii, zajmuje je także pusty. Za długi kończy się wielokropkiem, całość pokazuje dymek.</summary>
    public static T Lines<T>(T text, int lines) where T : TextBlock
    {
        text.SetValue(LiveProperty, true);
        text.TextWrapping = lines == 1 ? TextWrapping.NoWrap : TextWrapping.Wrap;
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        text.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        WithFont(text, () => text.Height = (text.LineHeight = LineHeightOf(text)) * lines + text.Padding.Top + text.Padding.Bottom);
        return text;
    }

    /// <summary>Stała szerokość pod najdłuższy z podanych tekstów i cyfry równej szerokości: licznik, procent, czas, prędkość.</summary>
    public static T Room<T>(T text, params string[] longest) where T : TextBlock
    {
        Lines(text, 1);
        text.SetValue(SamplesProperty, longest);
        SameWidthDigits(text);
        WithFont(text, () => text.Width = longest.Max(s => WidthOf(s, text)) + text.Padding.Left + text.Padding.Right);
        return text;
    }

    /// <summary>Cyfry równej szerokości: zmieniająca się liczba nie przesuwa tego, co stoi za nią.</summary>
    public static void SameWidthDigits(TextBlock text) => Typography.SetNumeralAlignment(text, FontNumeralAlignment.Tabular);

    /// <summary>Przycisk, który zmienia napis („Wstrzymaj” / „Wznów”, „Usuń (3)”): od razu szeroki na najdłuższy z nich.</summary>
    public static T Captions<T>(T button, params string[] all) where T : ContentControl
    {
        button.SetValue(LiveProperty, true);
        button.SetValue(SamplesProperty, all);
        button.HorizontalContentAlignment = HorizontalAlignment.Center;
        double least = button.MinWidth;
        WithFont(button, () => button.MinWidth = Math.Max(least, all.Max(s => WidthOf(s, button)) + Around(button)));
        return button;
    }

    /// <summary>Miejsce na strzałkę po prawej stronie listy wyboru.</summary>
    const double ComboArrow = 34;

    /// <summary>
    /// Lista wyboru szeroka na najdłuższą pozycję, a nie na wybraną: wybór innej nie przesuwa tego, co stoi obok.
    /// Pozycja dłuższa niż <paramref name="max"/> jest ucięta, a całość pokazuje dymek listy.
    /// </summary>
    public static ComboBox Choice(ComboBox box, double max = 420)
    {
        double least = box.MinWidth;
        void Fit()
        {
            if (box.IsLoaded && !double.IsNaN(box.Width)) return; // pozycje doszły przy otwartym oknie: szerokość zostaje
            double text = box.Items.Cast<object?>().Select(CaptionOf).DefaultIfEmpty("").Max(s => WidthOf(s, box));
            box.Width = Math.Clamp(text + Around(box) + ComboArrow, least, Math.Max(least, max));
        }
        WithFont(box, Fit);
        ((System.Collections.Specialized.INotifyCollectionChanged)box.Items).CollectionChanged += (_, _) => Fit();
        return box;
    }

    static string CaptionOf(object? item) => item switch
    {
        ContentControl { Content: string text } => text,
        ContentControl { Content: TextBlock text } => text.Text,
        _ => item?.ToString() ?? "",
    };

    static double Around(Control c) => c.Padding.Left + c.Padding.Right + c.BorderThickness.Left + c.BorderThickness.Right + 2;

    /// <summary>
    /// Miejsce liczy się z czcionki, a element poza oknem ma jeszcze domyślną: wielkość tekstu i odstępy dostaje ze stylu
    /// dopiero po dołożeniu do okna, a potem zmienia je najwyżej motyw.
    /// </summary>
    static void WithFont(FrameworkElement c, Action fit)
    {
        fit();
        c.Initialized += (_, _) => fit();
        c.Loaded += (_, _) => fit();
    }

    static double WidthOf(string text, DependencyObject font)
    {
        var typeface = new Typeface((FontFamily)font.GetValue(TextElement.FontFamilyProperty), (FontStyle)font.GetValue(TextElement.FontStyleProperty),
            (FontWeight)font.GetValue(TextElement.FontWeightProperty), (FontStretch)font.GetValue(TextElement.FontStretchProperty));
        // Równe cyfry bywają szersze od zwykłych: najszersza cyfra w miejscu każdej daje zapas.
        var formatted = new FormattedText(new string([.. text.Select(ch => char.IsAsciiDigit(ch) ? '0' : ch)]), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, (double)font.GetValue(TextElement.FontSizeProperty), Brushes.Black, 1);
        return Math.Ceiling(formatted.WidthIncludingTrailingWhitespace) + 1;
    }

    /// <summary>
    /// Skrócony tekst zawsze pokazuje całość w dymku, w każdym oknie programu. Gdy element nad nim ma własny dymek (opis
    /// przycisku, powód wyszarzenia), jest pod spodem, a gdy ten dymek już zawiera całość, zostaje sam.
    /// </summary>
    public static void ShowCutTexts() => EventManager.RegisterClassHandler(typeof(TextBlock), UIElement.MouseEnterEvent, new MouseEventHandler((sender, _) =>
    {
        var text = (TextBlock)sender;
        if (text.ToolTip is not (null or FullText)) return;
        text.ToolTip = FullTip(text) is { } full ? new FullText(full) : null;
    }));

    /// <summary>Co dodać w dymku nad tym tekstem; null = widać go całego albo mówi to już inny dymek.</summary>
    public static string? FullTip(TextBlock text)
    {
        if (!IsCut(text)) return null;
        object? over = null;
        for (DependencyObject? up = VisualTreeHelper.GetParent(text); up != null && over == null; up = VisualTreeHelper.GetParent(up)) over = (up as FrameworkElement)?.ToolTip;
        return over switch
        {
            null => text.Text,
            string tip => tip.Contains(text.Text, StringComparison.CurrentCulture) ? null : text.Text + "\n\n" + tip,
            _ => null,
        };
    }

    /// <summary>Tekst nie mieści się w swoim miejscu, więc widać tylko jego część.</summary>
    public static bool IsCut(TextBlock text)
    {
        if (text.TextTrimming == TextTrimming.None || string.IsNullOrEmpty(text.Text) || text.ActualWidth <= 0) return false;
        double width = text.ActualWidth - text.Padding.Left - text.Padding.Right;
        var all = new FormattedText(text.Text, CultureInfo.CurrentUICulture, text.FlowDirection, new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch), text.FontSize, Brushes.Black, 1);
        // Napis z własnym podziałem linii (nagłówek kolumny) jest ucięty tylko wtedy, gdy linie się nie mieszczą.
        if (text.TextWrapping == TextWrapping.NoWrap)
            return all.Width > width + 0.5 || text.Text.Contains('\n') && all.Height > text.ActualHeight - text.Padding.Top - text.Padding.Bottom + 1;
        all.MaxTextWidth = Math.Max(1, width);
        if (!double.IsNaN(text.LineHeight)) all.LineHeight = text.LineHeight;
        return all.Height > text.ActualHeight - text.Padding.Top - text.Padding.Bottom + 1;
    }

    sealed class FullText : ToolTip
    {
        public FullText(string text) => Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 700 };
    }
}

/// <summary>
/// Miejsce na element, który pojawia się później (przycisk po zakończeniu, podpowiedź, pasek postępu): zajęte od początku,
/// więc jego pojawienie się niczego nie przesuwa. Schowanego nie widać, nie da się go kliknąć ani wybrać klawiaturą
/// i nie zna go czytnik ekranu.
/// </summary>
public sealed class Slot : Decorator
{
    bool _shown;

    public Slot(FrameworkElement child, bool shown = false)
    {
        SetValue(Steady.LiveProperty, true);
        Child = child;
        HorizontalAlignment = child.HorizontalAlignment;
        VerticalAlignment = child.VerticalAlignment;
        Shown = shown;
    }

    public bool Shown
    {
        get => _shown;
        set
        {
            _shown = value;
            Child.Visibility = value ? Visibility.Visible : Visibility.Hidden; // schowane przez Collapsed nie zajmowałoby miejsca
        }
    }
}

/// <summary>
/// Jedna z kilku treści w tym samym miejscu (pola zależne od wyboru, „nic tu nie ma” albo lista): zajmuje tyle, co największa,
/// więc przełączanie nie rusza niczego pod spodem ani obok.
/// </summary>
public sealed class Variants : Grid
{
    readonly Dictionary<FrameworkElement, Slot> _slots = new();

    public Variants(params FrameworkElement[] variants)
    {
        SetValue(Steady.LiveProperty, true);
        foreach (var v in variants) Add(v);
        if (variants.Length > 0) Show(variants[0]);
    }

    public FrameworkElement? Current { get; private set; }
    public IReadOnlyCollection<FrameworkElement> All => _slots.Keys;

    public void Add(FrameworkElement variant)
    {
        var slot = new Slot(variant);
        _slots.Add(variant, slot);
        Children.Add(slot);
    }

    /// <summary>Pokazuje tylko ten; null = żadnego, a miejsce zostaje.</summary>
    public void Show(FrameworkElement? variant)
    {
        Current = variant;
        foreach (var (v, slot) in _slots) slot.Shown = ReferenceEquals(v, variant);
    }
}

/// <summary>
/// Miejsce na komunikat: wynik, ostrzeżenie albo błąd z przyciskiem, który pomaga go rozwiązać. Ma stałą wysokość, także puste.
/// Dłuższy tekst przewija się w środku i da się go zaznaczyć.
/// </summary>
public sealed class Notice : Border
{
    readonly TextBox _text = new()
    {
        IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontSize = 13, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(0),
        VerticalAlignment = VerticalAlignment.Center, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, IsTabStop = false, MinHeight = 0,
        Style = new Style(typeof(TextBox)), // bez ramki i podświetlenia pola do pisania
    };
    readonly StackPanel _actions = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };

    /// <param name="lines">Ile linii widać bez przewijania. Z przyciskami co najmniej 2.</param>
    public Notice(int lines = 2)
    {
        SetValue(Steady.LiveProperty, true);
        Height = 18 * lines + 12 + 2;
        Padding = new Thickness(10, 5, 10, 5);
        CornerRadius = new CornerRadius(6);
        BorderThickness = new Thickness(1);
        var row = new DockPanel();
        DockPanel.SetDock(_actions, Dock.Right);
        row.Children.Add(_actions);
        row.Children.Add(_text);
        Child = row;
        Clear();
    }

    public string Text => _text.Text;

    public void Clear() => Show("", null);
    public void Info(string text, params (string Label, Action Run)[] actions) => Show(text, null, actions);
    public void Ok(string text, params (string Label, Action Run)[] actions) => Show(text, Look.Ok, actions);
    public void Warn(string text, params (string Label, Action Run)[] actions) => Show(text, Look.Warning, actions);
    public void Error(string text, params (string Label, Action Run)[] actions) => Show(SystemMessages.Explain(text), Look.Error, actions);

    (string Text, Brush? Color, (string, Action)[] Actions) _shown = ("", null, []);

    /// <summary>Zapamiętuje pokazany komunikat; wynik wołany później pokazuje go znowu, razem z przyciskami.</summary>
    public Action Remember()
    {
        var (text, color, actions) = _shown;
        return () => Show(text, color, actions);
    }

    void Show(string text, Brush? color, params (string Label, Action Run)[] actions)
    {
        _shown = (text, color, actions);
        _text.Text = text;
        if (color == null) _text.SetResourceReference(Control.ForegroundProperty, "TextFillColorPrimaryBrush");
        else _text.Foreground = color;
        if (text.Length == 0)
        {
            BorderBrush = Brushes.Transparent;
            Background = null;
        }
        else
        {
            if (color == null) SetResourceReference(BorderBrushProperty, "ControlStrokeColorDefaultBrush");
            else BorderBrush = color;
            SetResourceReference(BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        }
        // Puste miejsce nie jest celem klawiatury ani czytnika ekranu.
        _text.Visibility = text.Length == 0 ? Visibility.Hidden : Visibility.Visible;
        _text.ScrollToHome();
        _actions.Children.Clear();
        foreach (var (label, run) in actions)
        {
            var button = new Button { Content = label, Margin = new Thickness(8, 0, 0, 0) };
            button.Click += (_, _) => run();
            _actions.Children.Add(button);
        }
    }
}

/// <summary>
/// Elementy w jednym rzędzie (ikona, nazwa, znaczniki). Gdy się nie mieszczą, skraca się tylko jeden z nich, a reszta zostaje
/// widoczna. Zwykły stos urywał długą nazwę w pół litery i zabierał znaczniki poza kolumnę.
/// </summary>
public sealed class ShrinkRow : Panel
{
    readonly UIElement _shrinks;

    /// <param name="shrinks">Ten z <paramref name="all"/>, który oddaje miejsce pozostałym.</param>
    public ShrinkRow(UIElement shrinks, params UIElement[] all)
    {
        _shrinks = shrinks;
        foreach (var c in all) Children.Add(c);
    }

    protected override Size MeasureOverride(Size available)
    {
        double width = 0, height = 0;
        foreach (var c in Children.Cast<UIElement>().Where(c => c != _shrinks).Append(_shrinks))
        {
            c.Measure(new Size(c == _shrinks ? Math.Max(0, available.Width - width) : double.PositiveInfinity, available.Height));
            width += c.DesiredSize.Width;
            height = Math.Max(height, c.DesiredSize.Height);
        }
        return new Size(Math.Min(width, available.Width), height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        double rest = Children.Cast<UIElement>().Where(c => c != _shrinks).Sum(c => c.DesiredSize.Width), x = 0;
        foreach (UIElement c in Children)
        {
            double width = c == _shrinks ? Math.Min(c.DesiredSize.Width, Math.Max(0, final.Width - rest)) : c.DesiredSize.Width;
            c.Arrange(new Rect(x, 0, width, final.Height));
            x += width;
        }
        return final;
    }
}
