using System.Globalization;
using System.Text.Json;

namespace Explorer3000.Services.Sync;

/// <summary>
/// Timer systemd ustawiony poza programem, który wygląda na kopię zapasową (D31: np. <c>etc-backup</c>, <c>rclone-*</c>).
/// Tylko do podglądu - program go nie zmienia, nie wyłącza i nie przejmuje.
/// </summary>
public sealed class SystemTimer
{
    /// <summary>Nazwa timera, np. <c>etc-backup.timer</c>.</summary>
    public string Unit { get; init; } = "";

    /// <summary>Usługa uruchamiana przez timer, np. <c>etc-backup.service</c>.</summary>
    public string Service { get; init; } = "";

    /// <summary>Timer użytkownika (<c>systemctl --user</c>); inaczej systemowy.</summary>
    public bool User { get; init; }

    public DateTime? NextRun { get; init; }
    public DateTime? LastRun { get; init; }

    // Z „systemctl show” usługi (uzupełniane po odczycie listy).
    public string Description { get; set; } = "";
    public string Result { get; set; } = "";
    public int? ExitStatus { get; set; }
    public string ActiveState { get; set; } = "";
    public DateTime? ExitTime { get; set; }

    /// <summary>Nazwa do pokazania: bez <c>.timer</c>.</summary>
    public string Name => Unit.EndsWith(".timer", StringComparison.Ordinal) ? Unit[..^6] : Unit;

    /// <summary>Klucz w kolejkach i odświeżaniu: ta sama nazwa może być systemowa i użytkownika.</summary>
    public string Key => (User ? "user:" : "system:") + Unit;

    /// <summary>„OK” / „ERR” / „RUN” (trwa) albo null - jeszcze nie działała albo stan nieznany.</summary>
    public string? StatusKey
    {
        get
        {
            if (ActiveState is "activating" or "active" or "reloading" or "deactivating") return "RUN";
            if (ActiveState == "failed" || (Result.Length > 0 && Result != "success")) return "ERR";
            if (ExitStatus is { } s && s != 0) return "ERR";
            if (ExitTime == null && LastRun == null) return null;
            return Result == "success" ? "OK" : null;
        }
    }

    /// <summary>Nazwa dla człowieka: opis nadany w systemie, a gdy go nie ma, nazwa harmonogramu.</summary>
    public string Title => Description.Length > 0 && Description != Service && Description != Unit ? Description : Name;

    /// <summary>Kiedy ruszyła ostatnio, także uruchomiona ręcznie, bez harmonogramu.</summary>
    public DateTime? LastAt => LastRun is { } l && ExitTime is { } x ? (l > x ? l : x) : LastRun ?? ExitTime;

    /// <summary>Wynik ostatniego przebiegu jednym słowem.</summary>
    public string StatusText => StatusKey switch
    {
        "RUN" => L.T("trwa teraz"),
        "OK" => L.T("udana"),
        "ERR" => L.T("nieudana"),
        _ => LastAt == null ? L.T("jeszcze nie ruszyła") : L.T("wynik nieznany"),
    };

    /// <summary>Co z tego wyniku wynika: gdzie szukać przyczyny albo na co poczekać.</summary>
    public string StatusHelp => StatusKey switch
    {
        "RUN" => L.T("Wynik pojawi się tutaj, gdy kopia się skończy."),
        "OK" => ExitTime is { } x ? L.T($"Skończyła się o {x:HH:mm:ss}.") : "",
        "ERR" => (ExitStatus is { } s and not 0 ? L.T($"Program od kopii zgłosił błąd numer {s}.") : Result.Length > 0 && Result != "success" ? L.T($"System podał powód: {Result}.") : L.T("System nie podał powodu."))
            + " " + L.T("Przyczynę zwykle widać w ostatnich wierszach dziennika."),
        _ => LastAt == null ? L.T("Ruszy sama o wyznaczonej porze.") : L.T("System nie podał, jak się skończyła. Sprawdź ostatnie wiersze dziennika."),
    };
}

/// <summary>
/// Odczyt timerów systemd (testowalny, bez wywoływania procesów): <c>systemctl list-timers --all --output=json</c>
/// (systemd 250+), zapasowo zwykły tekst tego polecenia, oraz <c>systemctl show</c> usług.
/// </summary>
public static class SystemTimers
{
    /// <summary>Słowa w nazwie timera albo usługi, po których rozpoznajemy kopię zapasową.</summary>
    public static readonly string[] Keywords = { "backup", "kopia", "rclone", "restic", "borg", "snapper", "timeshift", "btrbk", "rsync" };

    /// <summary>Własne timery programu (harmonogram zadań synchronizacji) - są już w panelu jako zadania.</summary>
    public const string OwnPrefix = "explorer3000-sync-";

