using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Znaleziska losowych testów (<see cref="AuditRandomTransferTests"/> i inne AuditRandom…), zmniejszone do
/// najkrótszego przypadku. Numery z raportu audytu.
/// </summary>
public sealed class AuditRandomFindingsTests : IDisposable
{
    readonly Sandbox _box = new(secondFs: true);
    string A => _box.A;

    public void Dispose() => _box.Dispose();

    static bool Skip => !OperatingSystem.IsLinux() || Sys.IsRoot;

    string Dir(params string[] parts)
    {
        var p = Path.Combine([A, .. parts]);
        Directory.CreateDirectory(p);
        return p;
    }

    static string Make(string path, string text)
    {
        File.WriteAllText(path, text);
        return path;
    }

    TransferResult Exec(string source, string target, bool move, Action<TransferPlan>? choose = null)
    {
        _box.Guard(source);
        _box.Guard(target);
        var plan = Transfer.Plan([source], target, move, default);
        choose?.Invoke(plan);
        return Fuzz.Guarded("Execute", () => Transfer.Execute(plan, null, default), 10, _box.PokeFifos);
    }

    // ------------------------------------------------------------------ L1: potok do folderu bez prawa zapisu

    /// <summary>
    /// Przeniesienie potoku do folderu tylko do odczytu na tym samym dysku zawieszało program na zawsze: zwykła
    /// droga .NET po odmowie zmiany nazwy kopiuje plik, a otwarcie potoku czeka na drugą stronę.
    /// </summary>
    [Fact]
    public void L1_moving_a_pipe_into_a_read_only_folder_ends_with_an_error()
    {
        if (Skip) return;
        var pipe = Path.Combine(Dir("s"), "potok");
        Sys.MkFifo(pipe);
        var target = Dir("t");
        Sys.Chmod(target, 0x16D);

        var res = Exec(pipe, target, move: true);

        Assert.Single(res.Errors);
        Assert.Equal('p', Sys.LStat(pipe)!.Value.Kind);
        Assert.Empty(Directory.GetFileSystemEntries(target));
    }

    /// <summary>To samo przez zmianę nazwy (zbiorcza zmiana nazw, pliki zdalne używają <see cref="PathUtil.Move"/>).</summary>
    [Fact]
    public void L1_renaming_a_pipe_into_a_read_only_folder_ends_with_an_error()
    {
        if (Skip) return;
        var pipe = Path.Combine(Dir("s"), "potok");
        Sys.MkFifo(pipe);
        var target = Dir("t");
        Sys.Chmod(target, 0x16D);

        var ex = Record.Exception(() => Fuzz.Guarded("Move", () => PathUtil.Move(pipe, Path.Combine(target, "nowa")), 10, _box.PokeFifos));
        Assert.True(ex is IOException or UnauthorizedAccessException, ex?.ToString() ?? "brak błędu");
        Assert.Equal('p', Sys.LStat(pipe)!.Value.Kind);
    }

    // ------------------------------------------------------------------ L2: przeniesienie z folderu tylko do odczytu

    /// <summary>
    /// Przeniesienie pliku z folderu tylko do odczytu (ten sam dysk) zgłaszało błąd, ale w celu zostawało twarde
    /// dowiązanie do źródła: „nieprzeniesiony” plik był w obu miejscach, a zmiana jednego zmieniała drugi.
    /// </summary>
    [Fact]
    public void L2_failed_move_out_of_a_read_only_folder_leaves_nothing_in_the_target()
    {
        if (Skip) return;
        var dir = Dir("s");
        var file = Make(Path.Combine(dir, "f"), "treść");
        var target = Dir("t");
        Sys.Chmod(dir, 0x16D);

        var res = Exec(file, target, move: true);

        Assert.Single(res.Errors);
        Assert.Empty(Directory.GetFileSystemEntries(target));
        Assert.Equal(1u, Sys.LStat(file)!.Value.Nlink);
    }

    [Fact]
    public void L2_failed_rename_across_folders_leaves_no_second_name()
    {
        if (Skip) return;
        var dir = Dir("s");
        var file = Make(Path.Combine(dir, "f"), "treść");
        var target = Dir("t");
        Sys.Chmod(dir, 0x16D);

        Assert.ThrowsAny<Exception>(() => PathUtil.Move(file, Path.Combine(target, "f")));
        Assert.Empty(Directory.GetFileSystemEntries(target));
    }

    // ------------------------------------------------------------------ L3, L4, L5: scalanie folderów przy przenoszeniu

    static TransferResult Undo(TransferResult r) => Transfer.Undo(true, r.Completed);

