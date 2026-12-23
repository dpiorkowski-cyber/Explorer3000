using Explorer3000.Models;
using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Błędy znalezione losowymi testami (<see cref="SyncFuzzTests"/>), każdy
/// w najkrótszej postaci. Numer w nazwie = numer znaleziska w raporcie audytu; każdy test padał przed poprawką.
/// </summary>
[Collection("SyncState")]
public sealed class SyncFuzzFindingsTests : SyncTestBase
{
    static string Mk(string root, string rel, string content = "x", int hoursAgo = 1)
    {
        var p = Path.Combine(root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, content);
        File.SetLastWriteTimeUtc(p, DateTime.UtcNow.AddHours(-hoursAgo));
        return p;
    }

    static SyncPlan P(SyncJob job) => SyncEngine.Plan(job, new SyncPlanOptions(Interactive: true));

    static SyncResult Sync(SyncJob job)
    {
        var result = Run(P(job));
        Assert.True(result.Ok, string.Join("\n", result.Errors));
        return result;
    }

    // ------------------------------------------------------------------ L1

    [Fact]
    public void L1_Update_folder_over_a_file_is_one_conflict_without_errors_for_its_contents()
    {
        var src = Dir("zrodlo");
        Mk(src, "a/b/c.txt");
        var dst = Dir("cel");
        var file = Mk(dst, "a", "plik");

        var result = Run(P(Job(src, dst, SyncMode.Update)));

        Assert.True(result.Ok, string.Join("\n", result.Errors));
        Assert.Equal(1, result.Conflicts);
        Assert.Equal("plik", File.ReadAllText(file));
    }

    // ------------------------------------------------------------------ L2

    /// <summary>Zsynchronizowana obustronna para z plikami „a” i „b”, plan bez zmian - jak otwarty podgląd.</summary>
    (string Left, string Right, SyncJob Job, SyncPlan Preview) Previewed()
    {
        var left = Dir("L");
        var right = Dir("R");
        Mk(left, "a", "wersja 1", hoursAgo: 5);
        Mk(left, "b");
        var job = Job(left, right, SyncMode.TwoWay);
        Sync(job);
        var preview = P(job);
        Assert.False(preview.HasChanges);
        return (left, right, job, preview);
    }

    [Fact]
    public void L2_File_deleted_while_the_preview_was_open_does_not_come_back()
    {
        var (left, right, job, preview) = Previewed();
        File.Delete(Path.Combine(left, "a"));

        Run(preview);
        Sync(job);

        Assert.False(File.Exists(Path.Combine(left, "a")), "usunięty plik wrócił");
        Assert.False(File.Exists(Path.Combine(right, "a")), "usunięcie nie przeszło na drugą stronę");
    }

    [Fact]
    public void L2_Older_version_restored_while_the_preview_was_open_wins()
    {
        var (left, right, job, preview) = Previewed();
        Mk(left, "a", "starsza, przywrócona", hoursAgo: 50);

        Run(preview);
        Sync(job);

        Assert.Equal("starsza, przywrócona", File.ReadAllText(Path.Combine(left, "a")));
        Assert.Equal("starsza, przywrócona", File.ReadAllText(Path.Combine(right, "a")));
    }

    // ------------------------------------------------------------------ L3

    /// <summary>Zdjęcia w podfolderze i obok niego; zadanie bierze tylko zdjęcia.</summary>
    (string Src, string Dst, SyncJob Job) Photos(SyncMode mode)
    {
        var src = Dir("zrodlo");
        Mk(src, "wakacje/morze.jpg");
        Mk(src, "portret.jpg");
        var dst = Dir("cel");
        var job = Job(src, dst, mode);
        job.Includes.Add("*.jpg");
        job.MaxDeletePercent = 0;
        Sync(job);
        return (src, dst, job);
    }

