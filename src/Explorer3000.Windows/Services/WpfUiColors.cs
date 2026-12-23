using System.Windows.Media;

namespace Explorer3000.Services;

/// <summary>
/// Kolory kontrolek WPF-UI (3.0) przeliczone z motywu programu. WPF-UI buduje pędzle kontrolek z kolorów podstawowych raz,
/// przy wczytaniu Dark.xaml albo Light.xaml, więc sama podmiana koloru podstawowego nic by nie dała: trzeba podać każdy
/// pędzel. Kontrolek, których program nie używa (NavigationView, CalendarView…), tu nie ma.
/// </summary>
static class WpfUiColors
{
    /// <summary>Kolor podstawowy z Dark.xaml / Light.xaml (albo własna nazwa): pędzle, które z niego powstają.</summary>
    const string Table = """
        ApplicationBackgroundColor: ApplicationBackgroundBrush WindowBackground
        TextOnAccentFillColorPrimary: AccentButtonForeground AccentButtonForegroundPointerOver CheckBoxCheckGlyphForeground
            ListBoxItemSelectedForegroundThemeBrush RadioButtonCheckGlyphFill ToggleButtonForegroundChecked ToggleSwitchKnobFillOn
            ToggleSwitchKnobFillOnPointerOver ToggleSwitchKnobFillOnPressed
        SystemAccentColorPrimary: AccentButtonBackground CheckBoxCheckBackgroundFillChecked ComboBoxItemPillFillBrush HyperlinkButtonForeground
            ListBoxItemSelectedBackgroundThemeBrush ListViewItemPillFillBrush ProgressBarForeground ProgressRingForegroundThemeBrush
            RadioButtonOuterEllipseCheckedStroke SliderThumbBackground TextControlFocusedBorderBrush ToggleButtonBackgroundChecked
            ToggleSwitchStrokeOn ToggleSwitchFillOn TreeViewItemSelectionIndicatorForeground
        TextFillColorPrimary: ButtonForeground ButtonForegroundPointerOver CardForeground CardForegroundPointerOver CheckBoxForeground
            ComboBoxForeground ComboBoxItemForeground ComboBoxItemForegroundSelected ContextMenuForeground ExpanderHeaderForeground WindowForeground
            ListBoxItemForeground ListViewItemForeground MessageBoxForeground RadioButtonForeground TextControlForeground ToggleButtonForeground
            ToggleSwitchContentForeground ToolTipForeground TreeViewItemForeground
        TextFillColorSecondary: ButtonForegroundPressed CardForegroundPressed ComboBoxDropDownGlyphForeground LabelForeground
            TextControlPlaceholderForeground TextControlButtonForeground ToggleButtonForegroundPressed ToggleSwitchKnobFillOff
            ToggleSwitchKnobFillOffPointerOver ToggleSwitchKnobFillOffPressed
        SystemAccentColorSecondary: AccentButtonBackgroundPointerOver CheckBoxCheckBackgroundFillCheckedPointerOver ComboBoxBorderBrushFocused
            HyperlinkButtonForegroundPointerOver RadioButtonOuterEllipseCheckedStrokePointerOver SliderThumbBackgroundPointerOver
            ToggleButtonForegroundCheckedPointerOver ToggleSwitchStrokeOnPointerOver ToggleSwitchFillOnPointerOver
        SystemAccentColorTertiary: AccentButtonBackgroundPressed HyperlinkButtonForegroundPressed ToggleButtonBackgroundCheckedPressed
        TextOnAccentFillColorSecondary: AccentButtonForegroundPressed ToggleButtonForegroundCheckedPressed
        ControlFillColorDefault: ButtonBackground ToggleButtonBackground
        ControlFillColorSecondary: ButtonBackgroundPointerOver CardBackgroundPointerOver ToggleButtonBackgroundPointerOver
        ControlFillColorTertiary: ButtonBackgroundPressed CardBackgroundPressed ToggleButtonBackgroundPressed
        ControlFillColorDisabled: ButtonBackgroundDisabled CardBackgroundDisabled ToggleButtonBackgroundDisabled
        TextFillColorDisabled: ButtonForegroundDisabled CardForegroundDisabled CheckBoxForegroundUncheckedDisabled ComboBoxForegroundDisabled
            ExpanderHeaderDisabledForeground HyperlinkButtonForegroundDisabled RadioButtonForegroundDisabled TextControlForegroundDisabled
            ToggleButtonForegroundDisabled ToggleSwitchContentForegroundDisabled ToggleSwitchKnobFillOffDisabled
        ControlStrokeColorDefault: CardBorderBrushPressed CardBorderBrushDisabled ProgressBarBorderBrush
        AcrylicBackgroundFillColorDefault: ComboBoxDropDownBackground ContextMenuBackground ScrollBarTrackFillPointerOver FlyoutBackground
            ToolTipBackground
        SurfaceStrokeColorFlyout: ContextMenuBorderBrush FlyoutBorderBrush ToolTipBorderBrush
        CardBackgroundFillColorDefault: CardBackground ExpanderHeaderBackground
        CardStrokeColorDefault: CardBorderBrush ExpanderHeaderBorderBrush ExpanderHeaderBorderPointerOverBrush ExpanderHeaderDisabledBorderBrush
            MessageBoxSeparatorBorderBrush
        CardBackgroundFillColorSecondary: CardFooterBackground ExpanderContentBackground
        ControlStrongStrokeColorDefault: CheckBoxBorderBrush ProgressBarBackground RadioButtonOuterEllipseStroke ToggleSwitchStrokeOff
            ToggleSwitchStrokeOffPointerOver
        ControlStrongStrokeColorDisabled: CheckBoxCheckBackgroundStrokeUncheckedDisabled RadioButtonOuterEllipseStrokePressed
            RadioButtonOuterEllipseStrokeDisabled ToggleSwitchStrokeOffDisabled
        SurfaceStrokeColorDefault: ComboBoxDropDownBorderBrush
        SubtleFillColorSecondary: ComboBoxItemBackgroundSelected HyperlinkButtonBackgroundPointerOver ListViewItemBackgroundPointerOver
            TreeViewItemBackgroundPointerOver TreeViewItemBackgroundSelected
        SolidBackgroundFillColorBase: MessageBoxBackground
        LayerFillColorAlt: MessageBoxTopOverlay
        ControlStrongFillColorDefault: ScrollBarButtonArrowForeground ScrollBarThumbFill SliderTrackFill SliderTrackFillPointerOver SliderTickBarFill
        SubtleFillColorTertiary: HyperlinkButtonBackgroundPressed MenuBarItemBackgroundSelected
        TextFillColorInverse:
        SystemFillColorSuccess:
        SystemFillColorCaution:
        SystemFillColorCritical:
        DividerStrokeColorDefault: SeparatorBorderBrush
        LayerFillColorDefault:
        SolidBackgroundFillColorTertiary:
        ControlFillColorInputActive: TextControlBackgroundFocused
        Field: ComboBoxBackground ComboBoxBackgroundFocused TextControlBackground
        FieldHover: ComboBoxBackgroundPointerOver TextControlBackgroundPointerOver
        FieldDisabled: ComboBoxBackgroundDisabled TextControlBackgroundDisabled
        ButtonBorder: ButtonBorderBrushPressed ButtonBorderBrushDisabled ToggleButtonBorderBrushDisabled ToggleButtonBorderBrushPressed
        FieldBorder: ComboBoxBorderBrushDisabled TextControlBorderBrushDisabled
        """;

