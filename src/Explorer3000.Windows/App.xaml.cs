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

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ConfigService.InitLanguage(); // przed pierwszym tekstem, także w trybach bez okna

        // Błędy poza wątkiem okna: ślad do bledy.log (proces może się i tak zakończyć, ale zostaje zapis).
        AppDomain.CurrentDomain.UnhandledException += (_, a) =>
        {
            if (a.ExceptionObject is Exception ex) ErrorLog.Write(ex, L.T("wątek w tle"));
        };
        TaskScheduler.UnobservedTaskException += (_, a) =>
        {
            ErrorLog.Write(a.Exception, L.T("nieobserwowane zadanie"));
            a.SetObserved();
        };

        DispatcherUnhandledException += (_, args) =>
        {
            // Pełny ślad do pliku: sam komunikat (np. „Wartość zero parametru Hwnd…”) nie mówi, skąd błąd.
            var log = LogError(args.Exception);
            MessageBox.Show(log != null
                    ? L.T($"Nieoczekiwany błąd:\n\n{args.Exception.Message}\n\nSzczegóły: {log}")
                    : L.T($"Nieoczekiwany błąd:\n\n{args.Exception.Message}"),
                "Explorer3000", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        _ = Task.Run(Archives.CleanupTemp); // stare pliki wypakowane z archiwów do otwarcia

        var args = e.Args;
        args = SingleInstance.WaitForPreviousInstance(args); // zmiana języka: poprzedni proces jeszcze się zamyka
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
        MigrateConnections();
        Hosts.Changed += () => Dispatcher.InvokeAsync(MigrateConnections); // zablokowana baza: po odblokowaniu

        // Pliki usunięte tuż przed zamknięciem/awarią poprzedniej sesji trafiają teraz do Kosza.
        DeleteService.Instance.CommitLeftoversFromPreviousRun();

        // Zadania harmonogramu uruchamiające inny plik (wersja testowa, usunięty folder) - na zainstalowany program
        // albo na ten, jeśli jest nowszy; wpisy bez zadania w configu - usunięte. W tle: Harmonogram przez COM bywa wolny.
        // Instancja z osobną konfiguracją (EXPLORER3000_CONFIG_DIR) nie zna zadań użytkownika - nic nie rusza.
        var syncJobs = Config.SyncJobs.ToList();
        if (syncJobs.Count > 0 && !ConfigService.IsIsolated)
        {
            var thread = new Thread(() =>
            {
                SyncScheduler.CleanOrphans(syncJobs);
                SyncScheduler.Retarget(syncJobs);
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA); // COM Schedule.Service
            thread.Start();
        }

        var window = new MainWindow();
        MainWindow = window;
        if (background && external == null && Config.RunInBackground)
            new System.Windows.Interop.WindowInteropHelper(window).EnsureHandle(); // okno istnieje, ale ukryte
        else
            window.Show();
        if (external != null) window.OpenExternal(external);
        window.StartBackgroundServices();
        ShareUi.StartAuto(); // tylko udostępnienia z „uruchamiaj razem z Explorer3000”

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

    /// <summary>Po przywróceniu ustawień z pełnej kopii: ponowne uruchomienie (zapis konfiguracji jest już wstrzymany).</summary>
    public static void RestartAfterRestore() => (Current.MainWindow as MainWindow)?.RestartApplication();

    /// <summary>Połączenia SFTP/FTP/FTPS: hasła w Menedżerze poświadczeń, pytania (klucz hosta, certyfikat, hasło) w oknach na wątku UI.</summary>
    void SetupRemote()
    {
        Remote.Secrets = HostsVaultUi.Install(new CredentialStore()); // przy haśle głównym hasła w zaszyfrowanej bazie hostów
        Explorer3000.Services.Sync.SyncBackups.Secrets = new CredentialStore(); // hasła repozytoriów restic: zawsze magazyn systemu (harmonogram nie zna hasła głównego)
        HostLaunch.Install(); // własne rodzaje połączeń (Programy połączeń) widoczne dla Core
        // Hasła udostępnionych folderów tam, gdzie hasła hostów; pełna kopia (eksport, kopie zapasowe) zawiera config.json.
        Services.Sharing.ShareManager.Secrets = Remote.Secrets;
        HostsVault.ProgramConfig = () => Config;
        ShareUi.Install();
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
