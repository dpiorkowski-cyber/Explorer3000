using System.Text.Json;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>Odzyskane testy (coretest): cofanie kopiowania i przenoszenia, sortowanie zapamiętane dla folderów.</summary>
public sealed class RecoveredTransferTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("e3k-undo-").FullName;
    readonly string A, B;

    public RecoveredTransferTests()
    {
        A = Path.Combine(_root, "A");
        B = Path.Combine(_root, "B");
        Directory.CreateDirectory(A);
        Directory.CreateDirectory(B);
        File.WriteAllText(Path.Combine(A, "f1.txt"), "1");
        Directory.CreateDirectory(Path.Combine(A, "sub"));
        File.WriteAllText(Path.Combine(A, "sub", "s.txt"), "s");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    static TransferResult Exec(IEnumerable<string> sources, string target, bool move) =>
        Transfer.Execute(Transfer.Plan(sources, target, move, default), null, default);

    [Fact]
    public void Move_file_and_folder_then_undo()
    {
        var res = Exec(new[] { Path.Combine(A, "f1.txt"), Path.Combine(A, "sub") }, B, true);
        Assert.Equal(2, res.Done);
        Assert.Equal(2, res.Completed.Count);
        Assert.True(File.Exists(Path.Combine(B, "f1.txt")));
        Assert.True(Directory.Exists(Path.Combine(B, "sub")));
        var u = Transfer.Undo(true, res.Completed);
        Assert.Equal(2, u.Done);
        Assert.True(File.Exists(Path.Combine(A, "f1.txt")));
        Assert.True(File.Exists(Path.Combine(A, "sub", "s.txt")));
        Assert.False(File.Exists(Path.Combine(B, "f1.txt")));
        Assert.False(Directory.Exists(Path.Combine(B, "sub")));
    }

    [Fact]
    public void Undo_move_with_occupied_source_name_reports_error_and_loses_nothing()
    {
        var res = Exec(new[] { Path.Combine(A, "f1.txt") }, B, true);
        File.WriteAllText(Path.Combine(A, "f1.txt"), "new");
        var u = Transfer.Undo(true, res.Completed);
        Assert.Equal(0, u.Done);
        Assert.Single(u.Errors);
        Assert.Equal("new", File.ReadAllText(Path.Combine(A, "f1.txt")));
        Assert.True(File.Exists(Path.Combine(B, "f1.txt")));
    }

    [Fact]
    public void Undo_copy_removes_copies_keeps_originals()
    {
        var res = Exec(new[] { Path.Combine(A, "f1.txt"), Path.Combine(A, "sub") }, B, false);
        var u = Transfer.Undo(false, res.Completed);
        Assert.Equal(2, u.Done);
        Assert.False(File.Exists(Path.Combine(B, "f1.txt")));
        Assert.False(Directory.Exists(Path.Combine(B, "sub")));
        Assert.True(File.Exists(Path.Combine(A, "f1.txt")));
        Assert.True(File.Exists(Path.Combine(A, "sub", "s.txt")));
    }

    [Fact]
    public void Undo_copy_that_replaced_a_file_is_skipped()
    {
        File.WriteAllText(Path.Combine(B, "f1.txt"), "old");
        File.SetLastWriteTimeUtc(Path.Combine(B, "f1.txt"), DateTime.UtcNow.AddDays(-1));
        var p2 = Transfer.Plan(new[] { Path.Combine(A, "f1.txt") }, B, false, default);
        p2.Steps[0].Choice = ConflictChoice.Replace;
        var res = Transfer.Execute(p2, null, default);
        var u = Transfer.Undo(false, res.Completed);
        Assert.Equal(1, u.Skipped);
        Assert.True(File.Exists(Path.Combine(B, "f1.txt")));
    }

    [Fact]
    public void Same_folder_copy_keeps_both_and_undo_removes_only_the_copy()
    {
        var res = Exec(new[] { Path.Combine(A, "f1.txt") }, A, false);
        var copyName = res.Completed[0].Dest;
        Transfer.Undo(false, res.Completed);
        Assert.NotEqual(Path.Combine(A, "f1.txt"), copyName);
        Assert.False(File.Exists(copyName));
        Assert.True(File.Exists(Path.Combine(A, "f1.txt")));
    }

    [Fact]
    public void Merge_move_and_undo_recreates_source_folder()
    {
        Directory.CreateDirectory(Path.Combine(B, "sub"));
        File.WriteAllText(Path.Combine(B, "sub", "other.txt"), "o");
        var res = Exec(new[] { Path.Combine(A, "sub") }, B, true);
        Assert.False(Directory.Exists(Path.Combine(A, "sub")));
        Assert.True(File.Exists(Path.Combine(B, "sub", "s.txt")));
        Transfer.Undo(true, res.Completed);
        Assert.True(File.Exists(Path.Combine(A, "sub", "s.txt")));
        Assert.False(File.Exists(Path.Combine(B, "sub", "s.txt")));
        Assert.True(File.Exists(Path.Combine(B, "sub", "other.txt")));
    }

    [Fact]
    public void Sort_preferences_per_folder_and_default()
    {
        var cfg = new AppConfig();
        cfg.Normalize();
        Assert.Equal(("Modified", true), SortPrefs.For(cfg, "/home/u/X"));
        SortPrefs.Remember(cfg, "/home/u/X", "Name", false);
        Assert.Equal(("Name", false), SortPrefs.For(cfg, "/home/u/X/")); // ukośnik na końcu bez znaczenia
        Assert.Equal(("Modified", true), SortPrefs.For(cfg, "/home/u/Y"));
        SortPrefs.SetDefault(cfg, "Size", true);
        Assert.Equal(("Size", true), SortPrefs.For(cfg, "/home/u/Y"));
        Assert.Equal(("Name", false), SortPrefs.For(cfg, "/home/u/X"));
        SortPrefs.Remember(cfg, "/home/u/X", "Size", true);
        Assert.False(SortPrefs.HasOwn(cfg, "/home/u/X")); // wybór domyślnego usuwa własny wpis
        SortPrefs.Remember(cfg, "/home/u/Z", "Type", false);
        var round = JsonSerializer.Deserialize<AppConfig>(JsonSerializer.Serialize(cfg))!;
        round.Normalize();
        Assert.Equal("Size", round.DefaultSortBy);
        Assert.Equal(("Type", false), SortPrefs.For(round, "/home/u/Z"));
    }

    [Fact]
    public void Sort_preferences_invalid_and_old_config_normalized()
    {
        var bad = JsonSerializer.Deserialize<AppConfig>("""{"DefaultSortBy":"Bogus","FolderSorts":{"/q":{"By":"Bogus","Descending":true}}}""")!;
        bad.Normalize();
        Assert.Equal("Modified", bad.DefaultSortBy);
        Assert.Empty(bad.FolderSorts);
        var old = JsonSerializer.Deserialize<AppConfig>("""{"ThemeMode":"Dark"}""")!;
        old.Normalize();
        Assert.Equal("Modified", old.DefaultSortBy);
        Assert.True(old.DefaultSortDescending);
        Assert.Empty(old.FolderSorts);
    }
}
