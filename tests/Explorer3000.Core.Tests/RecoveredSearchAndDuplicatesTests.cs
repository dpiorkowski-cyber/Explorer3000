using System.Text;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>Odzyskane testy szukania w treści i duplikatów (agent-dup, faza 1.5 krok 3).</summary>
public sealed class RecoveredSearchAndDuplicatesTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("e3k-dup-").FullName;
    readonly Random _rnd = new(7);

    static RecoveredSearchAndDuplicatesTests() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    byte[] Bytes(int n) { var b = new byte[n]; _rnd.NextBytes(b); return b; }
    static string N(ContentHit h) => Path.GetFileName(h.Path);

    string ContentTree()
    {
        var c = Path.Combine(_root, "tresc");
        Directory.CreateDirectory(Path.Combine(c, "a", "b", "c"));
        File.WriteAllText(Path.Combine(c, "polski.txt"), "pierwsza linia\ndruga\nZażółć gęślą jaźń - test\nkoniec", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(c, "wielkosc.md"), "Hello World", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(c, "utf16.txt"), "linia 1\r\nŹdźbło trawy\r\n", new UnicodeEncoding(false, true));
        File.WriteAllBytes(Path.Combine(c, "cp1250.txt"), Encoding.GetEncoding(1250).GetBytes("Miasto Łódź i Kraków"));
        File.WriteAllBytes(Path.Combine(c, "bin.dat"), new byte[] { 0x4D, 0x5A, 0, 0, 1, 2 }.Concat(Encoding.UTF8.GetBytes("Łódź szukany sekret")).ToArray());
        File.WriteAllText(Path.Combine(c, "duzy.log"), new string('x', 5000) + " sekret");
        File.WriteAllText(Path.Combine(c, "a", "b", "c", "gleboko.cs"), "// komentarz\nvar sekret = 1;", new UTF8Encoding(true));
        File.WriteAllText(Path.Combine(c, "obrazek.png"), "sekret w pliku tekstowym udającym obraz");
        File.WriteAllText(Path.Combine(c, "dluga.txt"), new string('a', 500) + "SZUKANE" + new string('b', 500));
        var hidden = Path.Combine(c, ".ukryty");
        Directory.CreateDirectory(hidden);
        File.WriteAllText(Path.Combine(hidden, "w-ukrytym.txt"), "sekret ukryty");
        if (OperatingSystem.IsWindows()) File.SetAttributes(hidden, File.GetAttributes(hidden) | FileAttributes.Hidden); // tam kropka nie ukrywa
        return c;
    }

    static async Task<List<ContentHit>> Search(string dir, string text, ContentSearchOptions? o = null)
    {
        var hits = new List<ContentHit>();
        await new ContentSearch(dir, text, o).RunAsync(h => { lock (hits) hits.Add(h); });
        return hits;
    }

    [Fact]
    public async Task Content_search_encodings_case_and_snippets()
    {
        var c = ContentTree();
        var r = await Search(c, "ZAŻÓŁĆ GĘŚLĄ");
        var hit = Assert.Single(r);
        Assert.Equal("polski.txt", N(hit));
        Assert.Equal(3, hit.Line);
        Assert.Equal("Zażółć gęślą jaźń - test", hit.Snippet);
        Assert.Empty(await Search(c, "zazolc")); // znaki diakrytyczne rozróżniane
        Assert.Equal("wielkosc.md", N(Assert.Single(await Search(c, "hello WORLD"))));
        var u16 = Assert.Single(await Search(c, "źdźbło"));
        Assert.Equal("utf16.txt", N(u16));
        Assert.Equal(2, u16.Line);
        Assert.Equal("cp1250.txt", N(Assert.Single(await Search(c, "łódź")))); // binarny pominięty

        var s1 = new ContentSearch(c, "sekret", new ContentSearchOptions { MaxFileSize = 1000 });
        var hits1 = new List<ContentHit>();
        await s1.RunAsync(h => { lock (hits1) hits1.Add(h); });
        var names1 = hits1.Select(N).ToList();
        Assert.Contains("gleboko.cs", names1); // podfoldery, UTF-8 z BOM
        Assert.DoesNotContain("duzy.log", names1);
        Assert.True(s1.Progress.TooLarge >= 1);
        Assert.DoesNotContain("obrazek.png", names1); // znane rozszerzenie binarne
        Assert.DoesNotContain("bin.dat", names1);
        Assert.True(s1.Progress.Binary >= 2, $"binary={s1.Progress.Binary}");
        Assert.DoesNotContain("w-ukrytym.txt", names1);
        r = await Search(c, "sekret", new ContentSearchOptions { SkipHidden = false });
        Assert.Contains(r, h => N(h) == "w-ukrytym.txt");
        Assert.Contains(r, h => N(h) == "duzy.log");
        Assert.Equal(20L * 1024 * 1024, ContentSearch.MaxFileSize);

        var longHit = Assert.Single(await Search(c, "szukane"));
        Assert.True(longHit.Snippet.Length <= ContentSearch.SnippetLength + 2);
        Assert.StartsWith("…", longHit.Snippet);
        Assert.Contains("SZUKANE", longHit.Snippet);
    }

    [Fact]
    public async Task Content_search_refuses_servers()
    {
        Assert.False(ContentSearch.Supported("sftp://host/x"));
        Assert.False(ContentSearch.Supported("ftp://h/"));
        Assert.False(ContentSearch.Supported("https://dav/x"));
        Assert.True(ContentSearch.Supported(_root));
        await Assert.ThrowsAsync<NotSupportedException>(() => new ContentSearch("sftp://h/x", "a").RunAsync(_ => { }));
    }

    [Fact]
    public void Decoder_detects_encodings_and_binary()
    {
        Assert.Equal("żółw", ContentSearch.Decode(Encoding.UTF8.GetBytes("żółw")));
        Assert.Equal("żółw", ContentSearch.Decode(Encoding.GetEncoding(1250).GetBytes("żółw")));
        Assert.Null(ContentSearch.Decode(new byte[] { 65, 0, 66 }));
        var late = Enumerable.Repeat((byte)'a', ContentSearch.ProbeBytes + 10).ToArray();
        late[^1] = 0;
        Assert.NotNull(ContentSearch.Decode(late)); // zero dopiero za próbką = tekst
    }

    [Fact]
    public async Task Content_search_hit_limit_full_run_cancel_and_streaming()
    {
        var many = Path.Combine(_root, "wiele");
        Directory.CreateDirectory(many);
        for (int i = 0; i < 1500; i++) File.WriteAllText(Path.Combine(many, $"p{i:D4}.txt"), $"plik {i}\nigła w stogu\n");

        var lim = new ContentSearch(many, "IGŁA", new ContentSearchOptions { MaxHits = 50 });
        int limCount = 0;
        await lim.RunAsync(_ => Interlocked.Increment(ref limCount));
        Assert.Equal(50, limCount);
        Assert.Equal(50, lim.Progress.Hits);

        var allS = new ContentSearch(many, "igła");
        int allCount = 0;
        await allS.RunAsync(_ => Interlocked.Increment(ref allCount));
        Assert.Equal(1500, allCount);
        Assert.False(allS.Progress.Running);

        using (var cts = new CancellationTokenSource())
        {
            var cs = new ContentSearch(many, "igła", new ContentSearchOptions { Threads = 1 });
            int cancelCount = 0;
            var task = cs.RunAsync(_ => { if (Interlocked.Increment(ref cancelCount) == 20) cts.Cancel(); Thread.Sleep(1); }, cts.Token);
            Assert.Same(task, await Task.WhenAny(task, Task.Delay(10000)));
            Assert.True(task.IsCompletedSuccessfully);
            Assert.True(cancelCount < 1500);
            Assert.True(cs.Progress.Cancelled);
            Assert.False(cs.Progress.Running);
        }

        var st = new ContentSearch(many, "igła", new ContentSearchOptions { Threads = 1 });
        bool runningAtFirst = false;
        int seen = 0;
        await st.RunAsync(_ => { if (Interlocked.Increment(ref seen) == 1) runningAtFirst = st.Progress.Running; });
        Assert.True(runningAtFirst, "wyniki w trakcie (strumieniowo)");
    }

    [Fact]
    public async Task Duplicates_groups_marking_rules_and_safe_delete_plan()
    {
        var d = Path.Combine(_root, "dup");
        string A = Path.Combine(d, "A"), B = Path.Combine(d, "B"), C = Path.Combine(d, "C"), Bsub = Path.Combine(B, "pod");
        foreach (var dir in new[] { A, B, C, Bsub }) Directory.CreateDirectory(dir);
        var same = Bytes(5000);
        File.WriteAllBytes(Path.Combine(A, "zdjecie.jpg"), same);
        File.WriteAllBytes(Path.Combine(B, "zdjecie (kopia).jpg"), same);
        File.WriteAllBytes(Path.Combine(Bsub, "inna nazwa.jpg"), same);
        File.WriteAllBytes(Path.Combine(A, "r1.bin"), Bytes(5000)); // ten sam rozmiar, inna treść
        File.WriteAllBytes(Path.Combine(C, "r2.bin"), Bytes(5000));
        var bigHead = Bytes(200_000); // wspólny początek, różny koniec
        var big2 = (byte[])bigHead.Clone();
        big2[^1] ^= 0xFF;
        File.WriteAllBytes(Path.Combine(A, "duzy1.iso"), bigHead);
        File.WriteAllBytes(Path.Combine(C, "duzy2.iso"), big2);
        var bigSame = Bytes(300_000);
        File.WriteAllBytes(Path.Combine(A, "film.mp4"), bigSame);
        File.WriteAllBytes(Path.Combine(C, "film.mp4"), bigSame);
        File.WriteAllBytes(Path.Combine(A, "pusty1.txt"), Array.Empty<byte>());
        File.WriteAllBytes(Path.Combine(B, "pusty2.txt"), Array.Empty<byte>());
        File.WriteAllText(Path.Combine(A, "maly.txt"), "abc");
        File.WriteAllText(Path.Combine(C, "maly.txt"), "abc");
        var edge = Bytes(DuplicateFinder.PrefixBytes);
        File.WriteAllBytes(Path.Combine(A, "granica.dat"), edge);
        File.WriteAllBytes(Path.Combine(B, "granica.dat"), edge);
        var now = DateTime.Now;
        File.SetLastWriteTime(Path.Combine(A, "zdjecie.jpg"), now.AddDays(-5));
        File.SetLastWriteTime(Path.Combine(B, "zdjecie (kopia).jpg"), now.AddDays(-30));
        File.SetLastWriteTime(Path.Combine(Bsub, "inna nazwa.jpg"), now.AddDays(-1));

        var finder = new DuplicateFinder(new[] { A, B, C, Bsub }); // Bsub w B - bez podwójnego liczenia
        var groups = await finder.RunAsync();
        string G(DuplicateGroup g) => string.Join("+", g.Files.Select(f => f.Name));
        var all = string.Join(" | ", groups.Select(G));
        Assert.Equal(3, finder.Roots.Count);
        var photo = groups.FirstOrDefault(g => g.Files.Any(f => f.Name == "zdjecie.jpg"));
        Assert.NotNull(photo);
        Assert.Equal(3, photo!.Count);
        Assert.DoesNotContain(groups, g => g.Files.Any(f => f.Name.StartsWith("r1")));
        Assert.DoesNotContain(groups, g => g.Files.Any(f => f.Name.StartsWith("duzy")));
        Assert.Contains(groups, g => g.Files.All(f => f.Name == "film.mp4") && g.Count == 2);
        Assert.Contains(groups, g => g.Files.All(f => f.Name == "granica.dat") && g.Count == 2);
        Assert.DoesNotContain(groups, g => g.Files.Any(f => f.Name.StartsWith("pusty")));
        Assert.DoesNotContain(groups, g => g.Files.Any(f => f.Name == "maly.txt"));
        // Odzyskany program oczekiwał 4 grup, ale z jego danych wychodzą 3 (zdjęcia, film, granica) - odtworzenie z logów zgubiło jeden plik.
        Assert.True(groups.Count == 3, all);
        Assert.Equal(10000, photo.Wasted);
        Assert.True(finder.Progress is { Running: false, Cancelled: false, Groups: 3 } p && p.Files >= 13, finder.Progress.ToString());

        var withSmall = await new DuplicateFinder(new[] { d }, new DuplicateOptions { SkipSmall = false }).RunAsync();
        Assert.Contains(withSmall, g => g.Files.All(f => f.Name == "maly.txt"));
        Assert.DoesNotContain(withSmall, g => g.Files.Any(f => f.Name.StartsWith("pusty")));

        // Reguły zaznaczania.
        DuplicateFinder.Mark(groups, DuplicateKeep.Oldest);
        Assert.Equal("zdjecie (kopia).jpg", photo.Files.Single(f => !f.IsMarked).Name);
        Assert.Equal(2, photo.MarkedCount);
        Assert.All(groups, g => Assert.Equal(g.Count - 1, g.MarkedCount));
        DuplicateFinder.Mark(groups, DuplicateKeep.Newest);
        Assert.Equal("inna nazwa.jpg", photo.Files.Single(f => !f.IsMarked).Name);
        int touched = DuplicateFinder.Mark(groups, DuplicateKeep.InFolder, A);
        Assert.Equal("zdjecie.jpg", photo.Files.Single(f => !f.IsMarked).Name);
        Assert.Equal(3, touched);
        DuplicateFinder.Mark(groups, DuplicateKeep.InFolder, B);
        Assert.Equal(2, photo.Files.Count(f => !f.IsMarked)); // B z podfolderem - dwie kopie zostają
        Assert.Equal("zdjecie.jpg", photo.Files.Single(f => f.IsMarked).Name);
        var film = groups.First(g => g.Files.All(f => f.Name == "film.mp4"));
        Assert.Equal(0, film.MarkedCount); // grupa bez kopii w folderze - bez zaznaczeń

        // Zabezpieczenie: wszystkie zaznaczone.
        DuplicateFinder.Mark(groups, DuplicateKeep.Oldest);
        foreach (var f in photo.Files) f.IsMarked = true;
        var plan = DuplicateFinder.PlanDelete(groups);
        Assert.Equal(1, plan.GroupsAllMarked);
        Assert.DoesNotContain(plan.Files, f => f.Group == photo);
        Assert.Equal(2, plan.Files.Count); // film i granica
        // Zostawiana kopia zniknęła z dysku.
        DuplicateFinder.Mark(groups, DuplicateKeep.Oldest);
        File.Delete(film.Files.Single(f => !f.IsMarked).Path);
        plan = DuplicateFinder.PlanDelete(groups);
        Assert.Equal(1, plan.GroupsKeptMissing);
        Assert.DoesNotContain(plan.Files, f => f.Group == film);
        // Zostawiana kopia zmieniła rozmiar.
        var keptEdge = groups.First(g => g.Files.All(f => f.Name == "granica.dat")).Files.Single(f => !f.IsMarked);
        File.WriteAllText(keptEdge.Path, "zmieniony");
        plan = DuplicateFinder.PlanDelete(groups);
        Assert.Equal(2, plan.GroupsKeptMissing);
        Assert.Equal(2, plan.Files.Count);
        Assert.All(plan.Files, f => Assert.Same(photo, f.Group));
        Assert.Equal(10000, plan.Bytes);

        var after = DuplicateFinder.Forget(groups, plan.Files.Select(f => f.Path));
        Assert.DoesNotContain(after, g => g.Files.Any(f => f.Name.Contains("zdjecie")));
        Assert.Equal(groups.Count - 1, after.Count);

        var rows = groups.SelectMany(DuplicateRow.For).ToList();
        Assert.Equal(groups.Count, rows.Count(x => x.IsGroup));
        Assert.Equal(groups.Sum(g => g.Count), rows.Count(x => x.IsFile));
        Assert.StartsWith("3 kopie po", photo.Header);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var df = new DuplicateFinder(new[] { d });
        Assert.Empty(await df.RunAsync(cts.Token));
        Assert.True(df.Progress.Cancelled);
        Assert.False(df.Progress.Running);
    }

    [Fact]
    public async Task Symlinks_are_not_followed_by_search_or_duplicates()
    {
        var l = Path.Combine(_root, "linki");
        var target = Path.Combine(_root, "cel");
        Directory.CreateDirectory(l);
        Directory.CreateDirectory(target);
        var content = Bytes(4000);
        File.WriteAllBytes(Path.Combine(target, "oryginal.bin"), content);
        File.WriteAllText(Path.Combine(target, "notatka.txt"), "dowiązany sekret");
        Directory.CreateSymbolicLink(Path.Combine(l, "folder-link"), target);
        File.CreateSymbolicLink(Path.Combine(l, "plik-link.bin"), Path.Combine(target, "oryginal.bin"));
        File.WriteAllBytes(Path.Combine(l, "kopia.bin"), content);
        Assert.Empty(await Search(l, "dowiązany"));
        Assert.Empty(await new DuplicateFinder(new[] { l }).RunAsync());
    }
}
