using Explorer3000.Services;
using Xunit;

namespace Explorer3000.Core.Tests;

/// <summary>Raport z Porządków: liczby od programu, data, na której stoi, zdania modelu i zapis do plików.</summary>
[Collection("SyncState")]
public sealed class TidyReportTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("e3k-porzadki-raport").FullName;
    readonly string _old, _home;
    readonly string? _config = Environment.GetEnvironmentVariable("EXPLORER3000_CONFIG_DIR");
    static readonly DateTime Now = new(2026, 12, 30, 18, 0, 0);
    static readonly AccessTimeInfo Written = new(true, "wiarygodny"), NotWritten = new(false, "brak danych (noatime)");

    public TidyReportTests()
    {
        _old = Directory.CreateDirectory(Path.Combine(_dir, "stary")).FullName;
        _home = Directory.CreateDirectory(Path.Combine(_dir, "dom")).FullName;
        Environment.SetEnvironmentVariable("EXPLORER3000_CONFIG_DIR", Path.Combine(_dir, "konfiguracja"));
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("EXPLORER3000_CONFIG_DIR", _config);
        Directory.Delete(_dir, true);
    }

    static string Write(string root, string path, string text, int yearsAgo = 0, int? openedYearsAgo = null)
    {
        path = Path.Combine(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        File.SetLastWriteTime(path, Now.AddYears(-yearsAgo).AddDays(-1));
        File.SetLastAccessTime(path, Now.AddYears(-(openedYearsAgo ?? yearsAgo)).AddDays(-1));
        return path;
    }

    string Old(string path, string text, int yearsAgo = 0, int? openedYearsAgo = null) => Write(_old, path, text, yearsAgo, openedYearsAgo);

    async Task<TidyReport> Report(bool compare = true, AccessTimeInfo? access = null, bool readOnly = false)
    {
        var index = await new TidyScan(new TidyRequest(_old, compare ? [_home] : [], [])) { Now = Now, Access = access ?? NotWritten }.RunAsync(CancellationToken.None);
        return TidyReport.Build(index, readOnly);
    }

    static TidyProposal Of(TidyReport r, TidyGroup g) => r.Proposals.Single(p => p.Group == g);
    static IReadOnlyDictionary<int, string> Nothing => new Dictionary<int, string>();

    [Fact]
    public async Task Every_file_is_in_one_proposal_and_what_frees_space_comes_first()
    {
        Old("Zdjecia/2016/lato/a.jpg", new string('a', 3000));
        Old("Zdjecia/2016/zima/b.jpg", new string('b', 2000));
        Write(_home, "Archiwum/2016/lato/a.jpg", new string('a', 3000));
        Write(_home, "Archiwum/2016/zima/b.jpg", new string('b', 2000));
        Old("kopia/list.txt", "list");
        Old("list.txt", "list");
        Old("Windows/System32/a.dll", new string('w', 9000));
        Old("Program Files/gra.exe", new string('p', 500));
        Old("projekt/package.json", "{}");
        Old("projekt/node_modules/x.js", new string('n', 700));
        Old("nagrania/film.mkv", new string('f', 400), yearsAgo: 4);
        Old("muzyka.mp3", new string('m', 60_000));

        var r = await Report();
        Assert.Equal([TidyGroup.Junk, TidyGroup.Same, TidyGroup.OldVideos, TidyGroup.SameHere, TidyGroup.Media, TidyGroup.Documents, TidyGroup.Other], r.Proposals.Select(p => p.Group));
        Assert.Equal(Directory.GetFiles(_old, "*", SearchOption.AllDirectories).Length, r.Proposals.Sum(p => p.Files));
        Assert.Equal((r.Files, r.Size), (r.Proposals.Sum(p => p.Files), r.Proposals.Sum(p => p.Size)));
        Assert.StartsWith("Przejrzano 10 plików, razem ", r.Summary);

        // Cały folder ma kopię pod jedną ścieżką, choć w środku są podfoldery.
        var same = Of(r, TidyGroup.Same);
        Assert.Contains($"(kopie w {Path.Combine(_home, "Archiwum", "2016")})", same.Details);
        Assert.StartsWith(Fmt.Size(5000), same.Title);
        Assert.EndsWith("(kopie w głównym folderze)", Of(r, TidyGroup.SameHere).Details);
        Assert.Equal($"W tym: system Windows {Fmt.Size(9000)}, pakiety do programowania (node_modules) {Fmt.Size(700)}, programy z Windows {Fmt.Size(500)}", Of(r, TidyGroup.Junk).Details);
        Assert.Contains("nie uruchamiasz już systemu", Of(r, TidyGroup.Junk).Question);
        Assert.StartsWith("1 film niezmieniany od ponad 3 lat", Of(r, TidyGroup.OldVideos).Title);
        Assert.Contains("jest tylko tutaj", Of(r, TidyGroup.Media).Title);
    }

    /// <summary>Plik wymiany ma zwykle kilka GB: to część systemu, a nie „drobne pliki pomocnicze”.</summary>
    [Fact]
    public async Task Big_things_are_named_for_what_they_are()
    {
        Old("pagefile.sys", new string('s', 8000));
        Old("Zdjecia/Thumbs.db", new string('t', 300));
        Old("Pobrane/nagrania/film.mkv", new string('f', 400), yearsAgo: 4);
        var r = await Report();
        Assert.Equal($"W tym: system Windows {Fmt.Size(8000)}, drobne pliki pomocnicze {Fmt.Size(300)}", Of(r, TidyGroup.Junk).Details);
        Assert.Contains("nie uruchamiasz już systemu", Of(r, TidyGroup.Junk).Question);
        Assert.Equal("system Windows", r.Index.Rows(TidyGroup.Junk).Single(x => x.IsFile).Note);
        Assert.Equal($"Najwięcej: {Path.Combine("Pobrane", "nagrania", "film.mkv")} {Fmt.Size(400)}", Of(r, TidyGroup.OldVideos).Details);
    }

    [Fact]
    public async Task Copies_in_several_places_are_counted_for_each_place()
    {
        foreach (var n in new[] { "a", "b", "c" })
        {
            Old($"foto/{n}.jpg", n + " zdjecie");
            Write(_home, $"pierwsze/{n}.jpg", n + " zdjecie");
        }
        Write(_home, "drugie/b.jpg", "b zdjecie");
        Write(_home, "trzecie/inna nazwa.jpg", "c zdjecie");
        var index = (await Report()).Index;
        var places = index.CopyPlaces(index.Rows(TidyGroup.Same).Single());
        Assert.Equal([new(Path.Combine(_home, "pierwsze"), 3), new(Path.Combine(_home, "drugie"), 1), new(Path.Combine(_home, "trzecie"), 1)], places);
        Assert.Empty(index.CopyPlaces(new TidyRow(index, TidyGroup.Media, index.Root, -1, "", 0)));
    }

    /// <summary>„Nieotwierane” wolno napisać tylko wtedy, gdy dysk naprawdę zapisuje otwarcia.</summary>
    [Fact]
    public async Task Age_stands_on_the_date_the_disk_really_keeps()
    {
        Old("ogladany.mkv", "stary, ale oglądany", yearsAgo: 5, openedYearsAgo: 0);
        Old("zapomniany.mkv", "stary i zapomniany", yearsAgo: 5);

        var opened = await Report(access: Written);
        Assert.StartsWith("1 film nieotwierany od ponad 3 lat", Of(opened, TidyGroup.OldVideos).Title);
        Assert.Equal("Filmy nieotwierane od 3 lat", opened.Index.Title(TidyGroup.OldVideos));
        Assert.Contains("od ostatniego otwarcia", opened.Index.Use.Basis);

        var changed = await Report(access: NotWritten);
        Assert.StartsWith("2 filmy niezmieniane od ponad 3 lat", Of(changed, TidyGroup.OldVideos).Title);
        Assert.Contains("od ostatniej zmiany", changed.Index.Use.Basis);
        Assert.Contains("noatime", changed.Index.Use.Why);
    }

    [Fact]
    public async Task Advice_fits_what_can_be_done_there()
    {
        Old("a.jpg", "zdjecie");
        Write(_home, "a.jpg", "zdjecie");
        Old("projekt/package.json", "{}");
        Old("projekt/node_modules/x.js", "kod");
        Old("list.txt", "list");

        var r = await Report(readOnly: true);
        Assert.Contains("tylko do odczytu", Of(r, TidyGroup.Same).Question);
        Assert.DoesNotContain("Do kwarantanny", string.Concat(r.Proposals.Select(p => p.Question)));
        Assert.Contains("odtworzą te pliki same", Of(await Report(), TidyGroup.Junk).Question);
        // Bez porównania nie wolno mówić, że coś jest „tylko tutaj”.
        r = await Report(compare: false);
        Assert.DoesNotContain("tylko tutaj", string.Concat(r.Proposals.Select(p => p.Title)));
        Assert.Contains("Zmień miejsca…", Of(r, TidyGroup.Documents).Question);
    }

    // ------------------------------------------------------------------ zdania modelu

    [Fact]
    public async Task Model_gets_names_and_numbers_but_never_contents()
    {
        Old("listy/tajne.txt", "TRESC PLIKU");
        char quote = OperatingSystem.IsWindows() ? '\'' : '"'; // w Windows nazwa nie może mieć cudzysłowu
        Old($"zdjecia/do {quote}babci{quote}.jpg", new string('x', 5000));
        Old("zdjecia/stare/b.jpg", "x");
        var r = await Report();
        var question = TidyComments.Question(r);
        Assert.Contains("2 files", question);
        string slash = OperatingSystem.IsWindows() ? "\\\\" : "/"; // nazwy idą jako JSON, więc ukośnik Windows jest podwójny
        Assert.Contains($"\"zdjecia{slash}stare\" 1 KB", question);
        Assert.Contains($"\"listy{slash}tajne.txt\" 1 KB", question);
        Assert.Contains(OperatingSystem.IsWindows() ? "do 'babci'.jpg\" 4 KB" : "do \\\"babci\\\".jpg\" 4 KB", question);
        Assert.DoesNotContain("TRESC", question);
        Assert.DoesNotContain(_dir, question); // same ścieżki względne
        Assert.Contains("Polish", TidyComments.Instructions("Polish"));
    }

    [Fact]
    public async Task Sentence_with_an_invented_number_is_dropped()
    {
        Old("wakacje 2016/a.jpg", new string('x', 1_468_006)); // 1,4 MB
        Old("wakacje 2016/b.jpg", "x");
        Old("umowa.pdf", "umowa");
        var r = await Report();
        string? Said(string say) => TidyComments.Read($$"""[{"n":1,"say":"{{say}}"}]""", r).GetValueOrDefault(0);

        Assert.Equal("Zacznij od folderu „wakacje 2016”.", Said("Zacznij od folderu „wakacje 2016”."));
        Assert.Equal("Razem 1,4 MB w 2 plikach.", Said("Razem 1,4 MB w 2 plikach."));
        Assert.Null(Said("To około 300 zdjęć z wakacji."));
        Assert.Null(Said("Zwolnisz 14,5 GB."));
        Assert.Null(Said("  "));

        var said = TidyComments.Read("""
            <think>[{"n":1,"say":"nie to"}]</think> Oto lista: ```json
            [{"n":"2","say":"Wygląda na\numowę."},{"n":0,"say":"a"},{"n":9,"say":"b"},{"n":1,"say":5},null,{"n":1,"say":"urwa
            """, r);
        Assert.Equal("Wygląda na umowę.", Assert.Single(said).Value);
        Assert.Empty(TidyComments.Read("Nie wiem.", r));
        Assert.True(Said(new string('a', 900))!.Length <= 221);
        Assert.DoesNotContain('\u202E', Said("pdf.\\u202Egpj")!);
    }

    // ------------------------------------------------------------------ zapis

    [Fact]
    public async Task Saved_report_warns_and_its_table_has_every_file()
    {
        Old("a.jpg", "zdjecie");
        Write(_home, "a.jpg", "zdjecie");
        Old("=1+1;x.txt", "nazwa jak działanie");
        Old("filmy/film.mkv", "film", yearsAgo: 4);
        var r = await Report();
        var decisions = TidyDecisions.For(r.Index);
        decisions.Set(r.Index.Rows(TidyGroup.Same).Single(), new TidyDecision(TidyAction.Delete));
        var path = Path.Combine(_dir, "raport.md");
        var table = TidyReportFile.Save(path, r, decisions, new Dictionary<int, string> { [0] = "Zacznij od filmów." }, Now);

        var text = File.ReadAllText(path);
        Assert.Contains("prywatnych plików", text);
        Assert.True(text.IndexOf("Przejrzano 3 pliki", StringComparison.Ordinal) < text.IndexOf("- Folder:", StringComparison.Ordinal));
        Assert.Contains("Model: Zacznij od filmów.", text);
        Assert.Contains(Path.GetFileName(table), text);
        Assert.Contains("noatime", text);
        Assert.Contains("zdecydowane", text);

        Assert.Equal(Path.Combine(_dir, "raport-pliki.csv"), table);
        Assert.Equal([0xEF, 0xBB, 0xBF], File.ReadAllBytes(table).Take(3));
        var rows = File.ReadAllLines(table);
        Assert.Equal(4, rows.Length);
        Assert.Contains(rows, l => l.Contains(";do kwarantanny;") && l.EndsWith(Path.Combine(_home, "a.jpg")));
        Assert.Contains(rows, l => l.Contains($"\"{Path.Combine(_old, "=1+1;x.txt")}\""));
        Assert.Contains(rows, l => l.StartsWith("Filmy niezmieniane od 3 lat;") && l.Contains("2022-12-29"));

        // Drugi raport pod inną nazwą nie rusza cudzej tabeli, a zastąpiony raport zastępuje też swoją.
        File.WriteAllText(Path.Combine(_dir, "nowy-pliki.csv"), "cudze");
        Assert.Equal(Path.Combine(_dir, "nowy-pliki (2).csv"), TidyReportFile.Save(Path.Combine(_dir, "nowy.md"), r, decisions, Nothing, Now));
        Assert.Equal("cudze", File.ReadAllText(Path.Combine(_dir, "nowy-pliki.csv")));
        Assert.Equal(table, TidyReportFile.Save(path, r, decisions, Nothing, Now));
    }

    [Theory]
    [InlineData("zwykła nazwa.txt", "zwykła nazwa.txt")]
    [InlineData("=SUMA(A1)", "'=SUMA(A1)")]
    [InlineData("-5", "'-5")]
    [InlineData("a;b", "\"a;b\"")]
    [InlineData("on \"tak\"", "\"on \"\"tak\"\"\"")]
    [InlineData("dwa\nwiersze", "\"dwa\nwiersze\"")]
    [InlineData("", "")]
    public void Cell_stays_one_cell_and_never_becomes_a_formula(string text, string cell) => Assert.Equal(cell, TidyReportFile.Cell(text));

    // ------------------------------------------------------------------ czy to drugi dysk

    [Theory]
    [InlineData("/dev/sda1", "/dev/sdb1", true)]
    [InlineData("/dev/sda1", "/dev/sda2", false)] // dwie partycje jednego dysku
    [InlineData("/dev/loop0", "/dev/sdb1", false)] // obraz dysku: jego plik może leżeć na tym drugim
    [InlineData("tmpfs", "/dev/sdb1", false)]
    [InlineData("nas:/filmy", "/dev/sdb1", true)]
    public void Second_disk_is_claimed_only_when_it_is_certain(string first, string second, bool different)
    {
        if (OperatingSystem.IsWindows()) return;
        var sys = Directory.CreateDirectory(Path.Combine(_dir, "sys")).FullName;
        foreach (var disk in new[] { "sda", "sdb" })
        {
            Directory.CreateDirectory(Path.Combine(sys, disk, "queue"));
            foreach (var part in new[] { "1", "2" })
                File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(sys, disk, disk + part)).FullName, "partition"), part);
            foreach (var part in new[] { "1", "2" }) Directory.CreateSymbolicLink(Path.Combine(sys, disk + part), Path.Combine(sys, disk, disk + part));
        }
        Directory.CreateDirectory(Path.Combine(sys, "loop0"));
        MountLine Mount(string source, string root) => new(source, root, source.Contains(":/") ? "nfs4" : "ext4", "rw");
        Assert.Equal(different, PhysicalDisks.AreDifferent(_old, _home, [Mount(first, _old), Mount(second, _home)], sys));
    }
}
