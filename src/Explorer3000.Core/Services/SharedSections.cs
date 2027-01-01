using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>Jeden rodzaj ustawień wspólnych (hosty, ulubione, motywy, skróty) jako elementy klucz → tekst.</summary>
public interface ISharedSection
{
    /// <summary>Przedrostek kluczy tej sekcji.</summary>
    string Prefix { get; }

    /// <summary>Rodzaj ustawień dla użytkownika, np. „hosty”.</summary>
    string Name { get; }

    /// <summary>Leży w config.json, więc po zmianie trzeba go zapisać.</summary>
    bool InConfig { get; }

    /// <summary>Elementy tego komputera. Null = teraz nie da się ich odczytać (wtedy nic w tej sekcji się nie zmienia).</summary>
    Dictionary<string, string>? Read(IReadOnlyDictionary<string, string> remote, IReadOnlyDictionary<string, string>? baseItems);

    /// <summary>Stosuje zmiany (null = usuń). Zwraca klucze, których nie zastosowano (np. usunięcie zabrałoby jedyną kopię).</summary>
    IReadOnlyCollection<string> Apply(IReadOnlyDictionary<string, string?> changes);

    /// <summary>Nazwa elementu dla użytkownika, np. „host NAS”.</summary>
    string Describe(string key, string? value);

    /// <summary>Czym różnią się dwie wersje elementu, cecha po cesze. Null = po tej stronie element usunięto.</summary>
    IReadOnlyList<SharedDifference> Differences(string key, string? here, string? there);
}

/// <summary>Cecha elementu w obu wersjach, np. „adres”: 192.168.1.10 i serwer-nas.</summary>
public sealed record SharedDifference(string Label, string Here, string There);

/// <summary>Porównanie wersji elementu przy wyborze: tylko to, czym się różnią.</summary>
static class SharedVersions
{
    /// <param name="Raw">Wartość do porównania, gdy tekst jej nie oddaje (np. skrócone notatki).</param>
    public sealed record Field(string Label, string? Text, string? Raw = null)
    {
        public string Value => Raw ?? Text ?? "";
        public string Shown => string.IsNullOrEmpty(Text) ? L.T("brak") : Text;
    }

    /// <summary>Pola obu wersji w tej samej kolejności. Null = tej wersji nie ma: obok jest wszystko, co wypełnione.</summary>
    public static List<SharedDifference> Table(IReadOnlyList<Field>? here, IReadOnlyList<Field>? there)
    {
        var rows = new List<SharedDifference>();
        if (here == null || there == null)
        {
            foreach (var f in (here ?? there ?? []).Where(f => f.Value.Length > 0))
                rows.Add(here == null ? new(f.Label, "", f.Shown) : new(f.Label, f.Shown, ""));
            return rows;
        }
        for (int i = 0; i < here.Count; i++)
        {
            if (here[i].Value == there[i].Value) continue;
            bool same = here[i].Shown == there[i].Shown; // różni je coś, czego tekst nie mówi
            rows.Add(new(here[i].Label, here[i].Shown, same ? there[i].Shown + " " + L.T("(inne szczegóły)") : there[i].Shown));
        }
        return rows;
    }

    public static string Short(string text)
    {
        text = text.ReplaceLineEndings(" ").Trim();
        return text.Length > 60 ? text[..60].TrimEnd() + "…" : text;
    }
}

/// <summary>Wspólna postać wartości: ten sam zestaw pól zawsze daje ten sam tekst (porównania i wykrywanie zmian).</summary>
public static class SharedValues
{
    static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string Text(JsonNode? node) => Sorted(node)?.ToJsonString(Compact) ?? "null";

    public static string Text<T>(T value, JsonSerializerOptions? options = null) =>
        Text(JsonSerializer.SerializeToNode(value, options));

    static JsonNode? Sorted(JsonNode? node) => node switch
    {
        JsonObject o => new JsonObject(o.Where(p => p.Value != null).OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => KeyValuePair.Create(p.Key, Sorted(p.Value)))),
        JsonArray a => new JsonArray(a.Select(Sorted).ToArray()),
        _ => node?.DeepClone(),
    };

    public static JsonNode? Parse(string text) => JsonNode.Parse(text);
}

