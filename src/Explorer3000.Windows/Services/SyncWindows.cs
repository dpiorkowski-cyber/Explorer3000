using System.IO;
using System.Security;
using System.Text;
using Explorer3000.Models;
using Explorer3000.Services.Sync;
using Forms = System.Windows.Forms;
using Icon = System.Drawing.Icon;
using SystemIcons = System.Drawing.SystemIcons;

namespace Explorer3000.Services;

/// <summary>Kosz Windows dla synchronizacji: partiami przez SHFileOperation, bez okien dialogowych.</summary>
public sealed class WindowsSyncTrash : ISyncTrash
{
    public IReadOnlyDictionary<string, string> Recycle(IReadOnlyList<string> paths)
    {
        var errors = new Dictionary<string, string>();
        var existing = paths.Where(PathUtil.Exists).ToList();
        if (existing.Count == 0) return errors;

        // Bez FOF_WANTNUKEWARNING: z harmonogramu nikt nie odpowie na pytanie. Dysk bez Kosza usuwa trwale.
        var op = new NativeMethods.SHFILEOPSTRUCT
        {
            wFunc = NativeMethods.FO_DELETE,
            pFrom = string.Join("\0", existing) + "\0\0",
            fFlags = (ushort)(NativeMethods.FOF_ALLOWUNDO | NativeMethods.FOF_NOCONFIRMATION | NativeMethods.FOF_SILENT | NativeMethods.FOF_NOERRORUI),
        };
        int rc = NativeMethods.SHFileOperation(ref op);
        foreach (var p in existing)
            if (PathUtil.Exists(p)) errors[p] = rc != 0 ? L.T($"kod błędu 0x{rc:X}") : L.T("plik jest używany albo brak uprawnień");
        return errors;
    }
}

/// <summary>
/// Zadania synchronizacji w Harmonogramie zadań Windows, w folderze \Explorer3000\, na koncie użytkownika
/// (bez administratora). Uruchamiają <c>Explorer3000.exe --sync &lt;id&gt;</c>. Przegapione uruchomienie
/// (komputer wyłączony) nadrabiają po włączeniu.
/// </summary>
public static class SyncScheduler
{
    const string Folder = @"\Explorer3000\";

