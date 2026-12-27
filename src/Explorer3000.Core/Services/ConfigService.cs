using System.IO;
using System.Text;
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
        TypeInfoResolver = NullTolerantJson.Resolver(),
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

    /// <summary>
    /// Plik ustawień, którego ostatni <see cref="Load"/> nie wczytał (komunikat dla użytkownika), albo null.
    /// Uszkodzony plik ma wtedy kopię obok; nieczytelnego program nie nadpisze.
    /// </summary>
    public static string? LoadProblem { get; private set; }

    /// <summary>Plik, którego nie wolno nadpisać: nie dało się go przeczytać ani skopiować.</summary>
    static string? _untouchable;

    public static AppConfig Load()
    {
        var path = FilePath;
        LoadProblem = null;
        if (_untouchable == path) _untouchable = null;
        bool existed = false;
        string? json = null;
        try
        {
            existed = File.Exists(path);
            if (existed) json = File.ReadAllText(path);
        }
        catch (Exception ex)
        {
            Untouchable(path, ex);
        }
        if (json != null)
        {
            try
            {
                var cfg = JsonSerializer.Deserialize<AppConfig>(json, Options) ?? throw new JsonException("null");
                cfg.Normalize();
                _markers = (path, cfg.PreviousFileManager, cfg.PreviousHomeKeybinding);
                return cfg;
            }
            catch (Exception ex)
            {
                // Uszkodzony plik: zachowaj kopię do wglądu i wystartuj z domyślną konfiguracją.
                try
                {
                    var copy = SafeFile.CopyAside(path, "broken");
                    LoadProblem = L.T($"Plik ustawień jest uszkodzony, więc program startuje z domyślnymi ustawieniami. Poprzednia zawartość została w pliku:\n{copy}\n\n{ex.Message}");
                }
                catch (Exception copyError)
                {
                    Untouchable(path, copyError);
                }
            }
        }

        var def = AppConfig.CreateDefault();
        _markers = (path, null, null);
        // Plik był, tylko nie dał się wczytać: to dotychczasowy użytkownik, okno powitalne go nie dotyczy.
        if (existed) def.FirstRunDone = true;
        def.Normalize();
        return def;
    }

    static void Untouchable(string path, Exception ex)
    {
        _untouchable = path;
        LoadProblem = L.T($"Nie udało się odczytać pliku ustawień:\n{path}\n{ex.Message}\n\nProgram działa z domyślnymi ustawieniami i niczego w tym pliku nie zapisze. Sprawdź prawa do pliku i uruchom program ponownie.");
    }

    /// <summary>
    /// Po przywróceniu ustawień z kopii (<see cref="ReplaceFile"/>): program kończy się i startuje od nowa, a w tym czasie
    /// nic nie może nadpisać przywróconego pliku stanem sprzed przywrócenia.
    /// </summary>
    public static bool Frozen { get; internal set; }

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
    /// Bieżące ustawienia z pliku do samego sprawdzenia w trakcie pracy (np. w połowie synchronizacji): w odróżnieniu od
    /// <see cref="Load"/> nie zdejmuje ochrony nieczytelnego pliku i nie robi kopii uszkodzonego. Brak pliku - puste
    /// ustawienia; null - pliku nie da się odczytać.
    /// </summary>
    public static AppConfig? Peek()
    {
        try { return Parse(File.ReadAllText(FilePath)); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return new AppConfig(); }
        catch { return null; }
    }

    /// <summary>
    /// Podmienia config.json (przywracanie pełnej kopii). Obecny plik zostaje obok jako
    /// <c>config.json.przed-przywroceniem</c>. Potem zapis jest wstrzymany do ponownego uruchomienia (<see cref="Frozen"/>).
    /// </summary>
    public static void ReplaceFile(string json)
    {
        Parse(json); // tylko sprawdzenie
        // Kolejne przywrócenie nie nadpisuje kopii ustawień sprzed pierwszego.
        if (File.Exists(FilePath)) SafeFile.CopyAside(FilePath, "przed-przywroceniem");
        SafeFile.Write(FilePath, Encoding.UTF8.GetBytes(json));
        Frozen = true;
    }

    /// <summary>
    /// Proces, który tylko czyta ustawienia (okno wyboru plików portalu): <see cref="Save"/> nic nie robi,
    /// żeby stan z chwili jego startu nie zastąpił zmian zrobionych potem w programie.
    /// </summary>
    public static bool ReadOnly { get; set; }

    /// <summary>Zapis się nie udał (brak miejsca, brak praw). Zgłaszane raz, do następnego udanego zapisu.</summary>
    public static event Action<string>? SaveFailed;

    static bool _saveFailing;

    /// <summary>Co ten proces ostatnio widział w pliku w polach zapisywanych też przez polecenia z wiersza poleceń.</summary>
    static (string Path, string? Manager, string? Key)? _markers;

    /// <summary>
    /// <c>--ustaw-domyslny</c> i <c>--przywroc-menedzer</c> (skrypty pakietu) działają obok otwartego okna i zapisują,
    /// co było domyślne wcześniej. Okno nie może tego nadpisać swoim starszym stanem: pole zmienione w pliku, a nie
    /// zmienione tutaj, przechodzi z pliku.
    /// </summary>
    static void TakeMarkersFromDisk(AppConfig cfg, string path)
    {
        if (_markers is not { } seen || seen.Path != path) return;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            string? Read(string name) => doc.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            if (cfg.PreviousFileManager == seen.Manager) cfg.PreviousFileManager = Read(nameof(AppConfig.PreviousFileManager));
            if (cfg.PreviousHomeKeybinding == seen.Key) cfg.PreviousHomeKeybinding = Read(nameof(AppConfig.PreviousHomeKeybinding));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            // Brak albo uszkodzony plik: zapisujemy stan okna.
        }
    }

    /// <summary>Czy zmiany ustawień trafią do pliku (nie: nieczytelny plik, przywracanie kopii, proces tylko do odczytu).</summary>
    public static bool CanSave => !Frozen && !ReadOnly && LoadProblem == null;

    /// <summary>Jak <see cref="Save"/>, ale mówi, czy ustawienia są w pliku.</summary>
    public static bool TrySave(AppConfig cfg)
    {
        Save(cfg);
        return CanSave && !_saveFailing;
    }

    public static void Save(AppConfig cfg)
    {
        var path = FilePath;
        if (Frozen || ReadOnly || _untouchable == path) return;
        try
        {
            TakeMarkersFromDisk(cfg, path);
            // Serialize pomija tymczasową zakładkę „Otwarte”.
            SafeFile.Write(path, Encoding.UTF8.GetBytes(Serialize(cfg)));
            _markers = (path, cfg.PreviousFileManager, cfg.PreviousHomeKeybinding);
            _saveFailing = false;
        }
        catch (Exception ex)
        {
            // Zapis konfiguracji nie może wywalić aplikacji, ale użytkownik musi wiedzieć, że zmiany przepadną.
            ErrorLog.Write(ex, "config.json");
            if (_saveFailing) return;
            _saveFailing = true;
            try { SaveFailed?.Invoke(L.T($"Nie udało się zapisać ustawień - zmiany przepadną po zamknięciu programu.\n{path}\n{ex.Message}")); }
            catch { }
        }
    }
}
