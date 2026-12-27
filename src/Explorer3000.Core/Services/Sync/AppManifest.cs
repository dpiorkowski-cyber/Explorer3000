using System.Formats.Tar;
using System.Security.Cryptography;
using System.Text.Json;
using Explorer3000.Models;

namespace Explorer3000.Services.Sync;

public sealed class AppManifestPart
{
    public AppPartKind Kind { get; set; }
    public string File { get; set; } = "";
    /// <summary>Druga, dopisująca paczka plików (zmienione w czasie zrzutów baz) albo null.</summary>
    public string? NewFile { get; set; }
    public string Service { get; set; } = "";
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public string User { get; set; } = "";
    public bool InBind { get; set; }
    public string? DataPath { get; set; }
    public string? DataVolume { get; set; }
    public string? DataDir { get; set; }
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";
    public string? NewSha256 { get; set; }
    /// <summary>Bazy: liczba wierszy w tabelach (MariaDB: 1 = niepusta).</summary>
    public Dictionary<string, long>? Rows { get; set; }
    /// <summary>SQLite: „uid gid tryb” pliku w przestrzeni nazw Podmana.</summary>
    public string? Owner { get; set; }
    /// <summary>Liczba plików w paczce (wolumen, folder, konfiguracja).</summary>
    public int? Files { get; set; }

    public string Key => $"{Kind}|{Service}|{Name}|{Path}";

    public string Label => Kind switch
    {
        AppPartKind.Postgres or AppPartKind.MariaDb => L.F("baza {0} ({1})", Name, Service),
        AppPartKind.Sqlite => L.F("baza SQLite {0}", Path),
        AppPartKind.Volume => L.F("wolumen {0}", Name),
        AppPartKind.Bind => L.F("folder {0}", Name),
        _ => L.T("konfiguracja"),
    };
}

/// <summary>Konta i role jednego serwera bazy (odtwarzane przed zrzutami).</summary>
public sealed class AppManifestRoles
{
    public AppPartKind Kind { get; set; }
    public string Service { get; set; } = "";
    public string User { get; set; } = "";
    public string File { get; set; } = "";
    public string Sha256 { get; set; } = "";
}

/// <summary>Spis jednej kopii aplikacji, zapisany w migawce obok danych.</summary>
public sealed class AppManifest
{
    public const string FileName = "manifest.json";

    public int Version { get; set; } = 1;
    public DateTime CreatedUtc { get; set; }
    public string Host { get; set; } = "";
    public string Project { get; set; } = "";
    /// <summary>Katalog projektu na serwerze (foldery w nim wracają przy przywracaniu na swoje miejsca).</summary>
    public string WorkDir { get; set; } = "";
    /// <summary>Pliki compose, z których aplikacja wstała, w kolejności „-f”. Puste, gdy któryś leży poza katalogiem projektu.</summary>
    public List<string> ComposeFiles { get; set; } = new();
    /// <summary>Usługa → obraz (z digestem), żeby próbne odtworzenie i przywracanie użyły tego samego.</summary>
    public Dictionary<string, string> Images { get; set; } = new();
    public List<AppManifestPart> Parts { get; set; } = new();
    public List<AppManifestRoles> Roles { get; set; } = new();

    static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public string ToJson() => JsonSerializer.Serialize(this, Options);

    public static AppManifest? Parse(string json)
    {
        try { return JsonSerializer.Deserialize<AppManifest>(json, Options); }
        catch (JsonException) { return null; }
    }

    public static string Sha(string file)
    {
        using var f = System.IO.File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(f)).ToLowerInvariant();
    }

    /// <summary>Nazwy zwykłych plików i dowiązań w paczce tar; uszkodzona paczka = wyjątek.</summary>
    public static List<string> TarFiles(string file)
    {
        var list = new List<string>();
        using var f = System.IO.File.OpenRead(file);
        if (f.Length == 0) return list;
        using var tar = new TarReader(f);
        while (tar.GetNextEntry() is { } e)
        {
            if (e.EntryType is not TarEntryType.Directory and not TarEntryType.GlobalExtendedAttributes) list.Add(e.Name);
        }
        return list;
    }

    /// <summary>
    /// Nagły spadek względem ostatniej przyjętej kopii: tabela, która miała wiersze, jest pusta albo jej nie ma;
    /// zrzut o połowę mniejszy; ubyło ponad 20% plików. Zrzut pustej bazy po utracie wolumenu przechodzi wszystkie
    /// inne sprawdzenia, więc to jedyne, które go łapie.
    /// </summary>
    /// <param name="sometimesEmpty">
    /// Tabele (<see cref="EmptyTables"/>), które w przyjętych kopiach bywały puste, np. kolejki i sesje: same nie są
    /// powodem do wstrzymania.
    /// </param>
    public static List<string> Drops(AppManifest? previous, AppManifest current, ICollection<string>? sometimesEmpty = null)
    {
        var drops = new List<string>();
        if (previous == null || previous.Project != current.Project) return drops;
        foreach (var old in previous.Parts)
        {
            var now = current.Parts.FirstOrDefault(p => p.Key == old.Key);
            if (now == null) continue; // część usunięta z zadania - świadoma zmiana
            if (old.Rows != null)
                foreach (var (table, rows) in old.Rows)
                {
                    if (rows == 0) continue;
                    long after = now.Rows?.GetValueOrDefault(table) ?? 0;
                    if (after == 0 && sometimesEmpty?.Contains(TableKey(old, table)) != true) drops.Add(L.F("{0}: tabela {1} miała wiersze, teraz jest pusta albo jej nie ma", now.Label, table));
                }
            if (old.Kind is AppPartKind.Postgres or AppPartKind.MariaDb or AppPartKind.Sqlite && old.Size >= 16 * 1024 && now.Size < old.Size / 2)
                drops.Add(L.F("{0}: teraz {1}, poprzednio {2}", now.Label, Size(now.Size), Size(old.Size)));
            if (old.Files is { } was && was >= 5 && (now.Files ?? 0) < was * 8 / 10)
                drops.Add(L.F("{0}: plików {1}, poprzednio {2}", now.Label, now.Files ?? 0, was));
        }
        return drops;
    }

    static string TableKey(AppManifestPart part, string table) => part.Key + "|" + table;

    public IEnumerable<string> EmptyTables() =>
        Parts.Where(p => p.Rows != null).SelectMany(p => p.Rows!.Where(r => r.Value == 0).Select(r => TableKey(p, r.Key)));

    internal static string Size(long bytes) => bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.#} GB"
        : bytes >= 1L << 20 ? $"{bytes / (double)(1L << 20):0.#} MB" : $"{Math.Max(1, bytes >> 10)} KB";
}
