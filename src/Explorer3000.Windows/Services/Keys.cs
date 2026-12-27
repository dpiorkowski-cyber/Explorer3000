using System.Windows.Input;

namespace Explorer3000.Services;

/// <summary>Skróty klawiszowe w oknach WPF: bieżąca mapa z ustawień, klawisz ze zdarzenia, tekst do menu i dymków.</summary>
static class Keys
{
    static KeyMap? _map;

    /// <summary>Polecenia ze spisu, których program dla Windows nie ma: nie ma ich w palecie ani w oknie skrótów, a ich klawisze są wolne.</summary>
    static readonly HashSet<string> Missing = new(StringComparer.Ordinal)
    {
        Cmd.Labels, Cmd.Restore, Cmd.EmptyTrash, Cmd.NewTextFile, Cmd.RepairPermissions,
    };

    public static bool Available(string id) => !Missing.Contains(id);

    /// <summary>Bieżące skróty. Po zmianie ustawień <see cref="Reload"/>.</summary>
    public static KeyMap Map => _map ??= new KeyMap(App.Config?.TotalCommanderKeys == true, App.Config?.KeyShortcuts);

    public static event Action? Changed;

    public static void Reload()
    {
        _map = null;
        Changed?.Invoke();
    }

    public static KeyChord? From(KeyEventArgs e)
    {
        var mods = Keyboard.Modifiers;
        if ((mods & ModifierKeys.Windows) != 0) return null;
        // Z Altem klawisz przychodzi jako Key.System, w czasie pisania przez edytor metody wprowadzania jako ImeProcessed.
        var key = e.Key == Key.System ? e.SystemKey : e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;
        return KeyChord.FromKey(key.ToString(), (mods & ModifierKeys.Control) != 0, (mods & ModifierKeys.Shift) != 0, (mods & ModifierKeys.Alt) != 0);
    }

    public static AppCommand? Find(KeyChord chord) => Map.Find(chord) is { } command && Available(command.Id) ? command : null;

    public static AppCommand? Find(KeyEventArgs e) => From(e) is { } chord ? Find(chord) : null;

    /// <summary>Skrót do pokazania w menu, pusty tekst, gdy polecenie go nie ma.</summary>
    public static string Label(string commandId) => Map.First(commandId)?.Label ?? "";
}
