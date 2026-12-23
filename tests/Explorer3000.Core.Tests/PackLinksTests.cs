using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>
/// „Spakuj…” z opcją „Dowiązania symboliczne zapisuj jako dowiązania” i wypakowanie takich archiwów z powrotem do
/// dowiązań - bez wyjścia poza folder docelowy.
/// </summary>
public sealed class PackLinksTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("e3k-links-").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    string P(params string[] parts) => Path.Combine(parts.Prepend(_dir).ToArray());

    const string Secret = "tajne-poza-pakowanym-folderem-9c1f";

    /// <summary>Folder „paczka” z dowiązaniami wszystkich rodzajów i dowiązanie „skrót” wskazane obok niego.</summary>
    string[] Source()
    {
        Directory.CreateDirectory(P("src", "paczka", "bin"));
        File.WriteAllText(P("src", "paczka", "bin", "uruchom.sh"), "#!/bin/sh\necho ok\n");
        File.WriteAllText(P("sekret.txt"), Secret);
        Directory.CreateDirectory(P("obcy"));
        File.WriteAllText(P("obcy", "plik.txt"), Secret);
        File.CreateSymbolicLink(P("src", "paczka", "plikowe"), "bin/uruchom.sh");
        Directory.CreateSymbolicLink(P("src", "paczka", "folderowe"), "bin");
        File.CreateSymbolicLink(P("src", "paczka", "zażółć ł"), "nie ma takiego");
        File.CreateSymbolicLink(P("src", "paczka", "łańcuch"), "plikowe");
        File.CreateSymbolicLink(P("src", "paczka", "bezwzględne"), P("sekret.txt"));
        Directory.CreateSymbolicLink(P("src", "paczka", "na-zewnątrz"), "../../obcy");
        Directory.CreateSymbolicLink(P("src", "skrót"), "paczka/bin");
        return [P("src", "paczka"), P("src", "skrót")];
    }

    public static TheoryData<Archives.PackFormat> Formats()
    {
        var data = new TheoryData<Archives.PackFormat> { Archives.PackFormat.Zip, Archives.PackFormat.TarGz };
        if (SevenZip.StoresLinks) data.Add(Archives.PackFormat.SevenZip);
        return data;
    }

    static string? Link(string path) => new FileInfo(path).LinkTarget;

    static void AssertNoSecret(string folder)
    {
        foreach (var file in Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }))
            if (Link(file) == null) Assert.DoesNotContain(Secret, File.ReadAllText(file));
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public async Task Links_are_stored_as_links_and_come_back(Archives.PackFormat format)
    {
        if (OperatingSystem.IsWindows()) return;
        var sources = Source();
        var archive = P("a" + Archives.Extension(format));
        var unrestorable = new List<string>();
        var warnings = await Archives.PackAsync(sources, archive, format, null, default, keepLinks: true, unrestorable);
        Assert.Empty(warnings);
        // Zapisane, ale program ich nie wypakuje: ścieżka bezwzględna i „..” ponad korzeń archiwum.
        Assert.Equal(new[] { "paczka/bezwzględne", "paczka/na-zewnątrz" }, unrestorable.Select(l => l.Split(" → ")[0]).Order().ToArray());

        // Treść celów nie trafiła do archiwum: ani pod nazwą dowiązania, ani w środku folderu.
        var names = Archives.List(archive, "paczka").Select(e => e.Name).ToList();
        foreach (var link in new[] { "plikowe", "folderowe", "zażółć ł", "łańcuch", "bezwzględne", "na-zewnątrz" })
            Assert.Contains(link, names);
        Assert.Throws<DirectoryNotFoundException>(() => Archives.List(archive, "paczka/na-zewnątrz"));
        Assert.Throws<DirectoryNotFoundException>(() => Archives.List(archive, "skrót"));

        var target = P("wynik", "głębiej");
        var skipped = await Archives.ExtractAsync([Archives.Combine(archive, "paczka"), Archives.Combine(archive, "skrót")], target, null, default);

        Assert.Equal("bin/uruchom.sh", Link(Path.Combine(target, "paczka", "plikowe")));
        Assert.Equal("bin", Link(Path.Combine(target, "paczka", "folderowe")));
        Assert.Equal("nie ma takiego", Link(Path.Combine(target, "paczka", "zażółć ł")));
        Assert.Equal("plikowe", Link(Path.Combine(target, "paczka", "łańcuch")));
        Assert.Equal("paczka/bin", Link(Path.Combine(target, "skrót")));
        Assert.Contains("echo ok", File.ReadAllText(Path.Combine(target, "paczka", "łańcuch")));
        Assert.True(File.Exists(Path.Combine(target, "skrót", "uruchom.sh")));
        // Ochrona jak dotąd: nic, co prowadzi na zewnątrz - i komunikat, czego zabrakło.
        Assert.False(FsEntry.Exists(Path.Combine(target, "paczka", "bezwzględne")));
        Assert.False(FsEntry.Exists(Path.Combine(target, "paczka", "na-zewnątrz")));
        Assert.Equal(new[] { "paczka/bezwzględne", "paczka/na-zewnątrz" }, skipped.Select(l => l.Split(':')[0]).Order().ToArray());
        AssertNoSecret(target);
        Assert.NotNull(Archives.SkippedLinksText(skipped));
        Assert.Equal(Secret, File.ReadAllText(P("sekret.txt")));
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public async Task Without_the_option_links_are_skipped_and_reported(Archives.PackFormat format)
    {
        if (OperatingSystem.IsWindows()) return;
        Source();
        var archive = P("a" + Archives.Extension(format));
        var warnings = await Archives.PackAsync([P("src", "paczka")], archive, format, null, default);
        Assert.Contains(warnings, w => w.Contains("(6)")); // sześć dowiązań w folderze - także dla 7z
        Assert.Equal(new[] { "bin" }, Archives.List(archive, "paczka").Select(e => e.Name).ToArray());
    }

    /// <summary>Archiwum z opcją czytają też systemowe narzędzia: to zwykłe dowiązania zip / tar / 7z.</summary>
    [Theory]
    [MemberData(nameof(Formats))]
    public async Task Other_programs_see_the_links(Archives.PackFormat format)
    {
        if (!OperatingSystem.IsLinux()) return;
        Source();
        var archive = P("a" + Archives.Extension(format));
        await Archives.PackAsync([P("src", "paczka")], archive, format, null, default, keepLinks: true);
        var target = Directory.CreateDirectory(P("inne")).FullName;
        var (tool, args) = format switch
        {
            Archives.PackFormat.Zip => ("unzip", new[] { "-q", archive, "-d", target }),
            Archives.PackFormat.TarGz => ("tar", ["-xzf", archive, "-C", target]),
            _ => (SevenZip.Exe!, ["x", "-y", "-o" + target, archive]),
        };
        if (!Path.IsPathRooted(tool) && !File.Exists("/usr/bin/" + tool)) return;
        var psi = new ProcessStartInfo(tool) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using (var p = Process.Start(psi)!)
        {
            p.StandardOutput.ReadToEnd();
            p.StandardError.ReadToEnd();
            p.WaitForExit();
        }
        Assert.Equal("bin/uruchom.sh", Link(Path.Combine(target, "paczka", "plikowe")));
        Assert.Equal("bin", Link(Path.Combine(target, "paczka", "folderowe")));
    }

    /// <summary>Po wypakowaniu do folderu tymczasowego zwykła kopia (jak w oknie) zostawia dowiązania dowiązaniami.</summary>
    [Theory]
    [MemberData(nameof(Formats))]
    public async Task Copy_from_the_temporary_folder_keeps_the_links(Archives.PackFormat format)
    {
        if (OperatingSystem.IsWindows()) return;
        var archive = P("a" + Archives.Extension(format));
        await Archives.PackAsync(Source(), archive, format, null, default, keepLinks: true);
        var temp = P("temp");
        await Archives.ExtractAsync([Archives.Combine(archive, "paczka"), Archives.Combine(archive, "skrót")], temp, null, default);
        var target = Directory.CreateDirectory(P("cel")).FullName;
        var plan = Transfer.Plan([Path.Combine(temp, "paczka"), Path.Combine(temp, "skrót")], target, false, default, keepLinks: true);
        plan.TemporarySource = true;
        var result = Transfer.Execute(plan, null, default);
        Assert.Empty(result.Errors);
        Assert.Equal("bin", Link(Path.Combine(target, "paczka", "folderowe")));
        Assert.Equal("nie ma takiego", Link(Path.Combine(target, "paczka", "zażółć ł")));
        Assert.Equal("paczka/bin", Link(Path.Combine(target, "skrót")));
        var undo = Transfer.Undo(false, result.Completed);
        Assert.Empty(undo.Errors);
        Assert.False(FsEntry.Exists(Path.Combine(target, "paczka")));
        Assert.False(FsEntry.Exists(Path.Combine(target, "skrót")));
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public async Task Opening_a_link_in_the_archive_opens_its_target(Archives.PackFormat format)
    {
        if (OperatingSystem.IsWindows()) return;
        Directory.CreateDirectory(P("src", "a", "b"));
        File.WriteAllText(P("src", "a", "cel.txt"), "treść celu");
        File.CreateSymbolicLink(P("src", "a", "b", "w-górę"), "../cel.txt");
        File.CreateSymbolicLink(P("src", "a", "podwójne"), "b/w-górę");
        File.CreateSymbolicLink(P("src", "a", "ucieka"), "../../../etc/hostname");
        var archive = P("a" + Archives.Extension(format));
        await Archives.PackAsync([P("src", "a")], archive, format, null, default, keepLinks: true);
        foreach (var name in new[] { "a/b/w-górę", "a/podwójne" })
            Assert.Equal("treść celu", File.ReadAllText(await Archives.ExtractForOpenAsync(Archives.Combine(archive, name), default)));
        await Assert.ThrowsAsync<IOException>(() => Archives.ExtractForOpenAsync(Archives.Combine(archive, "a/ucieka"), default));
    }

    /// <summary>Dwa wpisy o tej samej nazwie i wielkości w różnych folderach to nie ten sam plik w podglądzie.</summary>
    [Fact]
    public async Task Opening_two_files_of_the_same_name_and_size_gives_both()
    {
        var zip = P("b.zip");
        Zip(zip, ("a/x.txt", "AAAA", false), ("b/x.txt", "BBBB", false));
        Assert.Equal("AAAA", File.ReadAllText(await Archives.ExtractForOpenAsync(Archives.Combine(zip, "a/x.txt"), default)));
        Assert.Equal("BBBB", File.ReadAllText(await Archives.ExtractForOpenAsync(Archives.Combine(zip, "b/x.txt"), default)));
    }

    static void Zip(string path, params (string Name, string Content, bool Link)[] entries)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, content, link) in entries)
        {
            var e = zip.CreateEntry(name);
            if (link) e.ExternalAttributes = unchecked((int)0xA1FF0000);
            using var s = e.Open();
            s.Write(Encoding.UTF8.GetBytes(content));
        }
    }

    public static TheoryData<string[]> Hostile() => new()
    {
        // Dowiązanie w górę, a potem plik „przez nie”.
        new[] { "L:a=..", "F:a/ofiara.txt" },
        new[] { "F:a/ofiara.txt", "L:a=.." },
        // „b → a/..” obok „a → .” - w zapisie zostaje w środku, na dysku prowadzi na zewnątrz.
        new[] { "L:a=.", "L:b=a/..", "F:b/ofiara.txt" },
        new[] { "L:b=a/..", "L:a=." },
        new[] { "L:x=/etc" },
        new[] { "L:x=../ofiara.txt" },
        new[] { "L:d/x=../../ofiara.txt" },
    };

    [Theory]
    [MemberData(nameof(Hostile))]
    public async Task Hostile_zip_links_stay_inside(string[] spec)
    {
        if (OperatingSystem.IsWindows()) return;
        File.WriteAllText(P("ofiara.txt"), "moje");
        var zip = P("zle.zip");
        Zip(zip, spec.Select(s => s.StartsWith("L:") ? (s[2..].Split('=')[0], s[2..].Split('=')[1], true) : (s[2..], "obce", false)).ToArray());
        var target = P("cel");
        await Archives.ExtractAsync(Archives.List(zip, "").Select(e => Archives.Combine(zip, e.Key)).ToList(), target, null, default);
        Assert.Equal("moje", File.ReadAllText(P("ofiara.txt")));
        // Żadne pozostawione dowiązanie nie prowadzi poza folder docelowy.
        foreach (var entry in Directory.EnumerateFileSystemEntries(target, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }))
            if (Link(entry) != null) Assert.True(PathUtil.IsSameOrInside(FsEntry.RealPath(entry), FsEntry.RealPath(target)), entry);
    }

    [Fact]
    public async Task Zip_entry_that_is_not_a_path_stays_a_file()
    {
        var zip = P("c.zip");
        Zip(zip, ("duże", new string('a', 5000), true), ("puste", "", true));
        var target = P("cel");
        await Archives.ExtractAsync([Archives.Combine(zip, "duże"), Archives.Combine(zip, "puste")], target, null, default);
        Assert.Equal(5000, new FileInfo(Path.Combine(target, "duże")).Length);
        Assert.Null(Link(Path.Combine(target, "puste")));
    }

    /// <summary>Jak REPARSE_DATA_BUFFER z Windows: nazwa zastępcza i wyświetlana w UTF-16.</summary>
    static byte[] Reparse(uint tag, string substitute, string print, bool relative)
    {
        var s = Encoding.Unicode.GetBytes(substitute);
        var p = Encoding.Unicode.GetBytes(print);
        var data = new List<byte>();
        data.AddRange(BitConverter.GetBytes(tag));
        data.AddRange(BitConverter.GetBytes((ushort)(12 + s.Length + p.Length)));
        data.AddRange(BitConverter.GetBytes((ushort)0));
        foreach (var n in new[] { 0, s.Length, s.Length, p.Length }) data.AddRange(BitConverter.GetBytes((ushort)n));
        data.AddRange(BitConverter.GetBytes(relative ? 1u : 0u));
        data.AddRange(s);
        data.AddRange(p);
        return data.ToArray();
    }

    /// <summary>Tak 7-Zip na Windows zapisuje dowiązanie w 7z (sam zapis sprawdzany ręcznie na Windows).</summary>
    [Fact]
    public void Windows_reparse_data_gives_the_link_target()
    {
        const uint symlink = 0xA000000C, junction = 0xA0000003;
        Assert.Equal("../bin/a.txt", Archives.ReparseTarget(Reparse(symlink, @"..\bin\a.txt", @"..\bin\a.txt", true)));
        Assert.Equal("bin", Archives.ReparseTarget(Reparse(symlink, "bin", "", true)));
        // Cel bezwzględny dostaje „/” na początku: ochrona przy wypakowaniu go odrzuca.
        Assert.StartsWith("/", Archives.ReparseTarget(Reparse(symlink, @"\??\C:\Windows", @"C:\Windows", false))!);
        Assert.Null(Archives.ReparseTarget(Reparse(junction, @"\??\C:\x", @"C:\x", false)));
        Assert.Null(Archives.ReparseTarget(Encoding.UTF8.GetBytes("zwykły plik, dłuższy niż nagłówek punktu")));
        Assert.Null(Archives.ReparseTarget(Reparse(symlink, "abc", "abc", true)[..22]));
    }

    [Fact]
    public void Pack_report_names_links_that_will_not_be_restored()
    {
        Assert.Null(Archives.PackReport("a.zip", [], []));
        var both = Archives.PackReport("a.zip", ["nieczytelny"], ["p/l → /etc"])!;
        Assert.Contains("nieczytelny", both);
        Assert.Contains("p/l → /etc", both);
        Assert.DoesNotContain("nie wszystko", Archives.PackReport("a.zip", [], ["p/l → /etc"])!);
    }

    [Theory]
    [InlineData("a", "b", true)]
    [InlineData("a/l", "../b", true)]
    [InlineData("a/l", "../../b", false)]
    [InlineData("a/l", "x/../../../b", false)]
    [InlineData("l", "/etc", false)]
    public void Link_stays_in_archive(string name, string target, bool stays) =>
        Assert.Equal(stays, Archives.LinkStaysInArchive(name, target));
}
