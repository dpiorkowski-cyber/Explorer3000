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
                // Jasny jak WPF-UI: tło #F3F3F3, karty (Look.Card) wychodzą #FBFBFB.
                [ThemeVariant.Light] = new ColorPaletteResources
                {
                    Accent = accent,
                    RegionColor = Color.Parse("#F3F3F3"),
                    AltHigh = Color.Parse("#FFF3F3F3"),
                    AltMediumHigh = Color.Parse("#CCF3F3F3"),
                    AltMedium = Color.Parse("#99F3F3F3"),
                    AltMediumLow = Color.Parse("#66F3F3F3"),
                    AltLow = Color.Parse("#33F3F3F3"),
                },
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

        AddWindowsLook();
        // Nagłówki kolumn jak w wersji Windows: rozmiar tekstu listy, bez pogrubienia.
        Styles.Add(new Style(x => x.OfType<Avalonia.Controls.DataGridColumnHeader>())
        {
            Setters =
            {
                new Setter(Avalonia.Controls.Primitives.TemplatedControl.FontSizeProperty, 14.0),
                new Setter(Avalonia.Controls.Primitives.TemplatedControl.FontWeightProperty, FontWeight.Normal),
            },
        });
        ActualThemeVariantChanged += (_, _) => Look.ApplyTheme(ActualThemeVariant == ThemeVariant.Dark);
        Look.ApplyTheme(ActualThemeVariant == ThemeVariant.Dark);
    }

    /// <summary>
    /// Kontrolki jak w wersji Windows (WPF-UI 3): przyciski i pola to delikatna jasna warstwa na karcie
    /// (ControlFillColorDefault), ramka prawie niewidoczna, zaokrąglenie 4 px, nagłówek tabeli bez własnego tła.
    /// Wartości z motywów WPF-UI (Dark.xaml / Light.xaml).
    /// </summary>
    void AddWindowsLook()
    {
        static SolidColorBrush B(string c) => new(Color.Parse(c));
        ResourceDictionary Theme(bool dark) => new()
        {
            ["ButtonBackground"] = B(dark ? "#0FFFFFFF" : "#B3FFFFFF"),
            ["ButtonBackgroundPointerOver"] = B(dark ? "#15FFFFFF" : "#80F9F9F9"),
            ["ButtonBackgroundPressed"] = B(dark ? "#08FFFFFF" : "#4DF9F9F9"),
            ["ButtonBackgroundDisabled"] = B(dark ? "#0BFFFFFF" : "#4DF9F9F9"),
            ["ButtonBorderBrush"] = B(dark ? "#12FFFFFF" : "#0F000000"),
            ["ButtonBorderBrushPointerOver"] = B(dark ? "#12FFFFFF" : "#0F000000"),
            ["ButtonBorderBrushPressed"] = B(dark ? "#12FFFFFF" : "#0F000000"),
            ["TextControlBackground"] = B(dark ? "#0FFFFFFF" : "#B3FFFFFF"),
            ["TextControlBackgroundPointerOver"] = B(dark ? "#15FFFFFF" : "#80F9F9F9"),
            ["TextControlBackgroundFocused"] = B(dark ? "#1F1F1F" : "#FFFFFF"),
            ["TextControlBorderBrush"] = B(dark ? "#12FFFFFF" : "#0F000000"),
            ["TextControlBorderBrushPointerOver"] = B(dark ? "#18FFFFFF" : "#18000000"),
            ["ComboBoxBackground"] = B(dark ? "#0FFFFFFF" : "#B3FFFFFF"),
            ["ComboBoxBackgroundPointerOver"] = B(dark ? "#15FFFFFF" : "#80F9F9F9"),
            ["ComboBoxBorderBrush"] = B(dark ? "#12FFFFFF" : "#0F000000"),
            ["DataGridColumnHeaderBackgroundBrush"] = Brushes.Transparent,
            ["DataGridColumnHeaderForegroundBrush"] = B(dark ? "#FFFFFF" : "#1B1B1B"),
        };
        Resources.ThemeDictionaries[ThemeVariant.Dark] = Theme(true);
        Resources.ThemeDictionaries[ThemeVariant.Light] = Theme(false);
        Resources["ControlCornerRadius"] = new CornerRadius(4);
        Resources["OverlayCornerRadius"] = new CornerRadius(8);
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

    bool showingError;

    // Błąd w wątku okna: zapis do bledy.log i komunikat ze ścieżką, a program działa dalej (jak na Windows).
    void OnUiException(object? sender, Avalonia.Threading.DispatcherUnhandledExceptionEventArgs e)
    {
        string? log = ErrorLog.Write(e.Exception);
        e.Handled = true;
        if (showingError) return; // błąd w trakcie pokazywania komunikatu: tylko zapis
        var owner = (ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows
            .FirstOrDefault(w => w.IsVisible && w.IsActive)
            ?? (ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows.FirstOrDefault(w => w.IsVisible);
        if (owner == null) return;
        showingError = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                await Dialogs.Info(owner, "Explorer3000",
                    log != null
                        ? L.T($"Nieoczekiwany błąd:\n\n{e.Exception.Message}\n\nSzczegóły: {log}")
                        : L.T($"Nieoczekiwany błąd:\n\n{e.Exception.Message}"));
            }
            catch { }
            finally { showingError = false; }
        });
    }

    public override void OnFrameworkInitializationCompleted()
    {
        Avalonia.Threading.Dispatcher.UIThread.UnhandledException += OnUiException;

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
        // Przy okazji sprząta timery bez zadania albo bez terminu (np. po przerwanym zapisie harmonogramu).
        // Okno administratora: harmonogram, praca w tle i kreator należą do użytkownika, nie do roota.
        if (AdminMode.Active)
        {
            Config.FirstRunDone = true;
            Config.RunInBackground = false;
            jobs.Clear();
        }
        // Instancja z osobną konfiguracją (EXPLORER3000_CONFIG_DIR) nie zna zadań użytkownika - nic nie rusza.
        if (jobs.Count > 0 && !ConfigService.IsIsolated)
            Task.Run(() =>
            {
                Explorer3000.Linux.Services.SyncScheduler.MigrateFromCron(jobs);
                // Zadania uruchamiające inny plik (wersja testowa, usunięty folder) - na pakiet albo na ten, jeśli nowszy.
                Explorer3000.Linux.Services.SyncScheduler.Retarget(jobs);
            });

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // Zamykaniem steruje okno: w trybie pracy w tle zamknięcie je chowa, a program kończy "Zakończ" z zasobnika.
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var window = new MainWindow();
            SetupRemote(desktop, window);
            window.Closed += (_, _) => desktop.Shutdown();
            bool hidden = Program.BackgroundStart && Program.StartupPath == null && Config.RunInBackground;
            if (!hidden) desktop.MainWindow = window; // MainWindow lifetime pokazuje przy starcie
            if (!AdminMode.Active)
            {
                window.StartBackgroundServices();
                ShareUi.StartAuto(); // tylko udostępnienia z „uruchamiaj razem z Explorer3000”
                desktop.Exit += (_, _) => ShareUi.StopAll();
            }
            window.Opened += (_, _) =>
            {
                if (Program.StartupPath != null) window.OpenExternal(Program.StartupPath);
            };
            if (!AdminMode.Active)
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
    static MainWindow? _main;

    /// <summary>Po przywróceniu ustawień z pełnej kopii: ponowne uruchomienie (zapis konfiguracji jest już wstrzymany).</summary>
    public static void RestartAfterRestore() => _main?.RestartApplication();

    static void SetupRemote(IClassicDesktopStyleApplicationLifetime desktop, MainWindow main)
    {
        Remote.Secrets = HostsVaultUi.Install(new SecretToolStore()); // przy haśle głównym hasła w zaszyfrowanej bazie hostów
        Explorer3000.Services.Sync.SyncBackups.Secrets = new SecretToolStore(); // hasła repozytoriów restic: zawsze magazyn systemu (harmonogram nie zna hasła głównego)
        HostLaunch.Install(); // własne rodzaje połączeń (Programy połączeń) widoczne dla Core
        // Hasła udostępnionych folderów tam, gdzie hasła hostów; pełna kopia (eksport, kopie zapasowe) zawiera config.json.
        Explorer3000.Services.Sharing.ShareManager.Secrets = Remote.Secrets;
        HostsVault.ProgramConfig = () => Config;
        _main = main;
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
