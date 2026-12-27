using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

public sealed class SelectionRulesTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("e3k-zaznaczanie-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    [Theory]
    [InlineData("*.jpg", "Zdjęcie.JPG", true)]
    [InlineData("*.jpg", "zdjęcie.jpg.txt", false)]
    [InlineData("*.jpg; *.png", "a.png", true)]
    [InlineData("raport", "Mój raport 2026.pdf", true)] // bez gwiazdki: fragment nazwy
    [InlineData("raport*", "Mój raport.pdf", false)]
    [InlineData("*.pdf|*kopia*", "raport.pdf", true)]
    [InlineData("*.pdf|*kopia*", "raport - Kopia.pdf", false)]
    [InlineData("|*.tmp", "a.txt", true)] // same wyjątki: wszystko poza nimi
    [InlineData("|*.tmp", "a.tmp", false)]
    [InlineData("plik?.txt", "plik1.txt", true)]
    [InlineData("plik?.txt", "plik10.txt", false)]
    [InlineData("*", "bez rozszerzenia", true)]
    [InlineData("a\\b*", "a\\b.txt", true)] // ukośnik wsteczny to na Linuksie zwykły znak
    [InlineData("[1]", "plik [1].txt", true)]
    public void Pattern_matches_names(string pattern, string name, bool expected) => Assert.Equal(expected, NamePattern.Parse(pattern)!.Matches(name));

    [Theory]
    [InlineData("")]
    [InlineData(" ; | ;")]
    [InlineData(null)]
    public void Empty_pattern_is_nothing(string? pattern) => Assert.Null(NamePattern.Parse(pattern));

    [Theory]
    [InlineData("a.JPG", false, ".jpg", "*.jpg")]
    [InlineData("kopia.tar.gz", false, ".gz", "*.gz")]
    [InlineData(".bashrc", false, "", "*")]
    [InlineData("Makefile", false, "", "*")]
    [InlineData("kropka.", false, "", "*")]
    [InlineData("folder.d", true, "/", "*")]
    public void Type_is_the_extension(string name, bool dir, string type, string suggested)
    {
        Assert.Equal(type, SelectionRules.TypeOf(name, dir));
        Assert.Equal(suggested, SelectionRules.Suggest(name, dir));
    }

    static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 1, 2, 3, 4, 5, 6];

    [Fact]
    public void Pasted_image_gets_a_date_and_never_replaces_a_file()
    {
        var when = new DateTime(2026, 12, 24, 7, 5, 3);
        var first = PastedImage.Save(_root, Png, when);
        var second = PastedImage.Save(_root, Png, when);
        Assert.Equal(new[] { "Obrazek 2026-12-24 07.05.03.png", "Obrazek 2026-12-24 07.05.03 (2).png" }, new[] { first, second }.Select(Path.GetFileName));
        Assert.Equal(Png, File.ReadAllBytes(second));
        Assert.Throws<InvalidDataException>(() => PastedImage.Save(_root, "to nie jest obrazek PNG"u8, when));
        Assert.Throws<DirectoryNotFoundException>(() => PastedImage.Save(Path.Combine(_root, "nie ma"), Png, when));
        Assert.Equal(2, Directory.GetFiles(_root).Length);
        Assert.Equal("Obrazek 2026-12-24 07.05.04 (2).png", Path.GetFileName(PastedImage.Save(_root, Png, when.AddSeconds(1), name => name.EndsWith("04.png"))));
    }
}
