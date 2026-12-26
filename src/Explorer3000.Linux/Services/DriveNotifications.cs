using System.Diagnostics;
using Avalonia.Threading;
using Explorer3000.Services;

namespace Explorer3000.Linux.Services;

/// <summary>
/// Powiadomienie o podłączonym dysku USB z przyciskiem, który go montuje i otwiera. Dopóki program działa (także w tle,
/// z ikoną w zasobniku), słucha udisks; dyski podłączone przed startem się nie liczą. Jeden dysk to jedno powiadomienie,
/// także z kilkoma partycjami. Znika po odłączeniu dysku.
/// </summary>
public static class DriveNotifications
{
    /// <summary>Partycje jednego dysku przychodzą po kolei, a system z montowaniem automatycznym zdąży go zamontować.</summary>
    static readonly TimeSpan Settle = TimeSpan.FromSeconds(1.5);

    sealed class Session
    {
        public readonly CancellationTokenSource Stopped = new();
        public readonly SemaphoreSlim OneAtATime = new(1, 1);
        public readonly Dictionary<string, uint> Shown = new(StringComparer.Ordinal); // pod OneAtATime
        public ButtonNotifications? Bus;
        public IDisposable? Watch;
    }

    static Session? _session;

    /// <param name="open">Kliknięcie: urządzenie albo null („Ten komputer”). Wołane na wątku okna.</param>
    public static void Start(Action<string?> open)
    {
        if (_session != null) return;
        var s = _session = new Session();
        _ = Task.Run(async () =>
        {
            try
            {
                var watch = await Udisks.WatchAsync(
                    (key, devices) => _ = AnnounceAsync(s, key, devices, open),
                    key => _ = WithdrawAsync(s, key));
                lock (s) s.Watch = watch;
                if (s.Stopped.IsCancellationRequested) watch?.Dispose();
            }
            catch (Exception ex) { Trace.WriteLine("udisks: " + ex.Message); } // i18n: bez tłumaczenia - bez udisks nie ma też montowania
        });
    }

    public static void Stop()
    {
        if (_session is not { } s) return;
        _session = null;
        s.Stopped.Cancel();
        lock (s) s.Watch?.Dispose();
        s.Bus?.Dispose();
    }

    static async Task AnnounceAsync(Session s, string key, Func<IReadOnlyList<string>> devices, Action<string?> open)
    {
        try
        {
            int before = devices().Count;
            await Task.Delay(Settle, s.Stopped.Token);
            if (devices().Count != before) return; // doszła partycja: powie o niej jej własny sygnał
            await s.OneAtATime.WaitAsync(s.Stopped.Token);
            try
            {
                if (DriveNotice.For(Drives.All(), devices(), Fmt.Size) is not { } notice) return;
                s.Bus ??= await ButtonNotifications.ConnectAsync();
                if (s.Bus == null)
                {
                    DesktopNotify.Send(notice.Title, notice.Body + "\n" + L.T("Otworzysz go kliknięciem w „Ten komputer” na pasku bocznym."), Icon);
                    return;
                }
                var buttons = notice.Actions.Select((a, i) => (Key: i.ToString(), a.Label)).Prepend((Key: "default", Label: L.T("Otwórz"))).ToList();
                s.Shown[key] = await s.Bus.ShowAsync(s.Shown.GetValueOrDefault(key), notice.Title, notice.Body, Icon, buttons, clicked =>
                {
                    var device = int.TryParse(clicked, out int i) && i < notice.Actions.Count ? notice.Actions[i].Device : notice.Click;
                    Dispatcher.UIThread.Post(() => open(device));
                });
            }
            finally { s.OneAtATime.Release(); }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (!s.Stopped.IsCancellationRequested)
        {
            // Usługa powiadomień mogła ruszyć od nowa (restart Plasmy): następny dysk połączy się jeszcze raz.
            Trace.WriteLine("Notifications: " + ex.Message);
            s.Bus?.Dispose();
            s.Bus = null;
        }
        catch { }
    }

    static async Task WithdrawAsync(Session s, string key)
    {
        try
        {
            await s.OneAtATime.WaitAsync(s.Stopped.Token);
            try
            {
                if (s.Shown.Remove(key, out var id) && s.Bus is { } bus) await bus.CloseAsync(id);
            }
            finally { s.OneAtATime.Release(); }
        }
        catch { } // program się zamyka
    }

    const string Icon = "drive-removable-media-usb";
}
