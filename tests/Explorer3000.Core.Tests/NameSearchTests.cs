using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>Szukanie po nazwie: dowiązania w kółko, wzorce, ukryte, nieczytelne podfoldery.</summary>
public sealed class NameSearchTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("e3k-szukaj-").FullName;

    public void Dispose()
    {
        if (!OperatingSystem.IsWindows() && Directory.Exists(In("zamkniety"))) File.SetUnixFileMode(In("zamkniety"), (UnixFileMode)0b111_000_000);
        Directory.Delete(_root, true);
    }

    /// <summary>„\”, „"”, „&lt;” i „&gt;” w nazwach na Linuksie: we wzorcu Windows znaczyły co innego.</summary>
    [Fact]
    public void Characters_special_in_windows_patterns_are_literal_elsewhere()
    {
        if (OperatingSystem.IsWindows()) return;
        foreach (var name in new[] { "a\\b.txt", "a \"b\".txt", "x<y>.txt", "ab.txt", "a.b.txt" }) File.WriteAllText(Path.Combine(_root, name), "x");
        string[] Names(string text) => NameSearch.Find(_root, text, 0, default).Select(f => f.Name).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(["a\\b.txt"], Names("\\"));
        Assert.Equal(["a\\b.txt"], Names("a\\b"));
        Assert.Equal(["a \"b\".txt"], Names("\"b\""));
        Assert.Equal(["x<y>.txt"], Names("<y"));
        Assert.Equal(["x<y>.txt"], Names("x<*>.T?T"));
        Assert.Equal(["a \"b\".txt"], Names("*\""+ "*"));
    }

    string In(string rel) => Path.Combine(_root, rel.Replace('/', Path.DirectorySeparatorChar));

    void Make(string rel)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(In(rel))!);
        File.WriteAllText(In(rel), "x");
    }

    List<string> Find(string text, FileAttributes skip = 0)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20)); // pętla ma być błędem, nie zawieszeniem testów
        return NameSearch.Find(_root, text, skip, limit.Token)
            .Select(f => Path.GetRelativePath(_root, f.FullName).Replace('\\', '/')).OrderBy(x => x, StringComparer.Ordinal).ToList();
    }

    [Fact]
    public void A_link_to_the_parent_folder_does_not_loop_and_is_found_itself()
    {
        Make("a/raport.txt");
        Make("a/b/Raport 2.md");
        Directory.CreateSymbolicLink(In("a/b/raporty"), In("a"));
        Directory.CreateSymbolicLink(In("a/petla"), _root);

        Assert.Equal(new[] { "a/b/Raport 2.md", "a/b/raporty", "a/raport.txt" }, Find("raport"));
    }

    [Fact]
    public void Patterns_case_and_hidden_files()
    {
        Make("jeden.TXT");
        Make("pod/dwa.txt");
        Make("pod/trzy.md");
        Make(".ukryty/cztery.txt");
        if (OperatingSystem.IsWindows()) File.SetAttributes(In(".ukryty"), FileAttributes.Hidden | FileAttributes.Directory);

        Assert.Equal(new[] { "jeden.TXT", "pod/dwa.txt" }, Find("*.txt", FileAttributes.Hidden));
        Assert.Equal(new[] { ".ukryty/cztery.txt", "jeden.TXT", "pod/dwa.txt" }, Find("*.txt"));
        Assert.Equal(new[] { "pod/dwa.txt" }, Find("d?a.*"));
        Assert.Empty(Find("nie ma"));
    }

    [Fact]
    public void An_unreadable_subfolder_does_not_stop_the_search()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        Make("a/plik.txt");
        Make("zamkniety/plik.txt");
        Make("zzz/plik.txt");
        File.SetUnixFileMode(In("zamkniety"), UnixFileMode.None);

        Assert.Equal(new[] { "a/plik.txt", "zzz/plik.txt" }, Find("plik"));
    }

    [Fact]
    public void A_missing_start_folder_is_reported() =>
        Assert.ThrowsAny<IOException>(() => NameSearch.Find(In("nie ma"), "x", 0, CancellationToken.None).ToList());
}
