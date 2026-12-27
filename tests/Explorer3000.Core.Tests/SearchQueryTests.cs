using Explorer3000.Services;
using Xunit;

namespace Explorer3000.Core.Tests;

public class SearchQueryTests
{
    static readonly DateTime Now = new(2026, 12, 24, 15, 30, 0);

    static SearchQuery Parse(string text) => SearchQuery.Parse(text, Now);

    static bool File(SearchQuery query, string name, long size = 10, DateTime? modified = null) =>
        query.Matches(name, false, size, modified ?? Now);

    [Theory]
    [InlineData("raport")]
    [InlineData("  moje  zdjęcia *.jpg ")]
    [InlineData("data")]
    [InlineData("C: dysk")]
    [InlineData("http://example")]
    public void Without_filters_the_whole_text_is_the_name(string text)
    {
        var query = Parse(text);
        Assert.Equal(text.Trim(), query.Text);
        Assert.False(query.HasFilters);
        Assert.Empty(query.Errors);
    }

    [Fact]
    public void Filters_are_removed_from_the_name()
    {
        var query = Parse("faktura typ:pdf rozmiar:>1MB za grudzień");
        Assert.Equal("faktura za grudzień", query.Text);
        Assert.True(query.HasFilters);
        Assert.Equal(".pdf", query.SingleExtension);
    }

    [Theory]
    [InlineData("typ:pdf", "a.PDF", true)]
    [InlineData("type:pdf", "a.pdf", true)]
    [InlineData("typ:pdf", "a.pdf.txt", false)]
    [InlineData("typ:.tar.gz", "a.tar.gz", true)]
    [InlineData("typ:obraz", "a.heic", true)]
    [InlineData("typ:image", "a.png", true)]
    [InlineData("typ:wideo", "a.mkv", true)]
    [InlineData("typ:muzyka", "a.flac", true)]
    [InlineData("typ:dokument", "a.odt", true)]
    [InlineData("typ:arkusz", "a.odt", false)]
    [InlineData("typ:arkusz", "a.csv", true)]
    [InlineData("typ:archiwum", "a.tar.zst", true)]
    [InlineData("typ:kod", "a.cs", true)]
    [InlineData("typ:kod", "a.jpg", false)]
    [InlineData("typ:docx,odt", "a.odt", true)]
    [InlineData("typ:docx,odt", "a.pdf", false)]
    [InlineData("typ:pdf typ:jpg", "a.jpg", true)]
    public void Type_by_category_or_extension(string text, string name, bool expected) =>
        Assert.Equal(expected, File(Parse(text), name));

    [Fact]
    public void Folders_match_only_the_folder_type_and_never_a_size()
    {
        Assert.True(Parse("typ:folder").Matches("zdjęcia.jpg", true, null, Now));
        Assert.False(Parse("typ:folder").Matches("a.jpg", false, 1, Now));
        Assert.False(Parse("typ:obraz").Matches("zdjęcia.jpg", true, null, Now));
        Assert.False(Parse("rozmiar:<1GB").Matches("folder", true, null, Now));
        Assert.True(Parse("data:dzisiaj").Matches("folder", true, null, Now));
    }

    [Theory]
    [InlineData("rozmiar:>100MB", 100L * 1024 * 1024, false)]
    [InlineData("rozmiar:>100MB", 100L * 1024 * 1024 + 1, true)]
    [InlineData("rozmiar:>=100MB", 100L * 1024 * 1024, true)]
    [InlineData("size:<1k", 1023, true)]
    [InlineData("size:<1k", 1024, false)]
    [InlineData("rozmiar:<=1KB", 1024, true)]
    [InlineData("rozmiar:1,5g..2g", 1700L * 1024 * 1024, true)]
    [InlineData("rozmiar:2g..1g", 1500L * 1024 * 1024, true)]
    [InlineData("rozmiar:>1MB rozmiar:<2MB", 1500L * 1024, true)]
    [InlineData("rozmiar:>1MB rozmiar:<2MB", 3L * 1024 * 1024, false)]
    public void Size_limits(string text, long size, bool expected) => Assert.Equal(expected, File(Parse(text), "a", size));

