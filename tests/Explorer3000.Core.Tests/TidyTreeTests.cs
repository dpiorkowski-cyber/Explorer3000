using Explorer3000.Services;
using Xunit;

namespace Explorer3000.Core.Tests;

/// <summary>Drzewo okna Porządków i gotowe listy sum, które ono podpowiada.</summary>
[Collection("SyncState")]
public sealed class TidyTreeTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("e3k-porzadki-okno").FullName;
    readonly string _old;
    readonly string? _config = Environment.GetEnvironmentVariable("EXPLORER3000_CONFIG_DIR");

    public TidyTreeTests()
    {
        _old = Directory.CreateDirectory(Path.Combine(_dir, "stary")).FullName;
        Environment.SetEnvironmentVariable("EXPLORER3000_CONFIG_DIR", Path.Combine(_dir, "konfiguracja"));
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("EXPLORER3000_CONFIG_DIR", _config);
        Directory.Delete(_dir, true);
    }

    void Old(string path, int size)
    {
        path = Path.Combine(_old, path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[size]);
    }

    async Task<TidyTree> Tree()
    {
        var index = await new TidyScan(new TidyRequest(_old, [], [])).RunAsync(CancellationToken.None);
        return new TidyTree(index, TidyDecisions.For(index));
    }

    static string[] Names(TidyTree tree) => tree.Lines.Select(l => new string(' ', l.Row.Depth) + l.Name.Replace('\\', '/')).ToArray();
    static TidyLine Line(TidyTree tree, string name) => tree.Lines.Single(l => l.Name == name);

    [Fact]
    public async Task Folders_open_and_close_in_place()
    {
        Old("a/1.jpg", 10);
        Old("a/2.jpg", 20);
        Old("b/3.jpg", 5);
        Old("umowa.pdf", 7);
        var tree = await Tree();

        Assert.Equal([TidyGroup.Media, TidyGroup.Documents], tree.Groups.Select(g => g.Group));
        Assert.Equal(["Wszystko w tej grupie", " a", " b"], Names(tree));

        tree.Expand(Line(tree, "a"));
        Assert.Equal(["Wszystko w tej grupie", " a", "  2.jpg", "  1.jpg", " b"], Names(tree));
        Assert.Same(Line(tree, "a"), Line(tree, "1.jpg").Parent);

        // Druga grupa i z powrotem: rozwinięcie zostaje.
        tree.Show(TidyGroup.Documents);
        Assert.Equal(["Wszystko w tej grupie", " umowa.pdf"], Names(tree));
        tree.Show(TidyGroup.Media);
        Assert.Equal(["Wszystko w tej grupie", " a", "  2.jpg", "  1.jpg", " b"], Names(tree));

        tree.Collapse(tree.Lines[0]);
        Assert.Equal(["Wszystko w tej grupie"], Names(tree));
        tree.Expand(tree.Lines[0]);
        Assert.Equal(5, tree.Lines.Count);
    }

    [Fact]
    public async Task Only_folder_is_already_open()
    {
        Old("a/b/1.jpg", 10);
        Old("a/b/c/2.jpg", 20);
        Assert.Equal(["Wszystko w tej grupie", " a/b", "  c", "  1.jpg"], Names(await Tree()));
    }

    [Fact]
    public async Task Decision_is_shown_on_everything_it_covers()
    {
        Old("a/1.jpg", 10);
        Old("a/2.jpg", 20);
        Old("b/3.jpg", 5);
        var tree = await Tree();
        var a = Line(tree, "a");
        tree.Expand(a);

        Assert.Equal("bez decyzji", tree.Groups[0].DecidedText);
        tree.Decide([a], new TidyDecision(TidyAction.Delete));
        Assert.Equal(["część", "do kwarantanny", "do kwarantanny", "do kwarantanny", ""], tree.Lines.Select(l => l.DecisionText));
        Assert.Equal("zdecydowano o 2", tree.Groups[0].DecidedText);

        // Cofnięcie pod usuwanym folderem zostawia ten plik na miejscu.
        tree.Decide([Line(tree, "1.jpg")], null);
        Assert.Equal("zostaw", Line(tree, "1.jpg").DecisionText);
        Assert.Equal("do kwarantanny, część inaczej", a.DecisionText);

        tree.Decide([Line(tree, "b")], new TidyDecision(TidyAction.Move, Path.Combine(_dir, "Zdjęcia")));
        Assert.Equal("→ Zdjęcia", Line(tree, "b").DecisionText);
        Assert.Equal("zdecydowane", tree.Groups[0].DecidedText);

        tree.Decide([tree.Lines[0]], null);
        Assert.All(tree.Lines, l => Assert.Equal("", l.DecisionText));
    }

    [Fact]
    public async Task Next_skips_what_the_decision_already_covers()
    {
        Old("a/1.jpg", 10);
        Old("a/2.jpg", 20);
        Old("b/3.jpg", 5);
        var tree = await Tree();
        tree.Expand(Line(tree, "a"));

        Assert.Same(Line(tree, "b"), tree.Next(Line(tree, "a")));
        Assert.Same(Line(tree, "1.jpg"), tree.Next(Line(tree, "2.jpg")));
        Assert.Null(tree.Next(Line(tree, "b")));
        Assert.Null(tree.Next(tree.Lines[0]));
    }

    [Fact]
    public async Task Folder_with_thousands_of_files_arrives_in_one_step()
    {
        for (int i = 0; i < 500; i++) Old($"a/{i:000}.jpg", i + 1);
        Old("b/3.jpg", 500_000);
        var tree = await Tree();
        int changes = 0;
        tree.Lines.CollectionChanged += (_, _) => changes++;

        tree.Expand(Line(tree, "a"));
        Assert.Equal(503, tree.Lines.Count);
        tree.Collapse(Line(tree, "a"));
        Assert.Equal(3, tree.Lines.Count);
        Assert.Equal(2, changes);
    }

    [Fact]
    public void Lists_beside_the_disk_image_are_found()
    {
        var images = Directory.CreateDirectory(Path.Combine(_dir, "obrazy")).FullName;
        var image = Path.Combine(images, "dysk.img");
        File.WriteAllText(image, "");
        File.WriteAllText(Path.Combine(images, "lista-plikow.sha256"), "");
        File.WriteAllText(Path.Combine(images, "lista.md5"), "");
        File.WriteAllText(Path.Combine(_old, "SHA256SUMS"), "");
        var loop = Directory.CreateDirectory(Path.Combine(_dir, "sys", "loop7", "loop")).FullName;
        File.WriteAllText(Path.Combine(loop, "backing_file"), image + "\n");
        string sys = Path.Combine(_dir, "sys");
        MountLine Mount(string source) => new(source, _old, "ntfs3", "ro");
        string[] both = [Path.Combine(images, "lista-plikow.sha256"), Path.Combine(_old, "SHA256SUMS")];

        Assert.Equal(both, TidyLists.Near(_old, [Mount("/dev/loop7p2")], sys));
        Assert.Equal(both, TidyLists.Near(Directory.CreateDirectory(Path.Combine(_old, "głębiej")).FullName, [Mount("/dev/loop7")], sys).Append(both[1]));
        Assert.Equal([both[1]], TidyLists.Near(_old, [Mount("/dev/sda1")], sys));
        Assert.Equal([both[1]], TidyLists.Near(_old, [Mount("/dev/loop8")], sys));
    }

    [Fact]
    public async Task Checked_folder_covers_what_is_inside_and_can_lose_one_file()
    {
        Old("a/1.jpg", 10);
        Old("a/2.jpg", 20);
        Old("b/3.jpg", 5);
        Old("umowa.pdf", 7);
        var tree = await Tree();
        tree.Expand(Line(tree, "a"));
        bool?[] Boxes() => tree.Lines.Select(l => l.IsChecked).ToArray();

        tree.Check([Line(tree, "a")], true);
        Assert.Equal([null, true, true, true, false], Boxes()); // wszystko, a, 2.jpg, 1.jpg, b
        Assert.Equal(["a"], tree.Checked.Select(l => l.Name));
        Assert.Equal($"Decyzja obejmie to, co zaznaczone: 2 pliki, {Fmt.Size(30)}", tree.SubjectText([Line(tree, "b")]));

        tree.Check([Line(tree, "2.jpg")], false);
        Assert.Equal([null, null, false, true, false], Boxes());
        tree.Check([Line(tree, "2.jpg")], true); // z powrotem komplet: znowu jeden wpis
        Assert.Equal(["a"], tree.Checked.Select(l => l.Name));

        tree.Check([Line(tree, "b")], true);
        Assert.Equal([true, true, true, true, true], Boxes());
        Assert.Same(tree.Lines[0], Assert.Single(tree.Checked));
        tree.Check([Line(tree, "1.jpg")], false); // dwa poziomy niżej
        Assert.Equal([null, null, true, false, true], Boxes());

        // Decyzja obejmuje pola wyboru, a nie podświetlony wiersz, i tylko w tej grupie.
        tree.Decide(tree.Subject([Line(tree, "1.jpg")]), new TidyDecision(TidyAction.Delete));
        Assert.Equal(["część", "część", "do kwarantanny", "", "do kwarantanny"], tree.Lines.Select(l => l.DecisionText));
        tree.Show(TidyGroup.Documents);
        Assert.Empty(tree.Checked);
        Assert.Equal([false, false], Boxes());
        tree.Show(TidyGroup.Media);
        Assert.Equal(2, tree.Checked.Count);
        tree.Uncheck();
        Assert.All(Boxes(), b => Assert.False(b));
        Assert.Equal(["1.jpg"], tree.Subject([Line(tree, "1.jpg")]).Select(l => l.Name));
    }

    [Fact]
    public async Task Decision_says_first_what_it_will_cover()
    {
        Old("a/1.jpg", 10);
        Old("a/2.jpg", 20);
        Old("b/3.jpg", 5);
        var tree = await Tree();
        var a = Line(tree, "a");
        tree.Expand(a);
        Assert.Equal("Zaznacz pola po lewej albo podświetl wiersz", tree.SubjectText([]));
        Assert.Equal($"Decyzja obejmie to, co podświetlone: 2 pliki, {Fmt.Size(30)}", tree.SubjectText([a]));
        // Folder i plik z jego środka: plik liczy się raz.
        Assert.Equal($"Decyzja obejmie to, co podświetlone: 3 pliki, {Fmt.Size(35)}", tree.SubjectText([a, Line(tree, "1.jpg"), Line(tree, "b")]));
    }
}
