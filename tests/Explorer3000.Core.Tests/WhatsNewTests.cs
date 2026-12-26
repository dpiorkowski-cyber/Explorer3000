using System.Text.Json;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>„Co nowego” po aktualizacji: kiedy pokazać notatki i która część opisu wydania (PL / EN).</summary>
public sealed class WhatsNewTests
{
    static readonly Version V150 = new(1, 5, 0);

    [Theory]
    [InlineData("1.4.0", null, true)]                    // aktualizacja z wydania pełnego na testowe
    [InlineData("1.5.0-experimental.3", 4, true)]        // kolejna wersja testowa
    [InlineData("1.5.0-experimental.4", 4, false)]       // ta sama
    [InlineData("1.5.0", 4, false)]                      // powrót z nowszej: bez notatek
    [InlineData("1.5.0-experimental.9", null, true)]     // wydanie pełne po testowych
    [InlineData("nie-wersja", 4, false)]
    public void ShouldShow_OnlyWhenNewer(string last, int? currentExp, bool expected) =>
        Assert.Equal(expected, WhatsNew.ShouldShow(new AppConfig { LastRunVersion = last }, V150, currentExp));

    [Fact]
    public void ShouldShow_FreshInstall_No_OldConfigWithoutField_Yes()
    {
        Assert.False(WhatsNew.ShouldShow(new AppConfig { FirstRunDone = false }, V150, 4));
        Assert.True(WhatsNew.ShouldShow(new AppConfig { LastRunVersion = null }, V150, 4)); // config.json sprzed 1.5.0-exp.4
    }

    const string Body = "# Explorer3000 1.5.0 – notatki\n\n## Nowe\n\n- **Aktualizacje** wszędzie\n\n---\n\n# Explorer3000 1.5.0 – notes\n\n## New\n\n- **Updates** everywhere\n";

    [Fact]
    public void PickLanguage_SplitsOnRule()
    {
        Assert.Equal("# Explorer3000 1.5.0 – notatki\n\n## Nowe\n\n- **Aktualizacje** wszędzie", WhatsNew.PickLanguage(Body, english: false));
        Assert.Equal("# Explorer3000 1.5.0 – notes\n\n## New\n\n- **Updates** everywhere", WhatsNew.PickLanguage(Body.Replace("\n", "\r\n"), english: true));
    }

    [Fact]
    public void PickLanguage_English_StopsBeforeGitHubGeneratedList()
    {
        var body = Body + "\n---\n\n## What's Changed\n* Android: … by @someone in https://github.com/x/y/pull/30\n";
        Assert.Equal("# Explorer3000 1.5.0 – notes\n\n## New\n\n- **Updates** everywhere", WhatsNew.PickLanguage(body, english: true));
        Assert.DoesNotContain("What's Changed", WhatsNew.PickLanguage(body, english: false));
    }

    // Program zaktualizowany, zanim wydanie dostało opis: null, więc okno czeka do następnego uruchomienia.
    [Theory]
    [InlineData("**Full Changelog**: https://github.com/x/y/compare/v2.0.0...v2.0.1", false)]
    [InlineData("<!-- Release notes generated using configuration in .github/release.yml at v2.0.1 -->\r\n\r\n## What's Changed\r\n* Zmiana by @x\r\n", false)]
    [InlineData("", false)]
    [InlineData(Body, true)]
    [InlineData("Krótki opis\n\n**Full Changelog**: https://github.com/x/y/compare/v1...v2", true)]
    public void Notes_NullWhenOnlyGeneratedList(string body, bool shown)
    {
        using var release = JsonDocument.Parse(JsonSerializer.Serialize(new { body }));
        Assert.Equal(shown, WhatsNew.Notes(release, english: false) != null);
    }

    [Fact]
    public void PickLanguage_WithoutRuleOrEmptyPart_WholeText()
    {
        Assert.Equal("Tylko po polsku", WhatsNew.PickLanguage("Tylko po polsku\n", english: true));
        Assert.Equal("PL\n---", WhatsNew.PickLanguage("PL\n---\n", english: true));
    }
}
