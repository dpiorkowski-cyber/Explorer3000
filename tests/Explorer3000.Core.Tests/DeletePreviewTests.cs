using Explorer3000.Services;
using Xunit;

namespace Explorer3000.Core.Tests;

public sealed class DeletePreviewTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("e3k-usuwanie-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    string File(string name, int size)
    {
        var path = Path.Combine(_dir, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllBytes(path, new byte[size]);
        return path;
    }

    static Task Measure(DeletePreview p) => p.MeasureAsync(a => a(), CancellationToken.None);

    [Fact]
    public async Task Says_how_much_disappears_including_folders()
    {
        File("Umowy/a.pdf", 2048);
        File("Umowy/stare/b.pdf", 1024);
        var p = DeletePreview.Of([File("film.mp4", 5120), Path.Combine(_dir, "Umowy")]);
        Assert.Equal("Usunąć trwale 2 elementy?", p.Headline);
        Assert.Equal("liczę…", p.Rows[0].SizeText);
        await Measure(p);
        Assert.Equal("Usunąć trwale 2 elementy, razem 8 KB?", p.Headline);
        Assert.Equal("5 KB", p.Rows[0].SizeText);
        Assert.Equal("2 pliki, 3 KB", p.Rows[1].SizeText);
        Assert.True(p.Rows[1].IsFolder);
    }

    [Fact]
    public async Task Total_is_a_minimum_until_everything_is_counted()
    {
        File("Umowy/a.pdf", 2048);
        var p = DeletePreview.Of([File("film.mp4", 5120), Path.Combine(_dir, "Umowy")]);
        var seen = new List<string>();
        p.Changed += () => seen.Add(p.Headline);
        await Measure(p);
        Assert.Equal("Usunąć trwale 2 elementy, razem ponad 5 KB?", seen[0]);
        Assert.Equal("Usunąć trwale 2 elementy, razem 7 KB?", seen[^1]);
    }

    [Fact]
    public async Task One_element_is_named_by_its_kind()
    {
        File("Umowy/a.pdf", 1);
        var file = DeletePreview.Of([File("a.txt", 1)]);
        var folder = DeletePreview.Of([Path.Combine(_dir, "Umowy")]);
        var gone = DeletePreview.Of([Path.Combine(_dir, "nie ma")]);
        foreach (var p in new[] { file, folder, gone }) await Measure(p);
        Assert.Equal("Usunąć trwale ten plik?", file.Headline);
        Assert.Equal("Usunąć trwale ten folder i wszystko, co w nim jest?", folder.Headline);
        Assert.Equal("Usunąć trwale ten element?", gone.Headline);
        Assert.Equal("już go nie ma", gone.Rows[0].SizeText);
    }

    [Fact]
    public async Task Link_to_a_folder_is_not_counted_as_the_folder()
    {
        if (OperatingSystem.IsWindows()) return; // dowiązanie wymaga tam uprawnień
        File("Umowy/a.pdf", 4096);
        var link = Path.Combine(_dir, "skrót");
        Directory.CreateSymbolicLink(link, Path.Combine(_dir, "Umowy"));
        var p = DeletePreview.Of([link]);
        await Measure(p);
        Assert.Equal("samo dowiązanie", p.Rows[0].SizeText);
        Assert.Equal("Usunąć trwale to dowiązanie? To, na co wskazuje, zostanie.", p.Headline);
    }

    [Fact]
    public async Task Emptying_the_trash_asks_about_all_of_it()
    {
        var p = DeletePreview.OfTrash([(File("a.1", 1024), "raport.pdf")], whole: true);
        await Measure(p);
        Assert.Equal("Opróżnić kosz? Zniknie 1 element, razem 1 KB.", p.Headline);
        Assert.Equal("raport.pdf", p.Rows[0].Name);
    }
}