/// <summary>Ścieżki pod folderem domowym jako „~/…”: na drugim komputerze użytkownik może mieć inną nazwę.</summary>
public static class PortablePaths
{
    static StringComparison Case => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public static string? Shorten(string? path, string home)
    {
        if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(home)) return path;
        home = home.TrimEnd('/', '\\');
        if (path.Length > home.Length + 1 && path.StartsWith(home, Case) && path[home.Length] is '/' or '\\')
            return "~/" + path[(home.Length + 1)..].Replace('\\', '/');
        return path;
    }

    public static string? Expand(string? path, string home)
    {
        if (path == null || !path.StartsWith("~/", StringComparison.Ordinal)) return path;
        return Path.Combine(home, path[2..].Replace('/', Path.DirectorySeparatorChar));
    }
}

/// <summary>Hosty z bazy (bez haseł i kluczy). Zatwierdzone polecenia zostają na swoim komputerze.</summary>
public sealed class SharedHosts(HostsStore store, string? home = null) : ISharedSection
{
    readonly string _home = home ?? KnownPaths.Profile;

    public string Prefix => "host/";

    public string Name => L.T("hosty");

    public bool InConfig => false;

    public Dictionary<string, string>? Read(IReadOnlyDictionary<string, string> remote, IReadOnlyDictionary<string, string>? baseItems)
    {
        if (store.IsLocked || store.LoadProblem != null) return null;
        try
        {
            var db = store.Snapshot();
            Adopt(db, remote, baseItems);
            return db.Hosts.ToDictionary(h => Prefix + h.Id, Value, StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// Ten sam host dodany osobno na obu komputerach (ten sam adres i nazwa, inny identyfikator): przyjmuje identyfikator
    /// ze wspólnego pliku, zamiast zostać zdublowany.
    /// </summary>
    void Adopt(HostsDatabase db, IReadOnlyDictionary<string, string> remote, IReadOnlyDictionary<string, string>? baseItems)
    {
        var mine = db.Hosts.Select(h => Prefix + h.Id).ToHashSet(StringComparer.Ordinal);
        var free = remote.Where(kv => kv.Key.StartsWith(Prefix, StringComparison.Ordinal) && !mine.Contains(kv.Key) && baseItems?.ContainsKey(kv.Key) != true)
            .Select(kv => Parse(kv.Value)).OfType<HostEntry>().ToList();
        var renames = new Dictionary<string, string>();
        foreach (var h in db.Hosts)
        {
            if (remote.ContainsKey(Prefix + h.Id) || baseItems?.ContainsKey(Prefix + h.Id) == true) continue;
            var same = free.FirstOrDefault(r => string.Equals(r.Address, h.Address, StringComparison.OrdinalIgnoreCase)
                                                && string.Equals(r.DisplayName, h.DisplayName, StringComparison.CurrentCultureIgnoreCase));
            if (same == null) continue;
            free.Remove(same);
            renames[h.Id] = same.Id;
            h.Id = same.Id;
        }
        if (renames.Count == 0) return;
        store.Update(real =>
        {
            foreach (var h in real.Hosts)
                if (renames.TryGetValue(h.Id, out var id)) h.Id = id;
            real.ExpandedHosts = real.ExpandedHosts.Select(x => renames.GetValueOrDefault(x, x)).ToList();
        });
    }

    string Value(HostEntry host)
    {
        var h = host.Clone();
        HostKeys.ToShared(h);
        h.KeyPath = PortablePaths.Shorten(h.KeyPath, _home);
        foreach (var m in h.Methods)
        {
            m.ApprovedCommandHash = null; // HMAC kluczem tego komputera: na innym nic nie znaczy
            m.KeyPath = PortablePaths.Shorten(m.KeyPath, _home);
            if (m.Connection != null) m.Connection.KeyPath = PortablePaths.Shorten(m.Connection.KeyPath, _home);
        }
        return SharedValues.Text(h, HostsStore.Json);
    }

    static HostEntry? Parse(string value)
    {
        try { return JsonSerializer.Deserialize<HostEntry>(value, HostsStore.Json); }
        catch (JsonException) { return null; }
    }

    public IReadOnlyCollection<string> Apply(IReadOnlyDictionary<string, string?> changes)
    {
        if (changes.Count == 0) return [];
        if (store.IsLocked) return changes.Keys.ToList();
        var failed = new List<string>();
        store.KeepCopy("przed-synchronizacja");
        store.Update(db =>
        {
            foreach (var (key, value) in changes)
            {
                var id = key[Prefix.Length..];
                int at = db.Hosts.FindIndex(x => x.Id == id);
                if (value == null)
                {
                    if (at >= 0) db.Hosts.RemoveAt(at);
                    continue;
                }
                if (Parse(value) is not { } h || h.Id != id)
                {
                    failed.Add(key);
                    continue;
                }
                h.KeyPath = PortablePaths.Expand(h.KeyPath, _home);
                foreach (var m in h.Methods)
                {
                    m.KeyPath = PortablePaths.Expand(m.KeyPath, _home);
                    if (m.Connection != null) m.Connection.KeyPath = PortablePaths.Expand(m.Connection.KeyPath, _home);
                    if (at >= 0) m.ApprovedCommandHash = db.Hosts[at].Methods.FirstOrDefault(x => x.Id == m.Id)?.ApprovedCommandHash;
                }
                h.SharedKeys = null;
                if (at >= 0)
                {
                    HostKeys.KeepMine(h, db.Hosts[at]);
                    db.Hosts[at] = h;
                }
                else db.Hosts.Add(h);
                if (!string.IsNullOrWhiteSpace(h.Group) && !db.GroupOrder.Contains(h.Group)) db.GroupOrder.Add(h.Group);
            }
            db.Normalize();
        });
        return failed;
    }

    public string Describe(string key, string? value) =>
        L.T($"host „{(value != null && Parse(value) is { } h ? h.DisplayName : key[Prefix.Length..])}”");

    public IReadOnlyList<SharedDifference> Differences(string key, string? here, string? there) => SharedVersions.Table(Fields(here), Fields(there));

    static List<SharedVersions.Field>? Fields(string? value)
    {
        if (value == null || Parse(value) is not { } h) return null;
        var methods = string.Join(", ", h.Methods.Select(m => m.DisplayName
            + (m.Port is { } port ? $" {port}" : "") + (string.IsNullOrEmpty(m.User) ? "" : $" ({m.User})")));
        return
        [
            new(L.T("nazwa"), h.Name),
            new(L.T("adres"), h.Address),
            new(L.T("użytkownik"), h.User),
            new(L.T("grupa"), h.Group),
            new(L.T("klucz SSH"), h.KeyPath),
            new(L.T("połączenia"), methods, h.Methods.Count == 0 ? "" : SharedValues.Text(h.Methods, HostsStore.Json)),
            new(L.T("notatki"), SharedVersions.Short(h.Notes ?? ""), h.Notes),
        ];
    }
}

/// <summary>Panel ulubionych: pliki i ich grupy. Kopie zapasowe plików („Zachowaj kopię”) zostają na swoim komputerze.</summary>
public sealed class SharedFavorites(AppConfig config, string? home = null) : ISharedSection
{
    const string Group = "favorite/group/";
    const string File_ = "favorite/file/";
    readonly string _home = home ?? KnownPaths.Profile;

    public string Prefix => "favorite/";

    public string Name => L.T("ulubione");

    public bool InConfig => true;

    public Dictionary<string, string>? Read(IReadOnlyDictionary<string, string> remote, IReadOnlyDictionary<string, string>? baseItems)
    {
        // Ustawienia domyślne po błędzie odczytu to nie „usunięto wszystko”, a bez zapisu zmiany by przepadły.
        if (!ConfigService.CanSave) return null;
        var items = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var f in config.Favorites) items.TryAdd(KeyOf(f.Path), Value(f));
        foreach (var g in config.FavoriteGroups) items.TryAdd(Group + g, "true");
        return items;
    }

    string KeyOf(string path) => File_ + PortablePaths.Shorten(path, _home);

    string Value(FavoriteFile f)
    {
        var node = JsonSerializer.SerializeToNode(f)!.AsObject();
        node[nameof(FavoriteFile.Path)] = PortablePaths.Shorten(f.Path, _home);
        node.Remove(nameof(FavoriteFile.CopyFile));
        node.Remove(nameof(FavoriteFile.CopiedFromUtc));
        return SharedValues.Text(node);
    }

    public IReadOnlyCollection<string> Apply(IReadOnlyDictionary<string, string?> changes)
    {
        var failed = new List<string>();
        // Najpierw pliki, potem grupy: usunięcie grupy ma sens dopiero, gdy jej pliki już zniknęły.
        foreach (var (key, value) in changes.OrderBy(c => c.Key.StartsWith(Group, StringComparison.Ordinal)))
        {
            if (key.StartsWith(Group, StringComparison.Ordinal))
            {
                var name = key[Group.Length..];
                if (value != null)
                {
                    if (!config.FavoriteGroups.Contains(name)) config.FavoriteGroups.Add(name);
                }
                else if (config.Favorites.Any(f => f.Group == name || f.Group.StartsWith(name + "/", StringComparison.Ordinal))) failed.Add(key);
                else config.FavoriteGroups.Remove(name);
                continue;
            }
            var existing = config.Favorites.FirstOrDefault(f => KeyOf(f.Path) == key);
            if (value == null)
            {
                if (existing == null) continue;
                if (OnlyCopy(existing)) failed.Add(key);
                else FavoritesStore.Remove(config, existing);
                continue;
            }
            FavoriteFile? incoming = null;
            try { incoming = JsonSerializer.Deserialize<FavoriteFile>(value); }
            catch (JsonException) { }
            if (incoming?.Path is not { Length: > 0 })
            {
                failed.Add(key);
                continue;
            }
            if (existing == null)
            {
                incoming.Path = PortablePaths.Expand(incoming.Path, _home)!;
                incoming.Group ??= "";
                incoming.CopyFile = null;
                incoming.CopiedFromUtc = null;
                config.Favorites.Add(incoming);
                if (incoming.KeepCopy) TryCopy(incoming);
                continue;
            }
            existing.Name = incoming.Name;
            existing.Group = incoming.Group ?? "";
            existing.RunInTerminal = incoming.RunInTerminal;
            existing.Arguments = incoming.Arguments;
            existing.Extra = incoming.Extra;
            if (existing.KeepCopy == incoming.KeepCopy) continue;
            if (incoming.KeepCopy)
            {
                existing.KeepCopy = true;
                TryCopy(existing);
            }
            else if (OnlyCopy(existing)) failed.Add(key);
            else FavoritesStore.SetKeepCopy(existing, false);
        }
        FavoritesTree.Normalize(config);
        return failed;
    }

    /// <summary>Oryginału nie ma, jest kopia programu: usunięcie z ulubionych na życzenie drugiego komputera by ją skasowało.</summary>
    static bool OnlyCopy(FavoriteFile f) => FavoritesStore.SourceOf(f) == FavoriteSource.Backup;

    static void TryCopy(FavoriteFile f)
    {
        try { FavoritesStore.SyncCopy(f, force: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ErrorLog.Write(ex, FavoritesStore.DisplayName(f)); }
    }

    public string Describe(string key, string? value) => key.StartsWith(Group, StringComparison.Ordinal)
        ? L.T($"grupa ulubionych „{key[Group.Length..]}”")
        : L.T($"ulubiony plik „{key[File_.Length..]}”");

    public IReadOnlyList<SharedDifference> Differences(string key, string? here, string? there)
    {
        if (key.StartsWith(Group, StringComparison.Ordinal)) return []; // grupa to sama nazwa: jest albo jej nie ma
        return SharedVersions.Table(Fields(here), Fields(there));

        static List<SharedVersions.Field>? Fields(string? text)
        {
            FavoriteFile? f = null;
            try { f = text == null ? null : JsonSerializer.Deserialize<FavoriteFile>(text); }
            catch (JsonException) { }
            return f == null ? null :
            [
                new(L.T("nazwa"), f.Name),
                new(L.T("grupa"), f.Group),
                new(L.T("w terminalu"), f.RunInTerminal == true ? L.T("tak") : L.T("nie"), f.RunInTerminal == true ? "1" : ""),
                new(L.T("argumenty"), f.Arguments),
                new(L.T("kopia zapasowa"), f.KeepCopy ? L.T("tak") : L.T("nie"), f.KeepCopy ? "1" : ""),
            ];
        }
    }
}

/// <summary>Pliki motywów z katalogu motywów (wybór motywu zostaje na każdym komputerze osobny).</summary>
public sealed class SharedThemes(string? dir = null) : ISharedSection
{
    const long MaxFile = 16L * 1024 * 1024;
    readonly string _dir = dir ?? ThemeStore.Dir;

    public string Prefix => "theme/";

    public string Name => L.T("motywy");

    public bool InConfig => false;

    public Dictionary<string, string>? Read(IReadOnlyDictionary<string, string> remote, IReadOnlyDictionary<string, string>? baseItems)
    {
        var items = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            if (!Directory.Exists(_dir)) return items;
            foreach (var file in Directory.EnumerateFiles(_dir))
            {
                if (!Path.GetExtension(file).Equals(ThemeFile.Extension, StringComparison.OrdinalIgnoreCase)) continue;
                if (new FileInfo(file).Length > MaxFile) continue;
                items[Prefix + Path.GetFileName(file)] = SharedValues.Text(JsonValue.Create(File.ReadAllText(file)));
            }
        }
        // Nieczytelny plik albo katalog to nie „usunięty motyw”: cała sekcja czeka.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        return items;
    }

    public IReadOnlyCollection<string> Apply(IReadOnlyDictionary<string, string?> changes)
    {
        var failed = new List<string>();
        foreach (var (key, value) in changes)
        {
            var name = key[Prefix.Length..];
            if (name != Path.GetFileName(name) || name.IndexOfAny(['/', '\\', ':']) >= 0 || !name.EndsWith(ThemeFile.Extension, StringComparison.OrdinalIgnoreCase))
            {
                failed.Add(key);
                continue;
            }
            var file = Path.Combine(_dir, name);
            try
            {
                if (value == null)
                {
                    if (!File.Exists(file)) continue;
                    SafeFile.CopyAside(file, "przed-synchronizacja");
                    File.Delete(file);
                    continue;
                }
                var bytes = Encoding.UTF8.GetBytes(SharedValues.Parse(value)!.GetValue<string>());
                ThemeFile.Import(bytes, stored: true); // tylko poprawny motyw
                if (File.Exists(file)) SafeFile.CopyAside(file, "przed-synchronizacja");
                SafeFile.CreateDirectory(_dir);
                SafeFile.Write(file, bytes);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or InvalidOperationException)
            {
                ErrorLog.Write(ex, name);
                failed.Add(key);
            }
        }
        return failed;
    }

    public string Describe(string key, string? value) => L.T($"motyw „{Path.GetFileNameWithoutExtension(key[Prefix.Length..])}”");

    public IReadOnlyList<SharedDifference> Differences(string key, string? here, string? there)
    {
        static string[] Lines(string? text)
        {
            try { return text == null ? [] : SharedValues.Parse(text)!.GetValue<string>().Split('\n', StringSplitOptions.TrimEntries); }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return []; }
        }
        static string Only(string[] mine, string[] other) =>
            string.Join("  ", mine.Except(other).Where(l => l.Length > 0).Take(3).Select(SharedVersions.Short)) is { Length: > 0 } text ? text : L.T("brak");
        if (here == null || there == null) return [];
        var (left, right) = (Lines(here), Lines(there));
        return [new(L.T("inne wpisy"), Only(left, right), Only(right, left))];
    }
}

/// <summary>Zapisane wyszukiwania: każde osobno po nazwie, folder jako „~/…”.</summary>
public sealed class SharedSearches(AppConfig config, string? home = null) : ISharedSection
{
    readonly string _home = home ?? KnownPaths.Profile;

