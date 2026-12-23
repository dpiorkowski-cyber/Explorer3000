using System.Diagnostics;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>Archiwa jak foldery: tar.gz tworzony systemowym tar (jak paczki z internetu na Linuksie).</summary>
public sealed class ArchivesTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("e3k-arc-").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    private string MakeTarGz() => MakeTar("paczka.tar.gz", "-czf");

    private string MakeTar(string fileName, params string[] flags)
    {
        var src = Path.Combine(_dir, "src");
        Directory.CreateDirectory(Path.Combine(src, "paczka", "bin"));
        File.WriteAllText(Path.Combine(src, "paczka", "zażółć.txt"), "gęślą jaźń");
        var exe = Path.Combine(src, "paczka", "bin", "uruchom.sh");
        File.WriteAllText(exe, "#!/bin/sh\necho ok\n");
        File.SetUnixFileMode(exe, (UnixFileMode)0b111_101_101);
        File.CreateSymbolicLink(Path.Combine(src, "paczka", "skrot.sh"), "bin/uruchom.sh");
        File.CreateSymbolicLink(Path.Combine(src, "paczka", "ucieczka"), "../../../../etc/passwd");
        var tgz = Path.Combine(_dir, fileName);
        if (File.Exists(tgz)) return tgz;
        var psi = new ProcessStartInfo("tar") { WorkingDirectory = src };
        foreach (var a in flags.Append(tgz).Append("paczka")) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
        return tgz;
    }

    /// <summary>
    /// Zgłoszenie 2026-12-22: przeniesienie wielu plików z Pobranych odmawiało, bo jeden z nich był archiwum, a błąd
    /// wskazywał pierwszy zwykły plik (.md). Plik archiwum w zwykłym folderze to element jak każdy inny.
    /// </summary>
    [Theory]
    [InlineData("paczka.zip")]
    [InlineData("paczka.7z")]
    [InlineData("paczka.tar.gz")]
    [InlineData("PACZKA.ZIP")]
    public void Archive_file_itself_is_an_ordinary_item(string name)
    {
        var zip = Path.Combine(_dir, name);
        File.WriteAllText(zip, "x");
        Assert.True(Archives.IsInside(zip));  // jako folder: korzeń archiwum
        Assert.False(Archives.IsEntry(zip));  // jako element listy: zwykły plik
        Assert.False(Archives.IsEntry(zip + "/"));
        Assert.True(Archives.IsEntry(Archives.Combine(zip, "folder/plik.txt")));
        Assert.True(Archives.IsEntry(Archives.Combine(zip, "w-srodku.zip"))); // archiwum w archiwum
        Assert.False(Archives.IsEntry(Path.Combine(_dir, "notatki.md")));
    }

    [Fact]
    public void Folder_named_like_archive_is_not_an_archive()
    {
        var dir = Directory.CreateDirectory(Path.Combine(_dir, "kopia.zip")).FullName;
        File.WriteAllText(Path.Combine(dir, "a.txt"), "x");
        Assert.False(Archives.IsInside(dir));
        Assert.False(Archives.IsEntry(Path.Combine(dir, "a.txt")));
    }

    [Fact]
    public void Dragging_archive_file_moves_like_other_files()
    {
        var zip = Path.Combine(_dir, "paczka.zip");
        var md = Path.Combine(_dir, "notatki.md");
        File.WriteAllText(zip, "x");
        File.WriteAllText(md, "x");
        var target = Directory.CreateDirectory(Path.Combine(_dir, "cel")).FullName;
        Assert.False(PathUtil.DragCopiesByDefault([md, zip], target));
        Assert.True(PathUtil.DragCopiesByDefault([Archives.Combine(zip, "a.txt")], target)); // z wnętrza tylko kopia
    }

    [Fact]
    public async Task TarZst_lists_and_extracts()
    {
        if (OperatingSystem.IsWindows()) return;
        var zst = MakeTar("paczka.tar.zst", "--zstd", "-cf");
        Assert.True(Archives.CanBrowse(zst));
        Assert.Contains(Archives.List(zst, "paczka"), e => e.Name == "zażółć.txt");
        var target = Path.Combine(_dir, "zst");
        Directory.CreateDirectory(target);
        await Archives.ExtractAsync([Archives.Combine(zst, "paczka")], target, null, CancellationToken.None);
        Assert.Equal("gęślą jaźń", File.ReadAllText(Path.Combine(target, "paczka", "zażółć.txt")));
    }

    [Fact]
    public void TarGz_lists_folders_and_polish_names()
    {
        var tgz = MakeTarGz();
        var top = Archives.List(tgz, "");
        Assert.Contains(top, e => e.Name == "paczka" && e.IsDirectory);
        var inner = Archives.List(tgz, "paczka");
        Assert.Contains(inner, e => e.Name == "zażółć.txt" && !e.IsDirectory);
        Assert.Contains(inner, e => e.Name == "bin" && e.IsDirectory);
    }

    [Fact]
    public async Task TarGz_extracts_content()
    {
        var tgz = MakeTarGz();
        var target = Path.Combine(_dir, "out");
        Directory.CreateDirectory(target);
        await Archives.ExtractAsync([Archives.Combine(tgz, "paczka")], target, null, CancellationToken.None);
        Assert.Equal("gęślą jaźń", File.ReadAllText(Path.Combine(target, "paczka", "zażółć.txt")));
        Assert.True(File.Exists(Path.Combine(target, "paczka", "bin", "uruchom.sh")));
    }

    [Fact]
    public async Task TarGz_symlinks_inside_kept_escaping_skipped()
    {
        if (OperatingSystem.IsWindows()) return;
        var tgz = MakeTarGz();
        var target = Path.Combine(_dir, "out");
        Directory.CreateDirectory(target);
        await Archives.ExtractAsync([Archives.Combine(tgz, "paczka")], target, null, CancellationToken.None);
        Assert.Equal("bin/uruchom.sh", new FileInfo(Path.Combine(target, "paczka", "skrot.sh")).LinkTarget);
        var escape = Path.Combine(target, "paczka", "ucieczka");
        Assert.False(File.Exists(escape) || new FileInfo(escape).LinkTarget != null);
    }

    [Fact]
    public async Task TarGz_keeps_executable_bit()
    {
        if (OperatingSystem.IsWindows()) return;
        var tgz = MakeTarGz();
        var target = Path.Combine(_dir, "out");
        Directory.CreateDirectory(target);
        await Archives.ExtractAsync([Archives.Combine(tgz, "paczka")], target, null, CancellationToken.None);
        var mode = File.GetUnixFileMode(Path.Combine(target, "paczka", "bin", "uruchom.sh"));
        Assert.True(mode.HasFlag(UnixFileMode.UserExecute), $"tryb po wypakowaniu: {mode}");
    }
}

public sealed class ArchiveModeTests
{
    [Theory]
    [InlineData(0x1ED, 0x1ED)]                 // tar 755
    [InlineData(0x81ED << 16, 0x1ED)]          // zip z Uniksa: S_IFREG|755 w górnych bitach
    [InlineData(0xDED, 0x1ED)]                 // setuid/setgid odcięte
    [InlineData(0x124, 0x1A4)]                 // 444 → właściciel może zapisać (644)
    public void Unix_mode_from_entry(int attrib, int expected)
    {
        if (OperatingSystem.IsWindows()) return;
        Assert.Equal((UnixFileMode)expected, Explorer3000.Services.Archives.UnixMode(attrib));
    }

    [Theory]
    [InlineData(0x20)]   // DOS „archiwalny”
    [InlineData(0x10)]   // DOS folder
    [InlineData(0)]
    public void Dos_attributes_are_not_unix_modes(int attrib) =>
        Assert.Null(Explorer3000.Services.Archives.UnixMode(attrib));
}
