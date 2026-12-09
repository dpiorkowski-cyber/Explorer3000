using Avalonia;
using Explorer3000.Linux.Services;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux;

public static class Program
{
    /// <summary>Folder przekazany przy starcie (z menedżera plików, xdg-open, linii poleceń).</summary>
    public static string? StartupPath { get; private set; }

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
                if (Has("--ustaw-domyslny")) DefaultFileManager.Enable(cfg);
                else DefaultFileManager.Disable(cfg);
                ConfigService.Save(cfg);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.Message);
                return 1;
            }
            return 0;
        }

        StartupPath = SingleInstance.ExtractPath(args);
        if (!SingleInstance.TryBecomePrimary() && SingleInstance.SendToPrimary(StartupPath ?? ""))
            return 0;

        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
