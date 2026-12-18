using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Provider;
using AEnv = Android.OS.Environment;
using AUri = Android.Net.Uri;
using Perm = Android.Manifest.Permission;

namespace Explorer3000.Android.Services;

/// <summary>
/// Pełny dostęp do plików (decyzja właściciela 2026-12-17, dystrybucja APK poza Google Play): Android 11+ -
/// „Dostęp do wszystkich plików” (MANAGE_EXTERNAL_STORAGE, przełącznik w ustawieniach systemu); Android 7-10 -
/// zwykłe uprawnienia do pamięci (okno systemu).
/// </summary>
public static class StorageAccess
{
    const int RequestCode = 3000;

    public static bool Granted
    {
        get
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(30)) return AEnv.IsExternalStorageManager;
            var ctx = Application.Context;
            return ctx.CheckSelfPermission(Perm.ReadExternalStorage) == Permission.Granted
                && ctx.CheckSelfPermission(Perm.WriteExternalStorage) == Permission.Granted;
        }
    }

    /// <summary>Prośba o dostęp. Wynik wraca przez <see cref="App.Resumed"/> (powrót z ustawień albo z okna uprawnień).</summary>
    public static void Request(Activity activity)
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            try
            {
                activity.StartActivity(new Intent(Settings.ActionManageAppAllFilesAccessPermission,
                    AUri.Parse("package:" + activity.PackageName)));
            }
            catch (ActivityNotFoundException)
            {
                // Niektóre nakładki nie mają ekranu dla jednej aplikacji - lista wszystkich.
                activity.StartActivity(new Intent(Settings.ActionManageAllFilesAccessPermission));
            }
        }
        else
        {
            activity.RequestPermissions(new[] { Perm.ReadExternalStorage, Perm.WriteExternalStorage }, RequestCode);
        }
    }
}
