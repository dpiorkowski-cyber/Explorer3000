using System.Globalization;
using System.Text;
using System.Xml;
using Android.Database;

namespace Explorer3000.Android.Services.Backup;

/// <summary>
/// Pliki XML w formacie aplikacji „SMS Backup &amp; Restore” (SyncTech): <c>&lt;smses&gt;</c> i <c>&lt;calls&gt;</c>
/// z danymi w atrybutach, brak wartości to napis „null”. Zapis strumieniowy, prosto z kursora.
/// </summary>
static class SbrXml
{
    public const string Null = "null";
    public const string UnknownContact = "(Unknown)";

    /// <summary>Zapis do pliku: UTF-8 bez BOM, wcięcia, <c>standalone='yes'</c>.</summary>
    public static XmlWriter CreateWriter(string path)
    {
        var w = XmlWriter.Create(path, new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(false),
            Indent = true,
            NewLineHandling = NewLineHandling.Entitize, // znaki nowego wiersza w treści zostają w atrybucie
            CheckCharacters = false, // niedozwolone znaki usuwa Clean
        });
        w.WriteStartDocument(standalone: true);
        return w;
    }

    /// <summary>Element główny z liczbą rekordów i znacznikami kopii (jak SB&amp;R).</summary>
    public static void WriteRoot(XmlWriter w, string name, int count)
    {
        w.WriteStartElement(name);
        w.WriteAttributeString("count", count.ToString(CultureInfo.InvariantCulture));
        w.WriteAttributeString("backup_set", Guid.NewGuid().ToString());
        w.WriteAttributeString("backup_date", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));
        w.WriteAttributeString("type", "full");
    }

    /// <summary>Indeksy kolumn kursora (-1 - kolumny nie ma w tej wersji Androida).</summary>
    public static int[] Columns(ICursor c, IReadOnlyList<string> names) => names.Select(c.GetColumnIndex).ToArray();

    /// <summary>Wartość kolumny jako tekst; brak kolumny albo NULL - „null”.</summary>
    public static string Get(ICursor c, int index) =>
        index < 0 || c.IsNull(index) ? Null : Clean(c.GetString(index) ?? Null);

    /// <summary>Usuwa znaki niedozwolone w XML (sterujące, samotne połówki par zastępczych).</summary>
    public static string Clean(string s)
    {
        int i = 0;
        while (i < s.Length && Ok(s, i, out int step)) i += step;
        if (i == s.Length) return s;
        var sb = new StringBuilder(s.Length);
        sb.Append(s, 0, i);
        while (i < s.Length)
        {
            bool ok = Ok(s, i, out int step);
            if (ok) sb.Append(s, i, step);
            i += step;
        }
        return sb.ToString();
    }

    static bool Ok(string s, int i, out int step)
    {
        char ch = s[i];
        if (char.IsHighSurrogate(ch) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
        {
            step = 2;
            return true;
        }
        step = 1;
        return XmlConvert.IsXmlChar(ch);
    }

    /// <summary>Data czytelna dla człowieka (czas lokalny, bieżąca kultura), np. „18 gru 2026 14:03:11”.</summary>
    public static string ReadableDate(string ms) =>
        long.TryParse(ms, NumberStyles.Integer, CultureInfo.InvariantCulture, out long v)
            ? DateTimeOffset.FromUnixTimeMilliseconds(v).LocalDateTime.ToString("d MMM yyyy HH:mm:ss", CultureInfo.CurrentCulture)
            : Null;

    /// <summary>Atrybut z pliku: brak albo „null” - null.</summary>
    public static string? Attr(XmlReader r, string name) => r.GetAttribute(name) is { } v && v != Null ? v : null;
}
