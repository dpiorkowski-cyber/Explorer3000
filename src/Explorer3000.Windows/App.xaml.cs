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

    /// <summary>Wylogowanie albo wyłączanie Windows: bez instalacji aktualizacji „przy zamknięciu”.</summary>
    public static bool SessionEnded { get; set; }

    /// <summary>Dopisuje wyjątek z pełnym śladem do <c>bledy.log</c> w folderze konfiguracji; zwraca ścieżkę (null przy błędzie zapisu).</summary>
    public static string? LogError(Exception ex) => ErrorLog.Write(ex);

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ConfigService.InitLanguage(); // przed pierwszym tekstem, także w trybach bez okna

        ErrorLog.Watch();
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
            args.Handled = true;
            var text = log != null
                ? L.T($"Nieoczekiwany błąd:\n\n{args.Exception.Message}\n\nSzczegóły: {log}")
                : L.T($"Nieoczekiwany błąd:\n\n{args.Exception.Message}");
            if (MessageBox.Show(text + "\n\n" + L.T("Otworzyć okno zgłoszenia błędu?"), "Explorer3000",
                    MessageBoxButton.YesNo, MessageBoxImage.Error, MessageBoxResult.No) == MessageBoxResult.Yes)
            {
                var report = new Dialogs.BugReportDialog();
                if (MainWindow is { IsVisible: true } main) report.Owner = main; // błąd mógł być jeszcze przed oknem głównym
                report.Show();
            }
        };

        _ = Task.Run(TempFiles.CleanUp); // pliki robocze po przerwanej pracy i stare wypakowane z archiwów

        var args = SingleInstance.LeaveStartDirectory(e.Args); // programy po samej nazwie nie z folderu startowego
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
            catch (Exception ex)
            {
                ErrorLog.Write(ex, L.T("synchronizacja z harmonogramu"));
                code = 1;
            }
            Shutdown(code);
            return;
        }

        // Wylogowanie / zamknięcie przez instalator (Restart Manager): nie chowaj okna, tylko zakończ.
        SessionEnding += (_, _) =>
        {
            IsExiting = true;
            SessionEnded = true;
        };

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
        if (ThemeStore.TakeOver(Config)) ConfigService.Save(Config);
        Explorer3000.Models.FileItem.ShowExtensions = Config.ShowExtensions;
        Config.LastPersistentActive = Config.ActiveWorkspace;

        AnalysisWorker.Instance.Inspector = new WindowsInspector();
        AnalysisWorker.Instance.Config = () => Config;
        AnalysisWorker.Instance.LowerThreadPriority = WindowsThreads.EnterBackgroundMode;
        ThemeService.Init(Config);
        Controls.Steady.ShowCutTexts();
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
        var newerJobs = Config.NewerSyncJobIds;
        if (syncJobs.Count > 0 && !ConfigService.IsIsolated)
        {
            var thread = new Thread(() =>
            {
                SyncScheduler.CleanOrphans(syncJobs, newerJobs);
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
        ReportStorageProblems();
        window.StartBackgroundServices();
        ShareUi.StartAuto(); // tylko udostępnienia z „uruchamiaj razem z Explorer3000”
        SharedSettingsUi.OnStart(); // wspólne ustawienia drugiego komputera

        SingleInstance.StartServer(message => window.Dispatcher.InvokeAsync(() => window.OpenExternal(message)));
    }

    /// <summary>
    /// Ustawienia albo baza hostów nie dały się wczytać (program ma wtedy domyślne / pustą listę) albo nie dają się
    /// zapisać: komunikat, żeby nie wyglądało to na zniknięcie danych.
    /// </summary>
    void ReportStorageProblems()
    {
        static void Warn(string text)
        {
            if (Current.MainWindow is { IsVisible: true } w) MessageBox.Show(w, text, "Explorer3000", MessageBoxButton.OK, MessageBoxImage.Warning);
            else MessageBox.Show(text, "Explorer3000", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        ConfigService.SaveFailed += message => Dispatcher.InvokeAsync(() => Warn(message));
        var problems = string.Join("\n\n", new[] { ConfigService.LoadProblem, Hosts.LoadProblem }.Where(p => p != null));
        if (problems.Length > 0) Dispatcher.InvokeAsync(() => Warn(problems));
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
        UpdateAccess.Secrets = new CredentialStore(); // token do wersji testowych: też zawsze magazyn systemu
        HostLaunch.Install(); // własne rodzaje połączeń (Programy połączeń) widoczne dla Core
        // Hasła udostępnionych folderów tam, gdzie hasła hostów; pełna kopia (eksport, kopie zapasowe) zawiera config.json.
        Services.Sharing.ShareManager.Secrets = Remote.Secrets;
        HostsVault.ProgramConfig = () => Config;
        ShareUi.Install();
        Services.Sharing.HttpsShareServer.Thumbnailer = ShareThumbnailer.Make; // widok na telewizor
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
        bool Trust(Dialogs.DialogBase w)
        {
            w.Owner = Owner();
            return w.ShowDialog() == true;
        }
        Remote.ConfirmHostKey = q => Dispatcher.Invoke(() => Trust(Dialogs.TrustDialog.For(q)));
        Remote.ConfirmCertificate = q => Dispatcher.Invoke(() => Trust(Dialogs.TrustDialog.For(q)));
        Remote.AskSecret = q => Dispatcher.Invoke(() =>
        {
            var dlg = new Dialogs.SecretDialog(q) { Owner = Owner() };
            return dlg.ShowDialog() == true ? dlg.Answer : null;
        });
    }
}
