using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Kolory kontrolek Avalonii (motyw Fluent) z motywu programu. Domyślnie wyglądają jak w wersji Windows (WPF-UI 3):
/// przyciski i pola to delikatna jasna warstwa na karcie, ramka prawie niewidoczna, nagłówek tabeli bez własnego tła.
/// </summary>
/// <remarks>
/// Fluent liczy większość pędzli raz, przy pierwszym użyciu, i w działającym programie śledzi tylko zmianę koloru
/// głównego. Dlatego przy zmianie motywu powstaje drugi, niepodłączony egzemplarz Fluent z nowymi kolorami, a pędzle,
/// które wyszły w nim inne niż domyślnie, idą do zasobów programu: stamtąd kontrolki biorą je najpierw.
/// </remarks>
static class FluentColors
{
    static readonly ThemeVariant[] Variants = { ThemeVariant.Dark, ThemeVariant.Light };

    /// <summary>Nazwy pędzli i kolorów Fluent oraz ich wartości w domyślnym motywie programu.</summary>
    static Dictionary<(ThemeVariant, object), object>? _defaults;

    public static FluentTheme Create(ThemePalette dark, ThemePalette light)
    {
        var theme = new FluentTheme();
        theme.Palettes[ThemeVariant.Dark] = new ColorPaletteResources();
        theme.Palettes[ThemeVariant.Light] = new ColorPaletteResources();
        Fill(theme.Palettes[ThemeVariant.Dark], dark);
        Fill(theme.Palettes[ThemeVariant.Light], light);
        return theme;
    }

    public static void Apply(Application app, FluentTheme live, ThemePalette dark, ThemePalette light)
    {
        FluentTheme? fresh = dark.IsDefault && light.IsDefault ? null : Create(dark, light);
        if (fresh != null) _defaults ??= Read(Create(ThemeColors.Palette((Models.ColorTheme?)null, true), ThemeColors.Palette((Models.ColorTheme?)null, false)));
        foreach (var variant in Variants)
        {
            var palette = variant == ThemeVariant.Dark ? dark : light;
            var resources = new ResourceDictionary();
            if (fresh != null)
            {
                foreach (var ((v, key), old) in _defaults!)
                    if (v == variant && fresh.TryGetResource(key, variant, out var now) && Value(now) is { } value && !value.Equals(old))
                        resources[key] = value is Color ? value : now;
            }
            foreach (var (key, color) in Controls(palette)) resources[key] = new SolidColorBrush(Look.ToColor(color));
            foreach (var key in SelectionOpacities)
                if (palette.IsOwn(ThemeSlot.Selection)) resources[key] = 1.0; // przezroczystość jest już w kolorze
            resources["TextControlPlaceholderOpacity"] = 1.0; // Fluent przyciemnia podpowiedź w polu o połowę: miała kontrast 2,3
            app.Resources.ThemeDictionaries[variant] = resources;
            Fill(live.Palettes[variant], palette);
        }
    }

    static object? Value(object? resource) => resource switch
    {
        ISolidColorBrush b => (b.Color, b.Opacity),
        Color c => c,
        _ => null,
    };

    static Dictionary<(ThemeVariant, object), object> Read(FluentTheme theme)
    {
        var keys = new HashSet<object>();
        void Walk(IResourceProvider provider)
        {
            if (provider is not ResourceDictionary d) return;
            keys.UnionWith(d.Keys);
            foreach (var merged in d.MergedDictionaries) Walk(merged);
            foreach (var themed in d.ThemeDictionaries.Values) Walk(themed);
        }
        Walk((IResourceProvider)theme.Resources);
        var values = new Dictionary<(ThemeVariant, object), object>();
        foreach (var key in keys)
            foreach (var variant in Variants)
                if (theme.TryGetResource(key, variant, out var found) && Value(found) is { } value) values[(variant, key)] = value;
        return values;
    }

