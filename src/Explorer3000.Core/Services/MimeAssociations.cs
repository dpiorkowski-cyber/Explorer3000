using System.Text;
using System.Text.RegularExpressions;

namespace Explorer3000.Services;

/// <summary>Jeden plik <c>mimeapps.list</c>: domyślne, dodane i usunięte powiązania (typ → identyfikatory .desktop).</summary>
public sealed record MimeAppsList(
    Dictionary<string, List<string>> Default,
    Dictionary<string, List<string>> Added,
    Dictionary<string, List<string>> Removed);

/// <summary>Wzorzec z bazy shared-mime-info (<c>globs2</c>: waga:typ:wzorzec[:flagi]).</summary>
public sealed record MimeGlob(int Weight, string Type, string Pattern, bool CaseSensitive);

/// <summary>
/// „Otwórz za pomocą” na Linuksie (specyfikacje freedesktop: shared-mime-info i MIME Applications Associations):
/// typ pliku z nazwy (<c>globs2</c>), typy nadrzędne (<c>subclasses</c>, np. text/markdown → text/plain), programy dla
/// typu w kolejności jak w menedżerach plików (domyślny, dodane powiązania, deklarujące typ) i zapis domyślnego
/// programu do <c>mimeapps.list</c> użytkownika - ten sam plik czytają xdg-open, KDE (Dolphin), GNOME i Cinnamon.
/// </summary>
public static class MimeAssociations
{
    const string DefaultSection = "Default Applications";
    const string AddedSection = "Added Associations";
    const string RemovedSection = "Removed Associations";

    // ------------------------------------------------------------------ foldery

