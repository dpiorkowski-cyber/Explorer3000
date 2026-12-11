using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>Informacja o nowszej wersji opublikowanej w GitHub Releases.</summary>
public sealed record UpdateInfo(
    Version Version,
    string Tag,
    string PageUrl,
    string? Notes,
    string? InstallerUrl,
    string? InstallerName,
    long InstallerSize,
    string? InstallerSha256);

/// <summary>
/// Wspólna logika aktualizacji z GitHub Releases (Windows i Linux): sprawdzenie najnowszego wydania,
/// porównanie wersji, pobranie pliku z weryfikacją SHA-256 i decyzja o sprawdzeniu przy starcie.
/// Sama instalacja zależy od platformy.
/// </summary>
public static class Updates
{
    public const string Repo = "dpiorkowski-cyber/Explorer3000";
    public const string ReleasesUrl = "https://github.com/" + Repo + "/releases";
    const string LatestApi = "https://api.github.com/repos/" + Repo + "/releases/latest";

    /// <summary>Automatyczne sprawdzanie najwyżej raz na tyle czasu.</summary>
    public static readonly TimeSpan CheckInterval = TimeSpan.FromHours(24);

    static readonly HttpClient Http = CreateClient();

    static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Explorer3000-Updater", CurrentVersion.ToString(3)));
        return c;
    }

    public static Version CurrentVersion
    {
        get
        {
            var v = Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(0, 0, 0);
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }
    }

    /// <summary>Czy sprawdzić aktualizacje przy starcie: włączone w ustawieniach i minęła doba od ostatniego sprawdzenia.</summary>
    public static bool ShouldCheckOnStartup(AppConfig cfg, DateTime utcNow) =>
        cfg.CheckUpdatesOnStartup &&
        (cfg.LastUpdateCheck is not DateTime last || utcNow - last >= CheckInterval || last > utcNow);

    /// <summary>Czy pokazać informację o wersji: ręczne sprawdzenie pokazuje zawsze, automatyczne pomija wersję wskazaną przez użytkownika.</summary>
    public static bool ShouldNotify(AppConfig cfg, UpdateInfo info, bool manual) =>
        manual || cfg.SkippedUpdateVersion != info.Version.ToString(3);

    /// <summary>
    /// Zwraca informację o nowszej wersji albo null, gdy zainstalowana jest aktualna.
    /// <paramref name="isInstaller"/> wybiera z zasobów wydania plik instalacyjny dla tej platformy.
    /// </summary>
    public static async Task<UpdateInfo?> CheckAsync(Func<string, bool> isInstaller, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, LatestApi);
        req.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return null; // brak wydań
        resp.EnsureSuccessStatusCode();

        await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
        return ParseRelease(doc.RootElement, CurrentVersion, isInstaller);
    }

    /// <summary>Odczytuje odpowiedź GitHub API dla jednego wydania. Null, gdy to szkic, wydanie testowe albo wersja nie jest nowsza.</summary>
    public static UpdateInfo? ParseRelease(JsonElement root, Version current, Func<string, bool> isInstaller)
    {
        if (root.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.True) return null;
        if (root.TryGetProperty("prerelease", out var p) && p.ValueKind == JsonValueKind.True) return null;

        var tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
        if (!TryParseVersion(tag, out var latest) || latest <= current) return null;

        string? url = null, name = null, sha = null;
        long size = 0;
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var a in assets.EnumerateArray())
            {
                var n = a.TryGetProperty("name", out var an) ? an.GetString() ?? "" : "";
                if (!isInstaller(n)) continue;
                name = n;
                url = a.TryGetProperty("browser_download_url", out var bu) ? bu.GetString() : null;
                size = a.TryGetProperty("size", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetInt64() : 0;
                if (a.TryGetProperty("digest", out var dg) && dg.ValueKind == JsonValueKind.String && dg.GetString() is string digest &&
                    digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                    sha = digest[7..].ToLowerInvariant();
                break;
            }
        }

        return new UpdateInfo(
            latest,
            tag,
            root.TryGetProperty("html_url", out var h) ? h.GetString() ?? ReleasesUrl : ReleasesUrl,
            root.TryGetProperty("body", out var b) ? b.GetString() : null,
            url, name, size, sha);
    }

    public static bool TryParseVersion(string tag, out Version version)
    {
        // „v1.2.3”, ale też literówki w rodzaju „v.1.2.3” albo „V 1.2.3”.
        var s = tag.Trim().TrimStart('v', 'V', '.', ' ');
        int cut = s.IndexOfAny(new[] { '-', '+' });
        if (cut >= 0) s = s[..cut];
        if (int.TryParse(s, out var major)) s = major + ".0";
        if (Version.TryParse(s, out var v))
        {
            version = new Version(v.Major, v.Minor, Math.Max(0, v.Build));
            return true;
        }
        version = new Version(0, 0, 0);
        return false;
    }

    /// <summary>Pobiera plik instalacyjny do katalogu tymczasowego (Explorer3000-update) i sprawdza sumę SHA-256.</summary>
    public static async Task<string> DownloadAsync(UpdateInfo info, IProgress<double>? progress, CancellationToken ct = default)
    {
        if (info.InstallerUrl == null || info.InstallerName == null)
            throw new InvalidOperationException("To wydanie nie zawiera pliku instalacyjnego dla tego systemu.");

        var dir = Path.Combine(Path.GetTempPath(), "Explorer3000-update");
        Directory.CreateDirectory(dir);
        var target = Path.Combine(dir, Path.GetFileName(info.InstallerName));
        var part = target + ".part";

        using (var resp = await Http.GetAsync(info.InstallerUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
        {
            resp.EnsureSuccessStatusCode();
            long total = resp.Content.Headers.ContentLength ?? info.InstallerSize;
            await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var dst = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            var buffer = new byte[81920];
            long done = 0;
            int read, lastPercent = -1;
            while ((read = await src.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                await dst.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                done += read;
                if (total <= 0 || progress == null) continue;
                int percent = (int)(done * 100 / total);
                if (percent != lastPercent)
                {
                    lastPercent = percent;
                    progress.Report(percent / 100.0);
                }
            }
        }

        if (info.InstallerSha256 != null)
        {
            string actual;
            await using (var fs = File.OpenRead(part))
                actual = await Sha256HexAsync(fs, ct).ConfigureAwait(false);
            if (actual != info.InstallerSha256)
            {
                try { File.Delete(part); } catch { }
                throw new InvalidDataException("Suma SHA-256 pobranego pliku nie zgadza się z opublikowaną. Aktualizacja przerwana.");
            }
        }

        File.Move(part, target, overwrite: true);
        return target;
    }

    public static async Task<string> Sha256HexAsync(Stream stream, CancellationToken ct = default) =>
        Convert.ToHexString(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false)).ToLowerInvariant();
}
