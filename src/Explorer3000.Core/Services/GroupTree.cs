using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>Grupa w drzewie (ulubione, zadania synchronizacji, przypięte): podgrupy i elementy w kolejności z konfiguracji.</summary>
public sealed class GroupNode<T>
{
    /// <summary>Pełna ścieżka („Skrypty/Serwery”); "" = najwyższy poziom.</summary>
    public string Path { get; init; } = "";
    public string Name { get; init; } = "";
    public List<GroupNode<T>> Groups { get; } = new();
    public List<T> Items { get; } = new();

    /// <summary>Liczba elementów w grupie i wszystkich podgrupach.</summary>
    public int Total => Items.Count + Groups.Sum(g => g.Total);

    /// <summary>Elementy grupy i wszystkich podgrup w kolejności wyświetlania (najpierw podgrupy, potem elementy).</summary>
    public IEnumerable<T> AllItems => Groups.SelectMany(g => g.AllItems).Concat(Items);
}

/// <summary>
/// Grupy i podgrupy (ścieżki z „/” jak w hostach) dla dowolnej listy elementów w konfiguracji - ta sama logika
/// w ulubionych, synchronizacji i przypiętych (decyzja właściciela: spójnie wszędzie). Lista grup trzyma kolejność
/// i puste grupy, element trzyma swoją grupę. Przeciąganie: element do grupy albo przed inny element, grupa przed / za
/// inną grupą (także pod innego rodzica) albo do środka (podgrupa).
/// </summary>
public sealed class GroupTree<T> where T : class
{
    static readonly StringComparer Cmp = StringComparer.CurrentCultureIgnoreCase;
    static readonly StringComparison Cmpn = StringComparison.CurrentCultureIgnoreCase;

    readonly Func<List<T>> _items;
    readonly Func<T, string> _getGroup;
    readonly Action<T, string> _setGroup;
    readonly Func<List<string>> _getGroups;
    readonly Action<List<string>> _setGroups;
    readonly Func<List<string>> _getCollapsed;
    readonly Action<List<string>> _setCollapsed;

    public GroupTree(Func<List<T>> items, Func<T, string> getGroup, Action<T, string> setGroup,
        Func<List<string>> getGroups, Action<List<string>> setGroups,
        Func<List<string>> getCollapsed, Action<List<string>> setCollapsed)
    {
        _items = items;
        _getGroup = getGroup;
        _setGroup = setGroup;
        _getGroups = getGroups;
        _setGroups = setGroups;
        _getCollapsed = getCollapsed;
        _setCollapsed = setCollapsed;
    }

    List<T> Items => _items();
    List<string> Groups { get => _getGroups(); set => _setGroups(value); }
    List<string> Collapsed { get => _getCollapsed(); set => _setCollapsed(value); }
    string GroupOf(T item) => _getGroup(item) ?? "";

