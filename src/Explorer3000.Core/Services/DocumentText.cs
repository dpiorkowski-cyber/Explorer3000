using System.IO.Compression;
using System.Text;
using System.Xml;

namespace Explorer3000.Services;

/// <summary>
/// Tekst z dokumentów do szukania w treści: docx, xlsx, pptx, odt, ods i odp (zip z XML, bez bibliotek) oraz PDF
/// (<c>pdftotext</c> w piaskownicy, tylko Linux). Akapit albo wiersz arkusza to jedna linia wyniku.
/// </summary>
public static class DocumentText
{
    /// <summary>Większe dokumenty są pomijane.</summary>
    public const long MaxDocumentSize = 100L * 1024 * 1024;
    /// <summary>Tyle tekstu z jednego dokumentu jest przeszukiwane.</summary>
    public const int MaxChars = 4_000_000;
    /// <summary>Ograniczenie rozpakowanego XML: złośliwe archiwum nie może zająć całej pamięci.</summary>
    const long MaxXmlChars = 40_000_000;
    const int MaxSheets = 100;

    static readonly HashSet<string> Zipped = new(StringComparer.OrdinalIgnoreCase)
    {
        ".docx", ".xlsx", ".xlsm", ".pptx", ".odt", ".ods", ".odp",
    };

    /// <summary>PDF tylko tam, gdzie da się go czytać w piaskownicy (Linux).</summary>
    public static bool Supports(string name) =>
        Zipped.Contains(Path.GetExtension(name)) || (OperatingSystem.IsLinux() && IsPdf(name));

    static bool IsPdf(string name) => Path.GetExtension(name).Equals(".pdf", StringComparison.OrdinalIgnoreCase);