    public string Prefix => "search/";

    public string Name => L.T("wyszukiwania");

    public bool InConfig => true;

    public Dictionary<string, string>? Read(IReadOnlyDictionary<string, string> remote, IReadOnlyDictionary<string, string>? baseItems)
    {
        if (!ConfigService.CanSave) return null;
        var items = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var s in config.SavedSearches) items.TryAdd(Prefix + s.Name, Value(s));
        return items;
    }

    string Value(SavedSearch search)
    {
        var node = JsonSerializer.SerializeToNode(search)!.AsObject();
        node[nameof(SavedSearch.Folder)] = PortablePaths.Shorten(search.Folder, _home);
        return SharedValues.Text(node);
    }

    public IReadOnlyCollection<string> Apply(IReadOnlyDictionary<string, string?> changes)
    {
        var failed = new List<string>();
        foreach (var (key, value) in changes)
        {
            var name = key[Prefix.Length..];
            int at = config.SavedSearches.FindIndex(s => s.Name == name);
            if (value == null)
            {
                if (at >= 0) config.SavedSearches.RemoveAt(at);
                continue;
            }
            SavedSearch? incoming = null;
            try { incoming = JsonSerializer.Deserialize<SavedSearch>(value); }
            catch (JsonException) { }
            if (incoming == null || string.IsNullOrWhiteSpace(incoming.Query) || incoming.Name != name)
            {
                failed.Add(key);
                continue;
            }
            incoming.Folder = PortablePaths.Expand(incoming.Folder, _home) ?? "";
            if (at >= 0) config.SavedSearches[at] = incoming;
            else config.SavedSearches.Add(incoming);
        }
        config.SavedSearches = SavedSearch.Normalize(config.SavedSearches);
        return failed;
    }

