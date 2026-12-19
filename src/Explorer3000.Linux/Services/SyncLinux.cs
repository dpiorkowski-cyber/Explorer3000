using System.Diagnostics;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Linux.Services;

/// <summary>Kosz freedesktop dla synchronizacji (ten sam, co przy zwykłym usuwaniu).</summary>
public sealed class LinuxSyncTrash : ISyncTrash
{
    public IReadOnlyDictionary<string, string> Recycle(IReadOnlyList<string> paths)
    {
        var errors = new Dictionary<string, string>();
        foreach (var p in paths)
        {
            try
            {
                if (PathUtil.Exists(p)) Trash.MoveToTrash(p);
            }
            catch (Exception ex)
            {
                errors[p] = ex.Message;
            }
        }
        return errors;
    }
}

/// <summary>
/// Harmonogram na Linuksie. Terminy z godziną i odstępy: timery systemd użytkownika
/// (<c>~/.config/systemd/user/explorer3000-sync-&lt;id&gt;-&lt;n&gt;.timer</c> + jedna usługa), z <c>Persistent=true</c>:
/// termin przegapiony, bo komputer był wyłączony, wykona się raz po starcie (jak „Uruchom jak najszybciej” w Windows),
/// a nie tyle razy, ile terminów minęło. Bez systemd użytkownika - crontab z wierszami oznaczonymi
/// <c># explorer3000-sync:&lt;id&gt;</c> (bez nadrabiania). „Przy logowaniu”: plik w ~/.config/autostart.
/// Uruchamia <c>explorer3000 --sync &lt;id&gt;</c>; blokada w <see cref="SyncRunner"/> nie dopuszcza dwóch naraz.
/// </summary>
public static class SyncScheduler
{
    const string Marker = "# explorer3000-sync:";

    static string ConfigHome
    {
        get
        {
            var xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            return string.IsNullOrEmpty(xdg) ? Path.Combine(KnownPaths.Profile, ".config") : xdg;
        }
    }

    static string UnitDir => Path.Combine(ConfigHome, "systemd", "user");
    static string UnitBase(SyncJob job) => $"explorer3000-sync-{job.Id}";

    static bool? _systemd;

