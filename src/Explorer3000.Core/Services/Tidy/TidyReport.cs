using System.Globalization;

namespace Explorer3000.Services;

/// <summary>Jedna propozycja raportu: pliki z jednej grupy, liczby policzone przez program i pytanie do człowieka.</summary>
/// <param name="Title">Najważniejsze w jednym wierszu, np. „271 GB masz też na drugim dysku”.</param>
/// <param name="Question">Co z tym można zrobić i co z tego wyniknie.</param>
/// <param name="Details">Gdzie tego jest najwięcej.</param>
public sealed record TidyProposal(TidyGroup Group, int Files, long Size, string Title, string Question, string Details);

/// <summary>
/// Raport z przeglądu: kilka pytań zamiast setek tysięcy wierszy. Liczby i listy liczy program, a zdania są gotowe, więc
/// raport powstaje także bez modelu. Niczego nie usuwa ani nie zaznacza: decyzje zapadają na listach grup.
/// </summary>
public sealed class TidyReport
{
    const int MaxPlaces = 3;

    TidyReport(TidyIndex index, bool readOnly, IReadOnlyList<TidyProposal> proposals) => (Index, ReadOnly, Proposals) = (index, readOnly, proposals);

    /// <summary>Raport z podanych propozycji, do testów układu.</summary>
    public static TidyReport With(TidyIndex index, bool readOnly, IReadOnlyList<TidyProposal> proposals) => new(index, readOnly, proposals);

    public TidyIndex Index { get; }
    /// <summary>Z folderu da się tylko kopiować.</summary>
    public bool ReadOnly { get; }
    /// <summary>Najpierw to, co można odzyskać, potem to, czego nie warto stracić; w obu częściach od największych.</summary>
    public IReadOnlyList<TidyProposal> Proposals { get; }

    public int Files => TidyIndex.Order.Sum(Index.Root.Count);
    public long Size => TidyIndex.Order.Sum(Index.Root.Size);

    /// <summary>„Przejrzano 450 231 plików, razem 489 GB”, a gdy czegoś nie dało się przeczytać, od razu o tym.</summary>
    public string Summary
    {
        get
        {
            var all = L.T($"Przejrzano {Files:N0} {L.Pl(Files, "plik", "pliki", "plików")}, razem {Fmt.Size(Size)}.");
            return Index.Denied > 0 ? L.T($"Raport jest niepełny, nie dało się przeczytać folderów: {Index.Denied:N0}.") + " " + all : all;
        }
    }

    /// <summary>Nad propozycjami: co przejrzano, czego raport nie robi i na jakiej dacie stoi „dawno nieużywane”.</summary>
    public string About => string.Join(" ", Summary,
        ReadOnly ? L.T("Raport niczego nie zmienia, o plikach decydujesz na listach.")
            : L.T("Raport niczego nie usuwa, o plikach decydujesz na listach. Usunięte trafiają do kwarantanny, więc miejsca przybędzie dopiero, gdy ją opróżnisz."),
        Index.Use.Basis);

    /// <summary>Od największej: tym zajmujemy się najpierw. Z wielu plików odczyt trwa chwilę, więc wołać poza wątkiem okna.</summary>
    public static TidyReport Build(TidyIndex index, bool readOnly, CancellationToken ct = default)
    {
        var found = TidyIndex.Order.Where(g => index.Root.Count(g) > 0).Select(g => Proposal(index, g, readOnly, ct)).ToList();
        return new TidyReport(index, readOnly, [.. found.OrderBy(p => IsKept(p.Group)).ThenByDescending(p => p.Size)]);
    }

    /// <summary>Tego zwykle nie usuwa się w całości.</summary>
    static bool IsKept(TidyGroup g) => g is TidyGroup.Media or TidyGroup.Documents or TidyGroup.Other;

