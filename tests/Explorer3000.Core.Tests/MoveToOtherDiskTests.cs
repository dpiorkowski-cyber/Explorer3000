using Explorer3000.Services;
using Xunit;

namespace Explorer3000.Core.Tests;

/// <summary>Przeniesienie na inny dysk usuwa oryginał dopiero, gdy kopia jest na dysku, a nie tylko w pamięci.</summary>
public sealed class MoveToOtherDiskTests : IDisposable
{
    readonly string _src = Directory.CreateTempSubdirectory("e3k-przenies").FullName;
    readonly string? _target;

    public MoveToOtherDiskTests()
    {
        string other = OperatingSystem.IsWindows() ? @"Z:\dev\shm" : "/dev/shm"; // Windows: tylko pod Wine, tam to folder Linuksa
        if (Directory.Exists(other) && FileIdentity.Of(other, true)?.Volume != FileIdentity.Of(_src, true)?.Volume)
            _target = Directory.CreateDirectory(Path.Combine(other, "e3k-" + Guid.NewGuid().ToString("N"))).FullName;
        for (int i = 0; i < 4; i++) File.WriteAllText(Path.Combine(_src, $"{i}.txt"), $"treść {i}");
        Directory.CreateDirectory(Path.Combine(_src, "F"));
        File.WriteAllText(Path.Combine(_src, "F", "w środku.txt"), "folder");
    }

    public void Dispose()
    {
        Directory.Delete(_src, true);
        if (_target != null) Directory.Delete(_target, true);
    }

    static string[] Files(string folder) => Directory.GetFiles(folder, "*", SearchOption.AllDirectories);

    TransferResult Move() => Transfer.Execute(Transfer.Plan(Directory.GetFileSystemEntries(_src), _target!, true, CancellationToken.None), null, CancellationToken.None);

    [Fact]
    public void Originals_stay_when_the_disk_does_not_take_the_data()
    {
        if (_target == null) return;
        var result = Broken(Move);
        Assert.Single(result.Errors);
        Assert.False(result.Cancelled);
        Assert.Equal(0, result.Done);
        Assert.Equal(5, Files(_src).Length);
    }

    [Fact]
    public void Everything_is_moved_and_undo_brings_it_back()
    {
        if (_target == null) return;
        var result = Move();
        Assert.Equal([], result.Errors);
        Assert.Equal(5, result.Done);
        Assert.Empty(Directory.GetFileSystemEntries(_src));
        Assert.Equal(5, Files(_target).Length);
        Assert.Equal([], Transfer.Undo(true, result.Completed).Errors);
        Assert.Equal(5, Files(_src).Length);
        Assert.Empty(Files(_target));
    }

    static T Broken<T>(Func<T> action)
    {
        WriteOut.Broken.Value = true;
        try { return action(); }
        finally { WriteOut.Broken.Value = false; }
    }

    [Fact]
    public void Undo_and_redo_keep_the_only_copy_when_the_disk_does_not_take_the_data()
    {
        if (_target == null) return;
        var moved = Move().Completed;

        var failed = Broken(() => Transfer.Undo(true, moved));
        Assert.Single(failed.Errors);
        Assert.Equal(0, failed.Done);
        Assert.Empty(failed.Completed);
        Assert.Equal(5, Files(_target).Length);
        Assert.Empty(Files(_src)); // niepewne kopie nie zostają na drodze

        var undone = Transfer.Undo(true, moved);
        Assert.Equal([], undone.Errors);
        Assert.Equal(5, Files(_src).Length);

        failed = Broken(() => Transfer.Redo(true, undone.Completed));
        Assert.Single(failed.Errors);
        Assert.Equal(0, failed.Done);
        Assert.Equal(5, Files(_src).Length);
        Assert.Equal([], Transfer.Undo(true, failed.Completed).Errors); // Ctrl+Z sprząta to, co powstało
        Assert.Empty(Files(_target));
        Assert.Equal(5, Files(_src).Length);

        var again = Transfer.Redo(true, undone.Completed);
        Assert.Equal([], again.Errors);
        Assert.Equal(moved.Select(m => (m.Source, m.Dest)), again.Completed.Select(m => (m.Source, m.Dest)));
        Assert.Empty(Files(_src));
        Assert.Equal(5, Files(_target).Length);
    }

