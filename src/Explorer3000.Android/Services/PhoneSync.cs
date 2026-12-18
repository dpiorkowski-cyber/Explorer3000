using Android.App.Job;
using Android.Content;
using Android.OS;
using Avalonia.Threading;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;
using SyncResult = Explorer3000.Services.Sync.SyncResult;

namespace Explorer3000.Android.Services;

/// <summary>
/// Synchronizacja folderów telefonu z serwerem: zadania w config.json (<see cref="AppConfig.SyncJobs"/>, format
/// desktopu), silnik z Core (<see cref="SyncEngine"/> / <see cref="SyncRunner"/> - blokada, plan, wykonanie, status,
/// historia). W tle: zadanie okresowe JobScheduler (<see cref="SyncJobService"/>) co godzinę / 6 / 12 godzin,
/// tylko w sieci bez limitu danych (Wi-Fi); termin ustala system, może go przesunąć (oszczędzanie baterii).
/// </summary>
public static class PhoneSync
{
    /// <summary>Odstępy do wyboru (minuty); 0 = tylko ręcznie. Każdy jest w <see cref="SyncSchedule.IntervalChoices"/>.</summary>
    public static readonly int[] Intervals = { 0, 60, 360, 720 };

    /// <summary>Zmiana listy albo stanu zadania (w wątku UI).</summary>
    public static event Action? Changed;

    public static IReadOnlyList<SyncJob> All => PhoneConfig.Current.SyncJobs;

    public static SyncJob? Find(string id) => PhoneConfig.Current.SyncJobs.FirstOrDefault(j => j.Id == id);

    public static void RaiseChanged() => Dispatcher.UIThread.Post(() => Changed?.Invoke());