    /// <summary>Barwy podstawowe Fluent: tło („Alt”), tekst („Base”) i powierzchnie („Chrome”) z przezroczystościami.</summary>
    static void Fill(ColorPaletteResources p, ThemePalette c)
    {
        static Color A(Argb color, byte alpha) => Look.ToColor(color.WithAlpha(alpha));
        // Jasny jak WPF-UI: tło #F3F3F3, karty (Look.Card) wychodzą #FBFBFB. Ciemny jak w wersji Windows (#202020), bo Fluent
        // w Avalonii ma tu czystą czerń - za ostry kontrast z kartami paneli.
        var window = c[ThemeSlot.Window];
        p.RegionColor = Look.ToColor(window);
        p.AltHigh = A(window, 0xFF);
        p.AltMediumHigh = A(window, 0xCC);
        p.AltMedium = A(window, 0x99);
        p.AltMediumLow = A(window, 0x66);
        p.AltLow = A(window, 0x33);

        // Niepodmienione zostają przy wartościach Fluent (w jasnym czysta czerń zamiast #1B1B1B).
        bool ownText = c.IsOwn(ThemeSlot.Text);
        var text = ownText ? c[ThemeSlot.Text].Over(window) : c.IsDark ? Argb.White : Argb.Black;
        p.BaseHigh = A(text, 0xFF);
        p.BaseMediumHigh = A(text, 0xCC);
        p.BaseMedium = A(text, 0x99);
        p.BaseMediumLow = A(text, 0x66);
        p.BaseLow = A(text, 0x33);
        p.ListLow = A(text, 0x19);
        p.ListMedium = A(text, 0x33);

        bool ownWindow = c.IsOwn(ThemeSlot.Window);
        var menu = c[ThemeSlot.Menu];
        Argb Surface(bool own, Argb value, string dark, string light) => own ? value : Argb.Parse(c.IsDark ? dark : light);
        p.ChromeMediumLow = Look.ToColor(Surface(ownWindow || c.IsOwn(ThemeSlot.Menu), menu, "#2B2B2B", "#F2F2F2"));
        p.ChromeMedium = Look.ToColor(Surface(ownWindow, window.Mix(text, c.IsDark ? 0.02 : 0.06), "#1F1F1F", "#E6E6E6"));
        p.ChromeLow = Look.ToColor(Surface(ownWindow, window.Mix(c.IsDark ? Argb.Black : text, c.IsDark ? 0.2 : 0.02), "#171717", "#F2F2F2"));
        p.ChromeDisabledHigh = Look.ToColor(Surface(ownWindow || ownText, window.Mix(text, c.IsDark ? 0.12 : 0.2), "#333333", "#CCCCCC"));
        p.ChromeDisabledLow = Look.ToColor(Surface(ownWindow || ownText, window.Mix(text, 0.48), "#858585", "#7A7A7A"));
        p.ChromeHigh = Look.ToColor(Surface(ownWindow || ownText, window.Mix(text, c.IsDark ? 0.42 : 0.2), "#767676", "#CCCCCC"));
        p.ChromeWhite = Look.ToColor(c[ThemeSlot.OnAccent]);
        if (c.IsOwn(ThemeSlot.Error)) p.ErrorText = Look.ToColor(c[ThemeSlot.Error]);
        p.Accent = Look.ToColor(c[ThemeSlot.Accent]); // na końcu: ta zmiana odświeża kontrolki
    }

    static readonly string[] SelectionOpacities =
    {
        "DataGridRowSelectedBackgroundOpacity", "DataGridRowSelectedHoveredBackgroundOpacity",
        "DataGridRowSelectedHoveredUnfocusedBackgroundOpacity", "DataGridRowSelectedUnfocusedBackgroundOpacity",
    };