    [Theory]
    [InlineData(SyncMode.Mirror)]
    [InlineData(SyncMode.TwoWay)]
    public void L3_Include_filter_emptied_folder_still_has_its_files_removed_on_the_other_side(SyncMode mode)
    {
        var (src, dst, job) = Photos(mode);
        File.Delete(Path.Combine(src, "wakacje", "morze.jpg")); // pusty folder jest dla filtra „*.jpg” niewidoczny

        Sync(job);

        Assert.False(File.Exists(Path.Combine(dst, "wakacje", "morze.jpg")));
    }

    [Fact]
    public void L3_Mirror_replaces_a_file_that_is_an_excluded_folder_at_the_source()
    {
        var src = Dir("zrodlo");
        Mk(src, "cache/tymczasowe");
        Mk(src, "a");
        var dst = Dir("cel");
        var stale = Mk(dst, "cache", "plik z dawnych czasów");
        var job = Job(src, dst);
        job.Excludes.Add(@"*\cache\");

        Sync(job);

        Assert.False(File.Exists(stale));
    }

    // ------------------------------------------------------------------ L4

    [Theory]
    [InlineData(SyncMode.Mirror)]
    [InlineData(SyncMode.Update)]
    [InlineData(SyncMode.TwoWay)]
    [InlineData(SyncMode.Merge)]
    public void L4_File_where_the_other_side_has_an_excluded_folder_is_a_conflict_not_an_error(SyncMode mode)
    {
        var src = Dir("zrodlo");
        Mk(src, "cache", "plik");
        var dst = Dir("cel");
        Mk(dst, "cache/dane");
        var job = Job(src, dst, mode);
        job.Excludes.Add(@"*\cache\");

        var result = Run(P(job));

        Assert.True(result.Ok, string.Join("\n", result.Errors));
        Assert.Equal(1, result.Conflicts);
        Assert.True(File.Exists(Path.Combine(dst, "cache", "dane")));
    }

    // ------------------------------------------------------------------ L5

    /// <summary>Obustronna z domyślnym wykluczeniem „thumbs.db”: folder ze zdjęciem, obok (opcjonalnie) inne pliki.</summary>
    (string Left, string Right, SyncJob Job) Thumbs(bool otherFiles)
    {
        var left = Dir("L");
        var right = Dir("R");
        Mk(left, "zdjecia/foto.jpg");
        if (otherFiles) Mk(left, "notatka.txt");
        var job = Job(left, right, SyncMode.TwoWay);
        job.Excludes.Add(@"*\thumbs.db");
        job.MaxDeletePercent = 0;
        Sync(job);
        Mk(left, "zdjecia/thumbs.db"); // powstaje po przeglądaniu folderu i zostaje tylko po lewej
        return (left, right, job);
    }

    [Fact]
    public void L5_Folder_deleted_on_one_side_does_not_come_back_because_the_other_keeps_excluded_files()
    {
        var (left, right, job) = Thumbs(otherFiles: true);
        Directory.Delete(Path.Combine(right, "zdjecia"), true);

        Sync(job);
        Sync(job);
        var third = Sync(job);

        Assert.False(Directory.Exists(Path.Combine(right, "zdjecia")), "usunięty folder wrócił");
        Assert.Equal(0, third.CreatedDirs);
        Assert.True(File.Exists(Path.Combine(left, "zdjecia", "thumbs.db")));
        Assert.False(File.Exists(Path.Combine(left, "zdjecia", "foto.jpg")));
    }

    [Fact]
    public void L5_Pair_is_not_held_as_empty_forever_after_such_a_deletion()
    {
        var (_, right, job) = Thumbs(otherFiles: false);
        Directory.Delete(Path.Combine(right, "zdjecia"), true);
        // Jedyny folder: prawa strona jest pusta, więc pierwszy raz trzeba to potwierdzić w oknie.
        Assert.True(Run(SyncEngine.Plan(job, new SyncPlanOptions(Interactive: true, Overrides: SyncOverride.EmptySide))).Ok);

        var next = P(job);

        Assert.Null(next.Pairs[0].Fatal);
        Assert.False(next.HasChanges);
    }

    // ------------------------------------------------------------------ L6

    [Fact]
    public void L6_Folder_that_is_already_there_but_outside_the_include_filter_is_not_created_again()
    {
        var src = Dir("zrodlo");
        Mk(src, "d/b/plik");
        var dst = Dir("cel");
        Mk(dst, "d/b", "plik w miejscu folderu"); // „*\b\\” bierze tylko foldery, więc po tej stronie niewidoczny
        var job = Job(src, dst);
        job.Includes.Add(@"*\b\");
        Run(P(job));

        var again = Sync(job);

        Assert.Equal(0, again.CreatedDirs);
        Assert.Equal(1, again.Conflicts);
    }

    // ------------------------------------------------------------------ L7

    [Fact]
    public void L7_Confirmed_empty_side_with_only_protected_folders_on_the_other_is_not_held_again()
    {
        var left = Dir("L");
        var right = Dir("R");
        Directory.CreateDirectory(Path.Combine(left, "album"));
        Mk(left, "stary");
        var job = Job(left, right, SyncMode.TwoWay);
        Sync(job);
        File.CreateSymbolicLink(Path.Combine(right, "album", "skrot"), Dir("poza"));
        File.Delete(Path.Combine(left, "stary")); // to samo usunięte po obu stronach
        File.Delete(Path.Combine(right, "stary"));
        Directory.Delete(Path.Combine(left, "album"));
        Assert.True(Run(SyncEngine.Plan(job, new SyncPlanOptions(Interactive: true, Overrides: SyncOverride.EmptySide))).Ok);

        var next = P(job);

        Assert.Null(next.Pairs[0].Fatal);
        Assert.False(next.HasChanges);
    }

    // ------------------------------------------------------------------ L8

    [Fact]
    public void L8_Folders_are_not_created_through_a_link_that_replaced_the_parent_after_analysis()
    {
        var src = Dir("zrodlo");
        Mk(src, "c/x/a");
        var dst = Dir("cel");
        var outside = Dir("poza");
        var plan = P(Job(src, dst));

        Directory.CreateSymbolicLink(Path.Combine(dst, "c"), outside); // między podglądem a „Synchronizuj”
        var result = Run(plan);

        Assert.False(result.Ok);
        Assert.Empty(Directory.GetFileSystemEntries(outside));
    }

    // ------------------------------------------------------------------ L9

    [Fact]
    public void L9_Side_holding_only_a_link_is_not_reported_as_empty_when_nothing_could_be_deleted()
    {
        var left = Dir("L");
        var right = Dir("R");
        Mk(left, "album/zdjecie");
        var job = Job(left, right, SyncMode.TwoWay);
        Sync(job);
        Directory.Delete(Path.Combine(left, "album"), true); // przeniesiony gdzie indziej, a w jego miejscu skrót
        Directory.CreateSymbolicLink(Path.Combine(left, "album"), Dir("poza"));

        var next = P(job);

        Assert.Null(next.Pairs[0].Fatal);
        Assert.DoesNotContain(next.Pairs[0].Actions, a => a.IsDelete);
    }

    // ------------------------------------------------------------------ L10

    [Fact]
    public void L10_Folder_behind_a_link_on_the_other_side_is_not_remembered_as_deleted_there()
    {
        var left = Dir("L");
        var right = Dir("R");
        Directory.CreateDirectory(Path.Combine(left, "a", "b"));
        File.CreateSymbolicLink(Path.Combine(left, "a", "b", "skrot"), Path.Combine(Dir("poza"), "cel"));
        var job = Job(left, right, SyncMode.TwoWay);
        Sync(job);
        var replaced = Path.Combine(right, "a");
        Directory.Delete(replaced, true);
        Directory.CreateSymbolicLink(replaced, Dir("gdzie-indziej"));
        Sync(job);
        Directory.Delete(replaced); // samo dowiązanie

        Sync(job);

        Assert.True(Directory.Exists(Path.Combine(right, "a", "b")));
    }

    // ------------------------------------------------------------------ L11

    [Theory]
    [InlineData("plik")]
    [InlineData("folder/plik")]
    public void L11_Source_that_became_a_link_after_analysis_is_not_copied(string path)
    {
        var src = Dir("zrodlo");
        Mk(src, path, "x");
        var dst = Dir("cel");
        var outside = Dir("poza");
        Mk(outside, path, "spoza pary");
        var plan = P(Job(src, dst));
        var first = path.Split('/')[0];
        var replaced = Path.Combine(src, first);
        if (first == path) File.Delete(replaced);
        else Directory.Delete(replaced, true);
        if (first == path) File.CreateSymbolicLink(replaced, Path.Combine(outside, first));
        else Directory.CreateSymbolicLink(replaced, Path.Combine(outside, first));

        var result = Run(plan);

        Assert.False(result.Ok);
        Assert.False(File.Exists(Path.Combine(dst, path)));
    }

    // ------------------------------------------------------------------ L12

    [Fact]
    public void L12_Empty_target_folder_that_vanished_after_analysis_holds_the_pair()
    {
        var src = Dir("zrodlo");
        Mk(src, "plik");
        var dst = Dir("cel");
        var plan = P(Job(src, dst));

        Directory.Delete(dst); // odmontowany dysk: folderu nie ma, a utworzony od nowa trafiłby na systemowy
        var result = Run(plan);

        Assert.False(Directory.Exists(dst));
        Assert.NotEmpty(result.SafetyMessages);
    }

    // ------------------------------------------------------------------ L13

    [Fact]
    public void L13_Copied_file_is_remembered_even_when_its_folder_cannot_be_read_back()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        var left = Dir("L");
        var right = Dir("R");
        Mk(left, "x/plik");
        var folder = Dir("R/x");
        var job = Job(left, right, SyncMode.TwoWay);
        var plan = P(job);
        // Zapis działa, odczytu listy po przebiegu nie (jak chwilowy błąd udziału sieciowego).
        File.SetUnixFileMode(folder, UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try { Run(plan); }
        finally { File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
        Assert.True(File.Exists(Path.Combine(folder, "plik")));
        File.Delete(Path.Combine(folder, "plik"));

        Sync(job);

        Assert.False(File.Exists(Path.Combine(folder, "plik")), "usunięty plik wrócił");
        Assert.False(File.Exists(Path.Combine(left, "x", "plik")));
    }

    // ------------------------------------------------------------------ L14 (przegląd przy scalaniu)

    [Fact]
    public void L14_Sync_bin_takes_a_file_from_a_folder_named_like_an_earlier_deleted_file()
    {
        var root = Dir("cel");
        Mk(root, "x", "plik x");
        SyncBin.Move(root, "x");
        Mk(root, "x/a.txt", "plik w folderze x");

        var moved = SyncBin.Move(root, Path.Combine("x", "a.txt"));

        Assert.Equal("plik w folderze x", File.ReadAllText(moved));
        Assert.False(File.Exists(Path.Combine(root, "x", "a.txt")));
    }

    [Fact]
    public void L14_Sync_bin_never_writes_through_a_link_it_holds()
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Dir("cel");
        var elsewhere = Dir("gdzie-indziej");
        Directory.CreateDirectory(Path.Combine(root, "x"));
        Directory.CreateSymbolicLink(Path.Combine(root, "x", "y"), elsewhere);
        SyncBin.Move(root, "x"); // folder z dowiązaniem usunięty w całości
        Mk(root, "x/y/a.txt");

        var moved = SyncBin.Move(root, Path.Combine("x", "y", "a.txt"));

        Assert.True(File.Exists(moved));
        Assert.Empty(Directory.EnumerateFileSystemEntries(elsewhere));
    }

    // ------------------------------------------------------------------ L15 (ziarno 101749)

    [Fact]
    public void L15_Folder_renamed_while_the_preview_is_open_does_not_come_back_under_the_old_name()
    {
        var left = Dir("L");
        var right = Dir("R");
        Mk(right, "stary/x.txt");
        var job = Job(left, right, SyncMode.TwoWay);
        var plan = P(job);
        Directory.Move(Path.Combine(right, "stary"), Path.Combine(right, "nowy"));
        Run(plan); // tworzy L/stary, pliku do skopiowania już nie ma

        Sync(job);

        foreach (var side in new[] { left, right })
        {
            Assert.False(Directory.Exists(Path.Combine(side, "stary")), $"stara nazwa wróciła: {side}");
            Assert.True(File.Exists(Path.Combine(side, "nowy", "x.txt")));
        }
    }

    [Fact]
    public void L15_Folder_the_user_moved_to_the_other_side_during_the_preview_stays()
    {
        var left = Dir("L");
        var right = Dir("R");
        Mk(right, "plik");
        Directory.CreateDirectory(Path.Combine(right, "folder"));
        var job = Job(left, right, SyncMode.TwoWay);
        var plan = P(job);
        Directory.Move(Path.Combine(right, "folder"), Path.Combine(left, "folder"));
        Run(plan);

        Sync(job);

        Assert.True(Directory.Exists(Path.Combine(left, "folder")));
        Assert.True(Directory.Exists(Path.Combine(right, "folder")));
    }

    [Fact]
    public void L15_File_deleted_during_the_run_right_after_it_was_copied_does_not_come_back()
    {
        var left = Dir("L");
        var right = Dir("R");
        for (int i = 0; i < 250; i++) Mk(left, $"{i:000}.txt"); // gotowe kopie lądują po 100
        var first = Path.Combine(right, "000.txt");
        var job = Job(left, right, SyncMode.TwoWay);
        bool deleted = false;
        var result = SyncEngine.Execute(P(job), new DeletingTrash(), new Immediate(() =>
        {
            if (deleted || !File.Exists(first)) return;
            File.Delete(first);
            deleted = true;
        }));
        Assert.True(deleted, "test nie trafił w środek przebiegu");
        Assert.True(result.Ok, string.Join("\n", result.Errors));

        Sync(job);

        Assert.False(File.Exists(first), "usunięty plik wrócił");
        Assert.False(File.Exists(Path.Combine(left, "000.txt")));
    }

    // ------------------------------------------------------------------ L16 (ziarno 501734)

    [Fact]
    public void L16_Interrupted_first_sync_with_includes_is_not_held_as_an_empty_side()
    {
        var left = Dir("L");
        var right = Dir("R");
        Mk(right, "folder/zdjecie.jpg");
        var job = Job(left, right, SyncMode.TwoWay);
        job.Includes = new List<string> { "*.jpg" };
        using var cts = new CancellationTokenSource();
        var folder = Path.Combine(left, "folder");
        SyncEngine.Execute(P(job), new DeletingTrash(), new Immediate(() =>
        {
            if (Directory.Exists(folder)) cts.Cancel(); // folder już jest, pliku jeszcze nie
        }), cts.Token);
        Assert.True(Directory.Exists(folder));
        Assert.False(File.Exists(Path.Combine(folder, "zdjecie.jpg")), "test nie trafił między folder a plik");

        Sync(job);

        Assert.True(File.Exists(Path.Combine(folder, "zdjecie.jpg")));
        Assert.True(File.Exists(Path.Combine(right, "folder", "zdjecie.jpg")));
    }

    [Fact]
    public void L16_Really_empty_side_is_still_held_with_includes()
    {
        var left = Dir("L");
        var right = Dir("R");
        Mk(right, "folder/zdjecie.jpg");
        var job = Job(left, right, SyncMode.TwoWay);
        job.Includes = new List<string> { "*.jpg" };
        Sync(job);
        Directory.Delete(Path.Combine(left, "folder"), true);

        Assert.Equal(SyncBlock.EmptySide, Assert.Single(P(job).Pairs).Block);
    }

    sealed class Immediate(Action action) : IProgress<SyncProgress>
    {
        public void Report(SyncProgress value) => action();
    }
}
