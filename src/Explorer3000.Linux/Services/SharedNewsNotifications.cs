using Avalonia.Threading;
using Explorer3000.Services;

namespace Explorer3000.Linux.Services;

/// <summary>
/// Powiadomienie, że z drugiego komputera przyszły nowe wspólne ustawienia, z przyciskiem „Synchronizuj”. Działa razem
/// z programem, także schowanym do zasobnika (kiedy mówić: <see cref="SharedNewsWatch"/>). Po synchronizacji znika.
/// </summary>
public static class SharedNewsNotifications
{
    static readonly SharedNewsWatch _watch = new();
    static DispatcherTimer? _timer;
    static ButtonNotifications? _bus;
    static uint _shown;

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
        _bus?.Dispose();
        _bus = null;
    }

    static async Task CheckAsync(Action sync)
    {
        if (SharedSettingsUi.Running) return;
        var (folder, secrets, locked) = (App.Config.SharedSettings.Folder, Remote.Secrets, App.Hosts.IsLocked);
        if (!await Task.Run(() => _watch.Check(folder, () => secrets?.Get(SharedSettingsSync.SecretTarget), locked))) return;
        try
        {
            if (_watch.News is { } news) await ShowAsync(news, sync);
            else if (_bus != null && _shown != 0)
            {
                var id = _shown;
                _shown = 0;
                await _bus.CloseAsync(id);
            }
            _watch.Shown();
        }
        catch (Exception ex)
        {
            // Usługa powiadomień mogła ruszyć od nowa (restart Plasmy): następna próba połączy się jeszcze raz.
            _bus?.Dispose();
            (_bus, _shown) = (null, 0);
            if (_watch.News == null || _watch.NotShown()) ErrorLog.Write(ex, "shared-news");
        }
    }

    static async Task ShowAsync(SharedNews news, Action sync)
    {
        _bus ??= await ButtonNotifications.ConnectAsync();
        if (_bus == null)
        {
            var body = L.T("Otwórz „Wspólne ustawienia” i kliknij „Synchronizuj teraz”.");
            if (!await Task.Run(() => DesktopNotify.Send(news.Title, body))) throw new IOException(DesktopNotify.Failed);
            return;
        }
        var label = L.T("Synchronizuj");
        _shown = await _bus.ShowAsync(_shown, news.Title, L.T("Kliknij, żeby zastosować je na tym komputerze."), DesktopNotify.AppIcon,
            [("default", label), ("sync", label)], _ => Dispatcher.UIThread.Post(sync));
    }
}
