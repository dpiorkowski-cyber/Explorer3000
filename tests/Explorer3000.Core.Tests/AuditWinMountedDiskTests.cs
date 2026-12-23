using System.Diagnostics;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Windows: dysk podłączony w folderze (Zarządzanie dyskami, „zamontuj w pustym folderze”). Wolumin w teście nie istnieje:
/// liczy się sam punkt montowania, a błąd w usuwaniu nie ma czego skasować.
/// </summary>
public sealed class AuditWinMountedDiskTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("e3k-mount").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    string FolderWithDisk()
    {
        var folder = Path.Combine(_dir, "F");
        Directory.CreateDirectory(Path.Combine(folder, "głębiej"));
        File.WriteAllText(Path.Combine(folder, "plik.txt"), "plik");
        var mount = Path.Combine(folder, "głębiej", "dysk");
        using var p = Process.Start(new ProcessStartInfo("cmd.exe",
            $"/c mklink /J \"{mount}\" \"\\\\?\\Volume{{e3000000-0000-0000-0000-000000000001}}\\\"") { UseShellExecute = false })!;
        p.WaitForExit();
        Assert.True((File.GetAttributes(mount) & FileAttributes.ReparsePoint) != 0);
        return folder;
    }

    [Fact]
    public void Folder_with_a_mounted_disk_is_recognized()
    {
        if (!OperatingSystem.IsWindows()) return;
        var folder = FolderWithDisk();
        var mount = Path.Combine(folder, "głębiej", "dysk");
        Assert.Equal(mount, Assert.Single(MountedDisks.Inside(folder)).Path);
        Assert.True(MountedDisks.IsMountPoint(mount));
        Assert.False(MountedDisks.IsMountPoint(folder));
    }

    [Fact]
    public void Deleting_forever_refuses_a_folder_with_a_mounted_disk()
    {
        if (!OperatingSystem.IsWindows()) return;
        var folder = FolderWithDisk();
        var error = Assert.Single(PermanentDelete.Delete([folder]));
        Assert.Contains("dysk", error);
        Assert.True(File.Exists(Path.Combine(folder, "plik.txt")));
        Assert.True((File.GetAttributes(Path.Combine(folder, "głębiej", "dysk")) & FileAttributes.ReparsePoint) != 0);
    }
}
