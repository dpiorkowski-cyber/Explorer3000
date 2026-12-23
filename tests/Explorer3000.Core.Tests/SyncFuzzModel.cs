using Explorer3000.Models;

namespace Explorer3000.Core.Tests;

// Model synchronizacji zapisany niezależnie od silnika: co widać po każdej stronie, czego nie wolno ruszyć i jak
// ma wyglądać wynik. Nie korzysta z SyncFilter ani SyncEngine - wzorce filtrów są tylko w kilku prostych postaciach.

/// <summary>Filtr w postaciach „nazwa”, „*.roz”, „\folder\”, „*\folder\”, „*\nazwa” (wielkość liter bez znaczenia).</summary>
sealed class SyncFuzzFilter(IReadOnlyList<string> excludes, IReadOnlyList<string> includes)
{
    static bool Rule(string pattern, string rel, bool isDir)
    {
        bool dirOnly = pattern.EndsWith('\\');
        var p = pattern.TrimEnd('\\');
        if (dirOnly && !isDir) return false;
        var name = rel[(rel.LastIndexOf('/') + 1)..];
        if (p.StartsWith(@"*\")) return name.Equals(p[2..], StringComparison.OrdinalIgnoreCase);
        if (p.StartsWith('*')) return rel.EndsWith(p[1..], StringComparison.OrdinalIgnoreCase);
        if (p.StartsWith('\\')) return rel.Equals(p[1..], StringComparison.OrdinalIgnoreCase);
        return name.Equals(p, StringComparison.OrdinalIgnoreCase);
    }

    public bool Excluded(string rel, bool isDir) => excludes.Any(x => Rule(x, rel, isDir));
    public bool Matches(string rel, bool isDir) => includes.Count == 0 || includes.Any(x => Rule(x, rel, isDir));
}

static class SyncFuzzPaths
{
    public static string Parent(string rel) => rel.LastIndexOf('/') is var i and >= 0 ? rel[..i] : "";

    public static bool IsAtOrUnder(ISet<string> set, string rel)
    {
        for (var d = rel; d.Length > 0; d = Parent(d))
            if (set.Contains(d)) return true;
        return false;
    }

    /// <summary>Folder programu w korzeniu pary (kosz, wersje) albo coś w nim.</summary>
    public static bool IsService(string rel)
    {
        var first = rel.Split('/')[0];
        return first is ".explorer3000-wersje" or ".explorer3000-kosz";
    }

    public static IEnumerable<string> Ordered(IEnumerable<string> rels) =>
        rels.OrderBy(r => r.Replace('/', '\0'), StringComparer.Ordinal);
}

/// <summary>Jedna strona tak, jak widzi ją synchronizacja.</summary>
sealed class SyncFuzzView
{
    /// <summary>Pliki i foldery brane pod uwagę.</summary>
    public readonly Dictionary<string, SyncFuzzNode> Items = new(StringComparer.Ordinal);
    /// <summary>Foldery z pomijaną zawartością - nie wolno ich usunąć w całości.</summary>
    public readonly HashSet<string> Protected = new(StringComparer.Ordinal);
    public readonly HashSet<string> Links = new(StringComparer.Ordinal);
    /// <summary>Istnieje na dysku, ale synchronizacja tego nie widzi (wykluczone, poza „uwzględnij”).</summary>
    public readonly HashSet<string> Hidden = new(StringComparer.Ordinal);

    public static SyncFuzzView Of(Dictionary<string, SyncFuzzNode> full, SyncFuzzFilter filter, ISet<string> unread)
    {
        var view = new SyncFuzzView();
        var excluded = new HashSet<string>(StringComparer.Ordinal);
        var protectedBy = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rel in SyncFuzzPaths.Ordered(full.Keys))
        {
            var node = full[rel];
            var parent = SyncFuzzPaths.Parent(rel);
            if (SyncFuzzPaths.IsService(rel) || rel.EndsWith(".e3sync.tmp", StringComparison.Ordinal)) continue;
            if (SyncFuzzPaths.IsAtOrUnder(excluded, parent)) { view.Hidden.Add(rel); continue; }
            if (SyncFuzzPaths.IsAtOrUnder((ISet<string>)unread, parent)) continue;
            if (node.Kind == 'l')
            {
                // Dowiązanie do folderu dla filtrów jest folderem.
                if (filter.Excluded(rel, node.ToFolder)) { protectedBy.Add(parent); view.Hidden.Add(rel); }
                else view.Links.Add(rel);
                continue;
            }
            if (node.Kind == 'p') { view.Links.Add(rel); continue; } // potok: nigdy nie ruszany
            if (filter.Excluded(rel, node.Kind == 'd'))
            {
                excluded.Add(rel);
                view.Hidden.Add(rel);
                protectedBy.Add(parent);
                continue;
            }
            view.Items[rel] = node;
        }

        // „Uwzględnij”: pasujące, zawartość pasujących folderów i foldery po drodze.
        var included = new HashSet<string>(StringComparer.Ordinal);
        var keep = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rel in SyncFuzzPaths.Ordered(view.Items.Keys))
        {
            if (!included.Contains(SyncFuzzPaths.Parent(rel)) && !filter.Matches(rel, view.Items[rel].Kind == 'd')) continue;
            included.Add(rel);
            for (var d = rel; d.Length > 0; d = SyncFuzzPaths.Parent(d)) keep.Add(d);
        }
        foreach (var rel in view.Items.Keys.Where(k => !keep.Contains(k)).ToList())
        {
            view.Items.Remove(rel);
            view.Hidden.Add(rel);
            protectedBy.Add(SyncFuzzPaths.Parent(rel));
        }
        foreach (var dir in protectedBy)
            for (var d = dir; d.Length > 0; d = SyncFuzzPaths.Parent(d)) view.Protected.Add(d);
        return view;
    }
}

