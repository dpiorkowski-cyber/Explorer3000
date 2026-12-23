using System.Text.Json;
using System.Text.Json.Serialization;

namespace Explorer3000.Models;

/// <summary>
/// Własny motyw kolorów użytkownika (⚙ → Ustawienia programu → „Zmień kolory…”). Tylko kolory zmienione względem domyślnych,
/// osobno dla ciemnego i jasnego wyglądu: nazwa z <see cref="Services.ThemeSlot"/> → „#AARRGGBB” albo „#RRGGBB”.
/// Nazwy z nowszej wersji programu zostają w pliku bez zmian.
/// </summary>
public sealed class ColorTheme
{
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }

    public string Id { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary>Gotowy motyw, z którego powstał ten własny: strzałka przy kolorze wraca do jego wartości. Pusty = domyślny.</summary>
    public string BasedOn { get; set; } = "";
    public Dictionary<string, string> Dark { get; set; } = new();
    public Dictionary<string, string> Light { get; set; } = new();

    public Dictionary<string, string> Colors(bool dark) => dark ? Dark : Light;

    /// <summary>Zapis prawdziwy tylko dla własnych; gotowe motywy mają stałe identyfikatory z <see cref="Services.BuiltInThemes"/>.</summary>
    public static string NewId() => "wlasny-" + Guid.NewGuid().ToString("N");

    public ColorTheme Copy() => new()
    {
        Extra = Extra == null ? null : new(Extra), Id = Id, Name = Name, BasedOn = BasedOn, Dark = new(Dark), Light = new(Light),
    };
}
