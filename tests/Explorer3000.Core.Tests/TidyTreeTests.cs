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
        Assert.Equal(["część", "usuń", "usuń", "usuń", ""], tree.Lines.Select(l => l.DecisionText));
        Assert.Equal("zdecydowano o 2", tree.Groups[0].DecidedText);

        // Cofnięcie pod usuwanym folderem zostawia ten plik na miejscu.
        tree.Decide([Line(tree, "1.jpg")], null);
        Assert.Equal("zostaw", Line(tree, "1.jpg").DecisionText);
        Assert.Equal("usuń, część inaczej", a.DecisionText);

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
    public async Task Model_is_asked_only_about_visible_undecided_lines_and_gets_names_only()
    {
        Old("instalatory/setup.bin", 3 << 20);
        Old("instalatory/stary/sterownik.bin", 10);
        char quote = OperatingSystem.IsWindows() ? '\'' : '"'; // w Windows nazwa nie może mieć cudzysłowu
        Old($"listy/do {quote}babci{quote}.bin", 2048);
        File.WriteAllText(Path.Combine(_old, "listy", "tajny.bin"), "TRESC PLIKU");
        var tree = await Tree();
        var root = tree.Lines[0];
        Assert.Equal(["instalatory", "listy"], tree.Undecided([], 50).Select(l => l.Name));
        tree.Expand(Line(tree, "listy"));
        var asked = tree.Undecided([root], 50); // jeden zaznaczony wiersz to nie wybór
        Assert.Equal(3, asked.Count);

        var question = TidyHints.Question(tree.Index, asked.Select(l => l.Row).ToList(), ["/mnt/dysk/Listy"]);
        Assert.Contains("1. \"/mnt/dysk/Listy\"", question);
        Assert.Contains("1. folder \"instalatory\", 3 MB, 2 files, inside: \"setup.bin\", \"stary\"", question);
        Assert.Contains(OperatingSystem.IsWindows() ? "do 'babci'.bin\", 2 KB" : "do \\\"babci\\\".bin\", 2 KB", question);
        Assert.DoesNotContain("TRESC", question);
        Assert.DoesNotContain(_dir, question); // sama ścieżka względna

        tree.SetHint(asked[0], new TidyHint(TidyAction.Delete, null, "stare instalatory"));
        Assert.True(tree.HasHints);
        Assert.Equal(("model: usuń?", "stare instalatory"), (asked[0].DecisionText, asked[0].NoteText));
        Assert.Equal(0, tree.Decisions.Totals().Work); // sama podpowiedź nic nie znaczy
        Assert.Equal(2, tree.Undecided([], 50).Count);
        Assert.Single(tree.Undecided([asked[0], asked[1]], 50));
        Assert.Single(tree.Undecided([], 1));

        tree.Decide([asked[0]], new TidyDecision(TidyAction.Keep));
        Assert.Equal("zostaw", asked[0].DecisionText);
        Assert.Null(asked[0].ShownHint);
        tree.Decide([asked[0]], null);
        Assert.Equal("model: usuń?", asked[0].DecisionText);
    }

    [Fact]
    public void Model_may_only_point_at_folders_outside_the_tidied_one()
    {
        var place = Directory.CreateDirectory(Path.Combine(_dir, "dom")).FullName;
        foreach (var d in new[] { "Zdjęcia", "Praca", ".cache" }) Directory.CreateDirectory(Path.Combine(place, d));
        Assert.Equal([Path.Combine(_dir, "x"), place, Path.Combine(place, "Praca"), Path.Combine(place, "Zdjęcia")],
            TidyHints.Targets([Path.Combine(_dir, "x"), Path.Combine(_old, "w środku")], [place, Path.Combine(_dir, "brak"), _old], _old).Where(t => t != Path.Combine(_dir, "brak")));
    }
}
