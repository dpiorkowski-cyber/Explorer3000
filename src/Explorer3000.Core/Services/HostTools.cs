using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>Grupa w drzewie sekcji „Hosty” (ukośnik w <see cref="HostEntry.Group"/> = podgrupa).</summary>
public sealed class HostGroupNode
{
    /// <summary>Pełna ścieżka grupy („Klienci/ACME”); pusta = korzeń (hosty bez grupy).</summary>
    public string Path { get; init; } = "";
    public string Name { get; init; } = "";
    public int Depth { get; init; }
    public List<HostGroupNode> Groups { get; } = new();
    public List<HostEntry> Hosts { get; } = new();
    public int Total => Hosts.Count + Groups.Sum(g => g.Total);
}

/// <summary>Drzewo grup, wyszukiwanie i kolejność grup dla paska bocznego (wspólne dla obu aplikacji).</summary>
public static class HostsTree
{
    /// <summary>„ Klienci / ACME/ ” → „Klienci/ACME”.</summary>
    public static string NormalizeGroup(string? group) =>
        string.Join("/", (group ?? "").Split('/', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Każde słowo filtra musi wystąpić w nazwie, adresie, użytkowniku, grupie albo notatkach.</summary>
    public static bool Matches(HostEntry h, string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter)) return true;
        var hay = string.Join("\n", h.Name, h.Address, h.User, h.Group, h.Notes,
            string.Join("\n", h.Methods.Select(m => m.User ?? "")));
        return filter.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .All(term => hay.Contains(term, StringComparison.CurrentCultureIgnoreCase));
    }

    /// <summary>Wszystkie grupy z podgrupami pośrednimi, w kolejności wyświetlania (do listy w oknie hosta).</summary>
    public static List<string> AllGroups(HostsDatabase db)
    {
        var list = new List<string>();
        void Walk(HostGroupNode n)
        {
            foreach (var g in n.Groups)
            {
                list.Add(g.Path);
                Walk(g);
            }
        }
        Walk(Build(db, null));
        return list;
    }

    /// <summary>
    /// Drzewo: grupy w kolejności <see cref="HostsDatabase.GroupOrder"/> (nowe alfabetycznie na końcu), w grupie hosty
    /// alfabetycznie. Z filtrem zostają tylko pasujące hosty i grupy, które je zawierają.
    /// </summary>
    public static HostGroupNode Build(HostsDatabase db, string? filter)
    {
        var root = new HostGroupNode();
        foreach (var h in db.Hosts.Where(h => Matches(h, filter)))
        {
            var node = root;
            var parts = NormalizeGroup(h.Group).Split('/', StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                var path = string.Join("/", parts.Take(i + 1));
                var next = node.Groups.FirstOrDefault(g => g.Path.Equals(path, StringComparison.CurrentCultureIgnoreCase));
                if (next == null)
                {
                    next = new HostGroupNode { Path = path, Name = parts[i], Depth = i + 1 };
                    node.Groups.Add(next);
                }
                node = next;
            }
            node.Hosts.Add(h);
        }
        Sort(root, db.GroupOrder);
        return root;
    }

    static int Rank(string path, List<string> order)
    {
        for (int i = 0; i < order.Count; i++)
        {
            var o = NormalizeGroup(order[i]);
            if (o.Equals(path, StringComparison.CurrentCultureIgnoreCase) || o.StartsWith(path + "/", StringComparison.CurrentCultureIgnoreCase)) return i;
        }
        return int.MaxValue;
    }

