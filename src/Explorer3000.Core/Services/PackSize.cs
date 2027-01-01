using System.IO.Enumeration;

namespace Explorer3000.Services;

/// <summary>Zawartość zaznaczenia do spakowania.</summary>
/// <param name="Links">Dowiązania w zaznaczonych folderach: bez opcji są pomijane.</param>
/// <param name="Selected">Dowiązania zaznaczone wprost: bez opcji do archiwum idzie to, na co wskazują.</param>
public readonly record struct PackCount(long Files, long Bytes, long Links, int Selected = 0)
{
    public bool HasLinks => Links > 0 || Selected > 0;

    /// <summary>Opcja w oknie „Spakuj” zwykłymi słowami, fachowa nazwa jest tylko w podpowiedzi.</summary>
    public string LinksLabel => Links > 0 ? L.F("Dodaj też skróty ({0})", Links + Selected) : Selected > 0 ? L.T("Spakuj sam skrót, bez pliku, do którego prowadzi") : L.T("Dodaj też skróty");

    /// <summary>Wszystkie napisy opcji: miejsce na najdłuższy jest od otwarcia okna.</summary>
    public static string[] LinksLabels => [new PackCount(0, 0, 9_999_999).LinksLabel, new PackCount(0, 0, 0, 1).LinksLabel, default(PackCount).LinksLabel];

    /// <summary>Wyjaśnienie pod opcją: skutek albo powód, dla którego nie da się jej zaznaczyć.</summary>
    /// <param name="counting">Zaznaczenie jest jeszcze przeglądane.</param>
    /// <param name="canStore">Wybrany format umie zapisać skrót.</param>
    public string LinksText(bool counting, bool canStore) => HasLinks ? canStore ? LinksHint : Archives.LinksUnavailableText
        : counting ? L.T("Sprawdzam, czy w zaznaczeniu są skróty do innych plików…") : L.T("W zaznaczeniu nie ma skrótów do innych plików.");

    /// <summary>Co się stanie po zaznaczeniu i bez niego.</summary>
    public string LinksHint => Selected == 0
        ? L.T("W zaznaczonych folderach są skróty do innych plików. Po rozpakowaniu skrót zadziała tylko wtedy, gdy plik, do którego prowadzi, nadal istnieje. Bez zaznaczenia tego pola skróty nie trafią do archiwum.")
        : Links == 0
            ? L.T("Zaznaczony element to skrót. Bez zaznaczenia tego pola do archiwum trafi plik albo folder, do którego ten skrót prowadzi.")
            : L.T("W zaznaczeniu są skróty do innych plików. Bez zaznaczenia tego pola zamiast wskazanego skrótu spakuje się plik, do którego prowadzi, a skróty z wnętrza folderów zostaną pominięte.");

    public static string LinksTip => L.T("Dowiązania symboliczne. W archiwum zapisuje się samo dowiązanie, a nie treść pliku, na który wskazuje.");
}

/// <summary>Okno „Spakuj”: ile zajmuje zaznaczenie i ile jest miejsca na archiwum, zanim zacznie się pakowanie.</summary>
public static class PackSize
{
    /// <summary>Pliki, ich rozmiar i dowiązania symboliczne w zaznaczeniu. To, czego nie da się odczytać, nie jest liczone.</summary>
    public static PackCount Measure(IReadOnlyList<string> sources, IProgress<PackCount>? progress, CancellationToken ct)
    {
        int selected = 0;
        long files = 0, bytes = 0, links = 0, reported = Environment.TickCount64;
        void Add(long size)
        {
            files++;
            bytes += size;
            if (progress == null || Environment.TickCount64 - reported < 200) return;
            reported = Environment.TickCount64;
            progress.Report(new PackCount(files, bytes, links, selected));
        }
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 };
        foreach (var source in sources)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (FsEntry.LinkTarget(source) != null) selected++;
                if (!Directory.Exists(source))
                {
                    if (File.Exists(source)) Add(new FileInfo(FsEntry.RealPath(source)).Length); // wskazane dowiązanie pakuje się jako plik
                    continue;
                }
                // -1: dowiązanie. W dowiązania do folderów nie wchodzimy.
                var inside = new FileSystemEnumerable<long>(source, (ref FileSystemEntry e) => IsLink(ref e) ? -1 : e.Length, options)
                {
                    ShouldIncludePredicate = (ref FileSystemEntry e) => !e.IsDirectory || IsLink(ref e),
                    ShouldRecursePredicate = (ref FileSystemEntry e) => !IsLink(ref e),
                };
                foreach (var size in inside)
                {
                    ct.ThrowIfCancellationRequested();
                    if (size < 0) links++;
                    else Add(size);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return new PackCount(files, bytes, links, selected);
    }

    /// <summary>W Windows ten sam atrybut mają pliki z chmury pobierane na żądanie, a one są zwykłą treścią.</summary>
    static bool IsLink(ref FileSystemEntry e) =>
        (e.Attributes & FileAttributes.ReparsePoint) != 0 && (!OperatingSystem.IsWindows() || FsEntry.LinkTarget(e.ToFullPath()) != null);

    /// <summary>Wolne miejsce na dysku z tym folderem albo null, gdy nie wiadomo.</summary>
    public static long? FreeSpace(string folder)
    {
        try { return Directory.Exists(folder) ? new DriveInfo(folder).AvailableFreeSpace : null; }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>„Zaznaczono 45,2 GB (plików: 1200), wolne miejsce: 120 GB”, a w czasie liczenia z wielokropkiem.</summary>
    public static string Text(PackCount count, bool counting, long? free)
    {
        var text = counting ? L.F("Liczę rozmiar… {0} (plików: {1})", Fmt.Size(count.Bytes), count.Files) : L.F("Zaznaczono {0} (plików: {1})", Fmt.Size(count.Bytes), count.Files);
        if (free is not { } f) return text;
        text += ", " + L.F("wolne miejsce: {0}", Fmt.Size(f));
        return MayNotFit(count.Bytes, free) ? text + ". " + L.T("Może zabraknąć miejsca.") : text;
    }

    /// <summary>Zaznaczenie nie zmieści się na dysku bez kompresji (filmy i zdjęcia prawie się nie zmniejszają).</summary>
    public static bool MayNotFit(long bytes, long? free) => free is { } f && bytes > f;

    /// <summary>„Utworzono paczka.zip: 40 GB, przed spakowaniem 45,2 GB”.</summary>
    public static string Done(string archive, long before)
    {
        long after;
        try { after = new FileInfo(archive).Length; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return L.F("Utworzono {0}", Path.GetFileName(archive)); }
        return before > 0 ? L.F("Utworzono {0}: {1}, przed spakowaniem {2}", Path.GetFileName(archive), Fmt.Size(after), Fmt.Size(before))
            : L.F("Utworzono {0}: {1}", Path.GetFileName(archive), Fmt.Size(after));
    }
}
