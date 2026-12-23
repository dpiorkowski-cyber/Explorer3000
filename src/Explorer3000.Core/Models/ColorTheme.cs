using System.Text.Json;
using System.Text.Json.Serialization;

namespace Explorer3000.Models;

/// <summary>
/// Motyw kolorów: gotowy (<see cref="Services.BuiltInThemes"/>) albo własny, z katalogu motywów (<see cref="Services.ThemeStore"/>).
/// Tylko kolory zmienione względem domyślnych, osobno dla ciemnego i jasnego wyglądu:
/// nazwa z <see cref="Services.ThemeSlot"/> → „#AARRGGBB” albo „#RRGGBB”.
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

    /// <summary>Obrazek w tle okna z tego motywu; null = taki jak w motywie, z którego powstał (<see cref="Services.BuiltInThemes.PictureOf"/>).</summary>
    [JsonIgnore] public ThemePicture? Picture { get; set; }

    public Dictionary<string, string> Colors(bool dark) => dark ? Dark : Light;

    /// <summary>Zapis prawdziwy tylko dla własnych; gotowe motywy mają stałe identyfikatory z <see cref="Services.BuiltInThemes"/>.</summary>
    public static string NewId() => "wlasny-" + Guid.NewGuid().ToString("N");

    public ColorTheme Copy() => new()
    {
        Extra = Extra == null ? null : new(Extra), Id = Id, Name = Name, BasedOn = BasedOn, Dark = new(Dark), Light = new(Light), Picture = Picture,
    };

    /// <summary>Ta sama nazwa, kolory i obrazek (identyfikator się nie liczy).</summary>
    public bool SameAs(ColorTheme other)
    {
        static bool Same(Dictionary<string, string> a, Dictionary<string, string> b) => a.Count == b.Count && a.All(c => b.GetValueOrDefault(c.Key) == c.Value);
        return Name == other.Name && BasedOn == other.BasedOn && Same(Dark, other.Dark) && Same(Light, other.Light)
            && (Picture == null ? other.Picture == null : other.Picture != null && Picture.SameAs(other.Picture));
    }
}

/// <summary>Obrazek w tle okna, który należy do motywu. <paramref name="Data"/> to plik obrazka, <paramref name="Dim"/> przyciemnienie w procentach.</summary>
public sealed record ThemePicture(byte[] Data, bool Tiled, int Dim)
{
    public bool SameAs(ThemePicture other) => Tiled == other.Tiled && Dim == other.Dim && (ReferenceEquals(Data, other.Data) || Data.AsSpan().SequenceEqual(other.Data));
}
