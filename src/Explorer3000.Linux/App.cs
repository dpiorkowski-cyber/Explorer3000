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

    /// <summary>Ikona programu (explorer3000.png obok programu); null, gdy pliku nie ma.</summary>
    public static WindowIcon? AppIcon { get; } = File.Exists(Path.Combine(AppContext.BaseDirectory, "explorer3000.png"))
        ? new WindowIcon(Path.Combine(AppContext.BaseDirectory, "explorer3000.png"))
        : null;

    public override void Initialize()
    {
        // Każde okno (raporty, „Co nowego”, okna dialogowe) z ikoną programu zamiast domyślnej - wcześniej miało ją tylko okno główne.
        Window.WindowOpenedEvent.AddClassHandler<Window>((w, _) => w.Icon ??= AppIcon);
        TipsUnderPointer.Register();
        // Avalonia podpisuje Enter jako „Return”, a paleta, skróty klawiszowe i pomoc mówią „Enter”.
        Avalonia.Controls.Primitives.TemplatedControl.TemplateAppliedEvent.AddClassHandler<MenuItem>((item, e) =>
        {
            if (item.InputGesture is { Key: Avalonia.Input.Key.Enter } && e.NameScope.Find("PART_InputGestureText") is TextBlock { Text: { } shown } label)
                label.Text = shown.Replace("Return", "Enter");
        });
        // Kolory kontrolek (przyciski, pola, menu, listy) z motywu programu; zmienia je ApplyColors.
        _fluent = FluentColors.Create(ThemeColors.Palette((ColorTheme?)null, dark: true), ThemeColors.Palette((ColorTheme?)null, dark: false));
        Styles.Add(_fluent);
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

        Resources["ControlCornerRadius"] = new CornerRadius(4);
        Resources["OverlayCornerRadius"] = new CornerRadius(8);
        Resources["DataGridSortIconMinWidth"] = 0.0; // strzałkę sortowania rysuje GridSort; pusty zapas motywu ucinał nagłówki kolumn
        Resources["FlyoutThemeMaxWidth"] = 640.0; // z domyślnym 456 menu ucinało dłuższe pozycje bez wielokropka
        // Nagłówki kolumn jak w wersji Windows: rozmiar tekstu listy, bez pogrubienia.
        Styles.Add(new Style(x => x.OfType<Avalonia.Controls.DataGridColumnHeader>())
        {
            Setters =
            {
                new Setter(Avalonia.Controls.Primitives.TemplatedControl.FontSizeProperty, 14.0),
                new Setter(Avalonia.Controls.Primitives.TemplatedControl.FontWeightProperty, FontWeight.Normal),
            },
        });
        // Tekst dłuższy niż kolumna kończy się wielokropkiem (domyślnie urywał się w pół litery), a całość pokazuje dymek.
        Styles.Add(new Style(x => x.OfType<Avalonia.Controls.DataGridCell>().Descendant().OfType<TextBlock>()) { Setters = { new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis) } });
        Steady.ShowCutTexts();
        // Zaznaczenie w polach ma kolor główny, a tekst zostawał ciemny: w jasnym wyglądzie nie dało się go przeczytać.
        Styles.Add(new Style(x => x.OfType<TextBox>()) { Setters = { new Setter(TextBox.SelectionForegroundBrushProperty, Look.OnAccent) } });
        Styles.Add(new Style(x => x.OfType<SelectableTextBlock>()) { Setters = { new Setter(SelectableTextBlock.SelectionForegroundBrushProperty, Look.OnAccent) } });
        // „Usuń trwale”: czerwony przycisk zostaje dla tego, czego nie da się cofnąć (klasa „danger”).
        foreach (var (state, opacity) in new[] { ("", 1.0), (":pointerover", 0.88), (":pressed", 0.76) })
        {
            Styles.Add(new Style(x => (state.Length == 0 ? x.OfType<Button>().Class("danger") : x.OfType<Button>().Class("danger").Class(state)).Template().OfType<Avalonia.Controls.Presenters.ContentPresenter>())
            {
                Setters =
                {
                    new Setter(Avalonia.Controls.Presenters.ContentPresenter.BackgroundProperty, Look.AdminBar),
                    new Setter(Avalonia.Controls.Presenters.ContentPresenter.BorderBrushProperty, Look.AdminBar),
                    new Setter(Avalonia.Controls.Presenters.ContentPresenter.ForegroundProperty, Look.OnAdminBar),
                    new Setter(Visual.OpacityProperty, opacity),
                },
            });
        }
        ActualThemeVariantChanged += (_, _) => Look.ApplyTheme(PaletteOf(_colors, IsDark));
        ApplyColors(null); // ustawień jeszcze nie ma
    }

    FluentTheme _fluent = null!;
    ColorTheme? _colors;

    public static bool IsDark => Current?.ActualThemeVariant == ThemeVariant.Dark;

    /// <summary>
    /// Motyw kolorów w całym programie, także w otwartych oknach (null = domyślny). Nie zapisuje ustawień:
    /// okno „Kolory programu” pokazuje tak zmiany na próbę.
    /// </summary>
    public static void ApplyColors(ColorTheme? theme, WindowBackground? background = null)
    {
        if (Current is not App app) return;
        app._colors = theme;
        Background = background ?? WindowBackground.Of(theme);
        ColorsChanging?.Invoke();
        FluentColors.Apply(app, app._fluent, PaletteOf(theme, dark: true), PaletteOf(theme, dark: false));
        Look.ApplyTheme(PaletteOf(theme, IsDark));
    }

    static ThemePalette PaletteOf(ColorTheme? theme, bool dark) => ThemeColors.Palette(theme, dark, Style, Background);

    /// <summary>Co jest teraz w tle głównego okna. Rysuje je <see cref="BackgroundLayer"/>.</summary>
    internal static WindowBackground Background { get; private set; } = WindowBackground.Empty;

    /// <summary>Własny obrazek użytkownika, którego nie udało się wczytać: okno wygląda tak, jakby go nie wybrano.</summary>
    internal static string? UnreadablePicture { get; private set; }

    internal static void SetUnreadablePicture(string? path)
    {
        if (UnreadablePicture == path) return;
        UnreadablePicture = path;
        ApplyColors();
    }

    /// <summary>Zmienił się tylko układ albo przyciemnienie: kolorów nie trzeba nakładać od nowa.</summary>
    internal static void UpdateBackground() => Background = WindowBackground.Of(Config, ThemeColors.Find(Config, Config.ColorTheme), UnreadablePicture);

    /// <summary>Plik style.css z kolorami użytkownika. Null w oknie administratora: root nie bierze niczego z plików użytkownika.</summary>
    public static UserStyleFile? StyleFile { get; private set; }

    static UserStyle Style => StyleFile?.Style ?? UserStyle.None;

    /// <summary>Zmienia się motyw albo plik style.css: okno „Kolory programu” odświeża swoją listę.</summary>
    public static event Action? ColorsChanging;

    /// <summary>Kolory z ustawień i ze style.css, odświeżane po zmianie tego pliku.</summary>
    static void InitColors()
    {
        if (!AdminMode.Active) StyleFile = new UserStyleFile(() => Avalonia.Threading.Dispatcher.UIThread.Post(() => ApplyColors((Current as App)?._colors, Background)));
        ApplyColors();
        ApplyTheme(Config.ThemeMode);
    }

    /// <summary>Kolory wybrane w ustawieniach.</summary>
    public static void ApplyColors()
    {
        var theme = ThemeColors.Find(Config, Config.ColorTheme);
        // Okno administratora nie wczytuje plików użytkownika, których nie potrzebuje.
        ApplyColors(theme, AdminMode.Active ? WindowBackground.Of(theme) : WindowBackground.Of(Config, theme, UnreadablePicture));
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
                // Aktualizacja w terminalu przy otwartym programie: treść błędu nic nie mówi, pomaga tylko ponowne uruchomienie.
                if (LinuxUpdates.ReplacedWhileRunning
                    && (ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows.OfType<MainWindow>().FirstOrDefault() is { } main)
                {
                    if (await Dialogs.Choose(owner, "Explorer3000",
                            L.T("Program został zaktualizowany, gdy był otwarty. To okno działa jeszcze w starej wersji i część funkcji w nim zawodzi, tak jak teraz. Uruchom program ponownie, a wszystko wróci do normy."),
                            L.T("Uruchom ponownie"), L.T("Później")) == 0)
                        main.RestartApplication();
                    return;
                }
                if (await Dialogs.Choose(owner, "Explorer3000",
                        log != null
                            ? L.T($"Nieoczekiwany błąd:\n\n{e.Exception.Message}\n\nSzczegóły: {log}")
                            : L.T($"Nieoczekiwany błąd:\n\n{e.Exception.Message}"),
                        "OK", L.T("Zgłoś błąd…")) == 1)
                    new BugReportWindow().Show(owner);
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
            InitColors();
            Explorer3000.Linux.Services.Portal.PortalHost.OnUiReady();
            base.OnFrameworkInitializationCompleted();
            return;
        }
        Config = ConfigService.Load();
        if (ThemeStore.TakeOver(Config)) ConfigService.Save(Config);
        Explorer3000.Models.FileItem.ShowExtensions = Config.ShowExtensions;
        Config.LastPersistentActive = Config.ActiveWorkspace;
        InitColors();

        AnalysisWorker.Instance.Inspector = new LinuxInspector();
        AnalysisWorker.Instance.Config = () => Config;
        Hosts = HostsStore.Load();

        // Harmonogram synchronizacji z crona na timery systemd (nadrabianie terminów); w tle, bo woła procesy.
        var jobs = Config.SyncJobs.ToList();
        var newerJobs = Config.NewerSyncJobIds;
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
                Explorer3000.Linux.Services.SyncScheduler.MigrateFromCron(jobs, newerJobs);
                // Zadania uruchamiające inny plik (wersja testowa, usunięty folder) - na pakiet albo na ten, jeśli nowszy.
                Explorer3000.Linux.Services.SyncScheduler.Retarget(jobs);
            });

        if (!AdminMode.Active) Task.Run(TempFiles.CleanUp); // pliki robocze po przerwanej pracy i stare wypakowane z archiwów

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // Zamykaniem steruje okno: w trybie pracy w tle zamknięcie je chowa, a program kończy "Zakończ" z zasobnika.
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            // Połączenia z bazy hostów (te z config.json tylko do czasu przeniesienia, np. baza zablokowana) - przed
            // oknem: przywracany panel z adresem sftp:// szuka swojego połączenia już przy tworzeniu okna.
            Remote.Connections = () =>
            {
                var hosts = Hosts.Connections;
                var old = Config.RemoteConnections;
                return old.Count == 0 ? hosts : hosts.Concat(old.ToArray()).ToList();
            };
            var window = new MainWindow();
            ScreenAreas.Watch(window);
            SetupRemote(desktop, window);
            ReportStorageProblems(window);
            window.Closed += (_, _) => desktop.Shutdown();
            bool hidden = Program.BackgroundStart && Program.StartupPath == null && Config.RunInBackground;
            if (!hidden) desktop.MainWindow = window; // MainWindow lifetime pokazuje przy starcie
            if (!AdminMode.Active)
            {
                window.StartBackgroundServices();
                ShareUi.StartAuto(); // tylko udostępnienia z „uruchamiaj razem z Explorer3000”
                desktop.Exit += (_, _) => ShareUi.StopAll();
                NativeWayland.AfterStart(Config, confirm => desktop.Exit += (_, _) => confirm());
            }
            bool sharedDone = false;
            window.Opened += (_, _) =>
            {
                if (Program.StartupPath != null) Open(Program.StartupPath);
                if (!sharedDone) SharedSettingsUi.OnStart(); // wspólne ustawienia drugiego komputera
                sharedDone = true;
            };
            if (!AdminMode.Active)
                SingleInstance.StartServer(message =>
                    Avalonia.Threading.Dispatcher.UIThread.Post(() => Open(message)));

            void Open(string message)
            {
                if (JobNotice.JobIdFromMessage(message) is not { } id) window.OpenExternal(message);
                else if (Config.SyncJobs.FirstOrDefault(j => j.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) is { } job) ReportWindow.ShowLog(job);
                else window.OpenExternal("");
            }
        }
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// Ustawienia albo baza hostów nie dały się wczytać (program ma wtedy domyślne / pustą listę) albo nie dają się
    /// zapisać: komunikat, żeby nie wyglądało to na zniknięcie danych.
    /// </summary>
    static void ReportStorageProblems(MainWindow window)
    {
        ConfigService.SaveFailed += message => Avalonia.Threading.Dispatcher.UIThread.Post(() => Ops?.Warn(message));
        var problems = string.Join("\n\n", new[] { ConfigService.LoadProblem, Hosts.LoadProblem }.Where(p => p != null));
        if (problems.Length == 0) return;
        bool shown = false;
        window.Opened += async (_, _) =>
        {
            if (shown) return;
            shown = true;
            await Dialogs.Info(window, "Explorer3000", problems);
        };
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
        UpdateAccess.Secrets = new SecretToolStore(); // token do wersji testowych: też zawsze magazyn systemu
        HostLaunch.Install(); // własne rodzaje połączeń (Programy połączeń) widoczne dla Core
        // Hasła udostępnionych folderów tam, gdzie hasła hostów; pełna kopia (eksport, kopie zapasowe) zawiera config.json.
        Explorer3000.Services.Sharing.ShareManager.Secrets = Remote.Secrets;
        Explorer3000.Services.Sharing.HttpsShareServer.Thumbnailer = ShareThumbnailer.Make; // widok na telewizor
        HostsVault.ProgramConfig = () => Config;
        _main = main;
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
