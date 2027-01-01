using System.Diagnostics;
using System.IO.Compression;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

/// <summary>Pakowanie i wypakowywanie w oknie operacji: postęp, przerwanie, rozmiary i kompresja tylko tam, gdzie coś daje.</summary>
public sealed class PackingTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("e3k-pack-").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    string P(params string[] parts) => Path.Combine(parts.Prepend(_dir).ToArray());

    static byte[] Film(int size, int seed = 1)
    {
        var data = new byte[size];
        new Random(seed).NextBytes(data);
        return data;
    }

    static byte[] Text(int size) => System.Text.Encoding.UTF8.GetBytes(string.Concat(Enumerable.Range(0, size / 20 + 1).Select(i => $"wiersz numer {i,6}\n")))[..size];

    /// <summary>Postęp zapisywany od razu, w wątku pracy (<see cref="Progress{T}"/> oddaje go z opóźnieniem).</summary>
    sealed class Seen(Action<SyncProgress>? each = null) : IProgress<SyncProgress>
    {
        public readonly List<SyncProgress> All = [];
        public void Report(SyncProgress value)
        {
            All.Add(value);
            each?.Invoke(value);
        }
    }

    static bool Has(string program) => !OperatingSystem.IsWindows() && File.Exists("/usr/bin/" + program);

    static void Run(string exe, params string[] args)
    {
        using var p = Process.Start(new ProcessStartInfo(exe, args) { RedirectStandardError = true, RedirectStandardOutput = true })!;
        var err = p.StandardError.ReadToEndAsync();
        p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, exe + ": " + err.Result);
    }

    [Fact]
    public void Compression_is_decided_by_the_content_not_the_name()
    {
        static CompressionLevel Level(byte[] data)
        {
            using var s = new MemoryStream(data) { Position = 7 };
            var level = PackCompression.LevelFor(s);
            Assert.Equal(7, s.Position); // pakowanie zaczyna tam, gdzie stało
            return level;
        }
        Assert.Equal(CompressionLevel.NoCompression, Level(Film(1 << 20)));
        Assert.Equal(CompressionLevel.Optimal, Level(Text(1 << 20)));
        Assert.Equal(CompressionLevel.Optimal, Level(Film(50_000))); // mały i tak pójdzie w chwilę
        Assert.Equal(CompressionLevel.Optimal, Level([]));

        // Duży plik z losowym początkiem i pustą resztą (obraz dysku) ma się skompresować.
        var image = new byte[20 << 20];
        Film(4 << 20).CopyTo(image, 0);
        Assert.Equal(CompressionLevel.Optimal, Level(image));
        Assert.Equal(CompressionLevel.NoCompression, Level(Film(20 << 20)));
    }

    [Fact]
    public async Task Films_are_stored_and_texts_compressed()
    {
        Directory.CreateDirectory(P("src", "paczka"));
        byte[] film = Film(3 << 20), text = Text(1 << 20);
        File.WriteAllBytes(P("src", "paczka", "a-film.mkv"), film);
        File.WriteAllBytes(P("src", "paczka", "b-lista.txt"), text);
        File.WriteAllBytes(P("src", "paczka", "c-zdjęcie.jpg"), Film(1 << 20, 2));
        File.WriteAllText(P("src", "paczka", "d.txt"), "koniec");

        foreach (var format in new[] { Archives.PackFormat.Zip, Archives.PackFormat.TarGz })
        {
            var archive = P("p" + Archives.Extension(format));
            Assert.Empty(await Archives.PackAsync([P("src", "paczka")], archive, format, null, default));
            Assert.InRange(new FileInfo(archive).Length, 4 << 20, (4 << 20) + 300_000); // tekst zmalał, reszta bez narzutu

            var target = P("wynik" + Archives.Extension(format));
            Assert.Empty(await Archives.ExtractAsync([Archives.Combine(archive, "paczka")], target, null, default));
            Assert.Equal(film, File.ReadAllBytes(Path.Combine(target, "paczka", "a-film.mkv")));
            Assert.Equal(text, File.ReadAllBytes(Path.Combine(target, "paczka", "b-lista.txt")));
            Assert.Equal("koniec", File.ReadAllText(Path.Combine(target, "paczka", "d.txt")));
        }
        using (var zip = ZipFile.OpenRead(P("p.zip")))
        {
            Assert.Equal(film.Length, zip.GetEntry("paczka/a-film.mkv")!.CompressedLength);
            Assert.True(zip.GetEntry("paczka/b-lista.txt")!.CompressedLength < text.Length / 3);
        }

        // gzip złożony z kilku części i zip z plikami bez kompresji muszą czytać też inne programy.
        if (Has("gzip")) Run("gzip", "--test", P("p.tar.gz"));
        if (Has("tar"))
        {
            Directory.CreateDirectory(P("tar"));
            Run("tar", "--extract", "--gzip", "--file=" + P("p.tar.gz"), "--directory=" + P("tar"));
            Assert.Equal(film, File.ReadAllBytes(P("tar", "paczka", "a-film.mkv")));
            Assert.Equal("koniec", File.ReadAllText(P("tar", "paczka", "d.txt")));
        }
        if (Has("unzip")) Run("unzip", "-tq", P("p.zip"));
    }

    /// <summary>Kawałki ściskane na wielu rdzeniach: granice, puste pliki, zmiana stopnia w środku i pola 64-bitowe.</summary>
    [Theory]
    [InlineData(PackLevel.Fast, false)]
    [InlineData(PackLevel.Normal, true)]
    [InlineData(PackLevel.Small, false)]
    public async Task Pieces_from_many_cores_make_one_ordinary_archive(PackLevel level, bool large)
    {
        const int block = PackQueue.Block;
        var files = new Dictionary<string, byte[]>
        {
            ["pusty.txt"] = [], ["jeden.txt"] = [65], ["równo.txt"] = Text(block), ["dwa bloki.txt"] = Text(2 * block), ["ponad.txt"] = Text(3 * block + 1),
            ["bez jednego.txt"] = Text(block - 1), ["film.mkv"] = Film(2 * block + 5), ["zażółć/gęślą.txt"] = Text(5000), ["zażółć/losowy.bin"] = Film(70_000),
        };
        foreach (var (name, data) in files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(P("src", "p", name))!);
            File.WriteAllBytes(P("src", "p", name), data);
        }
        var before = PackZip.Zip64From;
        try
        {
            if (large) PackZip.Zip64From = 4000;
            foreach (var format in new[] { Archives.PackFormat.Zip, Archives.PackFormat.TarGz })
                Assert.Empty(await Archives.PackAsync([P("src", "p")], P("a" + Archives.Extension(format)), format, null, default, level: level));
        }
        finally { PackZip.Zip64From = before; }

        using (var zip = ZipFile.OpenRead(P("a.zip")))
            foreach (var (name, data) in files)
            {
                var entry = zip.GetEntry("p/" + name)!;
                Assert.Equal(data.Length, entry.Length);
                using var read = new MemoryStream();
                using (var from = entry.Open()) from.CopyTo(read);
                Assert.Equal(data, read.ToArray());
            }
        foreach (var format in new[] { ".zip", ".tar.gz" })
        {
            Assert.Empty(await Archives.ExtractAsync([Archives.Combine(P("a" + format), "p")], P("out" + format), null, default));
            foreach (var (name, data) in files) Assert.Equal(data, File.ReadAllBytes(P("out" + format, "p", name)));
        }
        if (Has("gzip")) Run("gzip", "--test", P("a.tar.gz"));
        if (Has("unzip")) Run("unzip", "-tq", P("a.zip"));
        if (Has("7z")) foreach (var a in new[] { "a.zip", "a.tar.gz" }) Run("7z", "t", P(a));
        if (Has("python3")) Run("python3", "-I", "-c", "import sys, zipfile; z = zipfile.ZipFile(sys.argv[1]); assert z.testzip() is None and len(z.namelist()) == 11", P("a.zip"));
    }

    [Theory]
    [InlineData(Archives.PackFormat.Zip)]
    [InlineData(Archives.PackFormat.TarGz)]
    public async Task Progress_reaches_the_end_and_stopping_removes_the_archive(Archives.PackFormat format)
    {
        Directory.CreateDirectory(P("src", "paczka"));
        for (int i = 0; i < 4; i++) File.WriteAllBytes(P("src", "paczka", $"{i}.bin"), Film(3 << 20, i));
        var archive = P("p" + Archives.Extension(format));

        int checks = 0;
        var seen = new Seen();
        await Archives.PackAsync([P("src", "paczka")], archive, format, seen, default, checkpoint: () => checks++);
        Assert.True(checks >= 4);
        Assert.Equal((12L << 20, 12L << 20, 4, 4), (seen.All[^1].BytesDone, seen.All[^1].BytesTotal, seen.All[^1].ItemsDone, seen.All[^1].ItemsTotal));
        Assert.True(seen.All.Zip(seen.All.Skip(1)).All(p => p.First.BytesDone <= p.Second.BytesDone));

        var unpacked = new Seen();
        await Archives.ExtractAsync([Archives.Combine(archive, "paczka")], P("wynik"), unpacked, default);
        Assert.Equal((12L << 20, 12L << 20), (unpacked.All[^1].BytesDone, unpacked.All[^1].BytesTotal));

        File.Delete(archive);
        using var stop = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Archives.PackAsync([P("src", "paczka")], archive, format,
            new Seen(p => { if (p.BytesDone > 4 << 20) stop.Cancel(); }), stop.Token));
        Assert.Equal(["src", "wynik"], Directory.EnumerateFileSystemEntries(_dir).Select(f => Path.GetFileName(f)!).Order());
    }

    [Fact]
    public void Selection_is_measured_without_following_links()
    {
        if (OperatingSystem.IsWindows()) return;
        Directory.CreateDirectory(P("src", "a", "w środku"));
        File.WriteAllBytes(P("src", "a", "1"), new byte[1000]);
        File.WriteAllBytes(P("src", "a", "w środku", ".ukryty"), new byte[500]);
        File.WriteAllBytes(P("src", "luzem"), new byte[30]);
        Directory.CreateDirectory(P("obcy"));
        File.WriteAllBytes(P("obcy", "duży"), new byte[100_000]);
        Directory.CreateSymbolicLink(P("src", "a", "do obcego"), P("obcy"));
        File.CreateSymbolicLink(P("src", "a", "w środku", "donikąd"), "nie ma");

        Assert.Equal(new PackCount(3, 1530, 2), PackSize.Measure([P("src", "a"), P("src", "luzem"), P("nie ma")], null, default));

        // Skrót zaznaczony wprost: bez opcji do archiwum idzie to, do czego prowadzi.
        File.CreateSymbolicLink(P("src", "skrót"), P("obcy", "duży"));
        Assert.Equal(new PackCount(1, 100_000, 0, 1), PackSize.Measure([P("src", "skrót")], null, default));
    }

    /// <summary>Opcja o skrótach jest widoczna tylko wtedy, gdy coś zmienia, i mówi, co się stanie.</summary>
    [Fact]
    public void Links_option_is_shown_only_when_there_are_links()
    {
        Assert.False(new PackCount(10, 5, 0).HasLinks);
        var inside = new PackCount(10, 5, 12);
        Assert.True(inside.HasLinks);
        Assert.Equal("Dodaj też skróty (12)", inside.LinksLabel);
        var direct = new PackCount(1, 5, 0, 1);
        Assert.True(direct.HasLinks);
        Assert.DoesNotContain("folder", direct.LinksLabel);
        Assert.Equal(3, new[] { inside, direct, new PackCount(1, 5, 2, 1) }.Select(c => c.LinksHint).Distinct().Count());
        foreach (var c in new[] { inside, direct }) Assert.DoesNotContain("symboliczn", c.LinksLabel + c.LinksHint); // nazwa techniczna tylko w podpowiedzi
        Assert.Contains("symboliczn", PackCount.LinksTip);
    }

    [Fact]
    public void Sizes_before_and_after_are_told_in_one_line()
    {
        var count = new PackCount(1200, 50L << 30, 0);
        Assert.Contains("1200", PackSize.Text(count, counting: false, free: 100L << 30));
        Assert.DoesNotContain("zabraknąć", PackSize.Text(count, counting: false, free: 100L << 30));
        Assert.Contains("zabraknąć", PackSize.Text(count, counting: false, free: 40L << 30));
        Assert.DoesNotContain("wolne", PackSize.Text(count, counting: false, free: null));
        Assert.StartsWith("Liczę", PackSize.Text(count, counting: true, free: null));
        Assert.False(PackSize.MayNotFit(5, null));

        File.WriteAllBytes(P("a.zip"), new byte[2048]);
        Assert.Equal($"Utworzono a.zip: {Fmt.Size(2048)}, przed spakowaniem {Fmt.Size(5000)}", PackSize.Done(P("a.zip"), 5000));
        Assert.Equal("Utworzono b.zip", PackSize.Done(P("b.zip"), 5000));
    }

    [Fact]
    public void Tar_filter_comes_from_the_first_bytes()
    {
        Assert.Equal("--gzip", SystemTar.Filter([0x1F, 0x8B, 8, 0]));
        Assert.Equal("--bzip2", SystemTar.Filter("BZh91AY"u8));
        Assert.Equal("--xz", SystemTar.Filter([0xFD, 0x37, 0x7A, 0x58, 0x5A, 0x00, 0]));
        Assert.Equal("--zstd", SystemTar.Filter([0x28, 0xB5, 0x2F, 0xFD]));
        Assert.Null(SystemTar.Filter("paczka/"u8));
        Assert.Null(SystemTar.Filter([]));
    }

    [Theory]
    [InlineData("")]
    [InlineData("gzip")]
    [InlineData("bzip2")]
    [InlineData("xz")]
    [InlineData("zstd")]
    public async Task System_tar_reads_every_compression_and_tells_how_far_it_is(string compression)
    {
        if (!Has("tar") || compression.Length > 0 && !Has(compression)) return;
        Directory.CreateDirectory(P("src", "paczka"));
        File.WriteAllBytes(P("src", "paczka", "dane"), Film(3 << 20));
        File.WriteAllText(P("src", "paczka", "skrypt"), "#!/bin/sh\n");
        File.SetUnixFileMode(P("src", "paczka", "skrypt"), (UnixFileMode)Convert.ToInt32("755", 8));
        // Nazwa celowo nic nie mówi o kompresji.
        Run("tar", new[] { "--create", "--file=" + P("p.tar"), "--directory=" + P("src") }.Concat(compression.Length > 0 ? ["--" + compression] : Array.Empty<string>()).Append("paczka").ToArray());
        Directory.CreateDirectory(P("wynik"));
        var seen = new Seen();

        Assert.Null(await SystemTar.ExtractAsync(P("p.tar"), P("wynik"), seen, default));

        Assert.Equal(Film(3 << 20), File.ReadAllBytes(P("wynik", "paczka", "dane")));
        Assert.Equal(Convert.ToInt32("755", 8), (int)File.GetUnixFileMode(P("wynik", "paczka", "skrypt")));
        var size = new FileInfo(P("p.tar")).Length;
        Assert.Equal((size, size), (seen.All[^1].BytesDone, seen.All[^1].BytesTotal));
    }

    [Fact]
    public async Task System_tar_reports_a_damaged_archive_and_stops_when_asked()
    {
        if (!Has("tar")) return;
        Directory.CreateDirectory(P("wynik"));
        File.WriteAllBytes(P("zły.tar.gz"), [0x1F, 0x8B, 8, 0, .. Film(200_000)]);
        Assert.NotEqual("", await SystemTar.ExtractAsync(P("zły.tar.gz"), P("wynik"), null, default) ?? "");

        Directory.CreateDirectory(P("src"));
        for (int i = 0; i < 8; i++) File.WriteAllBytes(P("src", i.ToString()), Film(2 << 20, i));
        Run("tar", "--create", "--file=" + P("p.tar"), "--directory=" + _dir, "src");
        using var stop = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SystemTar.ExtractAsync(P("p.tar"), P("wynik"), new Seen(_ => stop.Cancel()), stop.Token));
    }

    [Theory]
    [InlineData("\r 12% 3 + film.mkv", 12)]
    [InlineData("  0%\b\b\b\b    \b\b\b\b 45%", 45)]
    [InlineData("100% bawełny.txt", 100)] // na początku wiersza nie da się odróżnić
    [InlineData("+ koszulka 100% bawełny.txt", null)]
    [InlineData("Everything is Ok", null)]
    public void Seven_zip_percent(string output, int? expected) => Assert.Equal(expected, SevenZip.PercentIn(output));

    [Fact]
    public void Read_only_disk_is_explained()
    {
        Assert.Equal("Ten dysk jest tylko do odczytu, nie da się na nim nic zapisać ani zmienić: /mnt/dysk/a.zip", SystemMessages.Explain("Read-only file system : '/mnt/dysk/a.zip'"));
        Assert.Equal("a.txt: Ten dysk jest tylko do odczytu, nie da się na nim nic zapisać ani zmienić.", SystemMessages.Explain("a.txt: Read-only file system"));
        Assert.Equal("Brak miejsca", SystemMessages.Explain("Brak miejsca"));
    }
}
