using System.Xml.Linq;
using Explorer3000.Models;

namespace Explorer3000.Services.Sync;

/// <summary>
/// Import zadań z FreeFileSync (.ffs_gui, .ffs_batch, format XML). Rozpoznaje trzy rodzaje, których używa
/// Explorer3000: lustrzaną, obustronną i „Uaktualnij”. Inne ustawienia kierunków zamienia na najbliższy
/// rodzaj i zgłasza to w ostrzeżeniach.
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
        job.Mode = ModeOf(sync, warnings);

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

        foreach (var pair in root.Element("FolderPairs")?.Elements("Pair") ?? Enumerable.Empty<XElement>())
        {
            var l = pair.Element("Left")?.Value.Trim() ?? "";
            var r = pair.Element("Right")?.Value.Trim() ?? "";
            if (l.Length == 0 || r.Length == 0) continue; // FFS zostawia pustą pierwszą parę
            if (pair.Element("Synchronize") != null) warnings.Add(L.T($"Para {l} ma własne ustawienia kierunków w FFS - użyto ustawień całego zadania."));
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

    static SyncMode ModeOf(XElement? sync, List<string> warnings)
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
            warnings.Add(L.T("Nietypowe ustawienia kierunków w FFS - przyjęto synchronizację lustrzaną. Sprawdź zadanie."));
            return SyncMode.Mirror;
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
            warnings.Add(L.T("Nietypowe ustawienia kierunków w FFS - przyjęto synchronizację obustronną. Sprawdź zadanie."));
            return SyncMode.TwoWay;
        }

        // Starsze wersje FFS: <Variant>Mirror|TwoWay|Update</Variant>.
        return sync?.Element("Variant")?.Value switch
        {
            "TwoWay" => SyncMode.TwoWay,
            "Update" => SyncMode.Update,
            _ => SyncMode.Mirror,
        };
    }
}
