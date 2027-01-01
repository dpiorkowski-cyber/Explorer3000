namespace Explorer3000.Services;

/// <summary>
/// Kiedy pliku ostatnio użyto i na jakiej dacie ta wiedza stoi. Jedna zasada dla raportu zajętości i Porządków: data
/// otwarcia, gdy dysk ją naprawdę zapisuje, a w innym wypadku data ostatniej zmiany.
/// </summary>
public sealed class LastUse(AccessTimeInfo access)
{
    public AccessTimeInfo Access => access;
    /// <summary>Dacie otwarcia można wierzyć: „nieotwierane”. Inaczej mówimy tylko „niezmieniane”.</summary>
    public bool ByOpening => access.Reliable;

    /// <summary>Otwarcie (gdy wiarygodne) albo zmiana, co późniejsze. Null = brak sensownej daty.</summary>
    public DateTime? Of(DiskFile f)
    {
        var used = Known(f.Modified) ? f.Modified : default;
        if (access.Reliable && Known(f.Accessed) && f.Accessed > used) used = f.Accessed;
        return used == default ? null : used;
    }

    public bool IsBefore(DiskFile f, DateTime limit) => Of(f) is { } used && used < limit;

    /// <summary>Data sprzed 1980 to brak daty (0 w systemie plików, paczki z wyzerowanym czasem).</summary>
    internal static bool Known(DateTime d) => d.Year >= 1980;

    /// <summary>Jedno zdanie dla człowieka: od czego liczony jest wiek plików.</summary>
    public string Basis => access.Reliable
        ? L.T("Wiek plików liczony jest od ostatniego otwarcia.")
        : L.T("Wiek plików liczony jest od ostatniej zmiany, bo na tym dysku nie wiadomo, kiedy je otwierano.");

    /// <summary>Dlaczego ta data i co ją zmienia, do „?” i do zapisanego raportu.</summary>
    public string Why => access.Reliable
        ? L.T("Dysk zapisuje, kiedy plik ostatnio czytano. Tę datę zmieniają też podgląd, miniatury, wyszukiwanie w treści, kopia zapasowa i antywirus, więc część dawno nieużywanych plików może tu nie trafić.")
        : L.T($"Data otwarcia: {access.Text}. Plik niezmieniany od lat mógł być niedawno oglądany albo słuchany, więc zajrzyj do listy, zanim coś usuniesz.");
}
