using System.Security.Cryptography;
using System.Text;
using Explorer3000.Services;
using Xunit;

namespace Explorer3000.Core.Tests;

/// <summary>Porządki: grupy, decyzje i wykonanie, po którym nic nie ginie.</summary>
[Collection("SyncState")]
public sealed class TidyTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("e3k-porzadki").FullName;
    readonly string _old, _home, _new;
    readonly string? _config = Environment.GetEnvironmentVariable("EXPLORER3000_CONFIG_DIR");
    static readonly DateTime Now = new(2026, 12, 24, 2, 30, 0);

    public TidyTests()
    {
        _old = Folder("stary");
        _home = Folder("dom");
        _new = Folder("nowe");
        Environment.SetEnvironmentVariable("EXPLORER3000_CONFIG_DIR", Folder("konfiguracja"));
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("EXPLORER3000_CONFIG_DIR", _config);
        Directory.Delete(_dir, true);
    }

    string Folder(string path) => Directory.CreateDirectory(Path.Combine(_dir, path)).FullName;

    static string Write(string root, string path, string text)
    {
        path = Path.Combine(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    string Old(string path, string text) => Write(_old, path, text);
    string Home(string path, string text) => Write(_home, path, text);

    TidyScan Scanner(params string[] lists) => new(new TidyRequest(_old, [_home], lists)) { Now = Now, Access = new AccessTimeInfo(false, "brak danych") };
    Task<TidyIndex> Scan(params string[] lists) => Scanner(lists).RunAsync(CancellationToken.None);

    static Dictionary<string, TidyGroup> Groups(TidyIndex index) =>
        Enum.GetValues<TidyGroup>().SelectMany(g => TidyIndex.Files(index.Root, g))
            .ToDictionary(f => Path.GetRelativePath(index.Root.Node.FullPath, f.Path).Replace('\\', '/'), f => f.Group);

    /// <summary>Wiersz o tej ścieżce, rozwijając po drodze foldery.</summary>
    static TidyRow Row(TidyIndex index, TidyGroup group, string key)
    {
        key = key.Replace('/', Path.DirectorySeparatorChar);
        var level = index.Rows(group);
        while (true)
        {
            if (level.FirstOrDefault(r => r.Key == key) is { } row) return row;
            level = index.Rows(group, level.First(r => !r.IsFile && key.StartsWith(r.Key, StringComparison.Ordinal)));
        }
    }

    static List<TransferResult> Execute(TidyPlan plan) =>
        plan.Jobs.Select(j => Transfer.Execute(j.Plan, null, CancellationToken.None)).ToList();

    string Quarantined(string path) => Path.Combine(_old, TidyQuarantine.FolderName, "2026-12-24 02.30.00", path);

    [Fact]
    public async Task Every_file_lands_in_exactly_one_group()
    {
        Old("umowa.pdf", "umowa");
        Home("Dokumenty/umowa-2019.pdf", "umowa");
        Old("Users/jan/Pictures/morze.jpg", "zdjecie z morza");
        Old("Users/jan/Desktop/notatki.txt", "tylko tutaj");
        Old("Users/jan/Desktop/tyle samo.txt", "inna tresc!"); // ten sam rozmiar co plik niżej, inna treść
        Home("rozne/x.txt", "inna trescX"[..11]);
        Old("Users/jan/Desktop/gra.sav", "stan gry");
        Old("Users/jan/Pictures/Thumbs.db", "miniatury");
        Old("Windows/System32/kernel32.dll", "biblioteka");
        Old("Program Files/Gra/gra.exe", "program");
        Old("projekt/package.json", "{}");
        Old("projekt/node_modules/paczka/index.js", "kod");
        var film = Old("Users/jan/stary-obraz.vhd", "");
        using (var f = File.OpenWrite(film)) f.SetLength(200L << 20);
        File.SetLastWriteTime(film, Now.AddYears(-3));

        var index = await Scan();
        var groups = Groups(index);

        Assert.Equal(TidyGroup.Same, groups["umowa.pdf"]);
        Assert.Equal(TidyGroup.Media, groups["Users/jan/Pictures/morze.jpg"]);
        Assert.Equal(TidyGroup.Documents, groups["Users/jan/Desktop/notatki.txt"]);
        Assert.Equal(TidyGroup.Documents, groups["Users/jan/Desktop/tyle samo.txt"]);
        Assert.Equal(TidyGroup.Other, groups["Users/jan/Desktop/gra.sav"]);
        Assert.Equal(TidyGroup.Large, groups["Users/jan/stary-obraz.vhd"]);
        foreach (var junk in new[] { "Users/jan/Pictures/Thumbs.db", "Windows/System32/kernel32.dll", "Program Files/Gra/gra.exe", "projekt/node_modules/paczka/index.js" })
            Assert.Equal(TidyGroup.Junk, groups[junk]);
        Assert.Equal(Directory.GetFiles(_old, "*", SearchOption.AllDirectories).Length, groups.Count);
        Assert.Equal(groups.Count, Enum.GetValues<TidyGroup>().Sum(index.Root.Count));

        var same = TidyIndex.Files(index.Root, TidyGroup.Same).Single();
        Assert.Equal([Path.Combine(_home, "Dokumenty", "umowa-2019.pdf")], index.CopiesOf(same));
        // Ścieżka bez rozgałęzień jest jednym wierszem.
        Assert.Contains(index.Rows(TidyGroup.Media), r => r.Name == Path.Join("Users", "jan", "Pictures"));
        Assert.Equal("system Windows", index.Rows(TidyGroup.Junk).Single(r => r.Name.StartsWith("Windows")).Note);
    }

    [Fact]
    public async Task Of_copies_inside_the_folder_one_stays_in_its_own_group()
    {
        Old("zdjecia/a.jpg", "to samo");
        Old("backup/zdjecia/a.jpg", "to samo");
        Old("zdjecia/glebiej/kopia.jpg", "to samo");

        var groups = Groups(await Scan());

        Assert.Equal(TidyGroup.Media, groups["zdjecia/a.jpg"]);
        Assert.Equal(TidyGroup.SameHere, groups["backup/zdjecia/a.jpg"]);
        Assert.Equal(TidyGroup.SameHere, groups["zdjecia/glebiej/kopia.jpg"]);
    }

    /// <summary>Kopia, która zaraz może zniknąć, i druga nazwa tego samego pliku to nie kopia.</summary>
    [Fact]
    public async Task Trash_cache_and_hard_links_are_not_copies()
    {
        Old("a.txt", "pierwszy plik");
        Home(OperatingSystem.IsWindows() ? "$Recycle.Bin/S-1-5/$R1.txt" : ".local/share/Trash/files/a.txt", "pierwszy plik");
        if (OperatingSystem.IsWindows()) Home("AppData/Local/Temp/a.txt", "pierwszy plik");
        Home(".cache/program/a.txt", "pierwszy plik");
        var linked = Old("b.txt", "drugi plik!");
        if (!OperatingSystem.IsWindows()) Assert.Equal(0, link(linked, Path.Combine(_home, "ten sam.txt")));

        Assert.All(Groups(await Scan()).Values, g => Assert.Equal(TidyGroup.Documents, g));
    }

    [System.Runtime.InteropServices.DllImport("libc")] static extern int link(string from, string to);

    static string ListOf(string root, string path, params string[] files)
    {
        var text = string.Concat(files.Select(f => Checksums.Line("./" + f, Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(root, f))))) + "\n"));
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public async Task Ready_list_and_previous_scan_save_reading()
    {
        Old("a.bin", "tresc pierwsza");
        Old("b.bin", "tresc dru9ga!!");
        Home("a2.bin", "tresc pierwsza");
        // Lista leży obok, jak przy obrazie dysku: ścieżki są względem przeglądanego folderu.
        var list = ListOf(_old, Path.Combine(_dir, "lista-plikow.sha256"), "a.bin", "b.bin");

        var first = await Scan(list);
        Assert.Equal((2, 1), (first.KnownSums, first.ComputedSums)); // z listy oba, policzony tylko plik z domu
        Assert.Equal(TidyGroup.Same, Groups(first)["a.bin"]);

        var second = await Scan();
        Assert.Equal((1, 2), (second.KnownSums, second.ComputedSums)); // bez listy: z domu pamiętany, reszta liczona
        var third = await Scan();
        Assert.Equal((3, 0), (third.KnownSums, third.ComputedSums));

        // Zmieniony plik ma nową datę: stara suma już go nie dotyczy, także ta z listy.
        Old("a.bin", "tresc zmieniona"[..14]);
        File.SetLastWriteTime(Path.Combine(_old, "a.bin"), DateTime.Now.AddMinutes(1));
        var changed = await Scan(list);
        Assert.Equal(TidyGroup.Other, Groups(changed)["a.bin"]);

        var unrelated = await Scan(ListOf(_dir, Path.Combine(_dir, "inna.sha256"), "lista-plikow.sha256"));
        Assert.Empty(unrelated.UnusedLists); // leży w swoim folderze, po prostu nic nie wnosi
        File.WriteAllText(Path.Combine(_dir, "obca.sha256"), new string('a', 64) + "  ./nie/ma/tego.txt\n");
        Assert.Single((await Scan(Path.Combine(_dir, "obca.sha256"))).UnusedLists);
    }

    [Fact]
    public async Task Damaged_end_of_saved_sums_is_ignored()
    {
        Old("a.bin", "abc");
        Home("a.bin", "abc");
        await Scan();
        var saved = Path.Combine(ConfigService.Dir, "porzadki", "sumy.bin");
        using (var f = File.OpenWrite(saved)) f.SetLength(f.Length - 5);

        Assert.Equal((1, 1), await Counts());
        Assert.Equal((2, 0), await Counts());
        File.WriteAllText(saved, "to nie są sumy");
        Assert.Equal((0, 2), await Counts());

        async Task<(int, int)> Counts() => await Scan() is var i ? (i.KnownSums, i.ComputedSums) : default;
    }

    [Fact]
    public async Task Decision_deeper_wins_and_totals_follow()
    {
        Old("foto/2019/a.jpg", "aaaa");
        Old("foto/2019/b.jpg", "bbbbb");
        Old("foto/2020/c.jpg", "cccccc");
        Old("luzem.jpg", "d");
        var index = await Scan();
        var decisions = TidyDecisions.For(index);
        var all = Row(index, TidyGroup.Media, "foto/");
        var year = Row(index, TidyGroup.Media, "foto/2019/");
        var file = Row(index, TidyGroup.Media, "foto/2019/b.jpg");

        decisions.Set(all, new TidyDecision(TidyAction.Move, _new));
        decisions.Set(year, new TidyDecision(TidyAction.Delete));
        decisions.Set(file, new TidyDecision(TidyAction.Keep));

        Assert.Equal(new TidyTotals(1, 1, 6, 1, 4), decisions.Totals());
        Assert.Equal(TidyAction.Delete, decisions.Of(Row(index, TidyGroup.Media, "foto/2019/a.jpg"))!.Action);
        Assert.True(decisions.IsMixed(all));
        Assert.Null(decisions.Of(Row(index, TidyGroup.Media, "luzem.jpg")));

        decisions.Save();
        var loaded = TidyDecisions.For(await Scan());
        Assert.Equal(decisions.Totals(), loaded.Totals());
        Assert.Equal([_new], loaded.Targets());
        Assert.Equal([_home], TidyDecisions.LastRequest(_old)!.Places);

        // Decyzja o folderze zastępuje te głębiej.
        decisions.Set(all, new TidyDecision(TidyAction.Move, _new));
        Assert.False(decisions.IsMixed(all));
        Assert.Equal(3, decisions.Totals().Move);
        decisions.Set(all, null);
        Assert.Equal(default, decisions.Totals());
    }

    [Fact]
    public async Task Move_keeps_paths_and_delete_goes_to_quarantine_and_comes_back()
    {
        Old("foto/2019/a.jpg", "aaaa");
        Old("foto/2019/opis.txt", "opis");
        Old("foto/2020/c.jpg", "cccccc");
        Old("umowa.pdf", "umowa");
        Home("umowa.pdf", "umowa");
        Old("list.txt", "jedyny");
        Old("Windows/System32/a.dll", "x");
        var index = await Scan();
        var decisions = TidyDecisions.For(index);
        decisions.Set(Row(index, TidyGroup.Media, "foto/"), new TidyDecision(TidyAction.Move, _new));
        decisions.Set(Row(index, TidyGroup.Same, "umowa.pdf"), new TidyDecision(TidyAction.Delete));
        decisions.Set(Row(index, TidyGroup.Documents, "list.txt"), new TidyDecision(TidyAction.Delete));
        decisions.Set(Row(index, TidyGroup.Junk, "Windows/System32/"), new TidyDecision(TidyAction.Delete));

        var plan = TidyPlan.Prepare(index, decisions, Now, CancellationToken.None);
        Assert.Equal([TidyAction.Move, TidyAction.Delete], plan.Jobs.Select(j => j.Action));
        // Umowa ma kopię w domu, a systemu nikt nie będzie szukał: pytanie dotyczy tylko listu.
        Assert.Equal([Path.Combine(_old, "list.txt")], plan.LastCopies.Select(l => l.Path));

        var results = Execute(plan);
        Assert.All(results, r => Assert.Empty(r.Errors));
        Assert.Equal("aaaa", File.ReadAllText(Path.Combine(_new, "foto/2019/a.jpg")));
        Assert.Equal("cccccc", File.ReadAllText(Path.Combine(_new, "foto/2020/c.jpg")));
        Assert.True(File.Exists(Path.Combine(_old, "foto/2019/opis.txt")));
        Assert.False(Directory.Exists(Path.Combine(_old, "foto/2020"))); // opróżniony
        Assert.Equal("umowa", File.ReadAllText(Quarantined("umowa.pdf")));
        Assert.Equal("jedyny", File.ReadAllText(Quarantined("list.txt")));
        Assert.True(File.Exists(Quarantined("Windows/System32/a.dll")));

        var report = File.ReadAllText(plan.WriteReport(Now, plan.Jobs.Zip(results).ToList()));
        Assert.Contains(_new, report);
        Assert.Contains("list.txt", report);

        // Następny przegląd nie widzi kwarantanny, a ona wie, co ma.
        Assert.Equal(["foto/2019/opis.txt"], Groups(await Scan()).Keys);
        var batch = Assert.Single(await TidyQuarantine.FindAsync(_old, CancellationToken.None));
        Assert.Equal((3, new DateTime(2026, 12, 24, 2, 30, 0)), (batch.Files, batch.When));

        // Cofnięcie obu operacji zostawia wszystko tak, jak było, bez pustych folderów.
        foreach (var r in Enumerable.Reverse(results)) Assert.Empty(Transfer.Undo(true, r.Completed).Errors);
        Assert.Equal(["foto/2019/a.jpg", "foto/2019/opis.txt", "foto/2020/c.jpg", "list.txt", "umowa.pdf", "Windows/System32/a.dll"],
            Directory.GetFiles(_old, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(_old, f).Replace('\\', '/')).Order(StringComparer.OrdinalIgnoreCase));
        Assert.False(Directory.Exists(Path.Combine(_old, TidyQuarantine.FolderName)));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_new));
    }

    [Fact]
    public async Task Deleting_everything_keeps_what_links_point_to()
    {
        if (OperatingSystem.IsWindows()) return;
        var outside = Folder("poza");
        Write(outside, "ważny.txt", "jedyny egzemplarz");
        Write(outside, "zdjęcia/a.jpg", "zdjęcie");
        Old("śmieci/raport.txt", "raport");
        Old("Windows/System32/a.dll", "x");
        File.CreateSymbolicLink(Path.Combine(_old, "śmieci", "skrót-plik.txt"), Path.Combine(outside, "ważny.txt"));
        Directory.CreateSymbolicLink(Path.Combine(_old, "śmieci", "skrót-folder"), Path.Combine(outside, "zdjęcia"));
        Directory.CreateSymbolicLink(Path.Combine(_old, "Windows", "skrót-folder"), Path.Combine(outside, "zdjęcia"));
        string State() => string.Join("|", Directory.GetFileSystemEntries(outside, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            .Select(f => $"{f} {File.GetLastWriteTimeUtc(f).Ticks} {(File.Exists(f) ? File.ReadAllText(f) : "")}"));
        var before = State();

        var index = await Scan();
        var decisions = TidyDecisions.For(index);
        foreach (var group in Enum.GetValues<TidyGroup>())
            foreach (var row in index.Rows(group)) decisions.Set(row, new TidyDecision(TidyAction.Delete));
        Assert.All(Execute(TidyPlan.Prepare(index, decisions, Now, CancellationToken.None)), r => Assert.Empty(r.Errors));
        Assert.False(File.Exists(Path.Combine(_old, "śmieci", "raport.txt")));
        Assert.Equal(before, State());

        foreach (var box in await TidyQuarantine.FindAsync(_old, CancellationToken.None)) TreeDelete.DeleteForced(box.Path);
        TidyQuarantine.RemoveEmpty(_old);
        Assert.Equal(before, State());
        Assert.NotNull(new DirectoryInfo(Path.Combine(_old, "śmieci", "skrót-folder")).LinkTarget); // same dowiązania zostają na miejscu
    }

    [Fact]
    public async Task What_changed_since_the_scan_stays()
    {
        Old("dom.txt", "kopia jest w domu");
        var copy = Home("dom.txt", "kopia jest w domu");
        Old("a/zmieniony.txt", "przed");
        Old("a/bez zmian.txt", "taki sam");
        var index = await Scan();
        var decisions = TidyDecisions.For(index);
        decisions.Set(Row(index, TidyGroup.Same, "dom.txt"), new TidyDecision(TidyAction.Delete));
        decisions.Set(Row(index, TidyGroup.Documents, "a/"), new TidyDecision(TidyAction.Delete));

        File.Delete(copy); // jedyna druga kopia właśnie zniknęła
        Old("a/zmieniony.txt", "po przegladzie");
        Old("a/nowy.txt", "doszedl");
        var plan = TidyPlan.Prepare(index, decisions, Now, CancellationToken.None);

        Assert.Equal([Path.Combine(_old, "a", "zmieniony.txt")], plan.Changed);
        Assert.Contains(Path.Combine(_old, "dom.txt"), plan.LastCopies.Select(l => l.Path));
        Assert.Empty(Execute(plan).Single().Errors);
        Assert.Equal(["nowy.txt", "zmieniony.txt"], Directory.GetFiles(Path.Combine(_old, "a")).Select(Path.GetFileName).Order());
        Assert.True(File.Exists(Quarantined("a/bez zmian.txt")));
    }

    /// <summary>Plan z wersji 3.0, w której kopie były jedną grupą, a stare filmy leżały razem ze zdjęciami.</summary>
    [Fact]
    public async Task Plan_saved_before_the_groups_were_split_still_works()
    {
        Old("a/umowa.pdf", "umowa");
        Home("umowa.pdf", "umowa");
        Old("a/dwa.pdf", "dwa razy");
        Old("b/dwa.pdf", "dwa razy");
        Old("filmy/nowy.mkv", "nowy film");
        File.SetLastWriteTime(Old("filmy/stary.mkv", "stary film"), Now.AddYears(-4));
        var path = TidyDecisions.PathFor(_old);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        char slash = Path.DirectorySeparatorChar;
        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(new
        {
            Version = 1, Source = _old, Places = new[] { _home }, Lists = Array.Empty<string>(),
            Decisions = new object[]
            {
                new { Group = "Same", Key = $"{slash}", Action = "Delete" },
                new { Group = "Media", Key = $"filmy{slash}", Action = "Move", Target = _new },
            },
        }));

        var index = await Scan();
        Assert.Equal(["a/dwa.pdf"], TidyIndex.Files(index.Root, TidyGroup.Documents).Select(f => Path.GetRelativePath(_old, f.Path).Replace('\\', '/')));
        var decisions = TidyDecisions.For(index);
        Assert.Equal((2, 2), (decisions.Totals().Delete, decisions.Totals().Move));
        Assert.Equal(1, decisions.Totals(TidyGroup.SameHere).Delete);
        Assert.Equal(1, decisions.Totals(TidyGroup.OldVideos).Move);

        // Po zapisie grupy są już osobne: cofnięcie w jednej nie wraca z drugiej.
        decisions.Set(new TidyRow(index, TidyGroup.SameHere, index.Root, -1, "", 0), null);
        decisions.Save();
        Assert.Equal(default, TidyDecisions.For(index).Totals(TidyGroup.SameHere));
        Assert.Equal(1, TidyDecisions.For(index).Totals(TidyGroup.Same).Delete);
    }

    /// <summary>System, na którym program działa, to nie śmieć: raport radziłby usunąć go w całości.</summary>
    [Fact]
    public void Running_system_is_not_junk()
    {
        if (OperatingSystem.IsWindows()) return;
        var scanner = new DiskUsageScanner("/", new DiskUsageOptions());
        // Samo drzewo z nazwami, bez czytania całego dysku.
        var root = scanner.Root;
        var folders = new[] { "etc", "usr", "bin" }.Select(n => new DiskNode(n, "/" + n, root)).ToArray();
        folders[1].SetChildren([new DiskNode("lib", "/usr/lib", folders[1])]);
        root.SetChildren(folders);
        Assert.Empty(TidyJunk.Find(scanner, default));

        var old = new DiskUsageScanner(_old, new DiskUsageOptions());
        folders = new[] { "etc", "usr", "bin" }.Select(n => new DiskNode(n, Path.Combine(_old, n), old.Root)).ToArray();
        folders[1].SetChildren([new DiskNode("lib", Path.Combine(_old, "usr", "lib"), folders[1])]);
        old.Root.SetChildren(folders);
        Assert.Equal(["bin", "usr"], TidyJunk.Find(old, default).Keys.Select(n => n.Name).Order());
    }

    /// <summary>Usunięcie wszystkich kopii tej samej treści to usunięcie ostatniej, choć każda z osobna „ma kopię”.</summary>
    [Fact]
    public async Task Deleting_every_copy_is_deleting_the_last_one()
    {
        Old("a.jpg", "zdjecie");
        Old("b/a.jpg", "zdjecie");
        var index = await Scan();
        var decisions = TidyDecisions.For(index);
        decisions.Set(Row(index, TidyGroup.SameHere, "b/"), new TidyDecision(TidyAction.Delete));
        Assert.Empty(TidyPlan.Prepare(index, decisions, Now, CancellationToken.None).LastCopies);

        decisions.Set(Row(index, TidyGroup.Media, "a.jpg"), new TidyDecision(TidyAction.Delete));
        Assert.Single(TidyPlan.Prepare(index, decisions, Now, CancellationToken.None).LastCopies);
    }

    /// <summary>Druga kopia w tym samym folderze zmieniła się po przeglądzie: pod tą nazwą nie ma już tej treści.</summary>
    [Fact]
    public async Task Copy_changed_since_the_scan_does_not_count_as_a_copy()
    {
        Old("a.jpg", "zdjecie");
        Old("b/a.jpg", "zdjecie");
        var index = await Scan();
        var decisions = TidyDecisions.For(index);
        decisions.Set(Row(index, TidyGroup.SameHere, "b/"), new TidyDecision(TidyAction.Delete));
        Old("a.jpg", "inne zdjecie");
        Assert.Equal([Path.Combine(_old, "b", "a.jpg")], TidyPlan.Prepare(index, decisions, Now, CancellationToken.None).LastCopies.Select(l => l.Path));
    }

    /// <summary>Program, który po zapisie przywraca datę pliku: zapamiętana suma jest już nieprawdziwa.</summary>
    [Fact]
    public async Task Remembered_sum_is_not_used_after_a_change_that_kept_the_date()
    {
        if (OperatingSystem.IsWindows()) return;
        var file = Old("a.jpg", "zdjecie1");
        Home("a.jpg", "zdjecie1");
        Assert.Equal(TidyGroup.Same, Groups(await Scan())["a.jpg"]);
        var date = File.GetLastWriteTimeUtc(file);
        await Task.Delay(20); // czas zmiany wpisu ma dokładność zegara jądra
        File.WriteAllText(file, "zdjecie2");
        File.SetLastWriteTimeUtc(file, date);
        Assert.Equal(TidyGroup.Media, Groups(await Scan())["a.jpg"]);
    }

    /// <summary>Migawka systemu znika sama po kilku dniach, więc nie zastępuje kopii.</summary>
    [Fact]
    public async Task Snapshot_is_not_a_copy()
    {
        Old("a.jpg", "zdjecie");
        Home(".snapshots/12/snapshot/a.jpg", "zdjecie");
        Assert.Equal(TidyGroup.Media, Groups(await Scan())["a.jpg"]);
    }

    [Fact]
    public async Task File_already_in_the_target_is_not_replaced()
    {
        Old("a.jpg", "stare zdjecie");
        Old("b.jpg", "takie samo");
        Write(_new, "a.jpg", "zupelnie inne");
        Write(_new, "b.jpg", "takie samo");
        var index = await Scan();
        var decisions = TidyDecisions.For(index);
        foreach (var row in index.Rows(TidyGroup.Media)) decisions.Set(row, new TidyDecision(TidyAction.Move, _new));

        var result = Execute(TidyPlan.Prepare(index, decisions, Now, CancellationToken.None)).Single();

        Assert.Equal((1, 1), (result.Done, result.Skipped));
        Assert.Equal("zupelnie inne", File.ReadAllText(Path.Combine(_new, "a.jpg")));
        Assert.Equal("stare zdjecie", File.ReadAllText(Path.Combine(_new, "a (2).jpg")));
        Assert.True(File.Exists(Path.Combine(_old, "b.jpg")));
    }

    /// <summary>Obraz dysku: niczego nie da się zabrać, więc „przenieś” kopiuje, a usuwania nie ma.</summary>
    [Fact]
    public async Task From_a_read_only_folder_files_are_copied()
    {
        if (OperatingSystem.IsWindows()) return;
        Old("foto/a.jpg", "aaaa");
        Old("list.txt", "tekst");
        var index = await Scan();
        var decisions = TidyDecisions.For(index);
        decisions.Set(Row(index, TidyGroup.Media, "foto/"), new TidyDecision(TidyAction.Move, _new));
        decisions.Set(Row(index, TidyGroup.Documents, "list.txt"), new TidyDecision(TidyAction.Delete));
        File.SetUnixFileMode(_old, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            var plan = TidyPlan.Prepare(index, decisions, Now, CancellationToken.None);
            Assert.True(plan.ReadOnlySource);
            Assert.False(Assert.Single(plan.Jobs).Plan.IsMove);
            Assert.Empty(Execute(plan).Single().Errors);
        }
        finally { File.SetUnixFileMode(_old, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
        Assert.True(File.Exists(Path.Combine(_new, "foto/a.jpg")) && File.Exists(Path.Combine(_old, "foto/a.jpg")) && File.Exists(Path.Combine(_old, "list.txt")));
    }
}
