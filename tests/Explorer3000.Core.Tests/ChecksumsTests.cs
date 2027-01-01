using System.Diagnostics;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

public sealed class ChecksumsTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("e3k-sumy-").FullName;
    const string Empty = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855"; // SHA-256 pustego pliku

    public void Dispose() => Directory.Delete(_root, recursive: true);

    string Write(string name, string text)
    {
        var path = Path.Combine(_root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    static (int Code, string Out) Run(string dir, string program, params string[] args)
    {
        using var p = Process.Start(new ProcessStartInfo(program, args) { WorkingDirectory = dir, RedirectStandardOutput = true, RedirectStandardError = true, Environment = { ["LC_ALL"] = "C.UTF-8" } })!;
        var text = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, text);
    }

    // Od Ubuntu 25.10 sha256sum to domyślnie uutils, które nie czyta wpisów z ukośnikiem na początku (nowa linia albo „\” w nazwie),
    // nawet z własnej listy. Wersja GNU leży tam obok z przedrostkiem gnu i to z nią porównujemy.
    static string Gnu(string program) => File.Exists("/usr/bin/gnu" + program) ? "gnu" + program : program;

    [Theory]
    [InlineData("SHA256SUMS", true)]
    [InlineData("SHA256SUMS (2)", true)]
    [InlineData("sha512sum.txt", true)]
    [InlineData("MD5SUMS", true)]
    [InlineData("CHECKSUM", true)]
    [InlineData("checksums.txt", true)]
    [InlineData("cachyos.iso.sha256", true)]
    [InlineData("x.MD5", true)]
    [InlineData("sumy.txt", false)]
    [InlineData("sha256sum.exe", false)]
    [InlineData("SHA256SUMS.gpg", false)]
    public void List_names(string name, bool expected) => Assert.Equal(expected, Checksums.IsList(name));

    [Fact]
    public void Formats_met_in_the_wild()
    {
        var entries = Checksums.Parse(
        [
            "-----BEGIN PGP SIGNED MESSAGE-----", "Hash: SHA256", "",
            "# Fedora-Workstation.iso: 2 bytes",
            $"SHA256 (Fedora (1).iso) = {Empty}",
            $"{Empty} *ubuntu.iso\r",
            $"{Empty}   zaczyna się spacją",
            $"{Empty.ToUpperInvariant()}\tz tabulatorem",
            $"\\{Empty}  nowa\\nlinia i \\\\ukośnik",
            $"{Empty}  ./w folderze/plik",
            "d41d8cd98f00b204e9800998ecf8427e  md5",
            "abc123  za krótka suma",
            "zwykły tekst",
            "-----BEGIN PGP SIGNATURE-----", $"{Empty}  z podpisu", "-----END PGP SIGNATURE-----",
        ], "SHA256SUMS");

        Assert.Equal(["Fedora (1).iso", "ubuntu.iso", " zaczyna się spacją", "z tabulatorem", "nowa\nlinia i \\ukośnik", "w folderze/plik", "md5"], entries.Select(e => e.Name));
        Assert.All(entries.SkipLast(1), e => Assert.Equal(Empty, e.Hash));
    }

    [Fact]
    public void Hash_alone_belongs_to_the_file_next_to_it()
    {
        Assert.Equal([new ChecksumEntry("system.iso", Empty)], Checksums.Parse([Empty], "system.iso.sha256"));
        Assert.Empty(Checksums.Parse([Empty], "SHA256SUMS")); // nie wiadomo, czego dotyczy
        Assert.Empty(Checksums.Parse(["notatki"], "checksums.txt"));
    }

    [Fact]
    public void Verify_tells_what_changed()
    {
        Write("dobry", "");
        Write("folder/zmieniony", "x");
        Write("folder/nowy", "x");
        var list = Write("SHA256SUMS", $"{Empty}  dobry\n{Empty}  folder/zmieniony\n{Empty}  brakujący\n{Empty}  folder\\z-windows\n");
        Write("folder/z-windows", "");
        var seen = new List<ChecksumProgress>();

        var rows = Checksums.Verify(list, Checksums.Load(list), new Now(seen.Add), default);

        Assert.Equal(
            [("dobry", ChecksumState.Ok), ("folder/zmieniony", ChecksumState.Different), ("brakujący", ChecksumState.Missing),
             ("folder\\z-windows", ChecksumState.Ok), ("folder/nowy", ChecksumState.Unlisted)],
            rows.Select(r => (r.Name, r.State)));
        Assert.Equal("Nie wszystko się zgadza.", Checksums.Summary(rows));
        Assert.Equal(seen[^1].BytesTotal, seen[^1].BytesDone);
    }

    [Theory]
    [InlineData(ChecksumState.Different, "Pobierz go")]
    [InlineData(ChecksumState.Error, "dymek")]
    [InlineData(ChecksumState.Missing, "w tym samym folderze")]
    [InlineData(ChecksumState.Ok, null)]
    [InlineData(ChecksumState.Unlisted, null)]
    public void Advice_says_what_to_do(ChecksumState state, string? expected)
    {
        var advice = Checksums.Advice([new ChecksumRow("a", "/a", ChecksumState.Ok, 0, null), new ChecksumRow("b", "/b", state, 0, null)]);
        if (expected == null) Assert.Null(advice);
        else Assert.Contains(expected, advice);
    }

    [Fact]
    public void Unreadable_and_special_files_do_not_stop_the_check()
    {
        if (!OperatingSystem.IsLinux() || Environment.IsPrivilegedProcess) return;
        Run(_root, "mkfifo", "potok"); // czytanie czekałoby bez końca
        File.SetUnixFileMode(Write("tajny", "x"), UnixFileMode.None);
        Write("dobry", "");
        var list = Write("lista.sha256", $"{Empty}  potok\n{Empty}  tajny\n{Empty}  dobry\n");
        Assert.Equal([ChecksumState.Error, ChecksumState.Error, ChecksumState.Ok], Checksums.Verify(list, Checksums.Load(list), null, default).Select(r => r.State));
    }

    [Fact]
    public void Created_list_is_accepted_by_sha256sum_and_back()
    {
        if (!OperatingSystem.IsLinux()) return;
        Write("zdjęcia/a b.jpg", "1");
        Write("zdjęcia/z\nnową\\linią.jpg", "2");
        Write("zdjęcia/ spacja", "3");
        Write("zdjęcia/w środku/plik", "");
        File.CreateSymbolicLink(Path.Combine(_root, "zdjęcia", "skrót"), "a b.jpg");
        var folder = Path.Combine(_root, "zdjęcia");

        var list = Checksums.ListPathFor([folder]);
        var made = Checksums.Create([folder], list, null, default);

        Assert.Equal(Path.Combine(folder, "SHA256SUMS"), list);
        Assert.Equal((4, 0), (made.Files, made.Errors.Count));
        var check = Run(folder, Gnu("sha256sum"), "-c", "--strict", "SHA256SUMS");
        Assert.True(check.Code == 0, check.Out);
        Assert.All(Checksums.Verify(list, Checksums.Load(list), null, default), r => Assert.Equal(ChecksumState.Ok, r.State));

        // W drugą stronę: lista z sha256sum, md5sum i zapis BSD.
        foreach (var (program, args) in new[] { ("sha256sum", ""), ("md5sum", ""), ("sha512sum", "--tag") })
        {
            var real = Path.Combine(_root, program + ".txt");
            File.WriteAllText(real, Run(_root, "sh", "-c", $"find zdjęcia -type f ! -name SHA256SUMS -exec {Gnu(program)} {args} {{}} +").Out);
            var rows = Checksums.Verify(real, Checksums.Load(real), null, default).Where(r => r.State != ChecksumState.Unlisted).ToList();
            Assert.Equal(4, rows.Count);
            Assert.All(rows, r => Assert.Equal(ChecksumState.Ok, r.State));
        }
    }

    [Fact]
    public void New_list_never_replaces_the_old_one()
    {
        var a = Write("a", "1");
        var b = Write("b", "2");
        Assert.Equal(a + ".sha256", Checksums.ListPathFor([a]));
        Checksums.Create([a, b], Checksums.ListPathFor([a, b]), null, default);
        Assert.Equal(Path.Combine(_root, "SHA256SUMS (2)"), Checksums.ListPathFor([a, b]));
        Assert.Throws<IOException>(() => Checksums.Create([a], Path.Combine(_root, "SHA256SUMS"), null, default));
        Assert.Equal(2, Checksums.Load(Path.Combine(_root, "SHA256SUMS")).Count);
        Assert.Equal(3, Directory.GetFiles(_root).Length); // po odmowie nie zostaje plik tymczasowy
    }

    [Fact]
    public void Cancelled_list_leaves_nothing()
    {
        var a = Write("a", "1");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => Checksums.Create([a], a + ".sha256", null, cts.Token));
        Assert.Equal([a], Directory.GetFiles(_root));
    }

    sealed class Now(Action<ChecksumProgress> action) : IProgress<ChecksumProgress>
    {
        public void Report(ChecksumProgress value) => action(value);
    }
}