    [Fact]
    public void L3_undo_of_a_merged_move_brings_back_empty_folders_with_their_rights()
    {
        if (Skip) return;
        var project = Dir("s", "projekt");
        var secret = Dir("s", "projekt", "prywatne");
        var empty = Dir("s", "projekt", "puste");
        Make(Path.Combine(secret, "klucz"), "tajne");
        Sys.Chmod(secret, 0x1C0); // 700
        Sys.Chmod(empty, 0x1E8);  // 750
        var time = new DateTime(2020, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        Directory.SetLastWriteTimeUtc(empty, time);
        var target = Dir("t");
        Dir("t", "projekt", "prywatne");
        Dir("t", "projekt", "puste");

        var res = Exec(project, target, move: true);
        Assert.Empty(res.Errors);
        Assert.False(Directory.Exists(project));
        var undo = Undo(res);

        Assert.Empty(undo.Errors);
        Assert.Equal("tajne", File.ReadAllText(Path.Combine(secret, "klucz")));
        Assert.Equal(0x1C0, Sys.LStat(secret)!.Value.Mode);
        Assert.Equal(0x1E8, Sys.LStat(empty)!.Value.Mode);
        Assert.Equal(time, Directory.GetLastWriteTimeUtc(empty));
    }

    /// <summary>Sam pusty folder scalony z istniejącym: znikał, a Cofnij nie miało czego cofnąć.</summary>
    [Fact]
    public void L3_moving_only_an_empty_folder_into_its_namesake_can_be_undone()
    {
        if (Skip) return;
        var empty = Dir("s", "c");
        var target = Dir("t");
        Dir("t", "c");

        var res = Exec(empty, target, move: true);
        Assert.Empty(res.Errors);
        Assert.NotEmpty(res.Completed);
        Assert.Equal(0, res.Done);
        var undo = Undo(res);

        Assert.True(Directory.Exists(empty));
        Assert.Equal(0, undo.Done);
        Assert.Empty(undo.Errors);
    }

    /// <summary>„a/a” przeniesione w górę, do folderu nadrzędnego z „a”: pusty podfolder „a” znikał z celu.</summary>
    [Fact]
    public void L3_moving_a_folder_up_into_its_namesake_keeps_the_empty_folder_inside()
    {
        if (Skip) return;
        var moved = Dir("s", "a", "a");
        Dir("s", "a", "a", "a");

        var res = Exec(moved, Dir("s"), move: true);

        Assert.Empty(res.Errors);
        Assert.True(Directory.Exists(moved), "scalony folder zniknął");
        Assert.Empty(Directory.GetFileSystemEntries(moved));
    }

    [Fact]
    public void L4_redo_of_a_merged_move_removes_the_source_folders_again()
    {
        if (Skip) return;
        var folder = Dir("s", "e");
        Make(Path.Combine(folder, "a"), "a");
        var target = Dir("t");
        Dir("t", "e");

        var res = Exec(folder, target, move: true);
        var undo = Undo(res);
        var redo = Transfer.Redo(true, undo.Completed);

        Assert.Empty(redo.Errors);
        Assert.Equal(1, redo.Done);
        Assert.False(Directory.Exists(folder), "po Ponów został pusty folder źródłowy");
        // I jeszcze raz Cofnij.
        Assert.Empty(Transfer.Undo(true, redo.Completed).Errors);
        Assert.Equal("a", File.ReadAllText(Path.Combine(folder, "a")));
    }

    [Fact]
    public void L5_merged_move_says_when_the_source_folder_cannot_be_removed()
    {
        if (Skip) return;
        var parent = Dir("s");
        var empty = Dir("s", "a");
        var target = Dir("t");
        Dir("t", "a");
        Sys.Chmod(parent, 0x16D);

        var res = Exec(empty, target, move: true);

        Assert.True(Directory.Exists(empty));
        Assert.Single(res.Errors);
    }

    // ------------------------------------------------------------------ L6: Cofnij kopiowania po zmianie oryginału

    /// <summary>
    /// Po skopiowaniu użytkownik zmienił oryginał, potem Ctrl+Z: kopia (jedyny egzemplarz wersji sprzed zmiany)
    /// była usuwana na stałe.
    /// </summary>
    [Fact]
    public void L6_undo_of_a_copy_keeps_it_when_the_original_was_changed_afterwards()
    {
        if (Skip) return;
        var folder = Dir("s", "f");
        var changed = Make(Path.Combine(folder, "umowa"), "wersja 1");
        Make(Path.Combine(folder, "inne"), "bez zmian");
        var target = Dir("t");

        var res = Exec(folder, target, move: false);
        File.WriteAllText(changed, "wersja 2 (poprawiona)");
        var undo = Transfer.Undo(false, res.Completed);

        Assert.Empty(undo.Errors);
        Assert.Equal("wersja 1", File.ReadAllText(Path.Combine(target, "f", "umowa")));
        Assert.False(File.Exists(Path.Combine(target, "f", "inne")));
        Assert.Equal(1, undo.Kept);
    }

    [Fact]
    public void L6_undo_of_a_copied_link_keeps_it_when_the_original_link_was_repointed()
    {
        if (Skip) return;
        var link = Path.Combine(Dir("s"), "skrot");
        _box.Symlink(link, "stary-cel");
        var target = Dir("t");

        var res = Exec(link, target, move: false);
        File.Delete(link);
        _box.Symlink(link, "nowy-cel");
        Transfer.Undo(false, res.Completed);

        Assert.Equal("stary-cel", new FileInfo(Path.Combine(target, "skrot")).LinkTarget);
    }

    /// <summary>Sama zmiana praw albo daty oryginału (treść ta sama) nie zatrzymuje cofania.</summary>
    [Fact]
    public void L6_undo_of_a_copy_removes_it_when_only_rights_or_date_of_the_original_changed()
    {
        if (Skip) return;
        var file = Make(Path.Combine(Dir("s"), "f"), "treść");
        var target = Dir("t");

        var res = Exec(file, target, move: false);
        Sys.Chmod(file, 0x180);
        File.SetLastWriteTimeUtc(file, new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var undo = Transfer.Undo(false, res.Completed);

        Assert.Equal(0, undo.Kept);
        Assert.Empty(Directory.GetFileSystemEntries(target));
    }

    /// <summary>Treść zmieniona z zachowaną datą i rozmiarem (kontener, baza): też zostaje kopia.</summary>
    [Fact]
    public void L6_undo_of_a_copy_keeps_it_when_the_original_changed_keeping_size_and_date()
    {
        if (Skip) return;
        var file = Make(Path.Combine(Dir("s"), "kontener"), "AAAA");
        var target = Dir("t");

        var res = Exec(file, target, move: false);
        var time = File.GetLastWriteTimeUtc(file);
        File.WriteAllText(file, "BBBB");
        File.SetLastWriteTimeUtc(file, time);
        var undo = Transfer.Undo(false, res.Completed);

        Assert.Equal(1, undo.Kept);
        Assert.Equal("AAAA", File.ReadAllText(Path.Combine(target, "kontener")));
    }

    // ------------------------------------------------------------------ L7: dwa kroki trafiają w to samo miejsce

    static void ReplaceAll(TransferPlan plan)
    {
        foreach (var s in plan.Steps.Where(s => s.IsConflict)) s.Choice = ConflictChoice.Replace;
    }

    static List<string> FilesUnder(string dir) =>
        Directory.EnumerateFiles(dir, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint })
            .Select(File.ReadAllText).OrderBy(x => x, StringComparer.Ordinal).ToList();

    /// <summary>
    /// W celu jest folder „p” i dowiązanie „q” do niego. Przeniesienie „p” i „q” ze źródła z „Zastąp wszystkie”:
    /// drugi plik zastępował ten, który przed chwilą przyniósł pierwszy - treść ginęła bezpowrotnie.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void L7_a_later_step_never_replaces_what_this_operation_has_just_written(bool otherDisk)
    {
        if (Skip || otherDisk && _box.B == null) return;
        Make(Path.Combine(Dir("s", "p"), "f"), "z p");
        Make(Path.Combine(Dir("s", "q"), "f"), "z q");
        var target = otherDisk ? Path.Combine(_box.B!, "t") : Path.Combine(A, "t");
        Directory.CreateDirectory(Path.Combine(target, "p"));
        Make(Path.Combine(target, "p", "f"), "stary w celu");
        _box.Symlink(Path.Combine(target, "q"), Path.Combine(target, "p"));

        var plan = Transfer.Plan([Path.Combine(A, "s", "p"), Path.Combine(A, "s", "q")], target, isMove: true, default);
        ReplaceAll(plan);
        var res = Transfer.Execute(plan, null, default);

        Assert.Empty(res.Errors);
        Assert.Equal(["z p", "z q"], FilesUnder(target));
    }

    /// <summary>To samo, gdy pierwszy krok nie był konfliktem (zmiana nazwy na tym samym dysku).</summary>
    [Fact]
    public void L7_a_moved_file_is_not_replaced_by_the_next_one()
    {
        if (Skip) return;
        Make(Path.Combine(Dir("s", "p"), "f"), "z p");
        Make(Path.Combine(Dir("s", "q"), "g"), "g");
        var second = Path.Combine(Dir("s", "r"), "f");
        Make(second, "z r");
        var target = Dir("t");
        Make(Path.Combine(Dir("t", "p"), "g"), "g w celu");
        _box.Symlink(Path.Combine(target, "r"), Path.Combine(target, "p"));

        var plan = Transfer.Plan([Path.Combine(A, "s", "p"), Path.Combine(A, "s", "r")], target, isMove: true, default);
        // Plan powstał, gdy pod „t/r/f” nic nie było; po pierwszym kroku jest tam plik z „p”.
        ReplaceAll(plan);
        var res = Transfer.Execute(plan, null, default);

        Assert.Equal(["g w celu", "z p", "z r"], FilesUnder(target));
        Assert.Empty(res.Errors);
    }

    /// <summary>
    /// Cel bez rozróżniania wielkości liter (pendrive FAT/exFAT, NTFS, udział SMB): pliki „foto.jpg” i „Foto.jpg” ze
    /// źródła to tam jedna nazwa. „Zastąp wszystkie” przy przenoszeniu kasowało pierwszy z nich; bez konfliktu drugi
    /// kończył się błędem „już istnieje”. Potrzebuje E3K_CASEFOLD_DIR (tools/test-fs.sh).
    /// </summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void L7_case_insensitive_target_keeps_both_files(bool existing, bool move)
    {
        if (!OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("E3K_CASEFOLD_DIR") is not { Length: > 0 } fold) return;
        var target = Path.Combine(fold, $"l7-{existing}-{move}");
        Directory.CreateDirectory(target);
        try
        {
            var lower = Make(Path.Combine(Dir("s"), "foto.jpg"), "małe");
            var upper = Make(Path.Combine(Dir("s"), "Foto.jpg"), "wielkie");
            if (existing) Make(Path.Combine(target, "foto.jpg"), "stare w celu");

            var plan = Transfer.Plan([lower, upper], target, move, default);
            ReplaceAll(plan);
            var res = Transfer.Execute(plan, null, default);

            Assert.Empty(res.Errors);
            Assert.Equal(["małe", "wielkie"], FilesUnder(target));
        }
        finally
        {
            Directory.Delete(target, true);
        }
    }

    /// <summary>To samo dla folderów: „Dok” i „dok” nie zlewają się po cichu w jeden.</summary>
    [Fact]
    public void L7_case_insensitive_target_keeps_folders_apart()
    {
        if (!OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("E3K_CASEFOLD_DIR") is not { Length: > 0 } fold) return;
        var target = Path.Combine(fold, "l7-foldery");
        Directory.CreateDirectory(target);
        try
        {
            Make(Path.Combine(Dir("s", "Dok"), "a"), "z wielkiej");
            Make(Path.Combine(Dir("s", "dok"), "b"), "z małej");

            var res = Transfer.Execute(Transfer.Plan([Path.Combine(A, "s", "Dok"), Path.Combine(A, "s", "dok")], target, true, default), null, default);

            Assert.Empty(res.Errors);
            Assert.Equal(2, Directory.GetDirectories(target).Length);
        }
        finally
        {
            Directory.Delete(target, true);
        }
    }

    /// <summary>Kopiowany folder z „Dok” i „dok” w środku: na takim dysku nie zlewają się w jeden.</summary>
    [Fact]
    public void L7_case_insensitive_target_keeps_names_inside_a_copied_folder_apart()
    {
        if (!OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("E3K_CASEFOLD_DIR") is not { Length: > 0 } fold) return;
        var target = Path.Combine(fold, "l7-wnetrze");
        Directory.CreateDirectory(target);
        try
        {
            Make(Path.Combine(Dir("s", "x", "Dok"), "a"), "z wielkiej");
            Make(Path.Combine(Dir("s", "x", "dok"), "a"), "z małej");
            Make(Path.Combine(A, "s", "x", "f"), "małe");
            Make(Path.Combine(A, "s", "x", "F"), "wielkie");

            var res = Exec2(Path.Combine(A, "s", "x"), target);

            Assert.Empty(res.Errors);
            Assert.Equal(["małe", "wielkie", "z małej", "z wielkiej"], FilesUnder(target));
        }
        finally
        {
            Directory.Delete(target, true);
        }
    }

    static TransferResult Exec2(string source, string target) => Transfer.Execute(Transfer.Plan([source], target, true, default), null, default);

    // ------------------------------------------------------------------ A1: wypakowanie poza folder docelowy

    /// <summary>Archiwum tar: (nazwa, cel dowiązania albo null = plik, treść).</summary>
    static void WriteTar(string path, params (string Name, string? Link, string Text)[] entries)
    {
        using var file = File.Create(path);
        using var tar = new System.Formats.Tar.TarWriter(file, System.Formats.Tar.TarEntryFormat.Pax);
        foreach (var (name, link, text) in entries)
        {
            var entry = new System.Formats.Tar.PaxTarEntry(link != null ? System.Formats.Tar.TarEntryType.SymbolicLink : System.Formats.Tar.TarEntryType.RegularFile, name);
            if (link != null) entry.LinkName = link;
            else entry.DataStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text));
            tar.WriteEntry(entry);
        }
    }

    static void ExtractAll(string archive, string target) =>
        Archives.ExtractAsync(Archives.ListItems(archive, showHidden: true).Select(i => i.FullPath).ToList(), target, null, default).GetAwaiter().GetResult();

    /// <summary>Wszystkie pliki i dowiązania pod folderem, bez wchodzenia w dowiązania.</summary>
    static List<string> Everything(string root) =>
        Sandbox.Walk(root).Where(e => e.Stat.Kind != 'd').Select(e => Path.GetRelativePath(root, e.Path)).OrderBy(x => x, StringComparer.Ordinal).ToList();

    /// <summary>
    /// „a → .”, „b → a/..”, plik „b/evil”: każde dowiązanie z osobna wygląda na prowadzące do środka, a „b” to
    /// naprawdę rodzic folderu docelowego. Wypakowanie zapisywało tam plik (dalsze ogniwa - gdziekolwiek).
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A1_a_chain_of_links_in_an_archive_cannot_write_outside_the_target(bool fileFirst)
    {
        if (Skip) return;
        var work = Dir("x", "y");
        var archive = Path.Combine(work, "zle.tar");
        var chain = new (string, string?, string)[] { ("a", ".", ""), ("b", "a/..", ""), ("c", "b/..", "") };
        var files = new (string, string?, string)[] { ("b/evil", null, "1"), ("c/evil2", null, "2"), ("zwykly", null, "3") };
        WriteTar(archive, fileFirst ? [.. files, .. chain] : [.. chain, .. files]);
        var target = Path.Combine(work, "cel");

        ExtractAll(archive, target);

        // Poza celem nie powstało nic, a w celu żadne dowiązanie nie prowadzi na zewnątrz.
        Assert.Equal(["y/zle.tar"], Everything(Path.Combine(A, "x")).Where(f => !f.StartsWith("y/cel/", StringComparison.Ordinal)).ToList());
        foreach (var (path, st) in Sandbox.Walk(target))
            if (st.Kind == 'l') Assert.True(FsEntry.IsSameOrInside(FsEntry.RealPath(path), target), path);
        Assert.Equal("1", File.ReadAllText(Path.Combine(target, "b", "evil")));
        Assert.Equal("3", File.ReadAllText(Path.Combine(target, "zwykly")));
    }

    [Fact]
    public void A1_extraction_does_not_write_through_a_link_already_in_the_target()
    {
        if (Skip) return;
        var outside = Dir("obok");
        var victim = Make(Path.Combine(outside, "wazny"), "ważne");
        var work = Dir("x", "y");
        var target = Dir("x", "y", "cel");
        _box.Symlink(Path.Combine(target, "docs"), outside);
        _box.Symlink(Path.Combine(target, "plik"), victim);
        var archive = Path.Combine(work, "a.tar");
        WriteTar(archive, ("docs/wazny", null, "podmiana"), ("docs/nowy", null, "n"), ("plik", null, "p"));

        ExtractAll(archive, target);

        Assert.Equal("ważne", File.ReadAllText(victim));
        Assert.Equal([victim], Directory.GetFileSystemEntries(outside));
        Assert.Equal("p", File.ReadAllText(Path.Combine(target, "plik")));
        Assert.Null(FsEntry.LinkTarget(Path.Combine(target, "plik")));
    }

    // ------------------------------------------------------------------ A2: twarde dowiązania w tar

    /// <summary>
    /// Tar z twardymi dowiązaniami (robi je GNU tar dla każdego kolejnego imienia pliku): wypakowywane jako
    /// dowiązania symboliczne względem złego folderu - puste, a przy wypakowaniu samego podfolderu bez treści.
    /// </summary>
    [Theory]
    [InlineData("h.tar")]
    [InlineData("h.tar.gz")]
    public void A2_tar_hard_links_come_out_with_their_content(string name)
    {
        if (Skip) return;
        var src = Dir("zrodlo");
        Directory.CreateDirectory(Path.Combine(src, "d"));
        var first = Make(Path.Combine(src, "drugie.txt"), "treść");
        Sys.HardLink(first, Path.Combine(src, "d", "oryginal.txt"));
        Sys.HardLink(first, Path.Combine(src, "d", "twarde.txt"));
        _box.Symlink(Path.Combine(src, "miekkie"), "d/oryginal.txt");
        var archive = Path.Combine(A, name);
        var tar = new System.Diagnostics.ProcessStartInfo("tar") { WorkingDirectory = src };
        // Kolejność z góry: „drugie.txt” jest plikiem, pozostałe dwie nazwy - twardymi dowiązaniami do niego.
        foreach (var a in new[] { name.EndsWith(".gz", StringComparison.Ordinal) ? "-czf" : "-cf", archive, "drugie.txt", "d", "miekkie" }) tar.ArgumentList.Add(a);
        using (var p = System.Diagnostics.Process.Start(tar)!)
        {
            p.WaitForExit();
            Assert.Equal(0, p.ExitCode);
        }

        var all = Path.Combine(A, "wszystko");
        ExtractAll(archive, all);
        Assert.Equal("d/oryginal.txt", FsEntry.LinkTarget(Path.Combine(all, "miekkie")));
        foreach (var f in new[] { "drugie.txt", "d/oryginal.txt", "d/twarde.txt", "miekkie" })
            Assert.Equal("treść", File.ReadAllText(Path.Combine(all, f)));

        var part = Path.Combine(A, "czesc");
        Archives.ExtractAsync([Path.Combine(archive, "d")], part, null, default).GetAwaiter().GetResult();
        Assert.Equal(["d/oryginal.txt", "d/twarde.txt"], Everything(part));
        foreach (var f in Everything(part))
        {
            Assert.Null(FsEntry.LinkTarget(Path.Combine(part, f)));
            Assert.Equal("treść", File.ReadAllText(Path.Combine(part, f)));
        }
    }

    /// <summary>Nowa linia w długiej albo polskiej nazwie: tar.gz z „Spakuj” nie dawał się potem odczytać.</summary>
    [Fact]
    public void P3_a_new_line_in_a_name_survives_tar_gz()
    {
        if (Skip) return;
        var src = Dir("src");
        string[] names = ["a\nb", "ż\r\ny=1\n", new string('ą', 100) + "\nx"];
        foreach (var n in names) Make(Path.Combine(src, n), n);
        var archive = Path.Combine(A, "w.tar.gz");

        Archives.PackAsync([src], archive, Archives.PackFormat.TarGz, null, default).GetAwaiter().GetResult();
        var output = Dir("wyjete");
        ExtractAll(archive, output);

        foreach (var n in names) Assert.Equal(n, File.ReadAllText(Path.Combine(output, "src", n)));
        Assert.Equal(names.Length, Everything(output).Count);
    }

    /// <summary>Zaznaczone dowiązanie w kółko przerywało całe pakowanie błędem.</summary>
    [Fact]
    public void P4_a_selected_self_link_is_skipped_by_packing()
    {
        if (Skip) return;
        var src = Dir("src");
        var file = Make(Path.Combine(src, "f"), "f");
        var loop = Path.Combine(src, "a");
        _box.Symlink(loop, "a");
        var archive = Path.Combine(A, "w.zip");

        var warnings = Archives.PackAsync([loop, file], archive, Archives.PackFormat.Zip, null, default).GetAwaiter().GetResult();

        Assert.Single(warnings);
        var output = Dir("wyjete");
        ExtractAll(archive, output);
        Assert.Equal(["f"], Everything(output));
    }

    /// <summary>Kopia przyrostowa GNU tar: pusty folder ginął przy wypakowaniu.</summary>
    [Fact]
    public void P5_an_incremental_tar_keeps_empty_folders()
    {
        if (Skip) return;
        Dir("src", "pusty");
        Make(Path.Combine(Dir("src"), "f"), "f");
        var archive = Path.Combine(A, "w.tar.gz");
        Tar("--format=gnu", "-g", Path.Combine(A, "stan"), "-czf", archive, "src");

        var output = Dir("wyjete");
        ExtractAll(archive, output);

        Assert.True(Directory.Exists(Path.Combine(output, "src", "pusty")));
    }

    /// <summary>
    /// Plik rzadki w formacie pax wypakowywał się bez błędu jako okrojony plik pod nazwą „GNUSparseFile.N/…”. Dziś wychodzi
    /// cały, a najstarszą odmianę, której mapy nie da się odczytać przez .NET, program odmawia z podpowiedzią.
    /// </summary>
    [Theory]
    [InlineData("1.0", true)]
    [InlineData("0.0", false)]
    public void P6_a_pax_sparse_file_comes_out_whole_or_not_at_all(string version, bool supported)
    {
        if (Skip) return;
        var file = Path.Combine(Dir("src"), "obraz");
        using (var f = File.Create(file))
        {
            f.Write(new byte[4096].Select(_ => (byte)1).ToArray());
            f.Position = 1 << 20;
            f.WriteByte(2);
        }
        var archive = Path.Combine(A, "w.tar.gz");
        Tar("--format=posix", "-S", "--sparse-version=" + version, "-czf", archive, "src");

        if (supported)
        {
            ExtractAll(archive, Dir("wyjete"));
            Assert.Equal(File.ReadAllBytes(file), File.ReadAllBytes(Path.Combine(A, "wyjete", "src", "obraz")));
            return;
        }
        var error = Assert.Throws<IOException>(() => ExtractAll(archive, Dir("wyjete")));

        Assert.Contains("tar -xf", error.Message);
        Assert.Empty(Everything(Path.Combine(A, "wyjete")));
    }

    void Tar(params string[] args)
    {
        var psi = new System.Diagnostics.ProcessStartInfo("tar") { WorkingDirectory = A };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = System.Diagnostics.Process.Start(psi)!;
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
    }

    // ------------------------------------------------------------------ D1: duplikat zmieniony po wyszukaniu

    /// <summary>
    /// Plik poprawiony po wyszukaniu bez zmiany rozmiaru: usuwał się jako „kopia” (jedyny egzemplarz nowej treści),
    /// a gdy był tym zostawianym - usuwała się ostatnia kopia dawnej treści.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void D1_a_file_changed_after_the_search_keeps_every_content(bool changeMarked)
    {
        if (Skip) return;
        var dir = Dir("d");
        var kept = Make(Path.Combine(dir, "a"), "treść-1");
        var marked = Make(Path.Combine(dir, "b"), "treść-1");
        var groups = new DuplicateFinder([dir], new DuplicateOptions { SkipSmall = false }).RunAsync().GetAwaiter().GetResult();
        var files = Assert.Single(groups).Files;
        files.Single(f => f.Path == marked).IsMarked = true;
        var changed = changeMarked ? marked : kept;
        File.WriteAllText(changed, "treść-2");
        File.SetLastWriteTimeUtc(changed, File.GetLastWriteTimeUtc(changed).AddSeconds(5));

        Assert.Empty(DuplicateFinder.PlanDelete(groups).Files);
    }

    // ------------------------------------------------------------------ R1, T1: zmiana nazw i kosz

    /// <summary>
    /// Zmiana numerów (1→2, 2→3, 3→4, gdy „4” już jest): „2” zostawało pod losową nazwą „e3k-rename-….tmp”. Krok
    /// 3→4 odpadał, ale „3” nadal liczyło się jako zmieniane, więc 2→3 szło dalej i nie miało dokąd wrócić.
    /// </summary>
    [Fact]
    public void R1_a_blocked_step_never_leaves_another_item_under_a_temporary_name()
    {
        var dir = Dir("r");
        var files = new[] { "1", "2", "3", "4" }.Select(n => Make(Path.Combine(dir, n), n)).ToList();

        Renamer.Apply([new(files[0], files[1]), new(files[1], files[2]), new(files[2], files[3])]);

        Assert.DoesNotContain(Directory.GetFiles(dir), f => Path.GetFileName(f).StartsWith("e3k-rename-", StringComparison.Ordinal));
    }

    /// <summary>Zamiana i przesunięcie z wolnym końcem nadal działają, a blokada zatrzymuje tylko swój łańcuch.</summary>
    [Fact]
    public void R1_a_blocked_chain_stays_and_the_rest_is_renamed()
    {
        var dir = Dir("r");
        string P(string n) => Path.Combine(dir, n);
        foreach (var n in new[] { "1", "2", "3", "4", "a", "b", "x" }) Make(P(n), n);

        var r = Renamer.Apply([new(P("1"), P("2")), new(P("2"), P("3")), new(P("3"), P("4")), new(P("a"), P("b")), new(P("b"), P("a")), new(P("x"), P("y"))]);

        Assert.Equal(3, r.Errors.Count);
        Assert.Equal(3, r.Done.Count);
        foreach (var (name, content) in new[] { ("1", "1"), ("2", "2"), ("3", "3"), ("4", "4"), ("a", "b"), ("b", "a"), ("y", "x") })
            Assert.Equal(content, File.ReadAllText(P(name)));
        Assert.Equal(7, Directory.GetFiles(dir).Length);
    }

    /// <summary>
    /// „Opróżnij kosz” nie usuwało folderu, który ma w głębi podfolder tylko do odczytu (płyta, pamięć modułów Go):
    /// .NET zgłasza wtedy IOException, a ponowienie z dodaniem praw łapało tylko UnauthorizedAccessException.
    /// </summary>
    [Fact]
    public void T1_the_trash_deletes_folders_with_read_only_subfolders()
    {
        var inner = Dir("p", "a", "b", "c");
        Sys.Chmod(Path.GetDirectoryName(inner)!, 0x16D);
        var trash = new FreedesktopTrash { HomeTrash = Path.Combine(A, "xdg", "Trash"), MountRoots = () => ["/"], Uid = 1 };
        var item = trash.MoveToTrash(Path.Combine(A, "p", "a"));

        trash.Delete(item);

        Assert.False(Directory.Exists(item.TrashedPath));
    }

    // ------------------------------------------------------------------ P: „Spakuj”

    /// <summary>
    /// „10:30.txt” wychodziło z zip i tar.gz jako „30.txt” - razem z folderami, więc „a/10:30.txt” i „b/11:30.txt”
    /// nadpisywały się przy wypakowaniu; „a\b” stawało się folderem; spacje na brzegach ginęły, pusty folder znikał
    /// z tar.gz, a plik „PaxHeader” z każdego archiwum.
    /// </summary>
    [Theory]
    [InlineData(Archives.PackFormat.Zip)]
    [InlineData(Archives.PackFormat.TarGz)]
    public void P1_packed_names_come_out_as_they_went_in(Archives.PackFormat format)
    {
        if (Skip) return;
        var src = Dir("src");
        string[] names = ["a/10:30.txt", "b/11:30.txt", "Zrzut 2026-12-22 10:00:00.png", " przed", "po ", "PaxHeader", "@LongLink"];
        foreach (var n in names)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(src, n))!);
            Make(Path.Combine(src, n), n);
        }
        Dir("src", "pusty");
        Sys.Chmod(Make(Path.Combine(src, "skrypt.sh"), "#!"), 0x1ED);
        var archive = Path.Combine(A, "w" + Archives.Extension(format));

        Archives.PackAsync([src], archive, format, null, default).GetAwaiter().GetResult();
        var output = Dir("wyjete");
        ExtractAll(archive, output);

        foreach (var n in names) Assert.Equal(n, File.ReadAllText(Path.Combine(output, "src", n)));
        Assert.True(Directory.Exists(Path.Combine(output, "src", "pusty")));
        Assert.Equal(names.Length + 1, Everything(output).Count);
        Assert.True((File.GetUnixFileMode(Path.Combine(output, "src", "skrypt.sh")) & UnixFileMode.UserExecute) != 0);
    }

    /// <summary>Nazwa z „\” w tar.gz i zip zostaje w archiwum jedną nazwą (nie folderem).</summary>
    [Theory]
    [InlineData(Archives.PackFormat.Zip)]
    [InlineData(Archives.PackFormat.TarGz)]
    public void P1_a_backslash_is_part_of_the_name_in_the_archive(Archives.PackFormat format)
    {
        if (Skip) return;
        var file = Make(Path.Combine(Dir("src"), "a\\b"), "x");
        var archive = Path.Combine(A, "w" + Archives.Extension(format));

        Archives.PackAsync([file], archive, format, null, default).GetAwaiter().GetResult();

        var psi = new System.Diagnostics.ProcessStartInfo("tar") { RedirectStandardOutput = true };
        if (format == Archives.PackFormat.Zip) psi.FileName = "unzip";
        foreach (var a in format == Archives.PackFormat.Zip ? new[] { "-Z1", archive } : ["--quoting-style=literal", "-tzf", archive]) psi.ArgumentList.Add(a);
        using var p = System.Diagnostics.Process.Start(psi)!;
        Assert.Equal("a\\b", p.StandardOutput.ReadToEnd().Trim());
    }

    /// <summary>
    /// 7z: wykluczenie dowiązania o nazwie z cudzysłowem, spacją na brzegu albo nową linią nie działało - 7-Zip szedł
    /// za nim, pakował cudze pliki (np. klucze), a przy dowiązaniu w górę nie kończył.
    /// </summary>
    [Fact]
    public void P2_seven_zip_never_follows_links_with_unusual_names()
    {
        if (Skip || !SevenZip.Available) return;
        Make(Path.Combine(Dir("obok"), "tajne"), "klucz");
        var src = Dir("src");
        Make(Path.Combine(src, "f"), "f");
        foreach (var name in new[] { "\"q\"", " spacja", "spacja ", "nowa\nlinia", "zwykle" })
            _box.Symlink(Path.Combine(src, name), "../obok");
        var archive = Path.Combine(A, "w.7z");

        Archives.PackAsync([src], archive, Archives.PackFormat.SevenZip, null, default).GetAwaiter().GetResult();
        var output = Dir("wyjete");
        ExtractAll(archive, output);

        Assert.Equal(["src/f"], Everything(output));
    }

    /// <summary>Wypakowanie przez 7-Zip: dowiązanie do folderu z archiwum zostaje dowiązaniem, pliki nie wędrują przez nie.</summary>
    [Fact]
    public void A1_seven_zip_extraction_keeps_folder_links_as_links()
    {
        if (Skip || !SevenZip.Available) return;
        var work = Dir("x");
        var archive = Path.Combine(work, "a.iso"); // „.iso” idzie przez 7-Zip, który rozpozna tar po treści
        WriteTar(archive, ("v2/plik", null, "wersja 2"), ("cur", "v2", ""));
        var target = Path.Combine(work, "cel");

        ExtractAll(archive, target);

        Assert.Equal("v2", FsEntry.LinkTarget(Path.Combine(target, "cur")));
        Assert.Equal(["cur", "v2/plik"], Everything(target));
    }
}
