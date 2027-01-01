using Explorer3000.Services;
using Xunit;

namespace Explorer3000.Core.Tests;

/// <summary>Dokańczanie kopiowania i przenoszenia po awarii albo zamknięciu programu.</summary>
[Collection("SyncState")] // zmienna środowiskowa z folderem konfiguracji jest wspólna dla procesu testów
public sealed class TransferJournalTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("e3k-dziennik").FullName;
    readonly string? _config = Environment.GetEnvironmentVariable(ConfigService.OverrideVariable);
    readonly string _src, _dst;

    public TransferJournalTests()
    {
        Environment.SetEnvironmentVariable(ConfigService.OverrideVariable, Path.Combine(_dir, "cfg"));
        _src = Directory.CreateDirectory(Path.Combine(_dir, "src")).FullName;
        _dst = Directory.CreateDirectory(Path.Combine(_dir, "dst")).FullName;
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(ConfigService.OverrideVariable, _config);
        Directory.Delete(_dir, true);
    }

    string Write(string path, string text, DateTime? modified = null)
    {
        path = Path.Combine(_dir, path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        if (modified is { } m) File.SetLastWriteTimeUtc(path, m);
        return path;
    }

    string Read(string path) => File.ReadAllText(Path.Combine(_dir, path));

    /// <summary>
    /// Operacja, w której program znika po <paramref name="steps"/> sprawdzeniach: dziennik urywa się w tym miejscu,
    /// a to, co działo się potem, nie ma już znaczenia.
    /// </summary>
    TransferPlan Crash(TransferPlan plan, IReadOnlyList<string> sources, int steps, bool later = false)
    {
        var journal = TransferJournal.Start(plan, sources, "próba")!;
        using var stop = new CancellationTokenSource();
        int calls = 0;
        var result = Transfer.Execute(plan, null, stop.Token, null, () =>
        {
            if (++calls < steps) return;
            if (later) journal.KeepForLater = true;
            else journal.Dispose();
            stop.Cancel();
            stop.Token.ThrowIfCancellationRequested();
        }, journal);
        Assert.True(result.Cancelled);
        if (later) journal.Close(result);
        return plan;
    }

    static (TransferResult Result, UnfinishedTransfer Before) Resume()
    {
        var before = Assert.Single(UnfinishedTransfer.Find());
        var plan = before.Plan(CancellationToken.None);
        Assert.All(plan.Steps, s => Assert.True(s.IsDecided));
        using var journal = before.Continue(plan)!;
        Assert.False(File.Exists(before.FilePath));
        var result = Transfer.Execute(plan, null, CancellationToken.None, Transfer.Measure(plan, CancellationToken.None), null, journal);
        journal.Close(result);
        return (result, before);
    }

    [Fact]
    public void Finished_operation_leaves_no_journal()
    {
        var file = Write("src/a.txt", "a");
        var plan = Transfer.Plan([file], _dst, false, CancellationToken.None);
        using var journal = TransferJournal.Start(plan, [file], "próba")!;
        Assert.Empty(UnfinishedTransfer.Find()); // zajęty przez działającą operację
        var result = Transfer.Execute(plan, null, CancellationToken.None, null, null, journal);
        journal.Close(result);
        Assert.Empty(Directory.GetFiles(TransferJournal.Folder));
        Assert.Empty(UnfinishedTransfer.Find());
    }

    /// <summary>Wybór „Zachowaj stare wersje w koszu” obowiązuje też to, co program dokańcza po awarii.</summary>
    [Fact]
    public void Finishing_later_still_keeps_replaced_files_in_trash()
    {
        var trash = new FreedesktopTrash { HomeTrash = Path.Combine(_dir, "kosz"), MountRoots = () => ["/", _dir], Uid = 1234 };
        var sources = Enumerable.Range(0, 4).Select(i => Write($"src/{i}.txt", $"nowy {i}")).ToList();
        foreach (var i in Enumerable.Range(0, 4)) Write($"dst/{i}.txt", $"stary {i}");
        var plan = Transfer.Plan(sources, _dst, false, CancellationToken.None);
        foreach (var s in plan.Steps) s.Choice = ConflictChoice.Replace;
        (plan.KeepReplaced, plan.Trash) = (true, trash.ForReplaced());
        Crash(plan, sources, 5);
        Assert.InRange(trash.List().Count, 1, 3);

        var before = Assert.Single(UnfinishedTransfer.Find());
        Assert.True(before.WouldLoseReplaced);
        var rest = before.Plan(CancellationToken.None);
        Assert.True(rest.KeepReplaced);
        rest.Trash = trash.ForReplaced();
        using var journal = before.Continue(rest)!;
        var result = Transfer.Execute(rest, null, CancellationToken.None, null, null, journal);
        journal.Close(result);
        Assert.Equal([], result.Errors);
        Assert.Equal(4, trash.List().Count);
        Assert.All(Enumerable.Range(0, 4), i => Assert.Equal($"nowy {i}", Read($"dst/{i}.txt")));

        var undone = Transfer.Undo(false, [.. before.Steps(withUnfinished: false), .. result.Completed], trash.ForReplaced());
        Assert.Equal([], undone.Errors);
        Assert.All(Enumerable.Range(0, 4), i => Assert.Equal($"stary {i}", Read($"dst/{i}.txt")));
    }

    [Fact]
    public void Copied_folder_is_finished_and_can_be_undone()
    {
        for (int i = 0; i < 20; i++) Write($"src/F/p{i % 3}/{i}.txt", $"treść {i}");
        var old = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        foreach (var d in Directory.GetDirectories(Path.Combine(_src, "F"))) Directory.SetLastWriteTimeUtc(d, old);
        Directory.SetLastWriteTimeUtc(Path.Combine(_src, "F"), old);
        var sources = new[] { Path.Combine(_src, "F") };
        Crash(Transfer.Plan(sources, _dst, false, CancellationToken.None), sources, 9);
        int made = Directory.GetFiles(_dst, "*", SearchOption.AllDirectories).Length;
        Assert.InRange(made, 5, 10);
        var stamps = Directory.GetFiles(_dst, "*", SearchOption.AllDirectories).ToDictionary(f => f, f => FileStamp.Of(f));

        var (result, before) = Resume();
        Assert.Equal([], result.Errors);
        Assert.Equal(20, Directory.GetFiles(_dst, "*", SearchOption.AllDirectories).Length);
        for (int i = 0; i < 20; i++) Assert.Equal($"treść {i}", Read($"dst/F/p{i % 3}/{i}.txt"));
        Assert.All(stamps, s => Assert.Equal(s.Value, FileStamp.Of(s.Key))); // gotowe pliki nie były kopiowane drugi raz
        Assert.Equal(old, Directory.GetLastWriteTimeUtc(Path.Combine(_dst, "F")));
        Assert.Equal(old, Directory.GetLastWriteTimeUtc(Path.Combine(_dst, "F", "p1")));
        Assert.Empty(Directory.GetFiles(TransferJournal.Folder));

        var undone = Transfer.Undo(false, [.. before.Steps(withUnfinished: false), .. result.Completed]);
        Assert.Equal([], undone.Errors);
        Assert.Empty(Directory.GetFileSystemEntries(_dst));
        Assert.Equal(20, Directory.GetFiles(_src, "*", SearchOption.AllDirectories).Length);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    public void Interrupted_again_everything_so_far_can_be_undone(int steps)
    {
        for (int i = 0; i < 10; i++) Write($"src/F/{i}.txt", $"treść {i}");
        var sources = new[] { Path.Combine(_src, "F") };
        Crash(Transfer.Plan(sources, _dst, false, CancellationToken.None), sources, 7);
        var before = Assert.Single(UnfinishedTransfer.Find());
        var plan = before.Plan(CancellationToken.None);
        using var stop = new CancellationTokenSource();
        int calls = 0;
        using var journal = steps == 0 ? null : before.Continue(plan);
        var result = steps == 0 ? new TransferResult(0, 0, []) { Cancelled = true } : Transfer.Execute(plan, null, stop.Token, null, () =>
        {
            if (++calls < steps) return;
            stop.Cancel();
            stop.Token.ThrowIfCancellationRequested();
        }, journal);
        Assert.True(result.Cancelled);
        var undone = Transfer.Undo(false, before.StepsWith(result));
        Assert.Equal([], undone.Errors);
        Assert.Empty(Directory.GetFileSystemEntries(_dst));
        Assert.Equal(10, Directory.GetFiles(_src, "*", SearchOption.AllDirectories).Length);
    }

    [Fact]
    public void Unfinished_copy_can_be_undone_instead()
    {
        for (int i = 0; i < 10; i++) Write($"src/F/{i}.txt", $"treść {i}");
        Write("dst/zostaje.txt", "moje");
        var sources = new[] { Path.Combine(_src, "F") };
        Crash(Transfer.Plan(sources, _dst, false, CancellationToken.None), sources, 5);
        var before = Assert.Single(UnfinishedTransfer.Find());
        var undone = Transfer.Undo(false, before.Steps(withUnfinished: true));
        before.Forget();
        Assert.Equal([], undone.Errors);
        Assert.Equal(["zostaje.txt"], Directory.GetFileSystemEntries(_dst).Select(Path.GetFileName));
        Assert.Empty(UnfinishedTransfer.Find());
    }

    [Fact]
    public void Answers_about_conflicts_are_remembered_and_new_ones_are_asked()
    {
        var late = new DateTime(2024, 5, 5, 0, 0, 0, DateTimeKind.Utc);
        var sources = Enumerable.Range(0, 6).Select(i => Write($"src/{i}.txt", $"nowy {i}", late)).ToList();
        for (int i = 0; i < 4; i++) Write($"dst/{i}.txt", $"stary {i}");
        var plan = Transfer.Plan(sources, _dst, false, CancellationToken.None);
        plan.Steps[0].Choice = ConflictChoice.Replace;
        plan.Steps[1].Choice = ConflictChoice.KeepBoth;
        plan.Steps[2].Choice = ConflictChoice.Skip;
        plan.Steps[3].Choice = ConflictChoice.Replace;
        Crash(plan, sources, 5); // 0 i 1 gotowe (krok i dane), 2 pominięty
        Assert.Equal("stary 3", Read("dst/3.txt"));
        Write("dst/5.txt", "pojawił się po awarii");

        var before = Assert.Single(UnfinishedTransfer.Find());
        var rest = before.Plan(CancellationToken.None);
        var asked = Assert.Single(rest.Steps, s => !s.IsDecided);
        Assert.Equal("5.txt", Path.GetFileName(asked.Dest));
        asked.Choice = ConflictChoice.Skip;
        using var journal = before.Continue(rest)!;
        var result = Transfer.Execute(rest, null, CancellationToken.None, null, null, journal);
        Assert.Equal([], result.Errors);
        Assert.Equal(["nowy 0", "stary 1", "stary 2", "nowy 3", "nowy 4", "pojawił się po awarii"], Enumerable.Range(0, 6).Select(i => Read($"dst/{i}.txt")));
        Assert.Equal("nowy 1", Read("dst/1 (2).txt"));
        Assert.Equal(7, Directory.GetFiles(_dst).Length);

        // Zastąpionych plików cofnięcie nie rusza: usunięcie kopii nie przywróciłoby dawnych.
        Transfer.Undo(false, [.. before.Steps(false), .. result.Completed]);
        Assert.Equal(["nowy 0", "stary 1", "stary 2", "nowy 3"], Enumerable.Range(0, 4).Select(i => Read($"dst/{i}.txt")));
        Assert.False(File.Exists(Path.Combine(_dst, "4.txt")));
        Assert.False(File.Exists(Path.Combine(_dst, "1 (2).txt")));
    }

    [Fact]
    public void Source_changed_after_the_crash_is_copied_again()
    {
        var sources = Enumerable.Range(0, 4).Select(i => Write($"src/{i}.txt", $"treść {i}")).ToList();
        Crash(Transfer.Plan(sources, _dst, false, CancellationToken.None), sources, 5);
        Assert.Equal("treść 0", Read("dst/0.txt"));
        Write("src/0.txt", "inna treść");
        // Kopia zmieniona przez użytkownika zostaje: to już jego plik, więc pytamy.
        Write("dst/1.txt", "moja poprawka");
        var before = Assert.Single(UnfinishedTransfer.Find());
        var plan = before.Plan(CancellationToken.None);
        // Skończony krok nie jest robiony drugi raz, a w przerwanym liczy się bieżąca treść.
        var result = Transfer.Execute(plan, null, CancellationToken.None);
        Assert.Equal([], result.Errors);
        Assert.Equal("moja poprawka", Read("dst/1.txt"));
        Assert.Equal("treść 3", Read("dst/3.txt"));
    }

    [Fact]
    public void Target_that_is_gone_says_so_and_waits()
    {
        var sources = new[] { Write("src/a.txt", "a"), Write("src/b.txt", "b") };
        Crash(Transfer.Plan(sources, _dst, false, CancellationToken.None), sources, 1);
        Directory.Move(_dst, _dst + "-odłączony");
        var before = Assert.Single(UnfinishedTransfer.Find());
        Assert.Throws<DirectoryNotFoundException>(() => before.Plan(CancellationToken.None));
        Directory.Move(_dst + "-odłączony", _dst);
        Assert.Empty(Resume().Result.Errors);
        Assert.Equal("b", Read("dst/b.txt"));
    }

    [Fact]
    public void Operation_with_errors_can_be_repeated_but_is_not_offered_after_restart()
    {
        if (OperatingSystem.IsWindows()) return;
        var ok = Write("src/F/a.txt", "a");
        var locked = Write("src/F/b.txt", "b");
        File.SetUnixFileMode(locked, UnixFileMode.None);
        var sources = new[] { Path.Combine(_src, "F") };
        var plan = Transfer.Plan(sources, _dst, false, CancellationToken.None);
        var journal = TransferJournal.Start(plan, sources, "próba")!;
        var result = Transfer.Execute(plan, null, CancellationToken.None, null, null, journal);
        journal.Close(result);
        Assert.Single(result.Errors);

        File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        var before = UnfinishedTransfer.Load(journal.FilePath!)!;
        Assert.True(before.Ended);
        Assert.Equal(result.Errors, before.Errors);
        var again = Transfer.Execute(before.Plan(CancellationToken.None), null, CancellationToken.None);
        Assert.Empty(again.Errors);
        Assert.Equal("b", Read("dst/F/b.txt"));
        Assert.Equal("a", Read("dst/F/a.txt"));
        Assert.Equal(2, Directory.GetFiles(Path.Combine(_dst, "F")).Length);
        _ = ok;
        Assert.Empty(UnfinishedTransfer.Find());
        Assert.Empty(Directory.GetFiles(TransferJournal.Folder));
    }

    [Fact]
    public void Broken_and_foreign_files_are_left_alone()
    {
        Directory.CreateDirectory(TransferJournal.Folder);
        File.WriteAllText(Path.Combine(TransferJournal.Folder, "1.jsonl"), "to nie jest dziennik\n");
        File.WriteAllText(Path.Combine(TransferJournal.Folder, "2.jsonl"), "{\"Header\":{\"Version\":99,\"Title\":\"z nowszej wersji\"}}\n");
        File.WriteAllText(Path.Combine(TransferJournal.Folder, "inny.txt"), "x");
        Assert.Empty(UnfinishedTransfer.Find());
        Assert.True(File.Exists(Path.Combine(TransferJournal.Folder, "2.jsonl")));
        Assert.True(File.Exists(Path.Combine(TransferJournal.Folder, "inny.txt")));
    }

    /// <summary>Drugi system plików jest tylko na maszynach do prób (<c>E3K_NOXATTR_DIR</c>, np. ramfs albo /dev/shm).</summary>
    static string? OtherDisk()
    {
        var dir = Environment.GetEnvironmentVariable("E3K_NOXATTR_DIR") ?? "/dev/shm";
        return !OperatingSystem.IsWindows() && Directory.Exists(dir) && FileIdentity.Of(dir, true)?.Volume != FileIdentity.Of(Path.GetTempPath(), true)?.Volume ? dir : null;
    }

    /// <summary>Folder na drugim dysku; null, gdy go nie ma.</summary>
    static string? OtherFolder() => OtherDisk() is { } disk ? Directory.CreateDirectory(Path.Combine(disk, "e3k-" + Guid.NewGuid().ToString("N"))).FullName : null;

    /// <summary>Dysk przyjął dane do pamięci, ale ich nie zapisał: bez oryginału plik byłby stracony.</summary>
    [Fact]
    public void Originals_stay_when_the_disk_does_not_take_the_data()
    {
        if (OtherFolder() is not { } target) return;
        try
        {
            for (int i = 0; i < 4; i++) Write($"src/{i}.txt", $"treść {i}");
            Write("src/F/w środku.txt", "folder");
            var sources = Directory.GetFileSystemEntries(_src).Order(StringComparer.Ordinal).ToArray();
            var plan = Transfer.Plan(sources, target, true, CancellationToken.None);
            var journal = TransferJournal.Start(plan, sources, "próba")!;
            TransferResult result;
            WriteOut.Broken.Value = true;
            try { result = Transfer.Execute(plan, null, CancellationToken.None, null, null, journal); }
            finally { WriteOut.Broken.Value = false; }
            journal.Close(result);
            Assert.Single(result.Errors);
            Assert.False(result.Cancelled);
            Assert.Equal(0, result.Done);
            Assert.Equal(5, Directory.GetFiles(_src, "*", SearchOption.AllDirectories).Length);

            // Rozmiar i data się zgadzają, treść nie: „Spróbuj ponownie” musi to zauważyć, zanim usunie oryginał.
            var broken = Path.Combine(target, "2.txt");
            var date = File.GetLastWriteTimeUtc(broken);
            File.WriteAllText(broken, new string('\0', (int)new FileInfo(broken).Length));
            File.SetLastWriteTimeUtc(broken, date);
            var again = Transfer.Execute(UnfinishedTransfer.Load(journal.FilePath!)!.Plan(CancellationToken.None), null, CancellationToken.None);
            Assert.Equal([], again.Errors);
            Assert.Empty(Directory.GetFileSystemEntries(_src));
            for (int i = 0; i < 4; i++) Assert.Equal($"treść {i}", File.ReadAllText(Path.Combine(target, $"{i}.txt")));
            Assert.Equal("folder", File.ReadAllText(Path.Combine(target, "F", "w środku.txt")));
        }
        finally { Directory.Delete(target, true); }
    }

    /// <summary>Kilka przeniesionych plików czeka naraz na usunięcie oryginałów: w dzienniku każdy ma nadal własny krok.</summary>
    [Fact]
    public void Files_moved_together_are_separate_steps_in_the_journal()
    {
        if (OtherFolder() is not { } target) return;
        try
        {
            for (int i = 0; i < 4; i++) Write($"src/{i}.txt", $"treść {i}");
            for (int i = 0; i < 3; i++) Write($"src/F/{i}.txt", $"F{i}");
            var sources = Directory.GetFileSystemEntries(_src).Order(StringComparer.Ordinal).ToArray();
            var plan = Transfer.Plan(sources, target, true, CancellationToken.None);
            var lines = new List<TransferJournal.Line>();
            var header = new TransferJournal.Header(1, "próba", true, false, target, sources.ToList(), [], DateTime.UtcNow, TransferJournal.BootId());
            var result = Transfer.Execute(plan, null, CancellationToken.None, null, null, TransferJournal.To(lines.Add, header));
            Assert.Equal([], result.Errors);
            Assert.Equal(5, result.Done);
            if (lines[0].Header == null) lines.Insert(0, new TransferJournal.Line { Header = header });

            Assert.Equal(sources, new UnfinishedTransfer("", lines, false).Steps(false).Select(s => s.Source).Order(StringComparer.Ordinal));
            // Dziennik urwany w dowolnym miejscu: element należy zawsze do swojego kroku.
            for (int end = 1; end <= lines.Count; end++)
                foreach (var step in new UnfinishedTransfer("", lines[..end], false).Steps(false))
                    Assert.All(step.Created, c => Assert.True(PathUtil.IsSameOrInside(c.Source, step.Source), $"{c.Source} w kroku {step.Source}"));

            Assert.Equal([], Transfer.Undo(true, new UnfinishedTransfer("", lines, false).Steps(true)).Errors);
            Assert.Equal(7, Directory.GetFiles(_src, "*", SearchOption.AllDirectories).Length);
        }
        finally { Directory.Delete(target, true); }
    }

    [Theory]
    [InlineData(-7)] // ujemne: program padł, gdy usuwał już oryginały
    [InlineData(4)]
    [InlineData(8)]
    [InlineData(13)]
    [InlineData(14)]
    public void Move_to_another_disk_is_finished_from_any_point(int steps)
    {
        if (OtherDisk() is not { } disk) return;
        var target = Directory.CreateDirectory(Path.Combine(disk, "e3k-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            for (int i = 0; i < 6; i++) Write($"src/F/p/{i}.txt", $"F{i}");
            for (int i = 0; i < 6; i++) Write($"src/G/{i}.txt", $"G{i}");
            var sources = new[] { Path.Combine(_src, "F"), Path.Combine(_src, "G") };
            Crash(Transfer.Plan(sources, target, true, CancellationToken.None), sources, Math.Abs(steps));
            if (steps < 0)
                foreach (var copied in Directory.GetFiles(Path.Combine(target, "F", "p")).Take(3)) File.Delete(Path.Combine(_src, "F", "p", Path.GetFileName(copied)));

            var (result, before) = Resume();
            Assert.Equal([], result.Errors);
            Assert.Empty(Directory.GetFileSystemEntries(_src));
            for (int i = 0; i < 6; i++)
            {
                Assert.Equal($"F{i}", File.ReadAllText(Path.Combine(target, "F", "p", $"{i}.txt")));
                Assert.Equal($"G{i}", File.ReadAllText(Path.Combine(target, "G", $"{i}.txt")));
            }
            Assert.Equal(12, Directory.GetFiles(target, "*", SearchOption.AllDirectories).Length);

            var undone = Transfer.Undo(true, [.. before.Steps(withUnfinished: false), .. result.Completed]);
            Assert.Equal([], undone.Errors);
            Assert.Equal(12, Directory.GetFiles(_src, "*", SearchOption.AllDirectories).Length);
            Assert.Empty(Directory.GetFiles(target, "*", SearchOption.AllDirectories));
        }
        finally { Directory.Delete(target, true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Big_file_goes_on_from_where_it_stopped(bool changed)
    {
        if (OtherDisk() is not { } disk) return; // na tym samym dysku btrfs albo XFS kopia jest klonem i nie ma czego przerwać
        var target = Directory.CreateDirectory(Path.Combine(disk, "e3k-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var data = new byte[90 << 20];
            new Random(5).NextBytes(data);
            var big = Path.Combine(_src, "duży.bin");
            File.WriteAllBytes(big, data);
            Crash(Transfer.Plan([big], target, false, CancellationToken.None), [big], 80, later: true);
            var part = Assert.Single(Directory.GetFiles(target));
            Assert.EndsWith(FileCopy.PartSuffix, part);
            if (changed)
            {
                data[10] ^= 0xFF;
                File.WriteAllBytes(big, data);
            }
            else // dowód, że początek nie jest kopiowany drugi raz
                using (var f = File.OpenWrite(part)) f.WriteByte((byte)(data[0] ^ 0xFF));

            long first = -1;
            var before = Assert.Single(UnfinishedTransfer.Find());
            var plan = before.Plan(CancellationToken.None);
            using var journal = before.Continue(plan)!;
            var progress = new Now(p => { if (first < 0 && p.BytesDone > 0) first = p.BytesDone; });
            var result = Transfer.Execute(plan, progress, CancellationToken.None, Transfer.Measure(plan, CancellationToken.None), null, journal);
            Assert.Equal([], result.Errors);
            var copy = File.ReadAllBytes(Assert.Single(Directory.GetFiles(target)));
            if (!changed)
            {
                Assert.InRange(first, 64 << 20, 90 << 20);
                Assert.NotEqual(data[0], copy[0]);
                copy[0] = data[0];
            }
            Assert.True(copy.AsSpan().SequenceEqual(data));
        }
        finally { Directory.Delete(target, true); }
    }

    sealed class Now(Action<Services.Sync.SyncProgress> show) : IProgress<Services.Sync.SyncProgress>
    {
        public void Report(Services.Sync.SyncProgress value) => show(value);
    }

    [Fact]
    public void Doubtful_files_after_power_loss_are_compared()
    {
        var sources = new[] { Path.Combine(_src, "F") };
        for (int i = 0; i < 6; i++) Write($"src/F/{i}.txt", $"treść {i}");
        Crash(Transfer.Plan(sources, _dst, false, CancellationToken.None), sources, 5);
        // Inne uruchomienie systemu, a jedna z kopii ma rozmiar i datę, ale nie treść.
        var path = Assert.Single(Directory.GetFiles(TransferJournal.Folder));
        File.WriteAllText(path, File.ReadAllText(path).Replace(TransferJournal.BootId(), "inny"));
        var broken = Directory.GetFiles(Path.Combine(_dst, "F")).First(f => f.EndsWith(".txt"));
        var date = File.GetLastWriteTimeUtc(broken);
        File.WriteAllText(broken, new string('\0', (int)new FileInfo(broken).Length));
        File.SetLastWriteTimeUtc(broken, date);

        var (result, _) = Resume();
        Assert.Equal([], result.Errors);
        for (int i = 0; i < 6; i++) Assert.Equal($"treść {i}", Read($"dst/F/{i}.txt"));
    }
}
