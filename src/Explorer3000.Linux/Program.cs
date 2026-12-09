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
