using System.Windows;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000;

public partial class App : Application
{
    public static AppConfig Config { get; private set; } = null!;
    public static Operations Ops { get; set; } = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show("Nieoczekiwany błąd:\n\n" + args.Exception.Message,
                "Explorer3000", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        Config = ConfigService.Load();
        ThemeService.Apply(Config.ThemeMode);

        // Pliki usunięte tuż przed zamknięciem/awarią poprzedniej sesji trafiają teraz do Kosza.
        DeleteService.Instance.CommitLeftoversFromPreviousRun();

        var window = new MainWindow();
        MainWindow = window;
        window.Show();
    }
}
