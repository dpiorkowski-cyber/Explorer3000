using Explorer3000.Services;
using Xunit;

namespace Explorer3000.Core.Tests;

public class NameRulesTests
{
    [Theory]
    [InlineData("raport.pdf")]
    [InlineData("Umowy 2026")]
    [InlineData("łódź")]
    public void GoodFileNameHasNoRemarks(string name) => Assert.Null(NameRules.File(name, _ => false));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a/b")]
    [InlineData(".")]
    [InlineData("..")]
    public void BadFileNameSaysWhy(string name) => Assert.NotNull(NameRules.File(name));

    [Fact]
    public void LongNameIsCountedInBytes()
    {
        Assert.Null(NameRules.File(new string('a', 255)));
        Assert.NotNull(NameRules.File(new string('a', 256)));
        Assert.NotNull(NameRules.File(new string('ł', 128))); // dwa bajty na znak: system plików odrzuciłby zapis
    }

    [Fact]
    public void TakenNameIsNamed()
    {
        Assert.Contains("Umowy", NameRules.File("Umowy", n => n == "Umowy"));
        Assert.Contains("Praca", NameRules.Group("Praca", n => n == "Praca"));
    }

    [Theory]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("")]
    public void BadGroupNameSaysWhy(string name) => Assert.NotNull(NameRules.Group(name));
}
