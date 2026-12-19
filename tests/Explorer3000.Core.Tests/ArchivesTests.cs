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
