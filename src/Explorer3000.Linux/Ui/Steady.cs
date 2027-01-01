using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.VisualTree;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Stały układ. Nic w oknie nie zmienia wielkości ani miejsca dlatego, że zmieniła się treść: przyszedł wynik albo błąd,
/// urosła liczba, plik ma długą nazwę. Każda treść, która zmienia się przy otwartym oknie, przechodzi przez jedno z tych narzędzi:
/// <see cref="Line"/> i <see cref="Lines"/> (tekst), <see cref="Room"/> (liczba obok innych elementów), <see cref="Captions"/>
/// (przycisk ze zmiennym napisem), <see cref="Choice"/> (lista wyboru), <see cref="Slot"/> (coś, co pojawia się później), <see cref="Variants"/> (jedna z kilku
/// treści), <see cref="Notice"/> (komunikat). Po nich test układu poznaje, co ma podmienić.
/// </summary>
public static class Steady
{
    /// <summary>Element zmienia treść przy otwartym oknie: test układu podstawia mu najkrótszą i najdłuższą.</summary>
    public static readonly AttachedProperty<bool> LiveProperty = AvaloniaProperty.RegisterAttached<Control, bool>("Live", typeof(Steady));

    /// <summary>Wszystkie napisy, jakie przycisk albo tekst może dostać.</summary>
    public static readonly AttachedProperty<IReadOnlyList<string>?> SamplesProperty = AvaloniaProperty.RegisterAttached<Control, IReadOnlyList<string>?>("Samples", typeof(Steady));

    public static bool IsLive(Control c) => c.GetValue(LiveProperty);
    public static IReadOnlyList<string>? SamplesOf(Control c) => c.GetValue(SamplesProperty);

    /// <summary>Wysokość linii: stała, bo znak z innej czcionki (⚠, emoji) podnosił linię o parę pikseli.</summary>
    static double LineHeightOf(TextBlock t) => Math.Ceiling(t.FontSize * 1.35);