    /// <summary>„ a / /b ” → „a/b”.</summary>
    public static string NormalizePath(string? path) =>
        string.Join("/", (path ?? "").Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    public static string ParentOf(string path) => path.LastIndexOf('/') is var i && i >= 0 ? path[..i] : "";
    public static string LeafOf(string path) => path.LastIndexOf('/') is var i && i >= 0 ? path[(i + 1)..] : path;

    static bool IsSelfOrInside(string path, string group) =>
        path.Equals(group, Cmpn) || path.StartsWith(group + "/", Cmpn);

    /// <summary>Grupy z elementów i ich przodkowie trafiają do listy (na koniec), bez powtórzeń; zwinięte tylko istniejące.</summary>
    public void Normalize()
    {
        foreach (var f in Items) _setGroup(f, NormalizePath(GroupOf(f)));
        var list = new List<string>();
        void AddWithParents(string g)
        {
            if (g.Length == 0) return;
            var parent = ParentOf(g);
            if (parent.Length > 0) AddWithParents(parent);
            if (!list.Contains(g, Cmp)) list.Add(g);
        }
        foreach (var g in Groups.Select(NormalizePath)) AddWithParents(g);
        foreach (var f in Items) AddWithParents(GroupOf(f));
        // Ta sama grupa inną wielkością liter: element dostaje pisownię z listy.
        foreach (var f in Items.Where(f => GroupOf(f).Length > 0))
            _setGroup(f, list.First(g => g.Equals(GroupOf(f), Cmpn)));
        Groups = list;
        Collapsed = Collapsed.Select(NormalizePath).Where(g => list.Contains(g, Cmp)).Distinct(Cmp).ToList();
    }

    /// <summary>Drzewo do wyświetlenia: grupy w kolejności z listy, elementy w kolejności z konfiguracji.</summary>
    public GroupNode<T> Build()
    {
        Normalize();
        var root = new GroupNode<T>();
        var nodes = new Dictionary<string, GroupNode<T>>(Cmp) { [""] = root };
        foreach (var g in Groups)
        {
            var node = new GroupNode<T> { Path = g, Name = LeafOf(g) };
            nodes[g] = node;
            nodes[ParentOf(g)].Groups.Add(node); // rodzic jest wcześniej (Normalize dodaje przodków przed dziećmi)
        }
        foreach (var f in Items) nodes[GroupOf(f)].Items.Add(f);
        return root;
    }

    public bool IsCollapsed(string group) => Collapsed.Contains(group, Cmp);

    public void SetCollapsed(string group, bool collapsed)
    {
        var list = Collapsed;
        list.RemoveAll(g => g.Equals(group, Cmpn));
        if (collapsed) list.Add(group);
        Collapsed = list;
    }

    /// <summary>„Zwiń / rozwiń wszystkie”.</summary>
    public void SetAllCollapsed(bool collapsed)
    {
        Normalize();
        Collapsed = collapsed ? Groups.ToList() : new();
    }

    /// <summary>Nowa (pusta) grupa na końcu rodzica. False, gdy nazwa pusta albo grupa już jest.</summary>
    public bool AddGroup(string path)
    {
        Normalize();
        path = NormalizePath(path);
        if (path.Length == 0 || Groups.Contains(path, Cmp)) return false;
        var list = Groups;
        list.Add(path);
        Groups = list;
        Normalize();
        Expand(ParentOf(path)); // żeby nową grupę było widać
        return true;
    }

    /// <summary>Rozwija grupę razem z nadrzędnymi, żeby jej zawartość było widać.</summary>
    public void Expand(string group)
    {
        for (var p = NormalizePath(group); p.Length > 0; p = ParentOf(p)) SetCollapsed(p, false);
    }

    /// <summary>Czy grupa istnieje (bez względu na wielkość liter).</summary>
    public bool HasGroup(string path) => Groups.Contains(NormalizePath(path), Cmp);

    /// <summary>
    /// Zmiana nazwy albo przeniesienie grupy z podgrupami i elementami (np. „A/B” → „C/B”). Gdy docelowa już jest,
    /// zawartość się łączy. False, gdy nic się nie zmienia albo cel jest wewnątrz przenoszonej grupy.
    /// </summary>
    public bool RenameGroup(string from, string to)
    {
        Normalize();
        from = NormalizePath(from);
        to = NormalizePath(to);
        if (from.Length == 0 || to.Length == 0 || from.Equals(to, StringComparison.CurrentCulture)) return false;
        if (!from.Equals(to, Cmpn) && IsSelfOrInside(to, from)) return false;
        string Map(string p) => to + p[from.Length..];
        int at = Groups.FindIndex(g => g.Equals(from, Cmpn));
        var moved = Groups.Where(g => IsSelfOrInside(g, from)).ToList();
        var rest = Groups.Where(g => !IsSelfOrInside(g, from)).ToList();
        var mapped = moved.Select(Map).Where(m => !rest.Contains(m, Cmp)).ToList();
        int insert = Math.Min(Math.Max(0, at), rest.Count);
        rest.InsertRange(insert, mapped);
        Groups = rest;
        foreach (var f in Items.Where(f => IsSelfOrInside(GroupOf(f), from))) _setGroup(f, Map(GroupOf(f)));
        Collapsed = Collapsed.Select(g => IsSelfOrInside(g, from) ? Map(g) : g).ToList();
        Normalize();
        return true;
    }

    /// <summary>Usuwa grupę; jej elementy i podgrupy przechodzą do grupy nadrzędnej.</summary>
    public void DeleteGroup(string path)
    {
        Normalize();
        path = NormalizePath(path);
        if (path.Length == 0) return;
        var parent = ParentOf(path);
        var groups = Groups;
        groups.RemoveAll(g => g.Equals(path, Cmpn));
        var collapsed = Collapsed;
        collapsed.RemoveAll(g => g.Equals(path, Cmpn));
        string Up(string p) => parent.Length == 0 ? p[(path.Length + 1)..] : parent + p[path.Length..];
        var list = new List<string>();
        foreach (var g in groups)
        {
            var n = g.StartsWith(path + "/", Cmpn) ? Up(g) : g;
            if (!list.Contains(n, Cmp)) list.Add(n);
        }
        Groups = list;
        Collapsed = collapsed.Select(g => g.StartsWith(path + "/", Cmpn) ? Up(g) : g).ToList();
        foreach (var f in Items)
        {
            var g = GroupOf(f);
            if (g.Equals(path, Cmpn)) _setGroup(f, parent);
            else if (g.StartsWith(path + "/", Cmpn)) _setGroup(f, Up(g));
        }
        Normalize();
    }

    /// <summary>
    /// Element do grupy <paramref name="group"/>: przed elementem <paramref name="before"/> (z tej grupy), a bez niego na koniec grupy.
    /// </summary>
    public bool MoveItem(T item, string group, T? before = null)
    {
        Normalize();
        group = NormalizePath(group);
        var items = Items;
        if (!items.Contains(item) || ReferenceEquals(item, before)) return false;
        if (group.Length > 0 && !Groups.Contains(group, Cmp))
        {
            var g = Groups;
            g.Add(group);
            Groups = g;
        }
        items.Remove(item);
        _setGroup(item, group);
        int index;
        if (before != null && items.IndexOf(before) is var b && b >= 0) index = b;
        else
        {
            // Za ostatnim elementem tej grupy (kolejność w liście = kolejność w grupie), a gdy pusta - na koniec.
            int last = items.FindLastIndex(f => GroupOf(f).Equals(group, Cmpn));
            index = last >= 0 ? last + 1 : items.Count;
        }
        items.Insert(index, item);
        Normalize();
        if (group.Length > 0) SetCollapsed(group, false);
        return true;
    }

    /// <summary>Czy grupę da się postawić przed / za <paramref name="target"/> (nie w sobie ani w swojej podgrupie).</summary>
    public static bool CanPlaceGroup(string path, string target) =>
        !IsSelfOrInside(NormalizePath(target), NormalizePath(path));

    /// <summary>Czy grupę da się wrzucić do środka <paramref name="parent"/> ("" = najwyższy poziom).</summary>
    public static bool CanPlaceGroupInto(string path, string parent)
    {
        path = NormalizePath(path);
        parent = NormalizePath(parent);
        // Ten sam rodzic też wolno: grupa przechodzi na koniec rodzica.
        return path.Length > 0 && !(parent.Length > 0 && IsSelfOrInside(parent, path));
    }

    /// <summary>Grupa przed (<paramref name="after"/> = false) albo za grupą <paramref name="target"/> - u rodzica celu.</summary>
    public bool PlaceGroup(string path, string target, bool after)
    {
        path = NormalizePath(path);
        target = NormalizePath(target);
        if (!CanPlaceGroup(path, target)) return false;
        var newPath = Rehome(path, ParentOf(target));
        if (newPath == null) return false;
        target = Groups.FirstOrDefault(g => g.Equals(target, Cmpn)) ?? target;
        MoveBlock(newPath, target, after);
        return true;
    }

    /// <summary>Grupa do środka <paramref name="parent"/> (na koniec jego podgrup); "" = najwyższy poziom.</summary>
    public bool PlaceGroupInto(string path, string parent)
    {
        path = NormalizePath(path);
        parent = NormalizePath(parent);
        if (!CanPlaceGroupInto(path, parent)) return false;
        var newPath = Rehome(path, parent);
        if (newPath == null) return false;
        // Na koniec rodzica: za ostatnią grupą z tym samym rodzicem.
        var siblings = Groups.Where(g => ParentOf(g).Equals(parent, Cmpn) && !g.Equals(newPath, Cmpn)).ToList();
        if (siblings.Count > 0) MoveBlock(newPath, siblings[^1], after: true);
        if (parent.Length > 0) SetCollapsed(parent, false);
        return true;
    }

    /// <summary>Zmienia rodzica grupy (z podgrupami i elementami); zwraca nową ścieżkę (scaloną, gdy taka już była).</summary>
    string? Rehome(string path, string parent)
    {
        Normalize();
        if (!Groups.Contains(path, Cmp)) return null;
        var newPath = parent.Length == 0 ? LeafOf(path) : parent + "/" + LeafOf(path);
        if (!newPath.Equals(path, Cmpn)) RenameGroup(path, newPath);
        return Groups.FirstOrDefault(g => g.Equals(newPath, Cmpn));
    }

    /// <summary>Przestawia grupę razem z podgrupami przed / za blok grupy <paramref name="target"/>.</summary>
    void MoveBlock(string path, string target, bool after)
    {
        if (path.Equals(target, Cmpn)) return;
        var block = Groups.Where(g => IsSelfOrInside(g, path)).ToList();
        var rest = Groups.Where(g => !IsSelfOrInside(g, path)).ToList();
        int t = rest.FindIndex(g => g.Equals(target, Cmpn));
        if (t < 0) return;
        int insert = t;
        if (after)
        {
            insert = t + 1;
            while (insert < rest.Count && rest[insert].StartsWith(target + "/", Cmpn)) insert++;
        }
        rest.InsertRange(insert, block);
        Groups = rest;
    }

    /// <summary>Przesunięcie elementu w obrębie jego grupy o <paramref name="delta"/> (menu „Przesuń wyżej / niżej”).</summary>
    public bool MoveWithinGroup(T item, int delta)
    {
        var items = Items;
        var same = items.Where(f => GroupOf(f).Equals(GroupOf(item), Cmpn)).ToList();
        int i = same.IndexOf(item), j = i + delta;
        if (i < 0 || j < 0 || j >= same.Count) return false;
        var other = same[j];
        int a = items.IndexOf(item), b = items.IndexOf(other);
        (items[a], items[b]) = (items[b], items[a]);
        return true;
    }

    /// <summary>Czy w grupie da się przesunąć element wyżej / niżej.</summary>
    public bool CanMoveWithinGroup(T item, int delta)
    {
        var same = Items.Where(f => GroupOf(f).Equals(GroupOf(item), Cmpn)).ToList();
        int j = same.IndexOf(item) + delta;
        return same.Contains(item) && j >= 0 && j < same.Count;
    }
}

/// <summary>Drzewa grup w konfiguracji: ulubione, zadania synchronizacji, przypięte.</summary>
public static class Trees
{
    public static GroupTree<FavoriteFile> Favorites(AppConfig cfg) => new(
        () => cfg.Favorites ??= new(), f => f.Group ?? "", (f, g) => f.Group = g,
        () => cfg.FavoriteGroups ??= new(), v => cfg.FavoriteGroups = v,
        () => cfg.FavoriteGroupsCollapsed ??= new(), v => cfg.FavoriteGroupsCollapsed = v);

    /// <summary>Zadania synchronizacji: <see cref="SyncJob.Group"/> null = bez grupy.</summary>
    public static GroupTree<SyncJob> Sync(AppConfig cfg) => new(
        () => cfg.SyncJobs ??= new(), j => j.Group ?? "", (j, g) => j.Group = g.Length == 0 ? null : g,
        () => cfg.SyncGroups ??= new(), v => cfg.SyncGroups = v,
        () => cfg.SyncGroupsCollapsed ??= new(), v => cfg.SyncGroupsCollapsed = v);

    /// <summary>Przypięte foldery w pasku bocznym: <see cref="PinnedFolder.Group"/> null = bez grupy.</summary>
    public static GroupTree<PinnedFolder> Pinned(AppConfig cfg) => new(
        () => cfg.Pinned ??= new(), p => p.Group ?? "", (p, g) => p.Group = g.Length == 0 ? null : g,
        () => cfg.PinnedGroups ??= new(), v => cfg.PinnedGroups = v,
        () => cfg.PinnedGroupsCollapsed ??= new(), v => cfg.PinnedGroupsCollapsed = v);
}