    /// <summary>Krok zajmuje miejsce, które inny dopiero zwalnia, albo przenosi folder, z którego inny już coś zabrał.</summary>
    [Fact]
    public void Undo_and_redo_go_through_steps_that_depend_on_each_other()
    {
        if (_target == null) return;
        string A(string name) => Path.Combine(_src, name);
        string B(string name) => Path.Combine(_target!, name);
        Directory.CreateDirectory(B("inne"));
        File.WriteAllText(B(Path.Combine("inne", "0.txt")), "z drugiego dysku");
        TransferDone Step(string from, string folder)
        {
            var result = Transfer.Execute(Transfer.Plan([from], folder, true, CancellationToken.None), null, CancellationToken.None);
            Assert.Equal([], result.Errors);
            return Assert.Single(result.Completed);
        }
        var steps = new[]
        {
            Step(A("0.txt"), _target),
            Step(B(Path.Combine("inne", "0.txt")), _src),      // na miejsce po pierwszym
            Step(A("F"), _target),
            Step(A("1.txt"), B("F")),         // do przeniesionego folderu
        };

        var undone = Transfer.Undo(true, steps);
        Assert.Equal([], undone.Errors);
        Assert.Equal(4, undone.Done);
        Assert.Equal("treść 0", File.ReadAllText(A("0.txt")));
        Assert.Equal("treść 1", File.ReadAllText(A("1.txt")));
        Assert.Equal(["w środku.txt"], Directory.GetFileSystemEntries(A("F")).Select(Path.GetFileName));
        Assert.Equal([B(Path.Combine("inne", "0.txt"))], Files(_target));

        var again = Transfer.Redo(true, undone.Completed);
        Assert.Equal([], again.Errors);
        Assert.Equal(4, again.Done);
        Assert.Equal("z drugiego dysku", File.ReadAllText(A("0.txt")));
        Assert.Equal(2, Directory.GetFiles(B("F")).Length);
        Assert.Equal(3, Files(_target).Length);
    }

    /// <summary>Cofnij poznaje własną kopię po czasach i atrybutach.</summary>
    [Fact]
    public void Confirming_a_read_only_file_changes_nothing_in_it()
    {
        var file = Path.Combine(_src, "0.txt");
        File.SetAttributes(file, FileAttributes.ReadOnly | FileAttributes.Archive);
        try
        {
            var before = FileStamp.Of(file)!.Value;
            Thread.Sleep(30);
            WriteOut.Sync(file);
            Assert.True(before.Unchanged(FileStamp.Of(file)!.Value));
            Assert.True(File.GetAttributes(file).HasFlag(FileAttributes.ReadOnly));
        }
        finally { File.SetAttributes(file, FileAttributes.Normal); }
    }

    [Fact]
    public void Trash_and_deleted_versions_keep_the_original_too()
    {
        if (_target == null || !OperatingSystem.IsLinux()) return;
        string file = Path.Combine(_src, "0.txt"), back = Path.Combine(_target, "0.txt");
        var trash = new FreedesktopTrash { HomeTrash = Path.Combine(_src, "kosz"), MountRoots = () => ["/"] };
        var item = trash.MoveToTrash(file) with { OriginalPath = back };
        Broken<object?>(() =>
        {
            Assert.Throws<IOException>(() => trash.Restore(item));
            Assert.Throws<IOException>(() => Services.Sync.SyncBin.MoveToFree(Path.Combine(_src, "1.txt"), _ => back));
            return null;
        });
        Assert.False(File.Exists(back));
        Assert.True(File.Exists(item.TrashedPath));
        Assert.True(File.Exists(Path.Combine(_src, "1.txt")));
        Assert.Equal(back, trash.Restore(item));
        Assert.Equal("treść 0", File.ReadAllText(back));
        Assert.False(File.Exists(item.TrashedPath));
    }
}
