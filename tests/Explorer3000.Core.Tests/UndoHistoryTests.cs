using Explorer3000.Services;
using Xunit;

namespace Explorer3000.Core.Tests;

/// <summary>Ctrl+Z po ponownym uruchomieniu programu.</summary>
public sealed class UndoHistoryTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("e3k-cofanie").FullName;
    readonly string _src, _dst;

    public UndoHistoryTests()
    {
        _src = Directory.CreateDirectory(Path.Combine(_dir, "src")).FullName;
        _dst = Directory.CreateDirectory(Path.Combine(_dir, "dst")).FullName;
    }

    public void Dispose() => Directory.Delete(_dir, true);

    string Folder => Path.Combine(_dir, "cofanie");

    string Write(string path, string text)
    {
        path = Path.Combine(_dir, path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    /// <summary>Zapis, zamknięcie programu i odczyt przez następny.</summary>
    T Restarted<T>(UndoEntry entry) where T : UndoEntry
    {
        var before = new UndoHistory(Folder);
        before.Push(entry);
        before.Flush(TimeSpan.FromSeconds(10));
        var loaded = Assert.IsType<T>(new UndoHistory(Folder).Peek());
        Assert.True(loaded.FromBefore);
        Assert.Equal(entry.When, loaded.When);
        Assert.Equal(entry.Describe(), loaded.Describe());
        return loaded;
    }

    TransferUndo Move(params string[] sources)
    {
        var plan = Transfer.Plan(sources, _dst, true, CancellationToken.None);
        var result = Transfer.Execute(plan, null, CancellationToken.None);
        Assert.Empty(result.Errors);
        return TransferUndo.Of(true, result.Completed, "dst");
    }

    [Fact]
    public void Entry_can_be_taken_out_from_under_later_ones()
    {
        var history = new UndoHistory(Folder);
        var failed = new PermissionsUndo([]);
        var later = new TrashUndo([]);
        history.Push(failed);
        history.Push(later);
        history.Remove(failed);
        history.Remove(failed); // drugi raz nic nie robi
        history.Flush(TimeSpan.FromSeconds(10));
        Assert.Same(later, history.Peek());
        Assert.Equal(1, history.Count);
        Assert.Single(Directory.GetFiles(Folder));
    }

    [Fact]
    public void Move_is_undone_after_restart_but_changed_files_stay()
    {
        var entry = Move(Write("src/a.txt", "a"), Write("src/b.txt", "b"), Path.GetDirectoryName(Write("src/F/c.txt", "c"))!);
        Thread.Sleep(20); // zegar systemu plików ma ok. 4 ms
        Write("dst/b.txt", "moja poprawka");
        var loaded = Restarted<TransferUndo>(entry);
        var left = new List<string>();
        var rest = (TransferUndo)loaded.WithoutChanged(left);
        Assert.StartsWith("b.txt", Assert.Single(left));
        Assert.Empty(Transfer.Undo(true, rest.Steps).Errors);
        Assert.Equal("a", File.ReadAllText(Path.Combine(_src, "a.txt")));
        Assert.Equal("c", File.ReadAllText(Path.Combine(_src, "F", "c.txt")));
        Assert.Equal(["b.txt"], Directory.GetFileSystemEntries(_dst).Select(Path.GetFileName));
    }

    [Fact]
    public void Copy_is_undone_after_restart_but_changed_copies_stay()
    {
        var sources = new[] { Path.GetDirectoryName(Write("src/F/a.txt", "a"))!, Write("src/b.txt", "b") };
        Write("src/F/c.txt", "c");
        var result = Transfer.Execute(Transfer.Plan(sources, _dst, false, CancellationToken.None), null, CancellationToken.None);
        var loaded = Restarted<TransferUndo>(TransferUndo.Of(false, result.Completed, "dst"));
        Thread.Sleep(20);
        Write("dst/F/c.txt", "zmienione");
        var undone = Transfer.Undo(false, ((TransferUndo)loaded.WithoutChanged([])).Steps);
        Assert.Empty(undone.Errors);
        Assert.Equal(1, undone.Kept);
        Assert.Equal(["c.txt"], Directory.GetFiles(_dst, "*", SearchOption.AllDirectories).Select(Path.GetFileName));
    }

    [Fact]
    public void Renames_and_replaced_files_survive_restart()
    {
        var steps = new List<RenameStep> { new(Write("src/1.txt", "1"), Path.Combine(_src, "a.txt")), new(Write("src/2.txt", "2"), Path.Combine(_src, "b.txt")) };
        var done = Renamer.Apply(steps).Done;
        Thread.Sleep(20);
        File.AppendAllText(Path.Combine(_src, "b.txt"), " dopisek");
        var rename = Restarted<RenameUndo>(RenameUndo.Of(done) with { After = [FileStamp.Of(Path.Combine(_src, "a.txt")), new FileStamp(1, 1, 2)] });
        var left = new List<string>();
        Assert.Equal([Path.Combine(_src, "a.txt")], ((RenameUndo)rename.WithoutChanged(left)).Done.Select(s => s.To));
        Assert.Single(left);

        var trashed = new List<TrashItem>
        {
            new("/kosz/files/a.txt", "/kosz/info/a.txt.trashinfo", Path.Combine(_src, "a.txt"), new DateTime(2026, 1, 1), "/kosz"),
            new("/kosz/files/b.txt", "/kosz/info/b.txt.trashinfo", Path.Combine(_src, "b.txt"), null, "/kosz"),
        };
        var replace = Restarted<ReplaceUndo>(new ReplaceUndo(done, trashed) { After = [FileStamp.Of(Path.Combine(_src, "a.txt")), new FileStamp(1, 1, 2)] });
        Assert.Equal(trashed, replace.Trashed);
        Assert.Equal([trashed[0]], ((ReplaceUndo)replace.WithoutChanged([])).Trashed); // miejsce b.txt jest zajęte
        Assert.Equal(trashed, Restarted<TrashUndo>(new TrashUndo(trashed)).Entries);
    }

    [Fact]
    public void Permissions_changed_later_stay()
    {
        if (OperatingSystem.IsWindows()) return;
        const UnixFileMode old = UnixFileMode.UserRead | UnixFileMode.UserWrite, now = old | UnixFileMode.GroupRead;
        var a = Write("src/a", "a");
        var b = Write("src/b", "b");
        File.SetUnixFileMode(a, now);
        File.SetUnixFileMode(b, old | UnixFileMode.UserExecute);
        var loaded = Restarted<PermissionsUndo>(new PermissionsUndo([new(a, old, now, false), new(b, old, now, false)]));
        var left = new List<string>();
        Assert.Equal([a], ((PermissionsUndo)loaded.WithoutChanged(left)).Done.Select(c => c.Path));
        Assert.Single(left);
        var shortcut = new ShortcutItem(Path.Combine(_src, "skrót"), a, FileStamp.Of(a)!.Value);
        Assert.Equal([shortcut], Restarted<ShortcutsUndo>(new ShortcutsUndo([shortcut])).Created);
    }

    [Fact]
    public void Order_limit_and_removal_survive_restart()
    {
        var history = new UndoHistory(Folder);
        for (int i = 0; i < UndoHistory.Max + 5; i++) history.Push(new TrashUndo([new("x", "y", $"/f/{i}", null, "z")]));
        Assert.Equal(UndoHistory.Max, history.Count);
        history.Pop();
        history.Push(new TrashUndo([new("x", "y", "/f/ostatni", null, "z")]));
        history.Flush(TimeSpan.FromSeconds(10));

        var next = new UndoHistory(Folder);
        Assert.Equal(UndoHistory.Max, next.Count);
        Assert.Equal("przeniesienie „ostatni” do kosza", next.Peek()!.Describe());
        next.Pop();
        Assert.Equal($"przeniesienie „{UndoHistory.Max + 3}” do kosza", next.Peek()!.Describe());
        next.Flush(TimeSpan.FromSeconds(10));
        Assert.Equal(UndoHistory.Max - 1, new UndoHistory(Folder).Count);
    }

    [Fact]
    public void Old_and_broken_files_are_dropped()
    {
        var history = new UndoHistory(Folder);
        history.Push(new TrashUndo([new("x", "y", "/f/stary", null, "z")]));
        history.Push(new TrashUndo([new("x", "y", "/f/nowy", null, "z")]));
        history.Flush(TimeSpan.FromSeconds(10));
        var files = Directory.GetFiles(Folder).Order().ToList();
        File.SetLastWriteTimeUtc(files[0], DateTime.UtcNow.AddDays(-31));
        File.WriteAllText(Path.Combine(Folder, "9999999999999999999.json.gz"), "śmieci");
        var next = new UndoHistory(Folder);
        Assert.Equal("przeniesienie „nowy” do kosza", next.Peek()!.Describe());
        Assert.Equal(1, next.Count);
        Assert.False(File.Exists(files[0]));
    }

    [Fact]
    public void Unwritable_folder_does_not_stop_the_undo()
    {
        File.WriteAllText(Folder, "to plik, nie folder");
        var history = new UndoHistory(Folder);
        history.Push(new TrashUndo([new("x", "y", "/f/a", null, "z")]));
        history.Flush(TimeSpan.FromSeconds(10));
        Assert.Equal(1, history.Count);
        Assert.False(history.Peek()!.FromBefore);
    }
}
