using System.Diagnostics;
using Explorer3000.Services.Sync;

namespace Explorer3000.Linux.Services;

/// <summary>
/// Kopie zapasowe ustawione w systemie poza programem (D31): timery systemd (systemowe i użytkownika), których nazwa
/// wygląda na kopię. Tylko podgląd: stan, ostatni przebieg, dziennik; „Uruchom teraz” tylko dla timerów użytkownika.
/// Nigdy sudo ani pkexec - dla usług systemowych program pokazuje polecenie do terminala.
/// </summary>
public static class SystemBackups
{
    static List<SystemTimer> _current = new();
    static DateTime _lastScan = DateTime.MinValue;
    static bool _scanning;

    /// <summary>Ostatnio odczytana lista (pusta przed pierwszym odczytem albo bez systemd).</summary>
    public static IReadOnlyList<SystemTimer> Current => _current;

    /// <summary>Lista się zmieniła (wołane na wątku UI).</summary>
    public static event Action? Changed;

    /// <summary>Podpis listy - panel przebudowuje wiersze tylko przy zmianie.</summary>
    public static string Signature => string.Join("\n", _current.Select(t =>
        $"{t.Key}|{t.NextRun?.Ticks}|{t.LastRun?.Ticks}|{t.StatusKey}|{t.Result}|{t.ExitStatus}|{t.Description}"));

    /// <summary>Odczyt w tle, o ile poprzedni jest starszy niż <paramref name="maxAge"/> (domyślnie 20 s).</summary>
    public static void Refresh(TimeSpan? maxAge = null)
    {
        if (_scanning || DateTime.UtcNow - _lastScan < (maxAge ?? TimeSpan.FromSeconds(20))) return;
        if (!OperatingSystem.IsLinux() || Desktop.Which("systemctl") == null) return;
        _scanning = true;
        Task.Run(Scan).ContinueWith(t =>
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                _scanning = false;
                _lastScan = DateTime.UtcNow;
                if (t.IsFaulted) return;
                var old = Signature;
                _current = t.Result;
                if (Signature != old) Changed?.Invoke();
            });
        });
    }

    /// <summary>Wszystkie pasujące timery: najpierw systemowe, potem użytkownika, alfabetycznie.</summary>
    static List<SystemTimer> Scan()
    {
        var all = new List<SystemTimer>();
        foreach (var user in new[] { false, true })
        {
            var timers = List(user).Where(t => SystemTimers.LooksLikeBackup(t.Unit, t.Service)).ToList();
            if (timers.Count == 0) continue;
            var args = new List<string>();
            if (user) args.Add("--user");
            args.Add("show");
            args.AddRange(timers.Select(t => t.Service));
            args.AddRange(timers.Select(t => t.Unit));
            foreach (var p in SystemTimers.ShowProperties)
            {
                args.Add("-p");
                args.Add(p);
            }
            var (code, output, _) = Run("systemctl", args, 10000);
            if (code == 0) SystemTimers.ApplyShow(timers, SystemTimers.ParseShow(output));
            all.AddRange(timers.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase));
        }
        return all;
    }

    static List<SystemTimer> List(bool user)
    {
        var args = new List<string>();
        if (user) args.Add("--user");
        args.AddRange(new[] { "list-timers", "--all", "--no-pager", "--output=json" });
        var (code, output, _) = Run("systemctl", args, 10000);
        if (code == 0 && SystemTimers.ParseListJson(output, user) is { } json) return json;
        // Starszy systemd (bez --output=json): zwykły tekst.
        args.Remove("--output=json");
        (code, output, _) = Run("systemctl", args, 10000);
        return code == 0 ? SystemTimers.ParseListText(output, user) : new List<SystemTimer>();
    }

    /// <summary>
    /// Dziennik usługi (ostatnie 200 wierszy). Dziennik systemowy bez grupy <c>systemd-journal</c> / <c>adm</c>
    /// bywa pusty albo niedostępny - wtedy razem z tekstem błędu journalctl.
    /// </summary>
    public static async Task<string> Journal(SystemTimer t)
    {
        var (code, output, error) = await Task.Run(() => Run("journalctl", SystemTimers.JournalArgs(t), 15000));
        var text = output.TrimEnd();
        if (error.Trim().Length > 0) text = (text.Length > 0 ? text + "\n\n" : "") + error.Trim();
        if (code != 0 && text.Length == 0) text = L.T($"journalctl zakończył się kodem {code}.");
        if (!t.User && (error.Contains("permission", StringComparison.OrdinalIgnoreCase) || error.Contains("not seeing messages", StringComparison.OrdinalIgnoreCase)))
            text += "\n\n" + L.T("Dziennik systemowy wymaga przynależności do grupy systemd-journal (albo adm). Możesz też wpisać w terminalu:") + "\n" +
                    "sudo journalctl " + string.Join(" ", SystemTimers.JournalArgs(t));
        return text.Length == 0 ? L.T("Brak wpisów w dzienniku.") : text;
    }

    /// <summary>Uruchamia usługę timera użytkownika (<c>systemctl --user start</c>, bez czekania na koniec). Null = OK, inaczej błąd.</summary>
    public static async Task<string?> StartUser(SystemTimer t)
    {
        if (!t.User) throw new InvalidOperationException("system unit");
        var (code, _, error) = await Task.Run(() => Run("systemctl", new[] { "--user", "start", "--no-block", t.Service }, 15000));
        _lastScan = DateTime.MinValue; // stan „trwa” przy następnym odświeżeniu
        return code == 0 ? null : (error.Trim().Length > 0 ? error.Trim() : L.T($"systemctl zakończył się kodem {code}."));
    }

    static (int Code, string Output, string Error) Run(string exe, IEnumerable<string> args, int timeoutMs)
    {
        try
        {
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            psi.Environment["SYSTEMD_PAGER"] = "";
            psi.Environment["SYSTEMD_COLORS"] = "0";
            psi.Environment["LC_ALL"] = "C.UTF-8"; // nagłówki i daty jak w parserze
            using var p = Process.Start(psi);
            if (p == null) return (-1, "", "");
            p.StandardInput.Close();
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs))
            {
                try { p.Kill(true); } catch { }
                return (-1, "", L.T("Polecenie nie odpowiedziało na czas."));
            }
            return (p.ExitCode, outTask.Result, errTask.Result);
        }
        catch (Exception ex)
        {
            return (-1, "", ex.Message);
        }
    }
}