    static void Sort(HostGroupNode n, List<string> order)
    {
        var groups = n.Groups.OrderBy(g => Rank(g.Path, order)).ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        n.Groups.Clear();
        n.Groups.AddRange(groups);
        n.Hosts.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.CurrentCultureIgnoreCase));
        foreach (var g in n.Groups) Sort(g, order);
    }

    /// <summary>Grupa i jej rodzeństwo (do „Przesuń wyżej / niżej”): indeks i liczba.</summary>
    public static (int Index, int Count) SiblingPosition(HostsDatabase db, string path)
    {
        var parent = FindParent(Build(db, null), NormalizeGroup(path));
        if (parent == null) return (-1, 0);
        return (parent.Groups.FindIndex(g => g.Path.Equals(NormalizeGroup(path), StringComparison.CurrentCultureIgnoreCase)), parent.Groups.Count);
    }

    static HostGroupNode? FindParent(HostGroupNode n, string path)
    {
        if (n.Groups.Any(g => g.Path.Equals(path, StringComparison.CurrentCultureIgnoreCase))) return n;
        foreach (var g in n.Groups)
            if (FindParent(g, path) is { } p) return p;
        return null;
    }

    /// <summary>Przesuwa grupę o <paramref name="delta"/> wśród rodzeństwa; GroupOrder dostaje pełną kolejność wyświetlania.</summary>
    public static bool MoveGroup(HostsDatabase db, string path, int delta)
    {
        path = NormalizeGroup(path);
        var root = Build(db, null);
        var parent = FindParent(root, path);
        if (parent == null) return false;
        int i = parent.Groups.FindIndex(g => g.Path.Equals(path, StringComparison.CurrentCultureIgnoreCase));
        int j = i + delta;
        if (i < 0 || j < 0 || j >= parent.Groups.Count) return false;
        (parent.Groups[i], parent.Groups[j]) = (parent.Groups[j], parent.Groups[i]);
        var order = new List<string>();
        void Walk(HostGroupNode n)
        {
            foreach (var g in n.Groups)
            {
                order.Add(g.Path);
                Walk(g);
            }
        }
        Walk(root);
        db.GroupOrder = order;
        return true;
    }

    /// <summary>Zmienia nazwę grupy (z podgrupami) we wszystkich hostach, w kolejności i w zwiniętych.</summary>
    public static int RenameGroup(HostsDatabase db, string oldPath, string newPath)
    {
        oldPath = NormalizeGroup(oldPath);
        newPath = NormalizeGroup(newPath);
        if (oldPath.Length == 0) return 0;
        string? Map(string g)
        {
            g = NormalizeGroup(g);
            if (g.Equals(oldPath, StringComparison.CurrentCultureIgnoreCase)) return newPath;
            if (g.StartsWith(oldPath + "/", StringComparison.CurrentCultureIgnoreCase))
                return NormalizeGroup(newPath + g[oldPath.Length..]);
            return null;
        }
        int n = 0;
        foreach (var h in db.Hosts)
            if (Map(h.Group) is { } g)
            {
                h.Group = g;
                n++;
            }
        db.GroupOrder = db.GroupOrder.Select(g => Map(g) ?? g).Where(g => g.Length > 0).Distinct().ToList();
        db.CollapsedGroups = db.CollapsedGroups.Select(g => Map(g) ?? g).Where(g => g.Length > 0).Distinct().ToList();
        return n;
    }
}

/// <summary>Zapis hosta z okna edycji: spójne połączenia plikowe, sprawdzenie pól, duplikat.</summary>
public static class HostEdit
{
    /// <summary>Połączenia plikowe hosta.</summary>
    public static IEnumerable<(HostMethod Method, RemoteConnection Connection)> FileMethods(HostEntry h) =>
        h.Methods.Where(m => m.Kind == HostMethodKind.Files && m.Connection != null).Select(m => (m, m.Connection!));

    /// <summary>Krótki opis sposobu (lista w oknie hosta, podpowiedź): port, protokół, logowanie, użytkownik.</summary>
    public static string Describe(HostEntry h, HostMethod m)
    {
        var parts = new List<string>();
        int port = h.PortFor(m);
        if (m.Kind == HostMethodKind.Files && m.Connection is { } c)
        {
            parts.Add($"{c.ProtocolName} :{port}");
            parts.Add(c.Auth switch { RemoteAuth.Key => "kluczem", RemoteAuth.Anonymous => "anonimowo", _ => "hasłem" });
            if (!string.IsNullOrEmpty(c.StartPath)) parts.Add(c.StartPath);
        }
        else if (m.Kind == HostMethodKind.Web) parts.Add(string.IsNullOrWhiteSpace(m.Url) ? "https://" + h.Address : m.Url!);
        else if (m.Kind == HostMethodKind.Custom) parts.Add(m.Program ?? "");
        else if (port > 0) parts.Add(":" + port);
        if (!string.IsNullOrWhiteSpace(m.User)) parts.Add("użytkownik " + m.User);
        return string.Join(" · ", parts.Where(p => p.Length > 0));
    }

    /// <summary>Metoda otwierana kliknięciem: pliki, inaczej terminal SSH, inaczej pierwsza.</summary>
    public static HostMethod? DefaultMethod(HostEntry h) =>
        h.Methods.FirstOrDefault(m => m.Kind == HostMethodKind.Files && m.Connection != null)
        ?? h.Methods.FirstOrDefault(m => m.Kind == HostMethodKind.Ssh)
        ?? h.Methods.FirstOrDefault();

