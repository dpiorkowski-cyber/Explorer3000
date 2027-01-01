using Avalonia.Threading;
using Explorer3000.Linux.Ui;
using Explorer3000.Models;
using Explorer3000.Services.Sync;

namespace Explorer3000.Linux.Services;

/// <summary>
/// Powiadomienie „kopia nieaktualna” (brief kopii 4.7): co godzinę, gdy program działa (także w tle, z ikoną w
/// zasobniku), najwyżej raz dziennie na zadanie - data ostatniego powiadomienia w pliku stanu zadania.
/// </summary>
public static class StaleWatch
{
    static DispatcherTimer? _timer;

    public static void Start()
    {
        // Okno administratora (pkexec): kopie należą do użytkownika, stan w folderze roota nic o nich nie mówi.
        if (_timer != null || AdminMode.Active) return;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromHours(1) };
        _timer.Tick += (_, _) => Check();
        _timer.Start();
        DispatcherTimer.RunOnce(Check, TimeSpan.FromMinutes(1)); // po starcie, nie w trakcie wczytywania okna
    }

    static string MarkFile(string jobId) => Path.Combine(SyncEngine.StateDir, jobId + ".stale-notified");

    static void Check()
    {
        if (App.Config is not AppConfig cfg) return;
        var now = DateTime.UtcNow;
        foreach (var job in cfg.SyncJobs.ToList())
        {
            try
            {
                var status = SyncRunner.LoadStatus(job);
                if (!SyncFreshness.IsStale(job, status, now)) continue;
                var mark = MarkFile(job.Id);
                var today = DateTime.Now.ToString("yyyy-MM-dd");
                if (File.Exists(mark) && File.ReadAllText(mark).Trim() == today) continue;
                var body = SyncFreshness.LastSuccessUtc(status) is { } ok
                    ? L.T($"Ostatnia udana kopia: {SyncFreshness.Ago(ok, now)}. Sprawdź, czy dysk celu jest podłączony.")
                    : L.T("Zadanie jeszcze ani razu nie zakończyło się bez błędów.");
                var title = L.T($"Kopia „{job.Name}” jest nieaktualna");
                // Poza wątkiem okna: bez demona powiadomień notify-send i gdbus czekają po 10 s na każde zadanie.
                _ = Task.Run(() => JobNotice.ShowAsync(job, title, body, () => Dispatcher.UIThread.Post(() => ReportWindow.ShowLog(job))));
                Directory.CreateDirectory(SyncEngine.StateDir);
                File.WriteAllText(mark, today);
            }
            catch { }
        }
    }
}
