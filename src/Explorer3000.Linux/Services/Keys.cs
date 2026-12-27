using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Explorer3000.Services;

namespace Explorer3000.Linux.Services;

/// <summary>Skróty klawiszowe w oknach Avalonii: bieżąca mapa z ustawień, klawisz ze zdarzenia, tekst do menu i dymków.</summary>
static class Keys
{
    static KeyMap? _map;

    /// <summary>Bieżące skróty. Po zmianie ustawień <see cref="Reload"/>.</summary>
    public static KeyMap Map => _map ??= new KeyMap(App.Config.TotalCommanderKeys, App.Config.KeyShortcuts);

    public static event Action? Changed;

    public static void Reload()
    {
        _map = null;
        Changed?.Invoke();
    }

    /// <summary>Program sam wysyła klawisz do kontrolki (Home jako Ctrl+Home) - to nie jest skrót użytkownika.</summary>
    public static bool Suspended { get; set; }

    public static KeyChord? From(KeyEventArgs e) =>
        Suspended || e.KeyModifiers.HasFlag(KeyModifiers.Meta) ? null
            : KeyChord.FromKey(e.Key.ToString(), e.KeyModifiers.HasFlag(KeyModifiers.Control), e.KeyModifiers.HasFlag(KeyModifiers.Shift), e.KeyModifiers.HasFlag(KeyModifiers.Alt));

    public static AppCommand? Find(KeyEventArgs e) => From(e) is { } chord ? Map.Find(chord) : null;

    static readonly Lazy<Dictionary<string, Key>> ByName = new(() =>
    {
        var map = new Dictionary<string, Key>(StringComparer.Ordinal);
        foreach (var name in Enum.GetNames<Key>())
            if (KeyChord.FromKey(name, false, false, false) is { } chord) map.TryAdd(chord.Key, Enum.Parse<Key>(name));
        return map;
    });

    /// <summary>Skrót polecenia do pokazania w menu; null, gdy nie ma żadnego.</summary>
    public static KeyGesture? Gesture(string? commandId)
    {
        if (commandId == null || Map.First(commandId) is not { } chord || !ByName.Value.TryGetValue(chord.Key, out var key)) return null;
        return new KeyGesture(key, (chord.Ctrl ? KeyModifiers.Control : 0) | (chord.Shift ? KeyModifiers.Shift : 0) | (chord.Alt ? KeyModifiers.Alt : 0));
    }

    static readonly AttachedProperty<Func<string>?> TipTextProperty = AvaloniaProperty.RegisterAttached<Control, Func<string>?>("TipText", typeof(Keys));

    /// <summary>Dymek ze skrótem polecenia w nawiasie; po zmianie skrótów odświeża go <see cref="RefreshTips"/>.</summary>
    public static void SetTip(Control control, string text, string commandId) => SetTip(control, () => Map.Tip(text, commandId));

    public static void SetTip(Control control, Func<string> text)
    {
        control.SetValue(TipTextProperty, text);
        ToolTip.SetTip(control, text());
    }

    public static void RefreshTips(Visual root)
    {
        foreach (var control in root.GetSelfAndVisualDescendants().OfType<Control>())
            if (control.GetValue(TipTextProperty) is { } text) ToolTip.SetTip(control, text());
    }
}
