using Android.Runtime;
using Avalonia;
using Avalonia.Android;

namespace Explorer3000.Android;

/// <summary>Proces aplikacji: Avalonia startuje tutaj, MainActivity tylko pokazuje widok.</summary>
[global::Android.App.Application]
public class AndroidApp : AvaloniaAndroidApplication<App>
{
    protected AndroidApp(nint javaReference, JniHandleOwnership transfer) : base(javaReference, transfer)
    {
    }

    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder) =>
        base.CustomizeAppBuilder(builder).WithInterFont();
}
