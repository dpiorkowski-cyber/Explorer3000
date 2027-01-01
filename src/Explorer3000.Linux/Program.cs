using Avalonia;
using Explorer3000.Linux.Services;
using Explorer3000.Linux.Services.Portal;
using Explorer3000.Services.Portal;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux;

public static class Program
{
    /// <summary>Folder przekazany przy starcie (z menedżera plików, xdg-open, linii poleceń).</summary>
    public static string? StartupPath { get; private set; }

    /// <summary>Start z sesją pulpitu (--w-tle): okno zostaje ukryte, jeśli praca w tle jest włączona.</summary>
    public static bool BackgroundStart { get; private set; }

    [STAThread]
    public static int Main(string[] args)
    {
        args = AdminMode.Prepare(args); // okno administratora (pkexec): ekran i własna konfiguracja, przed wszystkim
        args = SingleInstance.LeaveStartDirectory(args); // przed pierwszym uruchomieniem innego programu
        CursorTheme.Apply(); // przed Avalonią: libXcursor czyta środowisko przy pierwszym kursorze
        ConfigService.InitLanguage(); // przed pierwszym tekstem, także w trybach bez okna (portal, --sync, wiersz poleceń)
        bool Has(string flag) => args.Any(a => a.Equals(flag, StringComparison.OrdinalIgnoreCase));

        ErrorLog.Watch();
        // Błędy poza wątkiem okna (także w trybach bez okna: --sync, portal): ślad do bledy.log, jak na Windows.
        // Proces po nieobsłużonym wyjątku i tak się kończy, ale zostaje zapis do zgłoszenia.
        AppDomain.CurrentDomain.UnhandledException += (_, a) =>
        {
            if (a.ExceptionObject is Exception ex) ErrorLog.Write(ex, L.T("wątek w tle"));
        };
        TaskScheduler.UnobservedTaskException += (_, a) =>
        {
            ErrorLog.Write(a.Exception, L.T("nieobserwowane zadanie"));
            a.SetObserved();
        };

        // Jedna operacja na plikach dla zwykłego okna („Zrób to jako administrator”): bez okna, rozmowa przez wejście i wyjście.
        if (Has(AdminTransfer.Flag)) return AdminMode.Active ? AdminTransfer.Serve(Console.OpenStandardInput(), Console.OpenStandardOutput()) : 1;

        // Diagnostyka: ścieżki i punkty montowania widziane przez aplikację.
        if (Has("--diag"))
        {
            Console.WriteLine($"Profile   = {KnownPaths.Profile}");
            Console.WriteLine($"Downloads = {KnownPaths.Downloads}");
            Console.WriteLine($"Documents = {KnownPaths.Documents}");
            Console.WriteLine($"Desktop   = {KnownPaths.Desktop}");
            Console.WriteLine($"XDG docs  = {KnownPaths.XdgUserDir("XDG_DOCUMENTS_DIR") ?? L.T("(brak)")}");
            Console.WriteLine($"Config    = {ConfigService.Dir}");
            foreach (var m in Mounts.List()) Console.WriteLine($"Mount     = {m.Name} [{m.Type}]");
            foreach (var line in PortalSetup.Describe(PortalSetup.Status())) Console.WriteLine("Portal    = " + line);
            return 0;
        }

        // Okno otwierania i zapisu dla innych programów: proces uruchamiany przez D-Bus (xdg-desktop-portal).
        if (Has(PortalFiles.PortalFlag)) return PortalHost.Run(args);

        // Awaryjne wyłączenie okna otwierania i zapisu z terminala.
        if (Has("--portal-wylacz"))
        {
            try
            {
                foreach (var line in PortalSetup.Disable()) Console.WriteLine(line);
                if (File.Exists(PortalSetup.LegacyPortalFile))
                {
                    var (ok, msg) = PortalSetup.RemoveLegacyPortalFileAsync().GetAwaiter().GetResult();
                    Console.WriteLine(ok ? L.T($"Usunięty plik: {PortalSetup.LegacyPortalFile}") : L.T($"Nie usunięto {PortalSetup.LegacyPortalFile}: {msg}"));
                }
                var (restarted, err) = PortalSetup.RestartPortalAsync().GetAwaiter().GetResult();
                Console.WriteLine(restarted ? L.T("Usługa portalu uruchomiona ponownie: okna otwierania i zapisu są znowu systemowe.") : L.T($"Uruchom ponownie usługę: {PortalSetup.RestartCommand} ({err})"));
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.Message);
                return 1;
            }
        }

