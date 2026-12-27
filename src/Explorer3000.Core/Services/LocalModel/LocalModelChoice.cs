namespace Explorer3000.Services;

/// <summary>Wiersz listy modeli w ustawieniach.</summary>
public sealed record LocalModelRow(string Id, bool? Loaded, bool IsIgnored)
{
    public bool CanChoose => !IsIgnored;
}

/// <summary>Lista modeli do wyboru i ostrzeżenie o wybranym. Program nigdy sam nie zmienia wyboru na inny model.</summary>
public static class LocalModelChoice
{
    /// <summary>Wczytane na górze, ignorowane na dole.</summary>
    public static IReadOnlyList<LocalModelRow> Rows(IReadOnlyList<LocalModel> models, IReadOnlyCollection<string> ignored) =>
        models.Select(m => new LocalModelRow(m.Id, m.Loaded, ignored.Contains(m.Id)))
            .OrderBy(r => r.IsIgnored).ThenByDescending(r => r.Loaded == true).ThenBy(r => r.Id, StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <param name="models">Null: serwer nie odpowiada.</param>
    /// <returns>Null: wszystko gra.</returns>
    public static string? Warning(string chosen, IReadOnlyList<LocalModel>? models)
    {
        if (models == null) return chosen.Length == 0 ? null : L.T($"Nie wiadomo, jakie modele ma serwer. Wybrany zostaje: {chosen}");
        if (models.Count == 0) return L.T("Serwer nie ma żadnego modelu do rozmowy.");
        if (chosen.Length == 0) return L.T("Wybierz model z listy.");
        if (models.FirstOrDefault(m => m.Id == chosen) is not { } model) return L.T($"Wybranego modelu „{chosen}” nie ma już na serwerze. Wybierz inny.");
        return model.Loaded == false ? L.T("Ten model nie jest teraz wczytany. Pytanie każe serwerowi go wczytać, a wtedy z karty graficznej może zniknąć model używany przez inny program.") : null;
    }
}