    public string Describe(string key, string? value) => L.T($"wyszukiwanie „{key[Prefix.Length..]}”");

    public IReadOnlyList<SharedDifference> Differences(string key, string? here, string? there)
    {
        return SharedVersions.Table(Fields(here), Fields(there));

        static List<SharedVersions.Field>? Fields(string? text)
        {
            SavedSearch? s = null;
            try { s = text == null ? null : JsonSerializer.Deserialize<SavedSearch>(text); }
            catch (JsonException) { }
            return s == null ? null : [new(L.T("szukany tekst"), s.Query), new(L.T("folder"), string.IsNullOrEmpty(s.Folder) ? L.T("otwarty folder") : s.Folder)];
        }
    }
}

/// <summary>Skróty klawiszowe: zestaw Total Commandera i własne zmiany, każde polecenie osobno.</summary>
public sealed class SharedKeys(AppConfig config) : ISharedSection
{
    const string Commander = "keys/commander";
    const string Command = "keys/cmd/";

    public string Prefix => "keys/";

    public string Name => L.T("skróty");

    public bool InConfig => true;

    public Dictionary<string, string>? Read(IReadOnlyDictionary<string, string> remote, IReadOnlyDictionary<string, string>? baseItems)
    {
        if (!ConfigService.CanSave) return null;
        var items = new Dictionary<string, string>(StringComparer.Ordinal);
        // Wyłączone na nowym komputerze to ustawienie domyślne, a nie wybór: bierze to, co jest w pliku, bez pytania o konflikt.
        if (config.TotalCommanderKeys || remote.GetValueOrDefault(Commander) != "true" || baseItems?.ContainsKey(Commander) == true)
            items[Commander] = SharedValues.Text(config.TotalCommanderKeys);
        foreach (var (id, keys) in config.KeyShortcuts) items[Command + id] = SharedValues.Text(keys);
        return items;
    }