    static string TaskName(SyncJob job)
    {
        var safe = new string(job.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c is '\\' or '/' ? '_' : c).ToArray()).Trim();
        if (safe.Length == 0) safe = "zadanie"; // i18n: bez tłumaczenia (nazwa wpisu w Harmonogramie zadań)
        return $"Synchronizacja {safe} ({job.Id})"; // i18n: bez tłumaczenia (nazwa wpisu; Remove/Exists szukają po „(id)”)
    }

    /// <summary>Ustawia wpis zgodnie z <see cref="SyncJob.Schedules"/> - jeden wpis z wyzwalaczem na każdy termin (pusta lista = usuwa).</summary>
    public static void Apply(SyncJob job)
    {
        Remove(job);
        if (!job.IsScheduled) return;

        var exe = Environment.ProcessPath ?? throw new InvalidOperationException(L.T("Nie znam ścieżki programu."));
        var user = $"{Environment.UserDomainName}\\{Environment.UserName}";
        string Trigger(SyncSchedule s)
        {
            var (h, m) = s.ParsedTime();
            var start = DateTime.Today.AddHours(h).AddMinutes(m).ToString("yyyy-MM-dd'T'HH:mm:ss");
            return s.Kind switch
            {
                SyncScheduleKind.Daily =>
                    $"<CalendarTrigger><StartBoundary>{start}</StartBoundary><ScheduleByDay><DaysInterval>1</DaysInterval></ScheduleByDay></CalendarTrigger>",
                SyncScheduleKind.Weekly =>
                    $"<CalendarTrigger><StartBoundary>{start}</StartBoundary><ScheduleByWeek><WeeksInterval>1</WeeksInterval><DaysOfWeek><{s.Day} /></DaysOfWeek></ScheduleByWeek></CalendarTrigger>",
                // Powtarzanie bez końca od północy (brak <Duration> = bez ograniczenia).
                SyncScheduleKind.Interval =>
                    $"<TimeTrigger><StartBoundary>{DateTime.Today:yyyy-MM-dd'T'HH:mm:ss}</StartBoundary><Repetition><Interval>PT{s.ValidInterval()}M</Interval><StopAtDurationEnd>false</StopAtDurationEnd></Repetition></TimeTrigger>",
                _ => $"<LogonTrigger><UserId>{X(user)}</UserId><Delay>PT2M</Delay></LogonTrigger>",
            };
        }
        var trigger = string.Concat(job.Schedules.Select(Trigger));

        var xml = $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Description>{X(L.T($"Explorer3000: synchronizacja „{job.Name}” ({SyncRunner.ModeName(job.Mode)}): {job.DescribeSchedules()}."))}</Description>
              </RegistrationInfo>
              <Triggers>{trigger}</Triggers>
              <Principals>
                <Principal id="Author">
                  <UserId>{X(user)}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>LeastPrivilege</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <StartWhenAvailable>true</StartWhenAvailable>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Enabled>true</Enabled>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>{X(exe)}</Command>
                  <Arguments>{SyncRunner.Flag} {job.Id}</Arguments>
                </Exec>
              </Actions>
            </Task>
            """;

        try
        {
            var folder = GetFolder(create: true)!;
            // 6 = TASK_CREATE_OR_UPDATE, 3 = TASK_LOGON_INTERACTIVE_TOKEN (bez hasła, tylko gdy użytkownik jest zalogowany).
            folder.RegisterTask(TaskName(job), xml, 6, null, null, 3, null);
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            throw new InvalidOperationException(L.T($"Harmonogram zadań: {ex.Message}"), ex);
        }
    }

    /// <summary>Usuwa wpisy zadania (także po zmianie nazwy - szukane po identyfikatorze).</summary>
    public static void Remove(SyncJob job)
    {
        var folder = GetFolder(create: false);
        if (folder == null) return;
        foreach (var name in Names((object)folder).Where(n => n.EndsWith($"({job.Id})", StringComparison.OrdinalIgnoreCase)))
        {
            try { folder.DeleteTask(name, 0); } catch { }
        }
    }

    public static bool Exists(SyncJob job)
    {
        try
        {
            var folder = GetFolder(create: false);
            return folder != null && Names((object)folder!).Any(n => n.EndsWith($"({job.Id})", StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }

    // Harmonogram przez COM (Schedule.Service): nazwy w Unicode, w przeciwieństwie do wyjścia schtasks.exe.
    static dynamic? GetFolder(bool create)
    {
        var type = Type.GetTypeFromProgID("Schedule.Service") ?? throw new InvalidOperationException(L.T("Harmonogram zadań jest niedostępny."));
        dynamic service = Activator.CreateInstance(type)!;
        service.Connect();
        try
        {
            return service.GetFolder(Folder.TrimEnd('\\'));
        }
        catch (Exception) when (create)
        {
            return service.GetFolder("\\").CreateFolder(Folder.Trim('\\'), null);
        }
        catch
        {
            return null;
        }
    }

    static List<string> Names(object folderObj)
    {
        dynamic folder = folderObj;
        var names = new List<string>();
        foreach (dynamic t in folder.GetTasks(1)) names.Add((string)t.Name); // 1 = także ukryte
        return names;
    }

    static string X(string s) => SecurityElement.Escape(s) ?? "";
}

/// <summary>
/// Uruchomienie z harmonogramu (<c>--sync &lt;id&gt;</c>): bez okna, z ikoną przy zegarze na czas pracy.
/// Błąd kończy się dymkiem z podsumowaniem. Szczegóły są w logu zadania (panel ulubionych → Pokaż log).
/// </summary>
public static class SyncHeadless
{
    public static int Run(string jobId)
    {
        var cfg = ConfigService.Load();
        var job = cfg.SyncJobs.FirstOrDefault(j => j.Id.Equals(jobId, StringComparison.OrdinalIgnoreCase));
        if (job == null) return 2;
        if (SyncRemoteUnattended.Needs(job)) SyncRemoteUnattended.Install(cfg, new CredentialStore());

        using var icon = new Forms.NotifyIcon
        {
            Text = Trim(L.T($"Explorer3000: synchronizacja „{job.Name}”…")),
            Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath ?? "") ?? SystemIcons.Application,
            Visible = true,
        };
        using var cts = new CancellationTokenSource();
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add(L.T("Przerwij synchronizację"), null, (_, _) => cts.Cancel());
        icon.ContextMenuStrip = menu;

        var task = Task.Run(() => SyncRunner.RunUnattended(job, new WindowsSyncTrash(), cts.Token));
        while (!task.IsCompleted)
        {
            Forms.Application.DoEvents(); // menu ikony musi działać
            task.Wait(100);
        }
        var result = task.Result;
        if (result == null) return 0; // już trwa (np. uruchomione ręcznie z panelu)

        if (!result.Ok)
        {
            icon.ShowBalloonTip(10_000, L.T($"Synchronizacja „{job.Name}”"),
                result.Cancelled ? L.T($"Przerwano. {result.Summary()}") : L.T($"Zakończona z błędami: {result.Summary()}. Szczegóły: panel ulubionych → Pokaż log."),
                result.Cancelled ? Forms.ToolTipIcon.Info : Forms.ToolTipIcon.Warning);
            var until = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < until)
            {
                Forms.Application.DoEvents();
                Thread.Sleep(100);
            }
        }
        icon.Visible = false;
        return result.Ok ? 0 : 1;
    }

    static string Trim(string s) => s.Length > 63 ? s[..62] + "…" : s;
}
