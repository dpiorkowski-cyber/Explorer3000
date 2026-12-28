using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>
/// Grupy w panelu ulubionych (Windows i Linux): ścieżki z „/” jak w hostach. <see cref="AppConfig.FavoriteGroups"/> trzyma
/// kolejność i puste grupy, plik trzyma swoją grupę w <see cref="FavoriteFile.Group"/>. Logika we wspólnym
/// <see cref="GroupTree{T}"/> (ta sama w synchronizacji i przypiętych); tu dawne API.
/// </summary>
public static class FavoritesTree
{
    static GroupTree<FavoriteFile> T(AppConfig cfg) => Trees.Favorites(cfg);

    public static string NormalizePath(string? path) => GroupTree<FavoriteFile>.NormalizePath(path);
    public static string ParentOf(string path) => GroupTree<FavoriteFile>.ParentOf(path);
    public static string LeafOf(string path) => GroupTree<FavoriteFile>.LeafOf(path);

    public static void Normalize(AppConfig cfg) => T(cfg).Normalize();
    public static GroupNode<FavoriteFile> Build(AppConfig cfg) => T(cfg).Build();
    public static bool IsCollapsed(AppConfig cfg, string group) => T(cfg).IsCollapsed(group);
    public static void SetCollapsed(AppConfig cfg, string group, bool collapsed) => T(cfg).SetCollapsed(group, collapsed);
    public static void SetAllCollapsed(AppConfig cfg, bool collapsed) => T(cfg).SetAllCollapsed(collapsed);
    public static void Expand(AppConfig cfg, string group) => T(cfg).Expand(group);
    public static bool AddGroup(AppConfig cfg, string path) => T(cfg).AddGroup(path);
    public static bool RenameGroup(AppConfig cfg, string from, string to) => T(cfg).RenameGroup(from, to);
    public static void DeleteGroup(AppConfig cfg, string path) => T(cfg).DeleteGroup(path);
    public static bool MoveItem(AppConfig cfg, FavoriteFile item, string group, FavoriteFile? before = null) => T(cfg).MoveItem(item, group, before);
    public static bool CanPlaceGroup(string path, string target) => GroupTree<FavoriteFile>.CanPlaceGroup(path, target);
    public static bool CanPlaceGroupInto(string path, string parent) => GroupTree<FavoriteFile>.CanPlaceGroupInto(path, parent);
    public static bool PlaceGroup(AppConfig cfg, string path, string target, bool after) => T(cfg).PlaceGroup(path, target, after);
    public static bool PlaceGroupInto(AppConfig cfg, string path, string parent) => T(cfg).PlaceGroupInto(path, parent);
    public static bool MoveWithinGroup(AppConfig cfg, FavoriteFile item, int delta) => T(cfg).MoveWithinGroup(item, delta);
    public static bool CanMoveWithinGroup(AppConfig cfg, FavoriteFile item, int delta) => T(cfg).CanMoveWithinGroup(item, delta);
}
