using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>
/// Co ma być w tle głównego okna: własny obrazek użytkownika, tło wybranego motywu (obrazek albo wzór) albo nic.
/// Jedno miejsce z tą decyzją, wspólne dla kolorów paneli, rysowania tła i ustawień.
/// </summary>
/// <param name="Path">Plik własnego obrazka albo pusty.</param>
/// <param name="Picture">Obrazek z motywu, gdy nie ma własnego.</param>
/// <param name="Dim">Przyciemnienie obrazka w procentach.</param>
public sealed record WindowBackground(string Path, ThemePicture? Picture, WindowPattern Pattern, bool Tiled, int Dim)
{
    /// <summary>Wartości <see cref="AppConfig.BackgroundSource"/>.</summary>
    public const string FromTheme = "Theme", Off = "None";

    public static readonly WindowBackground Empty = new("", null, WindowPattern.None, false, 0);

    public bool IsOwn => Path.Length > 0;
    public bool HasPicture => IsOwn || Picture != null;

    /// <summary>Tło z motywu, bez ustawień użytkownika.</summary>
    public static WindowBackground Of(ColorTheme? theme, int? dim = null)
    {
        var picture = BuiltInThemes.PictureOf(theme);
        return new("", picture, BuiltInThemes.PatternOf(theme), picture?.Tiled ?? false, dim ?? picture?.Dim ?? 0);
    }

    /// <param name="unreadable">Własny obrazek, którego nie da się wczytać: okno wygląda tak, jakby go nie wybrano.</param>
    public static WindowBackground Of(AppConfig config, ColorTheme? theme, string? unreadable = null) =>
        config.BackgroundSource == Off ? Empty
        : UsesOwn(config) && config.BackgroundPicture != unreadable ? new(config.BackgroundPicture, null, WindowPattern.None, config.BackgroundTiled, config.BackgroundDim)
        : Of(theme, config.ThemeBackgroundDim);

    /// <summary>Wybrany jest własny obrazek (choćby nie dało się go wczytać).</summary>
    public static bool UsesOwn(AppConfig config) => config.BackgroundSource == "" && config.BackgroundPicture.Length > 0;

    public static bool HasOwn(ColorTheme? theme) => BuiltInThemes.PictureOf(theme) != null || BuiltInThemes.PatternOf(theme) != WindowPattern.None;

    /// <summary>
    /// Po wyborze innego motywu: motyw z tłem pokazuje swoje, bo po to się go wybiera. Własny obrazek zostaje w ustawieniach
    /// i wraca przy motywie, który tła nie ma.
    /// </summary>
    public static void ThemeChosen(AppConfig config, ColorTheme? theme)
    {
        config.ThemeBackgroundDim = null;
        if (HasOwn(theme)) config.BackgroundSource = config.BackgroundPicture.Length > 0 ? FromTheme : "";
        else if (config.BackgroundSource == FromTheme) config.BackgroundSource = "";
    }
}
