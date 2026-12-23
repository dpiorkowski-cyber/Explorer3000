using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Unicode;
using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>
/// Motyw kolorów w osobnym pliku (*.e3ktheme): do przeniesienia na inny komputer albo wysłania komuś. To zwykły JSON,
/// można go poprawić w edytorze albo wygenerować innym programem:
/// <code>{ "Format": "explorer3000-theme", "Version": 1, "Name": "…", "BasedOn": "", "Dark": { "Window": "#13251B" }, "Light": { … } }</code>
/// Nazwy kolorów: <see cref="ThemeSlot"/>, wartości „#RRGGBB” albo „#AARRGGBB”, każdy można pominąć. Plik może być od
/// kogoś obcego, więc odczyt bierze z niego tylko nazwę i kolory, resztę pomija, a uszkodzony odrzuca w całości.
/// </summary>
public static class ThemeFile
{
    public const string Extension = ".e3ktheme";
    const string FormatId = "explorer3000-theme";
    const int Version = 1, MaxBytes = 256 * 1024, MaxName = 80;

    public static byte[] Export(ColorTheme theme)
    {
        static JsonObject Colors(ColorTheme theme, bool dark)
        {
            var colors = new JsonObject();
            foreach (var slot in Enum.GetValues<ThemeSlot>())
                if (theme.Colors(dark).TryGetValue(slot.ToString(), out var text) && Argb.TryParse(text, out var color))
                    colors[slot.ToString()] = color.ToString();
            return colors;
        }
        var file = new JsonObject
        {
            ["Format"] = FormatId,
            ["Version"] = Version,
            ["Name"] = ThemeColors.NameOf(theme),
            ["BasedOn"] = ThemeColors.IsBuiltIn(theme.Id) ? theme.Id : theme.BasedOn,
            ["Dark"] = Colors(theme, dark: true),
            ["Light"] = Colors(theme, dark: false),
        };
        return Encoding.UTF8.GetBytes(file.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) }) + "\n");
    }

    /// <summary>Nazwa pliku proponowana przy eksporcie: nazwa motywu bez znaków, których nie przyjmie żaden z systemów.</summary>
    public static string FileName(ColorTheme theme)
    {
        var name = new string(ThemeColors.NameOf(theme).Select(c => char.IsControl(c) || "\\/:*?\"<>|".Contains(c) ? '-' : c).ToArray()).Trim(' ', '.');
        return (name.Length > 0 ? name : "explorer3000") + Extension;
    }

    /// <summary>Motyw z pliku, jeszcze bez miejsca w ustawieniach. Plik, z którego nie da się go odczytać = <see cref="InvalidDataException"/>.</summary>
    public static ColorTheme Read(string path)
    {
        using var file = File.OpenRead(path);
        var data = new byte[MaxBytes + 1];
        int length = file.ReadAtLeast(data, data.Length, throwOnEndOfStream: false);
        if (length > MaxBytes) throw NotTheme(L.T("Plik jest za duży na motyw kolorów."));
        return Import(data.AsMemory(0, length));
    }

    public static ColorTheme Import(ReadOnlyMemory<byte> data)
    {
        if (data.Span.StartsWith(Encoding.UTF8.Preamble)) data = data[Encoding.UTF8.Preamble.Length..];
        try
        {
            using var json = JsonDocument.Parse(data, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object || Text(root, "Format") != FormatId) throw NotTheme(L.T("To nie jest plik z motywem kolorów."));
            if (!root.TryGetProperty("Version", out var v) || v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out int version) || version < 1)
                throw NotTheme(L.T("To nie jest plik z motywem kolorów."));
            if (version > Version) throw NotTheme(L.T("Ten plik zapisała nowsza wersja programu."));

            var basis = Text(root, "BasedOn") ?? "";
            var theme = new ColorTheme
            {
                Id = ColorTheme.NewId(),
                Name = CleanName(Text(root, "Name") ?? ""),
                BasedOn = ThemeColors.IsBuiltIn(basis) ? basis : "",
                Dark = Colors(root, "Dark"),
                Light = Colors(root, "Light"),
            };
            if (theme.Dark.Count + theme.Light.Count == 0) throw NotTheme(L.T("W pliku nie ma żadnego koloru."));
            return theme;
        }
        catch (JsonException) { throw NotTheme(L.T("Plik jest uszkodzony albo to nie jest motyw kolorów.")); }
        // Napis w JSON-ie z połówką znaku (samotny surogat): parser go przepuszcza, dopiero odczyt rzuca.
        catch (InvalidOperationException) { throw NotTheme(L.T("Plik jest uszkodzony albo to nie jest motyw kolorów.")); }
    }

    static InvalidDataException NotTheme(string message) => new(message);

    static string? Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>Kolor o nieznanej nazwie (z nowszej wersji) jest pomijany, ale zła wartość znanego koloru odrzuca plik.</summary>
    static Dictionary<string, string> Colors(JsonElement root, string look)
    {
        var colors = new Dictionary<string, string>();
        if (!root.TryGetProperty(look, out var part) || part.ValueKind == JsonValueKind.Null) return colors;
        if (part.ValueKind != JsonValueKind.Object) throw NotTheme(L.T("Plik jest uszkodzony albo to nie jest motyw kolorów."));
        foreach (var slot in Enum.GetValues<ThemeSlot>())
        {
            var name = slot.ToString();
            if (!part.TryGetProperty(name, out var value)) continue;
            if (value.ValueKind != JsonValueKind.String || !Argb.TryParse(value.GetString(), out var color))
                throw NotTheme(L.T($"Zły zapis koloru „{ThemeColors.Label(slot)}” ({name}). Kolor zapisuje się jako #RRGGBB albo #AARRGGBB."));
            colors[name] = color.ToString();
        }
        return colors;
    }

    /// <summary>Nazwa jest tylko do pokazania: w jednej linii, bez znaków sterujących i odwracających kierunek pisma.</summary>
    static string CleanName(string name)
    {
        var clean = new string(name.Where(c => !char.IsControl(c) && char.GetUnicodeCategory(c) is not (System.Globalization.UnicodeCategory.Format
            or System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator)).ToArray()).Trim();
        return clean.Length <= MaxName ? clean : clean[..MaxName].TrimEnd();
    }
}
