namespace Explorer3000.Services;

/// <summary>Zasady kopii telefonu, które da się sprawdzić bez Androida.</summary>
public static class PhoneBackupRules
{
    /// <summary>
    /// Migawki do usunięcia. <paramref name="newestFirst"/>: nazwy od najnowszej; <paramref name="savedParts"/>: części
    /// zapisane w migawce albo null, gdy jest niepełna (bez opisu). <paramref name="parts"/>: części włączone w kopii.
    /// Zostaje <paramref name="keep"/> najnowszych pełnych, bieżąca, a dla części, której żadna z nich nie ma (cofnięta
    /// zgoda, błąd eksportu), także najnowsza starsza z tą częścią - inaczej retencja skasowałaby jej ostatnią kopię.
    /// </summary>
    public static List<string> SnapshotsToDelete(IReadOnlyList<string> newestFirst, int keep, string current,
        IReadOnlyCollection<string> parts, Func<string, IReadOnlyCollection<string>?> savedParts)
    {
        var delete = new List<string>();
        var missing = new HashSet<string>(parts, StringComparer.Ordinal);
        int kept = 0;
        foreach (var name in newestFirst)
        {
            var saved = savedParts(name);
            bool stays = false;
            if (saved != null)
            {
                if (kept < keep)
                {
                    kept++;
                    stays = true;
                }
                if (missing.RemoveWhere(saved.Contains) > 0) stays = true;
            }
            if (!stays && name != current) delete.Add(name);
        }
        return delete;
    }
}
