using System.Text;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>Rewizja: to, z czym użytkownik ma kontakt przy każdym kliknięciu (panel, kosz, zmiana nazw).</summary>
public sealed class AuditPaneTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("e3k-pane-").FullName;
    readonly List<string> _other = new();

    public void Dispose()
    {
        foreach (var dir in _other.Append(_root))
            try { Directory.Delete(dir, recursive: true); } catch { }
    }

    string P(params string[] parts) => Path.Combine(parts.Prepend(_root).ToArray());

    string Make(string path, string text = "x")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    FreedesktopTrash Trash() => new() { HomeTrash = P("kosz"), MountRoots = () => new[] { "/" }, Uid = 1 };

    // -------- kosz

    /// <summary>Nazwa bliska limitu 255 bajtów: „nazwa.trashinfo” się nie mieści, a plik i tak ma trafić do kosza.</summary>
    [Fact]
    public void Trash_takes_files_with_very_long_names()
    {
        if (OperatingSystem.IsWindows()) return;
        var name = new string('ą', 125) + ".txt"; // 254 bajty
        var t = Trash();
        var first = t.MoveToTrash(Make(P("a", name), "1"));
        var second = t.MoveToTrash(Make(P("a", name), "2"));

        Assert.NotEqual(first.TrashedPath, second.TrashedPath);
        Assert.All(new[] { first, second }, i =>
        {
            Assert.True(Encoding.UTF8.GetByteCount(Path.GetFileName(i.InfoPath)) <= 255);
            Assert.Matches(@"\.txt(\.2)?$", Path.GetFileName(i.TrashedPath));
        });
        var listed = t.List();
        Assert.Equal(2, listed.Count);
        Assert.All(listed, i => Assert.Equal(P("a", name), i.OriginalPath));
        var back = t.Restore(listed.Single(i => i.TrashedPath == first.TrashedPath));
        Assert.Equal("1", File.ReadAllText(back));
    }

    /// <summary>
    /// Bez prawa usunięcia (folder tylko do odczytu) błąd ma być od razu: kopiowanie do kosza najpierw całego pliku
    /// znaczyłoby czekanie na skopiowanie np. 50 GB po to, żeby się dowiedzieć, że nie wolno.
    /// </summary>
    [Fact]
    public void File_that_may_not_be_removed_is_not_copied_to_the_trash_first()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        var file = Make(P("stały", "duży.bin"));
        var unread = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastAccessTimeUtc(file, unread); // starszy niż data zmiany: każdy odczyt by go przesunął (relatime)
        File.SetUnixFileMode(P("stały"), UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            Assert.ThrowsAny<UnauthorizedAccessException>(() => Trash().MoveToTrash(file));
            Assert.Equal(unread, File.GetLastAccessTimeUtc(file));
            Assert.Empty(Trash().List());
        }
        finally { File.SetUnixFileMode(P("stały"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
    }

    /// <summary>Dwa przywrócenia na to samo miejsce naraz (dwa okna, Dolphin): żaden plik nie może zginąć.</summary>
    [Fact]
    public void Restoring_two_items_to_one_path_at_once_never_loses_a_file()
    {
        if (OperatingSystem.IsWindows()) return;
        var t = Trash();
        int lost = 0;
        for (int r = 0; r < 200; r++)
        {
            var path = P($"r{r}", "plik.txt");
            var a = t.MoveToTrash(Make(path, "a"));
            var b = t.MoveToTrash(Make(path, "b"));
            using var start = new Barrier(2);
            Thread Worker(TrashItem item)
            {
                var th = new Thread(() =>
                {
                    start.SignalAndWait();
                    try { t.Restore(item); }
                    catch (IOException) { }
                });
                th.Start();
                return th;
            }
            var first = Worker(a);
            var second = Worker(b);
            first.Join();
            second.Join();
            var back = Directory.GetFiles(P($"r{r}")).Select(File.ReadAllText).Order().ToArray();
            if (!back.SequenceEqual(new[] { "a", "b" })) lost++;
        }
        Assert.Equal(0, lost);
    }

    /// <summary>
    /// Dowiązanie z innego systemu plików niż kosz (udział sieciowy, zagnieżdżony podwolumin): w koszu ma zostać
    /// dowiązaniem, a nie kopią pliku, na który wskazuje.
    /// </summary>
    [Fact]
    public void Link_from_another_filesystem_stays_a_link_in_the_trash()
    {
        if (OperatingSystem.IsWindows() || !Directory.Exists("/dev/shm")) return;
        var far = Directory.CreateDirectory(Path.Combine("/dev/shm", "e3k-pane-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        _other.Add(far);
        var target = Make(P("cel.txt"), "cel");
        var link = Path.Combine(far, "skrót");
        File.CreateSymbolicLink(link, target);
        var folderLink = Path.Combine(far, "do folderu");
        Directory.CreateSymbolicLink(folderLink, P("cele"));
        Make(P("cele", "w środku"), "w");

        var t = Trash();
        foreach (var path in new[] { link, folderLink })
        {
            var item = t.MoveToTrash(path);
            Assert.NotNull(new FileInfo(item.TrashedPath).LinkTarget);
            Assert.False(File.Exists(path) || Directory.Exists(path));
            var back = t.Restore(item);
            Assert.NotNull(new FileInfo(back).LinkTarget);
        }
        Assert.Equal("cel", File.ReadAllText(target));
        Assert.Equal("w", File.ReadAllText(P("cele", "w środku")));
    }

    /// <summary>Opróżnianie dodaje prawo zapisu folderom tylko do odczytu - nigdy temu, na co wskazuje dowiązanie.</summary>
    [Fact]
    public void Emptying_the_trash_never_changes_permissions_behind_a_link()
    {
        if (OperatingSystem.IsWindows()) return;
        const UnixFileMode readOnly = UnixFileMode.UserRead | UnixFileMode.UserExecute;
        Make(P("obcy", "głębiej", "plik"));
        Make(P("usuwany", "tylko do odczytu", "x"));
        Directory.CreateSymbolicLink(P("usuwany", "tylko do odczytu", "skrót"), P("obcy"));
        File.SetUnixFileMode(P("usuwany", "tylko do odczytu"), readOnly);
        File.SetUnixFileMode(P("obcy", "głębiej"), readOnly);
        File.SetUnixFileMode(P("obcy"), readOnly);
        try
        {
            var t = Trash();
            t.MoveToTrash(P("usuwany"));
            Assert.Empty(t.Empty());
            Assert.True(t.IsEmpty());
            Assert.Equal(readOnly, File.GetUnixFileMode(P("obcy")));
            Assert.Equal(readOnly, File.GetUnixFileMode(P("obcy", "głębiej")));
            Assert.True(File.Exists(P("obcy", "głębiej", "plik")));
        }
        finally
        {
            foreach (var d in new[] { P("obcy"), P("obcy", "głębiej") })
                File.SetUnixFileMode(d, readOnly | UnixFileMode.UserWrite);
        }
    }

    /// <summary>Pełny dysk z koszem: błąd ma mówić o dysku, nic nie znika i w koszu nie zostają resztki.</summary>
    [Fact]
    public void Trash_on_a_full_disk_keeps_the_file_and_leaves_nothing_behind()
    {
        var dir = Environment.GetEnvironmentVariable("E3K_SMALLFS_DIR"); // mały system plików: tools/test-fs.sh
        if (dir == null) return;
        var root = Directory.CreateDirectory(Path.Combine(dir, "t" + Guid.NewGuid().ToString("N")[..8])).FullName;
        _other.Add(root);
        var t = new FreedesktopTrash { HomeTrash = Path.Combine(root, "kosz"), MountRoots = () => new[] { "/" }, Uid = 1 };
        var big = P("duży");
        File.WriteAllBytes(big, new byte[3_000_000]); // z innego dysku: do kosza tylko przez kopię, która się nie zmieści
        var ex = Assert.ThrowsAny<IOException>(() => t.MoveToTrash(big));
        Assert.DoesNotContain("przepełniony", ex.Message);
        Assert.Equal(3_000_000, new FileInfo(big).Length);
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(root, "kosz", "files")));
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(root, "kosz", "info")));

        var filler = Path.Combine(root, "zapchaj");
        try
        {
            using var f = new FileStream(filler, FileMode.Create);
            var block = new byte[4096];
            while (true) f.Write(block);
        }
        catch (IOException) { }
        ex = Assert.ThrowsAny<IOException>(() => t.MoveToTrash(big)); // nie ma nawet miejsca na opis
        Assert.DoesNotContain("przepełniony", ex.Message);
        Assert.True(File.Exists(big));
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(root, "kosz", "info")));
    }

    // -------- własne akcje: nazwa pliku to dane, nie polecenie

    static readonly string[] Nasty =
    {
        "zwykły plik.txt", "$(touch PWNED).jpg", "`touch PWNED`.jpg", "a\"; touch PWNED; \".txt", "a'; touch PWNED; '.txt",
        "a\\", "x$HOME;y&z|w>v.txt", "{name} {dir}.txt", "nowa\nlinia; touch PWNED", "--help",
    };

    /// <summary>Uruchamia polecenie w bash w pustym folderze; zwraca wypisany tekst i sprawdza, że nic się nie wykonało.</summary>
    string Bash(string command)
    {
        var dir = Directory.CreateDirectory(P("sh", Guid.NewGuid().ToString("N")[..8])).FullName;
        var psi = new System.Diagnostics.ProcessStartInfo("bash") { RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = dir };
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add(command);
        using var p = System.Diagnostics.Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEnd();
        var error = p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.False(File.Exists(Path.Combine(dir, "PWNED")), $"wykonało się: {command}");
        Assert.True(p.ExitCode == 0, $"{command}\n{error}");
        return output;
    }

    /// <summary>Skrypt z akcji w terminalu bez pauzy na końcu (przypadki spoza tej listy: AuditProcessTests.P2_*).</summary>
    static string Terminal(string program, string arguments, params string[] paths)
    {
        var argv = CustomCommand.Build(new CustomAction { Program = program, Arguments = arguments }, paths, "/dane", terminal: true, "");
        return argv[2][..argv[2].LastIndexOf("; echo; read", StringComparison.Ordinal)];
    }

    [Theory]
    [InlineData("{path}")]
    [InlineData("\"{path}\"")]
    [InlineData("'{path}'")]
    [InlineData("\"$(printf %s \"{path}\")\"")]
    [InlineData("\"$(printf %s {path})\"")]
    [InlineData("$'{path}'")]
    public void Terminal_action_never_runs_a_file_name(string template)
    {
        if (OperatingSystem.IsWindows()) return;
        foreach (var name in Nasty)
        {
            var path = "/dane/" + name;
            Assert.Equal(path + "|", Bash(Terminal("printf", "'%s|' " + template, path)));
        }
    }

    /// <summary>Przykład z okna akcji: bash -c "file '{path}'; …" - skrypt czyta druga powłoka.</summary>
    [Theory]
    [InlineData("-c \"printf '%s|' '{path}'\"")]
    [InlineData("-c \"printf '%s|' \\\"{path}\\\"\"")]
    [InlineData("-c 'printf \"%s|\" \"{path}\"'")]
    [InlineData("-c 'printf \"%s|\" {path}'")]
    public void Shell_script_argument_never_runs_a_file_name(string template)
    {
        if (OperatingSystem.IsWindows()) return;
        foreach (var name in Nasty)
        {
            var path = "/dane/" + name;
            // W terminalu (powłoka w powłoce)…
            Assert.Equal(path + "|", Bash(Terminal("bash", template, path)));
            // …i bez terminala: skrypt jako jeden argument programu.
            var argv = CustomCommand.Build(new CustomAction { Program = "bash", Arguments = template }, [path], "/dane", terminal: false, "");
            Assert.Equal(3, argv.Count);
            Assert.Equal(path + "|", Bash(argv[2]));
        }
    }

    [Fact]
    public void Action_arguments_keep_one_file_one_argument()
    {
        var paths = new[] { "/dane/a\" -rf \"/.txt", "/dane/b c" };
        List<string> Argv(string arguments) => CustomCommand.Build(new CustomAction { Program = "prog", Arguments = arguments }, paths, "/dane", terminal: false, "");
        Assert.Equal(new[] { "prog", "-n", paths[0], paths[1] }, Argv("-n {paths}"));
        Assert.Equal(new[] { "prog", paths[0], "--out=" + paths[0] + ".bak", "/dane" }, Argv("\"{path}\" --out={path}.bak \"{dir}\""));
    }

    [Fact]
    public void Terminal_action_keeps_pipes_and_gives_each_path_separately()
    {
        if (OperatingSystem.IsWindows()) return;
        Assert.Equal("/dane/a b;/dane/c;", Bash(Terminal("printf", "'%s,' {paths} | tr , ';'", "/dane/a b", "/dane/c")));
    }

    [Fact]
    public void Windows_action_names_stay_data_in_powershell_and_drive_roots_stay_whole()
    {
        Assert.Equal("-Command Set-Location -LiteralPath '\"C:\\a''; calc; ''\"'",
            CustomCommand.WindowsArguments("powershell.exe", "-Command Set-Location -LiteralPath '{dir}'", ["C:\\x"], "C:\\", "C:\\a'; calc; '"));
        Assert.Equal("\"C:\\\\\"", CustomCommand.WindowsArguments("code", "\"{dir}\"", ["C:\\x"], "C:\\", "C:\\"));
        Assert.Equal("/k type \"C:\\a'b\"", CustomCommand.WindowsArguments("cmd.exe", "/k type \"{path}\"", ["C:\\a'b"], "C:\\", "C:\\"));
    }

    // -------- zmiana nazw

    /// <summary>F2 i Enter bez zmian (albo kliknięcie obok) nie może po cichu obciąć spacji z nazwy.</summary>
    [Theory]
    [InlineData("notatka ", "notatka ", "notatka ")]
    [InlineData(" .ukryte", " .ukryte", " .ukryte")]
    [InlineData("a.txt ", "b.txt ", "b.txt ")]
    [InlineData(" a", " b ", " b")]
    [InlineData("a", "  b  ", "b")]
    [InlineData("a ", "b", "b")]
    public void Typed_name_keeps_spaces_the_old_name_had(string current, string typed, string expected) =>
        Assert.Equal(expected, Renamer.TypedName(current, typed));

    [Fact]
    public void Batch_rename_without_changes_leaves_names_with_spaces_and_braces_alone()
    {
        var items = new[] { "koniec spacja ", " początek.txt", "przed kropką .txt", "raport {n} {date}.txt" }
            .Select(n => (Make(P("nazwy", n)), false, new DateTime(2026, 1, 2))).ToList();
        var rows = BatchRename.Compute(items, new BatchRenameOptions { Start = 7 });
        Assert.All(rows, r => Assert.False(r.Changed, $"„{r.OldName}” → „{r.NewName}”"));
        Assert.All(rows, r => Assert.Null(r.Error));
        // Wzór działa jak dotąd, a to, co jest w samej nazwie, nie jest podstawiane.
        var numbered = BatchRename.Compute(items.Skip(3).ToList(), new BatchRenameOptions { Template = "{name} - {n}", Start = 7 });
        Assert.Equal("raport {n} {date} - 7.txt", numbered[0].NewName);
    }

    [Fact]
    public void Dangling_link_can_be_renamed_and_is_never_replaced()
    {
        if (OperatingSystem.IsWindows()) return;
        Directory.CreateDirectory(P("d"));
        File.CreateSymbolicLink(P("d", "skrót"), P("nie-ma"));
        Assert.True(PathUtil.Exists(P("d", "skrót"))); // wyniki wyszukiwania i schowek też go widzą
        var renamed = Renamer.Apply(new[] { new RenameStep(P("d", "skrót"), P("d", "inny")) });
        Assert.Empty(renamed.Errors);
        Assert.NotNull(new FileInfo(P("d", "inny")).LinkTarget);

        Make(P("d", "plik"), "p");
        Assert.True(Renamer.Occupied(P("d", "plik"), P("d", "inny")));
        var refused = Renamer.Apply(new[] { new RenameStep(P("d", "plik"), P("d", "inny")) });
        Assert.Single(refused.Errors);
        Assert.Equal("p", File.ReadAllText(P("d", "plik")));
        Assert.NotNull(new FileInfo(P("d", "inny")).LinkTarget);
    }

    /// <summary>Pendrive / udział bez rozróżniania wielkości liter: sama zmiana wielkości to nie kolizja.</summary>
    [Fact]
    public void Case_only_rename_on_a_case_insensitive_disk_works()
    {
        var dir = Environment.GetEnvironmentVariable("E3K_CASEFOLD_DIR"); // tools/test-fs.sh
        if (dir == null) return;
        var root = Directory.CreateDirectory(Path.Combine(dir, "t" + Guid.NewGuid().ToString("N")[..8])).FullName;
        _other.Add(root);
        var file = Make(Path.Combine(root, "Foto.JPG"), "f");
        var target = Path.Combine(root, "foto.jpg");
        Assert.False(Renamer.Occupied(file, target));
        var row = Assert.Single(BatchRename.Compute(new[] { (file, false, DateTime.Now) }, new BatchRenameOptions { Case = RenameCase.Lower }));
        Assert.Null(row.Error);
        var result = Renamer.Apply(new[] { new RenameStep(file, target) });
        Assert.Empty(result.Errors);
        Assert.Equal(new[] { "foto.jpg" }, Directory.GetFiles(root).Select(Path.GetFileName));
        Assert.Equal("f", File.ReadAllText(target));
        // Inny plik pod nazwą różniącą się tylko wielkością liter to nadal ta sama nazwa na tym dysku.
        var other = Make(Path.Combine(root, "inny.jpg"), "i");
        Assert.True(Renamer.Occupied(other, Path.Combine(root, "FOTO.jpg")));
    }

    // -------- potoki i urządzenia: samo otwarcie zawiesza okno

    [Fact]
    public async Task Looking_at_a_pipe_or_device_never_opens_it()
    {
        if (OperatingSystem.IsWindows()) return;
        var pipe = P("potok.png");
        using (var p = System.Diagnostics.Process.Start("mkfifo", new[] { pipe })!) p.WaitForExit();
        File.CreateSymbolicLink(P("do potoku"), pipe);
        foreach (var path in new[] { pipe, P("do potoku"), "/dev/zero" })
        {
            var look = Task.Run(() =>
            {
                Assert.True(PathUtil.IsSpecialFile(path));
                Assert.Equal(PreviewKind.Other, Preview.KindOf(path, false));
                Assert.False(Preview.LooksLikeText(path));
                Assert.Equal(ExecKind.None, Executables.Detect(path));
                Assert.Null(ContentSearch.ReadText(path, 1 << 20, out _));
                Assert.ThrowsAny<IOException>(() => Hasher.Sha256(path, default));
                Assert.Equal("application/octet-stream", MimeAssociations.TypeOf(path));
            });
            Assert.True(await Task.WhenAny(look, Task.Delay(5000)) == look, $"czeka na {path}");
            await look;
        }
        Assert.False(PathUtil.IsSpecialFile(Make(P("zwykły"))));
    }

    // -------- zaznaczenie z wyników wyszukiwania: folder razem z czymś, co w nim leży

    [Fact]
    public void Selection_keeps_only_the_outermost_items_but_not_across_links()
    {
        if (OperatingSystem.IsWindows()) return;
        var a = P("a");
        var inside = Make(Path.Combine(a, "sub", "w.txt"));
        var sibling = Make(P("a-2"));
        var outside = Make(P("gdzie indziej", "cel.txt"));
        var link = P("skrót");
        Directory.CreateSymbolicLink(link, Path.GetDirectoryName(outside)!);
        Directory.CreateSymbolicLink(Path.Combine(a, "skrót"), Path.GetDirectoryName(outside)!);

        // Element z folderu idzie razem z folderem - osobno byłby już „nie znaleziony”.
        Assert.Equal(new[] { a, sibling }, PathUtil.TopLevel(new[] { inside, a, sibling, Path.Combine(a, "sub"), a }));
        // Przez dowiązanie to inny plik: usunięcie dowiązania (albo folderu z nim) go nie zabiera.
        var viaLink = Path.Combine(link, "cel.txt");
        Assert.Equal(new[] { link, viaLink }, PathUtil.TopLevel(new[] { link, viaLink }));
        var viaInnerLink = Path.Combine(a, "skrót", "cel.txt");
        Assert.Equal(new[] { a, viaInnerLink }, PathUtil.TopLevel(new[] { a, viaInnerLink }));
    }

    // -------- nazwy udające coś innego

    [Fact]
    public void Display_name_shows_direction_overrides_and_control_characters()
    {
        var spoof = new FileItem { Name = "faktura\u202Efdp.exe", FullPath = "x" };
        Assert.Equal("faktura\uFFFDfdp.exe", spoof.DisplayName);
        Assert.Equal("a\uFFFDb\uFFFDc", PathUtil.Printable("a\nb\u2066c"));
        // Zwykłe nazwy, także arabskie ze znakiem kierunku i emoji, zostają jak są.
        foreach (var name in new[] { "zażółć.txt", "\u200Fملف.txt", "rodzina \U0001F468\u200D\U0001F469.png" })
            Assert.Same(name, PathUtil.Printable(name));
    }
}
