using System.Text;
using System.Text.RegularExpressions;

namespace Explorer3000.Services.Sync;

/// <summary>
/// Wykluczenia w składni FreeFileSync. Ścieżki są względne wobec folderu pary i zaczynają się od separatora:
/// <c>\Folder\</c> (końcowy separator = tylko folder), <c>\plik.txt</c>, <c>*\thumbs.db</c> (gwiazdka obejmuje
/// też separatory), <c>?</c> (jeden znak). Wzorzec bez separatora na początku i bez gwiazdki pasuje do nazwy
/// w dowolnym miejscu. Wykluczony folder jest pomijany razem z zawartością. Obie strony separatora (\ i /)
/// są traktowane tak samo, więc wzorce z Windows działają na Linuksie.
/// </summary>
public sealed class SyncFilter
{
    readonly List<(Regex Re, bool DirOnly)> _rules = new();

    public SyncFilter(IEnumerable<string>? excludes)
    {
        foreach (var raw in excludes ?? Enumerable.Empty<string>())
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
                _rules.Add((new Regex("^" + ToRegex(p) + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), dirOnly));
            }
        }
    }

    public bool IsEmpty => _rules.Count == 0;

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

    /// <summary>Czy pominąć element. <paramref name="relative"/>: ścieżka względna bez separatora na początku.</summary>
    public bool IsExcluded(string relative, bool isDirectory)
    {
        if (_rules.Count == 0) return false;
        var path = "/" + relative.Replace('\\', '/');
        foreach (var (re, dirOnly) in _rules)
        {
            if (dirOnly && !isDirectory) continue;
            if (re.IsMatch(path)) return true;
        }
        return false;
    }
}
