using Explorer3000.Services;
using Explorer3000.Services.Sharing;
using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Rewizja: usuwanie folderu, w którym jest podłączony dysk (~/Serwery/nas przez sshfs, ~/Chmura przez rclone),
/// nie może kasować plików na tym dysku. Prawdziwe montowanie: tylko z tools/test-fs.sh.
/// </summary>
public sealed class AuditMountedDiskTests
{
    static readonly string? Tree = Environment.GetEnvironmentVariable("E3K_MOUNTED_DIR");
    static string P(params string[] parts) => Path.Combine(parts.Prepend(Tree!).ToArray());

    /// <summary>Plik „na serwerze”: w podłączonym dysku Serwery/nas.</summary>
    static string OnServer()
    {
        var file = P("Serwery", "nas", "zdjęcia", "a.jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "ważne");
        return file;
    }

    [Fact]
    public void Deleting_a_folder_never_deletes_files_on_a_mounted_disk()
    {
        if (Tree == null) return;
        var file = OnServer();
        Directory.CreateSymbolicLink(P("skrót"), P("Serwery"));
        foreach (var folder in new[] { P("Serwery"), P("Serwery", "nas"), P("skrót", "nas") })
        {
            var ex = Assert.Throws<MountedInsideException>(() => TreeDelete.Delete(folder));
            Assert.Contains(P("Serwery", "nas"), ex.Message);
            Assert.True(File.Exists(file));
        }
        TreeDelete.Delete(P("skrót")); // samo dowiązanie do folderu z dyskiem wolno usunąć
        Assert.False(PathUtil.Exists(P("skrót")));
        Assert.True(File.Exists(file));

        // Folder o podobnej nazwie i folder na samym podłączonym dysku usuwają się zwyczajnie.
        File.WriteAllText(P("Serwery 2", "b"), "b");
        TreeDelete.Delete(P("Serwery 2"));
        Assert.False(Directory.Exists(P("Serwery 2")));
        TreeDelete.Delete(P("Serwery", "nas", "zdjęcia"));
        Assert.False(File.Exists(file));
    }

    [Fact]
    public void Trash_refuses_a_folder_with_a_mounted_disk()
    {
        if (Tree == null) return;
        var file = OnServer();
        var trash = new FreedesktopTrash { HomeTrash = P("kosz1"), MountRoots = () => new[] { Tree }, Uid = 1 };
        foreach (var folder in new[] { P("Serwery"), P("Serwery", "nas") })
            Assert.Throws<MountedInsideException>(() => trash.MoveToTrash(folder));
        Assert.True(File.Exists(file));
        Assert.Empty(trash.List());
    }

    /// <summary>Inny program (Dolphin) wrzucił do kosza folder razem z działającym montowaniem.</summary>
    [Fact]
    public void Emptying_the_trash_never_deletes_files_on_a_mounted_disk()
    {
        if (Tree == null) return;
        var file = OnServer();
        var trash = new FreedesktopTrash { HomeTrash = P("kosz2"), MountRoots = () => new[] { Tree }, Uid = 1 };
        File.WriteAllText(P("zwykły"), "x");
        trash.MoveToTrash(P("zwykły"));
        var inTrash = P("kosz2", "files", "Serwery");
        Directory.Move(P("Serwery"), inTrash);
        File.WriteAllText(P("kosz2", "info", "Serwery.trashinfo"), $"[Trash Info]\nPath={P("Serwery")}\nDeletionDate=2026-12-22T05:00:00\n");
        try
        {
            var errors = trash.Empty();
            Assert.Single(errors);
            Assert.Equal("ważne", File.ReadAllText(Path.Combine(inTrash, "nas", "zdjęcia", "a.jpg")));
            var left = Assert.Single(trash.List()); // nadal widać go w koszu, da się odłączyć dysk albo przywrócić
            Assert.Equal(P("Serwery"), left.OriginalPath);
            Assert.Throws<MountedInsideException>(() => trash.Delete(left));
            Assert.Equal(P("Serwery"), trash.Restore(left));
            Assert.True(File.Exists(file));
        }
        finally
        {
            if (Directory.Exists(inTrash)) Directory.Move(inTrash, P("Serwery"));
        }
    }

    /// <summary>
    /// Synchronizacja lustrzana z wersjonowaniem: folder celu z podłączonym dyskiem przenosiła do folderu wersji
    /// plik po pliku, także z tamtego dysku (a po czasie przechowywania wersje znikają).
    /// </summary>
    [Fact]
    public void Sync_versions_never_take_files_off_a_mounted_disk()
    {
        if (Tree == null) return;
        var file = OnServer();
        var versions = new SyncVersions.Trash(new[] { (Tree, P("wersje-dysk")) }, DateTime.Now);
        var errors = versions.Recycle(new[] { P("Serwery") });
        Assert.Contains(P("Serwery", "nas"), Assert.Single(errors).Value);
        Assert.True(File.Exists(file));
        Assert.False(Directory.Exists(P("wersje-dysk")));
    }

    static TransferResult Run(bool move, string targetDir, params string[] sources)
    {
        var plan = Transfer.Plan(sources, targetDir, move, CancellationToken.None);
        foreach (var step in plan.Steps.Where(x => x.IsConflict)) step.Choice = ConflictChoice.Replace;
        return Transfer.Execute(plan, null, CancellationToken.None);
    }

    static string Folder(params string[] parts) => Directory.CreateDirectory(Path.Combine(parts)).FullName;

    /// <summary>
    /// Przeniesienie na inny dysk to kopia i usunięcie oryginału, więc przez podłączony dysk kasowałoby pliki na
    /// serwerze. Folder z dyskiem w środku jest odmawiany, zanim cokolwiek się skopiuje; reszta idzie dalej.
    /// </summary>
    [Fact]
    public void Moving_to_another_disk_never_takes_files_off_a_mounted_disk()
    {
        if (Tree == null) return;
        var file = OnServer();
        // Folder tymczasowy to inny system plików niż drzewo z dyskiem (E3K_SMALLFS_DIR zapełnia test pełnego dysku).
        var target = Directory.CreateTempSubdirectory("e3k-mnt-").FullName;
        var plain = P("zwykły-" + Guid.NewGuid().ToString("N")[..6]);
        File.WriteAllText(plain, "x");

        var res = Run(true, target, P("Serwery"), plain);

        Assert.Equal("ważne", File.ReadAllText(file));
        Assert.Contains(P("Serwery", "nas"), Assert.Single(res.Errors));
        Assert.False(PathUtil.Exists(Path.Combine(target, "Serwery")));
        Assert.True(File.Exists(Path.Combine(target, Path.GetFileName(plain))));
        Assert.False(File.Exists(plain));
        Directory.Delete(target, true);
    }

    /// <summary>Sam punkt montowania (rename odmawia: EBUSY) i scalanie z folderem w celu - też kopia i usuwanie.</summary>
    [Fact]
    public void Moving_a_mount_point_or_merging_never_takes_files_off_a_mounted_disk()
    {
        if (Tree == null) return;
        var file = OnServer();
        var target = Folder(P("cel-" + Guid.NewGuid().ToString("N")[..6]));

        var res = Run(true, target, P("Serwery", "nas"));
        Assert.Equal("ważne", File.ReadAllText(file));
        Assert.Contains(P("Serwery", "nas"), Assert.Single(res.Errors));
        Assert.Empty(Directory.GetFileSystemEntries(target));

        // W celu jest już „Serwery/nas/zdjęcia”: scalanie przeniosłoby pliki z serwera po jednym.
        Folder(target, "Serwery", "nas", "zdjęcia");
        res = Run(true, target, P("Serwery"));
        Assert.Equal("ważne", File.ReadAllText(file));
        Assert.Contains(P("Serwery", "nas"), Assert.Single(res.Errors));
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(target, "Serwery", "nas", "zdjęcia")));

