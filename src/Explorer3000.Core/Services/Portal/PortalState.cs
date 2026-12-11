using System.Text.Encodings.Web;
using System.Text.Json;

namespace Explorer3000.Services.Portal;

/// <summary>
/// Dane procesu okna wyboru (<c>explorer3000 --portal</c>) w <c>~/.config/Explorer3000/portal.json</c>.
/// Osobno od <c>config.json</c>: ten proces nigdy nie zapisuje konfiguracji eksploratora, żeby nie ścigać się z nim o plik.
/// </summary>
public sealed class PortalState
{
    public const int MaxApps = 64;
    static readonly TimeSpan CrashWindow = TimeSpan.FromHours(24);

    /// <summary>Ostatni folder, z którego cokolwiek wybrano.</summary>
    public string? LastFolder { get; set; }

    /// <summary>Ostatni folder dla programu (<c>app_id</c>, np. <c>org.mozilla.firefox</c>).</summary>
    public Dictionary<string, string> AppFolders { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Kolejność użycia programów (najnowszy na końcu) - do przycinania <see cref="AppFolders"/>.</summary>
    public List<string> AppOrder { get; set; } = new();

    public double? Width { get; set; }
    public double? Height { get; set; }

    /// <summary>Okno było otwarte, gdy proces się skończył: przy następnym starcie liczymy to jako awarię.</summary>
    public bool WindowOpen { get; set; }
    public int Crashes { get; set; }
    public DateTime? LastCrashUtc { get; set; }

    // ------------------------------------------------------------------ awarie

    /// <summary>Start procesu: okno otwarte przy poprzednim końcu = awaria (liczona w oknie 24 h).</summary>
    public void NoteStartup(DateTime nowUtc)
    {
        if (!WindowOpen) return;
        WindowOpen = false;
        bool recent = LastCrashUtc is { } t && nowUtc - t < CrashWindow;
        Crashes = (recent ? Crashes : 0) + 1;
        LastCrashUtc = nowUtc;
    }

    /// <summary>Tryb bezpieczny: po dwóch awariach w ciągu doby wywołania idą od razu do okna systemowego.</summary>
    public bool SafeMode(DateTime nowUtc) => Crashes >= 2 && LastCrashUtc is { } t && nowUtc - t < CrashWindow;

    public void NoteWindowOpened() => WindowOpen = true;

    /// <summary>Okno zamknięte normalnie: licznik awarii się zeruje.</summary>
    public void NoteWindowClosed()
    {
        WindowOpen = false;
        Crashes = 0;
        LastCrashUtc = null;
    }

    public void ResetCrashes()
    {
        Crashes = 0;
        LastCrashUtc = null;
        WindowOpen = false;
    }

    // ------------------------------------------------------------------ foldery

    /// <summary>
    /// Folder startowy: <c>current_folder</c>, folder <c>current_file</c>, ostatni dla programu, ostatni w ogóle,
    /// <paramref name="fallback"/> (Pobrane). Tylko istniejące.
    /// </summary>
    public string StartFolder(FileChooserRequest r, Func<string, bool> exists, string fallback)
    {
        if (r.CurrentFolder is { } f && exists(f)) return f;
        if (r.CurrentFile is { } file && PosixPath.Parent(file) is { Length: > 0 } parent && exists(parent)) return parent;
        if (r.AppId.Length > 0 && AppFolders.TryGetValue(r.AppId, out var app) && exists(app)) return app;
        if (LastFolder is { } last && exists(last)) return last;
        return fallback;
    }

    public void Remember(string appId, string folder)
    {
        if (!PosixPath.IsAbsolute(folder)) return;
        LastFolder = folder;
        if (appId.Length == 0 || appId.Length > FileChooserRequest.MaxText) return;
        AppFolders[appId] = folder;
        AppOrder.Remove(appId);
        AppOrder.Add(appId);
        while (AppOrder.Count > MaxApps)
        {
            AppFolders.Remove(AppOrder[0]);
            AppOrder.RemoveAt(0);
        }
    }

    // ------------------------------------------------------------------ plik

    /// <summary>
    /// <c>~/.config/Explorer3000/portal.json</c>. <c>DoNotVerify</c>: bez tego przy braku <c>~/.config</c> .NET zwraca pusty
    /// napis i ścieżka robi się względna (proces z D-Bus pisałby w swoim katalogu roboczym).
    /// </summary>
    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify),
        "Explorer3000", "portal.json");

    static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static PortalState Load(string? path = null)
    {
        try
        {
            var p = path ?? FilePath;
            if (File.Exists(p))
            {
                var s = JsonSerializer.Deserialize<PortalState>(File.ReadAllText(p), Options);
                if (s != null)
                {
                    s.AppFolders = new Dictionary<string, string>(s.AppFolders ?? new(), StringComparer.Ordinal);
                    s.AppOrder ??= new();
                    return s;
                }
            }
        }
        catch
        {
            // uszkodzony plik: zaczynamy od zera
        }
        return new PortalState();
    }

    public void Save(string? path = null)
    {
        try
        {
            var p = path ?? FilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            var tmp = p + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Options));
            File.Move(tmp, p, overwrite: true);
        }
        catch
        {
            // zapis stanu okna nie może przerwać wyboru pliku
        }
    }
}
