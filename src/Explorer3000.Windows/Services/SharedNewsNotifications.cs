using System.Windows.Threading;

namespace Explorer3000.Services;

/// <summary>
/// Powiadomienie, że z drugiego komputera przyszły nowe wspólne ustawienia: kliknięcie synchronizuje. Działa razem
/// z programem, także schowanym do ikony przy zegarze (kiedy mówić: <see cref="SharedNewsWatch"/>). Po synchronizacji znika.
/// </summary>
public static class SharedNewsNotifications
{
    static readonly SharedNewsWatch _watch = new();
    static DispatcherTimer? _timer;
    static ClickBalloon? _shown;

    /// <param name="sync">Kliknięcie, na wątku okna.</param>
    public static void Start(Action sync)
    {
        if (_timer != null) return;
        // Pierwsze sprawdzenie po chwili: synchronizacja przy starcie zdąży przyjąć zmiany bez pytania.
        var timer = _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        timer.Tick += async (_, _) =>
        {
            timer.Stop();
            try { await CheckAsync(sync); }
            catch (Exception ex) { ErrorLog.Write(ex, "shared-news"); }
            if (_timer != timer) return;
            timer.Interval = _watch.Next;
            timer.Start();
        };
        timer.Start();
    }

    public static void Stop()
    {
        _timer?.Stop();
        _timer = null;
        _shown?.Dispose();
        _shown = null;
    }

    static async Task CheckAsync(Action sync)
    {
        if (SharedSettingsUi.Running) return;
        var (folder, secrets, locked) = (App.Config.SharedSettings.Folder, Remote.Secrets, App.Hosts.IsLocked);
        if (!await Task.Run(() => _watch.Check(folder, () => secrets?.Get(SharedSettingsSync.SecretTarget), locked))) return;
        try
        {
            _shown?.Dispose();
            _shown = null;
            if (_watch.News is { } news) _shown = new ClickBalloon(news.Title, L.T("Kliknij, żeby zastosować je na tym komputerze."), sync);
            _watch.Shown();
        }
        catch (Exception ex)
        {
            if (_watch.News == null || _watch.NotShown()) ErrorLog.Write(ex, "shared-news");
        }
    }
}
