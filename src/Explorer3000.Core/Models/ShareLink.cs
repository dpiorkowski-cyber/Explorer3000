using System.Text.Json.Serialization;

namespace Explorer3000.Models;

/// <summary>
/// Jednorazowy link do pliku albo folderu w sieci lokalnej (<c>https://adres:port/l/sekret</c>). W config.json tylko
/// skrót SHA-256 sekretu - link działa po ponownym uruchomieniu programu, ale samego adresu nie da się już pokazać
/// (<see cref="Secret"/> jest tylko w pamięci tej sesji).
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

    /// <summary>Sekret z linku - znany tylko w sesji, w której link powstał.</summary>
    [JsonIgnore] public string? Secret { get; set; }

    /// <summary>Adres ostatniego pobrania i chwila wykorzystania limitu - wznowienie pobierania przez ten sam adres.</summary>
    [JsonIgnore] public System.Net.IPAddress? LastDownloadIp { get; set; }
    [JsonIgnore] public DateTime UsedUpAt { get; set; }

    [JsonIgnore] public string Name => System.IO.Path.GetFileName(Path.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : Path;

    [JsonIgnore] public bool UsedUp => MaxDownloads > 0 && Downloads >= MaxDownloads;

    public bool IsActive(DateTime utcNow) => utcNow < Expires && !UsedUp && SecretHash.Length == 64;
}
