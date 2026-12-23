using System.Diagnostics;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Decyzja 10: nazwa w starym kodowaniu (CP1250) nie jest poprawnym UTF-8 - panel takich plików nie pokaże,
/// ma je policzyć. Pliki o takich nazwach tworzy powłoka (z .NET się nie da).
/// </summary>
public sealed class UnreadableNamesTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("e3k-nazwy-").FullName;

    public void Dispose()
    {
        // .NET nie usunie pliku o nieczytelnej nazwie - robi to rm.
        if (OperatingSystem.IsWindows()) Directory.Delete(_root, recursive: true);
        else Sh("rm -rf -- \"$1\"");
    }

    void Sh(string script)
    {
        var psi = new ProcessStartInfo("/bin/sh") { RedirectStandardError = true };
        foreach (var a in new[] { "-c", script, "sh", _root }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, err);
    }

    /// <summary>Jak panel: wyliczenie folderu i sprawdzenie każdej nazwy. Zwraca nazwy, które zostają na liście.</summary>
    static List<string> Listed(UnreadableNames names, string folder, bool hidden = true)
    {
        var opts = new EnumerationOptions { IgnoreInaccessible = false, AttributesToSkip = hidden ? 0 : FileAttributes.Hidden | FileAttributes.System };
        return new DirectoryInfo(folder).EnumerateFileSystemInfos("*", opts)
            .Where(f => !names.Check(f.Name, f.FullName)).Select(f => f.Name).Order(StringComparer.Ordinal).ToList();
    }

    // \277 \263 \352 = ż ł ę w CP1250; „\357\277\275” = prawdziwy znak U+FFFD zapisany w UTF-8.
    const string Make = """
        cd "$1"
        : > "$(printf 'za\277\363\263\346.txt')"
        : > "$(printf 'za\277\363\263\352.txt')"
        : > "$(printf '.ukryty\271')"
        mkdir "$(printf 'folder\271')"
        ln -s nigdzie "$(printf 'link\352')"
        : > 'zażółć.txt'
        : > "$(printf 'znak\357\277\275.txt')"
        ln -s nigdzie 'martwe'
        """;

    [Fact]
    public void Broken_names_are_counted_and_not_listed()
    {
        if (!OperatingSystem.IsLinux()) return;
        Sh(Make);
        var names = new UnreadableNames(_root);
        // Dwie nazwy CP1250 odczytują się tak samo - liczone obie. Prawdziwy znak „�” i martwe dowiązanie zostają.
        Assert.Equal(new[] { "martwe", "zażółć.txt", "znak\uFFFD.txt" }, Listed(names, _root));
        Assert.Equal(5, names.Count); // 2 pliki, ukryty, folder, dowiązanie
    }

    [Fact]
    public void Hidden_broken_names_are_counted_only_with_hidden_files_shown()
    {
        if (!OperatingSystem.IsLinux()) return;
        Sh(Make);
        var names = new UnreadableNames(_root);
        Listed(names, _root, hidden: false);
        Assert.Equal(4, names.Count);
    }

    /// <summary>Gdy tak samo odczytuje się nazwa poprawna i zepsuta, na liście jest jeden wiersz, a zepsuta się liczy.</summary>
    [Fact]
    public void Broken_name_that_reads_like_a_real_one_gives_one_row()
    {
        if (!OperatingSystem.IsLinux()) return;
        Sh("""
            cd "$1"
            : > "$(printf 'a\271')"
            : > "$(printf 'a\357\277\275')"
            """);
        var names = new UnreadableNames(_root);
        Assert.Equal(new[] { "a\uFFFD" }, Listed(names, _root));
        Assert.Equal(1, names.Count);
    }

    [Theory]
    [InlineData("nfs4")]
    [InlineData("cifs")]
    [InlineData("fuse.sshfs")]
    [InlineData("fuse.gvfsd-fuse")]
    public void Network_folders_are_not_counted(string type)
    {
        if (!OperatingSystem.IsLinux()) return;
        Sh(Make);
        var names = new UnreadableNames(_root, () => [new MountEntry("/", "ext4"), new MountEntry(_root, type)]);
        Assert.Equal(8, Listed(names, _root).Count);
        Assert.Equal(0, names.Count);
    }

    /// <summary>Folder otwarty przez dowiązanie prowadzące na udział sieciowy też jest udziałem.</summary>
    [Fact]
    public void Link_to_a_network_folder_is_not_counted()
    {
        if (!OperatingSystem.IsLinux()) return;
        Sh("mkdir \"$1/udzial\" && ln -s udzial \"$1/skrot\" && : > \"$1/udzial/$(printf 'a\\271')\"");
        var share = Path.Combine(_root, "udzial");
        var names = new UnreadableNames(Path.Combine(_root, "skrot"), () => [new MountEntry("/", "ext4"), new MountEntry(share, "cifs")]);
        Listed(names, share);
        Assert.Equal(0, names.Count);
    }

    /// <summary>Tabela montowań nie jest czytana, gdy w folderze nie ma podejrzanej nazwy (duże foldery).</summary>
    [Fact]
    public void Ordinary_names_cost_no_disk_reads()
    {
        var names = new UnreadableNames(_root, () => throw new InvalidOperationException("odczyt montowań"));
        for (int i = 0; i < 100_000; i++) Assert.False(names.Check($"plik {i}.txt", "/nie/ma/takiego"));
        Assert.Equal(0, names.Count);
    }

    [Theory]
    [InlineData(1, "1 plik z nieczytelną nazwą")]
    [InlineData(3, "3 pliki z nieczytelną nazwą")]
    [InlineData(5, "5 plików z nieczytelną nazwą")]
    public void Text_in_the_pane(int count, string expected) => Assert.Equal(expected, UnreadableNames.Text(count));
}
