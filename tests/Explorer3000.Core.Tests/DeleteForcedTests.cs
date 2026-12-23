using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>Trwałe usunięcie folderu z częścią „tylko do odczytu”: albo znika całość, albo nic.</summary>
public sealed class DeleteForcedTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("e3k-usun-").FullName;

    public void Dispose()
    {
        if (OperatingSystem.IsWindows() || !Directory.Exists(_root)) return;
        Writable(new DirectoryInfo(_root));
        try { Directory.Delete(_root, true); } catch { }

        static void Writable(DirectoryInfo d)
        {
            try { File.SetUnixFileMode(d.FullName, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); } catch { }
            foreach (var sub in d.EnumerateDirectories()) if (sub.LinkTarget == null) Writable(sub);
        }
    }

    string Make(string rel, UnixFileMode? mode = null)
    {
        var dir = Path.Combine(_root, rel);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "plik.txt"), "x");
        if (mode is { } m && !OperatingSystem.IsWindows()) File.SetUnixFileMode(dir, m);
        return dir;
    }

    [Fact]
    public void Own_read_only_and_unreadable_folders_are_deleted_without_following_links()
    {
        if (!OperatingSystem.IsLinux() || Environment.IsPrivilegedProcess) return;
        var outside = Make("poza", UnixFileMode.UserRead | UnixFileMode.UserExecute);
        Make("cel/a");
        Directory.CreateSymbolicLink(Path.Combine(_root, "cel/a/skrot"), outside);
        Make("cel/tylko-odczyt/glebiej", UnixFileMode.UserRead | UnixFileMode.UserExecute);
        File.SetUnixFileMode(Path.Combine(_root, "cel/tylko-odczyt"), UnixFileMode.UserRead | UnixFileMode.UserExecute);
        Make("cel/zamkniety", UnixFileMode.None);

        TreeDelete.DeleteForced(Path.Combine(_root, "cel"));

        Assert.False(Directory.Exists(Path.Combine(_root, "cel")));
        Assert.True(File.Exists(Path.Combine(outside, "plik.txt")));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserExecute, File.GetUnixFileMode(outside));
    }

    [Fact]
    public void Nothing_is_deleted_when_the_parent_does_not_allow_it()
    {
        if (!OperatingSystem.IsLinux() || Environment.IsPrivilegedProcess) return;
        Make("nadrzedny/cel/srodek");
        var parent = Path.Combine(_root, "nadrzedny");
        File.SetUnixFileMode(parent, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        Assert.Throws<UnauthorizedAccessException>(() => TreeDelete.DeleteForced(Path.Combine(parent, "cel")));

        Assert.True(File.Exists(Path.Combine(parent, "cel/srodek/plik.txt")));
    }
}
