using Avalonia;
using Explorer3000.Linux.Services;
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
        bool Has(string flag) => args.Any(a => a.Equals(flag, StringComparison.OrdinalIgnoreCase));

        // Diagnostyka: ścieżki i punkty montowania widziane przez aplikację.
        if (Has("--diag"))
        {
            Console.WriteLine($"Profile   = {KnownPaths.Profile}");
            Console.WriteLine($"Downloads = {KnownPaths.Downloads}");
            Console.WriteLine($"Documents = {KnownPaths.Documents}");
            Console.WriteLine($"Desktop   = {KnownPaths.Desktop}");
            Console.WriteLine($"XDG docs  = {KnownPaths.XdgUserDir("XDG_DOCUMENTS_DIR") ?? "(brak)"}");
            Console.WriteLine($"Config    = {ConfigService.Dir}");
            foreach (var m in Mounts.List()) Console.WriteLine($"Mount     = {m.Name} [{m.Type}]");
            return 0;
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
                Console.Error.WriteLine(ex.Message);
                return 1;
            }
        }

        BackgroundStart = Has(AppFlags.Background);
        StartupPath = SingleInstance.ExtractPath(args);
        if (!SingleInstance.TryBecomePrimary())
        {
            if (BackgroundStart) return 0; // już działa - przy logowaniu nie wyciągaj okna na wierzch
            if (SingleInstance.SendToPrimary(StartupPath ?? "")) return 0;
        }

        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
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