    /// <summary>
    /// Tekst w jednej linii, zajmuje ją także pusty. Za długi jest skrócony w środku (przy ścieżce widać początek i nazwę pliku),
    /// a całość pokazuje dymek. Szerokość daje rodzic: kolumna <c>*</c>, <see cref="DockPanel"/> albo <see cref="Room"/>.
    /// </summary>
    public static T Line<T>(T text) where T : TextBlock
    {
        Lines(text, 1);
        // Zdanie bez ścieżki skraca się na końcu: skrócone w środku zaczynałoby się od połowy słowa.
        void Trim() => text.TextTrimming = text.Text?.Contains('/') == true ? TextTrimming.PathSegmentEllipsis : TextTrimming.CharacterEllipsis;
        text.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBlock.TextProperty) Trim();
        };
        Trim();
        return text;
    }

    /// <summary>Tekst na stałą liczbę linii, zajmuje je także pusty. Za długi kończy się wielokropkiem, całość pokazuje dymek.</summary>
    public static T Lines<T>(T text, int lines) where T : TextBlock
    {
        text.SetValue(LiveProperty, true);
        text.TextWrapping = lines == 1 ? TextWrapping.NoWrap : TextWrapping.Wrap;
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        text.MaxLines = lines;
        WithFont(text, () => text.Height = (text.LineHeight = LineHeightOf(text)) * lines);
        return text;
    }

    /// <summary>Stała szerokość pod najdłuższy z podanych tekstów i cyfry równej szerokości: licznik, procent, czas, prędkość.</summary>
    public static T Room<T>(T text, params string[] longest) where T : TextBlock
    {
        text.SetValue(LiveProperty, true);
        text.SetValue(SamplesProperty, longest);
        SameWidthDigits(text);
        text.TextWrapping = TextWrapping.NoWrap;
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        text.MaxLines = 1;
        WithFont(text, () =>
        {
            text.Height = text.LineHeight = LineHeightOf(text);
            text.Width = longest.Max(s => WidthOf(s, text.FontFamily, text.FontSize, text.FontWeight, text.FontFeatures));
        });
        return text;
    }

    /// <summary>Cyfry równej szerokości: zmieniająca się liczba nie przesuwa tego, co stoi za nią.</summary>
    public static void SameWidthDigits(TextBlock text) => text.FontFeatures = FontFeatureCollection.Parse("tnum");

    /// <summary>Przycisk, który zmienia napis („Wstrzymaj” / „Wznów”, „Usuń (3)”): od razu szeroki na najdłuższy z nich.</summary>
    public static T Captions<T>(T button, params string[] all) where T : ContentControl
    {
        button.SetValue(LiveProperty, true);
        button.SetValue(SamplesProperty, all);
        button.HorizontalContentAlignment = HorizontalAlignment.Center;
        double least = button.MinWidth;
        WithFont(button, () =>
        {
            double text = all.Max(s => WidthOf(s, button.FontFamily, button.FontSize, button.FontWeight, null));
            button.MinWidth = Math.Max(least, text + button.Padding.Left + button.Padding.Right + button.BorderThickness.Left + button.BorderThickness.Right);
        });
        return button;
    }

    /// <summary>Miejsce na strzałkę po prawej stronie listy wyboru (motyw Fluent).</summary>
    const double ComboArrow = 32;

    /// <summary>
    /// Lista wyboru szeroka na najdłuższą pozycję, a nie na wybraną: wybór innej nie przesuwa tego, co stoi obok.
    /// Pozycja dłuższa niż <paramref name="max"/> kończy się wielokropkiem, a całość pokazuje dymek.
    /// </summary>
    public static ComboBox Choice(ComboBox box, double max = 420)
    {
        double least = box.MinWidth;
        void Fit()
        {
            if (box.IsLoaded && !double.IsNaN(box.Width)) return; // pozycje doszły przy otwartym oknie: szerokość zostaje
            double text = box.Items.Select(CaptionOf).DefaultIfEmpty("").Max(s => WidthOf(s, box.FontFamily, box.FontSize, box.FontWeight, null));
            box.Width = Math.Clamp(text + box.Padding.Left + box.Padding.Right + box.BorderThickness.Left + box.BorderThickness.Right + ComboArrow + 2, least, Math.Max(least, max));
        }
        if (box.ItemTemplate == null) box.ItemTemplate = Pieces.ShortText;
        WithFont(box, Fit);
        box.PropertyChanged += (_, e) =>
        {
            if (e.Property == ItemsControl.ItemCountProperty) Fit();
        };
        return box;
    }

    static string CaptionOf(object? item) => item switch
    {
        ContentControl { Content: string text } => text,
        ContentControl { Content: TextBlock { Text: { } text } } => text,
        _ => item?.ToString() ?? "",
    };

    /// <summary>
    /// Miejsce liczy się z czcionki, a element poza oknem ma jeszcze domyślną: wielkość tekstu, odstępy i obramowanie dostaje
    /// z motywu dopiero po dołożeniu do okna.
    /// </summary>
    static void WithFont(Control c, Action fit)
    {
        fit();
        c.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextElement.FontSizeProperty || e.Property == TextElement.FontFamilyProperty || e.Property == TextElement.FontWeightProperty
                || e.Property == TemplatedControl.PaddingProperty || e.Property == TemplatedControl.BorderThicknessProperty) fit();
        };
    }

    static double WidthOf(string text, FontFamily family, double size, FontWeight weight, FontFeatureCollection? features)
    {
        using var layout = new TextLayout(text, new Typeface(family, FontStyle.Normal, weight), size, null, fontFeatures: features);
        return Math.Ceiling(layout.WidthIncludingTrailingWhitespace);
    }

    /// <summary>
    /// Skrócony tekst zawsze pokazuje całość w dymku, w każdym oknie programu. Gdy element nad nim ma własny dymek (opis przycisku,
    /// powód wyszarzenia), jest pod spodem, a gdy ten dymek już zawiera całość, zostaje sam.
    /// </summary>
    public static void ShowCutTexts() => InputElement.PointerEnteredEvent.AddClassHandler<TextBlock>((text, _) =>
    {
        if (ToolTip.GetTip(text) is not (null or FullText)) return;
        ToolTip.SetTip(text, FullTip(text) is { } full ? new FullText(full) : null);
    });

    /// <summary>Co dodać w dymku nad tym tekstem; null = widać go całego albo mówi to już inny dymek.</summary>
    public static string? FullTip(TextBlock text)
    {
        if (!IsCut(text) || text.Text is not { Length: > 0 } full) return null;
        return text.GetVisualAncestors().OfType<Control>().Select(ToolTip.GetTip).FirstOrDefault(t => t != null) switch
        {
            null => full,
            string over => over.Contains(full, StringComparison.CurrentCulture) ? null : full + "\n\n" + over,
            _ => null,
        };
    }

    /// <summary>Tekst nie mieści się w swoim miejscu, więc widać tylko jego część.</summary>
    public static bool IsCut(TextBlock text)
    {
        var lines = text.TextLayout.TextLines;
        return lines.Any(l => l.HasCollapsed) || lines.Count > 0 && lines[^1].FirstTextSourceIndex + lines[^1].Length < (text.Text?.Length ?? 0);
    }

    sealed class FullText : SelectableTextBlock
    {
        public FullText(string? text)
        {
            Text = text;
            TextWrapping = TextWrapping.Wrap;
            MaxWidth = 700;
        }
    }
}

