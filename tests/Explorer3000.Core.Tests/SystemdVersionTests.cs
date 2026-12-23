using System.Diagnostics;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>Nieudany odczyt wersji systemd nie wyłącza ochrony „$” w poleceniach na stałe.</summary>
public sealed class SystemdVersionTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("e3k-systemd-").FullName;

    string Calls => Path.Combine(_dir, "wywolania");

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    string Script(string name, string body)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, "#!/bin/sh\n" + body + "\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    /// <summary>systemd-run, który przy pierwszym pytaniu robi <paramref name="first"/>, a przy następnych <paramref name="then"/>.</summary>
    string SystemdRun(string first, string then) =>
        Script("systemd-run", $"echo x >> '{Calls}'\nif [ $(wc -l < '{Calls}') -eq 1 ]; then {first}\nelse {then}; fi");

    [Theory]
    [InlineData("exit 1")]
    [InlineData("sleep 4 &")]                        // kod 0, wynik pusty i niepełny
    [InlineData("printf 'systemd 26'; sleep 4 &")]   // urwany numer
    [InlineData("echo cos innego")]
    public void Failed_read_is_retried_and_dollar_signs_stay_protected(string first)
    {
        if (!OperatingSystem.IsLinux()) return;
        var version = new SystemdVersion(SystemdRun(first, "echo 'systemd 262 (262.2-1-arch)'"));
        string[] command = ["/tmp/skrypt ${HOME}.sh", "$HOME"];

        // Pierwsze użycie: wersja nieznana, więc polecenie z „$” nie idzie przez systemd-run (rozwinąłby je).
        int unknown = version.Get();
        Assert.Equal(0, unknown);
        Assert.False(ScriptLaunch.FitsUnit(command, unknown));
        Assert.True(ScriptLaunch.FitsUnit(["/tmp/skrypt.sh", "a"], unknown));

        // Drugie: odczyt się udał, jednostka z wyłączonym rozwijaniem i niezmienionym poleceniem.
        int known = version.Get();
        Assert.Equal(262, known);
        Assert.True(ScriptLaunch.FitsUnit(command, known));
        var argv = ScriptLaunch.Detached(command, "explorer3000-run-t-1", null, known);
        Assert.InRange(argv.IndexOf("--expand-environment=no"), 1, argv.IndexOf("--") - 1);
        Assert.Equal(command, argv.TakeLast(2));

        // Udany odczyt jest pamiętany.
        Assert.Equal(262, version.Get());
        Assert.Equal(2, File.ReadAllLines(Calls).Length);
    }

    [Fact]
    public void After_a_failed_read_the_real_systemd_run_leaves_dollar_signs_alone()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/systemd-run")) return;
        if (Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is not { Length: > 0 } runtime || !File.Exists(Path.Combine(runtime, "systemd", "private"))) return;
        var version = new SystemdVersion(SystemdRun("exit 1", "/usr/bin/systemd-run --version"));
        Assert.Equal(0, version.Get());

        var log = Path.Combine(_dir, "wynik.log");
        var program = Script("skrypt ${HOME}.sh", "printf '[%s]' \"$@\"");
        var argv = ScriptLaunch.Detached([program, "a${HOME}b", "$HOME", "$$"], ScriptLaunch.UnitName("wersja", Guid.NewGuid().ToString("N")[..8]), log, version.Get());
        var psi = new ProcessStartInfo(argv[0]) { UseShellExecute = false };
        foreach (var a in argv.Skip(1)) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        Assert.True(p.WaitForExit(20_000));
        Assert.Equal(0, p.ExitCode);
        Assert.Equal("[a${HOME}b][$HOME][$$]", File.ReadAllText(log));
    }

    [Theory]
    [InlineData(0, "running\n", true)]
    [InlineData(1, "degraded\n", true)]
    [InlineData(1, "starting\n", true)]
    [InlineData(1, "offline\n", false)]   // systemd zainstalowany, menedżer użytkownika nie działa: systemd-run by się nie udał
    [InlineData(1, "unknown\n", false)]
    [InlineData(1, "Failed to connect to bus: No medium found\n", false)]
    [InlineData(-1, "", false)]
    public void Programs_go_through_systemd_run_only_when_the_user_manager_runs(int code, string output, bool runs) =>
        Assert.Equal(runs, SystemdVersion.ManagerRuns(code, output));
}