    public IReadOnlyCollection<string> Apply(IReadOnlyDictionary<string, string?> changes)
    {
        var failed = new List<string>();
        foreach (var (key, value) in changes)
        {
            if (key == Commander)
            {
                if (value != null) config.TotalCommanderKeys = value == "true";
                continue;
            }
            if (!key.StartsWith(Command, StringComparison.Ordinal)) continue;
            var id = key[Command.Length..];
            if (value == null)
            {
                config.KeyShortcuts.Remove(id);
                continue;
            }
            try { config.KeyShortcuts[id] = JsonSerializer.Deserialize<List<string>>(value) ?? []; }
            catch (JsonException) { failed.Add(key); }
        }
        return failed;
    }

    public string Describe(string key, string? value)
    {
        if (key == Commander) return L.T("skróty w stylu Total Commandera");
        var id = key[Command.Length..];
        return L.T($"skróty polecenia „{AppCommands.All.FirstOrDefault(c => c.Id == id)?.Name ?? id}”");
    }

    public IReadOnlyList<SharedDifference> Differences(string key, string? here, string? there)
    {
        return SharedVersions.Table(Fields(here), Fields(there));

        List<SharedVersions.Field>? Fields(string? value)
        {
            if (value == null) return null;
            if (key == Commander) return [new(L.T("stan"), value == "true" ? L.T("włączone") : L.T("wyłączone"))];
            try { return [new(L.T("klawisze"), string.Join(", ", JsonSerializer.Deserialize<List<string>>(value) ?? []))]; }
            catch (JsonException) { return null; }
        }
    }
}
