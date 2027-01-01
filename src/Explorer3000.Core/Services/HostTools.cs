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
    /// alfabetycznie albo (po przeciągnięciu) w kolejności listy hostów. Z filtrem zostają tylko pasujące hosty i grupy, które je zawierają.
    /// </summary>
    public static HostGroupNode Build(HostsDatabase db, string? filter)
    {
        var root = new HostGroupNode();
        HostGroupNode NodeFor(string group)
        {
            var node = root;
            var parts = NormalizeGroup(group).Split('/', StringSplitOptions.RemoveEmptyEntries);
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
            return node;
        }
        // Grupy z GroupOrder istnieją też bez hostów (pusta grupa nie znika); przy szukaniu tylko te z wynikami.
        if (string.IsNullOrWhiteSpace(filter))
            foreach (var g in db.GroupOrder) NodeFor(g);
        foreach (var h in db.Hosts.Where(h => Matches(h, filter))) NodeFor(h.Group).Hosts.Add(h);
        Sort(root, db.GroupOrder, db.ManualHostOrder);
        return root;
    }

    /// <summary>Nowa (pusta) grupa albo podgrupa. False = pusta nazwa albo już jest.</summary>
    public static bool AddGroup(HostsDatabase db, string path)
    {
        path = NormalizeGroup(path);
        if (path.Length == 0 || AllGroups(db).Any(g => SameGroup(g, path))) return false;
        db.GroupOrder.Add(path);
        return true;
    }

    /// <summary>
    /// Usuwa grupę: jej hosty i podgrupy przechodzą poziom wyżej (do grupy nadrzędnej albo bez grupy).
    /// Zwraca liczbę przeniesionych hostów.
    /// </summary>
    public static int DeleteGroup(HostsDatabase db, string path)
    {
        path = NormalizeGroup(path);
        if (path.Length == 0) return 0;
        var parent = ParentOf(path);
        int n = RenameGroup(db, path, parent);
        db.GroupOrder = db.GroupOrder.Where(g => NormalizeGroup(g).Length > 0).ToList();
        if (parent.Length == 0) db.CollapsedGroups.RemoveAll(g => g.Length == 0);
        return n;
    }

    /// <summary>Liczba hostów w grupie razem z podgrupami (pytanie przed usunięciem).</summary>
    public static int HostCount(HostsDatabase db, string path)
    {
        path = NormalizeGroup(path);
        return db.Hosts.Count(h => NormalizeGroup(h.Group) is var g && (SameGroup(g, path) || g.StartsWith(path + "/", StringComparison.CurrentCultureIgnoreCase)));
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

    static void Sort(HostGroupNode n, List<string> order, bool manualHosts)
    {
        var groups = n.Groups.OrderBy(g => Rank(g.Path, order)).ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        n.Groups.Clear();
        n.Groups.AddRange(groups);
        if (!manualHosts) n.Hosts.Sort(ByName);
        foreach (var g in n.Groups) Sort(g, order, manualHosts);
    }

    static int ByName(HostEntry a, HostEntry b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.CurrentCultureIgnoreCase);

    /// <summary>
    /// Przeciąganie hosta: do grupy <paramref name="group"/>, przed hostem <paramref name="beforeId"/> (null = na koniec grupy).
    /// Włącza ręczną kolejność (pierwszy raz zapisuje dotychczasową alfabetyczną). False = nic się nie zmieniło.
    /// </summary>
    public static bool PlaceHost(HostsDatabase db, string hostId, string group, string? beforeId)
    {
        group = NormalizeGroup(group);
        if (db.Hosts.FirstOrDefault(h => h.Id == hostId) is not { } host || beforeId == hostId) return false;
        if (!db.ManualHostOrder)
        {
            // Stabilne sortowanie całej listy daje w każdej grupie tę samą kolejność co dotąd w pasku.
            var sorted = db.Hosts.OrderBy(h => h.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
            db.Hosts.Clear();
            db.Hosts.AddRange(sorted);
            db.ManualHostOrder = true;
        }
        var before = beforeId == null ? null : db.Hosts.FirstOrDefault(h => h.Id == beforeId);
        if (before != null && !SameGroup(NormalizeGroup(before.Group), group)) before = null;
        var oldIndex = db.Hosts.IndexOf(host);
        var oldGroup = host.Group;
        db.Hosts.Remove(host);
        host.Group = group;
        int at;
        if (before != null) at = db.Hosts.IndexOf(before);
        else
        {
            // Za ostatnim hostem tej grupy (albo na koniec listy).
            int last = db.Hosts.FindLastIndex(h => SameGroup(NormalizeGroup(h.Group), group));
            at = last < 0 ? db.Hosts.Count : last + 1;
        }
        db.Hosts.Insert(at, host);
        return at != oldIndex || !SameGroup(NormalizeGroup(oldGroup), group);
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
        WriteOrder(db, root);
        return true;
    }

    /// <summary>GroupOrder = pełna kolejność wyświetlania drzewa (po przesunięciu w nim grup).</summary>
    static void WriteOrder(HostsDatabase db, HostGroupNode root)
    {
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
    }

    static bool SameGroup(string a, string b) => a.Equals(b, StringComparison.CurrentCultureIgnoreCase);

    static string ParentOf(string path) => path.LastIndexOf('/') is int i and >= 0 ? path[..i] : "";

    static string LeafOf(string path) => path.LastIndexOf('/') is int i and >= 0 ? path[(i + 1)..] : path;

    /// <summary>Przeciąganie: host do grupy (pusta = bez grupy). False = już tam jest albo nie ma hosta.</summary>
    public static bool MoveHost(HostsDatabase db, string hostId, string group)
    {
        group = NormalizeGroup(group);
        if (db.Hosts.FirstOrDefault(h => h.Id == hostId) is not { } host || SameGroup(NormalizeGroup(host.Group), group)) return false;
        host.Group = group;
        return true;
    }

    /// <summary>
    /// Przeciąganie sposobu połączenia: w obrębie hosta (zmiana kolejności) albo do innego hosta, przed sposobem
    /// <paramref name="beforeMethodId"/> (null = na koniec). Do innego hosta sposób zabiera użytkownika, z którym działał
    /// (gdy różni się od użytkownika nowego hosta), i traci znacznik „domyślny”. Host, z którego zabrano ostatni sposób,
    /// zostaje (pusty - do usunięcia ręcznie). False = nic się nie zmieniło.
    /// </summary>
    public static bool MoveMethod(HostsDatabase db, string fromHostId, string methodId, string toHostId, string? beforeMethodId)
    {
        var from = db.Hosts.FirstOrDefault(h => h.Id == fromHostId);
        var to = db.Hosts.FirstOrDefault(h => h.Id == toHostId);
        var m = from?.Methods.FirstOrDefault(x => x.Id == methodId);
        if (from == null || to == null || m == null || beforeMethodId == methodId) return false;
        int oldIndex = from.Methods.IndexOf(m);
        bool other = !ReferenceEquals(from, to);
        var fromBefore = other ? from.Clone() : null;
        if (other)
        {
            var user = from.UserFor(m);
            m.User = string.Equals(user, to.User, StringComparison.OrdinalIgnoreCase) ? null : user.Length > 0 ? user : null;
            m.IsDefault = false;
        }
        from.Methods.Remove(m);
        int at = beforeMethodId == null ? -1 : to.Methods.FindIndex(x => x.Id == beforeMethodId);
        if (at < 0) at = to.Methods.Count;
        to.Methods.Insert(at, m);
        // Inny host = inny adres (i może klucz): połączenie plikowe dostaje dane nowego hosta, zaufany klucz /
        // certyfikat starego serwera znika - jak przy zmianie adresu w oknie hosta.
        if (other)
        {
            HostKeys.Moved(from, to, m);
            HostEdit.Prepare(to, fromBefore);
        }
        return other || at != oldIndex;
    }

    /// <summary>Czy grupę <paramref name="path"/> można upuścić obok <paramref name="target"/> (nie na siebie i nie do własnej podgrupy).</summary>
    public static bool CanPlaceGroup(string path, string target)
    {
        path = NormalizeGroup(path);
        target = NormalizeGroup(target);
        return path.Length > 0 && target.Length > 0 && !SameGroup(path, target)
               && !target.StartsWith(path + "/", StringComparison.CurrentCultureIgnoreCase);
    }

    /// <summary>
    /// Przeciąganie grupy: staje przed albo za <paramref name="target"/>, wśród jego rodzeństwa. Gdy target ma innego
    /// rodzica, grupa (z podgrupami i hostami) przechodzi pod tego rodzica - jak zmiana nazwy; grupa o tej samej
    /// nazwie już tam będąca zostaje scalona. Zwraca nową ścieżkę grupy albo null, gdy nic się nie zmieniło.
    /// </summary>
    public static string? PlaceGroup(HostsDatabase db, string path, string target, bool after)
    {
        path = NormalizeGroup(path);
        target = NormalizeGroup(target);
        if (!CanPlaceGroup(path, target)) return null;
        var parent = ParentOf(target);
        var newPath = parent.Length == 0 ? LeafOf(path) : parent + "/" + LeafOf(path);
        if (!SameGroup(newPath, path))
        {
            RenameGroup(db, path, newPath);
            if (SameGroup(newPath, target)) return newPath; // scalona z grupą docelową - nie ma czego ustawiać
        }
        var root = Build(db, null);
        var node = FindParent(root, newPath);
        if (node == null) return newPath;
        int from = node.Groups.FindIndex(g => SameGroup(g.Path, newPath));
        if (from < 0) return newPath;
        var moved = node.Groups[from];
        node.Groups.RemoveAt(from);
        int to = node.Groups.FindIndex(g => SameGroup(g.Path, target));
        if (to < 0) to = node.Groups.Count - 1;
        node.Groups.Insert(after ? to + 1 : to, moved);
        WriteOrder(db, root);
        return newPath;
    }

    /// <summary>Czy grupę można upuścić do środka <paramref name="target"/> (nie do siebie, nie do własnej podgrupy, nie tam, gdzie już jest).</summary>
    public static bool CanPlaceGroupInto(string path, string target)
    {
        path = NormalizeGroup(path);
        target = NormalizeGroup(target);
        return CanPlaceGroup(path, target) && !SameGroup(ParentOf(path), target);
    }

    /// <summary>Przeciąganie grupy do środka innej: staje się jej ostatnią podgrupą. Null = nic się nie zmieniło.</summary>
    public static string? PlaceGroupInto(HostsDatabase db, string path, string target)
    {
        path = NormalizeGroup(path);
        target = NormalizeGroup(target);
        if (!CanPlaceGroupInto(path, target)) return null;
        var newPath = target + "/" + LeafOf(path);
        RenameGroup(db, path, newPath);
        var root = Build(db, null);
        var node = FindParent(root, newPath);
        int from = node?.Groups.FindIndex(g => SameGroup(g.Path, newPath)) ?? -1;
        if (node != null && from >= 0)
        {
            var moved = node.Groups[from];
            node.Groups.RemoveAt(from);
            node.Groups.Add(moved);
            WriteOrder(db, root);
        }
        return newPath;
    }

    /// <summary>Przeciąganie grupy na nagłówek „Hosty”: na najwyższy poziom, na koniec. Null = nic się nie zmieniło.</summary>
    public static string? MoveGroupToTop(HostsDatabase db, string path)
    {
        path = NormalizeGroup(path);
        if (path.Length == 0) return null;
        var newPath = LeafOf(path);
        bool renamed = !SameGroup(newPath, path);
        if (renamed) RenameGroup(db, path, newPath);
        var root = Build(db, null);
        int from = root.Groups.FindIndex(g => SameGroup(g.Path, newPath));
        if (from < 0) return renamed ? newPath : null;
        if (from == root.Groups.Count - 1 && !renamed) return null;
        var moved = root.Groups[from];
        root.Groups.RemoveAt(from);
        root.Groups.Add(moved);
        WriteOrder(db, root);
        return newPath;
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

/// <summary>Zaufany klucz serwera albo certyfikat jednego sposobu połączenia (bez sekretów - same odciski).</summary>
public sealed record TrustedServerKey(HostMethod Method, string Where, string What, string Fingerprint, Action Forget);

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
            parts.Add(c.Auth switch
            {
                RemoteAuth.Key => L.T("kluczem"), RemoteAuth.Anonymous => L.T("anonimowo"),
                RemoteAuth.Auto => L.T("automatycznie (agent, klucze, hasło)"), RemoteAuth.Agent => L.T("agentem SSH"), _ => L.T("hasłem"),
            });
            if (!string.IsNullOrEmpty(c.StartPath)) parts.Add(c.StartPath);
        }
        else if (m.Kind == HostMethodKind.Web) parts.Add(string.IsNullOrWhiteSpace(m.Url) ? "https://" + h.Address : m.Url!);
        else if (m.Kind == HostMethodKind.Smb) parts.Add(OperatingSystem.IsWindows() ? SmbUnc(h, m) : SmbUri(h, m, withUser: false));
        else if (m.UsesLauncher)
        {
            // Własny rodzaj z ustawień tego komputera (albo „brak programu”, gdy go tu nie ma).
            var s = HostLaunchers.Current;
            if (port > 0 && !HostLaunchers.IsMissing(s, m)) parts.Add(":" + port);
            parts.Add(HostLaunchers.Describe(s, m) ?? "");
        }
        else if (m.Kind == HostMethodKind.Custom) parts.Add(m.Program ?? "");
        else if (port > 0) parts.Add(":" + port);
        if (m.Kind == HostMethodKind.Ssh) parts.Add(m.PasswordLogin ? L.T("hasłem") : !string.IsNullOrEmpty(h.KeyPath) ? L.T("kluczem") : "");
        if (!string.IsNullOrWhiteSpace(m.User)) parts.Add(L.T($"użytkownik {m.User}"));
        return string.Join(" · ", parts.Where(p => p.Length > 0));
    }

    /// <summary>Metoda otwierana kliknięciem: wybrana jako domyślna, inaczej pliki, udział SMB, terminal SSH, inaczej pierwsza.</summary>
    public static HostMethod? DefaultMethod(HostEntry h) =>
        h.Methods.FirstOrDefault(m => m.IsDefault)
        ?? h.Methods.FirstOrDefault(m => m.Kind == HostMethodKind.Files && m.Connection != null)
        ?? h.Methods.FirstOrDefault(m => m.Kind == HostMethodKind.Smb)
        ?? h.Methods.FirstOrDefault(m => m.Kind == HostMethodKind.Ssh)
        ?? h.Methods.FirstOrDefault();

    /// <summary>Udział sposobu SMB bez ukośników na brzegach („dane/zdjęcia”); puste = sam serwer.</summary>
    static string SmbShare(HostMethod m) => (m.Share ?? "").Replace('\\', '/').Trim('/');

    /// <summary>Adres udziału na Windows: <c>\\adres\udział\podfolder</c> (bez udziału: <c>\\adres</c>).</summary>
    public static string SmbUnc(HostEntry h, HostMethod m)
    {
        var share = SmbShare(m);
        return @"\\" + h.Address.Trim() + (share.Length > 0 ? @"\" + share.Replace('/', '\\') : "");
    }

    /// <summary>
    /// Adres udziału dla gvfs: <c>smb://[użytkownik@]adres/udział/podfolder</c>, nazwy bez kodowania - jak z
    /// <see cref="TypedAddress.TryParseSmb"/> (tam podfolder odcina się od udziału).
    /// </summary>
    public static string SmbUri(HostEntry h, HostMethod m, bool withUser)
    {
        var share = SmbShare(m);
        var user = h.UserFor(m).Trim();
        return "smb://" + (withUser && user.Length > 0 ? user + "@" : "") + h.Address.Trim() + (share.Length > 0 ? "/" + share : "");
    }

    /// <summary>
    /// Przed oknem „Zapisz połączenie”: użytkownik z adresu (host) do pola sposobu, które to okno pokazuje -
    /// inaczej pole jest puste. Nowy host i tak dostaje go z powrotem jako użytkownika hosta po zapisie.
    /// <paramref name="saved"/>: zapisany już host pod tym adresem (ten sam użytkownik = sposób go dziedziczy).
    /// </summary>
    public static void UserIntoMethod(HostEntry found, HostEntry? saved)
    {
        if (found.Methods.Count == 0 || found.User.Length == 0 || !string.IsNullOrEmpty(found.Methods[0].User)) return;
        if (saved != null && string.Equals(saved.User.Trim(), found.User.Trim(), StringComparison.Ordinal)) return;
        found.Methods[0].User = found.User;
        found.User = "";
    }

    /// <summary>Host z udziałem SMB pod tym adresem (pierwsza część udziału bez wielkości liter); null = nie zapisano.</summary>
    public static HostEntry? FindSmb(HostsDatabase db, string server, string share)
    {
        var first = share.Replace('\\', '/').Trim('/').Split('/')[0];
        return db.Hosts.FirstOrDefault(h => string.Equals(h.Address.Trim(), server, StringComparison.OrdinalIgnoreCase)
            && h.Methods.Any(m => m.Kind == HostMethodKind.Smb
                && string.Equals(SmbShare(m).Split('/')[0], first, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>
    /// Nowy host z adresu wpisanego w pasek albo otwartego udziału: <c>ftps://[użytkownik@]host:port/ścieżka</c>
    /// (też sftp, ftp, davs, dav, a https:// i http:// jako WebDAV) = pliki z protokołem, portem i folderem startowym
    /// (SFTP także terminal SSH);
    /// <c>smb://[użytkownik@]serwer/udział/…</c> albo <c>\\serwer\udział\…</c> = udział SMB. Null - to nie adres serwera.
    /// </summary>
    public static HostEntry? FromAddress(string text)
    {
        var t = text.Trim().Trim('"');
        if (TypedAddress.TryParseSmb(t, out var shareUri, out var sub))
        {
            var rest = shareUri[6..]; // [użytkownik@]serwer[/udział]
            int slash = rest.IndexOf('/');
            var authority = slash < 0 ? rest : rest[..slash];
            var share = slash < 0 ? "" : rest[(slash + 1)..];
            int at = authority.LastIndexOf('@');
            var smb = new HostEntry { Address = at >= 0 ? authority[(at + 1)..] : authority, User = at >= 0 ? authority[..at] : "" };
            if (smb.Address.Length == 0) return null;
            var full = share.Length > 0 && sub.Length > 0 ? share + "/" + sub : share;
            smb.Methods.Add(new HostMethod { Kind = HostMethodKind.Smb, Share = full.Length > 0 ? full : null });
            return smb;
        }
        t = TypedAddress.FromHttp(t) ?? t; // https://serwer/ścieżka (np. Nextcloud) = WebDAV
        string scheme, host, user, path;
        int port;
        if (RemotePath.TryParse(t, out var p))
        {
            scheme = RemotePath.Scheme(p.Protocol);
            (host, user, port, path) = (p.Host, p.User, p.Port, p.Path);
        }
        else if (TypedAddress.TryHostPort(t, out scheme, out host, out port, out path)) user = "";
        else return null;
        RemoteProtocol? protocol = RemotePath.FromScheme(scheme);
        if (protocol is not { } proto || host.Length == 0) return null;
        var h = new HostEntry { Address = host, User = user };
        var c = new RemoteConnection
        {
            Protocol = proto, Port = port, Auth = RemoteConnection.DefaultAuth(proto),
            FtpsImplicit = proto == RemoteProtocol.Ftps && port == 990,
            StartPath = path is "" or "/" ? "" : RemotePath.Normalize(path),
        };
        h.Methods.Add(new HostMethod { Kind = HostMethodKind.Files, Connection = c });
        if (proto == RemoteProtocol.Sftp) h.Methods.Add(new HostMethod { Kind = HostMethodKind.Ssh });
        return h;
    }

    /// <summary>Zapisany host, do którego <see cref="ForSaving"/> dopisze <paramref name="found"/> (do tekstów „dodaj do hosta …”); null = nowy host.</summary>
    public static HostEntry? SaveTarget(HostsDatabase db, HostEntry found) =>
        ForSaving(db, found.Clone(), out bool existing) is var h && existing ? h : null;

    /// <summary>Tytuł okna „Zapisz połączenie”: przy istniejącym hoście mówi, do którego trafi sposób.</summary>
    public static string SaveTitle(HostEntry found, HostEntry preview, bool existing) => existing
        ? L.T($"Dodaj do hosta {preview.DisplayName}: {found.Address}")
        : L.T($"Zapisz połączenie: {found.Address}");

    /// <summary>
    /// Host do okna „zapisz połączenie”: jest już host o tym adresie - jego kopia z dopisanymi sposobami z
    /// <paramref name="found"/> (<paramref name="existing"/> = true, zapis podmienia ten host); inaczej sam <paramref name="found"/>.
    /// Najpierw host ze zgodnym użytkownikiem; bez takiego - pierwszy o tym adresie, a sposób dostaje własnego użytkownika
    /// (np. udział SMB z kontem Samby w hoście, który ma użytkownika SSH) - jeden serwer, jeden host.
    /// </summary>
    public static HostEntry ForSaving(HostsDatabase db, HostEntry found, out bool existing)
    {
        bool SameAddress(HostEntry h) => string.Equals(h.Address.Trim(), found.Address, StringComparison.OrdinalIgnoreCase);
        var same = db.Hosts.FirstOrDefault(h => SameAddress(h)
                       && (found.User.Length == 0 || h.User.Length == 0 || string.Equals(h.User, found.User, StringComparison.OrdinalIgnoreCase)))
                   ?? db.Hosts.FirstOrDefault(SameAddress);
        existing = same != null;
        if (same == null) return found;
        var copy = same.Clone();
        if (copy.User.Length == 0) copy.User = found.User;
        foreach (var m in found.Methods)
        {
            if (m.Kind == HostMethodKind.Ssh && copy.Methods.Any(x => x.Kind == HostMethodKind.Ssh)) continue;
            if (!string.IsNullOrEmpty(found.User) && !string.Equals(found.User, copy.User, StringComparison.OrdinalIgnoreCase)) m.User = found.User;
            copy.Methods.Add(m);
        }
        return copy;
    }

    /// <summary>
    /// Ustawia <paramref name="m"/> jako sposób otwierany kliknięciem (pozostałe tracą znacznik);
    /// null albo sposób już domyślny = z powrotem automatycznie.
    /// </summary>
    public static void SetDefault(HostEntry h, HostMethod? m)
    {
        bool clear = m == null || m.IsDefault;
        foreach (var x in h.Methods) x.IsDefault = !clear && ReferenceEquals(x, m);
    }

    /// <summary>Opis domyślnego sposobu do listy w oknie hosta: „domyślny” albo „domyślny (automatycznie)”; null = nie ten.</summary>
    public static string? DefaultBadge(HostEntry h, HostMethod m) =>
        !ReferenceEquals(DefaultMethod(h), m) ? null : m.IsDefault ? L.T("★ domyślny") : L.T("★ domyślny (automatycznie)");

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
        bool defaultSeen = false;
        foreach (var m in h.Methods)
        {
            if (string.IsNullOrWhiteSpace(m.Name)) m.Name = null;
            if (string.IsNullOrWhiteSpace(m.User)) m.User = null;
            if (string.IsNullOrEmpty(m.LauncherId)) m.LauncherId = null;
            if (string.IsNullOrWhiteSpace(m.LauncherName)) m.LauncherName = null;
            if (m.Kind is not (HostMethodKind.Custom or HostMethodKind.Rdp or HostMethodKind.Vnc)) m.LauncherId = m.LauncherName = null;
            if (m.Kind == HostMethodKind.Smb)
            {
                var share = SmbShare(m);
                m.Share = share.Length > 0 ? share : null;
                m.Port = null; // adres udziału nie ma portu
            }
            else m.Share = null;
            if (m.IsDefault && defaultSeen) m.IsDefault = false; // najwyżej jeden domyślny
            defaultSeen |= m.IsDefault;
            // Terminal SSH: klucz serwera z instalacji klucza dotyczył starego adresu albo portu.
            if (m.Kind == HostMethodKind.Ssh && m.HostKeySha256 != null && before != null
                && before.Methods.FirstOrDefault(x => x.Id == m.Id) is { } oldSsh
                && (!string.Equals(before.Address.Trim(), h.Address, StringComparison.OrdinalIgnoreCase) || before.PortFor(oldSsh) != h.PortFor(m)))
            {
                m.HostKeyAlgorithm = null;
                m.HostKeySha256 = null;
            }
        }
        var files = FileMethods(h).ToList();
        foreach (var (m, c) in files)
        {
            if (m.Port is int p) c.Port = p; // port plików trzyma połączenie
            m.Port = null;
            if (!RemoteConnection.AuthAllowed(c.Protocol, c.Auth)) c.Auth = RemoteConnection.DefaultAuth(c.Protocol);
            if (c.Protocol != RemoteProtocol.Ftps) c.FtpsImplicit = false;
            if (!RemoteConnection.UsesCertificate(c.Protocol)) c.CertificateSha256 = null;
            c.Host = h.Address;
            c.User = c.Auth == RemoteAuth.Anonymous ? "anonymous" : h.UserFor(m);
            c.KeyPath = c.Auth is RemoteAuth.Key or RemoteAuth.Auto ? h.KeyFor(m) : null;
            if (c.Auth is not (RemoteAuth.Key or RemoteAuth.Auto)) m.KeyPath = null;
            c.Name = FileConnectionName(h, m, c, files);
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

    /// <summary>
    /// Nazwa połączenia plikowego (listy połączeń, karta panelu, okno „Klucze SSH”). Jedno połączenie w hoście = nazwa hosta.
    /// Kilka = „host - sposób” (nazwa własna albo rodzaj), przy takich samych dopisany port, a przy tym samym porcie numer,
    /// żeby na listach nie było dwóch identycznych pozycji.
    /// </summary>
    static string FileConnectionName(HostEntry h, HostMethod m, RemoteConnection c, List<(HostMethod Method, RemoteConnection Connection)> files)
    {
        if (files.Count == 1) return h.DisplayName;
        static string Label((HostMethod Method, RemoteConnection Connection) x) => x.Method.Name ?? x.Method.DisplayName;
        var label = Label((m, c));
        var same = files.Where(x => Label(x) == label).ToList();
        if (same.Count > 1)
        {
            var samePort = same.Where(x => x.Connection.Port == c.Port).ToList();
            label += $" :{c.Port}";
            if (samePort.Count > 1) label += $" ({samePort.FindIndex(x => ReferenceEquals(x.Connection, c)) + 1})";
        }
        return $"{h.DisplayName} - {label}";
    }

    /// <summary>
    /// Zaufane klucze serwerów i certyfikaty hosta (okno hosta → „Klucze serwerów…”): klucz SSH połączeń SFTP,
    /// certyfikat FTPS i klucz zapamiętany w terminalu SSH przy instalacji kluczy. Forget czyści wpis w przekazanym hoście.
    /// </summary>
    public static List<TrustedServerKey> TrustedServerKeys(HostEntry h)
    {
        var list = new List<TrustedServerKey>();
        foreach (var m in h.Methods)
        {
            if (m.Kind == HostMethodKind.Files && m.Connection is { } c)
            {
                var where = $"{m.DisplayName} · {c.Host}:{c.Port}";
                if (c.HostKeySha256 != null)
                    list.Add(new TrustedServerKey(m, where, L.T("Klucz serwera SSH"), $"{c.HostKeyAlgorithm} {c.HostKeySha256}".Trim(), () =>
                    {
                        c.HostKeyAlgorithm = null;
                        c.HostKeySha256 = null;
                    }));
                if (c.CertificateSha256 != null)
                    list.Add(new TrustedServerKey(m, where, L.T("Certyfikat TLS (SHA256)"), c.CertificateSha256, () => c.CertificateSha256 = null));
            }
            else if (m.Kind == HostMethodKind.Ssh && m.HostKeySha256 != null)
                list.Add(new TrustedServerKey(m, $"{m.DisplayName} · {h.Address}:{h.PortFor(m)}", L.T("Klucz serwera SSH (instalacja kluczy)"),
                    $"{m.HostKeyAlgorithm} {m.HostKeySha256}".Trim(), () =>
                    {
                        m.HostKeyAlgorithm = null;
                        m.HostKeySha256 = null;
                    }));
        }
        return list;
    }

    /// <summary>
    /// „Klucze…” w oknie hosta: wybrany klucz = logowanie kluczem dla plików SFTP. Jak przy instalacji na serwerach
    /// tylko tego użytkownika, na którego idzie instalacja (pierwsze połączenie SFTP, bez niego terminal SSH).
    /// </summary>
    /// <param name="hostUser">Pole „Użytkownik” z okna (sposób bez własnego je dziedziczy).</param>
    public static void PasswordToKey(HostEntry h, string hostUser)
    {
        string User(HostMethod m) => (string.IsNullOrWhiteSpace(m.User) ? hostUser : m.User!).Trim();
        var sftp = FileMethods(h).Where(x => x.Connection.Protocol == RemoteProtocol.Sftp).ToList();
        var target = sftp.Select(x => x.Method).FirstOrDefault() ?? h.Methods.FirstOrDefault(m => m.Kind == HostMethodKind.Ssh);
        if (target == null) return;
        foreach (var (m, c) in sftp)
            if (c.Auth == RemoteAuth.Password && User(m) == User(target)) c.Auth = RemoteAuth.Key;
    }

    /// <summary>
    /// Zaufane klucze serwerów i certyfikaty, które trafiły do bazy, gdy okno hosta było otwarte (instalacja klucza
    /// z tego okna), przechodzą do zapisywanej kopii - inaczej „Zapisz” by je usunął. Tylko pola niezmienione w oknie
    /// i dla tego samego adresu i portu. Wołać po <see cref="Prepare"/>.
    /// </summary>
    /// <param name="before">Host w chwili otwarcia okna, <paramref name="now"/> - w bazie teraz.</param>
    public static void KeepLearnedTrust(HostEntry result, HostEntry before, HostEntry now)
    {
        foreach (var m in result.Methods)
        {
            if (before.Methods.FirstOrDefault(x => x.Id == m.Id) is not { } was || now.Methods.FirstOrDefault(x => x.Id == m.Id) is not { } stored) continue;
            if (m.Kind == HostMethodKind.Files && m.Connection is { } c && was.Connection is { } old && stored.Connection is { } db)
            {
                if (!string.Equals(c.Host, db.Host, StringComparison.OrdinalIgnoreCase) || c.Port != db.Port
                    || c.Protocol != db.Protocol || c.FtpsImplicit != db.FtpsImplicit) continue;
                if (c.HostKeySha256 == old.HostKeySha256)
                    (c.HostKeySha256, c.HostKeyAlgorithm, c.KeyExchange) = (db.HostKeySha256, db.HostKeyAlgorithm, db.KeyExchange);
                if (c.CertificateSha256 == old.CertificateSha256) c.CertificateSha256 = db.CertificateSha256;
            }
            else if (m.Kind == HostMethodKind.Ssh && m.HostKeySha256 == was.HostKeySha256
                     && string.Equals(result.Address, now.Address.Trim(), StringComparison.OrdinalIgnoreCase) && result.PortFor(m) == now.PortFor(stored))
                (m.HostKeySha256, m.HostKeyAlgorithm) = (stored.HostKeySha256, stored.HostKeyAlgorithm);
        }
    }

    /// <summary>
    /// Uwaga pod polem klucza: zapisany klucz nie leży na tym komputerze. Tak jest zwykle przy hoście ze wspólnych ustawień,
    /// bo one przenoszą samą ścieżkę, bez klucza. Null = klucz jest albo host go nie ma.
    /// </summary>
    public static string? MissingKeyNote(string? keyPath) =>
        string.IsNullOrWhiteSpace(keyPath) || File.Exists(keyPath.Trim()) ? null
            : L.T("Tego klucza nie ma na tym komputerze. Hosta możesz zmieniać i zapisać, ale logowanie tym kluczem zadziała tu dopiero, gdy plik znajdzie się w tym miejscu.");

    /// <summary>
    /// Co jest nie tak z własnym kluczem sposobu połączenia; null = w porządku. Niezmieniony klucz, którego nie ma na tym
    /// komputerze, nie przeszkadza w zapisie (jak w <see cref="Problem"/>).
    /// </summary>
    /// <param name="before">Klucz sprzed otwarcia okna.</param>
    public static string? MethodKeyProblem(string keyFile, string? before) =>
        keyFile.Length == 0 || (SameKey(keyFile, SshConfig.Expand(before ?? "")) && !File.Exists(keyFile)) ? null : SshKeys.CheckPrivateKeyFile(keyFile);

    static bool SameKey(string? a, string? b) => string.Equals(a?.Trim(), b?.Trim(), StringComparison.Ordinal);

    /// <summary>
    /// Co nie pozwala zapisać hosta; null = w porządku. Wołać po <see cref="Prepare"/>. Brak pliku klucza zatrzymuje tylko
    /// nowo wpisaną ścieżkę (literówka): host z innego komputera ma ścieżkę klucza, którego tu nie ma, i musi dać się zmienić.
    /// </summary>
    /// <param name="before">Host sprzed zmiany; null = nowy.</param>
    public static string? Problem(HostEntry h, HostEntry? before)
    {
        if (h.Address.Length == 0) return L.T("Podaj adres hosta (nazwę DNS albo IP).");
        if (h.Address.Any(char.IsWhiteSpace)) return L.T("Adres hosta nie może zawierać spacji.");
        if (h.KeyPath != null && !SameKey(h.KeyPath, before?.KeyPath) && !File.Exists(h.KeyPath)) return L.T($"Plik klucza nie istnieje: {h.KeyPath}");
        foreach (var m in h.Methods)
        {
            if (m.Port is int p && p is < 1 or > 65535) return L.T($"{m.DisplayName}: port musi być liczbą od 1 do 65535.");
            switch (m.Kind)
            {
                case HostMethodKind.Files when m.Connection is { } c:
                    if (c.Port is < 1 or > 65535) return L.T($"{m.DisplayName}: port musi być liczbą od 1 do 65535.");
                    if (c.Auth != RemoteAuth.Anonymous && c.User.Length == 0) return L.T($"{m.DisplayName}: podaj użytkownika (w hoście albo w tym sposobie połączenia).");
                    if (c.Auth == RemoteAuth.Key && h.KeyFor(m) == null) return L.T($"{m.DisplayName}: logowanie kluczem wymaga pliku klucza (w tym sposobie albo w hoście).");
                    break;
                case HostMethodKind.Files:
                    return L.T($"{m.DisplayName}: brak ustawień połączenia.");
                case HostMethodKind.Custom when string.IsNullOrWhiteSpace(m.Program) && !m.UsesLauncher:
                    return L.T($"{m.DisplayName}: podaj program.");
            }
        }
        return null;
    }

    /// <summary>Kopia hosta z nowymi Id (host, sposoby, połączenia) i nazwą „… (kopia)”.</summary>
    public static HostEntry Duplicate(HostEntry h)
    {
        var copy = h.Clone();
        copy.Id = Guid.NewGuid().ToString("N");
        copy.Name = h.DisplayName + L.T(" (kopia)");
        var ids = new Dictionary<string, string>();
        foreach (var m in copy.Methods)
        {
            ids[m.Id] = Guid.NewGuid().ToString("N");
            m.Id = ids[m.Id];
            if (m.Connection != null)
            {
                m.Connection.Id = Guid.NewGuid().ToString("N");
                m.Connection.Name = copy.Name;
            }
        }
        HostKeys.Renamed(copy, ids);
        return copy;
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
