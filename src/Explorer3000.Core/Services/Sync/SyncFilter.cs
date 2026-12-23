using System.Text;
using System.Text.RegularExpressions;
using Explorer3000.Models;

namespace Explorer3000.Services.Sync;

/// <summary>
/// Wykluczenia i filtr „uwzględnij” w składni FreeFileSync. Ścieżki są względne wobec folderu pary i zaczynają się
/// od separatora: <c>\Folder\</c> (końcowy separator = tylko folder), <c>\plik.txt</c>, <c>*\thumbs.db</c> (gwiazdka
/// obejmuje też separatory), <c>?</c> (jeden znak). Wzorzec bez separatora na początku i bez gwiazdki pasuje do nazwy
/// w dowolnym miejscu. Wykluczony folder jest pomijany razem z zawartością. Obie strony separatora (\ i /)
/// są traktowane tak samo, więc wzorce z Windows działają na Linuksie.
/// <para>
/// „Uwzględnij” (pusta lista = wszystko): zostają pliki pasujące do wzorca i cała zawartość pasujących folderów;
/// foldery po drodze do nich też (inaczej nie byłoby ich gdzie skopiować). Reszta jest niewidoczna dla synchronizacji
/// - nie jest ani kopiowana, ani usuwana.
/// </para>
/// </summary>
public sealed class SyncFilter
{
    readonly List<(Regex Re, bool DirOnly)> _rules;
    readonly List<(Regex Re, bool DirOnly)> _includes;

    public SyncFilter(IEnumerable<string>? excludes, IEnumerable<string>? includes = null)
    {
        _rules = Parse(excludes);
        _includes = Parse(includes);
        // FFS zapisuje „wszystko” jako jeden wzorzec „*”.
        if (_includes.Count == 1 && _includes[0].Re.IsMatch("/")) _includes.Clear();
    }

    /// <summary>Filtr zadania: wykluczenia i „uwzględnij”.</summary>
    public static SyncFilter For(SyncJob job) => new(job.Excludes, job.Includes);

    static List<(Regex, bool)> Parse(IEnumerable<string>? patterns)
    {
        var list = new List<(Regex, bool)>();
        foreach (var raw in patterns ?? Enumerable.Empty<string>())
        {
            // FFS pozwala na kilka wzorców w jednym wierszu, rozdzielonych średnikiem albo |.
            foreach (var part in raw.Split(new[] { ';', '|', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var p = part.Trim().Replace('\\', '/');
                if (p.Length == 0) continue;
                bool dirOnly = p.EndsWith('/');
                p = p.TrimEnd('/');
                if (p.Length == 0) continue;
                if (!p.StartsWith('/') && !p.StartsWith('*')) p = "*/" + p;
                list.Add((new Regex("^" + ToRegex(p) + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), dirOnly));
            }
        }
        return list;
    }

    public bool IsEmpty => _rules.Count == 0 && _includes.Count == 0;

    /// <summary>Jest filtr „uwzględnij” (nie wszystko jest synchronizowane).</summary>
    public bool HasIncludes => _includes.Count > 0;

    static string ToRegex(string glob)
    {
        var sb = new StringBuilder();
        foreach (var c in glob)
        {
            sb.Append(c switch
            {
                '*' => ".*",
                '?' => ".",
                _ => Regex.Escape(c.ToString()),
            });
        }
        return sb.ToString();
    }

    static bool Matches(List<(Regex Re, bool DirOnly)> rules, string relative, bool isDirectory)
    {
        var path = "/" + relative.Replace('\\', '/');
        foreach (var (re, dirOnly) in rules)
        {
            if (dirOnly && !isDirectory) continue;
            if (re.IsMatch(path)) return true;
        }
        return false;
    }

    /// <summary>Czy pominąć element (wykluczenia). <paramref name="relative"/>: ścieżka względna bez separatora na początku.</summary>
    public bool IsExcluded(string relative, bool isDirectory) =>
        isDirectory && IsDeletedStaging(relative) || _rules.Count > 0 && Matches(_rules, relative, isDirectory);

    /// <summary>
    /// Folder, w którym program przez chwilę trzyma pliki właśnie usunięte (przed Koszem): nigdy nie jest
    /// synchronizowany, także gdy zadanie nie ma go na liście wykluczeń.
    /// </summary>
    static bool IsDeletedStaging(string relative) =>
        relative.AsSpan(relative.LastIndexOfAny('/', '\\') + 1).Equals(TreeCopy.DeletedStaging, StringComparison.OrdinalIgnoreCase);

    /// <summary>Czy element sam pasuje do filtra „uwzględnij” (bez patrzenia na foldery nadrzędne).</summary>
    public bool MatchesInclude(string relative, bool isDirectory) => _includes.Count == 0 || Matches(_includes, relative, isDirectory);

    /// <summary>
    /// Zostawia w wyniku skanu tylko elementy z „uwzględnij” (i foldery prowadzące do nich). Folder, z którego coś
    /// odpadło, trafia do <paramref name="protectedDirs"/> - lustro nie usunie go w całości.
    /// </summary>
    internal void ApplyIncludes(Dictionary<string, SyncEngine.Entry> result, HashSet<string> protectedDirs, SyncScanNotes? notes = null)
    {
        if (_includes.Count == 0) return;
        var included = new HashSet<string>(PathUtil.Comparer);   // pasuje sam albo leży w pasującym folderze
        var keep = new HashSet<string>(PathUtil.Comparer);
        // Od najkrótszych ścieżek: folder nadrzędny jest sprawdzony przed zawartością.
        foreach (var (rel, e) in result.OrderBy(kv => kv.Key.Length))
        {
            var parent = Path.GetDirectoryName(rel) ?? "";
            if ((parent.Length > 0 && included.Contains(parent)) || Matches(_includes, rel, e.IsDir))
            {
                included.Add(rel);
                for (var d = rel; d.Length > 0 && keep.Add(d); d = Path.GetDirectoryName(d) ?? "") { }
            }
        }
        foreach (var rel in result.Keys.Where(k => !keep.Contains(k)).ToList())
        {
            notes?.Hide(rel, result[rel].IsDir);
            result.Remove(rel);
            var parent = Path.GetDirectoryName(rel) ?? "";
            if (parent.Length > 0) protectedDirs.Add(parent);
        }
    }
}
