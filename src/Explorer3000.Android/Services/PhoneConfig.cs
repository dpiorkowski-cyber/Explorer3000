using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Android.Services;

/// <summary>
/// config.json telefonu (ten sam format co na desktopie): udostępnione foldery i zadania synchronizacji. Jedna kopia
/// na proces; zapis pod blokadą (zadanie w tle i okno mogą zapisywać naraz).
/// </summary>
public static class PhoneConfig
{
    static readonly object Gate = new();
    static AppConfig? _config;

    public static AppConfig Current
    {
        get
        {
            lock (Gate) return _config ??= ConfigService.Load();
        }
    }

    /// <summary>Zmiana pod blokadą i zapis.</summary>
    public static void Update(Action<AppConfig> change)
    {
        lock (Gate)
        {
            var cfg = _config ??= ConfigService.Load();
            change(cfg);
            ConfigService.Save(cfg);
        }
    }
}
