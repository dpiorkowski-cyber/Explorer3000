using Android.Content.PM;

namespace Explorer3000.Android.Services;

/// <summary>
/// Uprawnienia czasu działania (kontakty, kalendarz, SMS…): sprawdzenie i prośba z oczekiwaniem na odpowiedź
/// (<see cref="MainActivity.OnRequestPermissionsResult"/>). Uprawnienie odrzucone dwa razy Android przestaje pokazywać -
/// wtedy prośba od razu zwraca false, a okno odsyła do ustawień aplikacji (<see cref="OpenAppSettings"/>).
/// </summary>
public static class Permissions
{
    static readonly Dictionary<int, TaskCompletionSource<bool>> Pending = new();
    static int _next = 0x4E00;

    public static bool Granted(string permission) =>
        global::Android.App.Application.Context.CheckSelfPermission(permission) == Permission.Granted;

    /// <summary>Brakujące z listy.</summary>
    public static string[] Missing(IEnumerable<string> permissions) => permissions.Distinct().Where(p => !Granted(p)).ToArray();

    /// <summary>Prośba o brakujące uprawnienia (w wątku UI). True, gdy wszystkie są przyznane.</summary>
    public static Task<bool> RequestAsync(IEnumerable<string> permissions)
    {
        var missing = Missing(permissions);
        if (missing.Length == 0) return Task.FromResult(true);
        if (MainActivity.Current is not { } activity) return Task.FromResult(false);
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int code;
        lock (Pending)
        {
            code = _next++;
            if (_next > 0x4EFF) _next = 0x4E00;
            Pending[code] = tcs;
        }
        activity.RequestPermissions(missing, code);
        return tcs.Task;
    }

    /// <summary>Odpowiedź systemu (z aktywności).</summary>
    internal static void OnResult(int requestCode, Permission[] grantResults)
    {
        TaskCompletionSource<bool>? tcs;
        lock (Pending)
        {
            if (!Pending.Remove(requestCode, out tcs)) return;
        }
        tcs.TrySetResult(grantResults.Length > 0 && grantResults.All(g => g == Permission.Granted));
    }

    /// <summary>Ekran ustawień aplikacji (uprawnienia odrzucone na stałe).</summary>
    public static void OpenAppSettings()
    {
        var context = global::Android.App.Application.Context;
        var intent = new global::Android.Content.Intent(global::Android.Provider.Settings.ActionApplicationDetailsSettings,
            global::Android.Net.Uri.Parse("package:" + context.PackageName));
        intent.AddFlags(global::Android.Content.ActivityFlags.NewTask);
        context.StartActivity(intent);
    }
}
