using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Explorer3000.Android.Ui;
using Explorer3000.Services;

namespace Explorer3000.Android;

/// <summary>Aplikacja Avalonia na Androidzie.</summary>
public sealed class App : Avalonia.Application
{
    /// <summary>Powrót do programu (z ustawień, z okna uprawnień, z innej aplikacji) - w wątku UI.</summary>
    public static event Action? Resumed;

    public static void RaiseResumed() => Dispatcher.UIThread.Post(() => Resumed?.Invoke());

    public override void Initialize()
    {
        // Akcent jak w wersjach desktopowych.
        Styles.Add(new FluentTheme
        {
            Palettes =
            {
                [ThemeVariant.Light] = new ColorPaletteResources { Accent = Color.Parse("#007063") },
                [ThemeVariant.Dark] = new ColorPaletteResources { Accent = Color.Parse("#12907F") },
            },
        });
    }

    public override void OnFrameworkInitializationCompleted()
    {
        ConfigService.InitLanguage(); // przed pierwszym tekstem, jak na desktopie

        if (ApplicationLifetime is ISingleViewApplicationLifetime single)
            single.MainView = new MainView();

        base.OnFrameworkInitializationCompleted();
    }
}
