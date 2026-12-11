namespace Explorer3000.Services.Portal;

/// <summary>
/// Sprawdza, czy nazwa pliku pasuje do filtra z portalu. Wzorce glob (<c>*</c>, <c>?</c>, <c>[a-z]</c>, <c>[!x]</c>)
/// porównujemy bez rozróżniania wielkości liter (<c>*.jpg</c> łapie też <c>.JPG</c>, jak oczekują użytkownicy).
/// Typy MIME zamieniamy na wzorce przez bazę <see cref="MimeGlobs"/>, z dziedziczeniem (<c>text/plain</c>
/// obejmuje np. <c>text/x-csharp</c>) i gwiazdką (<c>image/*</c>). Foldery pokazujemy zawsze, bez pytania filtra.
/// </summary>
public sealed class FileFilterMatcher
{
    readonly List<string> _globs = new();
    readonly List<string> _mimes = new();
    readonly MimeGlobs _db;
    readonly bool _all;

    public FileFilterMatcher(PortalFilter? filter, MimeGlobs db)
    {
        _db = db;
        if (filter == null || filter.Rules.Count == 0)
        {
            _all = true;
            return;
        }
        foreach (var r in filter.Rules)
        {
            if (r.Kind == FilterRule.Glob)
            {
                if (r.Pattern is "*" or "*.*") _all = true;
                _globs.Add(r.Pattern);
            }
            else
            {
                var m = r.Pattern.Trim().ToLowerInvariant();
                if (m is "*" or "*/*" or "application/octet-stream") _all = true;
                _mimes.Add(m);
            }
        }
    }

    public bool AllowsAll => _all;

    public bool Matches(string fileName)
    {
        if (_all) return true;
        foreach (var g in _globs)
            if (Glob.IsMatch(fileName, g)) return true;
        if (_mimes.Count == 0) return false;
        foreach (var type in _db.TypesFor(fileName))
            foreach (var m in _mimes)
                if (_db.IsA(type, m)) return true;
        return false;
    }
}

/// <summary>Dopasowanie wzorca glob jak <c>fnmatch</c> (bez rozróżniania wielkości liter).</summary>
public static class Glob
{
    /// <summary>
    /// Klasyczne dopasowanie z powrotem do ostatniej gwiazdki: czas O(długość nazwy × długość wzorca),
    /// bez rekurencji (wzorce od programu wołającego nie mogą zawiesić okna).
    /// </summary>
    public static bool IsMatch(string text, string pattern)
    {
        int s = 0, p = 0, starP = -1, starS = 0;
        while (s < text.Length)
        {
            if (p < pattern.Length && pattern[p] == '*')
            {
                starP = p++;
                starS = s;
                continue;
            }
            if (p < pattern.Length && MatchOne(text[s], pattern, p, out int next))
            {
                s++;
                p = next;
                continue;
            }
            if (starP >= 0)
            {
                p = starP + 1;
                s = ++starS;
                continue;
            }
            return false;
        }
        while (p < pattern.Length && pattern[p] == '*') p++;
        return p == pattern.Length;
    }

    /// <summary>Jeden znak wzorca (<c>?</c>, klasa <c>[…]</c> albo zwykły znak) na pozycji <paramref name="p"/>.</summary>
    static bool MatchOne(char c, string pattern, int p, out int next)
    {
        char pc = pattern[p];
        next = p + 1;
        if (pc == '?') return true;
        if (pc == '[')
        {
            // „]” zaraz po „[” albo „[!” jest zwykłym znakiem klasy.
            int j = p + 1;
            if (j < pattern.Length && pattern[j] is '!' or '^') j++;
            if (j < pattern.Length && pattern[j] == ']') j++;
            int close = pattern.IndexOf(']', j);
            if (close > 0)
            {
                next = close + 1;
                return InClass(c, pattern.AsSpan(p + 1, close - p - 1));
            }
            // bez zamknięcia: „[” jako zwykły znak
        }
        return Same(c, pc);
    }

    static bool InClass(char c, ReadOnlySpan<char> cls)
    {
        bool negate = cls.Length > 0 && cls[0] is '!' or '^';
        if (negate) cls = cls[1..];
        bool found = false;
        char lc = char.ToLowerInvariant(c), uc = char.ToUpperInvariant(c);
        for (int i = 0; i < cls.Length; i++)
        {
            if (i + 2 < cls.Length && cls[i + 1] == '-')
            {
                char lo = cls[i], hi = cls[i + 2];
                if ((c >= lo && c <= hi) ||
                    (lc >= char.ToLowerInvariant(lo) && lc <= char.ToLowerInvariant(hi)) ||
                    (uc >= char.ToUpperInvariant(lo) && uc <= char.ToUpperInvariant(hi)))
                    found = true;
                i += 2;
            }
            else if (Same(c, cls[i])) found = true;
        }
        return found != negate;
    }