    /// <summary>Kontrolki z własnym kolorem w motywie. Wartości domyślne z motywów WPF-UI (Dark.xaml / Light.xaml).</summary>
    static IEnumerable<(string Key, Argb Color)> Controls(ThemePalette c)
    {
        Argb Shade(ThemeSlot slot, double factor, string dark, string light) => c.IsOwn(slot)
            ? c[slot].A == 255 ? c[slot].Mix(c[ThemeSlot.Text].WithAlpha(255), (factor - 1) / 5) : c[slot].Fade(factor)
            : Argb.Parse(c.IsDark ? dark : light);
        yield return ("ButtonBackground", c[ThemeSlot.Button]);
        yield return ("ButtonBackgroundPointerOver", c[ThemeSlot.ButtonHover]);
        yield return ("ButtonBackgroundPressed", Shade(ThemeSlot.Button, 0.6, "#08FFFFFF", "#4DF9F9F9"));
        yield return ("ButtonBackgroundDisabled", Shade(ThemeSlot.Button, 0.75, "#0BFFFFFF", "#4DF9F9F9"));
        yield return ("ButtonBorderBrush", c[ThemeSlot.ButtonBorder]);
        yield return ("ButtonBorderBrushPointerOver", c[ThemeSlot.ButtonBorder]);
        yield return ("ButtonBorderBrushPressed", c[ThemeSlot.ButtonBorder]);
        yield return ("TextControlBackground", c[ThemeSlot.Field]);
        yield return ("TextControlBackgroundPointerOver", Shade(ThemeSlot.Field, 1.4, "#15FFFFFF", "#80F9F9F9"));
        yield return ("TextControlBackgroundFocused", c[ThemeSlot.FieldFocus]);
        yield return ("TextControlBorderBrush", c[ThemeSlot.FieldBorder]);
        yield return ("TextControlBorderBrushPointerOver", Shade(ThemeSlot.FieldBorder, 1.3, "#18FFFFFF", "#18000000"));
        foreach (var state in new[] { "", "PointerOver", "Focused" }) yield return ("TextControlPlaceholderForeground" + state, c[ThemeSlot.TextMuted]);
        yield return ("ComboBoxPlaceHolderForeground", c[ThemeSlot.TextMuted]);
        yield return ("ComboBoxPlaceHolderForegroundFocusedPressed", c[ThemeSlot.TextMuted]);
        yield return ("ComboBoxBackground", c[ThemeSlot.Field]);
        yield return ("ComboBoxBackgroundPointerOver", Shade(ThemeSlot.Field, 1.4, "#15FFFFFF", "#80F9F9F9"));
        yield return ("ComboBoxBorderBrush", c[ThemeSlot.FieldBorder]);
        yield return ("DataGridColumnHeaderBackgroundBrush", c[ThemeSlot.Window].WithAlpha(0));
        yield return ("DataGridColumnHeaderForegroundBrush", c[ThemeSlot.Text]);
        if (!c.IsOwn(ThemeSlot.Selection)) yield break; // z koloru głównego robi je sam Fluent
        var selected = c[ThemeSlot.Selection];
        var over = selected.A == 255 ? selected.Mix(c[ThemeSlot.Text].WithAlpha(255), 0.08) : selected.Fade(1.2);
        foreach (var key in new[]
                 {
                     "SystemControlHighlightListAccentLowBrush", "SystemControlHighlightAltListAccentLowBrush", "ComboBoxItemBackgroundSelected",
                     "TreeViewItemBackgroundSelected", "ComboBoxBackgroundUnfocused", "DataGridRowSelectedBackgroundBrush", "DataGridRowSelectedUnfocusedBackgroundBrush",
                 })
            yield return (key, selected);
        foreach (var key in new[]
                 {
                     "SystemControlHighlightListAccentMediumBrush", "SystemControlHighlightAltListAccentMediumBrush", "SystemControlHighlightListAccentHighBrush",
                     "SystemControlHighlightAltListAccentHighBrush", "ComboBoxItemBackgroundSelectedPressed", "ComboBoxItemBackgroundSelectedPointerOver",
                     "TreeViewItemBackgroundSelectedPointerOver", "DataGridRowSelectedHoveredBackgroundBrush", "DataGridRowSelectedHoveredUnfocusedBackgroundBrush",
                 })
            yield return (key, over);
    }
}
