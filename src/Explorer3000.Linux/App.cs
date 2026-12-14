using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Explorer3000.Linux.Services;
using Explorer3000.Linux.Ui;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux;

public sealed class App : Application
{
    public static AppConfig Config { get; private set; } = null!;
    public static Ops Ops { get; set; } = null!;

    /// <summary>Baza hostów (hosts.json albo zaszyfrowany hosts.e3k); zaszyfrowana startuje zablokowana.</summary>
    public static HostsStore Hosts { get; private set; } = null!;

    public override void Initialize()
    {
        var accent = Color.Parse("#007063");
        var accentDark = Color.Parse("#12907F");
        Styles.Add(new FluentTheme
        {
            Palettes =
            {
                [ThemeVariant.Light] = new ColorPaletteResources { Accent = accent },
                // Ciemny jak w wersji Windows (WPF-UI: tło aplikacji #202020). Fluent w Avalonii ma tu czystą czerń
                // (AltHigh #000000) - za ostry kontrast z kartami paneli. Warstwy „Alt” to ta sama barwa z przezroczystością.
                [ThemeVariant.Dark] = new ColorPaletteResources
                {
                    Accent = accentDark,
                    RegionColor = Color.Parse("#202020"),
                    AltHigh = Color.Parse("#FF202020"),
                    AltMediumHigh = Color.Parse("#CC202020"),
                    AltMedium = Color.Parse("#99202020"),
                    AltMediumLow = Color.Parse("#66202020"),
                    AltLow = Color.Parse("#33202020"),
                },
            },
        });
        Styles.Add(new StyleInclude(new Uri("avares://explorer3000/"))
        {
            Source = new Uri("avares://Avalonia.Controls.DataGrid/Themes/Fluent.xaml"),
        });
        // Bez ramek "bieżącej komórki" (CurrencyVisual przy :current, FocusVisual przy :focus) -
        // zaznaczenie wiersza wystarcza (jak w Eksploratorze). Nazwy z szablonu DataGridCell w Themes/Fluent.xaml.
        // Opacity, a nie IsVisible: motyw włącza IsVisible stylem z pseudoklasą (^:focus), który ma wyższy
        // priorytet niż nasz styl bez pseudoklasy. Opacity motyw nie ustawia. Przy RowHeight 28 i MinHeight 32
        // ramka była ucięta z góry i z dołu, więc widać było tylko pionowe kreski.
        foreach (var name in new[] { "FocusVisual", "CurrencyVisual" })
        {
            Styles.Add(new Style(x => x.OfType<Avalonia.Controls.DataGridCell>().Template().Name(name))
            {
                Setters = { new Setter(Visual.OpacityProperty, 0.0) },
            });
        }
    }

    public static void ApplyTheme(string mode)
    {
        if (Current == null) return;
        Current.RequestedThemeVariant = mode switch
        {
            "Light" => ThemeVariant.Light,
            "Dark" => ThemeVariant.Dark,
            _ => ThemeVariant.Default,
        };
    }

    public override void OnFrameworkInitializationCompleted()
    {
        // Proces okna otwierania i zapisu (--portal): bez głównego okna, konfiguracja tylko do odczytu.
        if (Explorer3000.Linux.Services.Portal.PortalHost.Active)
        {
            Config = Explorer3000.Linux.Services.Portal.PortalHost.Config;
            ApplyTheme(Config.ThemeMode);
            Explorer3000.Linux.Services.Portal.PortalHost.OnUiReady();
            base.OnFrameworkInitializationCompleted();
            return;
        }
        Config = ConfigService.Load();
        Explorer3000.Models.FileItem.ShowExtensions = Config.ShowExtensions;
        Config.LastPersistentActive = Config.ActiveWorkspace;
        ApplyTheme(Config.ThemeMode);

        AnalysisWorker.Instance.Inspector = new LinuxInspector();
        AnalysisWorker.Instance.Config = () => Config;
        Hosts = HostsStore.Load();

        // Harmonogram synchronizacji z crona na timery systemd (nadrabianie terminów); w tle, bo woła procesy.
        var jobs = Config.SyncJobs.ToList();
        if (jobs.Any(j => j.IsScheduled))
            Task.Run(() => Explorer3000.Linux.Services.SyncScheduler.MigrateFromCron(jobs));

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // Zamykaniem steruje okno: w trybie pracy w tle zamknięcie je chowa, a program kończy "Zakończ" z zasobnika.
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var window = new MainWindow();
            SetupRemote(desktop, window);
            window.Closed += (_, _) => desktop.Shutdown();
            bool hidden = Program.BackgroundStart && Program.StartupPath == null && Config.RunInBackground;
            if (!hidden) desktop.MainWindow = window; // MainWindow lifetime pokazuje przy starcie
            window.StartBackgroundServices();
            window.Opened += (_, _) =>
            {
                if (Program.StartupPath != null) window.OpenExternal(Program.StartupPath);
            };
            SingleInstance.StartServer(message =>
                Avalonia.Threading.Dispatcher.UIThread.Post(() => window.OpenExternal(message)));
        }
        base.OnFrameworkInitializationCompleted();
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

    /// <summary>
    /// Połączenia SFTP/FTP/FTPS: hasła w Secret Service (secret-tool), pytania (klucz hosta, certyfikat, hasło) w oknach na wątku UI.
    /// Pytania przychodzą z wątku łączenia, który czeka na odpowiedź; wątek UI w tym czasie nie jest zablokowany.
    /// </summary>
    static void SetupRemote(IClassicDesktopStyleApplicationLifetime desktop, MainWindow main)
    {
        Remote.Secrets = HostsVaultUi.Install(new SecretToolStore()); // przy haśle głównym hasła w zaszyfrowanej bazie hostów
        HostLaunch.Install(); // własne rodzaje połączeń (Programy połączeń) widoczne dla Core
        // Połączenia z bazy hostów; te z config.json tylko do czasu przeniesienia (np. baza zablokowana).
        Remote.Connections = () =>
        {
            var hosts = Hosts.Connections;
            var old = Config.RemoteConnections;
            return old.Count == 0 ? hosts : hosts.Concat(old.ToArray()).ToList();
        };
        Remote.ConnectionChanged = c => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (Config.RemoteConnections.Contains(c)) ConfigService.Save(Config);
            else if (!Hosts.IsLocked)
            {
                try { Hosts.Save(); }
                catch { } // klucz serwera zostaje w pamięci; zapisze go następna zmiana bazy
            }
        });
        MigrateConnections();
        Hosts.Changed += () => Avalonia.Threading.Dispatcher.UIThread.Post(MigrateConnections); // zablokowana baza: po odblokowaniu
        Window Owner() => desktop.Windows.FirstOrDefault(w => w.IsActive) ?? main;
        Remote.ConfirmHostKey = q => Avalonia.Threading.Dispatcher.UIThread
            .InvokeAsync(() => Dialogs.TrustHostKey(Owner(), q)).GetAwaiter().GetResult();
        Remote.ConfirmCertificate = q => Avalonia.Threading.Dispatcher.UIThread
            .InvokeAsync(() => Dialogs.TrustCertificate(Owner(), q)).GetAwaiter().GetResult();
        Remote.AskSecret = q => Avalonia.Threading.Dispatcher.UIThread
            .InvokeAsync(() => Dialogs.AskSecret(Owner(), q, SecretToolStore.Available)).GetAwaiter().GetResult();
    }
}
