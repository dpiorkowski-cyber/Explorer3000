namespace Explorer3000.Services;

/// <summary>
/// Obrazek w tle głównego okna. W ustawieniach jest tylko ścieżka pliku, układ i przyciemnienie: pliku program nie kopiuje, więc
/// nie ma go ani w eksporcie motywu, ani w kopii zapasowej. Bez pliku (przeniesiony, uszkodzony, inny komputer) okno
/// wygląda tak, jakby obrazka nie było.
/// </summary>
public static class BackgroundPicture
{
    public const int DefaultDim = 70, MaxDim = 95;

    /// <summary>Najmniejsza przezroczystość panelu, pod którą obrazek jeszcze widać, a napisy są czytelne.</summary>
    public const byte CardAlpha = 0xB3;

    /// <summary>Dłuższy bok po wczytaniu: tyle wystarcza na ekran 4K, a zdjęcie z aparatu nie zajmuje pamięci w pełnym rozmiarze.</summary>
    public const int MaxSide = 3840;

    public static readonly string[] Extensions = [".png", ".jpg", ".jpeg", ".webp", ".bmp", ".gif"];

    /// <summary>Rozmiar po wczytaniu: mniejszy od oryginału albo null, gdy obrazek mieści się w limicie.</summary>
    public static (int Width, int Height)? Shrink(int width, int height)
    {
        int side = Math.Max(width, height);
        if (side <= MaxSide || width <= 0 || height <= 0) return null;
        return (Math.Max(1, (int)((long)width * MaxSide / side)), Math.Max(1, (int)((long)height * MaxSide / side)));
    }
}
