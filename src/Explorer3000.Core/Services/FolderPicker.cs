using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>Rodzaj miejsca na liście po lewej w oknie wyboru folderu.</summary>
public enum PickerPlaceKind { Drive, Known, Pinned, Server }

/// <summary>Miejsce po lewej: dysk, folder znany (Pobrane…), przypięty albo serwer z Hostów.</summary>
public sealed record PickerPlace(PickerPlaceKind Kind, string Name, string Path, RemoteConnection? Connection = null);

/// <summary>
/// Element listy okna wyboru (pełna ścieżka albo adres serwera). Pliki są tylko widoczne (szare, nie do wybrania),
/// żeby było wiadomo, co jest w folderze.
/// </summary>
public sealed record PickerFolder(string Name, string Path, bool IsFile = false, long Size = 0, DateTime Modified = default);

/// <summary>
/// Logika własnego okna wyboru folderu (Windows i Linux): miejsca po lewej, lista podfolderów (dysk albo serwer),
/// folder nadrzędny, nowy folder. Okna (WPF, Avalonia) tylko to pokazują. Zastępuje systemowe okno wyboru folderu.
/// </summary>
public static class FolderPicker
{
    /// <summary>Miejsca po lewej: dyski (z platformy), znane foldery, przypięte z paska i - gdy wolno - serwery.</summary>
    public static List<PickerPlace> Places(AppConfig cfg, IEnumerable<PickerPlace> drives, bool allowRemote)
    {
        var list = new List<PickerPlace>(drives);
        void Known(string name, string path)
        {
            if (!string.IsNullOrEmpty(path) && Directory.Exists(path)) list.Add(new PickerPlace(PickerPlaceKind.Known, name, path));
        }
        Known(L.T("Folder domowy"), KnownPaths.Profile);
        Known(L.T("Pulpit"), KnownPaths.Desktop);
        Known(L.T("Dokumenty"), KnownPaths.Documents);
        Known(L.T("Pobrane"), KnownPaths.Downloads);
        foreach (var pin in cfg.Pinned)
        {
            if (RemotePath.IsRemote(pin.Path) ? !allowRemote : !Directory.Exists(pin.Path)) continue;
            list.Add(new PickerPlace(PickerPlaceKind.Pinned, pin.Name ?? PathUtil.DisplayName(pin.Path), pin.Path));
        }
        if (allowRemote)
            foreach (var c in (Remote.Connections?.Invoke() ?? Array.Empty<RemoteConnection>()).OrderBy(c => c.DisplayName, StringComparer.CurrentCultureIgnoreCase))
                list.Add(new PickerPlace(PickerPlaceKind.Server, c.DisplayName, RemotePath.Format(c, "/"), c));
        return list;
    }

    /// <summary>Folder startowy serwera (StartPath albo katalog domowy) - łączy się, może zapytać o hasło.</summary>
    public static Task<string> ServerStartAsync(RemoteConnection c, CancellationToken ct = default) => Remote.StartUriAsync(c, ct);

    /// <summary>
    /// Zawartość folderu jak w panelu: najpierw podfoldery, potem (gdy <paramref name="includeFiles"/>) pliki,
    /// każde posortowane naturalnie. Ukryte tylko przy „Pokaż ukryte”.
    /// </summary>
    public static async Task<List<PickerFolder>> ListAsync(string path, bool showHidden, bool includeFiles = false, CancellationToken ct = default)
    {
        List<PickerFolder> list;
        if (RemotePath.IsRemote(path))
        {
            var entries = await Remote.ListAsync(path, ct).ConfigureAwait(false);
            list = entries.Where(e => (e.IsDirectory || includeFiles) && (showHidden || !e.Name.StartsWith('.')))
                .Select(e => new PickerFolder(e.Name, RemotePath.Combine(path, e.Name), !e.IsDirectory, e.IsDirectory ? 0 : e.Length, e.Modified)).ToList();
        }
        else
        {
            list = await Task.Run(() =>
            {
                var opts = new EnumerationOptions
                {
                    IgnoreInaccessible = false, // brak dostępu do samego folderu = komunikat, nie pusta lista
                    AttributesToSkip = showHidden ? 0 : FileAttributes.Hidden | FileAttributes.System,
                };
                var dir = new DirectoryInfo(path);
                var items = dir.EnumerateDirectories("*", opts)
                    .Select(d => new PickerFolder(d.Name, d.FullName, false, 0, FileDate.Shown(d))).ToList();
                if (includeFiles)
                    items.AddRange(dir.EnumerateFiles("*", opts).Select(f => new PickerFolder(f.Name, f.FullName, true, f.Length, FileDate.Shown(f))));
                return items;
            }, ct).ConfigureAwait(false);
        }
        list.Sort((a, b) => a.IsFile != b.IsFile ? (a.IsFile ? 1 : -1) : NaturalComparer.Compare(a.Name, b.Name));
        return list;
    }

    /// <summary>Filtr pola „Szukaj w tym folderze”: fragment nazwy, bez wielkości liter.</summary>
    public static bool Matches(PickerFolder f, string? filter) =>
        string.IsNullOrWhiteSpace(filter) || f.Name.Contains(filter.Trim(), StringComparison.CurrentCultureIgnoreCase);

    /// <summary>Folder nadrzędny; null w korzeniu dysku albo serwera.</summary>
    public static string? Parent(string path)
    {
        if (RemotePath.IsRemote(path)) return RemotePath.Parent(path);
        try { return Path.GetDirectoryName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) is { Length: > 0 } p ? p : null; }
        catch { return null; }
    }

    /// <summary>Ścieżka wpisana w pole: rozwija zmienne i ~, zostawia adresy serwera. Null = pusta.</summary>
    public static string? Normalize(string? typed)
    {
        // Tylko para cudzysłowów wokół całości („kopiuj jako ścieżkę”): apostrof na końcu bywa częścią nazwy.
        var t = (typed ?? "").Trim();
        if (t.Length >= 2 && t[0] == t[^1] && t[0] is '"' or '\'') t = t[1..^1].Trim();
        if (t.Length == 0) return null;
        if (RemotePath.IsRemote(t)) return RemotePath.Canonical(t) ?? t;
        if (t == "~" || t.StartsWith("~/")) t = KnownPaths.Profile + t[1..];
        t = Environment.ExpandEnvironmentVariables(t);
        try { return Path.GetFullPath(t); }
        catch { return t; }
    }

    /// <summary>Nowy folder w <paramref name="parent"/>. Zwraca jego ścieżkę.</summary>
    public static async Task<string> CreateAsync(string parent, string name, CancellationToken ct = default)
    {
        name = name.Trim();
        if (name.Length == 0 || name is "." or ".." || name.IndexOfAny(new[] { '/', '\\' }) >= 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new InvalidOperationException(L.T("Nieprawidłowa nazwa folderu."));
        if (RemotePath.IsRemote(parent))
        {
            var uri = RemotePath.Combine(parent, name);
            await Remote.CreateDirectoryAsync(uri, ct).ConfigureAwait(false);
            return uri;
        }
        var path = Path.Combine(parent, name);
        if (Directory.Exists(path) || File.Exists(path)) throw new InvalidOperationException(L.T($"„{name}” już istnieje."));
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>Czy ścieżkę można zwrócić jako wybór (istniejący folder albo adres serwera).</summary>
    public static bool CanChoose(string? path) =>
        path != null && !KnownPaths.IsVirtualPlace(path) && (RemotePath.IsRemote(path) ? RemotePath.TryParse(path, out _) : Directory.Exists(path));
}
