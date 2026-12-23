using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Explorer3000.Services;

/// <summary>
/// Plik <c>style.css</c> w folderze ustawień: kolory nakładane na wybrany motyw. Pisze go użytkownik albo program, który
/// dobiera kolory całego systemu (matugen, pywal). Z CSS działają tylko zmienne z kolorami:
/// <code>:root { --accent: #12907F; }   :root.dark { --window: #202020; }   :root.light { … }</code>
/// Nazwa zmiennej to kolor z <see cref="ThemeSlot"/> (<c>TextMuted</c> → <c>--text-muted</c>). Inne reguły i nieznane nazwy
/// są pomijane, a zmienna ze złym kolorem zostawia kolor motywu, więc zły plik niczego nie ukryje ani nie zepsuje.
/// </summary>
public sealed partial class UserStyle
{
    public const string FileName = "style.css";
    internal const int MaxBytes = 256 * 1024;

    public static readonly UserStyle None = new();

    readonly Dictionary<ThemeSlot, Argb> _dark = new(), _light = new();
    readonly List<string> _skipped = new();

    public IReadOnlyDictionary<ThemeSlot, Argb> Colors(bool dark) => dark ? _dark : _light;

    /// <summary>Ile kolorów podmienia plik (ten sam w ciemnym i jasnym liczy się raz).</summary>
    public int Count => _dark.Keys.Union(_light.Keys).Count();

    /// <summary>Znane zmienne, których wartości nie da się odczytać jako koloru.</summary>
    public IReadOnlyList<string> Skipped => _skipped;

    static readonly Dictionary<string, ThemeSlot> Slots = Enum.GetValues<ThemeSlot>().ToDictionary(Variable);

    /// <summary>TextMuted → „--text-muted”.</summary>
    public static string Variable(ThemeSlot slot) => "--" + WordStart().Replace(slot.ToString(), "-$0").ToLowerInvariant();

    [GeneratedRegex("(?<!^)[A-Z]")] private static partial Regex WordStart();

    // ---------------------------------------------------------------- odczyt

    public static UserStyle Parse(string css)
    {
        var both = new Dictionary<string, string>();
        var dark = new Dictionary<string, string>();
        var light = new Dictionary<string, string>();
        Blocks(WithoutComments(css), look: null, depth: 0, (look, name, value) => (look == null ? both : look == true ? dark : light)[name] = value);

        var style = new UserStyle();
        foreach (var isDark in new[] { true, false })
        {
            // Jak w CSS: reguła dla jednego wyglądu ma pierwszeństwo przed wspólną, także gdy stoi wcześniej.
            var all = new Dictionary<string, string>(both);
            foreach (var (name, value) in isDark ? dark : light) all[name] = value;
            foreach (var (name, slot) in Slots)
            {
                if (!all.TryGetValue(name, out var value)) continue;
                if (Color(value, all, 0) is { } color) (isDark ? style._dark : style._light)[slot] = color;
                else if (!style._skipped.Contains(name)) style._skipped.Add(name);
            }
        }
        return style;
    }

    static string WithoutComments(string css)
    {
        var text = new StringBuilder(css.Length);
        for (int i = 0; i < css.Length;)
        {
            int start = css.IndexOf("/*", i, StringComparison.Ordinal);
            if (start < 0) { text.Append(css, i, css.Length - i); break; }
            text.Append(css, i, start - i).Append(' ');
            int end = css.IndexOf("*/", start + 2, StringComparison.Ordinal);
            if (end < 0) break; // niedomknięty komentarz sięga końca pliku
            i = end + 2;
        }
        return text.ToString();
    }

