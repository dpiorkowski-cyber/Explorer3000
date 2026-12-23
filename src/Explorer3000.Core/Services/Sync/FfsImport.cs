using System.Xml.Linq;
using Explorer3000.Models;

namespace Explorer3000.Services.Sync;

/// <summary>
/// Import zadań z FreeFileSync (.ffs_gui, .ffs_batch, format XML). Rozpoznaje trzy rodzaje, których używa
/// Explorer3000: lustrzaną, obustronną i „Uaktualnij”. Czego nie da się oddać (inne kierunki, ustawienia jednej
/// pary, filtry czasu i rozmiaru), zamienia na zadanie, które niczego nie usuwa, i zgłasza to w ostrzeżeniach:
/// zaimportowane zadanie nie może usuwać więcej niż to w FFS.
/// </summary>
public static class FfsImport
{
    public sealed record Imported(SyncJob Job, List<string> Warnings);

    public static Imported Load(string file)
    {
        var doc = XDocument.Load(file);
        var root = doc.Root ?? throw new InvalidDataException(L.T("Pusty plik."));
        if (root.Name.LocalName != "FreeFileSync") throw new InvalidDataException(L.T("To nie jest plik konfiguracji FreeFileSync."));

        var warnings = new List<string>();
        var job = new SyncJob { Name = Path.GetFileNameWithoutExtension(file).Trim() };

        var sync = root.Element("Synchronize");
        var mode = job.Mode = ModeOf(sync, warnings);
        // Zwraca, czy trzeba było zmienić rodzaj na taki, który niczego nie usuwa.
        bool StopDeleting()
        {
            if (job.Mode is not (SyncMode.Mirror or SyncMode.TwoWay)) return false;
            job.Mode = SyncMode.Update;
            return true;
        }

        var policy = sync?.Element("DeletionPolicy")?.Value;
        if (policy == "Versioning")
        {
            // <VersioningFolder Style="TimeStamp-File" MaxAge="30">D:\Wersje</VersioningFolder>
            var vf = sync?.Element("VersioningFolder");
            job.Versioning = true;
            var folder = vf?.Value.Trim();
            job.VersioningFolder = string.IsNullOrEmpty(folder) ? null : folder;
            job.VersionKeepDays = int.TryParse((string?)vf?.Attribute("MaxAge"), out var age) && age >= 0 ? age : 0;
            var style = (string?)vf?.Attribute("Style");
            if (style is not null and not "TimeStamp-File")
                warnings.Add(L.T($"Styl nazw wersji „{style}” w FFS - Explorer3000 dopisuje datę do nazwy pliku (jak „Znacznik czasu [plik]”)."));
            if (vf?.Attribute("MaxCount") != null || vf?.Attribute("MinCount") != null)
                warnings.Add(L.T("Limit liczby wersji z FFS jest pomijany - Explorer3000 usuwa tylko wersje starsze niż podana liczba dni."));
        }
        else if (policy is not null and not "RecycleBin")
            warnings.Add(L.T($"Usuwanie „{policy}” w FFS - Explorer3000 przenosi do kosza."));

        foreach (var item in root.Element("Filter")?.Element("Exclude")?.Elements("Item") ?? Enumerable.Empty<XElement>())
        {
            var v = item.Value.Trim();
            if (v.Length > 0) job.Excludes.Add(v);
        }
        var include = (root.Element("Filter")?.Element("Include")?.Elements("Item") ?? Enumerable.Empty<XElement>())
            .Select(i => i.Value.Trim()).Where(v => v.Length > 0).ToList();
        if (include.Count > 0 && !(include.Count == 1 && include[0] == "*"))
            job.Includes.AddRange(include);
        if (HasLimits(root.Element("Filter")))
            warnings.Add(StopDeleting()
                ? L.T("Filtr czasu albo rozmiaru z FFS nie ma odpowiednika - przyjęto „uaktualnij” (niczego nie usuwa), bo inaczej usuwane byłyby pliki, których FFS nie ruszał.")
                : L.T("Filtr czasu albo rozmiaru z FFS nie ma odpowiednika - został pominięty."));

        foreach (var pair in root.Element("FolderPairs")?.Elements("Pair") ?? Enumerable.Empty<XElement>())
        {
            var l = pair.Element("Left")?.Value.Trim() ?? "";
            var r = pair.Element("Right")?.Value.Trim() ?? "";
            if (l.Length == 0 || r.Length == 0) continue; // FFS zostawia pustą pierwszą parę
            if (pair.Element("Synchronize") is { } own)
                warnings.Add(ModeOf(own, []) != mode && StopDeleting()
                    ? L.T($"Para {l} ma w FFS inne kierunki niż reszta zadania - całe zadanie przyjęto jako „uaktualnij” (niczego nie usuwa). Rozdziel pary na osobne zadania.")
                    : L.T($"Para {l} ma własne ustawienia kierunków w FFS - użyto ustawień całego zadania."));
            if (pair.Element("Filter") is { } filter)
            {
                // Więcej wykluczeń jest bezpieczne: wykluczone nie jest ani kopiowane, ani usuwane.
                var more = Items(filter, "Exclude").Where(v => !job.Excludes.Contains(v)).ToList();
                if (more.Count > 0)
                {
                    job.Excludes.AddRange(more);
                    warnings.Add(L.T($"Wykluczenia pary {l} z FFS dodano do całego zadania."));
                }
                var included = Items(filter, "Include").ToList();
                if (included.Count > 0 && !included.SequenceEqual(["*"]) && !included.SequenceEqual(include) || HasLimits(filter))
                    warnings.Add(StopDeleting()
                        ? L.T($"Para {l} ma w FFS własny filtr, którego nie da się oddać - przyjęto „uaktualnij” (niczego nie usuwa).")
                        : L.T($"Para {l} ma w FFS własny filtr, którego nie da się oddać - został pominięty."));
            }
            job.Pairs.Add(new SyncPair { Left = l, Right = r });
        }
        if (job.Pairs.Count == 0) throw new InvalidDataException(L.T("Plik nie zawiera żadnej pary folderów."));

        var shared = job.Pairs.GroupBy(p => PathUtil.Normalize(p.Right), PathUtil.Comparer).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        foreach (var s in shared)
            warnings.Add(job.Mode is SyncMode.TwoWay or SyncMode.Merge
                ? L.T($"Kilka par zapisuje do tego samego folderu {s} - przy synchronizacji w obie strony ich zawartość się wymiesza.")
                : L.T($"Kilka par zapisuje do tego samego folderu {s} - przy synchronizacji lustrzanej będą się nawzajem usuwać."));

        return new Imported(job, warnings);
    }

