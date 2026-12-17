using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Explorer3000.Services;

namespace Explorer3000.Android;

/// <summary>Aplikacja Avalonia na Androidzie. Na razie pusty ekran, który potwierdza, że wspólny Core działa.</summary>
public sealed class App : Avalonia.Application
{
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
            single.MainView = BuildStartView();

        base.OnFrameworkInitializationCompleted();
    }

    static Control BuildStartView() => new StackPanel
    {
        Margin = new Thickness(24),
        Spacing = 8,
        VerticalAlignment = VerticalAlignment.Center,
        Children =
        {
            new TextBlock { Text = "Explorer3000", FontSize = 28, FontWeight = FontWeight.SemiBold },
            new TextBlock { Text = L.T("Wersja na Androida - wkrótce."), TextWrapping = TextWrapping.Wrap },
            new TextBlock
            {
                Text = $"Core {typeof(ConfigService).Assembly.GetName().Version}\n{ConfigService.Dir}",
                Opacity = 0.6,
                TextWrapping = TextWrapping.Wrap,
            },
        },
    };
}
