using System.Text;

namespace Explorer3000.Services.Portal;

/// <summary>Która metoda <c>org.freedesktop.impl.portal.FileChooser</c> została wywołana.</summary>
public enum ChooserMode
{
    Open,
    Save,
    SaveFiles,
}

/// <summary>Reguła filtra z portalu: 0 = wzorzec glob (np. <c>*.png</c>), 1 = typ MIME (np. <c>image/png</c>, <c>image/*</c>).</summary>
public sealed record FilterRule(uint Kind, string Pattern)
{
    public const uint Glob = 0;
    public const uint Mime = 1;
}

/// <summary>Filtr <c>(sa(us))</c>: nazwa widoczna dla użytkownika i reguły (plik pasuje, gdy pasuje do którejś).</summary>
public sealed record PortalFilter(string Name, IReadOnlyList<FilterRule> Rules)
{
    public bool SameAs(PortalFilter? other) =>
        other != null && other.Name == Name && other.Rules.Count == Rules.Count && Rules.Zip(other.Rules).All(p => p.First == p.Second);

    public override string ToString() => Name;
}

/// <summary>
/// Wybór <c>(ssa(ss)s)</c>: identyfikator, etykieta, opcje (id, etykieta) i wartość początkowa.
/// Bez opcji to pole wyboru, a wartość to <c>"true"</c> / <c>"false"</c>.
/// </summary>
public sealed record PortalChoice(string Id, string Label, IReadOnlyList<(string Id, string Label)> Options, string Initial)
{
    public bool IsCheckBox => Options.Count == 0;
}

/// <summary>
/// Opcje okna wyboru pliku z wywołania portalu po sprawdzeniu. Wejście to wartości D-Bus zamienione na zwykłe
/// typy .NET (<see cref="Parse"/>): bool, uint, string, byte[] (<c>ay</c>), object?[] (tablice i struktury).
/// Wszystko, co ma zły typ, przekracza limity albo nie jest bezwzględną ścieżką, jest pomijane z ostrzeżeniem
/// (<see cref="Warnings"/>) - błędne opcje nie blokują okna, tylko z niego znikają.
/// </summary>
public sealed class FileChooserRequest
{
    public const int MaxText = 256;
    public const int MaxPath = 4096;
    public const int MaxFilters = 64;
    public const int MaxRules = 128;
    public const int MaxChoices = 16;
    public const int MaxChoiceOptions = 64;
    public const int MaxFiles = 1000;

    public ChooserMode Mode { get; init; }
    public string AppId { get; init; } = "";
    public string ParentWindow { get; init; } = "";
    public string Title { get; init; } = "";
    public string? AcceptLabel { get; private set; }
    public bool Modal { get; private set; } = true;
    public bool Multiple { get; private set; }
    public bool Directory { get; private set; }
    public List<PortalFilter> Filters { get; } = new();
    public PortalFilter? CurrentFilter { get; private set; }
    public List<PortalChoice> Choices { get; } = new();
    public string? CurrentName { get; private set; }
    public string? CurrentFolder { get; private set; }
    public string? CurrentFile { get; private set; }
    /// <summary>SaveFiles: nazwy plików do zapisania w wybranym folderze.</summary>
    public List<string> Files { get; } = new();
    public List<string> Warnings { get; } = new();

    /// <summary>XID okna programu z <c>parent_window</c> = <c>x11:&lt;hex&gt;</c>, inaczej null.</summary>
    public ulong? ParentXid => ParseParentXid(ParentWindow);

    public static FileChooserRequest Parse(ChooserMode mode, string appId, string parentWindow, string title, IReadOnlyDictionary<string, object?> options)
    {
        var r = new FileChooserRequest
        {
            Mode = mode,
            AppId = CleanText(appId, MaxText),
            ParentWindow = CleanText(parentWindow, MaxText),
            Title = CleanText(title, MaxText),
        };
        foreach (var (key, value) in options)
        {
            try { r.Apply(key, value); }
            catch (Exception ex) { r.Warnings.Add($"{key}: {ex.Message}"); }
        }

        // current_filter bez listy filtrów działa jako jedyny filtr; spoza listy - dokładamy na początek.
        if (r.CurrentFilter != null && !r.Filters.Any(f => f.SameAs(r.CurrentFilter)))
        {
            if (r.Filters.Count < MaxFilters) r.Filters.Insert(0, r.CurrentFilter);
            else r.CurrentFilter = null;
        }
        if (mode != ChooserMode.Open)
        {
            r.Multiple = false;
            r.Directory = mode == ChooserMode.SaveFiles;
        }
        if (mode == ChooserMode.SaveFiles)
        {
            // Zapis wielu plików nie ma filtrów - wybiera się folder.
            r.Filters.Clear();
            r.CurrentFilter = null;
        }
        // Folder z current_file (zapis), gdy nie podano current_folder.
        if (r.CurrentFile != null)
        {
            r.CurrentFolder ??= PosixPath.Parent(r.CurrentFile);
            r.CurrentName ??= PosixPath.FileName(r.CurrentFile);
        }
        return r;
    }