/// <summary>
/// Miejsce na element, który pojawia się później (przycisk po zakończeniu, podpowiedź, pasek postępu): zajęte od początku,
/// więc jego pojawienie się niczego nie przesuwa. Schowanego nie widać, nie da się go kliknąć ani wybrać klawiaturą
/// i nie zna go czytnik ekranu.
/// </summary>
public sealed class Slot : Decorator
{
    public static readonly StyledProperty<bool> ShownProperty = AvaloniaProperty.Register<Slot, bool>(nameof(Shown), true);

    static Slot() => ShownProperty.Changed.AddClassHandler<Slot>((s, _) => s.Apply());

    public Slot(Control child, bool shown = false)
    {
        Child = child;
        // Miejsce liczy się z tego, co widać: element schowany przez IsVisible nie zająłby żadnego.
        child.IsVisible = true;
        HorizontalAlignment = child.HorizontalAlignment;
        VerticalAlignment = child.VerticalAlignment;
        SetValue(Steady.LiveProperty, true);
        Shown = shown;
        Apply();
    }

    public bool Shown
    {
        get => GetValue(ShownProperty);
        set => SetValue(ShownProperty, value);
    }

    void Apply()
    {
        Opacity = Shown ? 1 : 0;
        IsHitTestVisible = Shown;
        IsEnabled = Shown;
        (ControlAutomationPeer.FromElement(this) as Peer)?.Changed();
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    sealed class Peer(Slot owner) : ControlAutomationPeer(owner)
    {
        protected override IReadOnlyList<AutomationPeer>? GetChildrenCore() => ((Slot)Owner).Shown ? base.GetChildrenCore() : null;
        public void Changed() => InvalidateChildren();
    }
}

/// <summary>
/// Jedna z kilku treści w tym samym miejscu (pola zależne od wyboru, „nic tu nie ma” albo lista): zajmuje tyle, co największa,
/// więc przełączanie nie rusza niczego pod spodem ani obok.
/// </summary>
public sealed class Variants : Panel
{
    readonly Dictionary<Control, Slot> _slots = new();

    public Variants(params Control[] variants)
    {
        SetValue(Steady.LiveProperty, true);
        foreach (var v in variants) Add(v);
        if (variants.Length > 0) Show(variants[0]);
    }

    public Control? Current { get; private set; }
    public IReadOnlyCollection<Control> All => _slots.Keys;

    public void Add(Control variant)
    {
        var slot = new Slot(variant);
        _slots.Add(variant, slot);
        Children.Add(slot);
    }

