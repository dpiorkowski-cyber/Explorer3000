using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Net.Wifi;
using Android.OS;
using Android.Runtime;
using Explorer3000.Services.Sharing;

namespace Explorer3000.Android.Services;

/// <summary>
/// Usługa pierwszoplanowa, dopóki działa jakieś udostępnienie: stałe powiadomienie (dotknięcie - program,
/// „Zatrzymaj” - koniec wszystkich), blokada Wi-Fi i procesora, żeby serwer odpowiadał przy wygaszonym ekranie.
/// Zadeklarowana w AndroidManifest.xml (typ specialUse wymaga wpisu z opisem, którego atrybut [Service] nie zapisze).
/// </summary>
[Register("io.github.explorer3000.ShareService")]
public sealed class ShareService : Service
{
    const string Channel = "shares";
    const int NotificationId = 1;
    const string ActionStop = "io.github.explorer3000.STOP_SHARES";

    static string _text = "";
    WifiManager.WifiLock? _wifi;
    PowerManager.WakeLock? _wake;

    /// <summary>Włącza usługę albo odświeża powiadomienie (tekst: co jest udostępnione).</summary>
    public static void Show(string text)
    {
        _text = text;
        var context = Application.Context;
        var intent = new Intent(context, typeof(ShareService));
        try
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(26)) context.StartForegroundService(intent);
            else context.StartService(intent);
        }
        catch (Exception)
        {
            // Android 12+: z tła nie wolno uruchomić usługi - serwer działa dalej, dopóki działa proces.
        }
    }

    public static void Hide()
    {
        var context = Application.Context;
        context.StopService(new Intent(context, typeof(ShareService)));
    }

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        if (intent?.Action == ActionStop)
        {
            _ = Task.Run(async () =>
            {
                await ShareManager.StopAllAsync().ConfigureAwait(false);
            });
            return StartCommandResult.NotSticky;
        }
        var n = CreateNotification();
        if (OperatingSystem.IsAndroidVersionAtLeast(34))
            StartForeground(NotificationId, n, ForegroundService.TypeSpecialUse);
        else
            StartForeground(NotificationId, n);
        Lock();
        // Proces zabity przez system: udostępnienia nie wstają same (żadne nie startuje bez użytkownika).
        return StartCommandResult.NotSticky;
    }

    public override void OnDestroy()
    {
        try { _wifi?.Release(); } catch { }
        try { _wake?.Release(); } catch { }
        _wifi = null;
        _wake = null;
        base.OnDestroy();
    }

    void Lock()
    {
        if (_wake == null && GetSystemService(PowerService) is PowerManager pm)
        {
            _wake = pm.NewWakeLock(WakeLockFlags.Partial, "explorer3000:shares");
            _wake?.Acquire();
        }
        if (_wifi == null && ApplicationContext?.GetSystemService(WifiService) is WifiManager wm)
        {
#pragma warning disable CA1422 // WifiMode.FullHighPerf: na Androidzie 10+ zastąpione LowLatency, ale tamto działa tylko przy włączonym ekranie
            _wifi = wm.CreateWifiLock(global::Android.Net.WifiMode.FullHighPerf, "explorer3000:shares");
#pragma warning restore CA1422
            _wifi?.Acquire();
        }
    }

    Notification CreateNotification()
    {
        var manager = (NotificationManager?)GetSystemService(NotificationService);
        if (OperatingSystem.IsAndroidVersionAtLeast(26) && manager?.GetNotificationChannel(Channel) == null)
            manager?.CreateNotificationChannel(new NotificationChannel(Channel, L.T("Udostępnianie folderów"), NotificationImportance.Low));

        var open = PendingIntent.GetActivity(this, 0,
            new Intent(this, typeof(MainActivity)).SetFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop),
            PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
        var stop = PendingIntent.GetService(this, 1,
            new Intent(this, typeof(ShareService)).SetAction(ActionStop),
            PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);

#pragma warning disable CA1422 // konstruktor bez kanału tylko dla Androida 7
        var b = OperatingSystem.IsAndroidVersionAtLeast(26) ? new Notification.Builder(this, Channel) : new Notification.Builder(this);
#pragma warning restore CA1422
        b.SetSmallIcon(Resource.Drawable.icon)
            .SetContentTitle(L.T("Udostępnianie działa"))
            .SetContentText(_text)
            .SetStyle(new Notification.BigTextStyle().BigText(_text))
            .SetOngoing(true)
            .SetContentIntent(open);
        var action = new Notification.Action.Builder((global::Android.Graphics.Drawables.Icon?)null, L.T("Zatrzymaj"), stop).Build();
        b.AddAction(action);
        return b.Build();
    }
}