    void Apply(string key, object? value)
    {
        switch (key)
        {
            case "accept_label":
                AcceptLabel = CleanLabel(Expect<string>(value));
                if (AcceptLabel.Length == 0) AcceptLabel = null;
                break;
            case "modal":
                Modal = Expect<bool>(value);
                break;
            case "multiple":
                Multiple = Expect<bool>(value);
                break;
            case "directory":
                Directory = Expect<bool>(value);
                break;
            case "filters":
                foreach (var f in ExpectArray(value, MaxFilters))
                    Filters.Add(ParseFilter(f));
                break;
            case "current_filter":
                CurrentFilter = ParseFilter(value);
                break;
            case "choices":
                foreach (var c in ExpectArray(value, MaxChoices))
                    Choices.Add(ParseChoice(c));
                break;
            case "current_name":
                {
                    var name = CleanText(Expect<string>(value), MaxText);
                    CurrentName = IsValidFileName(name) ? name : throw new FormatException(L.T("nieprawidłowa nazwa pliku"));
                    break;
                }
            case "current_folder":
                CurrentFolder = DecodePath(value) ?? throw new FormatException(L.T("to nie jest ścieżka bezwzględna"));
                break;
            case "current_file":
                CurrentFile = DecodePath(value) ?? throw new FormatException(L.T("to nie jest ścieżka bezwzględna"));
                break;
            case "files":
                foreach (var f in ExpectArray(value, MaxFiles))
                {
                    var name = DecodeBytes(f as byte[] ?? throw new FormatException("oczekiwano ay"));
                    // Zła nazwa kończy listę: adresy w odpowiedzi mają kolejność z pytania, więc pominięcie jednej przesunęłoby resztę.
                    if (name == null || !IsValidFileName(name)) throw new FormatException(L.T("nieprawidłowa nazwa pliku"));
                    Files.Add(name);
                }
                break;
            default:
                // handle_token i przyszłe opcje: pomijamy po cichu.
                break;
        }
    }

    // ------------------------------------------------------------------ pomocnicze

    static T Expect<T>(object? value) => value is T t ? t : throw new FormatException($"oczekiwano {typeof(T).Name}");

    static object?[] ExpectArray(object? value, int max)
    {
        var arr = value as object?[] ?? throw new FormatException("oczekiwano tablicy");
        if (arr.Length > max) throw new FormatException(L.T($"za dużo elementów ({arr.Length} > {max})"));
        return arr;
    }

    static PortalFilter ParseFilter(object? value)
    {
        var s = value as object?[] ?? throw new FormatException("oczekiwano (sa(us))");
        if (s.Length != 2) throw new FormatException("oczekiwano (sa(us))");
        var name = CleanText(Expect<string>(s[0]), MaxText);
        var rules = new List<FilterRule>();
        foreach (var r in ExpectArray(s[1], MaxRules))
        {
            var rs = r as object?[] ?? throw new FormatException("oczekiwano (us)");
            if (rs.Length != 2) throw new FormatException("oczekiwano (us)");
            uint kind = Expect<uint>(rs[0]);
            var pattern = CleanText(Expect<string>(rs[1]), MaxText);
            if (kind > FilterRule.Mime || pattern.Length == 0) continue;
            rules.Add(new FilterRule(kind, pattern));
        }
        if (name.Length == 0) name = string.Join(", ", rules.Select(r => r.Pattern));
        return new PortalFilter(name, rules);
    }

