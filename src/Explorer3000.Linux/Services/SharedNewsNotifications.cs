using System.Diagnostics;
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
            catch (Exception ex)
            {
                // Usługa powiadomień mogła ruszyć od nowa (restart Plasmy): następne powiadomienie połączy się jeszcze raz.
                Trace.WriteLine("shared-news: " + ex.Message);
                _bus?.Dispose();
                _bus = null;
            }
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
        if (_watch.News is not { } news)
        {
            var (bus, id) = (_bus, _shown);
            _shown = 0;
            if (bus != null && id != 0) await bus.CloseAsync(id);
            return;
        }
        _bus ??= await ButtonNotifications.ConnectAsync();
        if (_bus == null)
        {
            await Task.Run(() => DesktopNotify.Send(news.Title, L.T("Otwórz „Wspólne ustawienia” i kliknij „Synchronizuj teraz”.")));
            return;
        }
        var label = L.T("Synchronizuj");
        _shown = await _bus.ShowAsync(_shown, news.Title, L.T("Kliknij, żeby zastosować je na tym komputerze."), DesktopNotify.AppIcon,
            [("default", label), ("sync", label)], _ => Dispatcher.UIThread.Post(sync));
    }
}
