using System.Diagnostics;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

/// <summary>Wcześniejsze wersje pliku: migawki czytane wprost i przez pomocnika roota, restic, synchronizacja.</summary>
[Collection("RootHelper")]
public sealed class FileVersionsTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("e3k-wersje").FullName;
    readonly string _home;
    readonly Func<IReadOnlyList<string>, CancellationToken, (int, string, string)> _runner = RootHelper.Runner;
    readonly Func<IReadOnlyList<string>, ProcessStartInfo> _start = RootHelper.Start;
    static readonly DateTime Monday = new(2026, 12, 14, 9, 0, 0), Friday = new(2026, 12, 18, 9, 0, 0), Today = new(2026, 12, 24, 9, 0, 0);

    public FileVersionsTests() => _home = Directory.CreateDirectory(Path.Combine(_dir, "home")).FullName;

    public void Dispose()
    {
        (RootHelper.Runner, RootHelper.Start) = (_runner, _start);
        Directory.Delete(_dir, true);
    }

    static string Write(string path, string text, DateTime modified)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        File.SetLastWriteTime(path, modified);
        return path;
    }

    void Snapshot(int number, string dateUtc, string text, DateTime modified)
    {
        var at = Path.Combine(_home, ".snapshots", number.ToString());
        Write(Path.Combine(at, "snapshot", "jan", "umowa.txt"), text, modified);
        File.WriteAllText(Path.Combine(at, "info.xml"), $"<?xml version=\"1.0\"?>\n<snapshot>\n  <num>{number}</num>\n  <date>{dateUtc}</date>\n</snapshot>\n");
    }

    static IReadOnlyList<FileVersion> All(string path, params SyncJob[] jobs) =>
        FileVersions.Merge(FileVersions.Sources(path, jobs).Where(s => s.Find != null).SelectMany(s => s.Find!(CancellationToken.None)), path);

    /// <summary>Lista mówi, czym wersja różni się od pliku, który leży tu teraz.</summary>
    [Fact]
    public void Version_says_how_it_differs_from_the_current_file()
    {
        var now = new FileInfo(Write(Path.Combine(_home, "jan", "umowa.txt"), new string('x', 3000), Friday));
        string Against(DateTime modified, long size) => new FileVersion("kopia", Today, modified, size, IsDirectory: false).Against(now);

        Assert.Equal($"starsza, mniejsza o {Fmt.Size(1000)}", Against(Monday, 2000));
        Assert.Equal($"nowsza, większa o {Fmt.Size(500)}", Against(Friday.AddHours(1), 3500));
        Assert.Equal("ta sama data, ten sam rozmiar", Against(Friday.AddSeconds(1), 3000));
        Assert.Equal("taka sama jak teraz", (new FileVersion("kopia", Today, Friday, 3000, false) { IsCurrent = true }).Against(now));
        Assert.Equal("", new FileVersion("kopia", Today, Monday, 2000, false).Against(new FileInfo(Path.Combine(_home, "nie-ma"))));
        Assert.Equal("", new FileVersion("kopia", Today, Monday, 0, IsDirectory: true).Against(now));
    }

    [Fact]
    public void Snapshots_repeating_the_same_file_are_one_version()
    {
        if (!OperatingSystem.IsLinux()) return;
        Snapshot(1, "2026-12-14 10:00:00", "pierwsza", Monday);
        Snapshot(2, "2026-12-15 10:00:00", "pierwsza", Monday);
        Snapshot(3, "2026-12-18 10:00:00", "druga wersja", Friday);
        Write(Path.Combine(_home, ".explorer3000-migawki", "20261219-101500", "jan", "umowa.txt"), "druga wersja", Friday);
        Directory.CreateDirectory(Path.Combine(_home, ".snapshots", "4", "snapshot", "jan")); // bez info.xml: snapper jeszcze ją robi albo już usuwa
        var file = Write(Path.Combine(_home, "jan", "umowa.txt"), "trzecia, obecna", Today);

        var found = All(file);
        Assert.Equal([Friday, Monday], found.Select(v => v.Modified));
        Assert.Equal([2, 2], found.Select(v => v.Repeats));
        Assert.Equal("migawka programu", found[0].From);
        Assert.Equal("migawka snappera nr 2", found[1].From);
        Assert.Equal(new DateTime(2026, 12, 15, 10, 0, 0, DateTimeKind.Utc).ToLocalTime(), found[1].Saved);
        Assert.Equal("pierwsza", File.ReadAllText(found[1].Path!));
        Assert.DoesNotContain(found, v => v.IsCurrent);

        // Plik taki jak w migawce jest oznaczony, a folder pokazuje każdą migawkę.
        Write(file, "druga wersja", Friday);
        Assert.Equal([true, false], All(file).Select(v => v.IsCurrent));
        Assert.Equal(4, All(Path.Combine(_home, "jan")).Count);
        // Skasowanego pliku też da się szukać, a w samej migawce nie.
        File.Delete(file);
        Assert.Equal(2, All(file).Count);
        Assert.Empty(FileVersions.Sources(Path.Combine(_home, ".snapshots", "1", "snapshot", "jan", "umowa.txt"), []));
    }

    [Fact]
    public void Separately_mounted_folder_is_not_in_the_snapshot_above_it()
    {
        if (!OperatingSystem.IsLinux()) return;
        Snapshot(1, "2026-12-14 10:00:00", "x", Monday);
        var file = Write(Path.Combine(_home, "jan", "umowa.txt"), "y", Today);
        static MountEntry Mount(string at) => new(at, "btrfs");
        Assert.Equal((_home, Path.Combine("jan", "umowa.txt")), SnapshotVersions.Locate(file, [Mount("/"), Mount(_home)]));
        Assert.Null(SnapshotVersions.Locate(file, [Mount("/"), Mount(Path.Combine(_home, "jan"))]));
    }

    [Fact]
    public void Sync_versions_and_the_other_side_are_found_from_both_folders()
    {
        var left = Path.Combine(_dir, "praca");
        var right = Path.Combine(_dir, "kopia");
        var job = new SyncJob { Id = "z1", Name = "Praca", Mode = SyncMode.Mirror, Pairs = { new SyncPair { Left = left, Right = right } } };
        var file = Write(Path.Combine(left, "a", "plan.xlsx"), "nowy plan", Today);
        Write(Path.Combine(right, "a", "plan.xlsx"), "piątkowy", Friday);
        Write(Path.Combine(right, SyncVersions.Name, "a", SyncVersions.VersionName("plan.xlsx", Friday)), "poniedziałkowy plan", Monday);
        Write(Path.Combine(right, SyncVersions.Name, "a", SyncVersions.VersionName("inny.xlsx", Friday)), "inny", Monday);

        var found = All(file, job);
        Assert.Equal(["piątkowy", "poniedziałkowy plan"], found.Select(v => File.ReadAllText(v.Path!)));
        Assert.Equal([$"kopia w {Path.Combine(right, "a")}", "synchronizacja „Praca”"], found.Select(v => v.From));
        Assert.Equal(2, All(Path.Combine(right, "a", "plan.xlsx"), job).Count); // wersja i plik z drugiej strony
        Assert.Empty(FileVersions.Sources(Path.Combine(_dir, "inny", "plan.xlsx"), [job]));
        Assert.Equal("plan (wersja 2026-12-14 0900).xlsx", FileVersions.NameBeside(file, found[1]));
    }

    [Fact]
    public void Version_takes_the_place_only_when_the_current_file_is_safe_in_the_trash()
    {
        var file = Write(Path.Combine(_dir, "plan.txt"), "obecny", Today);
        var old = Write(Path.Combine(_dir, "wersje", "plan.txt"), "dawny", Monday);
        var version = new FileVersion("test", Monday, Monday, 5, false) { Path = old };
        var bin = Path.Combine(_dir, "kosz.txt");
        TrashItem ToTrash(string p) { File.Move(p, bin); return new TrashItem(bin, "", p, null, _dir); }
        string Back(TrashItem t) { File.Move(t.TrashedPath, t.OriginalPath); return t.OriginalPath; }

        var plan = FileVersions.RestorePlan(version, old, file, default);
        Assert.Equal(Path.Combine(_dir, "plan (wersja 2026-12-14 0900).txt"), Assert.Single(plan.Steps).Dest);
        var copy = Assert.Single(Transfer.Execute(plan, null, default).Completed);
        Assert.Throws<IOException>(() => FileVersions.PutInPlace(copy, file, _ => throw new IOException("kosz"), Back));
        Assert.Equal("obecny", File.ReadAllText(file));

        var (step, trashed) = FileVersions.PutInPlace(copy, file, ToTrash, Back);
        Assert.Equal(("dawny", Monday, "obecny"), (File.ReadAllText(file), File.GetLastWriteTime(file), File.ReadAllText(bin)));
        Assert.False(File.Exists(copy.Dest));
        // Cofnięcie usuwa wersję i zwalnia miejsce, a plik zmieniony po przywróceniu zostaje.
        Assert.Equal(1, Transfer.Undo(false, [step]).Done);
        Back(trashed!);
        Assert.Equal("obecny", File.ReadAllText(file));

        (step, _) = FileVersions.PutInPlace(Assert.Single(Transfer.Execute(FileVersions.RestorePlan(version, old, file, default), null, default).Completed), file, ToTrash, Back);
        File.WriteAllText(file, "dopisane później");
        Assert.Equal((0, 1), (Transfer.Undo(false, [step]).Done, Transfer.Undo(false, [step]).Kept));
        Assert.Equal("dopisane później", File.ReadAllText(file));
    }

    [Fact]
    public void Very_long_name_is_found_too()
    {
        var left = Path.Combine(_dir, "praca");
        var name = (OperatingSystem.IsWindows() ? new string('a', 240) : new string('ż', 120)) + ".txt";
        var job = new SyncJob { Id = "z1", Name = "Praca", Pairs = { new SyncPair { Left = left, Right = Path.Combine(_dir, "kopia") } } };
        var (folder, version) = SyncVersions.VersionPlace(name, Friday);
        Assert.NotEqual("", folder);
        Write(Path.Combine(_dir, "kopia", SyncVersions.Name, folder, version), "stara", Monday);
        Assert.Equal("stara", File.ReadAllText(Assert.Single(All(Path.Combine(left, name), job)).Path!));
    }

    // ------------------------------------------------------------------ pomocnik roota

    ProcessStartInfo Helper(IEnumerable<string> args)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(d!.FullName, "packaging", "linux", "root-helper", "explorer3000-root-helper"))) d = d.Parent;
        var conf = Path.Combine(_dir, "root-helper.conf");
        File.WriteAllText(conf, $"source={_home}\n");
        var psi = new ProcessStartInfo("bash") { RedirectStandardOutput = true, RedirectStandardError = true };
        psi.ArgumentList.Add(Path.Combine(d.FullName, "packaging", "linux", "root-helper", "explorer3000-root-helper"));
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["E3K_HELPER_TEST_CONF"] = conf;
        return psi;
    }

    (int Code, string Stdout, string Stderr) Run(params string[] args)
    {
        using var p = Process.Start(Helper(args))!;
        var e = p.StandardError.ReadToEndAsync();
        var o = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, o, e.Result);
    }

    [Fact]
    public void Helper_lists_and_reads_a_version()
    {
        if (!OperatingSystem.IsLinux() || Environment.UserName == "root") return;
        Snapshot(1, "2026-12-14 10:00:00", "pierwsza ąę\n\0dane", Monday);
        Snapshot(12, "2026-12-18 10:00:00", "", Friday);
        File.SetUnixFileMode(Path.Combine(_home, ".snapshots", "1", "snapshot", "jan", "umowa.txt"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
        Directory.CreateDirectory(Path.Combine(_home, ".snapshots", "smieci"));
        RootHelper.Runner = (args, _) => Run([.. args]);
        RootHelper.Start = Helper;

        var found = RootHelper.Versions(_home, Path.Combine("jan", "umowa.txt"), default).OrderBy(v => v.Saved).ToList();
        Assert.Equal([Monday, Friday], found.Select(v => v.Modified));
        Assert.Equal(["migawka snappera nr 1", "migawka snappera nr 12"], found.Select(v => v.From));
        var into = Directory.CreateDirectory(Path.Combine(_dir, "wyjete")).FullName;
        var file = found[0].Extract!(into, default);
        Assert.Equal("pierwsza ąę\n\0dane", File.ReadAllText(file));
        Assert.Equal(Monday, File.GetLastWriteTime(file));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead, File.GetUnixFileMode(file));
        Assert.True(Assert.Single(RootHelper.Versions(_home, "jan", default), v => v.From.EndsWith(" 1")).IsDirectory);

        // Zniknęła między listą a odczytem: błąd i żadnego pliku.
        File.Delete(file);
        Directory.Delete(Path.Combine(_home, ".snapshots", "1", "snapshot"), true);
        Assert.Contains("nie ma już migawki", Assert.Throws<RootHelperException>(() => found[0].Extract!(into, default)).Message);
        Assert.Empty(Directory.GetFiles(into));
    }

    [Fact]
    public void Helper_does_not_leave_the_snapshot()
    {
        if (!OperatingSystem.IsLinux() || Environment.UserName == "root") return;
        Snapshot(1, "2026-12-14 10:00:00", "x", Monday);
        var secret = Write(Path.Combine(_dir, "sekret"), "s", Monday);
        Directory.CreateSymbolicLink(Path.Combine(_home, ".snapshots", "2"), Path.Combine(_home, ".snapshots", "1"));
        Directory.CreateDirectory(Path.Combine(_home, ".snapshots", "3"));
        Directory.CreateSymbolicLink(Path.Combine(_home, ".snapshots", "3", "snapshot"), _dir);
        foreach (var bad in new[] { "../sekret", "jan/../../../sekret", "/etc/passwd", "", "jan//umowa.txt", "./jan/umowa.txt", "jan\numowa.txt" })
        {
            Assert.NotEqual(0, Run("read", _home, "snapper", "1", bad).Code);
            Assert.NotEqual(0, Run("versions", _home, bad).Code);
        }
        foreach (var id in new[] { "2", "3", "../1", "", "abc", "1/snapshot" }) Assert.NotEqual(0, Run("read", _home, "snapper", id, "jan/umowa.txt").Code);
        Assert.NotEqual(0, Run("read", _home, "snapper", "3", "sekret").Code);
        Assert.NotEqual(0, Run("read", _home, "inne", "1", "jan/umowa.txt").Code);
        Assert.NotEqual(0, Run("versions", _dir, "sekret").Code); // spoza konfiguracji
        Assert.Single(Run("versions", _home, "jan/umowa.txt").Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Assert.True(File.Exists(secret));
    }

    // ------------------------------------------------------------------ restic

    [Fact]
    public void Restic_pattern_means_the_name_itself()
    {
        Assert.Equal(@"/a/[[]b]c[*][?]\\d", ResticVersions.Pattern(@"/a/[b]c*?\d"));
        var found = ResticVersions.Parse("""
            [{"matches":[{"path":"/home/jan/a.txt","type":"file","mtime":"2026-12-14T09:00:00.5+01:00","size":7},{"path":"/home/jan/a.txt/b","type":"file","mtime":"2026-12-14T09:00:00+01:00","size":1}],"hits":2,"snapshot":"abc"},
             {"matches":null,"hits":0,"snapshot":"def"},{"matches":[{"path":"/home/jan/a.txt","type":"symlink","mtime":"2026-12-14T09:00:00+01:00"}],"hits":1,"snapshot":"ghi"}]
            """, "/home/jan/a.txt");
        Assert.Equal(("abc", 7), (Assert.Single(found).Snapshot, found[0].Size));
        Assert.Empty(ResticVersions.Parse("", "/x"));
    }

    [Theory]
    [InlineData(10, "Fatal: repository does not exist: unable to open config file", "nie ma jeszcze żadnej kopii")]
    [InlineData(1, "Fatal: unable to open config file: stat /mnt/dysk/kopia/config\nIs there a repository at the following location?", "nie ma jeszcze żadnej kopii")]
    [InlineData(12, "Fatal: wrong password or no key found", "Złe hasło kopii.")]
    [InlineData(1, "Fatal: wrong password or no key found", "Złe hasło kopii.")]
    [InlineData(11, "unable to create lock", "(kod 11): unable to create lock")]
    public void Restic_problem_is_told_in_own_words(int code, string stderr, string expected)
    {
        var text = ResticBackup.Explain(new SyncJob { Backup = new SyncBackupSettings { Target = "/mnt/dysk/kopia" } }, code, stderr);
        Assert.Contains(expected, text);
        Assert.Equal(code == 11, text.Contains("restic"));
    }
}
