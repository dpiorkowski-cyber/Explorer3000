using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>Testy zajmujące całą pulę wątków: nie mogą iść obok innych.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class BusyThreadPoolCollection
{
    public const string Name = "BusyThreadPool";
}

/// <summary>
/// Wynik polecenia przy zajętej puli wątków i crontab po nieudanym odczycie. Prawdziwego crontaba testy nie dotykają:
/// <c>crontab</c> to skrypt w folderze tymczasowym, który zapisuje każde wywołanie.
/// </summary>
[Collection(BusyThreadPoolCollection.Name)]
public sealed class ProcessCaptureTests : IDisposable
{
    const string Foreign = "MAILTO=jan\n# kopia nocna\n0 3 * * * /usr/local/bin/kopia\n";
    const string Ours = "30 2 * * * '/opt/explorer3000/explorer3000' --sync abc >/dev/null 2>&1 # explorer3000-sync:abc\n";
    const string Other = "0 5 * * * '/opt/explorer3000/explorer3000' --sync xyz >/dev/null 2>&1 # explorer3000-sync:xyz\n";
    const string NewEntry = "15 4 * * * '/opt/explorer3000/explorer3000' --sync abc >/dev/null 2>&1 # explorer3000-sync:abc";

    static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    readonly string _dir = Directory.CreateTempSubdirectory("e3k-capture-").FullName;

    string Table => Path.Combine(_dir, "tabela");
    string Calls => Path.Combine(_dir, "wywolania");

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    /// <summary>Pula wątków zajęta aż do <see cref="Dispose"/>: nowe zadania i asynchroniczne odczyty czekają.</summary>
    sealed class BusyPool : IDisposable
    {
        readonly ManualResetEventSlim _release = new();
        readonly Task[] _blockers;

        public BusyPool()
        {
            _blockers = Enumerable.Range(0, 400).Select(_ => Task.Run(() => _release.Wait())).ToArray();
            var probe = Task.Run(() => { });
            Thread.Sleep(300);
            Assert.False(probe.IsCompleted, "Pula wątków miała być zajęta.");
        }

        /// <summary>Czy pula była zajęta do tej chwili (część zadań jeszcze się nie zaczęła).</summary>
        public void AssertStillBusy() => Assert.Contains(_blockers, t => t.Status == TaskStatus.WaitingToRun);

        public void Dispose()
        {
            _release.Set();
            Task.WaitAll(_blockers, TimeSpan.FromSeconds(30));
        }
    }

    string Tool(string name, string body)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, "#!/bin/sh\n" + body + "\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    /// <summary>Atrapa crontaba; <paramref name="list"/>: co robi <c>crontab -l</c> (domyślnie jak cronie).</summary>
    string Crontab(string? table, string? list = null, string remove = "rm \"$t\"", string write = "cat > \"$t\"")
    {
        if (table != null) File.WriteAllText(Table, table);
        list ??= "if [ -f \"$t\" ]; then cat \"$t\"; else echo 'no crontab for jan' >&2; exit 1; fi";
        return Tool("crontab", $"""
            t='{Table}'
            echo "$1" >> '{Calls}'
            case "$1" in
              -l) {list} ;;
              -r) {remove} ;;
              -) {write} ;;
            esac
            """);
    }

    string[] Called => File.Exists(Calls) ? File.ReadAllLines(Calls) : [];

    // ------------------------------------------------------------------ odczyt wyjścia