    /// <summary>Tekst dokumentu; null z powodem w <paramref name="skip"/>.</summary>
    public static string? Read(string path, out ContentSkip skip, CancellationToken ct = default)
    {
        skip = ContentSkip.None;
        try
        {
            if (PathUtil.IsSpecialFile(path)) { skip = ContentSkip.Error; return null; }
            if (new FileInfo(path).Length > MaxDocumentSize) { skip = ContentSkip.TooLarge; return null; }
            if (IsPdf(path))
            {
                if (SandboxPreview.MissingForText().Count > 0 || SandboxPreview.Blocked() != null) { skip = ContentSkip.NoTool; return null; }
                var text = SandboxPreview.PdfText(path, MaxChars, ct);
                if (text == null) skip = ContentSkip.Error;
                return text;
            }
            return ReadZip(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or XmlException or NotSupportedException)
        {
            skip = ContentSkip.Error;
            return null;
        }
    }

    static string ReadZip(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var text = new StringBuilder();
        var ext = Path.GetExtension(path).ToLowerInvariant();
        switch (ext)
        {
            case ".xlsx" or ".xlsm":
                Workbook(zip, text);
                break;
            case ".docx":
                foreach (var entry in zip.Entries
                             .Where(e => e.FullName == "word/document.xml" || e.FullName.StartsWith("word/header", StringComparison.Ordinal)
                                         || e.FullName.StartsWith("word/footer", StringComparison.Ordinal) || e.FullName == "word/footnotes.xml")
                             .OrderBy(e => e.FullName != "word/document.xml"))
                    Office(entry, text);
                break;
            case ".pptx":
                foreach (var entry in zip.Entries.Where(e => e.FullName.StartsWith("ppt/slides/slide", StringComparison.Ordinal) && e.Name.EndsWith(".xml", StringComparison.Ordinal))
                             .OrderBy(e => Number(e.Name)).Take(1000))
                    Office(entry, text);
                break;
            default:
                if (zip.GetEntry("content.xml") is { } content) OpenDocument(content, text);
                else throw new InvalidDataException("content.xml");
                break;
        }
        return text.ToString();
    }

    static int Number(string name) => int.TryParse(new string(name.Where(char.IsAsciiDigit).ToArray()), out var n) ? n : 0;

    static XmlReader Open(Stream stream) => XmlReader.Create(stream, new XmlReaderSettings
    {
        DtdProcessing = DtdProcessing.Prohibit,
        MaxCharactersInDocument = MaxXmlChars,
        CloseInput = true,
    });

    /// <summary>Word i PowerPoint: tekst w elementach <c>t</c>, akapit <c>p</c> kończy linię.</summary>
    static void Office(ZipArchiveEntry entry, StringBuilder text)
    {
        if (text.Length >= MaxChars) return;
        using var reader = Open(entry.Open());
        reader.Read();
        while (!reader.EOF && text.Length < MaxChars)
        {
            if (reader.NodeType == XmlNodeType.Element)
            {
                switch (reader.LocalName)
                {
                    case "t": text.Append(reader.ReadElementContentAsString()); continue;
                    case "tab": text.Append('\t'); break;
                    case "br" or "cr": text.Append('\n'); break;
                    case "p" when reader.IsEmptyElement: text.Append('\n'); break;
                }
            }
            else if (reader.NodeType == XmlNodeType.EndElement && reader.LocalName == "p") text.Append('\n');
            reader.Read();
        }
    }

    /// <summary>LibreOffice: cały tekst z <c>body</c>, akapit i nagłówek kończą linię, komórki dzieli tabulator.</summary>
    static void OpenDocument(ZipArchiveEntry entry, StringBuilder text)
    {
        using var reader = Open(entry.Open());
        bool body = false;
        while (reader.Read() && text.Length < MaxChars)
        {
            switch (reader.NodeType)
            {
                case XmlNodeType.Element:
                    if (reader.LocalName == "body") body = true;
                    else if (body && reader.LocalName == "s") text.Append(' ');
                    else if (body && reader.LocalName == "tab") text.Append('\t');
                    else if (body && reader.LocalName == "line-break") text.Append('\n');
                    break;
                case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace when body:
                    text.Append(reader.Value);
                    break;
                case XmlNodeType.EndElement when body:
                    if (reader.LocalName is "p" or "h") text.Append('\n');
                    else if (reader.LocalName == "table-cell") text.Append('\t');
                    break;
            }
        }
    }

    /// <summary>Arkusz: wiersz to linia, komórki po tabulatorze; teksty z tabeli współdzielonej albo wpisane w komórce.</summary>
    static void Workbook(ZipArchive zip, StringBuilder text)
    {
        var shared = new List<string>();
        if (zip.GetEntry("xl/sharedStrings.xml") is { } strings)
        {
            using var reader = Open(strings.Open());
            var item = new StringBuilder();
            long total = 0;
            reader.Read();
            while (!reader.EOF && total < MaxChars)
            {
                if (reader.NodeType == XmlNodeType.Element)
                {
                    if (reader.LocalName == "t") { item.Append(reader.ReadElementContentAsString()); continue; }
                    if (reader.LocalName == "rPh") { reader.Skip(); continue; } // wymowa (japoński), nie treść
                    if (reader.LocalName == "si") item.Clear();
                    if (reader.LocalName == "si" && reader.IsEmptyElement) shared.Add("");
                }
                else if (reader.NodeType == XmlNodeType.EndElement && reader.LocalName == "si")
                {
                    shared.Add(item.ToString());
                    total += item.Length;
                }
                reader.Read();
            }
        }
        foreach (var sheet in zip.Entries.Where(e => e.FullName.StartsWith("xl/worksheets/sheet", StringComparison.Ordinal) && e.Name.EndsWith(".xml", StringComparison.Ordinal))
                     .OrderBy(e => Number(e.Name)).Take(MaxSheets))
        {
            using var reader = Open(sheet.Open());
            string type = "";
            var cell = new StringBuilder();
            reader.Read();
            while (!reader.EOF && text.Length < MaxChars)
            {
                if (reader.NodeType == XmlNodeType.Element)
                {
                    if (reader.LocalName == "c") { type = reader.GetAttribute("t") ?? ""; cell.Clear(); }
                    else if (reader.LocalName is "v" or "t") { cell.Append(reader.ReadElementContentAsString()); continue; }
                }
                else if (reader.NodeType == XmlNodeType.EndElement)
                {
                    if (reader.LocalName == "c")
                    {
                        var value = cell.ToString();
                        if (type == "s") value = int.TryParse(value, out var i) && i >= 0 && i < shared.Count ? shared[i] : "";
                        if (value.Length > 0) text.Append(value).Append('\t');
                    }
                    else if (reader.LocalName == "row") text.Append('\n');
                }
                reader.Read();
            }
        }
    }
}
