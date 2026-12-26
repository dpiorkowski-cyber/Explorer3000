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
        const string other = "/dev/shm";
        if (OperatingSystem.IsLinux() && Directory.Exists(other) && FileIdentity.Of(other, true)?.Volume != FileIdentity.Of(_src, true)?.Volume)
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
        TransferResult result;
        WriteOut.Broken.Value = true;
        try { result = Move(); }
        finally { WriteOut.Broken.Value = false; }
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
}