    [Fact]
    public void Whole_output_is_read_when_the_thread_pool_is_busy()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var busy = new BusyPool();
        for (int i = 0; i < 5; i++)
        {
            var r = ProcessCapture.Run("/bin/sh", ["-c", "printf 'wiersz\\n'; head -c 200000 /dev/zero | tr '\\0' x; echo blad >&2"], Limit)!;
            Assert.True(r.Succeeded);
            Assert.Equal("wiersz\n".Length + 200000, r.Output.Length);
            Assert.Equal("blad\n", r.Error);
        }
        busy.AssertStillBusy();
    }

    [Theory]
    [InlineData("sleep 4 &", "")]
    [InlineData("printf 'jeden\\ndw'; sleep 4 &", "jeden\ndw")]
    [InlineData("printf caly; sleep 4 >/dev/null &", "caly")] // trzymane tylko wyjście błędów
    public void Output_held_by_a_background_process_is_marked_incomplete(string script, string output)
    {
        if (!OperatingSystem.IsLinux()) return;
        using var busy = new BusyPool();
        var r = ProcessCapture.Run("/bin/sh", ["-c", script], Limit)!;
        Assert.Equal((0, output, false, false), (r.ExitCode, r.Output, r.Complete, r.Succeeded));
        Assert.Throws<InvalidOperationException>(() => ProcessCapture.Require("/bin/sh", ["-c", script], Limit));
    }

    [Fact]
    public void Require_gives_only_a_whole_output_of_a_successful_command()
    {
        if (!OperatingSystem.IsLinux()) return;
        Assert.Equal("", ProcessCapture.Require("/bin/sh", ["-c", "true"], Limit));
        Assert.Equal("a\n", ProcessCapture.Require("/bin/sh", ["-c", "echo a"], Limit));
        var failed = Assert.Throws<InvalidOperationException>(() => ProcessCapture.Require("/bin/sh", ["-c", "echo 'No such schema' >&2; exit 1"], Limit));
        Assert.Contains("No such schema", failed.Message);
        Assert.Throws<InvalidOperationException>(() => ProcessCapture.Require("/bin/sh", ["-c", "sleep 20"], TimeSpan.FromMilliseconds(200)));
        Assert.Throws<InvalidOperationException>(() => ProcessCapture.Require(Path.Combine(_dir, "nie-ma"), [], Limit));
    }

    // ------------------------------------------------------------------ crontab: nieudany odczyt niczego nie zapisuje

    public static TheoryData<string> BrokenLists => new()
    {
        "sleep 4 &",                        // pusty, niepełny, kod 0
        "head -n 2 \"$t\"; sleep 4 &",      // część wpisów, kod 0
        "cat \"$t\"; sleep 4 &",            // wszystko, ale nie wiadomo, czy to koniec
        "sleep 4 & echo 'no crontab for jan' >&2; exit 1", // niepełny odczyt nie udaje braku crontaba
        "echo 'You (jan) are not allowed to use this program (crontab)' >&2; exit 1",
        "exit 139",
    };

    [Theory]
    [MemberData(nameof(BrokenLists))]
    public void Failed_read_of_crontab_writes_nothing(string list)
    {
        if (!OperatingSystem.IsLinux()) return;
        var table = Foreign + Ours + Other;
        var crontab = Crontab(table, list);
        using var busy = new BusyPool();

        Assert.Throws<InvalidOperationException>(() => CronTable.SetJob("abc", [NewEntry], crontab));   // Apply
        Assert.Throws<InvalidOperationException>(() => CronTable.RemoveJob("abc", crontab));            // Remove
        Assert.Throws<InvalidOperationException>(() => CronTable.RemoveJobs(_ => true, crontab));       // CleanOrphans

        Assert.Equal(["-l", "-l", "-l"], Called); // same odczyty: ani „-”, ani „-r”
        Assert.Equal(table, File.ReadAllText(Table));
    }

    [Fact]
    public void Crontab_changes_keep_foreign_entries_when_the_thread_pool_is_busy()
    {
        if (!OperatingSystem.IsLinux()) return;
        var crontab = Crontab(Foreign + Ours + Other);
        using var busy = new BusyPool();

        CronTable.SetJob("abc", [NewEntry], crontab);
        Assert.Equal(Foreign + Other + NewEntry + "\n", File.ReadAllText(Table));
        Assert.Equal(["-l", "-"], Called); // podmiana jednym zapisem

        CronTable.RemoveJobs(id => id == "xyz", crontab);
        Assert.Equal(Foreign + NewEntry + "\n", File.ReadAllText(Table));

        CronTable.RemoveJob("abc", crontab);
        Assert.Equal(Foreign, File.ReadAllText(Table));

        File.Delete(Calls);
        CronTable.RemoveJob("abc", crontab);
        CronTable.RemoveJobs(_ => true, crontab);
        Assert.Equal(["-l", "-l"], Called); // nie ma czego usuwać - bez zapisu
        busy.AssertStillBusy();
    }

    [Fact]
    public void No_crontab_is_an_empty_list_and_the_last_entry_removes_it()
    {
        if (!OperatingSystem.IsLinux()) return;
        var crontab = Crontab(null);
        using var busy = new BusyPool();

        Assert.Empty(CronTable.Read(crontab));
        CronTable.RemoveJob("abc", crontab);
        Assert.False(File.Exists(Table));

        CronTable.SetJob("abc", [NewEntry], crontab);
        Assert.Equal(NewEntry + "\n", File.ReadAllText(Table));

        CronTable.RemoveJob("abc", crontab);
        Assert.False(File.Exists(Table));
        Assert.Equal("-r", Called[^1]);
    }

    [Fact]
    public void Failed_removal_of_the_last_entry_is_reported()
    {
        if (!OperatingSystem.IsLinux()) return;
        var crontab = Crontab(Ours, remove: "echo 'crontab: brak miejsca' >&2; exit 1");
        var ex = Assert.Throws<InvalidOperationException>(() => CronTable.RemoveJob("abc", crontab));
        Assert.Contains("brak miejsca", ex.Message);
        Assert.Equal(Ours, File.ReadAllText(Table));
    }

    [Theory]
    [InlineData("echo 'crontab: zly wpis' >&2; exit 1", "zly wpis")]
    [InlineData("exit 0", "crontab")] // skończył bez błędu, ale nie przeczytał całości
    public void Crontab_that_stops_reading_is_reported_with_its_own_reason(string write, string reason)
    {
        if (!OperatingSystem.IsLinux()) return;
        // Więcej, niż mieści potok: zapis zawsze trafia na zamknięte wejście, nie tylko na zajętym komputerze.
        var table = string.Concat(Enumerable.Repeat(Foreign, 300_000 / Foreign.Length));
        var crontab = Crontab(table, write: write);
        var ex = Assert.Throws<InvalidOperationException>(() => CronTable.SetJob("abc", [NewEntry], crontab));
        Assert.Contains(reason, ex.Message);
        Assert.Equal(table, File.ReadAllText(Table));
    }

    // ------------------------------------------------------------------ inne odczyty

    [Fact]
    public void Cut_off_path_of_a_mounted_disk_is_not_used()
    {
        if (!OperatingSystem.IsLinux()) return;
        // Urwana ścieżka wskazuje istniejący folder nadrzędny.
        Assert.Null(GioMount.LocalPath("smb://nas/filmy", Tool("gio-urwane", $"printf 'local path: {_dir}'; sleep 4 &")));
        Assert.Equal(_dir, GioMount.LocalPath("smb://nas/filmy", Tool("gio", $"echo 'local path: {_dir}'")));
    }
}
