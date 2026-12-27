namespace Explorer3000.Services;

/// <summary>Która wersja zostaje, gdy element zmieniono po obu stronach.</summary>
public enum SharedSide { Here, There }

/// <summary>
/// Scalanie trzystronne ustawień wspólnych. Element to klucz („host/…”, „theme/…”) i jego wartość jako tekst.
/// „Baza” to stan z ostatniej synchronizacji tego komputera: dzięki niej widać, kto co zmienił albo usunął.
/// </summary>
public static class SharedMerge
{
    /// <param name="Shared">Nowa zawartość wspólnego pliku.</param>
    /// <param name="Base">Nowy stan bazowy tego komputera.</param>
    /// <param name="Local">Zmiany do zastosowania na tym komputerze (null = usuń).</param>
    /// <param name="Conflicts">Klucze zmienione różnie po obu stronach (także zmienione tu, a usunięte tam).</param>
    /// <param name="Waiting">Te z nich, dla których nikt nie wybrał wersji: zostają bez zmian po obu stronach.</param>
    public sealed record Result(
        Dictionary<string, string> Shared,
        Dictionary<string, string> Base,
        Dictionary<string, string?> Local,
        List<string> Conflicts,
        List<string> Waiting);

    /// <param name="baseItems">Null = brak bazy (pierwszy raz albo nie da się jej użyć): wtedy nic nie jest usuwane.</param>
    /// <param name="local">Elementy tego komputera (tylko te, które da się teraz odczytać).</param>
    /// <param name="managed">Czy ten komputer teraz zarządza kluczem; inne przechodzą bez zmian.</param>
    /// <param name="choices">Wybory użytkownika dla kluczy zmienionych po obu stronach.</param>
    public static Result Run(IReadOnlyDictionary<string, string>? baseItems, IReadOnlyDictionary<string, string> local,
        IReadOnlyDictionary<string, string> remote, Func<string, bool> managed, IReadOnlyDictionary<string, SharedSide>? choices = null)
    {
        var shared = new Dictionary<string, string>(StringComparer.Ordinal);
        var newBase = new Dictionary<string, string>(StringComparer.Ordinal);
        var apply = new Dictionary<string, string?>(StringComparer.Ordinal);
        var conflicts = new List<string>();
        var waiting = new List<string>();
        var keys = local.Keys.Concat(remote.Keys).Concat(baseItems?.Keys ?? Enumerable.Empty<string>())
            .Distinct(StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal);
        foreach (var key in keys)
        {
            var r = remote.GetValueOrDefault(key);
            var b = baseItems?.GetValueOrDefault(key);
            if (!managed(key))
            {
                // Np. zablokowana baza hostów: w pliku zostaje to, co jest, a baza pamięta poprzedni stan.
                if (r != null) shared[key] = r;
                if (b != null) newBase[key] = b;
                continue;
            }
            var l = local.GetValueOrDefault(key);
            string? result;
            // Bez bazy b jest puste: element, który ma tylko jedna strona, przechodzi na drugą.
            if (l == r) result = l;
            else if (l == b) result = r;
            else if (r == b) result = l;
            else
            {
                conflicts.Add(key);
                if (choices == null || !choices.TryGetValue(key, out var side))
                {
                    // Baza pamięta poprzedni stan, więc następna synchronizacja zapyta znowu.
                    waiting.Add(key);
                    if (r != null) shared[key] = r;
                    if (b != null) newBase[key] = b;
                    continue;
                }
                result = side == SharedSide.Here ? l : r;
            }
            if (result != null)
            {
                shared[key] = result;
                newBase[key] = result;
            }
            if (result != l) apply[key] = result;
        }
        return new Result(shared, newBase, apply, conflicts, waiting);
    }
}
