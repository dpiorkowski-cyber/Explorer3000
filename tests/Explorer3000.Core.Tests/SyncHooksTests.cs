using Explorer3000.Models;
using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

/// <summary>Polecenia przed / po przebiegu (D35). Procesy prawdziwe - tylko na Linuksie (/bin/sh).</summary>
public sealed class SyncHooksTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "e3k-hooks-" + Guid.NewGuid().ToString("N"));

    public SyncHooksTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    static SyncJob Job(SyncHook? before = null, SyncHook? after = null) =>
        new() { Id = "abc123", Name = "Kopia „domowa”", Before = before, After = after };

    static SyncHook Sh(string script, int minutes = 1) => new() { Program = "/bin/sh", Arguments = "-c '" + script.Replace("'", "'\\''") + "'", TimeoutMinutes = minutes };

    [Fact]
    public void Validates_settings()
    {
        Assert.Null(SyncHooks.Validate(null));
        Assert.Null(SyncHooks.Validate(new SyncHook()));
        Assert.Null(SyncHooks.Validate(new SyncHook { Program = "/usr/bin/systemctl", Arguments = "--user stop 'moja usługa'" }));
        Assert.NotNull(SyncHooks.Validate(new SyncHook { Program = "x", Arguments = "'bez końca" }));
        Assert.NotNull(SyncHooks.Validate(new SyncHook { Program = "x", TimeoutMinutes = 0 }));
        Assert.NotNull(SyncHooks.Validate(new SyncHook { Program = "a\nb" }));
    }

    [Fact]
    public void Passes_environment_and_output_without_shell()
    {
        if (!OperatingSystem.IsLinux()) return;
        var job = Job();
        var run = SyncHooks.Run(Sh("echo \"$E3K_JOB|$E3K_JOB_ID|$E3K_PHASE|$E3K_RESULT\"; echo blad >&2"), job, before: false, "ok");
        Assert.True(run.Ok);
        Assert.Contains("Kopia „domowa”|abc123|after|ok", run.Output);
        Assert.Contains("blad", run.Output);
        // Argumenty bez powłoki: $HOME i ; zostają napisami.
        run = SyncHooks.Run(new SyncHook { Program = "/bin/echo", Arguments = "'$HOME;' \"a b\"" }, job, before: true);
        Assert.Equal("$HOME; a b", run.Output);
    }

    [Fact]
    public void Failure_timeout_and_missing_program()
    {
        if (!OperatingSystem.IsLinux()) return;
        var job = Job();
        var fail = SyncHooks.Run(Sh("exit 3"), job, true);
        Assert.False(fail.Ok);
        Assert.Equal(3, fail.ExitCode);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var slow = SyncHooks.Run(Sh("sleep 30"), job, true, null, default, TimeSpan.FromMilliseconds(500));
        Assert.True(slow.TimedOut);
        Assert.False(slow.Ok);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10));
        var missing = SyncHooks.Run(new SyncHook { Program = "/nie/ma/programu" }, job, true);
        Assert.False(missing.Ok);
        Assert.NotNull(missing.StartError);
    }

    [Fact]
    public void Before_failure_holds_the_run_and_skips_after()
    {
        if (!OperatingSystem.IsLinux()) return;
        var marker = Path.Combine(_dir, "po.txt");
        var job = Job(Sh("exit 1"), Sh($"touch '{marker}'"));
        var log = new List<SyncLogItem>();
        var held = SyncHooks.RunBefore(job, log);
        Assert.NotNull(held);
        Assert.False(held!.Ok);
        Assert.Equal(1, held.SafetyBlocks);
        Assert.Equal("held", SyncHooks.ResultCode(held));
        Assert.Single(held.Log);
        Assert.False(File.Exists(marker)); // „po” nie rusza, gdy „przed” się nie udało
    }

    [Fact]
    public void After_gets_result_and_its_failure_is_an_error()
    {
        if (!OperatingSystem.IsLinux()) return;
        var file = Path.Combine(_dir, "wynik.txt");
        var job = Job(Sh("true"), Sh($"echo \"$E3K_RESULT\" > '{file}'; exit 2"));
        var log = new List<SyncLogItem>();
        Assert.Null(SyncHooks.RunBefore(job, log));
        var result = new SyncResult();
        SyncHooks.RunAfter(job, result, log);
        Assert.Equal("ok", File.ReadAllText(file).Trim());
        Assert.False(result.Ok);
        Assert.Single(result.Errors);
        Assert.Equal(2, result.Log.Count); // przed + po, w kolejności
        Assert.StartsWith(L.T("Polecenie przed"), result.Log[0].Action);
        Assert.Null(result.Log[0].Error);    // udane „przed” to nie błąd
        Assert.NotNull(result.Log[1].Error); // „po” z kodem 2
    }
}