/// <summary>Obie strony pary przed synchronizacją i to, co z nich wynika.</summary>
sealed class SyncFuzzSides
{
    public readonly Dictionary<string, SyncFuzzNode>[] Full = new Dictionary<string, SyncFuzzNode>[2];
    public readonly SyncFuzzView[] View = new SyncFuzzView[2];
    public readonly HashSet<string> Unread;
    /// <summary>Po którejkolwiek stronie dowiązanie, potok albo folder nie do odczytu - tam nic się nie zmienia.</summary>
    public readonly HashSet<string> Blocked = new(StringComparer.Ordinal);

    public SyncFuzzSides(Dictionary<string, SyncFuzzNode> left, Dictionary<string, SyncFuzzNode> right,
        SyncFuzzFilter filter, IEnumerable<(FzSide Side, string Path)> unreadable)
    {
        Full[0] = left;
        Full[1] = right;
        var locked = new[] { new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal) };
        foreach (var (side, path) in unreadable) locked[(int)side].Add(path);
        for (int s = 0; s < 2; s++) View[s] = SyncFuzzView.Of(Full[s], filter, locked[s]);
        // Nieodczytany jest tylko folder, do którego skan naprawdę zagląda (widoczny albo odrzucony filtrem „uwzględnij”).
        Unread = new HashSet<string>(StringComparer.Ordinal);
        for (int s = 0; s < 2; s++)
            Unread.UnionWith(locked[s].Where(p => Full[s].TryGetValue(p, out var n) && n.Kind == 'd' && Scanned(s, p, filter)));
        Blocked.UnionWith(Unread);
        Blocked.UnionWith(View[0].Links);
        Blocked.UnionWith(View[1].Links);
        foreach (var path in Blocked)
            for (var d = SyncFuzzPaths.Parent(path); d.Length > 0; d = SyncFuzzPaths.Parent(d))
                foreach (var v in View)
                    if (v.Items.ContainsKey(d)) v.Protected.Add(d);
    }

    bool Scanned(int side, string path, SyncFuzzFilter filter)
    {
        if (SyncFuzzPaths.IsService(path)) return false;
        for (var d = path; d.Length > 0; d = SyncFuzzPaths.Parent(d))
            if (!Full[side].TryGetValue(d, out var n) || n.Kind != 'd' || filter.Excluded(d, true)) return false;
        return true;
    }
}

/// <summary>Jak synchronizacja ma zmienić parę.</summary>
sealed class SyncFuzzExpected
{
    public readonly Dictionary<string, SyncFuzzNode>[] Full;
    public readonly HashSet<string> Conflicts = new(StringComparer.Ordinal);

    readonly SyncFuzzSides _in;
    readonly SyncMode _mode;
    readonly Dictionary<string, SyncFuzzNode> _base;
    readonly bool _hourShift;
    readonly ILookup<string, string> _children;