    static PortalChoice ParseChoice(object? value)
    {
        var s = value as object?[] ?? throw new FormatException("oczekiwano (ssa(ss)s)");
        if (s.Length != 4) throw new FormatException("oczekiwano (ssa(ss)s)");
        var id = CleanText(Expect<string>(s[0]), MaxText);
        var label = CleanLabel(Expect<string>(s[1]));
        var options = new List<(string, string)>();
        foreach (var o in ExpectArray(s[2], MaxChoiceOptions))
        {
            var os = o as object?[] ?? throw new FormatException("oczekiwano (ss)");
            if (os.Length != 2) throw new FormatException("oczekiwano (ss)");
            options.Add((CleanText(Expect<string>(os[0]), MaxText), CleanLabel(Expect<string>(os[1]))));
        }
        var initial = CleanText(Expect<string>(s[3]), MaxText);
        if (id.Length == 0) throw new FormatException("pusty identyfikator wyboru");
        if (options.Count == 0) initial = initial == "true" ? "true" : "false";
        else if (!options.Any(o => o.Item1 == initial)) initial = options[0].Item1;
        return new PortalChoice(id, label, options, initial);
    }

    /// <summary>Bajty <c>ay</c> zakończone NUL (tak przesyła je portal) → napis UTF-8; null, gdy to nie jest poprawny UTF-8.</summary>
    public static string? DecodeBytes(byte[] bytes)
    {
        int len = Array.IndexOf(bytes, (byte)0);
        if (len < 0) len = bytes.Length;
        if (len == 0 || len > MaxPath) return null;
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes, 0, len);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    /// <summary>Ścieżka z <c>ay</c>: tylko bezwzględna, znormalizowana (bez <c>.</c>, <c>..</c>, podwójnych <c>/</c>).</summary>
    static string? DecodePath(object? value)
    {
        var text = DecodeBytes(value as byte[] ?? throw new FormatException("oczekiwano ay"));
        if (text == null || text.Any(char.IsControl)) return null;
        return PosixPath.IsAbsolute(text) ? PosixPath.Normalize(text) : null;
    }

    /// <summary>Nazwa pliku (bez folderu): niepusta, bez <c>/</c> i NUL, nie <c>.</c> / <c>..</c>.</summary>
    public static bool IsValidFileName(string name) =>
        name.Length > 0 && name.Length <= 255 && name != "." && name != ".." && name.IndexOf('/') < 0 && !name.Any(char.IsControl);

    /// <summary>Tekst od programu wołającego: bez znaków sterujących, przycięty.</summary>
    public static string CleanText(string text, int max)
    {
        var sb = new StringBuilder(Math.Min(text.Length, max));
        foreach (var c in text)
        {
            if (sb.Length >= max) break;
            sb.Append(char.IsControl(c) ? ' ' : c);
        }
        return sb.ToString().Trim();
    }

    /// <summary>Etykieta GTK z mnemonikiem: <c>_Otwórz</c> → <c>Otwórz</c>, <c>__</c> → <c>_</c>.</summary>
    public static string CleanLabel(string label)
    {
        var text = CleanText(label, MaxText);
        var sb = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '_')
            {
                if (i + 1 < text.Length && text[i + 1] == '_')
                {
                    sb.Append('_');
                    i++;
                }
                continue;
            }
            sb.Append(text[i]);
        }
        return sb.ToString().Trim();
    }

    public static ulong? ParseParentXid(string parent)
    {
        if (!parent.StartsWith("x11:", StringComparison.Ordinal)) return null;
        var hex = parent[4..];
        if (hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) hex = hex[2..];
        return hex.Length is > 0 and <= 16 && ulong.TryParse(hex, System.Globalization.NumberStyles.AllowHexSpecifier, null, out var xid) && xid != 0
            ? xid
            : null;
    }
}

/// <summary>Ścieżki POSIX liczone tekstowo (działa tak samo w testach na Windows).</summary>
public static class PosixPath
{
    public static bool IsAbsolute(string path) => path.Length > 0 && path[0] == '/';

    /// <summary><c>/a//b/./c/../d/</c> → <c>/a/b/d</c>. Nad korzeń nie wychodzi.</summary>
    public static string Normalize(string path)
    {
        var parts = new List<string>();
        foreach (var p in path.Split('/'))
        {
            if (p.Length == 0 || p == ".") continue;
            if (p == "..")
            {
                if (parts.Count > 0) parts.RemoveAt(parts.Count - 1);
                continue;
            }
            parts.Add(p);
        }
        return "/" + string.Join('/', parts);
    }

    public static string Parent(string path)
    {
        var n = Normalize(path);
        int i = n.LastIndexOf('/');
        return i <= 0 ? "/" : n[..i];
    }

    public static string FileName(string path)
    {
        var n = Normalize(path);
        return n[(n.LastIndexOf('/') + 1)..];
    }

    public static string Combine(string folder, string name) => folder.EndsWith('/') ? folder + name : folder + "/" + name;
}
