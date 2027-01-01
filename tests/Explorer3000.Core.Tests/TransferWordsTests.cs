using Explorer3000.Services;
using Explorer3000.Services.Sync;
using Xunit;

namespace Explorer3000.Core.Tests;

/// <summary>Teksty operacji na plikach mówią prawdę: co da się cofnąć i czego dotyczy pytanie.</summary>
public sealed class TransferWordsTests
{
    static TransferDone Step(string name, bool overwrote) => new("/a/" + name, "/b/" + name, false, overwrote);

    /// <summary>„Cofnij” po zastąpieniu pliku nic nie przywracało: stary plik przepadł, a kopia zostawała.</summary>
    [Fact]
    public void Undo_is_not_offered_when_everything_was_replaced()
    {
        var (offer, note) = TransferWords.UndoPromise(isMove: false, [Step("1", true), Step("2", true)]);
        Assert.False(offer);
        Assert.Contains("nie da się przywrócić", note);
    }

    [Fact]
    public void Undo_says_what_will_not_come_back()
    {
        Assert.Equal((true, " (Ctrl+Z cofa)"), TransferWords.UndoPromise(false, [Step("1", false), Step("2", false)]));
        Assert.Equal((true, " (Ctrl+Z cofa, ale zastąpione pliki nie wrócą: 1)"), TransferWords.UndoPromise(false, [Step("1", false), Step("2", true)]));
        // Przeniesiony plik wraca na swoje miejsce, ale ten, który zastąpił, już nie.
        Assert.Equal((true, " (Ctrl+Z cofa, ale zastąpione pliki nie wrócą: 1)"), TransferWords.UndoPromise(true, [Step("1", true)]));
    }

    [Fact]
    public void Conflict_question_mentions_other_items_only_when_there_are_any()
    {
        Assert.DoesNotContain("pozostał", TransferWords.Conflicts(1, 1, "Umowy"));
        Assert.DoesNotContain("pozostał", TransferWords.Conflicts(2, 2, "Umowy"));
        Assert.Contains("pozostał", TransferWords.Conflicts(1, 5, "Umowy"));
        Assert.Contains("pozostał", TransferWords.Conflicts(2, 5, "Umowy"));
    }

    [Fact]
    public void Dates_look_the_same_on_every_screen()
    {
        var time = new DateTime(2026, 12, 26, 0, 45, 38);
        Assert.Equal("26.12.2026 00:45", Fmt.When(time));
        Assert.Equal("26.12.2026 00:45:38", Fmt.When(time, seconds: true));
        Assert.Equal(new Explorer3000.Models.FileItem { Name = "a.txt", FullPath = "/a.txt", Modified = time }.ModifiedText, Fmt.When(time));
        Assert.Equal(new SyncPreviewRow { Modified = time }.ModifiedText, Fmt.When(time));
    }
}
