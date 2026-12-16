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

    /// <summary>Dopisuje wyjątek z pełnym śladem do <c>bledy.log</c> w folderze konfiguracji; zwraca ścieżkę (null przy błędzie zapisu).</summary>
    public static string? LogError(Exception ex) => ErrorLog.Write(ex);

    /// <summary>Ponowne uruchomienie (zmiana języka): <c>--po-restarcie &lt;pid&gt;</c> - poczekaj, aż stary proces się zakończy.</summary>
    public const string RestartFlag = "--po-restarcie";

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        L.Init(null); // do wczytania konfiguracji język systemu (komunikaty błędów, domyślny obszar roboczy)

        // Błędy poza wątkiem okna: ślad do bledy.log (proces może się i tak zakończyć, ale zostaje zapis).
        AppDomain.CurrentDomain.UnhandledException += (_, a) =>
        {
            if (a.ExceptionObject is Exception ex) ErrorLog.Write(ex, "wątek w tle");
        };
        TaskScheduler.UnobservedTaskException += (_, a) =>
        {
            ErrorLog.Write(a.Exception, "nieobserwowane zadanie");
            a.SetObserved();
        };

        DispatcherUnhandledException += (_, args) =>
        {
            // Pełny ślad do pliku: sam komunikat (np. „Wartość zero parametru Hwnd…”) nie mówi, skąd błąd.
            var log = LogError(args.Exception);
            MessageBox.Show("Nieoczekiwany błąd:\n\n" + args.Exception.Message + (log != null ? $"\n\nSzczegóły: {log}" : ""),
                "Explorer3000", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        var args = e.Args;
        int restart = Array.FindIndex(args, a => a == RestartFlag);
        if (restart >= 0)
        {
            if (restart + 1 < args.Length && int.TryParse(args[restart + 1], out var pid))
            {
                try { System.Diagnostics.Process.GetProcessById(pid).WaitForExit(20000); }
                catch { } // już się zakończył
            }
            args = args.Where((_, i) => i != restart && i != restart + 1).ToArray();
        }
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
        L.Init(Config.Language);
        Explorer3000.Models.FileItem.ShowExtensions = Config.ShowExtensions;
        Config.LastPersistentActive = Config.ActiveWorkspace;

        AnalysisWorker.Instance.Inspector = new WindowsInspector();
        AnalysisWorker.Instance.Config = () => Config;
        AnalysisWorker.Instance.LowerThreadPriority = WindowsThreads.EnterBackgroundMode;
        ThemeService.Apply(Config.ThemeMode);
        Hosts = HostsStore.Load();
        SetupRemote();
        MigrateConnections();
        Hosts.Changed += () => Dispatcher.InvokeAsync(MigrateConnections); // zablokowana baza: po odblokowaniu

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

    static bool _migrating;

    /// <summary>
    /// Połączenia z config.json (sprzed sekcji „Hosty”) do bazy hostów. Config jest czyszczony dopiero po udanym
    /// zapisie bazy; przy błędzie połączenia zostają w config.json i działają dalej (następna próba przy starcie).
    /// </summary>
    static void MigrateConnections()
    {
        if (_migrating || Hosts.IsLocked || Config.RemoteConnections.Count == 0) return;
        _migrating = true;
        try { HostsMigration.Run(Hosts, Config, () => ConfigService.Save(Config)); }
        catch { }
        finally { _migrating = false; }
    }

    /// <summary>Połączenia SFTP/FTP/FTPS: hasła w Menedżerze poświadczeń, pytania (klucz hosta, certyfikat, hasło) w oknach na wątku UI.</summary>
    void SetupRemote()
    {
        Remote.Secrets = HostsVaultUi.Install(new CredentialStore()); // przy haśle głównym hasła w zaszyfrowanej bazie hostów
        HostLaunch.Install(); // własne rodzaje połączeń (Programy połączeń) widoczne dla Core
        // Połączenia z bazy hostów; te z config.json tylko do czasu przeniesienia (np. baza zablokowana).
        Remote.Connections = () =>
        {
            var hosts = Hosts.Connections;
            var old = Config.RemoteConnections;
            return old.Count == 0 ? hosts : hosts.Concat(old.ToArray()).ToList();
        };
        Remote.ConnectionChanged = c => Dispatcher.Invoke(() =>
        {
            if (Config.RemoteConnections.Contains(c)) ConfigService.Save(Config);
            else if (!Hosts.IsLocked)
            {
                try { Hosts.Save(); }
                catch { } // klucz serwera zostaje w pamięci; zapisze go następna zmiana bazy
            }
        });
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
