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

        var args = e.Args;
        bool Has(string flag) => args.Any(a => a.Equals(flag, StringComparison.OrdinalIgnoreCase));

        // Tryby bez okna (wywoływane z instalatora).
        if (Has("--ustaw-domyslny") || Has("--przywroc-explorer"))
        {
            try
            {
                if (Has("--ustaw-domyslny")) DefaultExplorer.Enable(Environment.ProcessPath ?? "");
                else DefaultExplorer.Disable();
            }
            catch { }
            Shutdown();
            return;
        }

        // Jedna instancja: folder otwarty z pulpitu albo Win+E trafia do działającego okna.
        var external = SingleInstance.ExtractPath(args);
        if (!SingleInstance.TryBecomePrimary())
        {
            if (SingleInstance.SendToPrimary(external ?? ""))
            {
                Shutdown();
                return;
            }
        }

        Config = ConfigService.Load();
        Config.LastPersistentActive = Config.ActiveWorkspace;

        AnalysisWorker.Instance.Inspector = new WindowsInspector();
        AnalysisWorker.Instance.Config = () => Config;
        AnalysisWorker.Instance.LowerThreadPriority = WindowsThreads.EnterBackgroundMode;
        ThemeService.Apply(Config.ThemeMode);

        // Pliki usunięte tuż przed zamknięciem/awarią poprzedniej sesji trafiają teraz do Kosza.
        DeleteService.Instance.CommitLeftoversFromPreviousRun();

        var window = new MainWindow();
        MainWindow = window;
        window.Show();
        if (external != null) window.OpenExternal(external);

        SingleInstance.StartServer(message => window.Dispatcher.InvokeAsync(() => window.OpenExternal(message)));
    }
}
