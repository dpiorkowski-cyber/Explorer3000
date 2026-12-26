using System.Diagnostics;
using System.Formats.Tar;
using System.Text;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>Pliki rzadkie w tar: pakuje systemowy GNU tar, wypakowuje program.</summary>
public sealed class SparseTarTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("e3k-rzadki-").FullName;
    readonly string _source;

    public SparseTarTests() => _source = Directory.CreateDirectory(Path.Combine(_dir, "obraz")).FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    static void Run(string cwd, string exe, params string[] args)
    {
        using var p = Process.Start(new ProcessStartInfo(exe, args) { WorkingDirectory = cwd, RedirectStandardError = true })!;
        var error = p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, error);
    }

    /// <summary>Plik 40 MiB z danymi na początku, w środku i (czasem) na końcu.</summary>
    string Sparse(string name, bool dataAtEnd)
    {
        var path = Path.Combine(_source, name);
        using var f = File.Create(path);
        var data = new byte[100_000];
        new Random(7).NextBytes(data);
        f.Write(data);
        f.Position = 20L << 20;
        f.Write(data);
        if (dataAtEnd) f.Position = (40L << 20) - 5;
        if (dataAtEnd) f.Write("konie"u8);
        else f.SetLength(40L << 20);
        return path;
    }

    async Task<string> Extract(string archive)
    {
        var target = Directory.CreateDirectory(Path.Combine(_dir, "wynik")).FullName;
        await Archives.ExtractAsync(Archives.List(archive, "").Select(e => Archives.Combine(archive, e.Key)).ToList(), target, null, default);
        return Path.Combine(target, "obraz");
    }

    [Theory]
    [InlineData("a.tar", "1.0")]
    [InlineData("a.tar.gz", "1.0")]
    [InlineData("a.tar.zst", "0.1")]
    public async Task Sparse_file_comes_back_whole_and_still_sparse(string archiveName, string version)
    {
        if (!OperatingSystem.IsLinux()) return;
        var first = Sparse("dysk ż.img", dataAtEnd: true);
        var second = Sparse("dysk 2.img", dataAtEnd: false);
        File.WriteAllText(Path.Combine(_source, "zwykły.txt"), "zwykły plik po rzadkich");
        using (File.Create(Path.Combine(_source, "sama dziura"))) { }
        using (var hole = File.OpenWrite(Path.Combine(_source, "sama dziura"))) hole.SetLength(5L << 20);
        var archive = Path.Combine(_dir, archiveName);
        Run(_dir, "tar", "--sparse", "--format=pax", "--sparse-version=" + version, "-caf", archive, "obraz");

        var inside = Archives.List(archive, "obraz");
        Assert.Equal(new[] { "dysk 2.img", "dysk ż.img", "sama dziura", "zwykły.txt" }, inside.Select(e => e.Name).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(40L << 20, inside.Single(e => e.Name == "dysk ż.img").Size);

        var result = await Extract(archive);

        foreach (var name in new[] { Path.GetFileName(first), Path.GetFileName(second), "zwykły.txt", "sama dziura" })
            Assert.True(File.ReadAllBytes(Path.Combine(_source, name)).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(result, name))), name);
        using var stat = Process.Start(new ProcessStartInfo("stat", ["-c", "%b", Path.Combine(result, "dysk ż.img")]) { RedirectStandardOutput = true })!;
        long used = 512 * long.Parse(stat.StandardOutput.ReadToEnd());
        Assert.True(used < 2 << 20, $"plik zajmuje {used} B, choć ma ok. 200 KB danych");
    }

    [Theory]
    [InlineData("0,10,5,10")] // kawałki nachodzą na siebie
    [InlineData("0,10,90,20")] // poza końcem pliku
    [InlineData("0,10,50")] // bez długości
    [InlineData("-5,10")]
    [InlineData("9223372036854775807,9223372036854775807")]
    public async Task Damaged_map_is_an_error_and_leaves_no_file(string map)
    {
        var archive = Path.Combine(_dir, "zły.tar");
        await using (var file = File.Create(archive))
        await using (var tar = new TarWriter(file))
            await tar.WriteEntryAsync(new PaxTarEntry(TarEntryType.RegularFile, "GNUSparseFile.1/x.img", new Dictionary<string, string>
            {
                ["GNU.sparse.major"] = "0", ["GNU.sparse.minor"] = "1", ["GNU.sparse.name"] = "obraz/x.img",
                ["GNU.sparse.size"] = "100", ["GNU.sparse.map"] = map,
            }) { DataStream = new MemoryStream(Encoding.ASCII.GetBytes(new string('x', 30))) });

        await Assert.ThrowsAnyAsync<Exception>(() => Extract(archive));

        Assert.Empty(Directory.EnumerateFiles(_dir, "x.img", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Archive_cut_in_the_middle_is_an_error_not_a_file_with_zeros()
    {
        if (!OperatingSystem.IsLinux()) return;
        Sparse("dysk.img", dataAtEnd: true);
        var archive = Path.Combine(_dir, "a.tar");
        Run(_dir, "tar", "--sparse", "--format=pax", "-cf", archive, "obraz");
        var keys = Archives.List(archive, "obraz").Select(e => Archives.Combine(archive, e.Key)).ToList();
        using (var f = File.OpenWrite(archive)) f.SetLength(120_000);

        await Assert.ThrowsAnyAsync<Exception>(() => Archives.ExtractAsync(keys, Directory.CreateDirectory(Path.Combine(_dir, "wynik")).FullName, null, default));

        Assert.False(File.Exists(Path.Combine(_dir, "wynik", "dysk.img")));
    }
}