        // Kopiowanie jest dozwolone.
        res = Run(false, target, P("Serwery"));
        Assert.Empty(res.Errors);
        Assert.Equal("ważne", File.ReadAllText(Path.Combine(target, "Serwery", "nas", "zdjęcia", "a.jpg")));
        Assert.Equal("ważne", File.ReadAllText(file));
        Directory.Delete(target, true);
    }

    [Fact]
    public void Moving_within_the_disk_takes_the_mounted_disk_along()
    {
        if (Tree == null) return;
        var file = OnServer();
        var target = Folder(P("cel-" + Guid.NewGuid().ToString("N")[..6]));
        var moved = Path.Combine(target, "Serwery", "nas", "zdjęcia", "a.jpg");

        var res = Run(true, target, P("Serwery"));
        Assert.Empty(res.Errors);
        Assert.Equal("ważne", File.ReadAllText(moved));

        var undo = Transfer.Undo(true, res.Completed);
        Assert.Empty(undo.Errors);
        Assert.Equal("ważne", File.ReadAllText(file));
        var redo = Transfer.Redo(true, undo.Completed);
        Assert.Empty(redo.Errors);
        Assert.Equal("ważne", File.ReadAllText(moved));
        Assert.Empty(Transfer.Undo(true, redo.Completed).Errors);
        Assert.Equal("ważne", File.ReadAllText(file));
        Directory.Delete(target);
    }

    /// <summary>Dysk podłączony w przeniesionym folderze już po operacji: Cofnij i Ponów nie zabierają z niego plików.</summary>
    [Fact]
    public void Undo_and_redo_never_take_files_off_a_mounted_disk()
    {
        if (Tree == null) return;
        var file = OnServer();
        var home = Directory.CreateTempSubdirectory("e3k-mnt-").FullName;
        var source = Folder(home, "F");
        File.WriteAllText(Path.Combine(source, "f.txt"), "f");
        var target = Folder(P("cel-" + Guid.NewGuid().ToString("N")[..6]));
        var res = Run(true, target, source);
        Assert.Empty(res.Errors);

        // Zmiana nazwy w obrębie dysku przenosi montowanie razem z folderem.
        var inside = Path.Combine(target, "F", "Serwery");
        Directory.Move(P("Serwery"), inside);
        try
        {
            var undo = Transfer.Undo(true, res.Completed);
            Assert.Single(undo.Errors);
            Assert.Equal("ważne", File.ReadAllText(Path.Combine(inside, "nas", "zdjęcia", "a.jpg")));
            Assert.False(Directory.Exists(source));
        }
        finally { Directory.Move(inside, P("Serwery")); }

        Assert.Empty(Transfer.Undo(true, res.Completed).Errors);

        // Ponów: folder z dysku z montowaniem przeniesiony na drugi dysk, cofnięty, i dopiero wtedy z montowaniem w środku.
        var local = Folder(P("skąd-" + Guid.NewGuid().ToString("N")[..6]), "F");
        File.WriteAllText(Path.Combine(local, "f.txt"), "f");
        var away = Directory.CreateTempSubdirectory("e3k-mnt-").FullName;
        var moved = Run(true, away, local);
        var undone = Transfer.Undo(true, moved.Completed);
        Assert.Empty(undone.Errors);
        inside = Path.Combine(local, "Serwery");
        Directory.Move(P("Serwery"), inside);
        try
        {
            var redo = Transfer.Redo(true, undone.Completed);
            Assert.Single(redo.Errors);
            Assert.Equal("ważne", File.ReadAllText(Path.Combine(inside, "nas", "zdjęcia", "a.jpg")));
            Assert.False(Directory.Exists(Path.Combine(away, "F")));
        }
        finally { Directory.Move(inside, P("Serwery")); }
        Directory.Delete(home, true);
        Directory.Delete(away, true);
        Directory.Delete(Path.GetDirectoryName(local)!, true);
        Directory.Delete(target, true);
    }

    /// <summary>Scalanie do folderu z podłączonym dyskiem („Zastąp”) i Cofnij: z dysku znika tylko to, co sami dodaliśmy.</summary>
    [Fact]
    public void Merging_into_a_folder_with_a_mounted_disk_keeps_what_is_on_it()
    {
        if (Tree == null) return;
        var file = OnServer();
        var scratch = Directory.CreateTempSubdirectory("e3k-mnt-").FullName;
        var source = Folder(scratch, "Serwery");
        var added = Path.Combine(Folder(source, "nas", "zdjęcia"), "nowe.txt");
        File.WriteAllText(added, "nowe");

        var res = Run(true, Tree, source);
        Assert.Empty(res.Errors);
        var there = P("Serwery", "nas", "zdjęcia", "nowe.txt");
        Assert.Equal("nowe", File.ReadAllText(there));
        Assert.Equal("ważne", File.ReadAllText(file));

        Assert.Empty(Transfer.Undo(true, res.Completed).Errors);
        Assert.False(File.Exists(there));
        Assert.Equal("nowe", File.ReadAllText(added));
        Assert.Equal("ważne", File.ReadAllText(file));
        Directory.Delete(scratch, true);
    }

    // ------------------------------------------------------------- „Przenieś resztę, dysk zostaw”

    static void Sh(string program, params string[] args)
    {
        using var p = System.Diagnostics.Process.Start(program, args);
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
    }

    /// <summary>Własny dysk testu (tmpfs w przestrzeni nazw z tools/test-fs.sh) z plikiem „na serwerze”.</summary>
    static string Mount(string folder)
    {
        Directory.CreateDirectory(folder);
        Sh("mount", "-t", "tmpfs", "-o", "size=1m", "tmpfs", folder);
        var file = Path.Combine(folder, "serwer.txt");
        File.WriteAllText(file, "na serwerze");
        return file;
    }

    static void Unmount(params string[] folders)
    {
        foreach (var folder in folders) Sh("umount", folder);
    }

    static string Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    /// <summary>Wszystkie pliki pod folderem jako „ścieżka=treść”.</summary>
    static List<string> All(string folder) => !Directory.Exists(folder) ? [] : Directory
        .EnumerateFiles(folder, "*", SearchOption.AllDirectories)
        .Select(f => Path.GetRelativePath(folder, f) + "=" + File.ReadAllText(f)).Order().ToList();

    /// <summary>Raport z każdego kopiowanego pliku - w tym samym wątku, przed jego skopiowaniem.</summary>
    sealed class OnCopy(Action<string> act) : IProgress<Explorer3000.Services.Sync.SyncProgress>
    {
        public void Report(Explorer3000.Services.Sync.SyncProgress value) => act(value.Current);
    }

    [Fact]
    public void Leaving_a_mounted_disk_moves_the_rest_and_undo_brings_it_back()
    {
        if (Tree == null) return;
        var home = Folder(P("zostaw-" + Guid.NewGuid().ToString("N")[..6]));
        var source = Folder(home, "F");
        var away = Directory.CreateTempSubdirectory("e3k-mnt-").FullName;
        Write(Path.Combine(source, "plik.txt"), "1");
        Write(Path.Combine(source, "zwykły", "a.txt"), "2");
        Write(Path.Combine(source, "droga", "obok.txt"), "3");
        Folder(source, "droga", "pusty");
        var disk = Path.Combine(source, "droga", "dalej", "nas");
        var onDisk = Mount(disk);
        File.SetUnixFileMode(Path.Combine(source, "droga"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var before = All(source);
        try
        {
            // Bez wyboru: jak dotąd odmowa, a plan mówi, o co zapytać.
            var plan = Transfer.Plan(new[] { source }, away, true, CancellationToken.None);
            var found = Assert.Single(Assert.Single(plan.Mounted).Points);
            Assert.Equal(disk, found.Path);
            Assert.Contains("tmpfs", found.Description);
            Assert.Contains(disk, Transfer.MountedQuestion(plan.Mounted));
            Assert.NotNull(Assert.Single(plan.Steps).Refusal);

            plan = Transfer.Plan(new[] { source }, away, true, CancellationToken.None, leaveMounted: true);
            var res = Transfer.Execute(plan, null, CancellationToken.None);

            Assert.Empty(res.Errors);
            Assert.Equal(disk, Assert.Single(res.Left).Path);
            var moved = Path.Combine(away, "F");
            Assert.Equal(["droga/obok.txt=3", "plik.txt=1", "zwykły/a.txt=2"], All(moved));
            Assert.True(Directory.Exists(Path.Combine(moved, "droga", "pusty")));
            Assert.False(Directory.Exists(Path.Combine(moved, "droga", "dalej", "nas"))); // punktu podłączenia nie kopiujemy
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
                File.GetUnixFileMode(Path.Combine(moved, "droga")));
            // W źródle zostały tylko foldery na drodze do dysku i sam dysk.
            Assert.Equal(["droga/dalej/nas/serwer.txt=na serwerze"], All(source));
            Assert.Equal("na serwerze", File.ReadAllText(onDisk));
            Assert.False(Directory.Exists(Path.Combine(source, "zwykły")));

            var undo = Transfer.Undo(true, res.Completed);
            Assert.Empty(undo.Errors);
            Assert.Equal(before, All(source));
            Assert.True(Directory.Exists(Path.Combine(source, "droga", "pusty")));
            Assert.False(Directory.Exists(moved));

            var redo = Transfer.Redo(true, undo.Completed);
            Assert.Empty(redo.Errors);
            Assert.Equal(["droga/obok.txt=3", "plik.txt=1", "zwykły/a.txt=2"], All(moved));
            Assert.Equal(["droga/dalej/nas/serwer.txt=na serwerze"], All(source));
            Assert.Empty(Transfer.Undo(true, redo.Completed).Errors);
            Assert.Equal(before, All(source));
        }
        finally
        {
            Unmount(disk);
            Directory.Delete(home, true);
            Directory.Delete(away, true);
        }
    }

    [Fact]
    public void Leaving_a_mounted_disk_while_merging_never_enters_it()
    {
        if (Tree == null) return;
        var file = OnServer();
        var other = Write(P("Serwery", "lokalny.txt"), "lokalny");
        var target = Folder(P("cel-" + Guid.NewGuid().ToString("N")[..6]));
        var there = Write(Path.Combine(target, "Serwery", "nas", "zdjęcia", "a.jpg"), "co innego");
        try
        {
            var plan = Transfer.Plan(new[] { P("Serwery") }, target, true, CancellationToken.None, leaveMounted: true);
            var res = Transfer.Execute(plan, null, CancellationToken.None);

            Assert.Empty(res.Errors);
            Assert.Equal("lokalny", File.ReadAllText(Path.Combine(target, "Serwery", "lokalny.txt")));
            Assert.Equal("co innego", File.ReadAllText(there));
            Assert.Equal("ważne", File.ReadAllText(file));
            Assert.False(File.Exists(other));

            Assert.Empty(Transfer.Undo(true, res.Completed).Errors);
            Assert.Equal("lokalny", File.ReadAllText(other));
            Assert.True(File.Exists(there)); // folder, który był w celu, zostaje
            Assert.Equal("ważne", File.ReadAllText(file));
        }
        finally
        {
            File.Delete(other);
            Directory.Delete(target, true);
        }
    }

    [Theory]
    [InlineData("przed", false)]
    [InlineData("w trakcie", false)]
    [InlineData("po skopiowaniu", false)]
    [InlineData("przed", true)]
    public void Connecting_during_a_move_never_touches_the_new_mounted_disk(string when, bool leaving)
    {
        if (Tree == null) return;
        var home = Folder(P("nagle-" + Guid.NewGuid().ToString("N")[..6]));
        var source = Folder(home, "F");
        var away = Directory.CreateTempSubdirectory("e3k-mnt-").FullName;
        Write(Path.Combine(source, "a.txt"), "1");
        Write(Path.Combine(source, "b", "b.txt"), "2");
        Write(Path.Combine(source, "c", "c.txt"), "3");
        var fixedDisk = Path.Combine(source, "staly");
        if (leaving) Mount(fixedDisk);
        var late = Path.Combine(source, "b");
        bool mounted = false;
        void Connect()
        {
            if (mounted) return;
            Mount(late);
            mounted = true;
        }
        try
        {
            var plan = Transfer.Plan(new[] { source }, away, true, CancellationToken.None, leaveMounted: leaving);
            if (when == "przed") Connect(); // po planie, przed wykonaniem (np. w czasie pytania o konflikty)
            var res = Transfer.Execute(plan, new OnCopy(current =>
            {
                if (when == "w trakcie" && current.EndsWith("a.txt", StringComparison.Ordinal)) Connect();
                if (when == "po skopiowaniu" && current.EndsWith("c.txt", StringComparison.Ordinal)) Connect();
            }), CancellationToken.None);

            Assert.True(mounted);
            Assert.NotEmpty(res.Errors);
            // Na dysku podłączonym w trakcie nic się nie zmieniło i nic z niego nie trafiło do celu.
            Assert.Equal(["serwer.txt=na serwerze"], All(late));
            Assert.DoesNotContain(All(away), f => f.EndsWith("=na serwerze", StringComparison.Ordinal));
            Unmount(late);
            mounted = false;
            Assert.Equal("2", File.ReadAllText(Path.Combine(late, "b.txt"))); // oryginał pod spodem został
        }
        finally
        {
            if (mounted) Unmount(late);
            if (leaving) Unmount(fixedDisk);
            Directory.Delete(home, true);
            Directory.Delete(away, true);
        }
    }

    /// <summary>Dysk podłączony po przeniesieniu nad folderem, do którego Cofnij miałby zapisać.</summary>
    [Fact]
    public void Undo_after_leaving_a_mounted_disk_never_writes_into_one_connected_later()
    {
        if (Tree == null) return;
        var home = Folder(P("potem-" + Guid.NewGuid().ToString("N")[..6]));
        var source = Folder(home, "F");
        var away = Directory.CreateTempSubdirectory("e3k-mnt-").FullName;
        Write(Path.Combine(source, "droga", "a.txt"), "1");
        var fixedDisk = Path.Combine(source, "droga", "staly");
        Mount(fixedDisk);
        var later = Path.Combine(source, "droga");
        bool mounted = false;
        try
        {
            var res = Transfer.Execute(Transfer.Plan(new[] { source }, away, true, CancellationToken.None, leaveMounted: true), null, CancellationToken.None);
            Assert.Empty(res.Errors);
            Mount(later); // przykrywa też stały dysk
            mounted = true;

            var undo = Transfer.Undo(true, res.Completed);

            Assert.NotEmpty(undo.Errors);
            Assert.Equal(["serwer.txt=na serwerze"], All(later));
            Assert.Equal("1", File.ReadAllText(Path.Combine(away, "F", "droga", "a.txt")));
        }
        finally
        {
            if (mounted) Unmount(later);
            Unmount(fixedDisk);
            Directory.Delete(home, true);
            Directory.Delete(away, true);
        }
    }

    /// <summary>Telefon usuwa przez WebDAV udostępniony folder, w którym na komputerze jest podłączony serwer.</summary>
    [Fact]
    public void Shared_folder_delete_never_reaches_a_mounted_disk()
    {
        if (Tree == null) return;
        var file = OnServer();
        Assert.Throws<MountedInsideException>(() => ShareJail.Delete(P("Serwery")));
        Assert.True(File.Exists(file));
    }

    /// <summary>
    /// Kosz systemu odmawia folderu z podłączonym dyskiem, więc synchronizacja sięga po swój: nie może zabrać tam
    /// działającego montowania, bo czyszczenie po 30 dniach skasowałoby pliki na serwerze.
    /// </summary>
    [Fact]
    public void Sync_bin_never_takes_or_cleans_a_mounted_disk()
    {
        if (Tree == null) return;
        var file = OnServer();
        Assert.Throws<MountedInsideException>(() => SyncBin.Move(Tree, "Serwery"));
        Assert.True(File.Exists(file));

        // Przeniesiony tam przez wcześniejszą wersję programu.
        var day = P(SyncBin.Name, "2026-01-01");
        Directory.CreateDirectory(day);
        Directory.Move(P("Serwery"), Path.Combine(day, "Serwery"));
        try
        {
            SyncBin.Clean(Tree, new DateTime(2026, 12, 22));
            Assert.Equal("ważne", File.ReadAllText(Path.Combine(day, "Serwery", "nas", "zdjęcia", "a.jpg")));
        }
        finally
        {
            if (Directory.Exists(Path.Combine(day, "Serwery"))) Directory.Move(Path.Combine(day, "Serwery"), P("Serwery"));
        }
    }
}
