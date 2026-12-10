using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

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
/// Aktualizacje z GitHub Releases: sprawdzenie najnowszego wydania, pobranie instalatora
/// (z weryfikacją SHA-256 z API GitHuba) i uruchomienie go w trybie cichym.
/// </summary>
public static class UpdateService
{
    public const string Repo = "dpiorkowski-cyber/Explorer3000";
    public const string ReleasesUrl = "https://github.com/" + Repo + "/releases";
    const string LatestApi = "https://api.github.com/repos/" + Repo + "/releases/latest";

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

    /// <summary>Zainstalowane instalatorem (obok exe leży deinstalator Inno Setup), a nie wersja przenośna.</summary>
    public static bool IsInstalled
    {
        get
        {
            var dir = AppContext.BaseDirectory;
            return File.Exists(Path.Combine(dir, "unins000.exe"));
        }
    }

    /// <summary>Zwraca informację o nowszej wersji albo null, gdy zainstalowana jest aktualna.</summary>
    public static async Task<UpdateInfo?> CheckAsync(CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, LatestApi);
        req.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return null; // brak wydań
        resp.EnsureSuccessStatusCode();

        await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
        var root = doc.RootElement;

        if (root.TryGetProperty("draft", out var d) && d.GetBoolean()) return null;
        if (root.TryGetProperty("prerelease", out var p) && p.GetBoolean()) return null;

        var tag = root.GetProperty("tag_name").GetString() ?? "";
        if (!TryParseVersion(tag, out var latest) || latest <= CurrentVersion) return null;

        string? url = null, name = null, sha = null;
        long size = 0;
        if (root.TryGetProperty("assets", out var assets))
        {
            foreach (var a in assets.EnumerateArray())
            {
                var n = a.GetProperty("name").GetString() ?? "";
                if (!n.StartsWith("Explorer3000-Setup-", StringComparison.OrdinalIgnoreCase) ||
                    !n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    continue;
                name = n;
                url = a.GetProperty("browser_download_url").GetString();
                size = a.TryGetProperty("size", out var s) ? s.GetInt64() : 0;
                if (a.TryGetProperty("digest", out var dg) && dg.GetString() is string digest &&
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

    static bool TryParseVersion(string tag, out Version version)
    {
        var s = tag.Trim().TrimStart('v', 'V');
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

    /// <summary>Pobiera instalator do %TEMP%\Explorer3000-update i sprawdza sumę SHA-256.</summary>
    public static async Task<string> DownloadAsync(UpdateInfo info, IProgress<double>? progress, CancellationToken ct = default)
    {
        if (info.InstallerUrl == null || info.InstallerName == null)
            throw new InvalidOperationException("To wydanie nie zawiera instalatora.");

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
                actual = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false)).ToLowerInvariant();
            if (actual != info.InstallerSha256)
            {
                try { File.Delete(part); } catch { }
                throw new InvalidDataException("Suma SHA-256 pobranego instalatora nie zgadza się z opublikowaną. Aktualizacja przerwana.");
            }
        }

        File.Move(part, target, overwrite: true);
        return target;
    }

    /// <summary>
    /// Uruchamia instalator w trybie cichym; po instalacji uruchomi on nową wersję (/RESTARTAPP=1).
    /// Wywołujący powinien zaraz potem zamknąć aplikację.
    /// </summary>
    public static void RunInstaller(string installerPath)
    {
        // Instalacja "dla wszystkich" (Program Files) wymaga admina - Inno sam poprosi o UAC przy /ALLUSERS.
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        bool allUsers = AppContext.BaseDirectory.StartsWith(programFiles, StringComparison.OrdinalIgnoreCase);

        var args = $"/SILENT /SP- /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /RESTARTAPP=1 {(allUsers ? "/ALLUSERS" : "/CURRENTUSER")}";
        Process.Start(new ProcessStartInfo(installerPath, args) { UseShellExecute = true });
    }

    public static void OpenReleasePage(string? url = null) =>
        Process.Start(new ProcessStartInfo(url ?? ReleasesUrl) { UseShellExecute = true });
}
