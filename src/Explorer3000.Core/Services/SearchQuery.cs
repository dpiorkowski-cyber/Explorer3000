using System.Globalization;
using System.Text;
using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>
/// Pole szukania: fragment nazwy i filtry wpisane obok niego, np. <c>faktura typ:pdf rozmiar:&gt;100MB data:tydzień</c>.
/// Przyjmowane są słowa polskie i angielskie (typ / type, rozmiar / size, data / date, etykieta / tag / label).
/// Filtry różnych rodzajów łączą się („i”), kilka wartości typu albo etykiety po przecinku to „albo”.
/// </summary>
public sealed class SearchQuery
{
    public enum Field { Type, Size, Date, Label }

    /// <summary>Fragment nazwy bez filtrów (pusty = każda nazwa). Bez filtrów to całe pole.</summary>
    public string Text { get; private set; } = "";

    /// <summary>Filtry, których nie da się odczytać, tak jak je wpisano. Nie zawężają wyników.</summary>
    public IReadOnlyList<string> Errors => _errors;

    public bool HasFilters => _types.Count > 0 || _minSize != null || _maxSize != null || _from != null || _before != null || _labels.Count > 0;
    public bool NeedsLabels => _labels.Count > 0;

    /// <summary>Rozszerzenie z filtra typu, gdy jest jedno (np. do zapytania plocate), z kropką.</summary>
    public string? SingleExtension => _types.Count == 1 && _types[0].Extension is { } e ? "." + e : null;

    readonly List<string> _errors = new();
    readonly List<(string? Category, string? Extension)> _types = new();
    readonly List<string[]> _labels = new();
    long? _minSize, _maxSize;
    DateTime? _from, _before;

    public bool Matches(FileItem item, Func<FileItem, IReadOnlyList<string>>? labels = null) =>
        Matches(item.Name, item.IsDirectory, item.Size, item.Modified, labels == null ? null : () => labels(item));

    /// <param name="labels">Etykiety elementu; wołane tylko przy filtrze etykiety (odczyt z dysku).</param>
    public bool Matches(string name, bool isDirectory, long? size, DateTime modified, Func<IReadOnlyList<string>>? labels = null)
    {
        if (_types.Count > 0 && !_types.Any(t => MatchesType(t, name, isDirectory))) return false;
        if (_minSize != null || _maxSize != null)
        {
            // Rozmiar folderu nie jest znany, więc filtr rozmiaru zostawia same pliki.
            if (isDirectory || size is not { } s || s < (_minSize ?? 0) || s > (_maxSize ?? long.MaxValue)) return false;
        }
        if (_from != null && modified < _from) return false;
        if (_before != null && modified >= _before) return false;
        if (_labels.Count > 0)
        {
            var have = labels?.Invoke() ?? Array.Empty<string>();
            if (!_labels.All(group => group.Any(wanted => have.Any(h => string.Equals(h, wanted, StringComparison.CurrentCultureIgnoreCase))))) return false;
        }
        return true;
    }

    // ---------------- odczyt tekstu

    public static SearchQuery Parse(string? input, DateTime? now = null)
    {
        var query = new SearchQuery();
        var today = (now ?? DateTime.Now).Date;
        var words = new List<string>();
        bool filtered = false;
        foreach (var token in Tokens(input ?? ""))
        {
            if (FieldOf(token, out var value) is not { } field)
            {
                words.Add(token);
                continue;
            }
            filtered = true;
            // „typ:” w trakcie pisania: jeszcze nie filtr i jeszcze nie nazwa.
            if (value.Length == 0) continue;
            bool ok = field switch
            {
                Field.Type => query.AddType(value),
                Field.Size => query.AddSize(value),
                Field.Date => query.AddDate(value, today),
                _ => query.AddLabel(value),
            };
            if (!ok) query._errors.Add(token);
        }
        query.Text = filtered ? string.Join(" ", words) : (input ?? "").Trim();
        return query;
    }

