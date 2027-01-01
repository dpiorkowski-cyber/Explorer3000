namespace Explorer3000.Services;

/// <summary>
/// Które kolumny listy plików pokazać przy danej szerokości panelu, wspólne dla obu systemów. Najważniejsza jest nazwa:
/// kolumna, która zostawiłaby jej za mało miejsca, czeka na szerszy panel. Zależy tylko od szerokości i wyboru kolumn,
/// nigdy od plików, więc lista nie skacze.
/// </summary>
public static class ColumnFit
{
    /// <summary>Od tej szerokości data ma też godzinę, a węższy panel pokazuje sam dzień (godzina jest w dymku).</summary>
    public const double Wide = 690;

    /// <summary>Tyle miejsca zostaje nazwie: ok. 18 znaków razem z ikonką i znacznikiem gita.</summary>
    const double NameRoom = 200;
    /// <summary>„Typ” powtarza rozszerzenie i ikonkę, więc pojawia się dopiero, gdy nazwa ma dużo miejsca.</summary>
    const double NameRoomForType = 300;
    /// <summary>Rozmiar jest krótki i przydaje się zawsze: znika ostatni.</summary>
    const double NameRoomForSize = 160;

    /// <summary>Od najważniejszej. Kolumny spoza tej listy (widok analityka) nie są ukrywane.</summary>
    static readonly string[] Order = ["Size", "Modified", "Created", "Attributes", "Owner", "Type"];

    /// <param name="width">Szerokość listy bez paska przewijania.</param>
    /// <param name="wanted">Kolumny wybrane przez użytkownika.</param>
    /// <param name="widthOf">Szerokość kolumny w tym panelu.</param>
    /// <param name="taken">Kolumny, które muszą być widoczne poza nazwą, np. folder w wynikach szukania.</param>
    /// <returns>Kolumny do schowania.</returns>
    public static HashSet<string> Hidden(double width, IEnumerable<string> wanted, Func<string, double> widthOf, double taken = 0)
    {
        var hidden = new HashSet<string>();
        var chosen = wanted.ToHashSet();
        double name = width - taken;
        foreach (var key in Order)
        {
            if (!chosen.Contains(key)) continue;
            double left = name - widthOf(key);
            if (left >= key switch { "Size" => NameRoomForSize, "Type" => NameRoomForType, _ => NameRoom }) name = left;
            else hidden.Add(key);
        }
        return hidden;
    }
}
