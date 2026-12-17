using Explorer3000.Models;

namespace Explorer3000.Services.Sync;

/// <summary>
/// Zadania, które zapisują do tego samego folderu (albo jeden leży w drugim). Wtedy jedno potrafi cofać pracę
/// drugiego: lustro przenosi nadmiarowe pliki do kosza, a scalanie z innym folderem po kilku minutach je przywraca.
/// Okno zadania pokazuje to jako ostrzeżenie, niczego nie blokuje.
/// </summary>
public static class SyncOverlap
{
    /// <summary>Foldery, do których zadanie zapisuje: lustro i aktualizacja prawy, obustronna i scalanie oba.</summary>
    public static IEnumerable<string> Written(SyncMode mode, IEnumerable<SyncPair> pairs)
    {
        foreach (var p in pairs)
        {
            if (p.Right.Trim().Length > 0) yield return p.Right;
            if (mode is SyncMode.TwoWay or SyncMode.Merge && p.Left.Trim().Length > 0) yield return p.Left;
        }
    }

    /// <summary>
    /// Inne zadania z folderem zapisu wspólnym z edytowanym: (zadanie, folder edytowanego zadania). Zadanie
    /// o tym samym Id (wersja przed edycją) jest pomijane.
    /// </summary>
    public static List<(SyncJob Other, string Folder)> Find(string jobId, SyncMode mode, IEnumerable<SyncPair> pairs, IEnumerable<SyncJob> jobs)
    {
        var mine = Written(mode, pairs).Select(f => (Raw: f, Key: Key(f))).Where(f => f.Key.Length > 0).ToList();
        var found = new List<(SyncJob, string)>();
        foreach (var other in jobs)
        {
            if (other.Id == jobId) continue;
            var theirs = Written(other.Mode, other.Pairs).Select(Key).Where(k => k.Length > 0).ToList();
            var hit = mine.FirstOrDefault(m => theirs.Any(t => Overlaps(m.Key, t)));
            if (hit.Raw != null) found.Add((other, hit.Raw));
        }
        return found;
    }

    /// <summary>Tekst ostrzeżenia dla okna zadania; null = brak wspólnych folderów.</summary>
    public static string? Warning(List<(SyncJob Other, string Folder)> found)
    {
        if (found.Count == 0) return null;
        var names = string.Join(", ", found.Select(f => $"„{f.Other.Name}” ({SyncRunner.ModeTitle(f.Other.Mode)})"));
        return L.T($"Uwaga: do folderu {found[0].Folder} zapisuje też zadanie {names}. Zadania mogą cofać nawzajem swoje zmiany, np. lustro przenosi nadmiarowe pliki do kosza, a scalanie po chwili je przywraca. Zostaw jedno zadanie na ten folder albo ustaw różne foldery docelowe.");
    }

    /// <summary>Klucz porównania: ukośniki w jedną stronę, bez końcowego, bez rozróżniania wielkości liter.</summary>
    internal static string Key(string path)
    {
        var p = path.Trim().Trim('"').Replace('\\', '/').TrimEnd('/');
        return p.ToLowerInvariant();
    }

    /// <summary>Ten sam folder albo jeden w drugim.</summary>
    internal static bool Overlaps(string a, string b) =>
        a == b || a.StartsWith(b + "/", StringComparison.Ordinal) || b.StartsWith(a + "/", StringComparison.Ordinal);
}
