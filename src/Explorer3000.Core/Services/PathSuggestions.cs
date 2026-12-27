namespace Explorer3000.Services;

/// <summary>Podpowiedzi folderów do wpisywanej ścieżki. Czyta dysk, więc wołać poza wątkiem okna.</summary>
public static class PathSuggestions
{
    /// <summary>
    /// Najpierw wpisany folder, jeśli istnieje, potem foldery zaczynające się od ostatniej części (bez wielkości liter).
    /// Ukryte dopiero po wpisaniu kropki. <c>~</c> to folder użytkownika. W Windows oba ukośniki znaczą to samo.
    /// </summary>
    public static List<string> For(string typed, int max = 30)
    {
        var found = new List<string>();
        try
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var separator = Path.DirectorySeparatorChar; // w Linuksie to „/”, więc nic nie zmienia
            var path = typed == "~" ? home + "/" : typed.StartsWith("~/", StringComparison.Ordinal) || typed.StartsWith("~" + separator, StringComparison.Ordinal) ? home + typed[1..] : typed;
            if (!Path.IsPathRooted(path)) return found;
            // „C:\” i „/” zostają: bez ukośnika to inny folder.
            var bare = path.TrimEnd('/', separator);
            if (Directory.Exists(path)) found.Add(bare.Length == 0 || bare.EndsWith(':') ? path : bare);
            bool inside = path.EndsWith('/') || path.EndsWith(separator);
            var parent = inside ? path : Path.GetDirectoryName(path);
            var prefix = inside ? "" : Path.GetFileName(path);
            if (parent == null || !Directory.Exists(parent)) return found;
            var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 };
            found.AddRange(new DirectoryInfo(parent).EnumerateDirectories("*", options)
                .Where(d => d.Name.StartsWith(prefix, StringComparison.CurrentCultureIgnoreCase) && (prefix.StartsWith('.') || !d.Name.StartsWith('.')))
                .Take(2000).Select(d => d.FullName).Where(d => !found.Contains(d))
                .OrderBy(d => d, StringComparer.CurrentCultureIgnoreCase).Take(max).ToList());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException) { }
        return found;
    }
}
