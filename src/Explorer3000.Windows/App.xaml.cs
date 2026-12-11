using System.Windows;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000;

public partial class App : Application
{
    public static AppConfig Config { get; private set; } = null!;
    public static Operations Ops { get; set; } = null!;

    /// <summary>Baza hostów (hosts.json albo zaszyfrowany hosts.e3k); zaszyfrowana startuje zablokowana.</summary>
    public static HostsStore Hosts { get; private set; } = null!;

    /// <summary>Prawdziwe zamykanie (Zakończ, aktualizacja, wylogowanie) - wtedy okno nie chowa się do tła.</summary>
    public static bool IsExiting { get; set; }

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

        // Synchronizacja z harmonogramu: bez okna i obok działającej instancji.
        if (Services.Sync.SyncRunner.JobIdFromArgs(args) is { } syncId)
        {
            int code;
            try { code = SyncHeadless.Run(syncId); }
            catch { code = 1; }
            Shutdown(code);
            return;
        }

        // Wylogowanie / zamknięcie przez instalator (Restart Manager): nie chowaj okna, tylko zakończ.
        SessionEnding += (_, _) => IsExiting = true;

        // Start z Windows: bez okna, tylko ikona przy zegarze i Win+E.
        bool background = Has(Autostart.Flag);

        // Jedna instancja: folder otwarty z pulpitu albo Win+E trafia do działającego okna.
        var external = SingleInstance.ExtractPath(args);
        if (!SingleInstance.TryBecomePrimary())
        {
            if (background)
            {
                Shutdown(); // już działa - nie wyciągaj okna na wierzch przy logowaniu
                return;
            }
            if (SingleInstance.SendToPrimary(external ?? ""))
            {
                Shutdown();
                return;
            }
        }

        Config = ConfigService.Load();
        Explorer3000.Models.FileItem.ShowExtensions = Config.ShowExtensions;
        Config.LastPersistentActive = Config.ActiveWorkspace;

        AnalysisWorker.Instance.Inspector = new WindowsInspector();
        AnalysisWorker.Instance.Config = () => Config;
        AnalysisWorker.Instance.LowerThreadPriority = WindowsThreads.EnterBackgroundMode;
        ThemeService.Apply(Config.ThemeMode);
        Hosts = HostsStore.Load();
        SetupRemote();

        // Pliki usunięte tuż przed zamknięciem/awarią poprzedniej sesji trafiają teraz do Kosza.
        DeleteService.Instance.CommitLeftoversFromPreviousRun();

        var window = new MainWindow();
        MainWindow = window;
        if (background && external == null && Config.RunInBackground)
            new System.Windows.Interop.WindowInteropHelper(window).EnsureHandle(); // okno istnieje, ale ukryte
        else
            window.Show();
        if (external != null) window.OpenExternal(external);
        window.StartBackgroundServices();

        SingleInstance.StartServer(message => window.Dispatcher.InvokeAsync(() => window.OpenExternal(message)));
    }

    /// <summary>Połączenia SFTP/FTP/FTPS: hasła w Menedżerze poświadczeń, pytania (klucz hosta, certyfikat, hasło) w oknach na wątku UI.</summary>
    void SetupRemote()
    {
        Remote.Secrets = HostsVaultUi.Install(new CredentialStore()); // przy haśle głównym hasła w zaszyfrowanej bazie hostów
        Remote.Connections = () => Config.RemoteConnections;
        Remote.ConnectionChanged = _ => Dispatcher.Invoke(() => ConfigService.Save(Config));
        Window? Owner() => Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? (MainWindow?.IsVisible == true ? MainWindow : null);
        Remote.ConfirmHostKey = q => Dispatcher.Invoke(() =>
            new Dialogs.HostKeyDialog(q) { Owner = Owner() }.ShowDialog() == true);
        Remote.ConfirmCertificate = q => Dispatcher.Invoke(() =>
            new Dialogs.CertificateDialog(q) { Owner = Owner() }.ShowDialog() == true);
        Remote.AskSecret = q => Dispatcher.Invoke(() =>
        {
            var dlg = new Dialogs.SecretDialog(q) { Owner = Owner() };
            return dlg.ShowDialog() == true ? dlg.Answer : null;
        });
    }
}
