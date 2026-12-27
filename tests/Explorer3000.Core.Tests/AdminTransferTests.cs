using System.IO.Pipes;
using Explorer3000.Services;
using Explorer3000.Services.Sync;
using Xunit;

namespace Explorer3000.Core.Tests;

/// <summary>
/// „Zrób to jako administrator”: rozmowa dwóch procesów. Zamiast roota jest drugi wątek, a odmowę dostępu udają prawa
/// folderu, które „administrator” zastaje już poprawione.
/// </summary>
[Collection("SyncState")]
public sealed class AdminTransferTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("e3k-admin").FullName;
    readonly string? _config = Environment.GetEnvironmentVariable(ConfigService.OverrideVariable);
    readonly string _src, _dst;

    public AdminTransferTests()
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

    string Write(string path, string text)
    {
        path = Path.Combine(_dir, path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void Refused_part_is_finished_and_everything_can_be_undone()
    {
        if (OperatingSystem.IsWindows()) return;
        Write("src/F/a.txt", "a");
        Write("src/F/zamkniety/b.txt", "b");
        Write("src/c.txt", "c");
        Write("dst/c.txt", "było");
        var locked = Path.Combine(_src, "F", "zamkniety");
        File.SetUnixFileMode(locked, UnixFileMode.None);
        string[] sources = [Path.Combine(_src, "F"), Path.Combine(_src, "c.txt")];
        var plan = Transfer.Plan(sources, _dst, false, CancellationToken.None);
        foreach (var s in plan.Steps.Where(s => s.IsConflict)) s.Choice = ConflictChoice.KeepBoth;
        var journal = TransferJournal.Start(plan, sources, "F")!;
        var first = Transfer.Execute(plan, null, CancellationToken.None, null, null, journal);
        journal.Close(first);
        File.SetUnixFileMode(locked, (UnixFileMode)0x1ED);
        Assert.Equal(1, first.Denied);

        var seen = new List<SyncProgress>();
        var done = Talk(journal.FilePath!, new Reported(seen))!;
        Assert.Equal([], done.Result.Errors);
        Assert.Equal(0, done.Result.Denied);
        Assert.Null(done.Journal);
        Assert.True(done.CanUndo);
        Assert.NotEmpty(seen);
        Assert.Equal("b", File.ReadAllText(Path.Combine(_dst, "F", "zamkniety", "b.txt")));
        Assert.Equal(["było", "c"], Directory.GetFiles(_dst).Select(File.ReadAllText).Order()); // „zachowaj oba” bez drugiej kopii
        Assert.Empty(Directory.GetFiles(TransferJournal.Folder));

        var undone = Transfer.Undo(false, done.Steps);
        Assert.Equal([], undone.Errors);
        Assert.Equal(["c.txt"], Directory.GetFileSystemEntries(_dst).Select(Path.GetFileName));
    }

    [Fact]
    public void New_conflict_is_left_alone_and_the_rest_can_be_tried_again()
    {
        if (OperatingSystem.IsWindows()) return;
        var a = Write("src/a.txt", "nowy");
        var journal = Failed(a);
        Write("dst/a.txt", "pojawił się później, inny");
        var done = Talk(journal, null)!;
        Assert.Equal(1, done.Result.Skipped);
        Assert.Equal("pojawił się później, inny", File.ReadAllText(Path.Combine(_dst, "a.txt")));
    }

    [Fact]
    public void Refused_password_changes_nothing()
    {
        if (OperatingSystem.IsWindows()) return;
        var journal = Failed(Write("src/a.txt", "a"));
        var before = File.ReadAllText(journal);
        // pkexec bez hasła: czyta najwyżej kawałek, nic nie odpowiada, kończy się.
        Assert.Null(Talk(journal, null, serve: false));
        Assert.Equal(before, File.ReadAllText(journal));
        Assert.Empty(Directory.GetFiles(_dst));
    }

    [Fact]
    public void Interrupting_reaches_the_administrator()
    {
        if (OperatingSystem.IsWindows()) return;
        var journal = Failed(Enumerable.Range(0, 400).Select(i => Write($"src/{i}.txt", new string('x', 5000))).ToArray());
        using var stop = new CancellationTokenSource();
        var done = Talk(journal, new Stopper(stop), ct: stop.Token)!;
        Assert.True(done.Result.Cancelled);
        Assert.NotNull(done.Journal);
        Assert.Empty(Directory.GetFiles(_dst, "*" + FileCopy.PartSuffix));
        Assert.True(Directory.GetFiles(_dst).Length < 400);
    }

    /// <summary>Kopiowanie, którego system w całości odmówił.</summary>
    string Failed(params string[] sources)
    {
        var plan = Transfer.Plan(sources, _dst, false, CancellationToken.None);
        var journal = TransferJournal.Start(plan, sources, "próba")!;
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(_dst, (UnixFileMode)0x16D); // r-xr-xr-x
        var result = Transfer.Execute(plan, null, CancellationToken.None, null, null, journal);
        journal.Close(result);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(_dst, (UnixFileMode)0x1ED); // rwxr-xr-x
        Assert.Equal(sources.Length, result.Denied);
        return journal.FilePath!;
    }

    static AdminResult? Talk(string journal, IProgress<SyncProgress>? progress, bool serve = true, CancellationToken ct = default)
    {
        using var toAdmin = new AnonymousPipeServerStream(PipeDirection.Out);
        using var fromAdmin = new AnonymousPipeServerStream(PipeDirection.In);
        var input = new AnonymousPipeClientStream(PipeDirection.In, toAdmin.ClientSafePipeHandle);
        var output = new AnonymousPipeClientStream(PipeDirection.Out, fromAdmin.ClientSafePipeHandle);
        var admin = new Thread(() =>
        {
            if (serve) AdminTransfer.Serve(input, output);
            input.Dispose();
            output.Dispose();
        });
        admin.Start();
        var result = AdminTransfer.Follow(journal, toAdmin, fromAdmin, progress, ct);
        admin.Join();
        return result;
    }

    sealed class Reported(List<SyncProgress> seen) : IProgress<SyncProgress>
    {
        public void Report(SyncProgress value) => seen.Add(value);
    }

    sealed class Stopper(CancellationTokenSource stop) : IProgress<SyncProgress>
    {
        public void Report(SyncProgress value) => stop.Cancel();
    }
}
