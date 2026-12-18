using Android.App;
using Android.App.Job;
using Android.Content;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Android.Services;

/// <summary>
/// Synchronizacja w tle z JobScheduler (<see cref="PhoneSync"/>). Proces mógł wystartować bez okna - wtedy połączenia
/// z bazy hostów i hasła z Keystore bez pytań (jak harmonogram na desktopie, <c>SyncRemoteUnattended</c>): niezaufany
/// klucz / certyfikat albo brak hasła = błąd z wyjaśnieniem i powiadomienie. Udane uruchomienie - bez powiadomienia.
/// Przerwanie przez system (limit czasu, utrata Wi-Fi): następny termin dokończy, bo skopiowane pliki są już po drugiej stronie.
/// </summary>
[Service(Name = "io.github.explorer3000.SyncJobService", Permission = "android.permission.BIND_JOB_SERVICE", Exported = true)]
public sealed class SyncJobService : JobService
{
    const string Channel = "sync";
    CancellationTokenSource? _cts;

    public override bool OnStartJob(JobParameters? p)
    {
        var id = p?.Extras?.GetString("job");
        bool backup = p?.Extras?.GetString("backup") != null;
        var cts = _cts = new CancellationTokenSource();
        Task.Run(() =>
        {
            bool retry = false;
            try
            {
                retry = backup ? RunBackup(cts.Token) : RunJob(id, cts.Token);
            }
            catch
            {
                // błąd już w statusie zadania
            }
            finally
            {
                JobFinished(p, retry && !cts.IsCancellationRequested);
            }
        });
        return true;
    }

    public override bool OnStopJob(JobParameters? p)
    {
        _cts?.Cancel();
        return true; // system powtórzy później
    }

    /// <summary>True - powtórzyć wkrótce (zadanie trwało już w oknie).</summary>
    bool RunJob(string? id, CancellationToken ct)
    {
        EnsureRemote();
        var job = id == null ? null : PhoneSync.Find(id);
        if (job == null) return false;
        var result = PhoneSync.Run(job, (_, _) => { }, ct, scheduled: true);
        if (result == null) return true;
        if (!result.Ok && !result.Cancelled)
            Notify(L.T($"Synchronizacja „{job.Name}” nie powiodła się"), result.Errors.FirstOrDefault() ?? result.Summary(), 100 + (job.Id.GetHashCode() & 0xFFFF));
        return false;
    }

    /// <summary>Kopia telefonu (<see cref="Backup.PhoneBackup"/>). True - powtórzyć wkrótce (kopia trwała już w oknie).</summary>
    bool RunBackup(CancellationToken ct)
    {
        EnsureRemote();
        if (!Backup.PhoneBackup.Load().Configured) return false;
        var result = Backup.PhoneBackup.Run((_, _) => { }, ct, scheduled: true);
        if (result == null) return true;
        if (!result.Ok && !result.Cancelled)
            Notify(L.T("Kopia telefonu z błędami"), string.Join("\n", result.Errors.Take(5)), 99);
        return false;
    }

    /// <summary>Okno już ustawiło połączenia (z pytaniami w oknach) - zostają; inaczej wersja bez pytań.</summary>
    static void EnsureRemote()
    {
        if (App.Hosts != null) return;
        lock (typeof(SyncJobService))
        {
            if (Remote.Secrets != null) return;
            ConfigService.InitLanguage();
            var hosts = HostsStore.Load();
            Remote.Secrets = new KeystoreSecretStore();
            Remote.Connections = () => PhoneServers.All(hosts);
            Remote.ConfirmHostKey = q => throw new InvalidOperationException(
                L.T($"Klucz serwera {q.Connection.Host} nie jest jeszcze zaufany. Połącz się z nim raz z programu i potwierdź klucz."));
            Remote.ConfirmCertificate = q => throw new InvalidOperationException(
                L.T($"Certyfikat serwera {q.Connection.Host} nie jest jeszcze zaufany. Połącz się z nim raz z programu i potwierdź certyfikat."));
            Remote.AskSecret = q => throw new InvalidOperationException(q.Error != null
                ? L.T($"Serwer {q.Connection.Host} odrzucił zapamiętane hasło. Połącz się z nim z programu i zapisz nowe hasło.")
                : L.T($"Brak zapamiętanego hasła do {q.Connection.Host}. Połącz się z nim raz z programu i zapamiętaj hasło."));
        }
    }

    void Notify(string title, string error, int id)
    {
        if (GetSystemService(NotificationService) is not NotificationManager manager) return;
        if (OperatingSystem.IsAndroidVersionAtLeast(26) && manager.GetNotificationChannel(Channel) == null)
            manager.CreateNotificationChannel(new NotificationChannel(Channel, L.T("Synchronizacja"), NotificationImportance.Default));
        var open = PendingIntent.GetActivity(this, 0,
            new Intent(this, typeof(MainActivity)).SetFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop),
            PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
#pragma warning disable CA1422 // konstruktor bez kanału tylko dla Androida 7
        var b = OperatingSystem.IsAndroidVersionAtLeast(26) ? new Notification.Builder(this, Channel) : new Notification.Builder(this);
#pragma warning restore CA1422
        b.SetSmallIcon(Resource.Drawable.icon)
            .SetContentTitle(title)
            .SetContentText(error)
            .SetStyle(new Notification.BigTextStyle().BigText(error))
            .SetAutoCancel(true)
            .SetContentIntent(open);
        manager.Notify(id, b.Build());
    }
}
