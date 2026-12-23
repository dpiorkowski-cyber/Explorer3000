namespace Explorer3000.Services;

/// <summary>Które elementy listy odpowiadają zapamiętanym nazwom albo ścieżkom (zaznaczenie po odświeżeniu, F2).</summary>
public static class NameMatch
{
    /// <summary>
    /// Najpierw dokładnie co do wielkości liter: na SFTP, w WSL i w archiwum „README” i „readme” to dwa różne pliki.
    /// Bez dokładnego trafienia - i tylko gdy folder nie rozróżnia wielkości (<paramref name="caseSensitive"/> = false) -
    /// bez względu na nią, bo nazwa z paska adresu bywa inna niż na dysku.
    /// </summary>
    public static List<T> Matching<T>(IEnumerable<T> items, IEnumerable<string> wanted, Func<T, string> name, Func<T, string> path, bool caseSensitive)
    {
        var list = items as IReadOnlyList<T> ?? items.ToList();
        var exact = new HashSet<string>(wanted, StringComparer.Ordinal);
        HashSet<string>? loose = null;
        if (!caseSensitive)
        {
            var found = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in list)
            {
                if (exact.Contains(name(item))) found.Add(name(item));
                if (exact.Contains(path(item))) found.Add(path(item));
            }
            loose = new HashSet<string>(exact.Where(w => !found.Contains(w)), StringComparer.OrdinalIgnoreCase);
        }
        return list.Where(i => exact.Contains(name(i)) || exact.Contains(path(i))
            || loose != null && (loose.Contains(name(i)) || loose.Contains(path(i)))).ToList();
    }

    /// <summary>Czy w tym miejscu dwie nazwy różniące się wielkością liter to dwa różne pliki.</summary>
    public static bool IsCaseSensitive(string folder) =>
        !OperatingSystem.IsWindows()
        || RemotePath.IsRemote(folder)
        || folder.StartsWith(@"\\wsl.localhost\", StringComparison.OrdinalIgnoreCase)
        || folder.StartsWith(@"\\wsl$\", StringComparison.OrdinalIgnoreCase);
}