        // Tryby bez okna (skrypty pakietu, skrót "Przywróć menedżer plików").
        if (Has("--ustaw-domyslny") || Has("--przywroc-menedzer"))
        {
            var cfg = ConfigService.Load();
            try
            {
                if (Has("--ustaw-domyslny"))
                {
                    DefaultFileManager.Enable(cfg);
                    TryHotkey(() => Hotkey.Enable(cfg));
                }
                else
                {
                    DefaultFileManager.Disable(cfg);
                    TryHotkey(() => Hotkey.Disable(cfg));
                }
                ConfigService.Save(cfg);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.Message);
                return 1;
            }
            return 0;
        }

        // Synchronizacja z harmonogramu (cron, autostart): bez okna i obok działającej instancji.
        if (Explorer3000.Services.Sync.SyncRunner.JobIdFromArgs(args) is { } syncId)
        {
            try { return SyncHeadless.Run(syncId); }
            catch (Exception ex)
            {
                ErrorLog.Write(ex, L.T("synchronizacja z harmonogramu"));
                Console.Error.WriteLine(ex.Message);
                return 1;
            }
        }

        // Okno administratora: zawsze osobne okno, bez pojedynczej instancji (to inny użytkownik).
        if (AdminMode.Active)
        {
            StartupPath = SingleInstance.ExtractPath(args);
            return StartUi(args);
        }

        if (Has(FileManagerBus.TakeOverFlag)) FileManagerBus.TakeOver(); // stary proces czeka z końcem, aż to zrobimy
        args = SingleInstance.WaitForPreviousInstance(args); // aktualizacja, zmiana języka: poprzedni proces jeszcze się zamyka
        // Start przez D-Bus („Pokaż w folderze”, gdy program nie działał): jak start w tle - okno pokaże samo wywołanie.
        BackgroundStart = Has(AppFlags.Background) || Has(FileManagerBus.ActivationFlag);
        StartupPath = JobNotice.MessageFromArgs(args) ?? SingleInstance.ExtractPath(args);
        if (!SingleInstance.TryBecomePrimary())
        {
            if (BackgroundStart) return 0; // już działa - przy logowaniu nie wyciągaj okna na wierzch
            if (SingleInstance.SendToPrimary(StartupPath ?? "")) return 0;
        }

        return StartUi(args);
    }

    /// <summary>
    /// Start okna. Bez żadnej czcionki w systemie (np. minimalny Arch: fontconfig nie dociąga czcionek, a wersja tar.gz
    /// nie ma zależności) Avalonia rzuca wyjątek w FontManager - zamiast śladu stosu czytelny komunikat w terminalu
    /// i w powiadomieniu pulpitu.
    /// </summary>
    static int StartUi(string[] args)
    {
        try
        {
            var app = BuildAvaloniaApp();
            if (!AdminMode.Active) app = NativeWayland.Apply(app, args);
            return app.StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex) when (NativeWayland.Starting)
        {
            ErrorLog.Write(ex, "wayland");
            NativeWayland.RestartOnX11(args);
            return 1;
        }
        catch (InvalidOperationException ex) when (ex.StackTrace?.Contains("Avalonia.Media.FontManager", StringComparison.Ordinal) == true)
        {
            var msg = L.T("Explorer3000 nie znalazł w systemie żadnej czcionki. Zainstaluj pakiet czcionek, np. Arch: sudo pacman -S ttf-dejavu, Debian / Ubuntu: sudo apt install fonts-dejavu-core, Fedora: sudo dnf install dejavu-sans-fonts, openSUSE: sudo zypper install dejavu-fonts.");
            Console.Error.WriteLine(msg);
            ErrorLog.Write(ex, L.T("start okna"));
            DesktopNotify.Send("Explorer3000", msg);
            return 1;
        }
    }

    static void TryHotkey(Action action)
    {
        try { action(); }
        catch (Exception ex) { Console.Error.WriteLine("Super+E: " + ex.Message); }
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