    public SyncFuzzExpected(SyncFuzzSides sides, SyncMode mode, Dictionary<string, SyncFuzzNode> baseState, bool hourShift)
    {
        _in = sides;
        _mode = mode;
        _base = baseState;
        _hourShift = hourShift;
        Full = [new(sides.Full[0], StringComparer.Ordinal), new(sides.Full[1], StringComparer.Ordinal)];
        _children = SyncFuzzPaths.Ordered(sides.View[0].Items.Keys.Union(sides.View[1].Items.Keys, StringComparer.Ordinal))
            .ToLookup(SyncFuzzPaths.Parent, StringComparer.Ordinal);
        Walk("");
    }

    public static bool Same(SyncFuzzNode a, SyncFuzzNode b, bool hourShift)
    {
        if (a.Kind != b.Kind) return false;
        if (a.Kind != 'f') return true;
        if (a.Data.Length != b.Data.Length) return false;
        var diff = TimeSpan.FromTicks(Math.Abs(a.Ticks - b.Ticks));
        var tolerance = TimeSpan.FromSeconds(2);
        return diff <= tolerance || hourShift && (diff - TimeSpan.FromHours(1)).Duration() <= tolerance;
    }

    bool Same(SyncFuzzNode a, SyncFuzzNode b) => Same(a, b, _hourShift);

    void Walk(string parent)
    {
        foreach (var rel in _children[parent])
        {
            if (SyncFuzzPaths.IsAtOrUnder(_in.Blocked, rel)) continue;
            var l = _in.View[0].Items.GetValueOrDefault(rel);
            var r = _in.View[1].Items.GetValueOrDefault(rel);
            if (l != null && r != null) Both(rel, l, r);
            else if (l != null) Only(rel, 0, l);
            else if (r != null) Only(rel, 1, r);
        }
    }

    bool TwoWayLike => _mode is SyncMode.TwoWay or SyncMode.Merge;

    void Only(string rel, int side, SyncFuzzNode node)
    {
        bool dir = node.Kind == 'd';
        bool remove = false;
        switch (_mode)
        {
            case SyncMode.Mirror:
                remove = side == 1;
                break;
            case SyncMode.Update:
                if (side == 1) return;
                break;
            case SyncMode.TwoWay:
                remove = _base.TryGetValue(rel, out var was) && was.Kind == node.Kind && (dir ? Unchanged(side, rel) : Same(node, was));
                break;
        }
        if (remove)
        {
            if (dir && _in.View[side].Protected.Contains(rel)) Walk(rel);
            else Delete(side, rel);
            return;
        }
        if (!Place(1 - side, rel, node)) return;
        if (dir) Walk(rel);
    }

    void Both(string rel, SyncFuzzNode l, SyncFuzzNode r)
    {
        if (l.Kind == 'd' && r.Kind == 'd')
        {
            Walk(rel);
            return;
        }
        if (l.Kind != r.Kind)
        {
            // Lustro zastępuje; pozostałe - konflikt i nic w środku (folderu z pomijaną zawartością lustro też nie usunie).
            if (_mode != SyncMode.Mirror || _in.View[1].Protected.Contains(rel))
            {
                Conflicts.Add(rel);
                if (_mode == SyncMode.Mirror && r.Kind == 'd') Walk(rel);
                return;
            }
            Delete(1, rel);
            if (!Place(1, rel, l)) return;
            if (l.Kind == 'd') Walk(rel);
            return;
        }
        if (Same(l, r)) return;
        switch (_mode)
        {
            case SyncMode.Mirror:
                Full[1][rel] = l;
                return;
            case SyncMode.Update:
                if (l.Ticks - r.Ticks > TimeSpan.FromSeconds(2).Ticks) Full[1][rel] = l;
                return;
        }
        var was = _mode == SyncMode.TwoWay ? _base.GetValueOrDefault(rel) : null;
        bool changedL = was == null || !Same(l, was), changedR = was == null || !Same(r, was);
        if (changedL && changedR && Math.Abs(l.Ticks - r.Ticks) <= TimeSpan.FromSeconds(2).Ticks)
        {
            Conflicts.Add(rel);
            return;
        }
        if (changedL && !changedR || changedL == changedR && l.Ticks >= r.Ticks) Full[1][rel] = l;
        else Full[0][rel] = r;
    }