    /// <summary>Wykluczenia nowego zadania: domyślne z desktopu i pliki pomocnicze Androida (miniatury, kosz galerii).</summary>
    public static List<string> DefaultExcludes()
    {
        var list = SyncJob.DefaultExcludes();
        list.Add(@"*\.thumbnails\");
        list.Add(@"*\.trashed-*");
        list.Add(@"*\.pending-*");
        return list;
    }

    /// <summary>Odstęp w tle (minuty) albo 0.</summary>
    public static int Interval(SyncJob job) =>
        job.Schedules.FirstOrDefault(s => s.Kind == SyncScheduleKind.Interval)?.ValidInterval() ?? 0;

    public static string IntervalText(int minutes) =>
        minutes == 0 ? L.T("tylko ręcznie") : SyncSchedule.IntervalLabel(minutes) + L.T(", przez Wi-Fi");

    /// <summary>Zapis i harmonogram. Wynik: błąd planowania w systemie (zadanie zapisane, działa ręcznie) albo null.</summary>
    public static string? Save(SyncJob job)
    {
        PhoneConfig.Update(cfg =>
        {
            int i = cfg.SyncJobs.FindIndex(j => j.Id == job.Id);
            if (i >= 0) cfg.SyncJobs[i] = job;
            else cfg.SyncJobs.Add(job);
        });
        string? error = null;
        try { Schedule(job); }
        catch (Exception ex) { error = ex.Message; }
        Changed?.Invoke();
        return error;
    }

    public static void Remove(SyncJob job)
    {
        Scheduler?.Cancel(Key(job));
        PhoneConfig.Update(cfg => cfg.SyncJobs.RemoveAll(j => j.Id == job.Id));
        SyncRunner.Forget(job);
        Changed?.Invoke();
    }

    /// <summary>
    /// Przy starcie programu: harmonogram systemu zgodny z listą (po aktualizacji, przywróceniu, ręcznej zmianie).
    /// Także kopia telefonu (<see cref="Backup.PhoneBackup.JobKey"/>).
    /// </summary>
    public static void Reconcile()
    {
        if (Scheduler is not { } s) return;
        var keys = new HashSet<int> { Backup.PhoneBackup.JobKey };
        Backup.PhoneBackup.Reconcile();
        foreach (var job in All)
        {
            keys.Add(Key(job));
            try { Schedule(job); } catch { }
        }
        foreach (var pending in s.AllPendingJobs)
            if (!keys.Contains(pending.Id)) s.Cancel(pending.Id);
    }

    static JobScheduler? Scheduler =>
        global::Android.App.Application.Context.GetSystemService(Context.JobSchedulerService) as JobScheduler;

    /// <summary>Stały numer zadania systemu z Id zadania (12 znaków szesnastkowych - bierzemy 7, mieści się w int).</summary>
    static int Key(SyncJob job) =>
        int.TryParse(job.Id.Length >= 7 ? job.Id[..7] : job.Id, System.Globalization.NumberStyles.HexNumber, null, out var k)
            ? k : job.Id.GetHashCode() & 0x0FFFFFFF;

    static void Schedule(SyncJob job)
    {
        if (Scheduler is not { } s) return;
        int minutes = Interval(job);
        int key = Key(job);
        if (minutes == 0)
        {
            s.Cancel(key);
            return;
        }
        long period = minutes * 60_000L;
        // To samo zadanie z tym samym odstępem: bez ponownego planowania (to przesuwałoby termin przy każdym starcie).
        var existing = s.GetPendingJob(key);
        if (existing != null && existing.IntervalMillis == period && existing.Extras?.GetString("job") == job.Id) return;
        var extras = new PersistableBundle();
        extras.PutString("job", job.Id);
        var context = global::Android.App.Application.Context;
        var info = new JobInfo.Builder(key, new ComponentName(context, Java.Lang.Class.FromType(typeof(SyncJobService))))
            .SetPeriodic(period, Math.Min(period / 2, 30 * 60_000L))!
            .SetRequiredNetworkType(NetworkType.Unmetered)!
            .SetPersisted(true)!
            .SetExtras(extras)!
            .Build();
        s.Schedule(info!);
    }

    /// <summary>
    /// Uruchomienie z okna: plan i wykonanie z postępem, zapis statusu i historii. Null - zadanie już trwa (np. w tle).
    /// Nie w wątku UI.
    /// </summary>
    public static SyncResult? Run(SyncJob job, Action<double?, string> progress, CancellationToken ct, bool scheduled = false)
    {
        using var lk = SyncRunner.TryLock(job);
        if (lk == null) return null;
        SyncResult result;
        try
        {
            progress(null, L.T("Porównywanie folderów…"));
            var plan = SyncEngine.Plan(job, ct, progress: new Progress<SyncScanProgress>(p =>
                progress(null, L.T($"Porównywanie: telefon {p.LeftFiles}, serwer {p.RightFiles} plików"))));
            SyncRunner.SaveScanStats(job, plan);
            result = SyncEngine.Execute(plan, new PhoneSyncTrash(job), new Progress<SyncProgress>(p =>
                progress(p.BytesTotal > 0 ? (double)p.BytesDone / p.BytesTotal : null, $"{p.ItemsDone} / {p.ItemsTotal}\n{p.Current}")), ct);
        }
        catch (System.OperationCanceledException)
        {
            result = new SyncResult { Cancelled = true };
        }
        catch (Exception ex)
        {
            result = new SyncResult();
            result.Errors.Add(ex.Message);
        }
        SyncRunner.Record(job, result, scheduled);
        RaiseChanged();
        return result;
    }

    /// <summary>Stan do listy: ostatnie uruchomienie i odstęp w tle.</summary>
    public static string StateText(SyncJob job)
    {
        var st = SyncRunner.LoadStatus(job);
        var last = st == null
            ? L.T("jeszcze nie uruchamiane")
            : (st.Ok ? "" : L.T("błąd: ")) + $"{st.LastRunUtc.ToLocalTime():g} - {st.Summary}";
        return IntervalText(Interval(job)) + " · " + last;
    }
}

/// <summary>
/// Kosz synchronizacji na telefonie (Android nie ma kosza systemu dla plików): usunięte i zastąpione pliki trafiają do
/// <c>.explorer3000-kosz</c> w folderze pary (<see cref="SyncBin"/>, 30 dni) - jak na desktopie, gdy kosz systemu odmówi.
/// </summary>
sealed class PhoneSyncTrash(SyncJob job) : ISyncTrash
{
    readonly List<string> _roots = job.Pairs.SelectMany(p => new[] { p.Left, p.Right })
        .Where(p => !RemotePath.IsRemote(p) && p.Length > 0).Select(p => p.TrimEnd('/')).ToList();

    public IReadOnlyDictionary<string, string> Recycle(IReadOnlyList<string> paths)
    {
        var errors = new Dictionary<string, string>();
        foreach (var path in paths)
        {
            try
            {
                var root = _roots.FirstOrDefault(r => path.StartsWith(r + "/", StringComparison.Ordinal));
                if (root == null) throw new IOException(L.T("Plik spoza folderów zadania."));
                SyncBin.Move(root, path[(root.Length + 1)..]);
            }
            catch (Exception ex)
            {
                errors[path] = ex.Message;
            }
        }
        return errors;
    }
}
