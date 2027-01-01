using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Explorer3000.Services;

/// <summary>Co zrobić z plikami. Wartości są w zapisanym planie: nowe dopisuj na końcu.</summary>
public enum TidyAction { Keep, Move, Delete }

/// <param name="Target">Folder docelowy przy <see cref="TidyAction.Move"/>; ścieżki pod nim zostają takie jak w porządkowanym folderze.</param>
public sealed record TidyDecision(TidyAction Action, string? Target = null);

/// <summary>Ile plików i danych czeka na każdą z czynności.</summary>
public readonly record struct TidyTotals(int Keep, int Move, long MoveSize, int Delete, long DeleteSize)
{
    public int Work => Move + Delete;
}

/// <summary>
/// Decyzje z okna Porządków. Decyzja o folderze dotyczy wszystkiego, co jest pod nim w tej samej grupie, chyba że głębiej
/// zapadła inna. Zapisują się po każdej zmianie, więc przerwane porządki można skończyć innego dnia.
/// </summary>
public sealed class TidyDecisions
{
    sealed record Entry(TidyDecision Decision, int Files, long Size);

    const int SavedVersion = 2;

    /// <summary>Zapisany plan. Klucz folderu kończy się separatorem.</summary>
    sealed record Saved(int Version, string Source, IReadOnlyList<string> Places, IReadOnlyList<string> Lists, List<SavedDecision> Decisions);
    sealed record SavedDecision(TidyGroup Group, string Key, TidyAction Action, string? Target);

