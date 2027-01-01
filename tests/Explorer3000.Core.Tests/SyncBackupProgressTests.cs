using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

public class SyncBackupProgressTests
{
    /// <summary>Napis mówił 62%, a pasek jeździł w kółko.</summary>
    [Theory]
    [InlineData("Kopia… 62% · /home/jan/umowa.pdf", 0.62)]
    [InlineData("Kopia… 62 % · /home/jan/umowa.pdf", 0.62)]
    [InlineData("Backing up… 100%", 1.0)]
    [InlineData("Kopia…", null)]
    [InlineData("Kopia… · /home/jan/rabat 50%.pdf", null)] // procent z nazwy pliku to nie postęp
    public void Progress_bar_shows_the_percent_from_the_text(string text, double? expected) => Assert.Equal(expected, SyncBackups.Fraction(text));
}
