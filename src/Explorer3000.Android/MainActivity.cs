using Android.App;
using Android.Content.PM;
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
}
