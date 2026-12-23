using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

/// <summary>Listy, na których decyduje się o plikach: znak odwracający kierunek pisma nie udaje innego rozszerzenia.</summary>
public sealed class PrintableRowsTests
{
    const string Sneaky = "faktura\u202Efdp.exe";

    static void Clean(string text)
    {
        Assert.DoesNotContain('\u202E', text);
        Assert.Contains("faktura\uFFFDfdp.exe", text);
    }

    [Fact]
    public void Compare_duplicates_and_sync_lists_show_the_hidden_character()
    {
        var compare = new CompareRow { Relative = Sneaky };
        Clean(compare.PathText);
        Clean(compare.Tooltip);
        Assert.Equal(Sneaky, compare.Relative); // operacje dostają prawdziwą nazwę

        var file = new DuplicateFile("/tmp/" + Sneaky, 1, default);
        var rows = DuplicateRow.For(new DuplicateGroup(1, "h", new[] { file })).ToList();
        Clean(rows[1].Name);
        Assert.Equal("/tmp/" + Sneaky, rows[1].Path);

        Clean(new SyncPreviewRow { Target = "/tmp/" + Sneaky }.Tooltip);
        Clean(RemoteOpenGuard.Question("/tmp", Sneaky, 1));
    }
}
