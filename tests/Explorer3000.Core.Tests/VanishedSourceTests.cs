using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>Plik, który zniknął między „Kopiuj” a „Wklej”, był cicho pomijany („Nic do zrobienia” albo mniejszy licznik).</summary>
public sealed class VanishedSourceTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("e3k-znikniete-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    [Theory, InlineData(false), InlineData(true)]
    public void Vanished_item_is_reported_and_the_rest_goes_on(bool move)
    {
        var from = Directory.CreateDirectory(Path.Combine(_dir, "z")).FullName;
        var to = Directory.CreateDirectory(Path.Combine(_dir, "do")).FullName;
        File.WriteAllText(Path.Combine(from, "jest.txt"), "x");
        var plan = Transfer.Plan([Path.Combine(from, "nie ma.txt"), Path.Combine(from, "jest.txt")], to, move, default);
        var result = Transfer.Execute(plan, null, default);
        Assert.Contains("nie ma.txt", Assert.Single(result.Errors));
        Assert.Equal(1, result.Done);
        Assert.Equal("x", File.ReadAllText(Path.Combine(to, "jest.txt")));
        Assert.Equal(!move, File.Exists(Path.Combine(from, "jest.txt")));
    }
}
