using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>Grupa ulubionych w drzewie panelu: podgrupy i pliki (w kolejności z konfiguracji).</summary>
public sealed class FavoriteGroupNode
{
    /// <summary>Pełna ścieżka („Skrypty/Serwery”); "" = najwyższy poziom.</summary>
    public string Path { get; init; } = "";
    public string Name { get; init; } = "";
    public List<FavoriteGroupNode> Groups { get; } = new();
    public List<FavoriteFile> Items { get; } = new();

    /// <summary>Liczba plików w grupie i wszystkich podgrupach.</summary>
    public int Total => Items.Count + Groups.Sum(g => g.Total);
}

/// <summary>
/// Grupy w panelu ulubionych (Windows i Linux): ścieżki z „/” jak w hostach. <see cref="AppConfig.FavoriteGroups"/> trzyma
/// kolejność i puste grupy, plik trzyma swoją grupę w <see cref="FavoriteFile.Group"/>. Przeciąganie: plik do grupy albo
/// przed inny plik, grupa przed / za inną grupą (także pod innego rodzica) albo do środka (podgrupa).
/// </summary>
public static class FavoritesTree
{
    static readonly StringComparer Cmp = StringComparer.CurrentCultureIgnoreCase;
    static readonly StringComparison Cmpn = StringComparison.CurrentCultureIgnoreCase;

