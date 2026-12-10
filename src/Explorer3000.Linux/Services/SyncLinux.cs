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
/// Harmonogram na Linuksie: crontab użytkownika (codziennie, co tydzień) z wierszami oznaczonymi
/// <c># explorer3000-sync:&lt;id&gt;</c>, żeby program zmieniał tylko swoje wpisy, oraz plik w ~/.config/autostart
/// dla „przy logowaniu”. Uruchamia <c>explorer3000 --sync &lt;id&gt;</c>.
/// </summary>
public static class SyncScheduler
{
    const string Marker = "# explorer3000-sync:";

    static string AutostartDir
    {
        get
        {
            var xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            var config = string.IsNullOrEmpty(xdg) ? Path.Combine(KnownPaths.Profile, ".config") : xdg;
            return Path.Combine(config, "autostart");
        }
    }

    static string AutostartFile(SyncJob job) => Path.Combine(AutostartDir, $"explorer3000-sync-{job.Id}.desktop");

    public static void Apply(SyncJob job)
    {
        Remove(job);
        if (!job.IsScheduled) return;
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Nie znam ścieżki programu.");

        if (job.Schedules.Any(s => s.Kind == SyncScheduleKind.AtLogon))
        {
            Directory.CreateDirectory(AutostartDir);
            var exec = exe.Contains(' ') ? $"\"{exe}\"" : exe;
            File.WriteAllText(AutostartFile(job), $"""
                [Desktop Entry]
                Type=Application
                Name=Explorer3000: synchronizacja {job.Name.Replace('\n', ' ')}
                Exec={exec} {SyncRunner.Flag} {job.Id}
                Terminal=false
                NoDisplay=true
                X-GNOME-Autostart-enabled=true
                X-GNOME-Autostart-Delay=120

                """);
        }

        var timed = job.Schedules.Where(s => s.Kind != SyncScheduleKind.AtLogon).ToList();
        if (timed.Count == 0) return;
        if (Desktop.Which("crontab") == null)
            throw new InvalidOperationException("Brak programu crontab. Zainstaluj pakiet cron (np. sudo apt install cron).");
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
        if (Desktop.Which("crontab") == null) return;
        var lines = ReadCrontab();
        if (lines.RemoveAll(l => l.TrimEnd().EndsWith(Marker + job.Id, StringComparison.Ordinal)) > 0)
            WriteCrontab(lines);
    }

    static List<string> ReadCrontab()
    {
        var psi = new ProcessStartInfo("crontab") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        psi.ArgumentList.Add("-l");
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Nie udało się uruchomić crontab.");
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
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Nie udało się uruchomić crontab.");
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
            Console.Error.WriteLine($"Nie ma zadania synchronizacji {jobId}.");
            return 2;
        }
        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };
        var result = SyncRunner.RunUnattended(job, new LinuxSyncTrash(), cts.Token);
        if (result == null)
        {
            Console.Error.WriteLine("To zadanie już trwa.");
            return 0;
        }
        Console.WriteLine($"{job.Name}: {result.Summary()}");
        foreach (var e in result.Errors.Take(50)) Console.Error.WriteLine("  ! " + e);
        if (!result.Ok && Desktop.Which("notify-send") is { } notify)
            Desktop.Run(notify, new[] { "-a", "Explorer3000", "-i", "dialog-warning", $"Synchronizacja „{job.Name}”",
                $"Zakończona z błędami: {result.Summary()}. Szczegóły: panel ulubionych → Pokaż log." });
        return result.Ok ? 0 : 1;
    }
}