    static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    static string ConfigHome =>
        Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } c ? c : Path.Combine(Home, ".config");

    static string DataHome =>
        Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } d ? d : Path.Combine(Home, ".local", "share");

    static IEnumerable<string> DataDirs()
    {
        yield return DataHome;
        var dirs = Environment.GetEnvironmentVariable("XDG_DATA_DIRS");
        foreach (var d in string.IsNullOrEmpty(dirs) ? ["/usr/local/share", "/usr/share"] : dirs.Split(':', StringSplitOptions.RemoveEmptyEntries))
            yield return d;
    }

    /// <summary>Nazwy pulpitu z <c>XDG_CURRENT_DESKTOP</c> małymi literami („KDE” → „kde”), do plików <c>kde-mimeapps.list</c>.</summary>
    public static List<string> DesktopNames(string? currentDesktop = null) =>
        (currentDesktop ?? Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "")
            .Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(n => n.ToLowerInvariant()).ToList();

    /// <summary>Pliki <c>mimeapps.list</c> w kolejności ważności ze specyfikacji (pierwszy wygrywa).</summary>
    public static List<string> MimeAppsFiles(string configHome, IEnumerable<string> configDirs, string dataHome, IEnumerable<string> dataDirs, IReadOnlyList<string> desktops)
    {
        var list = new List<string>();
        void Add(string dir)
        {
            foreach (var d in desktops) list.Add(Path.Combine(dir, d + "-mimeapps.list"));
            list.Add(Path.Combine(dir, "mimeapps.list"));
        }
        Add(configHome);
        foreach (var d in configDirs) Add(d);
        Add(Path.Combine(dataHome, "applications"));
        foreach (var d in dataDirs) Add(Path.Combine(d, "applications"));
        return list;
    }

    static List<string> SystemMimeAppsFiles()
    {
        var configDirs = Environment.GetEnvironmentVariable("XDG_CONFIG_DIRS") is { Length: > 0 } c
            ? c.Split(':', StringSplitOptions.RemoveEmptyEntries) : ["/etc/xdg"];
        return MimeAppsFiles(ConfigHome, configDirs, DataHome, DataDirs().Skip(1), DesktopNames());
    }

    // ------------------------------------------------------------------ mimeapps.list

    public static MimeAppsList ParseMimeApps(IEnumerable<string> lines)
    {
        var result = new MimeAppsList(new(), new(), new());
        Dictionary<string, List<string>>? section = null;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            if (line.StartsWith('['))
            {
                section = line switch
                {
                    "[" + DefaultSection + "]" => result.Default,
                    "[" + AddedSection + "]" => result.Added,
                    "[" + RemovedSection + "]" => result.Removed,
                    _ => null,
                };
                continue;
            }
            int eq = line.IndexOf('=');
            if (section == null || eq <= 0) continue;
            var mime = line[..eq].Trim().ToLowerInvariant();
            var ids = line[(eq + 1)..].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (!section.TryGetValue(mime, out var existing)) section[mime] = existing = new();
            foreach (var id in ids)
                if (!existing.Contains(id)) existing.Add(id);
        }
        return result;
    }

    static List<MimeAppsList> LoadLists(IEnumerable<string> files)
    {
        var lists = new List<MimeAppsList>();
        foreach (var f in files)
        {
            try
            {
                if (File.Exists(f)) lists.Add(ParseMimeApps(File.ReadLines(f)));
            }
            catch { }
        }
        return lists;
    }

    /// <summary>
    /// Treść <c>mimeapps.list</c> z <paramref name="id"/> jako domyślnym programem dla <paramref name="mime"/>: wpis
    /// w [Default Applications], program na początku [Added Associations], usunięty z [Removed Associations].
    /// Pozostałe wpisy i sekcje bez zmian.
    /// </summary>
    public static string WithDefault(string? content, string mime, string id)
    {
        var lines = (content ?? "").Replace("\r\n", "\n").Split('\n').ToList();
        if (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);

        // Zakres sekcji: indeks nagłówka i koniec (pierwszy następny nagłówek albo koniec pliku).
        (int Head, int End)? Find(string name)
        {
            int head = lines.FindIndex(l => l.Trim() == "[" + name + "]");
            if (head < 0) return null;
            int end = lines.FindIndex(head + 1, l => l.TrimStart().StartsWith('['));
            return (head, end < 0 ? lines.Count : end);
        }
        void Set(string name, Func<List<string>, List<string>> change)
        {
            var range = Find(name);
            if (range == null)
            {
                var ids = change(new());
                if (ids.Count == 0) return;
                if (lines.Count > 0 && lines[^1].Trim().Length > 0) lines.Add("");
                lines.Add("[" + name + "]");
                lines.Add(mime + "=" + string.Join(';', ids) + ";");
                return;
            }
            var (head, end) = range.Value;
            int at = -1;
            for (int i = head + 1; i < end; i++)
            {
                int eq = lines[i].IndexOf('=');
                if (eq > 0 && lines[i][..eq].Trim().Equals(mime, StringComparison.OrdinalIgnoreCase)) { at = i; break; }
            }
            var current = at < 0 ? new List<string>()
                : lines[at][(lines[at].IndexOf('=') + 1)..].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            var updated = change(current);
            if (at >= 0 && updated.Count == 0) lines.RemoveAt(at);
            else if (at >= 0) lines[at] = mime + "=" + string.Join(';', updated) + ";";
            else if (updated.Count > 0)
            {
                // Za ostatnim niepustym wierszem sekcji.
                int insert = end;
                while (insert > head + 1 && lines[insert - 1].Trim().Length == 0) insert--;
                lines.Insert(insert, mime + "=" + string.Join(';', updated) + ";");
            }
        }
        Set(DefaultSection, _ => [id]);
        Set(AddedSection, ids => ids.Where(x => x != id).Prepend(id).ToList());
        Set(RemovedSection, ids => ids.Where(x => x != id).ToList());
        return string.Join('\n', lines) + "\n";
    }

    /// <summary>
    /// Ustawia domyślny program dla typu w <c>~/.config/mimeapps.list</c>. Plik pulpitu (np. <c>kde-mimeapps.list</c>),
    /// który ma własny wpis dla tego typu, wygrywałby z ogólnym - jest poprawiany tak samo.
    /// </summary>
    public static void SetDefault(string mime, string id, string? configHome = null, IReadOnlyList<string>? desktops = null)
    {
        var dir = configHome ?? ConfigHome;
        Directory.CreateDirectory(dir);
        Write(Path.Combine(dir, "mimeapps.list"));
        foreach (var d in desktops ?? DesktopNames())
        {
            var f = Path.Combine(dir, d + "-mimeapps.list");
            if (File.Exists(f) && ParseMimeApps(File.ReadLines(f)).Default.ContainsKey(mime.ToLowerInvariant())) Write(f);
        }

        void Write(string file)
        {
            var before = File.Exists(file) ? File.ReadAllText(file) : null;
            var tmp = file + ".e3k-tmp";
            File.WriteAllText(tmp, WithDefault(before, mime, id), new UTF8Encoding(false));
            File.Move(tmp, file, true);
        }
    }

    /// <summary>
    /// Domyślny program przez <c>xdg-mime</c> (tak ustawia się menedżer plików). Wyjątek, gdy narzędzia nie da się
    /// uruchomić, kończy się błędem albo nic nie zmieniło - inaczej program mówiłby „ustawione” bez skutku.
    /// </summary>
    /// <param name="took">Czy odczytany potem domyślny program oznacza powodzenie; domyślnie: to <paramref name="desktopFile"/>.</param>
    public static void SetSystemDefault(string mime, string desktopFile, string program = "xdg-mime", Func<string, bool>? took = null)
    {
        var result = ProcessCapture.Run(program, ["default", desktopFile, mime], TimeSpan.FromSeconds(15))
                     ?? throw new InvalidOperationException(L.T("Nie udało się zmienić domyślnego programu, bo brakuje programu xdg-mime. Zainstaluj pakiet xdg-utils."));
        if (result.ExitCode == 0)
        {
            // Kod 0 jest także wtedy, gdy xdg-mime nie mógł zapisać mimeapps.list - o skutku mówi dopiero odczyt.
            var query = ProcessCapture.Run(program, ["query", "default", mime], TimeSpan.FromSeconds(15));
            if (query is not { Succeeded: true }) return; // nie da się sprawdzić (błąd, niepełny odczyt) - nie zgadujemy
            var now = query.Output.Trim();
            if (took?.Invoke(now) ?? now.Equals(desktopFile, StringComparison.OrdinalIgnoreCase)) return;
            throw new InvalidOperationException(L.T($"Domyślny program się nie zmienił (teraz: {(now.Length > 0 ? now : "-")}). Sprawdź prawa zapisu do ~/.config/mimeapps.list."));
        }
        var why = result.Error.Trim();
        if (why.Length == 0) why = result.Output.Trim();
        throw new InvalidOperationException(L.T($"Nie udało się zmienić domyślnego programu (xdg-mime, kod {result.ExitCode}). Możesz go zmienić w ustawieniach systemu.") + (why.Length > 0 ? "\n" + why : ""));
    }

    // ------------------------------------------------------------------ typ pliku

    public static List<MimeGlob> ParseGlobs2(IEnumerable<string> lines)
    {
        var list = new List<MimeGlob>();
        foreach (var raw in lines)
        {
            if (raw.Length == 0 || raw[0] == '#') continue;
            var parts = raw.Split(':');
            if (parts.Length < 3 || !int.TryParse(parts[0], out var weight)) continue;
            bool cs = parts.Length > 3 && parts[3].Split(',').Contains("cs");
            list.Add(new MimeGlob(weight, parts[1], parts[2], cs));
        }
        return list;
    }

    /// <summary>Pary typ → typy nadrzędne (plik <c>subclasses</c>, wiersz „typ nadrzędny”).</summary>
    public static Dictionary<string, List<string>> ParsePairs(IEnumerable<string> lines)
    {
        var map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in lines)
        {
            var parts = raw.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2 || parts[0].StartsWith('#')) continue;
            if (!map.TryGetValue(parts[0], out var l)) map[parts[0]] = l = new();
            l.Add(parts[1]);
        }
        return map;
    }

    /// <summary>
    /// Typ z nazwy pliku: najpierw dokładna nazwa (np. „Makefile”), potem wzorce; wyższa waga, przy równej dłuższy
    /// wzorzec (jak w specyfikacji). Null - nieznany.
    /// </summary>
    public static string? TypeFromName(string fileName, IReadOnlyList<MimeGlob> globs)
    {
        MimeGlob? best = null;
        bool Better(MimeGlob g) => best == null || g.Weight > best.Weight || (g.Weight == best.Weight && g.Pattern.Length > best.Pattern.Length);
        foreach (var g in globs)
        {
            if (!Matches(g, fileName)) continue;
            if (Better(g)) best = g;
        }
        return best?.Type;
    }

    static bool Matches(MimeGlob g, string name)
    {
        var cmp = g.CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var p = g.Pattern;
        if (p.IndexOfAny(['*', '?', '[']) < 0) return name.Equals(p, cmp);
        // Najczęstszy przypadek „*.ext” bez wyrażeń regularnych.
        if (p[0] == '*' && p.IndexOfAny(['*', '?', '['], 1) < 0) return name.Length >= p.Length - 1 && name.EndsWith(p[1..], cmp);
        var regex = "^" + Regex.Escape(p).Replace(@"\*", ".*").Replace(@"\?", ".").Replace(@"\[", "[") + "$";
        try { return Regex.IsMatch(name, regex, g.CaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase); }
        catch { return false; }
    }

    /// <summary>Typ i typy nadrzędne po kolei (bez powtórzeń); każdy text/* ma nadrzędny text/plain.</summary>
    public static List<string> WithParents(string mime, IReadOnlyDictionary<string, List<string>> subclasses)
    {
        var result = new List<string>();
        var queue = new Queue<string>();
        queue.Enqueue(mime);
        while (queue.Count > 0)
        {
            var t = queue.Dequeue();
            if (result.Contains(t, StringComparer.OrdinalIgnoreCase)) continue;
            result.Add(t);
            if (subclasses.TryGetValue(t, out var parents))
                foreach (var p in parents) queue.Enqueue(p);
            // Specyfikacja: każdy text/* jest też zwykłym tekstem, nawet gdy baza podaje mu innego rodzica (skrypty powłoki).
            if (t.StartsWith("text/", StringComparison.OrdinalIgnoreCase)) queue.Enqueue("text/plain");
        }
        return result;
    }

    sealed record MimeDb(List<MimeGlob> Globs, Dictionary<string, List<string>> Subclasses, Dictionary<string, List<string>> Aliases);

    static MimeDb? _db;

    static MimeDb Db => _db ??= LoadDb();

    static MimeDb LoadDb()
    {
        var globs = new List<MimeGlob>();
        var sub = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var aliases = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        // Baza użytkownika przed systemową; wzorce się sumują (wygrywa waga).
        foreach (var dir in DataDirs().Select(d => Path.Combine(d, "mime")).Distinct())
        {
            try
            {
                if (File.Exists(Path.Combine(dir, "globs2"))) globs.AddRange(ParseGlobs2(File.ReadLines(Path.Combine(dir, "globs2"))));
                if (File.Exists(Path.Combine(dir, "subclasses")))
                    foreach (var (k, v) in ParsePairs(File.ReadLines(Path.Combine(dir, "subclasses")))) sub.TryAdd(k, v);
                if (File.Exists(Path.Combine(dir, "aliases")))
                    foreach (var (k, v) in ParsePairs(File.ReadLines(Path.Combine(dir, "aliases")))) aliases.TryAdd(k, v);
            }
            catch { }
        }
        return new MimeDb(globs, sub, aliases);
    }

    /// <summary>Typ z samej nazwy pliku według bazy systemu (null - nazwa nic nie mówi).</summary>
    public static string? TypeFromName(string fileName) => TypeFromName(fileName, Db.Globs);

    /// <summary>Typ pliku: folder, z nazwy, a gdy nazwa nic nie mówi - text/plain dla tekstu, inaczej octet-stream.</summary>
    public static string TypeOf(string path)
    {
        if (Directory.Exists(path)) return "inode/directory";
        if (PathUtil.IsSpecialFile(path)) return "application/octet-stream"; // potok: zaglądanie do środka zawiesza okno
        return TypeFromName(Path.GetFileName(path), Db.Globs)
               ?? (DesktopApps.LooksLikeText(path) ? "text/plain" : "application/octet-stream");
    }

    // ------------------------------------------------------------------ programy dla typu

    /// <summary>
    /// Programy dla typu w kolejności „Otwórz za pomocą”: domyślny, dodane powiązania, programy deklarujące typ (po
    /// nazwie); potem to samo dla typów nadrzędnych. Usunięte powiązania pominięte. <c>Default</c> - program
    /// z [Default Applications] (typu albo nadrzędnego), który jest zainstalowany; null - brak.
    /// </summary>
    public static (List<DesktopApp> Apps, DesktopApp? Default) AppsFor(string mime, IReadOnlyList<DesktopApp> apps,
        IReadOnlyList<MimeAppsList> lists, IReadOnlyDictionary<string, List<string>> subclasses,
        IReadOnlyDictionary<string, List<string>>? aliases = null)
    {
        var byId = new Dictionary<string, DesktopApp>(StringComparer.Ordinal);
        foreach (var a in apps) byId.TryAdd(a.Id, a);
        if (aliases != null && aliases.TryGetValue(mime, out var canonical) && canonical.Count > 0) mime = canonical[0];

        var result = new List<DesktopApp>();
        DesktopApp? def = null;
        foreach (var type in WithParents(mime.ToLowerInvariant(), subclasses))
        {
            var key = type.ToLowerInvariant();
            var removed = lists.SelectMany(l => l.Removed.TryGetValue(key, out var r) ? r : []).ToHashSet();
            void Take(DesktopApp a)
            {
                if (!removed.Contains(a.Id) && !result.Contains(a)) result.Add(a);
            }
            foreach (var l in lists)
                if (l.Default.TryGetValue(key, out var ids))
                    foreach (var id in ids)
                        if (byId.TryGetValue(id, out var a) && !removed.Contains(id))
                        {
                            def ??= a;
                            if (!result.Contains(a)) result.Insert(def == a ? 0 : result.Count, a);
                        }
            foreach (var l in lists)
                if (l.Added.TryGetValue(key, out var ids))
                    foreach (var id in ids)
                        if (byId.TryGetValue(id, out var a)) Take(a);
            foreach (var a in apps.Where(a => a.MimeTypes.Contains(type, StringComparer.OrdinalIgnoreCase))
                                  .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase))
                Take(a);
        }
        return (result, def);
    }

    /// <summary><see cref="AppsFor(string, IReadOnlyList{DesktopApp}, IReadOnlyList{MimeAppsList}, IReadOnlyDictionary{string, List{string}}, IReadOnlyDictionary{string, List{string}}?)"/> dla tego systemu.</summary>
    public static (List<DesktopApp> Apps, DesktopApp? Default) AppsFor(string mime, IReadOnlyList<DesktopApp> apps) =>
        AppsFor(mime, apps, LoadLists(SystemMimeAppsFiles()), Db.Subclasses, Db.Aliases);
}