    static bool Same(char a, char b) => a == b || char.ToLowerInvariant(a) == char.ToLowerInvariant(b);
}

/// <summary>
/// Baza „typ MIME ↔ wzorce nazw” z shared-mime-info (<c>/usr/share/mime/globs2</c>, <c>aliases</c>, <c>subclasses</c>).
/// Bez bazy (np. w testach) wystarcza wbudowana lista najczęstszych typów.
/// </summary>
public sealed class MimeGlobs
{
    readonly List<(int Weight, string Mime, string Glob)> _globs = new();
    readonly Dictionary<string, string> _aliases = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, List<string>> _parents = new(StringComparer.OrdinalIgnoreCase);

    static readonly (string Mime, string Globs)[] BuiltIn =
    {
        ("image/png", "*.png"), ("image/jpeg", "*.jpg;*.jpeg;*.jpe"), ("image/gif", "*.gif"), ("image/webp", "*.webp"),
        ("image/svg+xml", "*.svg;*.svgz"), ("image/bmp", "*.bmp"), ("image/tiff", "*.tif;*.tiff"), ("image/heic", "*.heic;*.heif"),
        ("image/avif", "*.avif"), ("image/x-icon", "*.ico"), ("application/pdf", "*.pdf"), ("text/plain", "*.txt;*.text;*.log"),
        ("text/html", "*.html;*.htm"), ("text/csv", "*.csv"), ("text/markdown", "*.md;*.markdown"), ("application/json", "*.json"),
        ("application/xml", "*.xml"), ("application/zip", "*.zip"), ("application/x-7z-compressed", "*.7z"),
        ("application/gzip", "*.gz"), ("application/x-tar", "*.tar"), ("application/x-compressed-tar", "*.tar.gz;*.tgz"),
        ("audio/mpeg", "*.mp3"), ("audio/flac", "*.flac"), ("audio/ogg", "*.ogg;*.oga"), ("audio/x-wav", "*.wav"),
        ("video/mp4", "*.mp4;*.m4v"), ("video/x-matroska", "*.mkv"), ("video/webm", "*.webm"), ("video/quicktime", "*.mov"),
        ("application/msword", "*.doc"), ("application/vnd.openxmlformats-officedocument.wordprocessingml.document", "*.docx"),
        ("application/vnd.ms-excel", "*.xls"), ("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "*.xlsx"),
        ("application/vnd.ms-powerpoint", "*.ppt"), ("application/vnd.openxmlformats-officedocument.presentationml.presentation", "*.pptx"),
        ("application/vnd.oasis.opendocument.text", "*.odt"), ("application/vnd.oasis.opendocument.spreadsheet", "*.ods"),
        ("application/vnd.oasis.opendocument.presentation", "*.odp"), ("application/rtf", "*.rtf"), ("application/epub+zip", "*.epub"),
        ("application/x-shellscript", "*.sh"), ("text/x-python", "*.py"), ("text/javascript", "*.js;*.mjs"), ("text/css", "*.css"),
    };

    static readonly (string Child, string Parent)[] BuiltInParents =
    {
        ("text/html", "text/plain"), ("text/csv", "text/plain"), ("text/markdown", "text/plain"), ("application/json", "text/plain"),
        ("application/xml", "text/plain"), ("application/x-shellscript", "text/plain"), ("text/x-python", "text/plain"),
        ("text/javascript", "text/plain"), ("text/css", "text/plain"), ("application/epub+zip", "application/zip"),
    };

    public static MimeGlobs CreateBuiltIn()
    {
        var db = new MimeGlobs();
        foreach (var (mime, globs) in BuiltIn)
            foreach (var g in globs.Split(';'))
                db._globs.Add((50, mime, g));
        foreach (var (child, parent) in BuiltInParents) db.AddParent(child, parent);
        return db;
    }

    /// <summary>Wczytuje bazę z tekstów plików shared-mime-info (każdy może być null). Pusta baza → lista wbudowana.</summary>
    public static MimeGlobs Parse(string? globs2, string? aliases, string? subclasses)
    {
        if (string.IsNullOrWhiteSpace(globs2)) return CreateBuiltIn();
        var db = new MimeGlobs();
        foreach (var raw in globs2.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            var f = line.Split(':');
            if (f.Length < 3 || !int.TryParse(f[0], out var weight)) continue;
            // flagi (np. cs = rozróżniaj wielkość) pomijamy - porównujemy zawsze bez rozróżniania
            if (f[1].Length > 0 && f[2].Length > 0) db._globs.Add((weight, f[1], f[2]));
        }
        foreach (var raw in (aliases ?? "").Split('\n'))
        {
            var f = raw.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (f.Length == 2) db._aliases[f[0]] = f[1];
        }
        foreach (var raw in (subclasses ?? "").Split('\n'))
        {
            var f = raw.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (f.Length == 2) db.AddParent(f[0], f[1]);
        }
        return db;
    }

    void AddParent(string child, string parent)
    {
        if (!_parents.TryGetValue(child, out var list)) _parents[child] = list = new List<string>();
        if (!list.Contains(parent, StringComparer.OrdinalIgnoreCase)) list.Add(parent);
    }

    string Canonical(string mime) => _aliases.TryGetValue(mime, out var c) ? c : mime;

    // Wzorce „*.rozszerzenie” (prawie cała baza) w słowniku po rozszerzeniu, reszta sprawdzana po kolei.
    Dictionary<string, List<(int Weight, string Mime, string Glob)>>? _byExt;
    List<(int Weight, string Mime, string Glob)>? _other;

    void BuildIndex()
    {
        _byExt = new Dictionary<string, List<(int, string, string)>>(StringComparer.OrdinalIgnoreCase);
        _other = new List<(int, string, string)>();
        foreach (var g in _globs)
        {
            var ext = g.Glob.StartsWith("*.", StringComparison.Ordinal) ? g.Glob[2..] : null;
            if (ext != null && ext.Length > 0 && ext.IndexOfAny(new[] { '*', '?', '[' }) < 0)
            {
                if (!_byExt.TryGetValue(ext, out var list)) _byExt[ext] = list = new();
                list.Add(g);
            }
            else _other.Add(g);
        }
    }

    IEnumerable<(int Weight, string Mime, string Glob)> Candidates(string fileName)
    {
        if (_byExt == null) BuildIndex();
        for (int i = fileName.IndexOf('.'); i >= 0 && i < fileName.Length - 1; i = fileName.IndexOf('.', i + 1))
            if (_byExt!.TryGetValue(fileName[(i + 1)..], out var list))
                foreach (var g in list) yield return g;
        foreach (var g in _other!) yield return g;
    }

    /// <summary>Typy pasujące do nazwy: wszystkie z najwyższą wagą, a przy równej wadze z najdłuższym wzorcem.</summary>
    public IReadOnlyList<string> TypesFor(string fileName)
    {
        int bestWeight = -1, bestLen = -1;
        var result = new List<string>();
        foreach (var (weight, mime, glob) in Candidates(fileName))
        {
            if (!Glob.IsMatch(fileName, glob)) continue;
            if (weight > bestWeight || (weight == bestWeight && glob.Length > bestLen))
            {
                bestWeight = weight;
                bestLen = glob.Length;
                result.Clear();
            }
            if (weight == bestWeight && glob.Length == bestLen && !result.Contains(mime)) result.Add(mime);
        }
        return result;
    }

    /// <summary>Czy typ <paramref name="type"/> jest (albo dziedziczy z) <paramref name="wanted"/>; <c>image/*</c> łapie całą grupę.</summary>
    public bool IsA(string type, string wanted)
    {
        type = Canonical(type);
        bool wildcard = wanted.EndsWith("/*", StringComparison.Ordinal);
        if (!wildcard) wanted = Canonical(wanted);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<string>();
        queue.Enqueue(type);
        while (queue.Count > 0 && seen.Count < 64)
        {
            var t = queue.Dequeue();
            if (!seen.Add(t)) continue;
            if (wildcard ? t.StartsWith(wanted[..^1], StringComparison.OrdinalIgnoreCase) : t.Equals(wanted, StringComparison.OrdinalIgnoreCase))
                return true;
            if (_parents.TryGetValue(t, out var parents))
                foreach (var p in parents) queue.Enqueue(Canonical(p));
            // shared-mime-info: każdy text/* jest też text/plain
            if (t.StartsWith("text/", StringComparison.OrdinalIgnoreCase)) queue.Enqueue("text/plain");
        }
        return false;
    }
}