    static IEnumerable<string> Items(XElement filter, string name) =>
        (filter.Element(name)?.Elements("Item") ?? Enumerable.Empty<XElement>()).Select(i => i.Value.Trim()).Where(v => v.Length > 0);

    /// <summary>Filtr czasu albo rozmiaru (FFS: „TimeSpan”, „SizeMin”, „SizeMax”; „None” = wyłączony).</summary>
    static bool HasLimits(XElement? filter) =>
        filter != null && filter.Elements().Any(e => e.Name.LocalName is "TimeSpan" or "SizeMin" or "SizeMax"
            && ((string?)e.Attribute(e.Name.LocalName == "TimeSpan" ? "Type" : "Unit") ?? "None") != "None");

    static SyncMode ModeOf(XElement? sync, List<string> warnings)
    {
        if (KnownMode(sync) is { } mode) return mode;
        // Nie wiadomo, co FFS by tu usuwał, więc nie usuwamy nic.
        if (CopiesToLeft(sync))
        {
            warnings.Add(L.T("Nietypowe ustawienia kierunków w FFS - przyjęto scalanie (niczego nie usuwa). Sprawdź zadanie."));
            return SyncMode.Merge;
        }
        warnings.Add(L.T("Nietypowe ustawienia kierunków w FFS - przyjęto „uaktualnij” (niczego nie usuwa). Sprawdź zadanie."));
        return SyncMode.Update;
    }

    static bool CopiesToLeft(XElement? sync) =>
        sync?.Element("Differences") is { } diff
            ? new[] { "LeftNewer", "RightNewer", "RightOnly" }.Any(n => (string?)diff.Attribute(n) == "left")
            : sync?.Element("Changes")?.Element("Right") is { } right && ((string?)right.Attribute("Create") == "left" || (string?)right.Attribute("Update") == "left");

    /// <summary>Rodzaj dokładnie odpowiadający ustawieniom FFS albo null.</summary>
    static SyncMode? KnownMode(XElement? sync)
    {
        // Format „Differences” (lustrzana i własne ustawienia): co zrobić z plikiem tylko po lewej, nowszym po lewej itd.
        var diff = sync?.Element("Differences");
        if (diff != null)
        {
            string A(string n) => (string?)diff.Attribute(n) ?? "";
            if (A("LeftOnly") == "right" && A("LeftNewer") == "right" && A("RightNewer") == "right" && A("RightOnly") == "right")
                return SyncMode.Mirror;
            if (A("LeftOnly") == "right" && A("LeftNewer") == "right" && A("RightOnly") == "none")
                return SyncMode.Update;
            // Brakujące w obie strony bez usuwania - to scalanie (w „Differences” FFS nie wykrywa usunięć).
            if (A("LeftOnly") == "right" && A("RightOnly") == "left")
                return SyncMode.Merge;
            return null;
        }

        // Format „Changes” (obustronna i „Uaktualnij”): co zrobić ze zmianą wykrytą po lewej / prawej.
        var changes = sync?.Element("Changes");
        if (changes != null)
        {
            string Left(string n) => (string?)changes.Element("Left")?.Attribute(n) ?? "";
            string R(string n) => (string?)changes.Element("Right")?.Attribute(n) ?? "";
            bool rightNone = R("Create") == "none" && R("Update") == "none" && R("Delete") == "none";
            if (Left("Create") == "right" && Left("Update") == "right" && Left("Delete") == "right" && R("Create") == "left" && R("Update") == "left" && R("Delete") == "left")
                return SyncMode.TwoWay;
            if (Left("Create") == "right" && Left("Update") == "right" && Left("Delete") == "none" && R("Create") == "left" && R("Update") == "left" && R("Delete") == "none")
                return SyncMode.Merge;
            if (Left("Create") == "right" && Left("Update") == "right" && Left("Delete") == "none" && rightNone)
                return SyncMode.Update;
            if (Left("Create") == "right" && Left("Update") == "right" && Left("Delete") == "right" && rightNone)
                return SyncMode.Mirror;
            return null;
        }

        // Starsze wersje FFS: <Variant>Mirror|TwoWay|Update</Variant>.
        return sync?.Element("Variant")?.Value switch
        {
            "Mirror" => SyncMode.Mirror,
            "TwoWay" => SyncMode.TwoWay,
            "Update" => SyncMode.Update,
            _ => null,
        };
    }
}