    [Theory]
    [InlineData("data:dzisiaj", "2026-12-24 00:00", true)]
    [InlineData("data:dzisiaj", "2026-12-23 23:59", false)]
    [InlineData("data:wczoraj", "2026-12-23 12:00", true)]
    [InlineData("data:wczoraj", "2026-12-24 12:00", false)]
    [InlineData("data:tydzień", "2026-12-18 00:00", true)]
    [InlineData("data:tydzien", "2026-12-17 23:00", false)]
    [InlineData("date:week", "2026-12-18 08:00", true)]
    [InlineData("data:rok", "2025-12-26 00:00", true)]
    [InlineData("data:rok", "2025-12-24 00:00", false)]
    [InlineData("data:2026-03", "2026-03-31 23:59", true)]
    [InlineData("data:2026-03", "2026-04-01 00:00", false)]
    [InlineData("data:2025", "2025-06-01 00:00", true)]
    [InlineData("data:>2026-01-01", "2026-01-01 23:00", false)]
    [InlineData("data:>2026-01-01", "2026-01-02 00:00", true)]
    [InlineData("data:>=2026-01-01", "2026-01-01 00:00", true)]
    [InlineData("data:<2026-01-01", "2025-12-31 23:59", true)]
    [InlineData("data:<2026-01-01", "2026-01-01 00:00", false)]
    [InlineData("data:<=2026-01", "2026-01-31 00:00", true)]
    [InlineData("data:2026-01..2026-02", "2026-02-28 12:00", true)]
    [InlineData("data:2026-01..2026-02", "2026-03-01 00:00", false)]
    public void Date_ranges(string text, string modified, bool expected) =>
        Assert.Equal(expected, File(Parse(text), "a", modified: DateTime.ParseExact(modified, "yyyy-MM-dd HH:mm", null)));

    [Theory]
    [InlineData("rozmiar:abc")]
    [InlineData("rozmiar:100")]
    [InlineData("rozmiar:>1XB")]
    [InlineData("data:2026-13")]
    [InlineData("data:kiedyś")]
    [InlineData("typ:a/b")]
    [InlineData("rozmiar:>99999999999999999999g")]
    public void Unreadable_filter_is_reported_and_does_not_narrow(string token)
    {
        var query = Parse("x " + token);
        Assert.Equal(new[] { token }, query.Errors);
        Assert.Equal("x", query.Text);
        Assert.False(query.HasFilters);
    }

    [Theory]
    [InlineData("typ:")]
    [InlineData("rozmiar:")]
    public void Filter_without_value_is_waiting_for_one(string token)
    {
        var query = Parse(token);
        Assert.Empty(query.Errors);
        Assert.Equal("", query.Text);
        Assert.False(query.HasFilters);
    }

    [Fact]
    public void Labels_all_groups_must_match_and_commas_mean_any()
    {
        var query = Parse("etykieta:praca,dom tag:\"do zrobienia\"");
        Assert.True(query.NeedsLabels);
        bool Match(params string[] labels) => query.Matches("a", false, 1, Now, () => labels);
        Assert.True(Match("Praca", "Do zrobienia"));
        Assert.True(Match("dom", "do zrobienia", "inne"));
        Assert.False(Match("praca"));
        Assert.False(Match("do zrobienia"));
        Assert.False(query.Matches("a", false, 1, Now));
    }

    [Fact]
    public void Labels_are_read_only_when_needed()
    {
        int reads = 0;
        Parse("typ:pdf").Matches("a.pdf", false, 1, Now, () => { reads++; return Array.Empty<string>(); });
        Assert.Equal(0, reads);
    }

    [Fact]
    public void Buttons_replace_the_filter_of_their_kind_only()
    {
        var text = SearchQuery.With("faktura typ:pdf rozmiar:>1MB", SearchQuery.Field.Type, "obraz", english: false);
        Assert.Equal("faktura rozmiar:>1MB typ:obraz", text);
        Assert.Equal("obraz", SearchQuery.Value(text, SearchQuery.Field.Type));
        Assert.Equal(">1MB", SearchQuery.Value(text, SearchQuery.Field.Size));
        Assert.Equal("faktura typ:obraz", SearchQuery.With(text, SearchQuery.Field.Size, null, english: false));
        Assert.Equal("size:>1GB", SearchQuery.With("rozmiar:<1k", SearchQuery.Field.Size, ">1GB", english: true));
        Assert.Equal("etykieta:\"do zrobienia\"", SearchQuery.With("", SearchQuery.Field.Label, "do zrobienia", english: false));
        Assert.Equal("do zrobienia", SearchQuery.Value("etykieta:\"do zrobienia\"", SearchQuery.Field.Label));
    }
}
