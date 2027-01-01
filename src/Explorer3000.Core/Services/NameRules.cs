using System.Text;

namespace Explorer3000.Services;

/// <summary>
/// Dlaczego wpisanej nazwy nie da się przyjąć: zdanie, które stoi pod polem już w trakcie pisania. Null = nazwa jest dobra.
/// </summary>
public static class NameRules
{
    public static string? Any(string name) => name.Trim().Length == 0 ? L.T("Wpisz nazwę.") : null;

    /// <summary>Plik albo folder. <paramref name="taken"/>: czy coś o tej nazwie już tam jest.</summary>
    public static string? File(string name, Func<string, bool>? taken = null)
    {
        if (Any(name) is { } empty) return empty;
        if (Renamer.Validate(name) is { } why) return L.F("Nie można użyć tej nazwy: {0}.", why);
        if (Encoding.UTF8.GetByteCount(name) > 255) return L.T("Ta nazwa jest za długa. Skróć ją.");
        return taken?.Invoke(name) == true ? L.F("„{0}” już tu jest. Wpisz inną nazwę.", name) : null;
    }

    /// <summary>Grupa na liście (ulubione, przypięte, synchronizacje): ukośnik oddziela podgrupy, więc w nazwie go nie ma.</summary>
    public static string? Group(string name, Func<string, bool>? taken = null)
    {
        if (Any(name) is { } empty) return empty;
        if (name.IndexOfAny(['/', '\\']) >= 0) return L.T("Nazwa grupy nie może mieć znaków / ani \\. Podgrupę zrobisz z menu grupy albo przeciągając grupę na grupę.");
        return taken?.Invoke(name) == true ? L.F("Grupa „{0}” już tu jest. Wpisz inną nazwę.", name) : null;
    }
}
