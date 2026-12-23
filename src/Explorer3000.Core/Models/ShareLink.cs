using System.Text.Json.Serialization;

namespace Explorer3000.Models;

/// <summary>
/// Jednorazowy link do pliku albo folderu w sieci lokalnej (<c>https://adres:port/l/sekret</c>). W config.json tylko
/// skrót SHA-256 sekretu (serwer sprawdza po skrócie); sam sekret w magazynie haseł programu pod <see cref="SecretTarget"/>
/// (decyzja D21) - po ponownym uruchomieniu adres da się znowu skopiować. Bez magazynu link działa, ale adresu nie widać.
/// </summary>
public sealed class ShareLink
{
    public string Id { get; set; } = SharedFolder.NewId();
    public string Path { get; set; } = "";
    public bool IsFolder { get; set; }
    public DateTime Created { get; set; }
    /// <summary>Koniec ważności (UTC).</summary>
    public DateTime Expires { get; set; }
    /// <summary>Limit pobrań; 0 = bez limitu.</summary>
    public int MaxDownloads { get; set; }
    public int Downloads { get; set; }
    /// <summary>SHA-256 sekretu (hex) - sam sekret nie trafia do ustawień.</summary>
    public string SecretHash { get; set; } = "";

    /// <summary>Sekret z linku - w pamięci po utworzeniu albo po wczytaniu z magazynu haseł (null = nieznany).</summary>
    [JsonIgnore] public string? Secret { get; set; }

    /// <summary>Prefiks wpisów sekretów linków w magazynie haseł (pod prefiksem haseł udostępnień - nie ma ich na liście „Zapisane hasła”).</summary>
    public const string SecretPrefix = SharedFolder.SecretPrefix + "link/";

    /// <summary>Wpis sekretu w magazynie haseł (jako „użytkownik” zapisany jest termin ważności - do sprzątania wygasłych).</summary>
    [JsonIgnore] public string SecretTarget => SecretPrefix + Id;

    /// <summary>Sekret jest w magazynie haseł (zapisany przy tworzeniu albo z niego wczytany) - adres przetrwa ponowne uruchomienie.</summary>
    [JsonIgnore] public bool SecretStored { get; set; }

    /// <summary>Adres ostatniego pobrania i chwila wykorzystania limitu - wznowienie pobierania przez ten sam adres.</summary>
    [JsonIgnore] public System.Net.IPAddress? LastDownloadIp { get; set; }
    [JsonIgnore] public DateTime UsedUpAt { get; set; }
    /// <summary>Adresy, które już pobierały (w pamięci) - tylko im dalsza część pliku nie liczy się jako nowe pobranie.</summary>
    [JsonIgnore] public HashSet<System.Net.IPAddress> DownloadIps { get; } = new();

    [JsonIgnore] public string Name => System.IO.Path.GetFileName(Path.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : Path;

    [JsonIgnore] public bool UsedUp => MaxDownloads > 0 && Downloads >= MaxDownloads;

    public bool IsActive(DateTime utcNow) => utcNow < Expires && !UsedUp && SecretHash.Length == 64;
}
