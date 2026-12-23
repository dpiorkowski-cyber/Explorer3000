namespace Explorer3000.Services;

/// <summary>
/// Wersja systemd, od której zależy ochrona „$” w poleceniach (<see cref="ScriptLaunch.Detached"/>). Pamiętana dopiero
/// po udanym odczycie: zero zapamiętane po chwilowym błędzie wyłączyłoby ochronę do końca działania programu.
/// </summary>
public sealed class SystemdVersion(string program = "systemd-run")
{
    public static SystemdVersion Current { get; } = new();

    int _known;

    /// <summary>Numer wersji albo 0 (nieznana) - wtedy następne pytanie czyta od nowa.</summary>
    public int Get()
    {
        // Tylko cały wynik: urwane „systemd 26” to nie wersja 26.
        if (_known == 0 && ProcessCapture.Run(program, ["--version"], TimeSpan.FromSeconds(3)) is { Succeeded: true } result)
            _known = ScriptLaunch.ParseSystemdVersion(result.Output);
        return _known;
    }

    /// <summary>
    /// Czy z odpowiedzi <c>systemctl --user is-system-running</c> wynika, że menedżer użytkownika działa. Kod 1 dają
    /// „degraded” i „starting” (działa), ale też „offline” i „unknown” (systemd jest zainstalowany, menedżera nie ma).
    /// </summary>
    public static bool ManagerRuns(int exitCode, string output) =>
        exitCode == 0 || (exitCode == 1 && output.Trim() is ("initializing" or "starting" or "degraded" or "maintenance" or "stopping"));
}