    /// <param name="look">Wygląd, którego dotyczy ten fragment: true = ciemny, false = jasny, null = oba.</param>
    static void Blocks(string css, bool? look, int depth, Action<bool?, string, string> found)
    {
        for (int i = 0; ;)
        {
            int open = css.IndexOf('{', i);
            if (open < 0) return;
            int close = open + 1;
            for (int level = 1; close < css.Length; close++)
            {
                if (css[close] == '{') level++;
                else if (css[close] == '}' && --level == 0) break;
            }
            // Przed selektorem mogą stać instrukcje bez bloku, np. @import "…";
            var selector = css[i..open];
            selector = selector[(selector.LastIndexOf(';') + 1)..].Trim().ToLowerInvariant();
            var body = css[(open + 1)..Math.Min(close, css.Length)];
            if (selector.StartsWith("@media"))
            {
                var scheme = ColorScheme().Match(selector);
                if (scheme.Success && depth == 0) Blocks(body, scheme.Groups[1].Value == "dark", depth + 1, found);
            }
            else
                foreach (var one in selector.Split(',', StringSplitOptions.TrimEntries))
                    if (Look(one) is (true, var own))
                        foreach (var declaration in body.Split(';'))
                            if (declaration.IndexOf(':') is > 0 and var colon && declaration[..colon].Trim() is { Length: > 2 } name && name.StartsWith("--"))
                                found(own ?? look, name, declaration[(colon + 1)..].Trim());
            i = Math.Min(close + 1, css.Length);
        }
    }

    static (bool Known, bool? Dark) Look(string selector) => selector switch
    {
        ":root" => (true, null),
        ":root.dark" or ".dark" => (true, true),
        ":root.light" or ".light" => (true, false),
        _ => (false, null),
    };

    [GeneratedRegex(@"^@media\s*\(\s*prefers-color-scheme\s*:\s*(dark|light)\s*\)$")] private static partial Regex ColorScheme();
    [GeneratedRegex(@"^var\(\s*(--[^\s,()]+)\s*(?:,(.*))?\)$", RegexOptions.Singleline)] private static partial Regex Var();
    [GeneratedRegex(@"^rgba?\(([^()]*)\)$")] private static partial Regex Rgb();

    static Argb? Color(string value, Dictionary<string, string> all, int depth)
    {
        if (depth > 8) return null; // zmienne wskazujące na siebie nawzajem
        if (value.EndsWith("!important", StringComparison.OrdinalIgnoreCase)) value = value[..^"!important".Length].TrimEnd();
        if (Var().Match(value) is { Success: true } v)
            return (all.TryGetValue(v.Groups[1].Value, out var target) ? Color(target, all, depth + 1) : null)
                ?? (v.Groups[2].Success ? Color(v.Groups[2].Value.Trim(), all, depth + 1) : null);
        value = value.ToLowerInvariant();
        if (value is "transparent") return new Argb(0, 0, 0, 0);
        if (value is "white") return Argb.White;
        if (value is "black") return Argb.Black;
        return value.StartsWith('#') ? Hex(value[1..]) : Rgb().Match(value) is { Success: true } m ? RgbValue(m.Groups[1].Value) : null;
    }

