using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Portal;

namespace Explorer3000.Linux.Services;

/// <summary>Rodzaj miejsca - decyduje o ikonie wiersza.</summary>
public enum PlaceKind { Drive, Home, UserDir, Cloud, Network, Pinned, Open }

/// <summary>Folder w kategorii. <paramref name="Sub"/>: podtytuł nad wierszem (grupa przypiętych, np. „Praca › Klienci”).</summary>
public sealed record Place(string Name, string Path, PlaceKind Kind, string Sub = "");

/// <summary>Kategoria folderów (kolumna paska przy oknach otwierania / zapisu, nagłówek w oknie wyboru pliku).</summary>
public sealed record PlaceGroup(string Title, IReadOnlyList<Place> Items, bool Accent = false);

/// <summary>
/// Miejsca jak w sekcjach paska bocznego (Ten komputer, katalog domowy, Chmura, Sieć) plus przypięte (z grupami)
/// i foldery otwarte w Explorer3000 - jako dane, bez kontrolek. Wspólne dla paska przy oknach innych programów
/// i okna wyboru pliku (portal); kolejność elementów jak ustawiona w pasku bocznym („Przesuń wyżej / niżej”).
/// </summary>
public static class Places
{
    /// <summary>Foldery użytkownika pod katalogiem domowym (jak w pasku bocznym).</summary>
    public static List<string> UserDirs(bool includeConfig = false)
    {
        var dirs = new List<string?>
        {
            KnownPaths.Downloads,
            KnownPaths.XdgUserDir("XDG_DESKTOP_DIR") ?? KnownPaths.Desktop,
            KnownPaths.XdgUserDir("XDG_DOCUMENTS_DIR") ?? KnownPaths.Documents,
            KnownPaths.XdgUserDir("XDG_PICTURES_DIR") ?? KnownPaths.Pictures,
            KnownPaths.XdgUserDir("XDG_MUSIC_DIR") ?? KnownPaths.Music,
            KnownPaths.XdgUserDir("XDG_VIDEOS_DIR") ?? KnownPaths.Videos,
        };
        if (includeConfig) dirs.Add(Path.Combine(KnownPaths.Profile, ".config"));
        return dirs.Where(d => !string.IsNullOrEmpty(d) && d != KnownPaths.Profile && FolderProbe.Exists(d)).Distinct().ToList()!;
    }

    /// <summary>
    /// Sekcje paska bocznego, do których da się przejść (bez odłączonych adresów sieciowych i hostów SFTP/FTP).
    /// Puste sekcje są pominięte.
    /// </summary>
    public static List<PlaceGroup> Sections(AppConfig cfg, IReadOnlyList<MountInfo> mounts, IReadOnlyList<GvfsMount> gvfs)
    {
        var groups = new List<PlaceGroup>
        {
            new(L.T("Ten komputer"), Ordered(cfg, "pc", mounts.Where(m => !m.Network && !m.Cloud)
                .Select(m => (m.Root, new Place(m.Name, m.Root, PlaceKind.Drive))))),
            new(Environment.UserName, new[] { new Place(Environment.UserName, KnownPaths.Profile, PlaceKind.Home) }
                .Concat(Ordered(cfg, "user", UserDirs().Select(d => (d, new Place(PathUtil.DisplayName(d), d, PlaceKind.UserDir)))))
                .ToList()),
            new(L.T("Chmura"), Ordered(cfg, "cloud", mounts.Where(m => m.Cloud).Select(m => (m.Root, new Place(m.Name, m.Root, PlaceKind.Cloud)))
                .Concat(gvfs.Where(g => g.Cloud).Select(g => (g.Uri, new Place(g.Name, g.Path, PlaceKind.Cloud)))))),
            new(L.T("Sieć"), Ordered(cfg, "net", mounts.Where(m => m.Network).Select(m => (m.Root, new Place(m.Name, m.Root, PlaceKind.Network)))
                .Concat(gvfs.Where(g => !g.Cloud).Select(g => (g.Uri.Length > 0 ? Gvfs.WithoutUser(g.Uri) : g.Path, new Place(g.Name, g.Path, PlaceKind.Network)))))),
        };
        return groups.Where(g => g.Items.Count > 0).ToList();
    }

    /// <summary>Kolejność użytkownika z paska bocznego: najpierw zapamiętane klucze, potem nowe w kolejności naturalnej.</summary>
    static List<Place> Ordered(AppConfig cfg, string section, IEnumerable<(string Key, Place Place)> items)
    {
        var list = items.ToList();
        if (cfg.SidebarOrder.TryGetValue(section, out var saved) && saved.Count > 0)
        {
            int Rank(string key)
            {
                int i = saved.FindIndex(s => s.Equals(key, StringComparison.OrdinalIgnoreCase));
                return i < 0 ? int.MaxValue : i;
            }
            list = list.Select((x, i) => (x, i)).OrderBy(t => Rank(t.x.Key)).ThenBy(t => t.i).Select(t => t.x).ToList();
        }
        return list.Select(x => x.Place).ToList();
    }

    /// <summary>
    /// Przypięte foldery, które istnieją: najpierw bez grupy, potem grupami w kolejności z paska bocznego
    /// (podtytuł „Grupa › Podgrupa” nad pierwszym folderem grupy). Null, gdy nic nie ma.
    /// </summary>
    public static PlaceGroup? Pinned(AppConfig cfg, Func<string, bool> exists)
    {
        var items = new List<Place>();
        Place? Make(PinnedFolder p, string sub) =>
            string.IsNullOrWhiteSpace(p.Path) || !exists(p.Path) ? null
                : new Place(string.IsNullOrWhiteSpace(p.Name) ? PathUtil.DisplayName(p.Path) : p.Name!, p.Path, PlaceKind.Pinned, sub);

        var root = Trees.Pinned(cfg).Build();
        foreach (var p in root.Items)
            if (Make(p, "") is { } place) items.Add(place);
        void AddGroup(GroupNode<PinnedFolder> node)
        {
            var sub = node.Path.Replace("/", " › ");
            foreach (var p in node.Items)
                if (Make(p, sub) is { } place) items.Add(place);
            foreach (var g in node.Groups) AddGroup(g);
        }
        foreach (var g in root.Groups) AddGroup(g);
        return items.Count > 0 ? new PlaceGroup(L.T("Przypięte"), items) : null;
    }

    /// <summary>Foldery otwarte w panelach Explorer3000 (bieżący obszar najpierw). Null, gdy nic nie ma.</summary>
    public static PlaceGroup? Open(AppConfig cfg, Func<string, bool> exists, int max = 12)
    {
        var items = OpenFolders.FromConfig(cfg, exists, max).Select(p => new Place(PathUtil.DisplayName(p), p, PlaceKind.Open)).ToList();
        return items.Count > 0 ? new PlaceGroup(L.T("Otwarte w Explorer3000"), items, Accent: true) : null;
    }
}