    bool Unchanged(int side, string dir) =>
        _in.View[side].Items.Where(kv => kv.Key.StartsWith(dir + "/", StringComparison.Ordinal))
            .All(kv => _base.TryGetValue(kv.Key, out var was) && was.Kind == kv.Value.Kind && (was.Kind == 'd' || Same(kv.Value, was)));

    bool Place(int side, string rel, SyncFuzzNode node)
    {
        if (_in.View[side].Hidden.Contains(rel) && _in.Full[side][rel].Kind != node.Kind)
        {
            Conflicts.Add(rel); // pod tą nazwą leży coś pomijanego innego rodzaju
            return false;
        }
        Full[side][rel] = node;
        return true;
    }

    void Delete(int side, string rel)
    {
        foreach (var k in Full[side].Keys.Where(k => k == rel || k.StartsWith(rel + "/", StringComparison.Ordinal)).ToList())
            Full[side].Remove(k);
    }

    /// <summary>
    /// Stan, do którego porównuje następna synchronizacja obustronna: to, co po przebiegu jest takie samo po obu
    /// stronach; dla reszty, która gdzieś jeszcze jest - poprzedni wpis (inaczej nie wiadomo, kto zmienił i usunął).
    /// Konflikt i dowiązanie kasują wpis, folder nie do odczytu zostawia go. To, co przebieg sam skopiował albo
    /// utworzył, jest zsynchronizowane, nawet gdy po drugiej stronie już tego nie ma.
    /// </summary>
    public static Dictionary<string, SyncFuzzNode> NextBase(Dictionary<string, SyncFuzzNode> old, SyncFuzzSides before,
        SyncFuzzSides exec, SyncFuzzSides after, ISet<string> conflicts, bool hourShift)
    {
        var next = new Dictionary<string, SyncFuzzNode>(StringComparer.Ordinal);
        var l = after.View[0].Items;
        var r = after.View[1].Items;
        // Dowiązanie albo potok - także taki, który był przy analizie (nic o tym miejscu wtedy nie ustalono).
        var links = new HashSet<string>(StringComparer.Ordinal);
        foreach (var view in before.View.Concat(after.View)) links.UnionWith(view.Links);
        // Strona, na której coś było przy analizie, opustoszała w trakcie (odłączony dysk?): poprzedni stan zostaje.
        bool Vanished(int side) => before.View[side].Items.Count > 0 && after.View[side].Items.Count == 0 && after.View[1 - side].Items.Count > 0;
        if (old.Count > 0 && (Vanished(0) || Vanished(1))) return new(old, StringComparer.Ordinal);
        foreach (var (rel, a) in l)
            if (r.TryGetValue(rel, out var b) && Same(a, b, hourShift)) next[rel] = a;
        // Takie samo przy analizie i potem zmienione albo usunięte po jednej stronie: synchronizowane było to z analizy.
        foreach (var (rel, a) in before.View[0].Items)
        {
            if (before.View[1].Items.TryGetValue(rel, out var b) && Same(a, b, hourShift) && !next.ContainsKey(rel) &&
                (l.ContainsKey(rel) || r.ContainsKey(rel)) && !SyncFuzzPaths.IsAtOrUnder(links, rel))
                next[rel] = a;
        }
        foreach (var (rel, was) in old)
        {
            if (next.ContainsKey(rel)) continue;
            if (SyncFuzzPaths.IsAtOrUnder(before.Unread, rel)) next[rel] = was;
            else if (!SyncFuzzPaths.IsAtOrUnder(conflicts, rel) && !SyncFuzzPaths.IsAtOrUnder(links, rel) && (l.ContainsKey(rel) || r.ContainsKey(rel)))
                next[rel] = was;
        }
        for (int to = 0; to < 2; to++)
        {
            foreach (var (rel, now) in after.View[to].Items)
            {
                if (exec.View[to].Items.GetValueOrDefault(rel) == now || !before.View[1 - to].Items.TryGetValue(rel, out var from)) continue;
                bool same = l.TryGetValue(rel, out var a) && r.TryGetValue(rel, out var b) && Same(a, b, hourShift);
                if (!same && from.Kind == now.Kind && !SyncFuzzPaths.IsAtOrUnder(links, rel)) next[rel] = from;
            }
        }
        return next;
    }
}