    /// <summary>
    /// „Linger” systemd: menedżer usług użytkownika działa także bez zalogowania (od startu komputera), więc timery
    /// synchronizacji uruchamiają się po wylogowaniu. Null: nie da się sprawdzić (brak loginctl / systemd).
    /// </summary>
    public static bool? LingerEnabled()
    {
        if (!SystemdAvailable() || Desktop.Which("loginctl") == null) return null;
        var output = Desktop.Capture("loginctl", "show-user", Environment.UserName, "-p", "Linger");
        if (output == null) return null;
        return output.Trim().Equals("Linger=yes", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Włącza / wyłącza „linger” dla bieżącego użytkownika (polkit zwykle pozwala bez hasła dla siebie).</summary>
    public static void SetLinger(bool on)
    {
        var psi = new ProcessStartInfo("loginctl") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        psi.ArgumentList.Add(on ? "enable-linger" : "disable-linger");
        using var p = Process.Start(psi) ?? throw new InvalidOperationException(L.T("Nie udało się uruchomić loginctl."));
        p.StandardOutput.ReadToEnd();
        var err = p.StandardError.ReadToEnd();
        p.WaitForExit(60_000);
        if (p.ExitCode != 0) throw new InvalidOperationException("loginctl: " + (err.Trim().Length > 0 ? err.Trim() : $"kod {p.ExitCode}"));
        if (LingerEnabled() != on) throw new InvalidOperationException(L.T("System nie zmienił ustawienia (brak uprawnień?)."));
    }

    /// <summary>Działa systemd użytkownika (Mint, Ubuntu, Fedora…): <c>systemctl --user</c> odpowiada.</summary>
    public static bool SystemdAvailable()
    {
        if (_systemd is bool known) return known;
        bool ok = false;
        try
        {
            if (Desktop.Which("systemctl") != null)
            {
                var psi = new ProcessStartInfo("systemctl") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
                psi.ArgumentList.Add("--user");
                psi.ArgumentList.Add("show-environment");
                using var p = Process.Start(psi);
                if (p != null)
                {
                    p.StandardOutput.ReadToEnd();
                    p.StandardError.ReadToEnd();
                    ok = p.WaitForExit(10_000) && p.ExitCode == 0;
                }
            }
        }
        catch { }
        return (_systemd = ok).Value;
    }

    static void Systemctl(params string[] args)
    {
        var psi = new ProcessStartInfo("systemctl") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        psi.ArgumentList.Add("--user");
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException(L.T("Nie udało się uruchomić systemctl."));
        p.StandardOutput.ReadToEnd();
        var err = p.StandardError.ReadToEnd();
        p.WaitForExit(20_000);
        if (p.ExitCode != 0) throw new InvalidOperationException($"systemctl {string.Join(' ', args)}: {err.Trim()}");
    }

    /// <summary>Termin w składni OnCalendar. Odstępy z <see cref="SyncSchedule.IntervalChoices"/> dzielą dobę równo.</summary>
    public static string OnCalendar(SyncSchedule s)
    {
        var (h, m) = s.ParsedTime();
        switch (s.Kind)
        {
            case SyncScheduleKind.Interval:
                int every = s.ValidInterval();
                return every < 60 ? $"*-*-* *:00/{every}:00" : every == 60 ? "*-*-* *:00:00" : $"*-*-* 00/{every / 60}:00:00";
            case SyncScheduleKind.Weekly:
                return $"{s.Day.ToString()[..3]} *-*-* {h:00}:{m:00}:00";
            default:
                return $"*-*-* {h:00}:{m:00}:00";
        }
    }

    /// <summary>Ścieżka programu w ExecStart: w cudzysłowie, ze zdublowanym % (specyfikatory systemd).</summary>
    static string ExecQuote(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("%", "%%") + "\"";

    static void WriteUnits(SyncJob job, string exe, List<SyncSchedule> timed)
    {
        Directory.CreateDirectory(UnitDir);
        var name = job.Name.Replace('\n', ' ').Replace("%", "%%");
        var unit = UnitBase(job);
        // Opisy (Description=) w języku interfejsu - widać je w „systemctl --user list-timers”; nazwy plików są stałe.
        var description = L.T($"Explorer3000: synchronizacja {name}");
        File.WriteAllText(Path.Combine(UnitDir, unit + ".service"), $"""
            [Unit]
            Description={description}

            [Service]
            Type=oneshot
            ExecStart={ExecQuote(exe)} {SyncRunner.Flag} {job.Id}

            """);
        var timers = new List<string>();
        for (int i = 0; i < timed.Count; i++)
        {
            var timer = $"{unit}-{i + 1}.timer";
            File.WriteAllText(Path.Combine(UnitDir, timer), $"""
                [Unit]
                Description={description} ({timed[i].Describe()})

                [Timer]
                OnCalendar={OnCalendar(timed[i])}
                Persistent=true
                Unit={unit}.service

                [Install]
                WantedBy=timers.target

                """);
            timers.Add(timer);
        }
        Systemctl("daemon-reload");
        foreach (var t in timers) Systemctl("enable", "--now", t);
    }

    static bool RemoveUnits(SyncJob job)
    {
        var unit = UnitBase(job);
        if (!Directory.Exists(UnitDir)) return false;
        var files = Directory.EnumerateFiles(UnitDir, unit + "*").Where(f =>
        {
            var n = Path.GetFileName(f);
            return n == unit + ".service" || n.StartsWith(unit + "-", StringComparison.Ordinal) && n.EndsWith(".timer", StringComparison.Ordinal);
        }).ToList();
        if (files.Count == 0) return false;
        foreach (var f in files.Where(f => f.EndsWith(".timer", StringComparison.Ordinal)))
        {
            try { Systemctl("disable", "--now", Path.GetFileName(f)); } catch { }
        }
        foreach (var f in files)
        {
            try { File.Delete(f); } catch { }
        }
        try { Systemctl("daemon-reload"); } catch { }
        return true;
    }

    /// <summary>
    /// Usuwa timery systemd, wpisy crona i pliki autostartu programu, które nie pasują do configu: zadanie usunięte
    /// albo bez terminów (np. po przerwanym zapisie harmonogramu). Inaczej uruchamiałyby się dalej, a w oknie zadania
    /// nie byłoby ich widać ani jak usunąć.
    /// </summary>
    public static void CleanOrphans(IEnumerable<SyncJob> jobs)
    {
        var all = jobs.ToList();
        if (all.Count == 0) return; // config pusty (albo nie wczytał się) - lepiej niczego nie ruszać
        var scheduled = all.Where(j => j.IsScheduled).GroupBy(j => j.Id).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        bool Orphan(string id, Func<SyncJob, bool> stillWanted) => !scheduled.TryGetValue(id, out var j) || !stillWanted(j);
        bool timed(SyncJob j) => j.Schedules.Any(s => s.Kind != SyncScheduleKind.AtLogon);
        try
        {
            if (Directory.Exists(UnitDir))
            {
                foreach (var f in Directory.EnumerateFiles(UnitDir, "explorer3000-sync-*.service"))
                {
                    var id = Path.GetFileNameWithoutExtension(f)["explorer3000-sync-".Length..];
                    if (Orphan(id, timed)) RemoveUnits(new SyncJob { Id = id });
                }
            }
        }
        catch { }
        try
        {
            if (Directory.Exists(AutostartDir))
            {
                foreach (var f in Directory.EnumerateFiles(AutostartDir, "explorer3000-sync-*.desktop"))
                {
                    var id = Path.GetFileNameWithoutExtension(f)["explorer3000-sync-".Length..];
                    if (Orphan(id, j => j.Schedules.Any(s => s.Kind == SyncScheduleKind.AtLogon))) File.Delete(f);
                }
            }
        }
        catch { }
        try
        {
            if (Desktop.Which("crontab") == null) return;
            var lines = ReadCrontab();
            int removed = lines.RemoveAll(l =>
            {
                int at = l.LastIndexOf(Marker, StringComparison.Ordinal);
                return at >= 0 && Orphan(l[(at + Marker.Length)..].Trim(), timed);
            });
            if (removed > 0) WriteCrontab(lines);
        }
        catch { }
    }

    /// <summary>
    /// Zadania zapisane wcześniej w crontabie przenosi na timery systemd (raz, przy starcie programu), żeby też
    /// nadrabiały przegapione terminy. Bez systemd użytkownika nic nie robi.
    /// </summary>
    public static void MigrateFromCron(IEnumerable<SyncJob> jobs)
    {
        CleanOrphans(jobs);
        try
        {
            if (Desktop.Which("crontab") == null || !SystemdAvailable()) return;
            var lines = ReadCrontab();
            foreach (var job in jobs.Where(j => j.IsScheduled))
            {
                if (!lines.Any(l => l.TrimEnd().EndsWith(Marker + job.Id, StringComparison.Ordinal))) continue;
                try { Apply(job); } catch { }
            }
        }
        catch { }
    }

    static string AutostartDir => Path.Combine(ConfigHome, "autostart");

    static string AutostartFile(SyncJob job) => Path.Combine(AutostartDir, $"explorer3000-sync-{job.Id}.desktop");

    /// <summary>Program z pakietu (.deb, AUR, RPM) - stała ścieżka, aktualizacja pakietu jej nie zmienia.</summary>
    const string PackageExe = "/usr/bin/explorer3000";

    /// <summary>Zainstalowany pakiet i jego wersja (dpkg / pacman / rpm) albo (null, null).</summary>
    static (string? Exe, Version? Version) Installed()
    {
        if (!File.Exists(PackageExe)) return (null, null);
        string? text = null;
        if (Desktop.Which("dpkg-query") != null) text = Desktop.Capture("dpkg-query", "-W", "--showformat=${Version}", "explorer3000");
        if (string.IsNullOrWhiteSpace(text) && Desktop.Which("pacman") != null)
            text = Desktop.Capture("pacman", "-Q", "explorer3000") is { } q ? q.Replace("explorer3000", "").Trim() : null;
        // Brak pakietu rpm wypisuje na stdout „package explorer3000 is not installed” - wersja nie ma spacji.
        if (string.IsNullOrWhiteSpace(text) && Desktop.Which("rpm") != null)
            text = Desktop.Capture("rpm", "-q", "--qf", "%{VERSION}", "explorer3000") is { } r && !r.Contains(' ') ? r : null;
        // Plik jest, ale żaden menedżer pakietów go nie zna (np. własne dowiązanie) - nie traktujemy jak instalacji.
        return string.IsNullOrWhiteSpace(text) ? (null, null) : (PackageExe, SchedulerTarget.ParseVersion(text));
    }

    /// <summary>Plik, który uruchamiają zadania: pakiet, chyba że ten proces jest nowszy (<see cref="SchedulerTarget"/>).</summary>
    public static string TargetExe()
    {
        var current = Environment.ProcessPath ?? throw new InvalidOperationException(L.T("Nie znam ścieżki programu."));
        var (installed, installedVersion) = Installed();
        // Proces z pakietu (/opt/…, wywołany przez dowiązanie) - zostaje stała ścieżka /usr/bin.
        if (installed != null && LinuxUpdates.IsDebInstall) return installed;
        return SchedulerTarget.Choose(current, typeof(SyncScheduler).Assembly.GetName().Version, installed, installedVersion);
    }

    /// <summary>
    /// Przy starcie: timery, autostart i wpisy crona, które uruchamiają inny plik (wersja testowa, usunięty folder),
    /// zapisuje od nowa na <see cref="TargetExe"/>. Brakujących nie tworzy. Zwraca liczbę przepiętych zadań.
    /// </summary>
    public static int Retarget(IEnumerable<SyncJob> jobs)
    {
        int changed = 0;
        string target;
        try { target = TargetExe(); }
        catch { return 0; }
        List<string>? cron = null;
        try { if (Desktop.Which("crontab") != null) cron = ReadCrontab(); }
        catch { }
        foreach (var job in jobs.Where(j => j.IsScheduled))
        {
            try
            {
                // Każdy zapis zadania zawiera ścieżkę programu w tej samej postaci, co zapisałby Apply.
                var texts = new List<(string Text, string Expected)>();
                var service = Path.Combine(UnitDir, UnitBase(job) + ".service");
                if (File.Exists(service)) texts.Add((File.ReadAllText(service), $"ExecStart={ExecQuote(target)} "));
                if (File.Exists(AutostartFile(job)))
                    texts.Add((File.ReadAllText(AutostartFile(job)), $"Exec={(target.Contains(' ') ? $"\"{target}\"" : target)} "));
                if (cron != null)
                    foreach (var line in cron.Where(l => l.TrimEnd().EndsWith(Marker + job.Id, StringComparison.Ordinal)))
                        texts.Add((line, " " + ShellQuote(target) + " "));
                if (texts.Count == 0 || texts.All(t => t.Text.Contains(t.Expected, StringComparison.Ordinal))) continue;
                Apply(job);
                changed++;
            }
            catch { }
        }
        return changed;
    }

    public static void Apply(SyncJob job)
    {
        Remove(job);
        if (!job.IsScheduled) return;
        var exe = TargetExe();

        if (job.Schedules.Any(s => s.Kind == SyncScheduleKind.AtLogon))
        {
            Directory.CreateDirectory(AutostartDir);
            var exec = exe.Contains(' ') ? $"\"{exe}\"" : exe;
            var title = L.T($"Explorer3000: synchronizacja {job.Name.Replace('\n', ' ')}");
            // i18n: bez tłumaczenia (plik .desktop; tłumaczony jest tylko Name)
            File.WriteAllText(AutostartFile(job), $"""
                [Desktop Entry]
                Type=Application
                Name={title}
                Exec={exec} {SyncRunner.Flag} {job.Id}
                Terminal=false
                NoDisplay=true
                X-GNOME-Autostart-enabled=true
                X-GNOME-Autostart-Delay=120

                """);
        }

        var timed = job.Schedules.Where(s => s.Kind != SyncScheduleKind.AtLogon).ToList();
        if (timed.Count == 0) return;
        if (SystemdAvailable())
        {
            WriteUnits(job, exe, timed);
            return;
        }
        if (Desktop.Which("crontab") == null)
            throw new InvalidOperationException(L.T("Brak systemd użytkownika i programu crontab. Zainstaluj pakiet cron (np. sudo apt install cron)."));
        // Cron nie ma zmiennych sesji: magistrala D-Bus dla powiadomień i kosza na pulpicie.
        var uid = Desktop.Capture("id", "-u") ?? "1000";
        var command = $"DBUS_SESSION_BUS_ADDRESS=unix:path=/run/user/{uid}/bus {ShellQuote(exe)} {SyncRunner.Flag} {job.Id} >/dev/null 2>&1 {Marker}{job.Id}";
        var lines = ReadCrontab();
        foreach (var s in timed) lines.Add($"{CronTime(s)} {command}");
        WriteCrontab(lines);
    }

    /// <summary>Pięć pól crona dla terminu. Odstępy z <see cref="SyncSchedule.IntervalChoices"/> dzielą dobę równo.</summary>
    static string CronTime(SyncSchedule s)
    {
        var (h, m) = s.ParsedTime();
        if (s.Kind == SyncScheduleKind.Interval)
        {
            int every = s.ValidInterval();
            return every < 60 ? $"*/{every} * * * *" : every == 60 ? "0 * * * *" : $"0 */{every / 60} * * *";
        }
        var day = s.Kind == SyncScheduleKind.Weekly ? ((int)s.Day).ToString() : "*";
        return $"{m} {h} * * {day}";
    }

    public static void Remove(SyncJob job)
    {
        try { if (File.Exists(AutostartFile(job))) File.Delete(AutostartFile(job)); } catch { }
        RemoveUnits(job);
        if (Desktop.Which("crontab") == null) return;
        var lines = ReadCrontab();
        if (lines.RemoveAll(l => l.TrimEnd().EndsWith(Marker + job.Id, StringComparison.Ordinal)) > 0)
            WriteCrontab(lines);
    }

    static List<string> ReadCrontab()
    {
        var psi = new ProcessStartInfo("crontab") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        psi.ArgumentList.Add("-l");
        using var p = Process.Start(psi) ?? throw new InvalidOperationException(L.T("Nie udało się uruchomić crontab."));
        var output = p.StandardOutput.ReadToEnd();
        p.StandardError.ReadToEnd();
        p.WaitForExit(10_000);
        // Kod 1 i pusty wynik: użytkownik nie ma jeszcze crontaba.
        return output.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToList();
    }

    static void WriteCrontab(List<string> lines)
    {
        if (lines.Count == 0)
        {
            Desktop.Capture("crontab", "-r"); // nic nie zostało - bez pustego crontaba
            return;
        }
        var psi = new ProcessStartInfo("crontab") { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardError = true };
        psi.ArgumentList.Add("-");
        using var p = Process.Start(psi) ?? throw new InvalidOperationException(L.T("Nie udało się uruchomić crontab."));
        p.StandardInput.Write(string.Join("\n", lines) + "\n");
        p.StandardInput.Close();
        var err = p.StandardError.ReadToEnd();
        p.WaitForExit(10_000);
        if (p.ExitCode != 0) throw new InvalidOperationException("crontab: " + err.Trim());
    }

    static string ShellQuote(string s) => "'" + s.Replace("'", "'\\''") + "'";
}

/// <summary>Uruchomienie z harmonogramu: bez okna, błąd kończy się powiadomieniem (notify-send).</summary>
public static class SyncHeadless
{
    public static int Run(string jobId)
    {
        var cfg = ConfigService.Load();
        var job = cfg.SyncJobs.FirstOrDefault(j => j.Id.Equals(jobId, StringComparison.OrdinalIgnoreCase));
        if (job == null)
        {
            Console.Error.WriteLine(L.T($"Nie ma zadania synchronizacji {jobId}."));
            return 2;
        }
        if (SyncRemoteUnattended.Needs(job)) SyncRemoteUnattended.Install(cfg, new SecretToolStore());
        SyncBackups.Secrets = new SecretToolStore();
        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };
        var result = SyncRunner.RunUnattended(job, new LinuxSyncTrash(), cts.Token);
        if (result == null)
        {
            Console.Error.WriteLine(L.T("To zadanie już trwa."));
            return 0;
        }
        // Wpis w dzienniku systemu (4.12): uruchomione z timera systemd wyjście trafia do journalctl --user; przedrostek
        // <N> ustawia priorytet (3 błąd, 4 ostrzeżenie, 6 informacja) - tylko pod systemd (w cronie byłby w poczcie).
        bool journal = Environment.GetEnvironmentVariable("INVOCATION_ID") != null;
        string P(int level) => journal ? $"<{level}>" : "";
        var word = SyncReport.StatusWord(result);
        var level = word == "OK" ? 6 : word == SyncReport.Held ? 4 : 3;
        Console.WriteLine($"{P(level)}{job.Name}: {SyncReport.StatusLabel(word)} - {result.Summary()}");
        foreach (var e in result.Errors.Take(50)) Console.Error.WriteLine($"{P(level == 4 ? 4 : 3)}  ! " + e);
        if (result.SafetyBlocks > 0 && !result.Cancelled)
            DesktopNotify.Send(L.T($"Synchronizacja „{job.Name}”: wstrzymano (zabezpieczenie)"),
                L.T($"{result.SafetyMessages[0]} Nic nie zostało zapisane w tej parze. Szczegóły: panel ulubionych → Pokaż log."), "dialog-warning");
        else if (!result.Ok)
            DesktopNotify.Send(L.T($"Synchronizacja „{job.Name}”"),
                L.T($"Zakończona z błędami: {result.Summary()}. Szczegóły: panel ulubionych → Pokaż log."), "dialog-warning");
        return result.Ok ? 0 : 1;
    }
}
