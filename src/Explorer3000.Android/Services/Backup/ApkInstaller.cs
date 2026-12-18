using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using AApp = Android.App.Application;
using AUri = Android.Net.Uri;

namespace Explorer3000.Android.Services.Backup;

/// <summary>
/// Instalacja aplikacji z plików APK (base.apk i podziały) przez sesję <see cref="PackageInstaller"/>. Wynik sesji
/// wraca rozgłoszeniem do odbiornika zarejestrowanego w czasie działania; prośbę o potwierdzenie system przysyła jako
/// <c>STATUS_PENDING_USER_ACTION</c> - wtedy otwieramy jego okno. Jeden obiekt na całe przywracanie (<see cref="Dispose"/>
/// wyrejestrowuje odbiornik).
/// </summary>
sealed class ApkInstaller : IDisposable
{
    const string InstallAction = "io.github.explorer3000.APK_INSTALL";

    /// <summary>Wynik instalacji: kod <see cref="PackageInstallStatus"/> i komunikat systemu.</summary>
    public sealed record Result(PackageInstallStatus Status, string? Message)
    {
        public bool Success => Status == PackageInstallStatus.Success;
    }

    readonly Context _context = AApp.Context;
    readonly Receiver _receiver;
    readonly Dictionary<int, TaskCompletionSource<Result>> _pending = new();

    public ApkInstaller()
    {
        _receiver = new Receiver { Handler = OnResult };
        var filter = new IntentFilter(InstallAction);
        if (OperatingSystem.IsAndroidVersionAtLeast(33)) _context.RegisterReceiver(_receiver, filter, ReceiverFlags.NotExported);
        else _context.RegisterReceiver(_receiver, filter);
    }

    /// <summary>Czy wolno instalować aplikacje (Android 8+: „Instalowanie nieznanych aplikacji” dla programu).</summary>
    public static bool CanInstall =>
        !OperatingSystem.IsAndroidVersionAtLeast(26) || AApp.Context.PackageManager!.CanRequestPackageInstalls();

    /// <summary>Ustawienia „Instalowanie nieznanych aplikacji” dla programu.</summary>
    public static void OpenInstallSettings()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(26)) return;
        var context = AApp.Context;
        var intent = new Intent(global::Android.Provider.Settings.ActionManageUnknownAppSources,
            AUri.Parse("package:" + context.PackageName));
        intent.AddFlags(ActivityFlags.NewTask);
        context.StartActivity(intent);
    }

    /// <summary>
    /// Instaluje pakiet z plików (pierwszy - base.apk). Czeka na wynik, także na decyzję użytkownika w oknie systemu
    /// (odrzucenie = <see cref="PackageInstallStatus.FailureAborted"/>). Przerwanie: sesja porzucona.
    /// </summary>
    public async Task<Result> InstallAsync(string package, IReadOnlyList<string> apks, CancellationToken ct)
    {
        var installer = _context.PackageManager!.PackageInstaller;
        var p = new PackageInstaller.SessionParams(PackageInstallMode.FullInstall);
        p.SetAppPackageName(package);
        p.SetSize(apks.Sum(a => new FileInfo(a).Length));
        int id = installer.CreateSession(p);
        var tcs = new TaskCompletionSource<Result>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_pending) _pending[id] = tcs;
        var session = installer.OpenSession(id);
        try
        {
            await Task.Run(() =>
            {
                foreach (var apk in apks)
                {
                    ct.ThrowIfCancellationRequested();
                    var length = new FileInfo(apk).Length;
                    using var input = File.OpenRead(apk);
                    using var output = session.OpenWrite(Path.GetFileName(apk), 0, length);
                    input.CopyTo(output);
                    session.Fsync(output);
                }
            }, ct).ConfigureAwait(true);
            var intent = new Intent(InstallAction).SetPackage(_context.PackageName);
            var flags = PendingIntentFlags.UpdateCurrent;
            if (OperatingSystem.IsAndroidVersionAtLeast(31)) flags |= PendingIntentFlags.Mutable; // system dopisuje wynik
            var pending = PendingIntent.GetBroadcast(_context, id, intent, flags)!;
            session.Commit(pending.IntentSender);
            session.Close();
            using (ct.Register(() =>
                   {
                       try { installer.AbandonSession(id); } catch { }
                       tcs.TrySetCanceled(ct);
                   }))
                return await tcs.Task.ConfigureAwait(true);
        }
        catch
        {
            try { session.Abandon(); } catch { }
            throw;
        }
        finally
        {
            lock (_pending) _pending.Remove(id);
            session.Dispose();
        }
    }

    void OnResult(Intent intent)
    {
        int id = intent.GetIntExtra(PackageInstaller.ExtraSessionId, -1);
        var status = (PackageInstallStatus)intent.GetIntExtra(PackageInstaller.ExtraStatus, (int)PackageInstallStatus.Failure);
        if (status == PackageInstallStatus.PendingUserAction)
        {
            var confirm = OperatingSystem.IsAndroidVersionAtLeast(33)
                ? (Intent?)intent.GetParcelableExtra(Intent.ExtraIntent, Java.Lang.Class.FromType(typeof(Intent)))
                : ConfirmIntentOld(intent);
            if (confirm == null) return;
            confirm.AddFlags(ActivityFlags.NewTask);
            try
            {
                if (MainActivity.Current is { } activity) activity.StartActivity(confirm);
                else _context.StartActivity(confirm);
            }
            catch (Exception ex)
            {
                Complete(id, new Result(PackageInstallStatus.Failure, ex.Message));
            }
            return;
        }
        Complete(id, new Result(status, intent.GetStringExtra(PackageInstaller.ExtraStatusMessage)));
    }

    [System.Runtime.Versioning.ObsoletedOSPlatform("android33.0")]
    static Intent? ConfirmIntentOld(Intent intent) => intent.GetParcelableExtra(Intent.ExtraIntent) as Intent;

    void Complete(int id, Result result)
    {
        TaskCompletionSource<Result>? tcs;
        lock (_pending) _pending.TryGetValue(id, out tcs);
        tcs?.TrySetResult(result);
    }

    public void Dispose()
    {
        try { _context.UnregisterReceiver(_receiver); } catch { }
    }

    /// <summary>Odbiornik bez parametrów konstruktora (klasa opakowująca Javy); obsługę ustawia instalator.</summary>
    sealed class Receiver : BroadcastReceiver
    {
        public Action<Intent>? Handler;

        public override void OnReceive(Context? context, Intent? intent)
        {
            if (intent?.Action == InstallAction) Handler?.Invoke(intent);
        }
    }
}