    /// <summary>
    /// Przed zapisem: grupa znormalizowana, połączenia plikowe dostają adres, użytkownika, klucz i nazwę z hosta.
    /// Inny adres, port, protokół albo tryb FTPS niż w <paramref name="before"/> kasuje zaufany klucz serwera
    /// i certyfikat (dotyczyły starego serwera) - jak w oknie połączenia.
    /// </summary>
    public static void Prepare(HostEntry h, HostEntry? before)
    {
        h.Name = h.Name.Trim();
        h.Address = h.Address.Trim();
        h.User = h.User.Trim();
        h.Group = HostsTree.NormalizeGroup(h.Group);
        h.KeyPath = string.IsNullOrWhiteSpace(h.KeyPath) ? null : h.KeyPath.Trim();
        foreach (var m in h.Methods)
        {
            if (string.IsNullOrWhiteSpace(m.Name)) m.Name = null;
            if (string.IsNullOrWhiteSpace(m.User)) m.User = null;
        }
        var files = FileMethods(h).ToList();
        foreach (var (m, c) in files)
        {
            if (m.Port is int p) c.Port = p; // port plików trzyma połączenie
            m.Port = null;
            if (c.Protocol == RemoteProtocol.Sftp && c.Auth == RemoteAuth.Anonymous) c.Auth = RemoteAuth.Password;
            if (c.Protocol != RemoteProtocol.Sftp && c.Auth == RemoteAuth.Key) c.Auth = RemoteAuth.Password;
            if (c.Protocol != RemoteProtocol.Ftps) c.FtpsImplicit = false;
            c.Host = h.Address;
            c.User = c.Auth == RemoteAuth.Anonymous ? "anonymous" : h.UserFor(m);
            c.KeyPath = c.Auth == RemoteAuth.Key ? h.KeyPath : null;
            c.Name = files.Count > 1 && m.Name != null ? $"{h.DisplayName} - {m.Name}" : h.DisplayName;
            var old = before == null ? null : FileMethods(before).Select(x => x.Connection).FirstOrDefault(x => x.Id == c.Id);
            if (old != null && (!string.Equals(old.Host, c.Host, StringComparison.OrdinalIgnoreCase) || old.Port != c.Port
                                || old.Protocol != c.Protocol || old.FtpsImplicit != c.FtpsImplicit))
            {
                c.HostKeyAlgorithm = null;
                c.HostKeySha256 = null;
                c.CertificateSha256 = null;
                c.KeyExchange = null;
            }
        }
    }

    /// <summary>Co nie pozwala zapisać hosta; null = w porządku. Wołać po <see cref="Prepare"/>.</summary>
    public static string? Problem(HostEntry h)
    {
        if (h.Address.Length == 0) return "Podaj adres hosta (nazwę DNS albo IP).";
        if (h.Address.Any(char.IsWhiteSpace)) return "Adres hosta nie może zawierać spacji.";
        if (h.KeyPath != null && !File.Exists(h.KeyPath)) return "Plik klucza nie istnieje: " + h.KeyPath;
        foreach (var m in h.Methods)
        {
            if (m.Port is int p && p is < 1 or > 65535) return $"{m.DisplayName}: port musi być liczbą od 1 do 65535.";
            switch (m.Kind)
            {
                case HostMethodKind.Files when m.Connection is { } c:
                    if (c.Port is < 1 or > 65535) return $"{m.DisplayName}: port musi być liczbą od 1 do 65535.";
                    if (c.Auth != RemoteAuth.Anonymous && c.User.Length == 0) return $"{m.DisplayName}: podaj użytkownika (w hoście albo w tym sposobie połączenia).";
                    if (c.Auth == RemoteAuth.Key && h.KeyPath == null) return $"{m.DisplayName}: logowanie kluczem wymaga pliku klucza w hoście.";
                    break;
                case HostMethodKind.Files:
                    return $"{m.DisplayName}: brak ustawień połączenia.";
                case HostMethodKind.Custom when string.IsNullOrWhiteSpace(m.Program):
                    return $"{m.DisplayName}: podaj program.";
            }
        }
        return null;
    }

    /// <summary>Kopia hosta z nowymi Id (host, sposoby, połączenia) i nazwą „… (kopia)”.</summary>
    public static HostEntry Duplicate(HostEntry h)
    {
        var copy = h.Clone();
        copy.Id = Guid.NewGuid().ToString("N");
        copy.Name = h.DisplayName + " (kopia)";
        foreach (var m in copy.Methods)
        {
            m.Id = Guid.NewGuid().ToString("N");
            if (m.Connection != null)
            {
                m.Connection.Id = Guid.NewGuid().ToString("N");
                m.Connection.Name = copy.Name;
            }
        }
        return copy;
    }

    /// <summary>Połączenie przełączone na klucz (okno „Klucze SSH”): host dostaje ten klucz, inne jego połączenia kluczem też.</summary>
    public static void KeyChanged(HostsDatabase db, RemoteConnection c)
    {
        if (c.Auth != RemoteAuth.Key || string.IsNullOrEmpty(c.KeyPath) || db.HostOf(c) is not { } h) return;
        h.KeyPath = c.KeyPath;
        foreach (var (_, other) in FileMethods(h))
            if (other.Auth == RemoteAuth.Key) other.KeyPath = c.KeyPath;
    }
}

/// <summary>Przeniesienie połączeń z config.json (sprzed sekcji Hosty) do bazy hostów - przy starcie albo po odblokowaniu.</summary>
public static class HostsMigration
{
    /// <summary>
    /// Przenosi połączenia; config jest czyszczony i zapisywany (<paramref name="saveConfig"/>) dopiero, gdy baza hostów
    /// zapisała się bez błędu. Zablokowana baza: nic (wołający spróbuje po odblokowaniu). Zwraca liczbę przeniesionych.
    /// Błąd zapisu bazy leci dalej - połączenia zostają w config.json.
    /// </summary>
    public static int Run(HostsStore store, AppConfig cfg, Action saveConfig)
    {
        if (store.IsLocked || cfg.RemoteConnections.Count == 0) return 0;
        int moved = store.MigrateFrom(cfg); // zapisuje bazę (wyjątek = nic nie czyścimy)
        cfg.RemoteConnections.Clear();
        saveConfig();
        return moved;
    }
}