    /// <summary>Właściwości <c>systemctl show</c> potrzebne do wiersza.</summary>
    public static readonly string[] ShowProperties = { "Id", "Description", "Result", "ExecMainStatus", "ActiveState", "ExecMainExitTimestamp" };

    public static bool LooksLikeBackup(string unit, string? service = null)
    {
        if (unit.StartsWith(OwnPrefix, StringComparison.OrdinalIgnoreCase)) return false;
        if (service != null && service.StartsWith(OwnPrefix, StringComparison.OrdinalIgnoreCase)) return false;
        bool Has(string? s) => s != null && Keywords.Any(k => s.Contains(k, StringComparison.OrdinalIgnoreCase));
        return Has(unit) || Has(service);
    }

    /// <summary>
    /// JSON z <c>list-timers --output=json</c>: tablica obiektów <c>{"next":µs,"last":µs,"unit":…,"activates":…}</c>,
    /// czasy w mikrosekundach od 1970 (UTC); 0 albo null = brak. Null, gdy to nie jest taki JSON.
    /// </summary>
    public static List<SystemTimer>? ParseListJson(string json, bool user)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;
            var list = new List<SystemTimer>();
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.Object) continue;
                var unit = Str(e, "unit");
                if (string.IsNullOrEmpty(unit)) continue;
                var service = Str(e, "activates");
                list.Add(new SystemTimer
                {
                    Unit = unit,
                    Service = string.IsNullOrEmpty(service) ? DefaultService(unit) : service,
                    User = user,
                    NextRun = Micro(e, "next"),
                    LastRun = Micro(e, "last"),
                });
            }
            return list;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    static DateTime? Micro(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.Number || !v.TryGetInt64(out var us) || us <= 0) return null;
        // Bardzo duże wartości to „nigdy” (USEC_INFINITY) - poza zakresem dat.
        if (us >= 253402300799L * 1_000_000) return null;
        return DateTimeOffset.FromUnixTimeMilliseconds(us / 1000).LocalDateTime;
    }

    static string DefaultService(string timer) =>
        timer.EndsWith(".timer", StringComparison.Ordinal) ? timer[..^6] + ".service" : timer + ".service";

    /// <summary>
    /// Zwykły tekst <c>list-timers --all</c> (starszy systemd bez <c>--output=json</c>): kolumny NEXT, LEFT, LAST,
    /// PASSED, UNIT, ACTIVATES wyrównane do nagłówka. Daty w czasie lokalnym („Sat 2026-12-19 10:33:29 CET”),
    /// brak terminu to „n/a” albo „-”.
    /// </summary>
    public static List<SystemTimer> ParseListText(string text, bool user)
    {
        var list = new List<SystemTimer>();
        var lines = text.Replace("\r", "").Split('\n');
        int h = Array.FindIndex(lines, l => l.TrimStart().StartsWith("NEXT", StringComparison.Ordinal) && l.Contains("ACTIVATES", StringComparison.Ordinal));
        if (h < 0) return list;
        var head = lines[h];
        int cNext = head.IndexOf("NEXT", StringComparison.Ordinal), cLeft = head.IndexOf("LEFT", StringComparison.Ordinal),
            cLast = head.IndexOf("LAST", StringComparison.Ordinal), cPassed = head.IndexOf("PASSED", StringComparison.Ordinal),
            cUnit = head.IndexOf("UNIT", StringComparison.Ordinal), cAct = head.IndexOf("ACTIVATES", StringComparison.Ordinal);
        if (new[] { cNext, cLeft, cLast, cPassed, cUnit, cAct }.Any(c => c < 0)) return list;
        string Cut(string l, int from, int to) => from >= l.Length ? "" : l[from..Math.Min(to, l.Length)].Trim();
        for (int i = h + 1; i < lines.Length; i++)
        {
            var l = lines[i];
            if (l.Trim().Length == 0) break; // pusty wiersz, potem „N timers listed.”
            var unit = Cut(l, cUnit, cAct);
            if (unit.Length == 0) continue;
            var service = Cut(l, cAct, int.MaxValue);
            list.Add(new SystemTimer
            {
                Unit = unit,
                Service = service.Length == 0 || service == "-" ? DefaultService(unit) : service,
                User = user,
                NextRun = ParseTimestamp(Cut(l, cNext, cLeft)),
                LastRun = ParseTimestamp(Cut(l, cLast, cPassed)),
            });
        }
        return list;
    }

    /// <summary>
    /// Data z systemctl: „Sat 2026-12-19 09:33:29 CET” (czas lokalny; dzień tygodnia i strefa pomijane - ten sam
    /// komputer), „@1797669209” (<c>--timestamp=unix</c>); puste, „n/a”, „-” = brak.
    /// </summary>
    public static DateTime? ParseTimestamp(string? s)
    {
        s = s?.Trim();
        if (string.IsNullOrEmpty(s) || s is "n/a" or "-") return null;
        if (s[0] == '@' && long.TryParse(s[1..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var unix))
            return DateTimeOffset.FromUnixTimeSeconds(unix).LocalDateTime;
        var parts = s.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i + 1 < parts.Length; i++)
        {
            if (DateTime.TryParseExact(parts[i] + " " + parts[i + 1], "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var d))
                return d;
        }
        return null;
    }

    /// <summary>
    /// <c>systemctl show a.service b.service -p …</c>: bloki „Klucz=wartość” rozdzielone pustym wierszem; klucz
    /// słownika to <c>Id</c> jednostki.
    /// </summary>
    public static Dictionary<string, Dictionary<string, string>> ParseShow(string text)
    {
        var result = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        var block = new Dictionary<string, string>(StringComparer.Ordinal);
        void Flush()
        {
            if (block.TryGetValue("Id", out var id) && id.Length > 0) result[id] = block;
            block = new Dictionary<string, string>(StringComparer.Ordinal);
        }
        foreach (var raw in text.Replace("\r", "").Split('\n'))
        {
            if (raw.Trim().Length == 0)
            {
                Flush();
                continue;
            }
            int eq = raw.IndexOf('=');
            if (eq <= 0) continue;
            block[raw[..eq]] = raw[(eq + 1)..];
        }
        Flush();
        return result;
    }

    /// <summary>Uzupełnia timery stanem ich usług (opis: usługi, a bez niego - timera).</summary>
    public static void ApplyShow(IEnumerable<SystemTimer> timers, Dictionary<string, Dictionary<string, string>> show)
    {
        foreach (var t in timers)
        {
            if (show.TryGetValue(t.Service, out var s))
            {
                t.Description = s.GetValueOrDefault("Description") ?? "";
                t.Result = s.GetValueOrDefault("Result") ?? "";
                t.ActiveState = s.GetValueOrDefault("ActiveState") ?? "";
                t.ExitStatus = int.TryParse(s.GetValueOrDefault("ExecMainStatus"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var code) ? code : null;
                t.ExitTime = ParseTimestamp(s.GetValueOrDefault("ExecMainExitTimestamp"));
            }
            if (t.Description.Length == 0 && show.TryGetValue(t.Unit, out var timer))
                t.Description = timer.GetValueOrDefault("Description") ?? "";
        }
    }

    /// <summary>Polecenie do wpisania w terminalu (systemowa usługa wymaga uprawnień administratora - program ich nie używa).</summary>
    public static string StartCommand(SystemTimer t)
    {
        // Nazwy z „\x2d” (ścieżki w nazwie usługi) powłoka by przerobiła - wtedy w apostrofach.
        var unit = t.Service.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or '@' or ':') ? t.Service : SshCommand.ShellQuote(t.Service);
        return t.User ? $"systemctl --user start {unit}" : $"sudo systemctl start {unit}";
    }

    /// <summary>Argumenty journalctl dla dziennika usługi (ostatnie 200 wierszy).</summary>
    public static string[] JournalArgs(SystemTimer t) => t.User
        ? new[] { "--user", "-u", t.Service, "-n", "200", "-o", "short-iso", "--no-pager" }
        : new[] { "-u", t.Service, "-n", "200", "-o", "short-iso", "--no-pager" };

    /// <summary>
    /// Dziennik do pokazania. Gdy brakuje uprawnień do dziennika systemowego, zamiast angielskiej uwagi journalctl
    /// („Hint: You are currently not seeing messages…”) jest wyjaśnienie z gotowym poleceniem.
    /// </summary>
    public static string JournalText(SystemTimer t, int code, string output, string error)
    {
        bool hint = error.Contains("not seeing messages", StringComparison.OrdinalIgnoreCase);
        bool denied = !t.User && (hint || error.Contains("permission", StringComparison.OrdinalIgnoreCase));
        var parts = new List<string>();
        if (output.Trim().Length > 0) parts.Add(output.TrimEnd());
        if (denied)
            parts.Add(L.T("Dziennik systemowy czytają tylko konta z grupy systemd-journal albo adm, a Twoje do nich nie należy. Możesz go zobaczyć jako administrator, wpisując w terminalu:") + "\n" +
                      "sudo journalctl " + string.Join(" ", JournalArgs(t)));
        else if (!hint && error.Trim().Length > 0) parts.Add(SystemMessages.Explain(error.Trim()));
        if (parts.Count > 0) return string.Join("\n\n", parts);
        return code != 0 ? L.T($"Nie udało się odczytać dziennika (journalctl, kod {code}). Kliknij „Odśwież”.") : L.T("Brak wpisów w dzienniku.");
    }
}