    static readonly Dictionary<string, string[]> Keys = Read();

    static Dictionary<string, string[]> Read()
    {
        var keys = new Dictionary<string, string[]>();
        string? name = null;
        foreach (var word in Table.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            if (word.EndsWith(':')) keys[name = word[..^1]] = [];
            else keys[name!] = [.. keys[name!], word];
        return keys;
    }

    /// <summary>Kolory i pędzle do podmiany w zasobach programu.</summary>
    public static IEnumerable<(string Key, object Value)> For(ThemePalette p)
    {
        foreach (var (name, color) in Bases(p))
        {
            var value = Look.ToColor(color);
            if (name.Contains("Color"))
            {
                yield return (name, value);
                yield return (name + "Brush", new SolidColorBrush(value));
            }
            if (Keys.TryGetValue(name, out var keys))
                foreach (var key in keys) yield return (key, new SolidColorBrush(value));
        }
        // Ramki przycisków i pól są w WPF-UI gradientem z dwóch kolorów; własny kolor ramki jest jednolity.
        if (p.IsOwn(ThemeSlot.ButtonBorder)) yield return ("ControlElevationBorderBrush", new SolidColorBrush(Look.ToColor(p[ThemeSlot.ButtonBorder])));
        if (p.IsOwn(ThemeSlot.FieldBorder)) yield return ("TextControlElevationBorderBrush", new SolidColorBrush(Look.ToColor(p[ThemeSlot.FieldBorder])));
    }

    static IEnumerable<(string Name, Argb Color)> Bases(ThemePalette p)
    {
        var window = p[ThemeSlot.Window];
        var text = p[ThemeSlot.Text];
        var solid = text.Over(window);
        var edge = p.IsDark ? Argb.Black : solid;
        // Kolor kontrolki pod kursorem, wciśniętej i wyłączonej: tak jak w WPF-UI, ta sama barwa z inną przezroczystością.
        Argb Shade(ThemeSlot slot, double factor) => p[slot].A == 255 ? p[slot].Mix(solid, (factor - 1) / 5) : p[slot].Fade(factor);

        yield return ("ApplicationBackgroundColor", window);
        yield return ("SolidBackgroundFillColorBase", window);
        yield return ("SolidBackgroundFillColorSecondary", window.Mix(edge, 0.08));
        yield return ("SolidBackgroundFillColorTertiary", window.Mix(solid, 0.04));
        yield return ("SolidBackgroundFillColorQuarternary", window.Mix(solid, 0.06));

        yield return ("TextFillColorPrimary", text);
        yield return ("TextFillColorSecondary", p[ThemeSlot.TextMuted]);
        yield return ("TextFillColorTertiary", solid.WithAlpha(0x87));
        yield return ("TextFillColorDisabled", solid.WithAlpha(0x5D));
        yield return ("TextPlaceholderColor", solid.WithAlpha(0x87));
        yield return ("TextFillColorInverse", window);
        yield return ("KeyboardFocusBorderColor", solid.WithAlpha(0x87));
        yield return ("FocusStrokeColorOuter", solid);
        yield return ("ControlStrongFillColorDefault", solid.WithAlpha(0x8B));
        yield return ("ControlStrongFillColorDisabled", solid.WithAlpha(0x3F));
        yield return ("ControlStrongStrokeColorDefault", solid.WithAlpha(0x8B));
        yield return ("ControlStrongStrokeColorDisabled", solid.WithAlpha(0x28));

        yield return ("ControlFillColorDefault", p[ThemeSlot.Button]);
        yield return ("ControlFillColorSecondary", p[ThemeSlot.ButtonHover]);
        yield return ("ControlFillColorTertiary", Shade(ThemeSlot.Button, 0.55));
        yield return ("ControlFillColorDisabled", Shade(ThemeSlot.Button, 0.75));
        yield return ("Field", p[ThemeSlot.Field]);
        yield return ("FieldHover", Shade(ThemeSlot.Field, 1.4));
        yield return ("FieldDisabled", Shade(ThemeSlot.Field, 0.75));
        yield return ("ControlFillColorInputActive", p[ThemeSlot.FieldFocus]);
        yield return ("ButtonBorder", p[ThemeSlot.ButtonBorder]);
        yield return ("FieldBorder", p[ThemeSlot.FieldBorder]);

        yield return ("CardBackgroundFillColorDefault", p[ThemeSlot.Card]);
        yield return ("CardBackgroundFillColorSecondary", Shade(ThemeSlot.Card, 0.6));
        yield return ("LayerFillColorDefault", p[ThemeSlot.Card]);
        yield return ("LayerFillColorAlt", p[ThemeSlot.Card]);
        yield return ("AcrylicBackgroundFillColorDefault", p[ThemeSlot.Menu]);
        yield return ("LayerOnMicaBaseAltFillColorTertiary", p[ThemeSlot.Menu]);

        foreach (var name in new[] { "ControlStrokeColorDefault", "ControlStrokeColorSecondary", "CardStrokeColorDefault", "DividerStrokeColorDefault", "SurfaceStrokeColorDefault", "SurfaceStrokeColorFlyout" })
            yield return (name, p[ThemeSlot.Stroke]);
        yield return ("SubtleFillColorSecondary", p[ThemeSlot.Hover]);
        yield return ("SubtleFillColorTertiary", p[ThemeSlot.Hover].Fade(0.7));

        var accent = p[ThemeSlot.Accent];
        var onAccent = p[ThemeSlot.OnAccent];
        yield return ("SystemAccentColorPrimary", accent);
        yield return ("SystemAccentColorSecondary", accent.Mix(onAccent, 0.12));
        yield return ("SystemAccentColorTertiary", accent.Mix(window, 0.2));
        yield return ("TextOnAccentFillColorPrimary", onAccent);
        yield return ("TextOnAccentFillColorSecondary", onAccent.Fade(0.8));

        if (p.IsOwn(ThemeSlot.Ok)) yield return ("SystemFillColorSuccess", p[ThemeSlot.Ok]);
        if (p.IsOwn(ThemeSlot.Warning)) yield return ("SystemFillColorCaution", p[ThemeSlot.Warning]);
        if (p.IsOwn(ThemeSlot.Error)) yield return ("SystemFillColorCritical", p[ThemeSlot.Error]);
    }
}