    /// <summary>„ a / /b ” → „a/b”.</summary>
    public static string NormalizePath(string? path) =>
        string.Join("/", (path ?? "").Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    public static string ParentOf(string path) => path.LastIndexOf('/') is var i && i >= 0 ? path[..i] : "";
    public static string LeafOf(string path) => path.LastIndexOf('/') is var i && i >= 0 ? path[(i + 1)..] : path;

    static bool IsSelfOrInside(string path, string group) =>
        path.Equals(group, Cmpn) || path.StartsWith(group + "/", Cmpn);

    /// <summary>Grupy z plików i ich przodkowie trafiają do listy (na koniec), bez powtórzeń; zwinięte tylko istniejące.</summary>
    public static void Normalize(AppConfig cfg)
    {
        cfg.Favorites ??= new();
        cfg.FavoriteGroups ??= new();
        cfg.FavoriteGroupsCollapsed ??= new();
        foreach (var f in cfg.Favorites) f.Group = NormalizePath(f.Group);
        var list = new List<string>();
        void AddWithParents(string g)
        {
            if (g.Length == 0) return;
            var parent = ParentOf(g);
            if (parent.Length > 0) AddWithParents(parent);
            if (!list.Contains(g, Cmp)) list.Add(g);
        }
        foreach (var g in cfg.FavoriteGroups.Select(NormalizePath)) AddWithParents(g);
        foreach (var f in cfg.Favorites) AddWithParents(f.Group);
        // Ta sama grupa inną wielkością liter: plik dostaje pisownię z listy.
        foreach (var f in cfg.Favorites.Where(f => f.Group.Length > 0))
            f.Group = list.First(g => g.Equals(f.Group, Cmpn));
        cfg.FavoriteGroups = list;
        cfg.FavoriteGroupsCollapsed = cfg.FavoriteGroupsCollapsed.Select(NormalizePath)
            .Where(g => list.Contains(g, Cmp)).Distinct(Cmp).ToList();
    }

    /// <summary>Drzewo do wyświetlenia: grupy w kolejności z listy, pliki w kolejności z konfiguracji.</summary>
    public static FavoriteGroupNode Build(AppConfig cfg)
    {
        Normalize(cfg);
        var root = new FavoriteGroupNode();
        var nodes = new Dictionary<string, FavoriteGroupNode>(Cmp) { [""] = root };
        foreach (var g in cfg.FavoriteGroups)
        {
            var node = new FavoriteGroupNode { Path = g, Name = LeafOf(g) };
            nodes[g] = node;
            nodes[ParentOf(g)].Groups.Add(node); // rodzic jest wcześniej (Normalize dodaje przodków przed dziećmi)
        }
        foreach (var f in cfg.Favorites) nodes[f.Group].Items.Add(f);
        return root;
    }

    public static bool IsCollapsed(AppConfig cfg, string group) => cfg.FavoriteGroupsCollapsed.Contains(group, Cmp);

    public static void SetCollapsed(AppConfig cfg, string group, bool collapsed)
    {
        cfg.FavoriteGroupsCollapsed.RemoveAll(g => g.Equals(group, Cmpn));
        if (collapsed) cfg.FavoriteGroupsCollapsed.Add(group);
    }

    /// <summary>„Zwiń / rozwiń wszystkie”.</summary>
    public static void SetAllCollapsed(AppConfig cfg, bool collapsed)
    {
        Normalize(cfg);
        cfg.FavoriteGroupsCollapsed = collapsed ? cfg.FavoriteGroups.ToList() : new();
    }

    /// <summary>Nowa (pusta) grupa na końcu rodzica. False, gdy nazwa pusta albo grupa już jest.</summary>
    public static bool AddGroup(AppConfig cfg, string path)
    {
        Normalize(cfg);
        path = NormalizePath(path);
        if (path.Length == 0 || cfg.FavoriteGroups.Contains(path, Cmp)) return false;
        cfg.FavoriteGroups.Add(path);
        Normalize(cfg);
        // Rodzic rozwinięty, żeby nowa grupa była widać.
        for (var p = ParentOf(path); p.Length > 0; p = ParentOf(p)) SetCollapsed(cfg, p, false);
        return true;
    }

    /// <summary>
    /// Zmiana nazwy albo przeniesienie grupy z podgrupami i plikami (np. „A/B” → „C/B”). Gdy docelowa już jest,
    /// zawartość się łączy. False, gdy nic się nie zmienia albo cel jest wewnątrz przenoszonej grupy.
    /// </summary>
    public static bool RenameGroup(AppConfig cfg, string from, string to)
    {
        Normalize(cfg);
        from = NormalizePath(from);
        to = NormalizePath(to);
        if (from.Length == 0 || to.Length == 0 || from.Equals(to, StringComparison.CurrentCulture)) return false;
        if (!from.Equals(to, Cmpn) && IsSelfOrInside(to, from)) return false;
        string Map(string p) => to + p[from.Length..];
        int at = cfg.FavoriteGroups.FindIndex(g => g.Equals(from, Cmpn));
        var moved = cfg.FavoriteGroups.Where(g => IsSelfOrInside(g, from)).ToList();
        var rest = cfg.FavoriteGroups.Where(g => !IsSelfOrInside(g, from)).ToList();
        var mapped = moved.Select(Map).Where(m => !rest.Contains(m, Cmp)).ToList();
        int insert = Math.Min(Math.Max(0, at), rest.Count);
        rest.InsertRange(insert, mapped);
        cfg.FavoriteGroups = rest;
        foreach (var f in cfg.Favorites.Where(f => IsSelfOrInside(f.Group, from))) f.Group = Map(f.Group);
        cfg.FavoriteGroupsCollapsed = cfg.FavoriteGroupsCollapsed.Select(g => IsSelfOrInside(g, from) ? Map(g) : g).ToList();
        Normalize(cfg);
        return true;
    }

    /// <summary>Usuwa grupę; jej pliki i podgrupy przechodzą do grupy nadrzędnej.</summary>
    public static void DeleteGroup(AppConfig cfg, string path)
    {
        Normalize(cfg);
        path = NormalizePath(path);
        if (path.Length == 0) return;
        var parent = ParentOf(path);
        int at = cfg.FavoriteGroups.FindIndex(g => g.Equals(path, Cmpn));
        cfg.FavoriteGroups.RemoveAll(g => g.Equals(path, Cmpn));
        cfg.FavoriteGroupsCollapsed.RemoveAll(g => g.Equals(path, Cmpn));
        string Up(string p) => parent.Length == 0 ? p[(path.Length + 1)..] : parent + p[path.Length..];
        var list = new List<string>();
        foreach (var g in cfg.FavoriteGroups)
        {
            var n = g.StartsWith(path + "/", Cmpn) ? Up(g) : g;
            if (!list.Contains(n, Cmp)) list.Add(n);
        }
        cfg.FavoriteGroups = list;
        cfg.FavoriteGroupsCollapsed = cfg.FavoriteGroupsCollapsed.Select(g => g.StartsWith(path + "/", Cmpn) ? Up(g) : g).ToList();
        foreach (var f in cfg.Favorites)
        {
            if (f.Group.Equals(path, Cmpn)) f.Group = parent;
            else if (f.Group.StartsWith(path + "/", Cmpn)) f.Group = Up(f.Group);
        }
        Normalize(cfg);
    }

    /// <summary>
    /// Plik do grupy <paramref name="group"/>: przed plikiem <paramref name="before"/> (z tej grupy), a bez niego na koniec grupy.
    /// </summary>
    public static bool MoveItem(AppConfig cfg, FavoriteFile item, string group, FavoriteFile? before = null)
    {
        Normalize(cfg);
        group = NormalizePath(group);
        if (!cfg.Favorites.Contains(item) || ReferenceEquals(item, before)) return false;
        if (group.Length > 0 && !cfg.FavoriteGroups.Contains(group, Cmp)) cfg.FavoriteGroups.Add(group);
        cfg.Favorites.Remove(item);
        item.Group = group;
        int index;
        if (before != null && cfg.Favorites.IndexOf(before) is var b && b >= 0) index = b;
        else
        {
            // Za ostatnim plikiem tej grupy (kolejność w liście = kolejność w grupie), a gdy pusta - na koniec.
            int last = cfg.Favorites.FindLastIndex(f => f.Group.Equals(group, Cmpn));
            index = last >= 0 ? last + 1 : cfg.Favorites.Count;
        }
        cfg.Favorites.Insert(index, item);
        Normalize(cfg);
        if (group.Length > 0) SetCollapsed(cfg, group, false);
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
    public static bool PlaceGroup(AppConfig cfg, string path, string target, bool after)
    {
        path = NormalizePath(path);
        target = NormalizePath(target);
        if (!CanPlaceGroup(path, target)) return false;
        var newPath = Rehome(cfg, path, ParentOf(target));
        if (newPath == null) return false;
        target = cfg.FavoriteGroups.FirstOrDefault(g => g.Equals(target, Cmpn)) ?? target;
        MoveBlock(cfg, newPath, target, after);
        return true;
    }

    /// <summary>Grupa do środka <paramref name="parent"/> (na koniec jego podgrup); "" = najwyższy poziom.</summary>
    public static bool PlaceGroupInto(AppConfig cfg, string path, string parent)
    {
        path = NormalizePath(path);
        parent = NormalizePath(parent);
        if (!CanPlaceGroupInto(path, parent)) return false;
        var newPath = Rehome(cfg, path, parent);
        if (newPath == null) return false;
        // Na koniec rodzica: za ostatnią grupą z tym samym rodzicem.
        var siblings = cfg.FavoriteGroups.Where(g => ParentOf(g).Equals(parent, Cmpn) && !g.Equals(newPath, Cmpn)).ToList();
        if (siblings.Count > 0) MoveBlock(cfg, newPath, siblings[^1], after: true);
        if (parent.Length > 0) SetCollapsed(cfg, parent, false);
        return true;
    }

    /// <summary>Zmienia rodzica grupy (z podgrupami i plikami); zwraca nową ścieżkę (scaloną, gdy taka już była).</summary>
    static string? Rehome(AppConfig cfg, string path, string parent)
    {
        Normalize(cfg);
        if (!cfg.FavoriteGroups.Contains(path, Cmp)) return null;
        var newPath = parent.Length == 0 ? LeafOf(path) : parent + "/" + LeafOf(path);
        if (!newPath.Equals(path, Cmpn)) RenameGroup(cfg, path, newPath);
        return cfg.FavoriteGroups.FirstOrDefault(g => g.Equals(newPath, Cmpn));
    }

    /// <summary>Przestawia grupę razem z podgrupami przed / za blok grupy <paramref name="target"/>.</summary>
    static void MoveBlock(AppConfig cfg, string path, string target, bool after)
    {
        if (path.Equals(target, Cmpn)) return;
        var block = cfg.FavoriteGroups.Where(g => IsSelfOrInside(g, path)).ToList();
        var rest = cfg.FavoriteGroups.Where(g => !IsSelfOrInside(g, path)).ToList();
        int t = rest.FindIndex(g => g.Equals(target, Cmpn));
        if (t < 0) return;
        int insert = t;
        if (after)
        {
            insert = t + 1;
            while (insert < rest.Count && rest[insert].StartsWith(target + "/", Cmpn)) insert++;
        }
        rest.InsertRange(insert, block);
        cfg.FavoriteGroups = rest;
    }

    /// <summary>Przesunięcie pliku w obrębie jego grupy o <paramref name="delta"/> (menu „Przesuń wyżej / niżej”).</summary>
    public static bool MoveWithinGroup(AppConfig cfg, FavoriteFile item, int delta)
    {
        var same = cfg.Favorites.Where(f => f.Group.Equals(item.Group, Cmpn)).ToList();
        int i = same.IndexOf(item), j = i + delta;
        if (i < 0 || j < 0 || j >= same.Count) return false;
        var other = same[j];
        int a = cfg.Favorites.IndexOf(item), b = cfg.Favorites.IndexOf(other);
        (cfg.Favorites[a], cfg.Favorites[b]) = (cfg.Favorites[b], cfg.Favorites[a]);
        return true;
    }

    /// <summary>Czy w grupie da się przesunąć plik wyżej / niżej.</summary>
    public static bool CanMoveWithinGroup(AppConfig cfg, FavoriteFile item, int delta)
    {
        var same = cfg.Favorites.Where(f => f.Group.Equals(item.Group, Cmpn)).ToList();
        int j = same.IndexOf(item) + delta;
        return same.Contains(item) && j >= 0 && j < same.Count;
    }
}