    /// <summary>W CSS przezroczystość stoi na końcu (#RRGGBBAA), inaczej niż w plikach motywów programu.</summary>
    static Argb? Hex(string hex)
    {
        if (hex.Length is 3 or 4) hex = string.Concat(hex.Select(c => new string(c, 2)));
        if (hex.Length is not (6 or 8) || !hex.All(char.IsAsciiHexDigit)) return null;
        byte At(int i) => byte.Parse(hex.AsSpan(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return new Argb(hex.Length == 8 ? At(6) : (byte)255, At(0), At(2), At(4));
    }

    static Argb? RgbValue(string text)
    {
        var parts = text.Split(new[] { ',', ' ', '/', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is not (3 or 4)) return null;
        var bytes = new byte[4];
        bytes[3] = 255;
        for (int i = 0; i < parts.Length; i++)
        {
            bool percent = parts[i].EndsWith('%');
            if (!double.TryParse(percent ? parts[i][..^1] : parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out double n) || !double.IsFinite(n)) return null;
            bytes[i] = (byte)Math.Round(Math.Clamp(percent ? n * 255 / 100 : i == 3 ? n * 255 : n, 0, 255));
        }
        return new Argb(bytes[3], bytes[0], bytes[1], bytes[2]);
    }

    // ---------------------------------------------------------------- wzór pliku

    static string Css(Argb c) => c.A == 255 ? $"#{c.R:X2}{c.G:X2}{c.B:X2}" : $"#{c.R:X2}{c.G:X2}{c.B:X2}{c.A:X2}";

    /// <summary>
    /// Przykładowy plik: wszystkie nazwy z opisem i kolorami podanego motywu, wyłączone komentarzem (świeżo utworzony
    /// plik niczego nie zmienia), i szablony dla matugen i pywal.
    /// </summary>
    public static string Example(Models.ColorTheme? theme)
    {
        var css = new StringBuilder();
        css.Append("/*\n");
        foreach (var line in new[]
                 {
                     L.T("Kolory z tego pliku zastępują w Explorer3000 kolory wybranego motywu. Działają od razu po zapisaniu pliku."),
                     L.T("Żeby zmienić kolor, usuń znaki komentarza wokół jego linii i wpisz swój: #RRGGBB, #RRGGBBAA albo rgb(…)."),
                     L.T("Kolory pominięte zostają z motywu. Usunięcie pliku przywraca motyw."),
                     L.T(":root działa zawsze, :root.dark tylko w ciemnym wyglądzie, :root.light tylko w jasnym."),
                 })
            css.Append("  ").Append(line).Append('\n');
        css.Append("*/\n");
        foreach (var dark in new[] { true, false })
        {
            var palette = ThemeColors.Palette(theme, dark);
            css.Append(dark ? "\n:root.dark {\n" : "\n:root.light {\n");
            foreach (var (title, slots) in ThemeColors.Groups())
            {
                css.Append("  /* ").Append(title).Append(" */\n");
                foreach (var slot in slots)
                    css.Append("  /* ").Append($"{Variable(slot)}: {Css(palette[slot])};".PadRight(34)).Append(" */  /* ").Append(ThemeColors.Label(slot)).Append(" */\n");
            }
            css.Append("}\n");
        }
        css.Append("\n/*\n  ").Append(L.T("Szablon dla programu matugen (kolory z tapety). W ~/.config/matugen/config.toml:")).Append("\n\n");
        css.Append("  [templates.explorer3000]\n  input_path = '~/.config/matugen/templates/explorer3000.css'\n");
        css.Append("  output_path = '").Append(OperatingSystem.IsWindows() ? "~/AppData/Roaming/Explorer3000/style.css" : "~/.config/Explorer3000/style.css").Append("'\n\n  ");
        css.Append(L.T("W pliku explorer3000.css:")).Append("\n\n");
        foreach (var look in new[] { "dark", "light" })
        {
            css.Append("  :root.").Append(look).Append(" {\n");
            foreach (var (slot, name) in Matugen) css.Append("    ").Append(Variable(slot)).Append(": {{colors.").Append(name).Append('.').Append(look).Append(".hex}};\n");
            css.Append("  }\n");
        }
        css.Append("\n  ").Append(L.T("Szablon dla programu pywal: plik ~/.config/wal/templates/explorer3000.css, a style.css jako dowiązanie do ~/.cache/wal/explorer3000.css.")).Append("\n\n  :root {{\n");
        foreach (var (slot, name) in Pywal) css.Append("    ").Append(Variable(slot)).Append(": {").Append(name).Append("};\n");
        css.Append("  }}\n*/\n");
        return css.ToString();
    }

    static readonly (ThemeSlot, string)[] Matugen =
    {
        (ThemeSlot.Window, "surface"), (ThemeSlot.Card, "surface_container"), (ThemeSlot.Menu, "surface_container_high"), (ThemeSlot.Stroke, "outline_variant"),
        (ThemeSlot.Text, "on_surface"), (ThemeSlot.TextMuted, "on_surface_variant"), (ThemeSlot.Accent, "primary"), (ThemeSlot.OnAccent, "on_primary"),
        (ThemeSlot.Selection, "secondary_container"), (ThemeSlot.Folder, "tertiary"), (ThemeSlot.File, "outline"), (ThemeSlot.Error, "error"),
    };

    static readonly (ThemeSlot, string)[] Pywal =
    {
        (ThemeSlot.Window, "background"), (ThemeSlot.Text, "foreground"), (ThemeSlot.Accent, "color4"), (ThemeSlot.Folder, "color3"), (ThemeSlot.Error, "color1"),
    };
}
