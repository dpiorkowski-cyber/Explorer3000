using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Kopiowanie i przenoszenie: różnice między Windows a Linuksem znalezione losowymi testami
/// pod Wine. Na Linuksie przechodziły też przed poprawkami.
/// </summary>
public sealed class WindowsTransferTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("e3k-tylko-odczyt-").FullName;

    string Make(string folder, string text, int day, bool readOnly)
    {
        var f = Path.Combine(Directory.CreateDirectory(Path.Combine(_dir, folder)).FullName, "obiekt");
        File.WriteAllText(f, text);
        File.SetLastWriteTimeUtc(f, new DateTime(2026, 1, day, 0, 0, 0, DateTimeKind.Utc));
        if (readOnly) File.SetAttributes(f, FileAttributes.ReadOnly);
        return f;
    }

    /// <summary>„Zastąp” na pliku tylko do odczytu (np. wklejenie repozytorium z <c>.git</c> na starsze): Windows odmawiał zamiany.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public void Replace_works_on_a_read_only_file(bool move)
    {
        var source = Make("nowe", "nowy", 2, readOnly: true);
        var target = Make("stare", "stary", 1, readOnly: true);
        var plan = Transfer.Plan([source], Path.GetDirectoryName(target)!, move, default);
        Assert.Equal(ConflictChoice.Replace, Assert.Single(plan.Steps).Choice);
        var r = Transfer.Execute(plan, null, default);
        Assert.Empty(r.Errors);
        Assert.Equal(1, r.Done);
        Assert.Equal("nowy", File.ReadAllText(target));
        Assert.True(new FileInfo(target).IsReadOnly); // atrybut nowego pliku
        Assert.Equal(!move, File.Exists(source));
    }

    [Fact]
    public void Failed_replace_leaves_the_old_file_read_only()
    {
        var target = Make("stare", "stary", 1, readOnly: true);
        Assert.ThrowsAny<IOException>(() => FileCopy.MoveOver(Path.Combine(_dir, "nie ma"), target));
        Assert.Equal("stary", File.ReadAllText(target));
        Assert.True(new FileInfo(target).IsReadOnly);
    }

    /// <summary>Cofnij kopiowania, gdy pod nazwą oryginału jest już folder: kopia to jedyny egzemplarz pliku (Windows ją usuwał).</summary>
    [Fact]
    public void Undo_keeps_the_copy_when_a_folder_took_the_place_of_the_original()
    {
        var source = Make("a", "treść", 1, readOnly: false);
        var target = Directory.CreateDirectory(Path.Combine(_dir, "b")).FullName;
        var r = Transfer.Execute(Transfer.Plan([source], target, false, default), null, default);
        File.Delete(source);
        Directory.CreateDirectory(source);
        var undo = Transfer.Undo(false, r.Completed);
        Assert.Equal("treść", File.ReadAllText(Path.Combine(target, "obiekt")));
        Assert.Equal(1, undo.Kept);
    }

    public void Dispose()
    {
        foreach (var f in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_dir, true);
    }
}
