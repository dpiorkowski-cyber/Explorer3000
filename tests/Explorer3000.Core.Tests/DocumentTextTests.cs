using System.IO.Compression;
using System.Text;
using Explorer3000.Services;
using Xunit;

namespace Explorer3000.Core.Tests;

public sealed class DocumentTextTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("e3k-doc-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    string Zip(string name, params (string Entry, string Xml)[] entries)
    {
        var path = Path.Combine(_dir, name);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (entry, xml) in entries)
        {
            using var writer = new StreamWriter(zip.CreateEntry(entry).Open(), new UTF8Encoding(false));
            writer.Write(xml);
        }
        return path;
    }

    static string Read(string path)
    {
        var text = DocumentText.Read(path, out var skip);
        Assert.Equal(ContentSkip.None, skip);
        return text!;
    }

    [Fact]
    public void Word_paragraphs_become_lines()
    {
        var path = Zip("a.docx",
            ("word/document.xml", """
                <w:document xmlns:w="urn:w"><w:body>
                <w:p><w:r><w:t>Pierwsza </w:t></w:r><w:r><w:t xml:space="preserve">linia z żyrafą</w:t></w:r></w:p>
                <w:p/>
                <w:p><w:r><w:t>Kolumna</w:t><w:tab/><w:t>druga</w:t></w:r></w:p></w:body></w:document>
                """),
            ("word/header1.xml", "<w:hdr xmlns:w=\"urn:w\"><w:p><w:r><w:t>nagłówek strony</w:t></w:r></w:p></w:hdr>"));
        var lines = Read(path).Split('\n');
        Assert.Equal("Pierwsza linia z żyrafą", lines[0]);
        Assert.Equal("", lines[1]);
        Assert.Equal("Kolumna\tdruga", lines[2]);
        Assert.Contains("nagłówek strony", lines);
        Assert.Equal((1, "Pierwsza linia z żyrafą"), ContentSearch.Find(Read(path), "ŻYRAFĄ"));
    }

    [Fact]
    public void Spreadsheet_rows_become_lines_with_shared_and_inline_texts()
    {
        var path = Zip("b.xlsx",
            ("xl/sharedStrings.xml", "<sst xmlns=\"urn:x\"><si><t>nazwa</t></si><si><r><t>fak</t></r><r><t>tura</t></r></si></sst>"),
            ("xl/worksheets/sheet2.xml", "<worksheet xmlns=\"urn:x\"><sheetData><row><c t=\"inlineStr\"><is><t>drugi arkusz</t></is></c></row></sheetData></worksheet>"),
            ("xl/worksheets/sheet1.xml", "<worksheet xmlns=\"urn:x\"><sheetData><row><c t=\"s\"><v>0</v></c><c><v>1234.5</v></c></row><row><c t=\"s\"><v>1</v></c><c t=\"str\"><v>wynik</v></c></row></sheetData></worksheet>"));
        var lines = Read(path).Split('\n');
        Assert.Equal("nazwa\t1234.5\t", lines[0]);
        Assert.Equal("faktura\twynik\t", lines[1]);
        Assert.Equal("drugi arkusz\t", lines[2]);
    }

    [Fact]
    public void LibreOffice_text_comes_from_the_body_only()
    {
        var path = Zip("c.odt", ("content.xml", """
            <office:document-content xmlns:office="urn:o" xmlns:text="urn:t" xmlns:table="urn:tb">
            <office:automatic-styles><style>tekst stylu</style></office:automatic-styles>
            <office:body><office:text><text:h>Tytuł</text:h><text:p>Ala<text:s/>ma<text:tab/>kota <text:span>i psa</text:span></text:p></office:text></office:body>
            </office:document-content>
            """));
        var text = Read(path);
        Assert.Contains("Tytuł\n", text);
        Assert.Contains("Ala ma\tkota i psa\n", text);
        Assert.DoesNotContain("styl", text);
    }

    [Fact]
    public void Slides_are_read_in_order()
    {
        var path = Zip("d.pptx",
            ("ppt/slides/slide10.xml", "<p:sld xmlns:a=\"urn:a\" xmlns:p=\"urn:p\"><a:p><a:r><a:t>dziesiąty</a:t></a:r></a:p></p:sld>"),
            ("ppt/slides/slide2.xml", "<p:sld xmlns:a=\"urn:a\" xmlns:p=\"urn:p\"><a:p><a:r><a:t>drugi</a:t></a:r></a:p></p:sld>"));
        Assert.Equal("drugi\ndziesiąty\n", Read(path));
    }

    [Theory]
    [InlineData("zepsuty.docx")]
    [InlineData("bez-tresci.odt")]
    public void Broken_documents_are_errors_not_crashes(string name)
    {
        var path = Path.Combine(_dir, name);
        if (name.EndsWith(".odt")) Zip(name, ("inne.xml", "<a/>"));
        else File.WriteAllText(path, "to nie jest zip");
        Assert.Null(DocumentText.Read(path, out var skip));
        Assert.Equal(ContentSkip.Error, skip);
    }

    [Fact]
    public void Entity_bombs_are_refused()
    {
        var path = Zip("bomba.odt", ("content.xml", "<!DOCTYPE a [<!ENTITY x \"xxxxxxxx\">]><a>&x;</a>"));
        Assert.Null(DocumentText.Read(path, out var skip));
        Assert.Equal(ContentSkip.Error, skip);
    }

    [Fact]
    public async Task Content_search_finds_text_inside_documents()
    {
        Zip("oferta.docx", ("word/document.xml", "<w:document xmlns:w=\"urn:w\"><w:p><w:r><w:t>cena żyrafy</w:t></w:r></w:p></w:document>"));
        File.WriteAllText(Path.Combine(_dir, "notatka.txt"), "nic tu nie ma");
        var hits = new List<ContentHit>();
        var search = new ContentSearch(_dir, "żyraf");
        await search.RunAsync(h => { lock (hits) hits.Add(h); });
        var hit = Assert.Single(hits);
        Assert.EndsWith("oferta.docx", hit.Path);
        Assert.Equal(1, hit.Line);
        Assert.Equal(2, search.Progress.Searched);
    }

    [Fact]
    public void Real_pdf_text_is_read_inside_the_sandbox()
    {
        if (!OperatingSystem.IsLinux() || SandboxPreview.MissingForText().Count > 0) return;
        var path = Path.Combine(_dir, "a.pdf");
        const string stream = "BT /F1 18 Tf 20 100 Td (zyrafa w PDF) Tj ET";
        var pdf = "%PDF-1.4\n" +
                  "1 0 obj<</Type/Catalog/Pages 2 0 R>>endobj\n" +
                  "2 0 obj<</Type/Pages/Kids[3 0 R]/Count 1>>endobj\n" +
                  "3 0 obj<</Type/Page/Parent 2 0 R/MediaBox[0 0 200 200]/Contents 4 0 R/Resources<</Font<</F1 5 0 R>>>>>>endobj\n" +
                  $"4 0 obj<</Length {stream.Length}>>stream\n{stream}\nendstream endobj\n" +
                  "5 0 obj<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>endobj\n" +
                  "trailer<</Root 1 0 R>>\n";
        File.WriteAllText(path, pdf);
        Assert.Contains("zyrafa w PDF", Read(path));
    }
}
