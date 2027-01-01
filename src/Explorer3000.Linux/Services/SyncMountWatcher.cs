using System.Diagnostics;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Linux.Services;

/// <summary>
/// „Uruchom, gdy podłączę dysk celu” (4.9): dopóki program działa (także w tle, z ikoną w zasobniku), co 3 s
/// sprawdza zamontowane dyski; gdy pojawi się dysk celu zadania z tą opcją, uruchamia zadanie tak jak harmonogram
/// (<c>explorer3000 --sync &lt;id&gt;</c> w osobnym procesie - te same zabezpieczenia celu i usuwania, blokada przed
/// dwoma uruchomieniami naraz). Raz na podłączenie; dysk podłączony przed startem programu nie uruchamia zadania.
/// </summary>
public static class SyncMountWatcher
{
    static Timer? _timer;
    static readonly MountWatch Watch = new();
    static string _mountsText = "";
    static List<string> _mounted = new();
    static int _busy;
    static Func<IReadOnlyList<SyncJob>>? _jobs;
    static Action<SyncJob>? _runByHand;

    /// <param name="jobs">Zadania z konfiguracji (wołane na wątku UI).</param>
    /// <param name="runByHand">Przycisk w powiadomieniu o zadaniu, które nie ruszyło (wołane na wątku UI).</param>
    public static void Start(Func<IReadOnlyList<SyncJob>> jobs, Action<SyncJob> runByHand)
    {
        if (!OperatingSystem.IsLinux() || _timer != null) return;
        _jobs = jobs;
        _runByHand = runByHand;
        _timer = new Timer(_ => Tick(), null, TimeSpan.Zero, TimeSpan.FromSeconds(3));
    }

    public static void Stop()
    {
        _timer?.Dispose();
        _timer = null;
    }

    static void Tick()
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            string text;
            try { text = File.ReadAllText("/proc/mounts"); }
            catch { return; }
            // UUID ustalamy od nowa tylko po zmianie tabeli montowań (zwykle nic się nie dzieje).
            if (text != _mountsText)
            {
                _mountsText = text;
                _mounted = SyncOnMount.MountedUuids(MountTable.Parse(text.Split('\n')), ByUuid(), RealPath);
            }
            var appeared = Watch.Update(_mounted);
            if (appeared.Count > 0)
                Avalonia.Threading.Dispatcher.UIThread.Post(() => OnAppeared(appeared));
        }
        catch { }
        finally
        {
            Interlocked.Exchange(ref _busy, 0);
        }
    }

    /// <summary>UUID → urządzenie z <c>/dev/disk/by-uuid</c> (dowiązania rozwinięte).</summary>
    static Dictionary<string, string> ByUuid()
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var link in Directory.EnumerateFileSystemEntries("/dev/disk/by-uuid"))
                d[Path.GetFileName(link)] = RealPath(link);
        }
        catch { }
        return d;
    }

    static string RealPath(string path)
    {
        try
        {
            var target = new FileInfo(path).ResolveLinkTarget(returnFinalTarget: true);
            return target?.FullName ?? path;
        }
        catch
        {
            return path;
        }
    }

    static void OnAppeared(List<string> uuids)
    {
        if (_jobs == null) return;
        foreach (var job in SyncOnMount.JobsFor(_jobs(), uuids)) StartJob(job);
    }

    /// <summary>Zadanie nie ruszyło: przycisk otwiera jego przebieg z podglądem zmian.</summary>
    static void NotStarted(SyncJob job, string why)
    {
        var title = L.T($"Synchronizacja „{job.Name}”");
        var body = L.T($"Nie udało się uruchomić: {why}");
        var run = () => Avalonia.Threading.Dispatcher.UIThread.Post(() => _runByHand?.Invoke(job));
        if (JobNotice.TryShowAsync(title, body, L.T("Uruchom teraz"), run).GetAwaiter().GetResult()) return;
        DesktopNotify.Send(title, body + "\n" + L.T("Uruchom zadanie ręcznie przyciskiem ▶ w panelu ulubionych."), "dialog-warning");
    }

    static void StartJob(SyncJob job)
    {
        string exe;
        try { exe = SyncScheduler.TargetExe(); }
        catch { exe = Environment.ProcessPath ?? "explorer3000"; }
        var name = job.Name;
        var id = job.Id;
        Task.Run(() =>
        {
            try
            {
                var psi = new ProcessStartInfo(exe) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
                psi.ArgumentList.Add(SyncRunner.Flag);
                psi.ArgumentList.Add(id);
                using var p = Process.Start(psi);
                if (p == null) return;
                p.StandardInput.Close();
                DesktopNotify.Send(L.T($"Podłączono dysk celu - synchronizacja „{name}”"),
                    L.T("Zadanie działa w tle, z tymi samymi zabezpieczeniami co harmonogram. Nie odłączaj dysku do końca."), "drive-removable-media");
                var err = p.StandardError.ReadToEndAsync();
                var output = p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                // Błędy i wstrzymanie zgłasza sam proces synchronizacji; tu tylko udany koniec (można odłączyć dysk).
                if (p.ExitCode == 0 && !err.Result.Contains(L.T("To zadanie już trwa."), StringComparison.Ordinal))
                {
                    var summary = output.Split('\n').FirstOrDefault(l => l.Trim().Length > 0)?.Trim() ?? "";
                    DesktopNotify.Send(L.T($"Synchronizacja „{name}” zakończona"),
                        (summary.Length > 0 ? summary + "\n" : "") + L.T("Dysk można odłączyć."), "drive-removable-media");
                }
            }
            catch (Exception ex)
            {
                NotStarted(job, SystemMessages.Explain(ex));
            }
        });
    }
}