    /// <summary>Podział na słowa; spacje w cudzysłowie nie dzielą (<c>etykieta:"do zrobienia"</c>).</summary>
    static List<string> Tokens(string input)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        bool quoted = false;
        foreach (char c in input)
        {
            if (c == '"') quoted = !quoted;
            if (char.IsWhiteSpace(c) && !quoted)
            {
                if (current.Length > 0) tokens.Add(current.ToString());
                current.Clear();
            }
            else current.Append(c);
        }
        if (current.Length > 0) tokens.Add(current.ToString());
        return tokens;
    }

    static Field? FieldOf(string token, out string value)
    {
        value = "";
        int colon = token.IndexOf(':');
        if (colon <= 0) return null;
        Field? field = token[..colon].ToLowerInvariant() switch
        {
            "typ" or "type" => Field.Type, // i18n: bez tłumaczenia
            "rozmiar" or "size" => Field.Size, // i18n: bez tłumaczenia
            "data" or "date" => Field.Date, // i18n: bez tłumaczenia
            "etykieta" or "tag" or "label" => Field.Label, // i18n: bez tłumaczenia
            _ => null,
        };
        if (field != null) value = token[(colon + 1)..].Replace("\"", "");
        return field;
    }

    /// <summary>Słowo filtra dopisywane przez przyciski, w języku programu.</summary>
    public static string Keyword(Field field, bool english) => field switch
    {
        Field.Type => english ? "type" : "typ", // i18n: bez tłumaczenia
        Field.Size => english ? "size" : "rozmiar", // i18n: bez tłumaczenia
        Field.Date => english ? "date" : "data", // i18n: bez tłumaczenia
        _ => english ? "tag" : "etykieta", // i18n: bez tłumaczenia
    };

    /// <summary>Wartość filtra tego rodzaju (ostatnia), null gdy go nie ma.</summary>
    public static string? Value(string? input, Field field)
    {
        string? found = null;
        foreach (var token in Tokens(input ?? ""))
            if (FieldOf(token, out var value) == field && value.Length > 0) found = value;
        return found;
    }

    /// <summary>Pole z filtrem tego rodzaju zastąpionym albo usuniętym (<paramref name="value"/> null).</summary>
    public static string With(string? input, Field field, string? value, bool english)
    {
        var tokens = Tokens(input ?? "").Where(t => FieldOf(t, out _) != field).ToList();
        if (value != null) tokens.Add($"{Keyword(field, english)}:{(value.Contains(' ') ? $"\"{value}\"" : value)}");
        return string.Join(" ", tokens);
    }

    // ---------------- typ

    static readonly Dictionary<string, string> Categories = new(StringComparer.OrdinalIgnoreCase)
    {
        ["obraz"] = "image", ["zdjęcie"] = "image", ["zdjecie"] = "image", ["image"] = "image", // i18n: bez tłumaczenia
        ["wideo"] = "video", ["film"] = "video", ["video"] = "video", // i18n: bez tłumaczenia
        ["muzyka"] = "audio", ["dźwięk"] = "audio", ["dzwiek"] = "audio", ["audio"] = "audio", // i18n: bez tłumaczenia
        ["dokument"] = "document", ["document"] = "document", // i18n: bez tłumaczenia
        ["arkusz"] = "sheet", ["sheet"] = "sheet", // i18n: bez tłumaczenia
        ["archiwum"] = "archive", ["archive"] = "archive", // i18n: bez tłumaczenia
        ["kod"] = "code", ["code"] = "code", // i18n: bez tłumaczenia
        ["folder"] = "folder", ["plik"] = "file", ["file"] = "file", // i18n: bez tłumaczenia
    };

    static readonly HashSet<string> Images = new(Preview.ImageExtensions.Concat([".heic", ".heif", ".avif", ".svg", ".raw", ".cr2", ".cr3", ".nef", ".arw", ".dng", ".psd"]),
        StringComparer.OrdinalIgnoreCase);
    static readonly HashSet<string> Audio = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".flac", ".wav", ".ogg", ".opus", ".m4a", ".aac", ".wma", ".aiff",
    };
    static readonly HashSet<string> Sheets = new(StringComparer.OrdinalIgnoreCase) { ".xls", ".xlsx", ".xlsm", ".ods", ".csv", ".tsv" };
    static readonly HashSet<string> Documents = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".doc", ".docx", ".odt", ".rtf", ".txt", ".md", ".xls", ".xlsx", ".ods", ".ppt", ".pptx", ".odp", ".epub",
    };

    bool AddType(string value)
    {
        var parts = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var found = new List<(string?, string?)>();
        foreach (var part in parts)
        {
            if (Categories.TryGetValue(part, out var category)) found.Add((category, null));
            else
            {
                var extension = part.TrimStart('*').TrimStart('.');
                if (extension.Length == 0 || extension.Length > 16 || !extension.All(c => char.IsLetterOrDigit(c) || c is '_' or '-' or '+' or '.')) return false;
                found.Add((null, extension.ToLowerInvariant()));
            }
        }
        _types.AddRange(found);
        return found.Count > 0;
    }

    static bool MatchesType((string? Category, string? Extension) type, string name, bool isDirectory)
    {
        if (type.Category == "folder") return isDirectory;
        if (isDirectory) return false;
        var ext = Path.GetExtension(name);
        return type.Category switch
        {
            "file" => true,
            "image" => Images.Contains(ext),
            "video" => SandboxPreview.KindOf(name) == SandboxPreview.Media.Video,
            "audio" => Audio.Contains(ext),
            "document" => Documents.Contains(ext),
            "sheet" => Sheets.Contains(ext),
            "archive" => FileKinds.IsArchive(name),
            "code" => CodeColors.LanguageFor(name) != null,
            _ => name.EndsWith("." + type.Extension, StringComparison.OrdinalIgnoreCase),
        };
    }

    // ---------------- rozmiar

    bool AddSize(string value)
    {
        if (value.Split("..") is { Length: 2 } range)
        {
            if (Bytes(range[0]) is not { } a || Bytes(range[1]) is not { } b) return false;
            Narrow(Math.Min(a, b), Math.Max(a, b));
            return true;
        }
        if (value[0] is not ('>' or '<')) return false;
        bool more = value[0] == '>', equal = value.Length > 1 && value[1] == '=';
        if (Bytes(value[(equal ? 2 : 1)..]) is not { } n) return false;
        if (more) Narrow(equal ? n : n + 1, null);
        else Narrow(null, equal ? n : n - 1);
        return true;
    }

    void Narrow(long? min, long? max)
    {
        if (min != null) _minSize = _minSize == null ? min : Math.Max(_minSize.Value, min.Value);
        if (max != null) _maxSize = _maxSize == null ? max : Math.Min(_maxSize.Value, max.Value);
    }

    /// <summary>„100MB”, „1,5 g”, „500” (bajty); jednostki po 1024, jak w kolumnie rozmiaru.</summary>
    public static long? Bytes(string text)
    {
        text = text.Trim();
        int i = 0;
        while (i < text.Length && (char.IsAsciiDigit(text[i]) || text[i] is '.' or ',')) i++;
        if (!double.TryParse(text[..i].Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number)) return null;
        int shift = text[i..].Trim().ToUpperInvariant() switch
        {
            "" or "B" => 0,
            "K" or "KB" or "KIB" => 10,
            "M" or "MB" or "MIB" => 20,
            "G" or "GB" or "GIB" => 30,
            "T" or "TB" or "TIB" => 40,
            _ => -1,
        };
        if (shift < 0) return null;
        var bytes = number * Math.Pow(2, shift);
        return bytes < long.MaxValue / 2 ? (long)bytes : null;
    }

    // ---------------- data

    bool AddDate(string value, DateTime today)
    {
        switch (value.ToLowerInvariant())
        {
            case "dzisiaj" or "dziś" or "dzis" or "today": Period(today, null); return true; // i18n: bez tłumaczenia
            case "wczoraj" or "yesterday": Period(today.AddDays(-1), today); return true; // i18n: bez tłumaczenia
            case "tydzień" or "tydzien" or "week": Period(today.AddDays(-6), null); return true; // i18n: bez tłumaczenia
            case "miesiąc" or "miesiac" or "month": Period(today.AddDays(-29), null); return true; // i18n: bez tłumaczenia
            case "rok" or "year": Period(today.AddDays(-364), null); return true; // i18n: bez tłumaczenia
        }
        if (value.Split("..") is { Length: 2 } range)
        {
            if (Span(range[0]) is not { } a || Span(range[1]) is not { } b) return false;
            Period(a.Start <= b.Start ? a.Start : b.Start, a.End >= b.End ? a.End : b.End);
            return true;
        }
        char op = value[0];
        bool equal = op is '>' or '<' && value.Length > 1 && value[1] == '=';
        if (Span(op is '>' or '<' ? value[(equal ? 2 : 1)..] : value) is not { } span) return false;
        switch (op)
        {
            case '>': Period(equal ? span.Start : span.End, null); break;
            case '<': Period(null, equal ? span.End : span.Start); break;
            default: Period(span.Start, span.End); break;
        }
        return true;
    }

    /// <summary>Dzień (2026-03-05), miesiąc (2026-03) albo rok (2026): początek i pierwsza chwila po nim.</summary>
    static (DateTime Start, DateTime End)? Span(string text)
    {
        var parts = text.Trim().Split('-');
        if (parts.Length is < 1 or > 3 || parts[0].Length != 4 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var year) || year is < 1970 or > 9000)
            return null;
        int month = 1, day = 1;
        if (parts.Length > 1 && (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out month) || month is < 1 or > 12)) return null;
        if (parts.Length > 2 && (!int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out day) || day < 1 || day > DateTime.DaysInMonth(year, month))) return null;
        var start = new DateTime(year, month, day);
        return (start, parts.Length switch { 1 => start.AddYears(1), 2 => start.AddMonths(1), _ => start.AddDays(1) });
    }

    void Period(DateTime? from, DateTime? before)
    {
        if (from != null) _from = _from == null || from > _from ? from : _from;
        if (before != null) _before = _before == null || before < _before ? before : _before;
    }

    // ---------------- etykieta

    bool AddLabel(string value)
    {
        var parts = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return false;
        _labels.Add(parts);
        return true;
    }
}
