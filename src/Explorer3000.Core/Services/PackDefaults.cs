using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>
/// Od czego zaczyna okno „Spakuj”: 7z, dopóki użytkownik nie ustawi w nim innego wyboru jako domyślnego.
/// Jednorazowy wybór niczego nie zapisuje. Teksty wspólne dla obu systemów.
/// </summary>
public static class PackDefaults
{
    public static Archives.PackFormat Format(AppConfig config) =>
        Enum.IsDefined((Archives.PackFormat)config.PackDefaultFormat) ? (Archives.PackFormat)config.PackDefaultFormat : Archives.PackFormat.SevenZip;

    public static PackLevel Level(AppConfig config) =>
        Enum.IsDefined((PackLevel)config.PackDefaultLevel) ? (PackLevel)config.PackDefaultLevel : PackLevel.Normal;

    public static bool Are(AppConfig config, Archives.PackFormat format, PackLevel level, bool keepLinks) =>
        format == Format(config) && level == Level(config) && keepLinks == config.PackKeepLinks;

    public static void Set(AppConfig config, Archives.PackFormat format, PackLevel level, bool keepLinks)
    {
        config.PackDefaultFormat = (int)format;
        config.PackDefaultLevel = (int)level;
        config.PackKeepLinks = keepLinks;
    }

    public static string ButtonLabel => L.T("Ustaw jako domyślne");
    public static string ButtonTip => L.T("Okno „Spakuj” będzie zaczynać od tego formatu i tej kompresji. Hasła program nie zapamiętuje.");

    /// <summary>Czy bieżący wybór zostanie na następny raz.</summary>
    /// <param name="withLinks">Okno pokazuje opcję „Dodaj też skróty”: należy do ustawień domyślnych, więc też jest wymieniona.</param>
    public static string Text(AppConfig config, Archives.PackFormat format, PackLevel level, bool keepLinks, bool withLinks)
    {
        if (Are(config, format, level, keepLinks)) return L.T("To ustawienia domyślne. Inny wybór zadziała tylko tym razem.");
        string name = Archives.Extension(Format(config))[1..], effort = PackPassword.LevelLabel(Level(config));
        return !withLinks ? L.F("Tylko tym razem. Domyślnie: {0}, „{1}”.", name, effort)
            : config.PackKeepLinks ? L.F("Tylko tym razem. Domyślnie: {0}, „{1}”, ze skrótami.", name, effort)
            : L.F("Tylko tym razem. Domyślnie: {0}, „{1}”, bez skrótów.", name, effort);
    }
}
