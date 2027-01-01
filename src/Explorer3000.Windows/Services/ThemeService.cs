using System.Windows;
using System.Windows.Media;
using Explorer3000.Models;
using Microsoft.Win32;
using Wpf.Ui.Appearance;

namespace Explorer3000.Services;

/// <summary>Wygląd jasny albo ciemny i motyw kolorów w całym programie.</summary>
public static class ThemeService
{
    /// <summary>#007063 - ciemny teal.</summary>
    static readonly Color Accent = Color.FromRgb(0x00, 0x70, 0x63);

    public static string Mode { get; private set; } = "System";
    public static bool IsDark { get; private set; }

    /// <summary>Plik style.css z kolorami użytkownika; null przed <see cref="Init"/>.</summary>
    public static UserStyleFile? StyleFile { get; private set; }

    /// <summary>Zmienia się motyw albo plik style.css: okno „Kolory programu” odświeża swoją listę.</summary>
    public static event Action? ColorsChanging;

    static ColorTheme? _colors;
    static ResourceDictionary? _current;

    /// <summary>Przy starcie, w wątku okien: motyw z ustawień i style.css, który od teraz jest obserwowany.</summary>
    public static void Init(AppConfig config)
    {
        var dispatcher = Application.Current.Dispatcher;
        StyleFile = new UserStyleFile(() => dispatcher.BeginInvoke(() => ApplyColors(_colors, Background)));
        Apply(config);
    }

    /// <summary>Tryb, motyw i tło zapisane w ustawieniach.</summary>
    public static void Apply(AppConfig config)
    {
        _colors = ThemeColors.Find(config, config.ColorTheme);
        UpdateBackground(config);
        Apply(config.ThemeMode);
    }

    /// <summary>Co jest teraz w tle głównego okna. Rysuje je <see cref="Controls.BackgroundLayer"/>.</summary>
    internal static WindowBackground Background { get; private set; } = WindowBackground.Empty;

    /// <summary>Własny obrazek użytkownika, którego nie udało się wczytać: okno wygląda tak, jakby go nie wybrano.</summary>
    internal static string? UnreadablePicture { get; private set; }

    internal static void SetUnreadablePicture(AppConfig config, string? path)
    {
        if (UnreadablePicture == path) return;
        UnreadablePicture = path;
        Apply(config);
    }

    /// <summary>Zmienił się tylko układ albo przyciemnienie: kolorów nie trzeba nakładać od nowa.</summary>
    internal static void UpdateBackground(AppConfig config) => Background = WindowBackground.Of(config, ThemeColors.Find(config, config.ColorTheme), UnreadablePicture);

    public static void Apply(string mode)
    {
        Mode = mode;
        bool dark = mode == "Dark" || (mode == "System" && SystemPrefersDark());
        IsDark = dark;
        ApplicationThemeManager.Apply(dark ? ApplicationTheme.Dark : ApplicationTheme.Light, Wpf.Ui.Controls.WindowBackdropType.Mica, false);
        ApplyColors(_colors, Background);
    }

    /// <summary>
    /// Motyw kolorów w całym programie, także w otwartych oknach (null = domyślny). Nie zapisuje ustawień:
    /// okno „Kolory programu” pokazuje tak zmiany na próbę.
    /// </summary>
    public static void ApplyColors(ColorTheme? theme, WindowBackground background)
    {
        (_colors, Background) = (theme, background);
        ColorsChanging?.Invoke();
        var palette = ThemeColors.Palette(theme, IsDark, StyleFile?.Style, Background);
        // Wszystko w jednym słowniku podmienianym naraz: każda osobna zmiana w zasobach programu odświeżałaby wszystkie okna.
        var colors = new ResourceDictionary();
        var appearance = IsDark ? ApplicationTheme.Dark : ApplicationTheme.Light;
        if (palette.IsDefault) ApplicationAccentColorManager.Apply(Accent, appearance);
        else
        {
            var accent = Look.ToColor(palette[ThemeSlot.Accent]);
            ApplicationAccentColorManager.Apply(accent, accent, accent, accent);
            foreach (var (key, value) in WpfUiColors.For(palette)) colors[key] = value;
        }

        var selection = palette[ThemeSlot.Selection];
        colors["E3AccentBrush"] = Brush(palette[ThemeSlot.Accent]);
        colors["E3AccentTextBrush"] = Brush(palette[ThemeSlot.AccentText]); // napisy, ikony i ramki: sam kolor główny jest za ciemny na ciemnym tle
        colors["E3AccentSoftBrush"] = Brush(palette[ThemeSlot.Drop]);
        colors["E3OnAccentBrush"] = Brush(palette[ThemeSlot.OnAccent]);
        colors["E3SelectionBrush"] = Brush(selection);
        colors["E3SelectionInactiveBrush"] = Brush(selection.Fade(0.5));
        colors["E3HoverBrush"] = Brush(palette[ThemeSlot.Hover]);
        colors["E3FolderBrush"] = Brush(palette[ThemeSlot.Folder]);
        colors["E3FileBrush"] = Brush(palette[ThemeSlot.File]);
        colors["E3AlertBrush"] = Brush(palette[ThemeSlot.Alert]);
        colors["E3OkBrush"] = Brush(palette[ThemeSlot.Ok]);
        colors["E3WarningBrush"] = Brush(palette[ThemeSlot.Warning]);
        colors["E3ErrorBrush"] = Brush(palette[ThemeSlot.Error]);
        colors["E3GraphBackBrush"] = Brush(palette[ThemeSlot.GraphBack]);
        // Tło całego okna, pod treścią: domyślnie przezroczyste, bo tło daje system (Mica) albo WPF-UI.
        colors["E3WindowBrush"] = palette.IsOwn(ThemeSlot.Window) ? Brush(palette[ThemeSlot.Window]) : Brushes.Transparent;

        // Ostatni słownik wygrywa z wcześniejszymi (motyw WPF-UI stoi przed nim).
        var merged = Application.Current.Resources.MergedDictionaries;
        if (_current != null && merged.IndexOf(_current) is >= 0 and var at) merged[at] = colors;
        else merged.Add(colors);
        _current = colors;
        Look.ApplyTheme(palette);
    }

    static SolidColorBrush Brush(Argb c) => new(Look.ToColor(c));

    static bool SystemPrefersDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch
        {
            return false;
        }
    }
}
