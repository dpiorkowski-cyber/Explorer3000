using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>
/// „Zastąp starszy plik” w zmianie nazw: przeglądarka zapisała „pc (1).txt”, bo „pc.txt” już było - po zmianie
/// nazwy pod „pc.txt” zostaje nowszy z dwóch, a starszy idzie do kosza.
/// </summary>
public sealed class BatchRenameReplaceTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "e3k-brr-" + Guid.NewGuid().ToString("N")[..8]);

    public BatchRenameReplaceTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    string Make(string name, DateTime modifiedUtc, string text = "x")
    {
        var p = Path.Combine(_dir, name);
        if (name.EndsWith('/')) { p = p.TrimEnd('/'); Directory.CreateDirectory(p); Directory.SetLastWriteTimeUtc(p, modifiedUtc); return p; }
        File.WriteAllText(p, text);
        File.SetLastWriteTimeUtc(p, modifiedUtc);
        return p;
    }

    static readonly DateTime Old = new(2026, 1, 1, 10, 0, 0, DateTimeKind.Utc);
    static readonly DateTime New = new(2026, 12, 20, 10, 0, 0, DateTimeKind.Utc);

    List<BatchRenameRow> Compute(params string[] paths) =>
        BatchRename.Compute(paths.Select(p => (p, Directory.Exists(p), File.GetLastWriteTime(p))).ToList(),
            new BatchRenameOptions { Find = " (1)", Replace = "" });

    /// <summary>„1→2, 2→3” z zajętym „3”: podgląd obiecywał zmianę „1”, której nie da się zrobić.</summary>
    [Fact]
    public void Chain_with_taken_end_is_flagged_and_replacing_the_end_frees_it()
    {
        var one = Make("1.txt", New);
        var two = Make("2.txt", New);
        var three = Make("3.txt", Old);
        var items = new[] { one, two }.Select(p => (p, false, File.GetLastWriteTime(p))).ToList();
        var o = new BatchRenameOptions { Template = "{n}", Start = 2 };

        var rows = BatchRename.Compute(items, o);
        Assert.False(rows[0].Changed);
        Assert.Equal("taki element już istnieje", rows[0].Error);
        Assert.False(rows[0].CanReplaceOlder); // „2” ma zmienić nazwę - nie proponujemy wyrzucenia go do kosza
        Assert.True(rows[1].CanReplaceOlder);

        var chosen = new HashSet<string> { two };
        rows = BatchRename.Compute(items, o, chosen);
        Assert.True(rows[0].Changed);
        var plan = BatchRename.Plan(rows, chosen);
        Assert.Equal(new[] { three }, plan.ToTrash);
        Assert.Equal(new[] { new RenameStep(one, two), new RenameStep(two, three) }, plan.Steps);
    }

    [Fact]
    public void BrowserCopyIsNewer_OccupantIsOlder_ReplaceTrashesOccupant()
    {
        var old = Make("pc.txt", Old, "stary");
        var copy = Make("pc (1).txt", New, "nowy");
        var row = Assert.Single(Compute(copy));
        Assert.False(row.Changed);
        Assert.True(row.CanReplaceOlder);
        Assert.True(row.OccupantIsOlder);
        Assert.Equal(old, row.Occupant);
        Assert.Equal("istnieje starszy plik o tej nazwie", row.Error);

        var plan = BatchRename.Plan(new[] { row }, new HashSet<string> { copy });
        Assert.Equal(new[] { old }, plan.ToTrash);
        Assert.Equal(new[] { new RenameStep(copy, old) }, plan.Steps);
    }

    [Fact]
    public void ExistingIsNewer_CopyGoesToTrash_NoRename()
    {
        Make("pc.txt", New);
        var copy = Make("pc (1).txt", Old);
        var row = Assert.Single(Compute(copy));
        Assert.True(row.CanReplaceOlder);
        Assert.False(row.OccupantIsOlder);
        Assert.Equal("istnieje nowszy plik o tej nazwie", row.Error);

        var plan = BatchRename.Plan(new[] { row }, new HashSet<string> { copy });
        Assert.Equal(new[] { copy }, plan.ToTrash);
        Assert.Empty(plan.Steps);
    }

    [Fact]
    public void SameTime_KeepsExistingName()
    {
        Make("pc.txt", Old);
        var copy = Make("pc (1).txt", Old);
        var row = Assert.Single(Compute(copy));
        var plan = BatchRename.Plan(new[] { row }, new HashSet<string> { copy });
        Assert.Equal(new[] { copy }, plan.ToTrash);
        Assert.Empty(plan.Steps);
    }

    [Fact]
    public void NotChosen_NothingHappens_OtherRowsStillRenamed()
    {
        Make("pc.txt", Old);
        var copy = Make("pc (1).txt", New);
        var other = Make("raport (1).pdf", New);
        var rows = Compute(copy, other);
        var plan = BatchRename.Plan(rows, new HashSet<string>());
        Assert.Empty(plan.ToTrash);
        Assert.Equal(new[] { new RenameStep(other, Path.Combine(_dir, "raport.pdf")) }, plan.Steps);
        // Bez wyboru - jak dotąd.
        Assert.Equal(plan.Steps, BatchRename.Steps(rows));
    }

    [Fact]
    public void WholeFolderSelected_UnchangedFileIsOccupant()
    {
        // Zaznaczony cały folder: „pc.txt” jest na liście, ale nazwy nie zmienia - to on zajmuje nazwę.
        var old = Make("pc.txt", Old);
        var copy = Make("pc (1).txt", New);
        var rows = Compute(old, copy);
        Assert.Null(rows[0].Error);
        Assert.False(rows[0].Changed);
        Assert.True(rows[1].CanReplaceOlder);
        Assert.Equal(old, rows[1].Occupant);
        var plan = BatchRename.Plan(rows, new HashSet<string> { copy });
        Assert.Equal(new[] { old }, plan.ToTrash);
        Assert.Equal(new[] { new RenameStep(copy, old) }, plan.Steps);
    }

    [Fact]
    public void TwoChangedRowsSameName_StillDuplicate()
    {
        var a = Make("a (1).txt", Old);
        var b = Make("a (1) (1).txt", New);
        var rows = BatchRename.Compute(new[] { a, b }.Select(p => (p, false, File.GetLastWriteTime(p))).ToList(),
            new BatchRenameOptions { Find = " (1)", Replace = "" });
        Assert.All(rows, r => Assert.Equal("powtórzona nazwa", r.Error));
        Assert.All(rows, r => Assert.False(r.CanReplaceOlder));
    }

    [Fact]
    public void FolderInvolved_NoReplaceOption()
    {
        Make("zdjęcia/", Old);
        var copy = Make("zdjęcia (1)/", New);
        var row = Assert.Single(Compute(copy));
        Assert.False(row.CanReplaceOlder);
        Assert.Equal("taki element już istnieje", row.Error);

        Make("plan", Old);
        var fileCopy = Make("plan (1)/", New);
        Assert.False(Assert.Single(Compute(fileCopy)).CanReplaceOlder);
    }

    [Fact]
    public void Plan_UsesCurrentDates()
    {
        var old = Make("pc.txt", Old);
        var copy = Make("pc (1).txt", New);
        var row = Assert.Single(Compute(copy));
        Assert.True(row.OccupantIsOlder);
        // Po podglądzie ktoś zapisał „pc.txt” - jest teraz nowszy, więc do kosza idzie kopia.
        File.SetLastWriteTimeUtc(old, New.AddDays(1));
        var plan = BatchRename.Plan(new[] { row }, new HashSet<string> { copy });
        Assert.Equal(new[] { copy }, plan.ToTrash);
        Assert.Empty(plan.Steps);
    }

    [Fact]
    public void ApplyPlan_WithFreedesktopTrash_EndState()
    {
        var old = Make("pc.txt", Old, "stary");
        var copy = Make("pc (1).txt", New, "nowy");
        var plan = BatchRename.Plan(Compute(copy), new HashSet<string> { copy });
        // Kosz w folderze testu: ten sam „dysk” co pliki, jak kosz domowy.
        var t = new FreedesktopTrash { HomeTrash = Path.Combine(_dir, "Trash"), MountRoots = () => new[] { "/", _dir }, Uid = 1 };
        var items = plan.ToTrash.Select(t.MoveToTrash).ToList();
        var result = Renamer.Apply(plan.Steps);
        Assert.Empty(result.Errors);
        Assert.Equal("nowy", File.ReadAllText(old));
        Assert.False(File.Exists(copy));
        Assert.Equal(old, Assert.Single(items).OriginalPath);

        // Cofnięcie: nazwa wraca, starszy wraca z kosza.
        Assert.Empty(Renamer.Undo(result.Done).Errors);
        t.Restore(items[0]);
        Assert.Equal("stary", File.ReadAllText(old));
        Assert.Equal("nowy", File.ReadAllText(copy));
    }
}
