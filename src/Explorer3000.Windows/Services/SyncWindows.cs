using System.IO;
using System.Security;
using System.Text;
using Explorer3000.Models;
using Explorer3000.Services.Sync;
using Forms = System.Windows.Forms;
using Icon = System.Drawing.Icon;
using SystemIcons = System.Drawing.SystemIcons;

namespace Explorer3000.Services;

/// <summary>
/// Kosz Windows dla synchronizacji: partiami przez SHFileOperation, bez okien dialogowych. Na dyskach bez Kosza
/// (sieciowe, wymienne) nic nie usuwa - synchronizacja bierze wtedy swój kosz w folderze pary.
/// </summary>
public sealed class WindowsSyncTrash : ISyncTrash
{
    public IReadOnlyDictionary<string, string> Recycle(IReadOnlyList<string> paths) =>
        new BinOnlyTrash(new ShellTrash(), DeleteService.HasRecycleBin).Recycle(paths);

    sealed class ShellTrash : ISyncTrash
    {
        public IReadOnlyDictionary<string, string> Recycle(IReadOnlyList<string> paths)
        {
            var errors = new Dictionary<string, string>();
            var existing = paths.Where(PathUtil.Exists).ToList();
            if (existing.Count == 0) return errors;

            // Bez FOF_WANTNUKEWARNING: z harmonogramu nikt nie odpowie na pytanie.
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

        var exe = TargetExe();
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

    /// <summary>Identyfikator instalatora Inno Setup (AppId z installer/Explorer3000.iss) - wpis odinstalowania „{AppId}_is1”.</summary>
    const string InnoAppId = "{54B1CC9C-C5A4-4368-AFC2-55FEA986179B}_is1";

    /// <summary>Zainstalowany Explorer3000.exe (instalator: dla użytkownika albo dla wszystkich) albo null.</summary>
    static string? InstalledExe()
    {
        foreach (var hive in new[] { Microsoft.Win32.RegistryHive.CurrentUser, Microsoft.Win32.RegistryHive.LocalMachine })
            foreach (var view in new[] { Microsoft.Win32.RegistryView.Registry64, Microsoft.Win32.RegistryView.Registry32 })
            {
                try
                {
                    using var baseKey = Microsoft.Win32.RegistryKey.OpenBaseKey(hive, view);
                    using var key = baseKey.OpenSubKey($@"Software\Microsoft\Windows\CurrentVersion\Uninstall\{InnoAppId}");
                    if (key?.GetValue("InstallLocation") is string dir && dir.Length > 0)
                    {
                        var exe = Path.Combine(dir, "Explorer3000.exe");
                        if (File.Exists(exe)) return exe;
                    }
                }
                catch { }
            }
        return null;
    }

    static Version? FileVersion(string? exe)
    {
        if (exe == null) return null;
        try { return SchedulerTarget.ParseVersion(System.Diagnostics.FileVersionInfo.GetVersionInfo(exe).FileVersion); }
        catch { return null; }
    }

    /// <summary>Plik, który uruchamiają zadania: zainstalowany, chyba że ten proces jest nowszy (<see cref="SchedulerTarget"/>).</summary>
    public static string TargetExe()
    {
        var current = Environment.ProcessPath ?? throw new InvalidOperationException(L.T("Nie znam ścieżki programu."));
        var installed = InstalledExe();
        return SchedulerTarget.Choose(current, FileVersion(current), installed, FileVersion(installed));
    }

    /// <summary>
    /// Przy starcie: zadania z harmonogramu, które uruchamiają inny plik (np. wersję testową z folderu tymczasowego,
    /// albo plik, którego już nie ma), zapisuje od nowa na <see cref="TargetExe"/>. Nie tworzy brakujących zadań
    /// (inna konfiguracja, np. testowa, nie ma ich zakładać). Zwraca liczbę przepiętych.
    /// </summary>
    public static int Retarget(IEnumerable<SyncJob> jobs)
    {
        int changed = 0;
        try
        {
            var target = TargetExe();
            var folder = GetFolder(create: false);
            if (folder == null) return 0;
            foreach (var job in jobs.Where(j => j.IsScheduled).ToList())
            {
                try
                {
                    var name = Names((object)folder).FirstOrDefault(n => n.EndsWith($"({job.Id})", StringComparison.OrdinalIgnoreCase));
                    if (name == null) continue;
                    dynamic task = folder.GetTask(name);
                    string? exe = null;
                    foreach (dynamic a in task.Definition.Actions)
                    {
                        exe = (string)a.Path;
                        break;
                    }
                    if (!SchedulerTarget.NeedsRetarget(exe, target)) continue;
                    Apply(job);
                    changed++;
                }
                catch { }
            }
        }
        catch { }
        return changed;
    }

    /// <summary>
    /// Usuwa wpisy w \Explorer3000\ bez zadania w configu albo bez terminów (jak <c>CleanOrphans</c> na Linuksie):
    /// inaczej uruchamiałyby się dalej (kończąc się kodem 2 - „nie ma zadania”), a w programie nie byłoby ich widać.
    /// Przy pustej liście zadań nic nie rusza (config mógł się nie wczytać).
    /// </summary>
    public static int CleanOrphans(IEnumerable<SyncJob> jobs, IReadOnlyList<string>? keep = null)
    {
        var all = jobs.ToList();
        if (all.Count == 0) return 0;
        // keep: zadania z nowszej wersji programu - ta ich nie rozumie, więc ich wpisów nie rusza.
        var wanted = all.Where(j => j.IsScheduled).Select(j => j.Id).Concat(keep ?? Array.Empty<string>()).Select(id => $"({id})").ToList();
        int removed = 0;
        try
        {
            var folder = GetFolder(create: false);
            if (folder == null) return 0;
            foreach (var name in Names((object)folder))
            {
                // Tylko wpisy programu („… (id)”); cudzych zadań w tym folderze nie ruszamy.
                if (!name.StartsWith("Synchronizacja ", StringComparison.Ordinal) || !name.EndsWith(')')) continue; // i18n: bez tłumaczenia
                if (wanted.Any(w => name.EndsWith(w, StringComparison.OrdinalIgnoreCase))) continue;
                try
                {
                    folder.DeleteTask(name, 0);
                    removed++;
                }
                catch { }
            }
        }
        catch { }
        return removed;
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
        SyncBackups.Secrets = new CredentialStore();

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
            bool held = result.SafetyBlocks > 0 && !result.Cancelled;
            icon.ShowBalloonTip(10_000, held ? L.T($"Synchronizacja „{job.Name}”: wstrzymano (zabezpieczenie)") : L.T($"Synchronizacja „{job.Name}”"),
                result.Cancelled ? L.T($"Przerwano. {result.Summary()}")
                : held ? Balloon(L.T($"{result.SafetyMessages[0]} Nic nie zostało zapisane w tej parze. Szczegóły: panel ulubionych → Pokaż log."))
                : L.T($"Zakończona z błędami: {result.Summary()}. Szczegóły: panel ulubionych → Pokaż log."),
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

    /// <summary>Tekst dymka: system przyjmuje najwyżej 255 znaków.</summary>
    static string Balloon(string s) => s.Length > 250 ? s[..249] + "…" : s;
}
