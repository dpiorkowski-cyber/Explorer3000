using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>Konfiguracja w %APPDATA%\Explorer3000\config.json (czytelny JSON, łatwy do backupu).</summary>
public static class ConfigService
{
    /// <summary>Zmienna dla testów: osobny folder konfiguracji (prawdziwa zostaje nietknięta).</summary>
    public const string OverrideVariable = "EXPLORER3000_CONFIG_DIR";

    public static string Dir =>
        Environment.GetEnvironmentVariable(OverrideVariable) is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Explorer3000");

    /// <summary>Instancja testowa z osobną konfiguracją: nie łączy się z działającą aplikacją użytkownika.</summary>
    public static bool IsIsolated => Environment.GetEnvironmentVariable(OverrideVariable) is { Length: > 0 };

    static string FilePath => Path.Combine(Dir, "config.json");

    static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // polskie znaki bez ą
    };

    /// <summary>
    /// Ustawia język interfejsu z config.json (samo pole „Language”, bez wczytywania reszty), zanim cokolwiek
    /// pokaże tekst - także w trybach bez okna (synchronizacja z harmonogramu, portal, wiersz poleceń).
    /// </summary>
    public static void InitLanguage()
    {
        string? setting = null;
        try
        {
            if (File.Exists(FilePath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(FilePath));
                if (doc.RootElement.TryGetProperty(nameof(AppConfig.Language), out var v) && v.ValueKind == JsonValueKind.String)
                    setting = v.GetString();
            }
        }
        catch { } // uszkodzony plik: język systemu
        L.Init(setting);
    }

    public static AppConfig Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var cfg = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(FilePath), Options);
                if (cfg != null)
                {
                    cfg.Normalize();
                    return cfg;
                }
            }
        }
        catch
        {
            // Uszkodzony plik: zachowaj kopię do wglądu i wystartuj z domyślną konfiguracją.
            try { File.Copy(FilePath, FilePath + ".broken", overwrite: true); } catch { }
        }

        var def = AppConfig.CreateDefault();
        // Plik był, tylko uszkodzony: to dotychczasowy użytkownik, okno powitalne go nie dotyczy.
        try { if (File.Exists(FilePath)) def.FirstRunDone = true; } catch { }
        def.Normalize();
        return def;
    }

    /// <summary>
    /// Po przywróceniu ustawień z kopii (<see cref="ReplaceFile"/>): program kończy się i startuje od nowa, a w tym czasie
    /// nic nie może nadpisać przywróconego pliku stanem sprzed przywrócenia.
    /// </summary>
    public static bool Frozen { get; private set; }

    /// <summary>JSON konfiguracji tak, jak trafia do pliku (bez tymczasowych obszarów) - też do pełnej kopii programu.</summary>
    public static string Serialize(AppConfig cfg)
    {
        var all = cfg.Workspaces;
        int active = cfg.ActiveWorkspace;
        try
        {
            if (all.Any(w => w.IsTemporary))
            {
                var persistent = all.Where(w => !w.IsTemporary).ToList();
                var current = active >= 0 && active < all.Count ? all[active] : null;
                cfg.Workspaces = persistent;
                cfg.ActiveWorkspace = current is { IsTemporary: false }
                    ? persistent.IndexOf(current)
                    : Math.Clamp(cfg.LastPersistentActive, 0, Math.Max(0, persistent.Count - 1));
            }
            return JsonSerializer.Serialize(cfg, Options);
        }
        finally
        {
            cfg.Workspaces = all;
            cfg.ActiveWorkspace = active;
        }
    }

    /// <summary>Odczyt konfiguracji z JSON (kopia programu). Błędny = <see cref="InvalidDataException"/>.</summary>
    public static AppConfig Parse(string json)
    {
        try
        {
            var cfg = JsonSerializer.Deserialize<AppConfig>(json, Options) ?? throw new InvalidDataException(L.T("Pusty plik."));
            cfg.Normalize();
            return cfg;
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException(L.T($"Uszkodzone ustawienia w kopii: {ex.Message}"));
        }
    }

    /// <summary>
    /// Podmienia config.json (przywracanie pełnej kopii). Obecny plik zostaje obok jako
    /// <c>config.json.przed-przywroceniem</c>. Potem zapis jest wstrzymany do ponownego uruchomienia (<see cref="Frozen"/>).
    /// </summary>
    public static void ReplaceFile(string json)
    {
        Parse(json); // tylko sprawdzenie
        Directory.CreateDirectory(Dir);
        if (File.Exists(FilePath)) File.Copy(FilePath, FilePath + ".przed-przywroceniem", overwrite: true);
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, json);
        File.Move(tmp, FilePath, overwrite: true);
        Frozen = true;
    }

    public static void Save(AppConfig cfg)
    {
        if (Frozen) return;
        // Tymczasowa zakładka "Otwarte" nie trafia do pliku.
        var all = cfg.Workspaces;
        int active = cfg.ActiveWorkspace;
        try
        {
            if (all.Any(w => w.IsTemporary))
            {
                var persistent = all.Where(w => !w.IsTemporary).ToList();
                var current = active >= 0 && active < all.Count ? all[active] : null;
                cfg.Workspaces = persistent;
                cfg.ActiveWorkspace = current is { IsTemporary: false }
                    ? persistent.IndexOf(current)
                    : Math.Clamp(cfg.LastPersistentActive, 0, Math.Max(0, persistent.Count - 1));
            }
            Directory.CreateDirectory(Dir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(cfg, Options));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch
        {
            // Zapis konfiguracji nie może wywalić aplikacji.
        }
        finally
        {
            cfg.Workspaces = all;
            cfg.ActiveWorkspace = active;
        }
    }
}
