namespace Explorer3000.Services;

/// <summary>
/// Obrazek w tle głównego okna. Własny obrazek użytkownika to w ustawieniach tylko ścieżka pliku, układ i przyciemnienie:
/// pliku program nie kopiuje, więc nie ma go w kopii zapasowej. Bez pliku (przeniesiony, uszkodzony, inny komputer) okno
/// wygląda tak, jakby obrazka nie było. Obrazek z motywu (<see cref="Models.ThemePicture"/>) jest w pliku motywu.
/// </summary>
public static class BackgroundPicture
{
    public const int DefaultDim = 70, MaxDim = 95;

    /// <summary>Najmniejsza przezroczystość panelu, pod którą obrazek jeszcze widać, a napisy są czytelne.</summary>
    public const byte CardAlpha = 0xB3;

    /// <summary>Dłuższy bok po wczytaniu: tyle wystarcza na ekran 4K, a zdjęcie z aparatu nie zajmuje pamięci w pełnym rozmiarze.</summary>
    public const int MaxSide = 3840;

    /// <summary>Największy plik obrazka w motywie. Motyw bywa od kogoś obcego i jest wczytywany przy każdym starcie.</summary>
    public const int MaxFileInTheme = 8 * 1024 * 1024;

    /// <summary>Największy obrazek w motywie w pikselach: mały plik potrafi się rozpakować do gigabajtów.</summary>
    public const long MaxPixelsInTheme = 64_000_000;

    public static readonly string[] Extensions = [".png", ".jpg", ".jpeg", ".webp", ".bmp", ".gif"];

    /// <summary>Czy to początek pliku obrazka, który program umie pokazać (<see cref="Extensions"/>).</summary>
    public static bool IsPicture(ReadOnlySpan<byte> data) =>
        data.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]) || data.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) || data.StartsWith("GIF8"u8) || data.StartsWith("BM"u8)
        || data.Length > 12 && data.StartsWith("RIFF"u8) && data[8..].StartsWith("WEBP"u8);

    /// <summary>Rozmiar po wczytaniu: mniejszy od oryginału albo null, gdy obrazek mieści się w limicie.</summary>
    public static (int Width, int Height)? Shrink(int width, int height)
    {
        int side = Math.Max(width, height);
        if (side <= MaxSide || width <= 0 || height <= 0) return null;
        return (Math.Max(1, (int)((long)width * MaxSide / side)), Math.Max(1, (int)((long)height * MaxSide / side)));
    }
}
