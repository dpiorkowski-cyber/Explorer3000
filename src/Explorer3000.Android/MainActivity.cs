using Android.App;
using Android.Content.PM;
using Android.OS;
using Avalonia.Android;

namespace Explorer3000.Android;

[Activity(
    Label = "Explorer3000",
    Theme = "@style/Explorer3000Theme",
    Icon = "@drawable/icon",
    MainLauncher = true,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.UiMode)]
public class MainActivity : AvaloniaMainActivity
{
    /// <summary>Bieżąca aktywność - do próśb o uprawnienia i uruchamiania innych aplikacji.</summary>
    public static MainActivity? Current { get; private set; }

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        Current = this;
        base.OnCreate(savedInstanceState);
    }

    protected override void OnDestroy()
    {
        if (ReferenceEquals(Current, this)) Current = null;
        base.OnDestroy();
    }

    protected override void OnResume()
    {
        base.OnResume();
        App.RaiseResumed();
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        Services.Permissions.OnResult(requestCode, grantResults);
        App.RaiseResumed();
    }
}
