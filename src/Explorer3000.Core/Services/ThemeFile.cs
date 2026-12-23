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
/// Nazwy kolorów: <see cref="ThemeSlot"/>, wartości „#RRGGBB” albo „#AARRGGBB”, każdy można pominąć. Motyw może mieć obrazek
/// w tle okna, w całości w tym samym pliku (wersja 2.0.0 go pomija):
/// <code>"Background": { "Layout": "Window" albo "Tiles", "Dim": 60, "Picture": "plik PNG, JPEG, WebP, GIF albo BMP w base64" }</code>
/// Plik może być od kogoś obcego, więc odczyt bierze z niego tylko to, co wyżej, a uszkodzony odrzuca w całości.
/// </summary>
public static class ThemeFile
{
    public const string Extension = ".e3ktheme";
    const string FormatId = "explorer3000-theme";
    const int Version = 1, MaxBytes = BackgroundPicture.MaxFileInTheme / 3 * 4 + 256 * 1024, MaxName = 80;
    const string Tiles = "Tiles", Whole = "Window";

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
        if (theme.Picture is { } picture)
            file["Background"] = new JsonObject { ["Layout"] = picture.Tiled ? Tiles : Whole, ["Dim"] = picture.Dim, ["Picture"] = Convert.ToBase64String(picture.Data) };
        return Encoding.UTF8.GetBytes(file.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) }) + "\n");
    }

    /// <summary>Nazwa pliku proponowana przy eksporcie: nazwa motywu bez znaków, których nie przyjmie żaden z systemów.</summary>
    public static string FileName(ColorTheme theme)
    {
        var name = new string(ThemeColors.NameOf(theme).Select(c => char.IsControl(c) || "\\/:*?\"<>|".Contains(c) ? '-' : c).ToArray()).Trim(' ', '.');
        return (name.Length > 0 ? name : "explorer3000") + Extension;
    }

    /// <summary>
    /// Motyw do eksportu razem z tym, co widać w tle okna: z własnym obrazkiem użytkownika albo z przyciemnieniem, które ustawił
    /// przy obrazku z motywu. Obrazka, którego nie da się dołączyć, dotyczy <see cref="InvalidDataException"/>.
    /// </summary>
    public static ColorTheme WithBackground(ColorTheme theme, WindowBackground background)
    {
        var copy = theme.Copy();
        if (background.IsOwn)
        {
            using var file = new FileStream(background.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (file.Length > BackgroundPicture.MaxFileInTheme)
                throw NotTheme(L.T($"Obrazek jest za duży, żeby dołączyć go do motywu. Limit to {BackgroundPicture.MaxFileInTheme / 1024 / 1024} MB."));
            var data = new byte[file.Length];
            file.ReadExactly(data);
            if (!BackgroundPicture.IsPicture(data)) throw NotTheme(L.T("Tego obrazka nie da się dołączyć do motywu."));
            copy.Picture = new ThemePicture(data, background.Tiled, background.Dim);
        }
        // Obrazek z gotowego motywu wystarczy wskazać (BasedOn), chyba że ma inne przyciemnienie.
        else if (background.Picture is { } picture && picture.Dim != background.Dim) copy.Picture = picture with { Dim = background.Dim };
        return copy;
    }

    /// <summary>Motyw z pliku, jeszcze bez miejsca w ustawieniach. Plik, z którego nie da się go odczytać = <see cref="InvalidDataException"/>.</summary>
    /// <param name="stored">Plik z katalogu motywów: może nie mieć żadnego koloru, gdy użytkownik zapisał domyślne pod swoją nazwą.</param>
    public static ColorTheme Read(string path, bool stored = false)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var data = new byte[Math.Min(file.Length, MaxBytes) + 1];
        int length = file.ReadAtLeast(data, data.Length, throwOnEndOfStream: false);
        if (length == data.Length) throw NotTheme(L.T("Plik jest za duży na motyw kolorów."));
        return Import(data.AsMemory(0, length), stored);
    }

    public static ColorTheme Import(ReadOnlyMemory<byte> data, bool stored = false)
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
                Picture = Picture(root),
            };
            if (theme.Dark.Count + theme.Light.Count == 0 && theme.Picture == null && !stored) throw NotTheme(L.T("W pliku nie ma żadnego koloru."));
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

    static ThemePicture? Picture(JsonElement root)
    {
        if (!root.TryGetProperty("Background", out var part) || part.ValueKind != JsonValueKind.Object || Text(part, "Picture") is not { Length: > 0 } text) return null;
        if (text.Length > (BackgroundPicture.MaxFileInTheme + 2L) / 3 * 4) throw NotTheme(L.T("Obrazek w pliku motywu jest za duży."));
        var data = new byte[text.Length / 4 * 3 + 3];
        if (!Convert.TryFromBase64String(text, data, out int length) || !BackgroundPicture.IsPicture(data.AsSpan(0, length)))
            throw NotTheme(L.T("Obrazek w pliku motywu jest uszkodzony."));
        int dim = part.TryGetProperty("Dim", out var d) && d.ValueKind == JsonValueKind.Number && d.TryGetInt32(out int value) ? value : BackgroundPicture.DefaultDim;
        return new ThemePicture(data[..length], Text(part, "Layout") == Tiles, Math.Clamp(dim, 0, BackgroundPicture.MaxDim));
    }

    /// <summary>Nazwa jest tylko do pokazania: w jednej linii, bez znaków sterujących i odwracających kierunek pisma.</summary>
    static string CleanName(string name)
    {
        var clean = new string(name.Where(c => !char.IsControl(c) && char.GetUnicodeCategory(c) is not (System.Globalization.UnicodeCategory.Format
            or System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator)).ToArray()).Trim();
        return clean.Length <= MaxName ? clean : clean[..MaxName].TrimEnd();
    }
}