    static readonly JsonSerializerOptions Json = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
        WriteIndented = true,
    };

    readonly TidyIndex _index;
    readonly Dictionary<TidyGroup, Dictionary<string, Entry>> _all = Enum.GetValues<TidyGroup>().ToDictionary(g => g, _ => new Dictionary<string, Entry>(StringComparer.Ordinal));

    TidyDecisions(TidyIndex index) => _index = index;

    /// <summary>Decyzje z poprzedniego razu dla tego samego folderu. Te o plikach, których już nie ma, odpadają.</summary>
    public static TidyDecisions For(TidyIndex index)
    {
        var decisions = new TidyDecisions(index);
        if (Read(index.Request.Source) is { } saved)
            foreach (var d in saved.Decisions)
                foreach (var group in GroupsNow(saved.Version, d.Group))
                    if (decisions.Resolve(group, d.Key) is { } found)
                        decisions._all[group][d.Key] = new Entry(new TidyDecision(d.Action, d.Target), found.Files, found.Size);
        return decisions;
    }

    /// <summary>Plany sprzed podziału grup (wersja 1): decyzja o kopiach dotyczyła obu ich rodzajów, a o zdjęciach i filmach także starych filmów.</summary>
    static TidyGroup[] GroupsNow(int version, TidyGroup group) => (version, group) switch
    {
        (< SavedVersion, TidyGroup.Same) => [TidyGroup.Same, TidyGroup.SameHere],
        (< SavedVersion, TidyGroup.Media) => [TidyGroup.Media, TidyGroup.OldVideos],
        _ => [group],
    };

    /// <summary>Z czym porównywano ten folder poprzednio.</summary>
    public static TidyRequest? LastRequest(string source) => Read(source) is { } saved ? new TidyRequest(saved.Source, saved.Places, saved.Lists) : null;

    (int Files, long Size)? Resolve(TidyGroup group, string key)
    {
        bool isFolder = key.EndsWith(Path.DirectorySeparatorChar);
        if (_index.Find(isFolder ? key : Path.GetDirectoryName(key) ?? "") is not { } folder) return null;
        if (isFolder) return folder.Count(group) > 0 ? (folder.Count(group), folder.Size(group)) : null;
        var name = Path.GetFileName(key);
        for (int i = 0; i < folder.Groups.Length; i++)
            if (folder.Groups[i] == group && folder.Node.FileList[i].Name == name) return (1, folder.Node.FileList[i].Size);
        return null;
    }

    /// <summary>Null usuwa decyzję z wiersza i ze wszystkiego pod nim.</summary>
    public void Set(TidyRow row, TidyDecision? decision)
    {
        var group = _all[row.Group];
        foreach (var below in group.Keys.Where(k => IsBelow(k, row.Key)).ToList()) group.Remove(below);
        group.Remove(row.Key);
        // Taka sama jak ta z góry nie jest osobną decyzją: zmiana tamtej ma objąć i ten wiersz.
        if (decision != null && Of(row.Group, row.Key) != decision) group[row.Key] = new Entry(decision, row.Files, row.Size);
    }

    static readonly string Everything = Path.DirectorySeparatorChar.ToString();

    static bool IsBelow(string key, string folder) => folder == Everything
        ? key != folder
        : folder.EndsWith(Path.DirectorySeparatorChar) && key.Length > folder.Length && key.StartsWith(folder, StringComparison.Ordinal);

    /// <summary>Decyzja o tym wierszu albo o najbliższym folderze nad nim.</summary>
    public TidyDecision? Of(TidyRow row) => Of(row.Group, row.Key);

    internal TidyDecision? Of(TidyGroup group, string key)
    {
        var entries = _all[group];
        if (entries.Count == 0) return null;
        for (var k = key; k != null; k = Above(k))
            if (entries.TryGetValue(k, out var e)) return e.Decision;
        return null;
    }

    /// <summary>Folder nad kluczem; null nad samym korzeniem.</summary>
    static string? Above(string key)
    {
        if (key == Everything) return null;
        int slash = key.Length < 2 ? -1 : key.LastIndexOf(Path.DirectorySeparatorChar, key.Length - 2);
        return slash < 0 ? Everything : key[..(slash + 1)];
    }

    /// <summary>Pod tym folderem są inne decyzje niż jego własna.</summary>
    public bool IsMixed(TidyRow row) => !row.IsFile && HasBelow(row.Group, row.Key);

    bool HasBelow(TidyGroup group, string key) => _all[group].Keys.Any(k => IsBelow(k, key));

    /// <summary>Foldery, pod którymi są osobne decyzje.</summary>
    internal HashSet<string> Divided(TidyGroup group)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in _all[group].Keys)
            for (var k = Above(key); k != null && found.Add(k); k = Above(k)) { }
        return found;
    }

    /// <param name="only">Tylko ta grupa; null = wszystkie.</param>
    public TidyTotals Totals(TidyGroup? only = null)
    {
        var files = new int[3];
        var sizes = new long[3];
        foreach (var group in only is { } one ? [_all[one]] : _all.Values.AsEnumerable())
            foreach (var (key, e) in group)
            {
                files[(int)e.Decision.Action] += e.Files;
                sizes[(int)e.Decision.Action] += e.Size;
                // Tę część odejmujemy najbliższej decyzji wyżej.
                for (var k = Above(key); k != null; k = Above(k))
                    if (group.TryGetValue(k, out var above))
                    {
                        files[(int)above.Decision.Action] -= e.Files;
                        sizes[(int)above.Decision.Action] -= e.Size;
                        break;
                    }
            }
        return new TidyTotals(files[0], files[1], sizes[1], files[2], sizes[2]);
    }

    /// <summary>Foldery docelowe z tego planu, od najczęstszego.</summary>
    public IReadOnlyList<string> Targets() =>
        _all.Values.SelectMany(g => g.Values).Select(e => e.Decision.Target).OfType<string>().GroupBy(t => t).OrderByDescending(g => g.Count()).Select(g => g.Key).ToList();

    // ------------------------------------------------------------------ zapis

    internal static string PathFor(string source) => Path.Combine(ConfigService.Dir, "porzadki",
        "plan-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(PathUtil.Normalize(source))))[..16] + ".json");

    static Saved? Read(string source)
    {
        try
        {
            var path = PathFor(source);
            return File.Exists(path) && JsonSerializer.Deserialize<Saved>(File.ReadAllText(path), Json) is { Decisions: not null, Places: not null, Lists: not null } saved ? saved : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            ErrorLog.Write(ex, "plan porządków"); // i18n: bez tłumaczenia
            return null;
        }
    }

    /// <summary>Wyjątek przy zapisie idzie do okna: użytkownik ma wiedzieć, że plan nie przetrwa zamknięcia.</summary>
    public void Save() => PrepareSave()();

    /// <summary>Zapis obecnych decyzji do wykonania w tle.</summary>
    public Action PrepareSave()
    {
        var path = PathFor(_index.Request.Source);
        var decisions = _all.SelectMany(g => g.Value.Select(e => new SavedDecision(g.Key, e.Key, e.Value.Decision.Action, e.Value.Decision.Target))).ToList();
        return () =>
        {
            SafeFile.CreateDirectory(Path.GetDirectoryName(path)!);
            SafeFile.Write(path, JsonSerializer.SerializeToUtf8Bytes(new Saved(SavedVersion, _index.Request.Source, _index.Request.Places, _index.Request.Lists, decisions), Json));
        };
    }
}
