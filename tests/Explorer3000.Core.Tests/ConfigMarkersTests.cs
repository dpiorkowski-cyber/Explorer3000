using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary><c>--ustaw-domyslny</c> / <c>--przywroc-menedzer</c> obok otwartego okna.</summary>
[Collection("SyncState")] // zmienna środowiskowa z folderem konfiguracji jest wspólna dla procesu testów
public sealed class ConfigMarkersTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("e3k-znaczniki-").FullName;
    readonly string? _old = Environment.GetEnvironmentVariable(ConfigService.OverrideVariable);

    public ConfigMarkersTests() => Environment.SetEnvironmentVariable(ConfigService.OverrideVariable, _dir);

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(ConfigService.OverrideVariable, _old);
        try { Directory.Delete(_dir, true); } catch { }
    }

    /// <summary>To, co robi drugi proces: sam plik, z pominięciem stanu tego procesu.</summary>
    void OtherProcessWrites(string? manager, string? key)
    {
        var path = Path.Combine(_dir, "config.json");
        var cfg = ConfigService.Parse(File.ReadAllText(path));
        cfg.PreviousFileManager = manager;
        cfg.PreviousHomeKeybinding = key;
        File.WriteAllText(path, ConfigService.Serialize(cfg));
    }

    AppConfig OnDisk() => ConfigService.Parse(File.ReadAllText(Path.Combine(_dir, "config.json")));

    [Fact]
    public void The_open_window_keeps_markers_written_by_the_command_line()
    {
        ConfigService.Save(ConfigService.Load());
        var window = ConfigService.Load();

        OtherProcessWrites("org.kde.dolphin.desktop", "kde:Meta+E");
        window.ShowHidden = true;
        ConfigService.Save(window);
        Assert.Equal("org.kde.dolphin.desktop", OnDisk().PreviousFileManager);
        Assert.Equal("kde:Meta+E", OnDisk().PreviousHomeKeybinding);
        Assert.True(OnDisk().ShowHidden);

        OtherProcessWrites(null, null); // przywrócenie z wiersza poleceń
        ConfigService.Save(window);
        Assert.Null(OnDisk().PreviousFileManager);
        Assert.Null(OnDisk().PreviousHomeKeybinding);
    }

    [Fact]
    public void A_change_made_in_the_window_wins()
    {
        ConfigService.Save(ConfigService.Load());
        var window = ConfigService.Load();

        OtherProcessWrites("nemo.desktop", null);
        window.PreviousFileManager = "thunar.desktop";
        ConfigService.Save(window);

        Assert.Equal("thunar.desktop", OnDisk().PreviousFileManager);
    }
}