    /// <summary>Pokazuje tylko ten; null = żadnego, a miejsce zostaje.</summary>
    public void Show(Control? variant)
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
    readonly SelectableTextBlock _text = new() { TextWrapping = TextWrapping.Wrap, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
    readonly StackPanel _actions = new() { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
    readonly ScrollViewer _scroll;

    /// <param name="lines">Ile linii widać bez przewijania. Z przyciskami co najmniej 2.</param>
    public Notice(int lines = 2)
    {
        SetValue(Steady.LiveProperty, true);
        _text.LineHeight = 18;
        Height = 18 * lines + 12 + 2;
        Padding = new Thickness(10, 5);
        CornerRadius = new CornerRadius(6);
        BorderThickness = new Thickness(1);
        BorderBrush = Brushes.Transparent;
        _scroll = new ScrollViewer { Content = _text, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var row = new DockPanel();
        DockPanel.SetDock(_actions, Dock.Right);
        row.Children.Add(_actions);
        row.Children.Add(_scroll);
        Child = row;
        Clear();
    }

    public string Text => _text.Text ?? "";

    public void Clear() => Show("", null);
    public void Info(string text, params (string Label, Action Run)[] actions) => Show(text, null, actions);
    public void Ok(string text, params (string Label, Action Run)[] actions) => Show(text, Look.Ok, actions);
    public void Warn(string text, params (string Label, Action Run)[] actions) => Show(text, Look.Warning, actions);
    public void Error(string text, params (string Label, Action Run)[] actions) => Show(SystemMessages.Explain(text), Look.Error, actions);

    (string Text, IBrush? Color, (string, Action)[] Actions) _shown = ("", null, []);

    /// <summary>Zapamiętuje pokazany komunikat; wynik wołany później pokazuje go znowu, razem z przyciskami.</summary>
    public Action Remember()
    {
        var (text, color, actions) = _shown;
        return () => Show(text, color, actions);
    }

    void Show(string text, IBrush? color, params (string Label, Action Run)[] actions)
    {
        _shown = (text, color, actions);
        _text.Text = text;
        if (color == null) _text.ClearValue(TextBlock.ForegroundProperty);
        else _text.Foreground = color;
        BorderBrush = text.Length == 0 ? Brushes.Transparent : color ?? Look.Stroke;
        Background = text.Length == 0 ? null : Look.Card;
        _scroll.Offset = default;
        _actions.Children.Clear();
        foreach (var (label, run) in actions) _actions.Children.Add(Look.Button(label, run));
        _actions.IsVisible = actions.Length > 0;
    }
}

/// <summary>
/// Elementy w jednym rzędzie (ikona, nazwa, znaczniki). Gdy się nie mieszczą, skraca się tylko jeden z nich, a reszta zostaje
/// widoczna. Zwykły stos urywał długą nazwę w pół litery i zabierał znaczniki poza kolumnę.
/// </summary>
public sealed class ShrinkRow : Panel
{
    readonly Control _shrinks;

    /// <param name="shrinks">Ten z <paramref name="all"/>, który oddaje miejsce pozostałym.</param>
    public ShrinkRow(Control shrinks, params Control[] all)
    {
        _shrinks = shrinks;
        Children.AddRange(all);
    }

    protected override Size MeasureOverride(Size available)
    {
        double width = 0, height = 0;
        foreach (var c in Children.Where(c => c != _shrinks).Append(_shrinks))
        {
            c.Measure(new Size(c == _shrinks ? Math.Max(0, available.Width - width) : double.PositiveInfinity, available.Height));
            width += c.DesiredSize.Width;
            height = Math.Max(height, c.DesiredSize.Height);
        }
        return new Size(Math.Min(width, available.Width), height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        double rest = Children.Where(c => c != _shrinks).Sum(c => c.DesiredSize.Width), x = 0;
        foreach (var c in Children)
        {
            double width = c == _shrinks ? Math.Min(c.DesiredSize.Width, Math.Max(0, final.Width - rest)) : c.DesiredSize.Width;
            c.Arrange(new Rect(x, 0, width, final.Height));
            x += width;
        }
        return final;
    }
}
