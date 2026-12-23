using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

public sealed class ExecutablesTests
{
    static byte[] Elf(bool appImage) =>
    [0x7F, (byte)'E', (byte)'L', (byte)'F', 2, 1, 1, 0, appImage ? (byte)'A' : (byte)0, appImage ? (byte)'I' : (byte)0, appImage ? (byte)2 : (byte)0, 0];

    [Fact]
    public void Detects_by_content()
    {
        Assert.Equal(ExecKind.Program, Executables.Detect(Elf(false), "program"));
        Assert.Equal(ExecKind.AppImage, Executables.Detect(Elf(true), "Narzędzie-x86_64"));
        Assert.Equal(ExecKind.AppImage, Executables.Detect(Elf(false), "Stary.AppImage"));
        Assert.Equal(ExecKind.Script, Executables.Detect("#!/bin/bash\n"u8, "skrypt"));
        Assert.Equal(ExecKind.None, Executables.Detect("tekst"u8, "plik.sh"));
        Assert.Equal(ExecKind.None, Executables.Detect([], "pusty"));
    }

    [Fact]
    public void Make_executable_follows_read_bits()
    {
        if (OperatingSystem.IsWindows()) return;
        var f = Path.GetTempFileName();
        try
        {
            File.SetUnixFileMode(f, (UnixFileMode)0b110_100_000); // 640
            Assert.False(Executables.IsExecutable(f));
            Executables.MakeExecutable(f);
            Assert.Equal((UnixFileMode)0b111_101_000, File.GetUnixFileMode(f)); // 750
            Assert.True(Executables.IsExecutable(f));
        }
        finally { File.Delete(f); }
    }

    [Fact]
    public void Fuse2_error_is_recognized()
    {
        Assert.Equal("fuse2", Executables.AppImageHint("dlopen(): error loading libfuse.so.2\n\nAppImages require FUSE to run."));
        Assert.Null(Executables.AppImageHint("Segmentation fault"));
    }
}
