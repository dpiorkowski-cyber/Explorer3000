namespace Explorer3000.Services.Sync;

/// <summary>
/// Kosz synchronizacji w folderze docelowym: <c>&lt;folder pary&gt;/.explorer3000-kosz/&lt;rrrr-mm-dd&gt;/&lt;ścieżka&gt;</c>.
/// Używany, gdy kosz systemu odmówi (np. na Linuksie dysk, w którego katalogu głównym nie da się utworzyć
/// <c>.Trash-UID</c>, albo dysk sieciowy bez Kosza na Windows) - folder pary i tak musi być zapisywalny, więc
/// przeniesienie (zmiana nazwy w obrębie dysku) się uda. Te same zasady, co dla lokalizacji zdalnych
/// (decyzja właściciela): czyszczone po <see cref="KeepDays"/> dniach. Skan synchronizacji go pomija.
/// </summary>
public static class SyncBin
{
    public const string Name = ".explorer3000-kosz";
    public const int KeepDays = 30;

    /// <summary>Przenosi element pary do kosza synchronizacji. Zwraca nową ścieżkę.</summary>
    public static string Move(string root, string relative, DateTime? now = null)
    {
        var day = (now ?? DateTime.Now).ToString("yyyy-MM-dd");
        var target = Path.Combine(root, Name, day, relative);
        var dir = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(dir);
        target = Unique(target);
        var source = Path.Combine(root, relative);
        if (Directory.Exists(source) && !File.Exists(source)) Directory.Move(source, target);
        else File.Move(source, target);
        return target;
    }

    static string Unique(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (int i = 2; ; i++)
        {
            var candidate = Path.Combine(dir, $"{name} ({i}){ext}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
        }
    }

    /// <summary>Usuwa foldery dni starsze niż <see cref="KeepDays"/> (i pusty kosz). Błędy pomija.</summary>
    public static void Clean(string root, DateTime? now = null)
    {
        var bin = Path.Combine(root, Name);
        try
        {
            if (!Directory.Exists(bin)) return;
            var limit = (now ?? DateTime.Now).Date.AddDays(-KeepDays);
            foreach (var day in Directory.EnumerateDirectories(bin))
            {
                if (DateTime.TryParseExact(Path.GetFileName(day), "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out var d) && d < limit)
                {
                    try { Directory.Delete(day, recursive: true); } catch { }
                }
            }
            if (!Directory.EnumerateFileSystemEntries(bin).Any()) Directory.Delete(bin);
        }
        catch { }
    }
}
