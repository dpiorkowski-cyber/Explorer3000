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
        var source = Path.Combine(root, relative);
        TreeDelete.RefuseMounted(source); // zabrane z montowaniem skasowałoby po KeepDays pliki na tamtym dysku
        var day = (now ?? DateTime.Now).ToString("yyyy-MM-dd");
        var dir = FolderFor(Path.Combine(root, Name, day), Path.GetDirectoryName(relative) ?? "");
        Directory.CreateDirectory(dir);
        var target = Path.Combine(dir, Path.GetFileName(relative));
        var name = Path.GetFileNameWithoutExtension(target);
        var ext = Path.GetExtension(target);
        return MoveToFree(source, i => i == 1 ? target : Path.Combine(dir, $"{name} ({i}){ext}"));
    }

    /// <summary>
    /// Folder w koszu dla <paramref name="relative"/>. Pod nazwą folderu po drodze może tam już leżeć usunięty tego dnia
    /// plik albo dowiązanie (zapis przez nie wyszedłby poza kosz) - wtedy „nazwa (2)”.
    /// </summary>
    static string FolderFor(string top, string relative)
    {
        var dir = top;
        foreach (var part in relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            var next = Path.Combine(dir, part);
            for (int i = 2; FsEntry.Exists(next) && (!Directory.Exists(next) || FsEntry.LinkTarget(next) != null); i++)
                next = Path.Combine(dir, $"{part} ({i})");
            dir = next;
        }
        return dir;
    }

    /// <summary>
    /// Przenosi pod pierwszą wolną nazwę (<paramref name="name"/> dla 1, 2, 3…) i niczego nie zastępuje - także
    /// pliku, który pojawił się tam przed chwilą (drugie zadanie, inny program).
    /// </summary>
    internal static string MoveToFree(string source, Func<int, string> name)
    {
        int clashes = 0;
        for (int i = 1; ; i++)
        {
            var target = name(i);
            if (FsEntry.Exists(target)) continue;
            try
            {
                MoveNew(source, target);
                return target;
            }
            // Limit: błąd innego rodzaju, po którym coś pod tą nazwą zostało, nie może powtarzać się bez końca.
            catch (IOException) when (++clashes < 20 && FsEntry.Exists(target)) { }
        }
    }

    /// <summary>
    /// Przeniesienie bez nadpisywania. Plik na inny dysk idzie przez plik tymczasowy, bo <c>File.Move</c> przy
    /// pełnym dysku zostawia w celu uciętą kopię (która udawałaby poprawną wersję).
    /// </summary>
    static void MoveNew(string source, string target)
    {
        int error = FsEntry.RenameNew(source, target);
        if (error == 0) return;
        if (error == FsEntry.EXDEV && File.Exists(source))
        {
            FileCopy.CopySafe(source, target, overwrite: false, _ => { }, CancellationToken.None);
            try { WriteOut.Sync(target); }
            catch (IOException)
            {
                FileCopy.TryDelete(target);
                throw;
            }
            File.Delete(source);
        }
        else PathUtil.Move(source, target);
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
                    try { TreeDelete.Delete(day); } catch { }
                }
            }
            if (!Directory.EnumerateFileSystemEntries(bin).Any()) Directory.Delete(bin);
        }
        catch { }
    }
}
