using Explorer3000.Services;
using static Explorer3000.Services.MarkdownLite;

namespace Explorer3000.Core.Tests;

public class MarkdownDocumentTests
{
    static List<Block> Doc(string markdown) => Parse(markdown, document: true);

    [Fact]
    public void Numbered_lists_quotes_rules_and_code_language()
    {
        var blocks = Doc("3. a\n4) b\n\n> cytat\n> dalej\n\n---\n\n```python\nx\n```\n");
        var list = Assert.IsType<NumberedList>(blocks[0]);
        Assert.Equal((3, 2), (list.Start, list.Items.Count));
        Assert.Equal("cytat dalej", Plain(Assert.IsType<Quote>(blocks[1]).Text));
        Assert.IsType<Rule>(blocks[2]);
        Assert.Equal(("x", "python"), (((CodeBlock)blocks[3]).Text, ((CodeBlock)blocks[3]).Language));
    }

    [Fact]
    public void Nested_bullets_keep_their_level()
    {
        var list = Assert.IsType<BulletList>(Doc("- a\n  - b\n    - c\n- d")[0]);
        Assert.Equal(new[] { 0, 1, 2, 0 }, list.Levels);
    }

    [Fact]
    public void Inline_italic_links_and_images()
    {
        var spans = Inline("to *bardzo* ważne, _tak_, [strona](https://example.com/a_(b)) ![rysunek](r.png)", document: true);
        Assert.Contains(spans, s => s.Italic && s.Text == "bardzo");
        Assert.Contains(spans, s => s.Italic && s.Text == "tak");
        Assert.Contains(spans, s => s.Link == "https://example.com/a_(b)" && s.Text == "strona");
        Assert.Contains(spans, s => s.Text == "🖼 rysunek");
    }

    [Fact]
    public void Underscores_and_lone_asterisks_stay_as_text()
    {
        Assert.Equal("nazwa_pliku_dluga i 2 * 3 * 4", Plain(Inline("nazwa_pliku_dluga i 2 * 3 * 4", document: true)));
        Assert.DoesNotContain(Inline("a*b", document: true), s => s.Italic);
    }

    /// <summary>Raporty synchronizacji czytane są po staremu: nic z dokumentowych rozszerzeń.</summary>
    [Fact]
    public void Report_mode_is_unchanged()
    {
        var blocks = Parse("1. a\n> b\n---\n*c* [d](e)");
        Assert.Single(blocks);
        Assert.Equal("1. a > b --- *c* [d](e)", Plain(((Paragraph)blocks[0]).Text));
    }
}
