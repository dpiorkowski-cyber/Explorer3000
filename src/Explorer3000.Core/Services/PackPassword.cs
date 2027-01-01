namespace Explorer3000.Services;

/// <summary>
/// Hasło i stopień kompresji w oknie „Spakuj”: kiedy da się ustawić hasło i czego format nie przyjmie. Szyfruje zawsze 7-Zip, AES-256.
/// Teksty wspólne dla obu systemów.
/// </summary>
public static class PackPassword
{
    /// <summary>Tyle przyjmuje zip z AES (7-Zip odrzuca dłuższe bez wyjaśnienia).</summary>
    const int ZipMax = 99;

    /// <summary>Dlaczego tu nie da się ustawić hasła; null = da się.</summary>
    public static string? Unavailable(Archives.PackFormat format) =>
        format == Archives.PackFormat.TarGz ? L.T("Archiwum tar.gz nie może mieć hasła. Żeby je ustawić, wybierz 7z albo zip.")
        : !SevenZip.Available ? MissingText
        : !SevenZip.CanEncrypt ? TooOldText : null;

    static string MissingText => L.T("Hasło i format 7z wymagają programu 7-Zip.");

    /// <summary>Powód, dla którego żaden format nie dostanie hasła (brak albo stary 7-Zip); null = 7-Zip jest dobry.</summary>
    public static string? Missing => !SevenZip.Available ? MissingText : SevenZip.CanEncrypt ? null : TooOldText;

    public static string TooOldText => L.T("Zainstalowany 7-Zip jest za stary: hasło mogłyby przy pakowaniu podejrzeć inne programy. Potrzebna jest wersja 21 albo nowsza.");

    /// <summary>Co daje hasło w tym formacie i co trzeba wiedzieć, zanim się je ustawi.</summary>
    public static string Hint(Archives.PackFormat format) => Unavailable(format)
        ?? (format == Archives.PackFormat.Zip
            ? L.T("Bez hasła nikt nie otworzy plików, ale ich nazwy będzie widać. Nazwy ukrywa tylko 7z. Zapomnianego hasła nie da się odzyskać.")
            : L.T("Bez hasła nikt nie zobaczy nawet nazw plików. Zapomnianego hasła nie da się odzyskać."));

    /// <summary>Co poprawić w haśle; null = można pakować. Puste znaczy: bez hasła.</summary>
    public static string? Problem(Archives.PackFormat format, string password, string repeated)
    {
        if (password.Length == 0) return repeated.Length == 0 ? null : L.T("Wpisz hasło także w pierwszym polu.");
        if (password.Any(char.IsControl)) return L.T("W haśle jest niewidoczny znak, np. koniec wiersza. Wpisz je jeszcze raz.");
        if (format == Archives.PackFormat.Zip)
        {
            if (password.Any(c => c > '~')) return L.T("Hasło do zip nie może mieć polskich liter ani innych znaków spoza klawiatury angielskiej. Zmień je albo wybierz 7z.");
            if (password.Length > ZipMax) return L.T($"Hasło do zip może mieć najwyżej {ZipMax} znaków. Skróć je albo wybierz 7z.");
        }
        return password == repeated ? null : repeated.Length == 0 ? L.T("Powtórz hasło: literówki nie dałoby się potem odgadnąć.") : L.T("Hasła się różnią.");
    }

    // ---- Stopień kompresji

    /// <summary>Kolejność na liście: od najszybszego.</summary>
    public static IReadOnlyList<PackLevel> Levels => [PackLevel.Fast, PackLevel.Normal, PackLevel.Small];

    public static string LevelLabel(PackLevel level) => level switch
    {
        PackLevel.Fast => L.T("Szybko, większy plik"),
        PackLevel.Small => L.T("Mały plik, dłużej"),
        _ => L.T("Zwykła"),
    };

    /// <summary>Skutek wyboru. zip i tar.gz używają tej samej kompresji i zyskują na dłuższym liczeniu bardzo mało.</summary>
    public static string LevelHint(PackLevel level, Archives.PackFormat format) => level switch
    {
        PackLevel.Fast => L.T("Pakuje najszybciej, a plik będzie trochę większy."),
        PackLevel.Small when format == Archives.PackFormat.SevenZip => L.T("Najmniejszy plik, ale pakowanie trwa najdłużej. Zdjęcia i filmy i tak prawie nie zmaleją."),
        PackLevel.Small => L.T("Pakuje około 3 razy dłużej, a plik maleje tylko trochę. Dużo mniejszy da format 7z."),
        _ => format == Archives.PackFormat.SevenZip ? L.T("Mniejszy plik niż zip, ale pakowanie trwa wyraźnie dłużej.") : L.T("Dobre na co dzień: niewielki plik w krótkim czasie."),
    };
}
