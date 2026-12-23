using System.Runtime.Versioning;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>„Napraw uprawnienia…”: pliki skopiowane dawniej z dysku bez uprawnień (NTFS, FAT, exFAT).</summary>
[SupportedOSPlatform("linux")]
public sealed class PermissionRepairTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("e3k-repair-").FullName;
    public void Dispose() => Directory.Delete(_root, recursive: true);

    string P(string relative) => Path.Combine(_root, relative);
    static UnixFileMode Octal(string s) => (UnixFileMode)Convert.ToInt32(s, 8);
    static string ModeOf(string path) => Convert.ToString((int)File.GetUnixFileMode(path), 8);

    string Write(string relative, string text, string mode)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(P(relative))!);
        File.WriteAllText(P(relative), text);
        File.SetUnixFileMode(P(relative), Octal(mode));
        return P(relative);
    }

    static RepairPlan Plan(string path, bool opened = false) => PermissionRepair.Plan([path], opened, CancellationToken.None);

    [Theory]
    [InlineData("755", false, false, "022", "644")]
    [InlineData("755", false, true, "022", "755")]
    [InlineData("755", true, false, "022", "755")]
    [InlineData("777", false, false, "022", "644")]
    [InlineData("777", false, true, "022", "755")]
    [InlineData("777", true, false, "022", "755")]
    [InlineData("700", false, false, "022", "600")]
    [InlineData("664", false, false, "022", "664")] // świadomy zapis dla grupy zostaje
    [InlineData("600", false, false, "022", "600")]
    [InlineData("1777", true, false, "022", "1777")] // wspólny folder jak /tmp
    [InlineData("2775", true, false, "022", "2775")]
    public void Only_permissions_from_the_mount_change(string mode, bool dir, bool runnable, string umask, string expected) =>
        Assert.Equal(Octal(expected), PermissionRepair.Repaired(Octal(mode), dir, runnable, Octal(umask)));

    [Fact]
    public void Repairs_a_tree_and_undo_brings_everything_back()
    {
        if (OperatingSystem.IsWindows()) return;
        var photo = Write("kopia/zdjęcia/a.jpg", "obraz", "755");
        var empty = Write("kopia/pusty", "", "755");
        var script = Write("kopia/run.sh", "#!/bin/sh\n", "755");
        var plain = Write("kopia/bez-naglowka.sh", "echo a\n", "755");
        var launcher = Write("kopia/skrót.desktop", "[Desktop Entry]\n", "755");
        var program = Write("kopia/prog", "\u007fELF....", "755");
        var secret = Write("kopia/klucz", "x", "600");
        foreach (var folder in new[] { "kopia", "kopia/zdjęcia" }) File.SetUnixFileMode(P(folder), Octal("755"));
        var plan = Plan(P("kopia"));
        Assert.Empty(plan.Errors);
        Assert.Equal(4, plan.Programs);
        Assert.Equal(new[] { photo, empty }.Order(), plan.Changes.Select(c => c.Path).Order());

        var (done, errors) = PermissionRepair.Apply(plan.Changes, CancellationToken.None);
        Assert.Empty(errors);
        Assert.Equal(2, done.Count);
        Assert.Equal("644", ModeOf(photo));
        Assert.Equal("644", ModeOf(empty));
        foreach (var kept in new[] { script, plain, launcher, program, P("kopia"), P("kopia/zdjęcia") }) Assert.Equal("755", ModeOf(kept));
        Assert.Equal("600", ModeOf(secret));
        Assert.Empty(Plan(P("kopia")).Changes);

        var undone = PermissionRepair.Apply(done.Select(c => c.Reversed).ToList(), CancellationToken.None);
        Assert.Equal(2, undone.Done.Count);
        Assert.Equal("755", ModeOf(photo));
    }

    [Fact]
    public void Links_are_not_followed()
    {
        if (OperatingSystem.IsWindows()) return;
        var outside = Write("poza/a.jpg", "obraz", "755");
        Directory.CreateDirectory(P("kopia"));
        File.CreateSymbolicLink(P("kopia/plik"), outside);
        Directory.CreateSymbolicLink(P("kopia/folder"), P("poza"));
        Assert.Empty(Plan(P("kopia")).Changes);
        Assert.Empty(Plan(P("kopia/folder")).Changes);  // zaznaczone dowiązanie
        Assert.Empty(Plan(P("kopia/plik")).Changes);
        Assert.Single(Plan(P("kopia/folder"), opened: true).Changes); // folder otwarty przez dowiązanie
    }

    [Fact]
    public void Apply_leaves_what_changed_after_the_preview()
    {
        if (OperatingSystem.IsWindows()) return;
        var a = Write("a", "x", "755");
        var b = Write("b", "x", "755");
        var c = Write("c", "x", "755");
        var target = Write("cel", "x", "755");
        var changes = new[] { a, b, c }.SelectMany(p => Plan(p).Changes).ToList();
        File.SetUnixFileMode(a, Octal("700"));
        File.Delete(b);
        File.Delete(c);
        File.CreateSymbolicLink(c, target);
        var (done, errors) = PermissionRepair.Apply(changes, CancellationToken.None);
        Assert.Empty(done);
        Assert.Empty(errors);
        Assert.Equal("700", ModeOf(a));
        Assert.Equal("755", ModeOf(target));
    }

    [Fact]
    public void Unreadable_folder_is_reported_and_the_rest_is_repaired()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        var photo = Write("kopia/a.jpg", "obraz", "755");
        Write("kopia/zamknięty/b.jpg", "obraz", "755");
        File.SetUnixFileMode(P("kopia/zamknięty"), Octal("000"));
        try
        {
            var plan = Plan(P("kopia"));
            Assert.Equal(photo, Assert.Single(plan.Changes).Path);
            Assert.Contains("zamknięty", Assert.Single(plan.Errors));
        }
        finally { File.SetUnixFileMode(P("kopia/zamknięty"), Octal("755")); }
    }

    [Fact]
    public void A_mounted_disk_inside_is_left_alone()
    {
        if (Environment.GetEnvironmentVariable("E3K_MOUNTED_DIR") is not { Length: > 0 } tree) return;
        var inside = Path.Combine(tree, "Serwery", "nas", "naprawa.jpg");
        var beside = Path.Combine(tree, "Serwery", "naprawa.jpg");
        foreach (var file in new[] { inside, beside })
        {
            File.WriteAllText(file, "obraz");
            File.SetUnixFileMode(file, Octal("755"));
        }
        try
        {
            Assert.Equal(beside, Assert.Single(Plan(Path.Combine(tree, "Serwery")).Changes).Path);
            Assert.Single(Plan(Path.Combine(tree, "Serwery", "nas")).Changes); // dysk wskazany wprost
        }
        finally
        {
            File.Delete(inside);
            File.Delete(beside);
        }
    }

    [Theory]
    [InlineData("755", "rwxr-xr-x")]
    [InlineData("644", "rw-r--r--")]
    [InlineData("601", "rw------x")]
    public void Text_like_ls(string mode, string text) => Assert.Equal(text, PermissionRepair.Text(Octal(mode)));
}
