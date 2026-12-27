using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

public class FileLabelsTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("e3k-labels-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    string NewFile(string name = "plik.txt")
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, "x");
        return path;
    }

    [Theory]
    [InlineData("", 0)]
    [InlineData(" , ,", 0)]
    [InlineData("praca", 1)]
    [InlineData("praca, ważne ,praca", 2)]
    [InlineData("praca,Praca", 2)]
    public void Split_drops_empty_and_repeated_tags(string value, int count) =>
        Assert.Equal(count, FileLabels.Split(value).Count);

    [Fact]
    public void Editing_several_items_keeps_their_own_tags()
    {
        IReadOnlyList<string>[] items = [["praca", "pilne", "a"], ["praca", "pilne", "b"]];
        var common = FileLabels.Common(items);
        Assert.Equal(["praca", "pilne"], common);
        Assert.Equal(["praca", "a", "nowe"], FileLabels.Merge(items[0], common, ["praca", "nowe"]));
        Assert.Equal(["praca", "b", "nowe"], FileLabels.Merge(items[1], common, ["praca", "nowe"]));
        Assert.Equal(["a"], FileLabels.Merge(items[0], common, []));
        Assert.Empty(FileLabels.Common([]));
    }

    [Fact]
    public void Same_content_is_the_same_label()
    {
        Assert.Equal(new LabelInfo(["a", "b"], "k"), new LabelInfo(new List<string> { "a", "b" }, "k"));
        Assert.NotEqual(new LabelInfo(["a"], "k"), new LabelInfo(["b"], "k"));
        Assert.NotEqual(new LabelInfo(["a"], "k"), new LabelInfo(["a"], ""));
    }

    [Fact]
    public void Written_tags_and_comment_are_read_back_like_in_dolphin()
    {
        if (!FileLabels.Supported) return;
        var path = NewFile();
        var before = File.GetLastWriteTimeUtc(path);

        Assert.Null(FileLabels.Write(path, ["praca", " ważne ", "rachunki/2026"], "Do wysłania w piątek"));

        var read = FileLabels.Read(path);
        Assert.Equal(["praca", "ważne", "rachunki/2026"], read.Tags);
        Assert.Equal("Do wysłania w piątek", read.Comment);
        Assert.Equal("praca,ważne,rachunki/2026", System.Text.Encoding.UTF8.GetString(UnixAttributes.Read(path).Single(a => a.Name == FileLabels.TagsName).Value));
        Assert.Equal(before, File.GetLastWriteTimeUtc(path));
    }

    [Fact]
    public void Null_keeps_the_value_and_empty_removes_the_attribute()
    {
        if (!FileLabels.Supported) return;
        var path = NewFile();
        Assert.Null(FileLabels.Write(path, ["a"], "komentarz"));

        Assert.Null(FileLabels.Write(path, null, "inny"));
        Assert.Equal(["a"], FileLabels.Read(path).Tags);
        Assert.Equal("inny", FileLabels.Read(path).Comment);

        Assert.Null(FileLabels.Write(path, [], ""));
        Assert.Same(LabelInfo.None, FileLabels.Read(path));
        Assert.DoesNotContain(UnixAttributes.Read(path), a => a.Name.StartsWith("user.xdg.", StringComparison.Ordinal));
        // Drugie usunięcie tego, czego nie ma, to nie błąd.
        Assert.Null(FileLabels.Write(path, [], ""));
    }

    [Fact]
    public void Folders_can_have_labels_too()
    {
        if (!FileLabels.Supported) return;
        var folder = Directory.CreateDirectory(Path.Combine(_dir, "faktury")).FullName;
        Assert.Null(FileLabels.Write(folder, ["firma"], null));
        Assert.Equal(["firma"], FileLabels.Read(folder).Tags);
    }

    [Fact]
    public void Missing_file_reads_as_no_labels_and_gives_a_reason_on_write()
    {
        if (!FileLabels.Supported) return;
        var path = Path.Combine(_dir, "nie-ma");
        Assert.Same(LabelInfo.None, FileLabels.Read(path));
        Assert.False(string.IsNullOrEmpty(FileLabels.Write(path, ["a"], null)));
    }

    [Fact]
    public void Search_filter_matches_tags_read_from_the_file()
    {
        if (!FileLabels.Supported) return;
        var path = NewFile("raport.pdf");
        Assert.Null(FileLabels.Write(path, ["Praca", "pilne"], null));
        var query = SearchQuery.Parse("etykieta:praca etykieta:pilne,później");
        Assert.True(query.Matches("raport.pdf", false, 1, DateTime.Now, () => FileLabels.Read(path).Tags));
        Assert.False(SearchQuery.Parse("etykieta:dom").Matches("raport.pdf", false, 1, DateTime.Now, () => FileLabels.Read(path).Tags));
    }
}
