namespace Explorer3000.Services;

/// <summary>
/// Który skrót wykonuje które polecenie: spis (<see cref="AppCommands"/>), zestaw Total Commandera i zmiany użytkownika razem.
/// Jeden skrót ma zawsze jedno polecenie. Pierwszeństwo: skrót dodany przez użytkownika, zestaw Total Commandera, skrót domyślny.
/// </summary>
public sealed class KeyMap
{
    readonly Dictionary<KeyChord, AppCommand> _commands = new();
    readonly Dictionary<string, List<KeyChord>> _keys = new(StringComparer.Ordinal);
    readonly Dictionary<KeyChord, AppCommand> _aliases = new();

    /// <param name="commander">Zestaw „Total Commander”.</param>
    /// <param name="changes">Zmiany użytkownika (<see cref="Models.AppConfig.KeyShortcuts"/>).</param>
    public KeyMap(bool commander, IReadOnlyDictionary<string, List<string>>? changes = null)
    {
        foreach (var c in AppCommands.All)
            foreach (var chord in Changes(changes, c.Id, removed: false))
                _commands.TryAdd(chord, c);
        if (commander)
            foreach (var c in AppCommands.All) Claim(c, c.CommanderKeys);
        foreach (var c in AppCommands.All) Claim(c, c.Keys);
        foreach (var c in AppCommands.All)
        {
            if (Changes(changes, c.Id, removed: true).Any()) continue; // kto wyłącza skrót, nie chce też jego odmian
            foreach (var chord in Chords(c.Also))
                if (!_commands.ContainsKey(chord)) _aliases.TryAdd(chord, c);
        }
        // Kolejność na ekranie: zwykłe, z zestawu, dodane przez użytkownika.
        foreach (var c in AppCommands.All)
            _keys[c.Id] = Chords(c.Keys).Concat(commander ? Chords(c.CommanderKeys) : Array.Empty<KeyChord>())
                .Concat(Changes(changes, c.Id, removed: false)).Distinct()
                .Where(k => _commands.TryGetValue(k, out var owner) && owner == c).ToList();

        void Claim(AppCommand c, string[] keys)
        {
            var off = Changes(changes, c.Id, removed: true).ToHashSet();
            foreach (var chord in Chords(keys))
                if (!off.Contains(chord)) _commands.TryAdd(chord, c);
        }
    }

    internal static IEnumerable<KeyChord> Chords(IEnumerable<string> keys) => keys.Select(KeyChord.Parse).OfType<KeyChord>();

    static IEnumerable<KeyChord> Changes(IReadOnlyDictionary<string, List<string>>? changes, string id, bool removed) =>
        changes?.GetValueOrDefault(id) is { } list
            ? Chords(list.Where(k => k != null && k.StartsWith('-') == removed).Select(k => removed ? k[1..] : k))
            : Array.Empty<KeyChord>();

    /// <summary>Polecenie pod tym skrótem albo null.</summary>
    public AppCommand? Find(KeyChord chord) => _commands.GetValueOrDefault(chord) ?? _aliases.GetValueOrDefault(chord);

    /// <summary>Właściciel skrótu, którego użytkownik widzi (bez odmian z <see cref="AppCommand.Also"/>): do ostrzeżenia o konflikcie.</summary>
    public AppCommand? Owner(KeyChord chord) => _commands.GetValueOrDefault(chord);

    /// <summary>Skróty polecenia, pierwszy jest w menu.</summary>
    public IReadOnlyList<KeyChord> KeysOf(string id) => _keys.GetValueOrDefault(id) ?? (IReadOnlyList<KeyChord>)Array.Empty<KeyChord>();

    public KeyChord? First(string id) => KeysOf(id) is { Count: > 0 } keys ? keys[0] : null;

    /// <summary>Skróty dla użytkownika, np. „F2, Shift+F6”; pusty tekst, gdy nie ma żadnego.</summary>
    public string Text(string id) => string.Join(", ", KeysOf(id).Select(k => k.Label));

    /// <summary>Tekst dymku ze skrótem w nawiasie: „Ulubione (Ctrl+Shift+B)”; bez skrótu sam tekst.</summary>
    public string Tip(string text, string id) => First(id) is { } key ? $"{text} ({key.Label})" : text;
}

/// <summary>Zmiany skrótów w ustawieniach. Zapisuje tylko różnice wobec zestawu domyślnego (<see cref="Models.AppConfig.KeyShortcuts"/>).</summary>
public static class KeyChanges
{
    /// <summary>Przypisuje skrót poleceniu. Dotychczasowy właściciel go traci, a gdy ten skrót zniknie z polecenia, odzyskuje.</summary>
    public static void Add(Dictionary<string, List<string>> changes, bool commander, string id, KeyChord chord)
    {
        foreach (var other in changes.Keys.ToList()) Drop(changes, other, chord, removed: false);
        Drop(changes, id, chord, removed: true); // wyłączony wcześniej domyślny wraca
        if (new KeyMap(commander, changes).Owner(chord)?.Id != id) List(changes, id).Add(chord.ToString());
    }

    /// <summary>Odbiera poleceniu skrót: dodany znika z ustawień, domyślny zapisuje się jako wyłączony.</summary>
    public static void Remove(Dictionary<string, List<string>> changes, bool commander, string id, KeyChord chord)
    {
        Drop(changes, id, chord, removed: false);
        if (new KeyMap(commander, changes).Owner(chord)?.Id == id) List(changes, id).Add("-" + chord);
    }

    /// <summary>Przywraca skróty jednego polecenia. Skrót, który ma teraz ktoś inny z wyboru użytkownika, zostaje u niego.</summary>
    public static void Reset(Dictionary<string, List<string>> changes, string id) => changes.Remove(id);

    public static bool Changed(IReadOnlyDictionary<string, List<string>> changes, string id) => changes.GetValueOrDefault(id) is { Count: > 0 };

    static List<string> List(Dictionary<string, List<string>> changes, string id)
    {
        if (changes.TryGetValue(id, out var list)) return list;
        return changes[id] = new List<string>();
    }

    static void Drop(Dictionary<string, List<string>> changes, string id, KeyChord chord, bool removed)
    {
        if (!changes.TryGetValue(id, out var list)) return;
        list.RemoveAll(k => k.StartsWith('-') == removed && KeyChord.Parse(removed ? k[1..] : k) == chord);
        if (list.Count == 0) changes.Remove(id);
    }
}
