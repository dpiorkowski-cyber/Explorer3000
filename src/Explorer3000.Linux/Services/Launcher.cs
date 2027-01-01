using System.Diagnostics;
using Explorer3000.Services;

namespace Explorer3000.Linux.Services;

/// <summary>Wynik startu programu: null = działa albo skończył bez błędu; inaczej opis błędu do pokazania.</summary>
public sealed record LaunchResult(bool Started, string? Error, string? Hint);

/// <summary>
/// Uruchamianie programów i AppImage z listy plików jako procesów niezależnych od Explorer3000 (jak Dolphin):
/// przez <c>systemd-run --user</c> (osobna jednostka, wyjście w dzienniku <c>journalctl --user</c>, zamknięcie
/// programu niczego nie zabija), a bez systemd przez <c>setsid</c> z wyjściem do /dev/null. Argumenty zawsze przez
/// ArgumentList - bez powłoki.
/// </summary>
public static class Launcher
{
    // Zmienne sesji graficznej przekazywane do jednostki (menedżer usług użytkownika może ich nie mieć).
    static readonly string[] SessionVars =
    [
        "DISPLAY", "WAYLAND_DISPLAY", "XAUTHORITY", "XDG_CURRENT_DESKTOP", "XDG_SESSION_TYPE", "XDG_SESSION_DESKTOP",
        "DBUS_SESSION_BUS_ADDRESS", "LANG", "LANGUAGE", "LC_ALL", "PATH", "QT_QPA_PLATFORMTHEME", "XCURSOR_THEME", "XCURSOR_SIZE",
    ];

    /// <summary>
    /// Uruchamia program i czeka chwilę (ok. 2,5 s), czy od razu nie padł. Nie czeka na koniec programu.
    /// </summary>
    public static async Task<LaunchResult> StartAsync(string program, IReadOnlyList<string> args, string? workingDirectory)
    {
        var dir = workingDirectory != null && Directory.Exists(workingDirectory) ? workingDirectory : Path.GetDirectoryName(program);
        if (Desktop.Which("systemd-run") != null && await SystemdAvailableAsync().ConfigureAwait(false))
        {
            int version = await Task.Run(SystemdVersion.Current.Get).ConfigureAwait(false);
            if (ScriptLaunch.FitsUnit([program, .. args], version))
                return await StartUnitAsync(program, args, dir, version).ConfigureAwait(false);
        }
        return StartSetsid(program, args, dir);
    }

    static async Task<bool> SystemdAvailableAsync()
    {
        var (code, output) = await RunAsync("systemctl", ["--user", "is-system-running"], 3000).ConfigureAwait(false);
        return SystemdVersion.ManagerRuns(code, output);
    }

    static async Task<LaunchResult> StartUnitAsync(string program, IReadOnlyList<string> args, string? dir, int systemdVersion)
    {
        var unit = $"app-explorer3000-{Guid.NewGuid():N}"[..34] + ".service";
        var a = new List<string> { "--user", "--quiet", "--unit=" + unit, "-p", "Type=exec" };
        // systemd rozwija $ZMIENNE / ${ZMIENNE} w poleceniu: plik „${X}.md” dostałby pustą nazwę. Od systemd 254 da się
        // to wyłączyć; starsze wersje tej opcji nie znają.
        if (systemdVersion >= 254) a.Add("--expand-environment=no");
        if (dir != null) a.Add("--working-directory=" + dir);
        foreach (var v in SessionVars)
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(v))) a.Add("--setenv=" + v);
        a.Add("--");
        a.Add(program);
        a.AddRange(args);
        var (code, output) = await RunAsync("systemd-run", a, 10000).ConfigureAwait(false);
        if (code != 0)
            return new LaunchResult(false, output.Trim().Length > 0 ? output.Trim() : L.T($"Program systemd-run zgłosił błąd i nie podał przyczyny (kod {code}). Spróbuj jeszcze raz."), null);

        // Program wystartował; sprawdzamy, czy nie padł od razu (np. AppImage bez libfuse2).
        await Task.Delay(2500).ConfigureAwait(false);
        var (_, show) = await RunAsync("systemctl", ["--user", "show", unit, "-p", "ActiveState", "-p", "Result", "-p", "ExecMainStatus"], 5000).ConfigureAwait(false);
        var props = show.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split('=', 2)).Where(p => p.Length == 2)
            .ToDictionary(p => p[0], p => p[1].Trim());
        if (props.GetValueOrDefault("ActiveState") != "failed") return new LaunchResult(true, null, null);

        var (_, log) = await RunAsync("journalctl", ["--user", "_SYSTEMD_USER_UNIT=" + unit, "-n", "15", "-o", "cat", "--no-pager"], 5000).ConfigureAwait(false);
        await RunAsync("systemctl", ["--user", "reset-failed", unit], 3000).ConfigureAwait(false);
        var status = props.GetValueOrDefault("ExecMainStatus") ?? "?";
        return new LaunchResult(true, L.T($"Program zakończył się od razu z kodem {status}.") + (log.Trim().Length > 0 ? "\n\n" + log.Trim() : ""),
            Executables.AppImageHint(log));
    }

    static LaunchResult StartSetsid(string program, IReadOnlyList<string> args, string? dir)
    {
        try
        {
            bool setsid = Desktop.Which("setsid") != null;
            var psi = new ProcessStartInfo(setsid ? "setsid" : program)
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = false,
                RedirectStandardError = false,
            };
            if (setsid)
            {
                psi.ArgumentList.Add("-f");
                psi.ArgumentList.Add(program);
            }
            foreach (var x in args) psi.ArgumentList.Add(x);
            if (dir != null) psi.WorkingDirectory = dir;
            using var p = Process.Start(psi);
            p?.StandardInput.Close();
            return new LaunchResult(p != null, p == null ? L.T("Nie udało się uruchomić programu.") : null, null);
        }
        catch (Exception ex)
        {
            return new LaunchResult(false, ex.Message, null);
        }
    }

    static async Task<(int Code, string Output)> RunAsync(string program, IEnumerable<string> args, int timeoutMs)
    {
        try
        {
            var psi = new ProcessStartInfo(program)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            p.StandardInput.Close();
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            using var cts = new CancellationTokenSource(timeoutMs);
            try { await p.WaitForExitAsync(cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                try { p.Kill(); } catch { }
                return (-1, "");
            }
            return (p.ExitCode, await stdout.ConfigureAwait(false) + await stderr.ConfigureAwait(false));
        }
        catch
        {
            return (-1, "");
        }
    }
}