    static TidyProposal Proposal(TidyIndex index, TidyGroup group, bool readOnly, CancellationToken ct)
    {
        int files = index.Root.Count(group);
        long bytes = index.Root.Size(group);
        var size = Fmt.Size(bytes);
        bool compared = index.Request.Places.Count > 0;
        var (title, question) = group switch
        {
            TidyGroup.Same => (
                index.OtherDisk ? L.T($"{size} masz też na drugim dysku") : L.T($"{size} masz też w innym miejscu"),
                readOnly ? L.T("Nie musisz ich stąd kopiować. Usunąć się nie dają, bo ten folder jest tylko do odczytu.")
                    : L.T($"Zdecyduj, gdzie mają zostać. Jeśli ten folder to Twoja kopia zapasowa, zostaw je. Jeśli nie, usunięcie ich stąd zwolni {size}, a druga kopia zostaje.")),
            TidyGroup.SameHere => (
                L.T($"{size} to powtórki w tym samym folderze"),
                readOnly ? L.T("Po jednym egzemplarzu każdego pliku jest w innej grupie, więc przy kopiowaniu te możesz pominąć.")
                    : L.T($"Po jednym egzemplarzu każdego pliku zostaje w innej grupie, a usunięcie powtórek zwolni {size}. Zajrzyj do listy, zanim je usuniesz: powtórka bywa częścią całości, np. kopii projektu albo albumu.")),
            TidyGroup.Junk => (
                L.T($"{size} to śmieci po systemie i budowaniu"),
                readOnly ? L.T("Nie ma powodu ich stąd kopiować.")
                    : index.JunkByNote().Any(j => TidyJunk.IsSystem(j.Note))
                        ? L.T("Jeśli nie uruchamiasz już systemu z tego folderu, możesz usunąć wszystko naraz: na liście zaznacz „Wszystko w tej grupie” i wybierz „Do kwarantanny”.")
                        : L.T("Programy odtworzą te pliki same, gdy będą potrzebne. Możesz usunąć wszystko naraz: na liście zaznacz „Wszystko w tej grupie” i wybierz „Do kwarantanny”.")),
            TidyGroup.OldVideos => (
                index.Use.ByOpening
                    ? L.T($"{files:N0} {L.Pl(files, "film nieotwierany", "filmy nieotwierane", "filmów nieotwieranych")} od ponad 3 lat ({size})")
                    : L.T($"{files:N0} {L.Pl(files, "film niezmieniany", "filmy niezmieniane", "filmów niezmienianych")} od ponad 3 lat ({size})"),
                (readOnly ? L.T("Czy na pewno jeszcze je oglądasz? Skopiuj stąd tylko te, do których wrócisz.")
                    : L.T("Czy na pewno jeszcze je oglądasz? Te, do których nie wrócisz, możesz oznaczyć „Do kwarantanny”.")) + " " + index.OnlyHere()),
            TidyGroup.Large => (
                index.Use.ByOpening
                    ? L.T($"{files:N0} {L.Pl(files, "duży plik nieotwierany", "duże pliki nieotwierane", "dużych plików nieotwieranych")} od ponad 2 lat ({size})")
                    : L.T($"{files:N0} {L.Pl(files, "duży plik niezmieniany", "duże pliki niezmieniane", "dużych plików niezmienianych")} od ponad 2 lat ({size})"),
                L.T("Zwykle są to obrazy dysków, instalatory i stare archiwa. Sprawdź, co jest w środku, i zdecyduj, czy jeszcze ich potrzebujesz.") + " " + index.OnlyHere()),
            TidyGroup.Media => (
                compared ? L.T($"{size} zdjęć, filmów i muzyki jest tylko tutaj") : L.T($"{size} zdjęć, filmów i muzyki do przejrzenia"),
                OnlyCopy(compared)),
            TidyGroup.Documents => (
                compared ? L.T($"{size} dokumentów jest tylko tutaj") : L.T($"{size} dokumentów do przejrzenia"),
                OnlyCopy(compared)),
            _ => (
                L.T($"{size} to pozostałe pliki"),
                L.T("Program nie wie, do czego służą. Zacznij od największych folderów.") + " " + index.OnlyHere()),
        };
        return new TidyProposal(group, files, bytes, title, question, Details(index, group, ct));
    }

    static string OnlyCopy(bool compared) => compared
        ? L.T("Nie ma ich w żadnym z porównywanych miejsc. Zanim wyczyścisz albo oddasz ten dysk, przenieś je tam, gdzie trzymasz resztę.")
        : L.T("Nie wiadomo, czy masz je gdzie indziej, bo nie ma z czym porównać. Miejsca do porównania dodasz przyciskiem „Zmień miejsca…”.");

    static string Details(TidyIndex index, TidyGroup group, CancellationToken ct)
    {
        if (group == TidyGroup.Junk)
            return L.T($"W tym: {string.Join(", ", index.JunkByNote().Take(MaxPlaces + 1).Select(j => $"{j.Note ?? L.T("drobne pliki pomocnicze")} {Fmt.Size(j.Size)}"))}");
        var rows = Largest(index, group);
        // Kopia całego folderu w jednym miejscu mówi więcej niż lista jego podfolderów.
        if (index.Rows(group) is [{ IsFile: false } whole] && index.CopyPlaces(whole, ct) is [var most, ..] && most.Files >= whole.Files * 0.9) rows = [whole];
        var places = rows.Take(MaxPlaces).Select(r =>
        {
            var place = $"{Named(r)} {Fmt.Size(r.Size)}";
            if (index.CopyPlaces(r, ct) is not [var first, ..]) return place;
            // Miejsce w tym samym folderze podajemy tak jak pozostałe: względem niego.
            var root = index.Root.Node.FullPath;
            if (PathUtil.SamePath(first.Path, root)) return place + " " + L.T("(kopie w głównym folderze)");
            var where = PathUtil.IsSameOrInside(first.Path, root) ? Path.GetRelativePath(root, first.Path) : first.Path;
            return place + " " + L.T($"(kopie w {PathUtil.Printable(where)})");
        });
        return L.T($"Najwięcej: {string.Join(", ", places)}");
    }

    /// <summary>Największe foldery grupy. Gdy na samej górze jest tylko jeden, liczy się to, co ma w środku, aż do pliku.</summary>
    internal static IReadOnlyList<TidyRow> Largest(TidyIndex index, TidyGroup group)
    {
        var rows = index.Rows(group);
        while (rows is [{ IsFile: false } only] && index.Rows(group, only) is { Count: > 0 } inside) rows = inside;
        return rows;
    }

    /// <summary>Ścieżka względem porządkowanego folderu, bez końcowego ukośnika.</summary>
    internal static string Named(TidyRow r) => PathUtil.Printable(r.Key.TrimEnd(Path.DirectorySeparatorChar));

    /// <summary>Nazwa pliku raportu z datą.</summary>
    public static string FileName(DateTime now) => L.T($"porzadki-{now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}") + ".md";
}
