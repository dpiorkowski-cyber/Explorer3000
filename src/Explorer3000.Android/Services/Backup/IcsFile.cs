using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Explorer3000.Android.Services.Backup;

/// <summary>Właściwość iCalendar (RFC 5545): nazwa wielkimi literami, parametry i wartość surowa (z ucieczkami).</summary>
sealed class IcsProperty
{
    public required string Name { get; init; }
    public Dictionary<string, string> Params { get; } = new(StringComparer.OrdinalIgnoreCase);
    public required string Value { get; init; }

    /// <summary>Wartość tekstowa (TEXT) bez ucieczek.</summary>
    public string Text => Ics.Unescape(Value);

    public string? Param(string name) => Params.TryGetValue(name, out var v) ? v : null;
}

/// <summary>Składnik iCalendar (VCALENDAR, VEVENT, VALARM…) z właściwościami i składnikami podrzędnymi.</summary>
sealed class IcsComponent
{
    public required string Name { get; init; }
    public List<IcsProperty> Properties { get; } = new();
    public List<IcsComponent> Children { get; } = new();

    public IcsProperty? Get(string name) => Properties.FirstOrDefault(p => p.Name == name);
    public IEnumerable<IcsProperty> All(string name) => Properties.Where(p => p.Name == name);
}

/// <summary>
/// Zapis i odczyt plików iCalendar (RFC 5545): ucieczki w tekście, zawijanie wierszy po 75 bajtach UTF-8, rozwijanie
/// zawiniętych wierszy, daty (UTC, dzienne, ze strefą TZID albo „pływające”) i czasy trwania.
/// </summary>
static class Ics
{
    /// <summary>Tekst do wartości TEXT: \\, \;, \, i \n.</summary>
    public static string Escape(string text)
    {
        var sb = new StringBuilder(text.Length + 8);
        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            switch (ch)
            {
                case '\\': sb.Append("\\\\"); break;
                case ';': sb.Append("\\;"); break;
                case ',': sb.Append("\\,"); break;
                case '\r':
                    if (i + 1 < text.Length && text[i + 1] == '\n') i++;
                    sb.Append("\\n");
                    break;
                case '\n': sb.Append("\\n"); break;
                default: sb.Append(ch); break;
            }
        }
        return sb.ToString();
    }

    public static string Unescape(string value)
    {
        if (value.IndexOf('\\') < 0) return value;
        var sb = new StringBuilder(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            char ch = value[i];
            if (ch == '\\' && i + 1 < value.Length)
            {
                char next = value[++i];
                sb.Append(next is 'n' or 'N' ? '\n' : next);
            }
            else sb.Append(ch);
        }
        return sb.ToString();
    }

    /// <summary>Wiersz zawinięty po 75 bajtach UTF-8 (bez dzielenia znaku), zakończony CRLF.</summary>
    public static void WriteLine(TextWriter w, string line)
    {
        int bytes = 0;
        for (int i = 0; i < line.Length; i++)
        {
            int len = char.IsHighSurrogate(line[i]) && i + 1 < line.Length && char.IsLowSurrogate(line[i + 1]) ? 2 : 1;
            var ch = line.AsSpan(i, len);
            int size = Encoding.UTF8.GetByteCount(ch);
            if (bytes + size > 75)
            {
                w.Write("\r\n ");
                bytes = 1; // spacja na początku wiersza kontynuacji
            }
            w.Write(ch);
            bytes += size;
            i += len - 1;
        }
        w.Write("\r\n");
    }

    /// <summary>Składniki najwyższego poziomu (zwykle jeden VCALENDAR). Wiersze, których nie da się odczytać, są pomijane.</summary>
    public static List<IcsComponent> Parse(string text)
    {
        var roots = new List<IcsComponent>();
        var stack = new Stack<IcsComponent>();
        foreach (var line in Unfold(text))
        {
            if (ParseLine(line) is not { } p) continue;
            if (p.Name == "BEGIN")
            {
                var c = new IcsComponent { Name = p.Value.Trim().ToUpperInvariant() };
                if (stack.Count > 0) stack.Peek().Children.Add(c);
                else roots.Add(c);
                stack.Push(c);
            }
            else if (p.Name == "END")
            {
                // Zamyka składnik o tej nazwie (pominięte END wewnątrz uszkodzonego pliku nie psują reszty).
                var name = p.Value.Trim().ToUpperInvariant();
                if (stack.Any(c => c.Name == name))
                    while (stack.Pop().Name != name) { }
            }
            else if (stack.Count > 0) stack.Peek().Properties.Add(p);
        }
        return roots;
    }

    /// <summary>Wiersze logiczne: wiersz zaczynający się spacją albo tabulatorem to ciąg dalszy poprzedniego.</summary>
    static IEnumerable<string> Unfold(string text)
    {
        StringBuilder? current = null;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length > 0 && (line[0] == ' ' || line[0] == '\t') && current != null)
            {
                current.Append(line, 1, line.Length - 1);
                continue;
            }
            if (current != null) yield return current.ToString();
            current = line.Length > 0 ? new StringBuilder(line) : null;
        }
        if (current != null) yield return current.ToString();
    }

    /// <summary>Wiersz „NAZWA;PARAM=wartość;PARAM="w:z":wartość”; null, gdy to nie jest wiersz właściwości.</summary>
    static IcsProperty? ParseLine(string line)
    {
        int i = 0;
        while (i < line.Length && line[i] != ';' && line[i] != ':') i++;
        if (i == 0 || i >= line.Length) return null;
        var name = line[..i].Trim().ToUpperInvariant();
        var parameters = new List<(string, string)>();
        while (i < line.Length && line[i] == ';')
        {
            int start = ++i;
            while (i < line.Length && line[i] != '=' && line[i] != ';' && line[i] != ':') i++;
            var key = line[start..i].Trim();
            var values = new List<string>();
            if (i < line.Length && line[i] == '=')
            {
                do
                {
                    i++;
                    if (i < line.Length && line[i] == '"')
                    {
                        int end = line.IndexOf('"', i + 1);
                        if (end < 0) return null;
                        values.Add(line[(i + 1)..end]);
                        i = end + 1;
                    }
                    else
                    {
                        int s = i;
                        while (i < line.Length && line[i] != ',' && line[i] != ';' && line[i] != ':') i++;
                        values.Add(line[s..i]);
                    }
                } while (i < line.Length && line[i] == ',');
            }
            if (key.Length > 0) parameters.Add((key, string.Join(",", values)));
        }
        if (i >= line.Length || line[i] != ':') return null;
        var prop = new IcsProperty { Name = name, Value = line[(i + 1)..] };
        foreach (var (k, v) in parameters) prop.Params[k] = v;
        return prop;
    }

    public static string FormatUtc(DateTime utc) => utc.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);

    public static string FormatDate(DateTime date) => date.ToString("yyyyMMdd", CultureInfo.InvariantCulture);

    public static DateTime FromMillis(long ms) => DateTime.UnixEpoch.AddMilliseconds(ms);

    public static long ToMillis(DateTime utc) => (long)(utc - DateTime.UnixEpoch).TotalMilliseconds;

    /// <summary>
    /// Data albo data z czasem: „20240131” (dzień), „20240131T090000Z” (UTC), „20240131T090000” (w strefie
    /// <paramref name="tzid"/>, bez niej w strefie telefonu). Wynik w UTC; dzień - północ UTC.
    /// </summary>
    public static bool TryParseTime(string value, string? tzid, out DateTime utc, out bool isDate)
    {
        value = value.Trim();
        isDate = false;
        utc = default;
        if (value.Length == 8)
        {
            isDate = DateTime.TryParseExact(value, "yyyyMMdd", CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out utc);
            return isDate;
        }
        bool z = value.EndsWith('Z') || value.EndsWith('z');
        if (z) value = value[..^1];
        if (!DateTime.TryParseExact(value, "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
            return false;
        if (z)
        {
            utc = DateTime.SpecifyKind(local, DateTimeKind.Utc);
            return true;
        }
        var zone = FindZone(tzid) ?? TimeZoneInfo.Local;
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        // Godzina „przeskoczona” przy zmianie czasu nie istnieje - przesuwamy ją o godzinę jak kalendarze.
        if (zone.IsInvalidTime(local)) local = local.AddHours(1);
        utc = TimeZoneInfo.ConvertTimeToUtc(local, zone);
        return true;
    }

    /// <summary>Strefa po identyfikatorze (IANA albo Windows); także „/mozilla.org/…/Europe/Warsaw”.</summary>
    public static TimeZoneInfo? FindZone(string? tzid)
    {
        if (string.IsNullOrWhiteSpace(tzid)) return null;
        var id = tzid.Trim().Trim('"');
        while (true)
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(id);
            }
            catch (Exception)
            {
                int slash = id.IndexOf('/');
                if (slash < 0 || slash == id.Length - 1) return null;
                id = id[(slash + 1)..];
            }
        }
    }

    static readonly Regex DurationRx = new(@"^([+-])?P(?:(\d+)W)?(?:(\d+)D)?(?:T?(?:(\d+)H)?(?:(\d+)M)?(?:(\d+)S)?)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Czas trwania „P1D”, „PT1H30M”, „-PT15M”, a także androidowe „P3600S” - w sekundach.</summary>
    public static bool TryParseDuration(string? value, out long seconds)
    {
        seconds = 0;
        if (string.IsNullOrWhiteSpace(value)) return false;
        var m = DurationRx.Match(value.Trim());
        if (!m.Success) return false;
        long Part(int g) => m.Groups[g].Success ? long.Parse(m.Groups[g].Value, CultureInfo.InvariantCulture) : 0;
        seconds = Part(2) * 7 * 86400 + Part(3) * 86400 + Part(4) * 3600 + Part(5) * 60 + Part(6);
        if (m.Groups[1].Value == "-") seconds = -seconds;
        return true;
    }

    /// <summary>Czas trwania w zapisie RFC 5545 (np. „P1D”, „PT1H30M”, „PT0S”).</summary>
    public static string FormatDuration(long seconds)
    {
        var sb = new StringBuilder();
        if (seconds < 0)
        {
            sb.Append('-');
            seconds = -seconds;
        }
        sb.Append('P');
        long days = seconds / 86400, rest = seconds % 86400;
        if (days > 0) sb.Append(days).Append('D');
        if (rest > 0 || days == 0)
        {
            sb.Append('T');
            long h = rest / 3600, m = rest % 3600 / 60, s = rest % 60;
            if (h > 0) sb.Append(h).Append('H');
            if (m > 0) sb.Append(m).Append('M');
            if (s > 0 || (h == 0 && m == 0)) sb.Append(s).Append('S');
        }
        return sb.ToString();
    }
}
