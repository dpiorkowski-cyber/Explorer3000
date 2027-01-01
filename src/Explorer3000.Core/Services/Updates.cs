using System.Net;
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
    string? InstallerSha256)
{
    /// <summary>Numer wersji testowej („1.2.0-experimental.3” → 3); null = wydanie pełne.</summary>
    public int? Experimental { get; init; }

    /// <summary>Powrót ze starszej wersji testowej na starsze wydanie pełne (np. 1.2.0-experimental.1 → 1.1.0).</summary>
    public bool IsDowngrade { get; init; }

    /// <summary>Wydanie z prywatnego repozytorium wersji testowych: plik pobiera się przez API z tokenem. Null = publiczne.</summary>
    internal UpdateAccess? Access { get; init; }

    /// <summary>Strona wydania wymaga zalogowania do GitHuba - opis lepiej pokazać w programie.</summary>
    public bool IsPrivate => Access != null;

    /// <summary>Numer do pokazania: „1.2.0” albo „1.2.0-experimental.3”.</summary>
    public string Label => Updates.Label(Version, Experimental);
}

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
    const string ListApi = "https://api.github.com/repos/" + Repo + "/releases?per_page=30";

    /// <summary>Dopisek wersji testowej w tagu i w numerze programu: v1.2.0-experimental.1.</summary>
    public const string ExperimentalSuffix = "experimental";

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

    /// <summary>Numer wersji testowej tego programu (z InformationalVersion, np. „1.2.0-experimental.2+abc”); null = wydanie pełne.</summary>
    public static int? CurrentExperimental
    {
        get
        {
            var info = Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            return info != null && TryParseRelease(info, out _, out var exp) ? exp : null;
        }
    }

    /// <summary>Numer tego programu do pokazania: „1.2.0” albo „1.2.0-experimental.2”.</summary>
    public static string CurrentLabel => Label(CurrentVersion, CurrentExperimental);

    public static string Label(Version v, int? experimental) =>
        v.ToString(3) + (experimental is int n ? $"-{ExperimentalSuffix}.{n}" : "");

    /// <summary>Kanał testowy: wybrany w ustawieniach, a bez wyboru - włączony w wersji testowej (żeby nie proponowała od razu powrotu).</summary>
    public static bool UseExperimental(AppConfig cfg) => cfg.ExperimentalUpdates ?? CurrentExperimental != null;

    /// <summary>Porządek wersji: wyższy numer wygrywa; przy tym samym wydanie pełne jest nowsze od testowych, a testowe rosną numerem.</summary>
    public static int Compare(Version a, int? aExp, Version b, int? bExp)
    {
        int c = a.CompareTo(b);
        if (c != 0) return c;
        if (aExp == bExp) return 0;
        if (aExp == null) return 1;
        if (bExp == null) return -1;
        return aExp.Value.CompareTo(bExp.Value);
    }

    /// <summary>
    /// Tag albo numer wersji z dopiskiem: „v1.2.0” → (1.2.0, null), „v1.2.0-experimental.3” → (1.2.0, 3).
    /// Inny dopisek („-rc1”, „-beta”) też liczy się jako wersja testowa (numer z ostatnich cyfr, inaczej 0).
    /// Metadane po „+” są pomijane.
    /// </summary>
    public static bool TryParseRelease(string tag, out Version version, out int? experimental)
    {
        experimental = null;
        if (!TryParseVersion(tag, out version)) return false;
        var s = tag.Trim();
        int plus = s.IndexOf('+');
        if (plus >= 0) s = s[..plus];
        int dash = s.IndexOf('-');
        if (dash < 0) return true;
        var suffix = s[(dash + 1)..];
        int end = suffix.Length;
        while (end > 0 && char.IsDigit(suffix[end - 1])) end--;
        experimental = end < suffix.Length && int.TryParse(suffix[end..], out var n) ? n : 0;
        return true;
    }

    /// <summary>Czy sprawdzić aktualizacje przy starcie: włączone w ustawieniach i minęła doba od ostatniego sprawdzenia.</summary>
    public static bool ShouldCheckOnStartup(AppConfig cfg, DateTime utcNow) =>
        cfg.CheckUpdatesOnStartup &&
        (cfg.LastUpdateCheck is not DateTime last || utcNow - last >= CheckInterval || last > utcNow);

    /// <summary>Czy pokazać informację o wersji: ręczne sprawdzenie pokazuje zawsze, automatyczne pomija wersję wskazaną przez użytkownika.</summary>
    public static bool ShouldNotify(AppConfig cfg, UpdateInfo info, bool manual) =>
        manual || cfg.SkippedUpdateVersion != info.Label;

    /// <summary>
    /// Nowsza wersja według ustawień albo null. Wydania pełne zawsze z publicznego repozytorium, bez poświadczeń; przy
    /// włączonych wersjach testowych także z prywatnego, jeśli użytkownik podał do niego dostęp (<see cref="UpdateAccess"/>).
    /// </summary>
    public static Task<UpdateInfo?> CheckAsync(Func<string, bool> isInstaller, AppConfig cfg, CancellationToken ct = default)
    {
        if (!UseExperimental(cfg)) return CheckAsync(isInstaller, experimental: false, ct);
        var official = CheckAsync(isInstaller, experimental: true, ct);
        return NeedsAccess(cfg) ? official : NewestAsync(official, Task.Run(async () =>
            UpdateAccess.Load(cfg) is { } access ? await CheckPrivateAsync(access, isInstaller, ct).ConfigureAwait(false) : null, ct));
    }

    /// <summary>Wersje testowe są włączone, ale bez dostępu do ich repozytorium: program zobaczy tylko publiczne wydania.</summary>
    public static bool NeedsAccess(AppConfig cfg) => UseExperimental(cfg) && UpdateAccess.ConfiguredRepo(cfg) == null;

    internal static async Task<UpdateInfo?> CheckPrivateAsync(UpdateAccess access, Func<string, bool> isInstaller, CancellationToken ct = default)
    {
        using var doc = await access.ReleasesAsync(ct).ConfigureAwait(false);
        return PickExperimental(doc.RootElement, CurrentVersion, CurrentExperimental, isInstaller, access);
    }

    /// <summary>
    /// Nowsze z dwóch źródeł; przy tym samym numerze publiczne. Błąd jednego nie zasłania wersji z drugiego, a gdy
    /// żadne nic nie ma, błąd wychodzi na zewnątrz (najpierw ten z prywatnego: zwykle wygasły token).
    /// </summary>
    internal static async Task<UpdateInfo?> NewestAsync(Task<UpdateInfo?> official, Task<UpdateInfo?> tests)
    {
        try { await Task.WhenAll(official, tests).ConfigureAwait(false); }
        catch { /* niżej, dla każdego źródła osobno */ }
        var a = official.IsCompletedSuccessfully ? official.Result : null;
        var b = tests.IsCompletedSuccessfully ? tests.Result : null;
        if (a != null && b != null) return Compare(b.Version, b.Experimental, a.Version, a.Experimental) > 0 ? b : a;
        if ((a ?? b) is { } found) return found;
        await tests.ConfigureAwait(false);
        await official.ConfigureAwait(false);
        return null;
    }

    /// <summary>
    /// Zwraca informację o nowszej wersji albo null, gdy zainstalowana jest aktualna.
    /// <paramref name="isInstaller"/> wybiera z zasobów wydania plik instalacyjny dla tej platformy.
    /// <paramref name="experimental"/>: kanał testowy (najnowsze wydanie, także testowe). Bez niego wersja testowa
    /// dostaje najnowsze wydanie pełne, nawet starsze (powrót, <see cref="UpdateInfo.IsDowngrade"/>).
    /// </summary>
    public static async Task<UpdateInfo?> CheckAsync(Func<string, bool> isInstaller, bool experimental = false, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, experimental ? ListApi : LatestApi);
        req.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return null; // brak wydań
        resp.EnsureSuccessStatusCode();

        await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
        return experimental
            ? PickExperimental(doc.RootElement, CurrentVersion, CurrentExperimental, isInstaller)
            : PickStable(doc.RootElement, CurrentVersion, CurrentExperimental, isInstaller);
    }

    /// <summary>Kanał pełny (odpowiedź /releases/latest): nowsze wydanie albo - gdy działa wersja testowa - powrót na wydanie pełne.</summary>
    public static UpdateInfo? PickStable(JsonElement root, Version current, int? currentExperimental, Func<string, bool> isInstaller)
    {
        if (Read(root, isInstaller) is not { Experimental: null } info) return null;
        int c = Compare(info.Version, null, current, currentExperimental);
        if (c > 0) return info;
        return currentExperimental != null ? info with { IsDowngrade = true } : null;
    }

    /// <summary>Kanał testowy (lista /releases): najnowsze wydanie z plikiem dla tej platformy, pełne albo testowe, nowsze od obecnego.</summary>
    /// <param name="access">Lista pochodzi z prywatnego repozytorium: pliki pobierze ten dostęp.</param>
    public static UpdateInfo? PickExperimental(JsonElement list, Version current, int? currentExperimental, Func<string, bool> isInstaller, UpdateAccess? access = null)
    {
        if (list.ValueKind != JsonValueKind.Array) return null;
        UpdateInfo? best = null;
        foreach (var r in list.EnumerateArray())
        {
            if (Read(r, isInstaller, access) is not { } info || info.InstallerUrl == null) continue;
            if (best == null || Compare(info.Version, info.Experimental, best.Version, best.Experimental) > 0) best = info;
        }
        return best != null && Compare(best.Version, best.Experimental, current, currentExperimental) > 0 ? best : null;
    }

    /// <summary>Odczytuje odpowiedź GitHub API dla jednego wydania. Null, gdy to szkic, wydanie testowe albo wersja nie jest nowsza.</summary>
    public static UpdateInfo? ParseRelease(JsonElement root, Version current, Func<string, bool> isInstaller) =>
        Read(root, isInstaller) is { Experimental: null } info && info.Version > current ? info : null;

    /// <summary>Jedno wydanie z GitHub API (bez porównania wersji). Null przy szkicu albo nieczytelnym tagu.</summary>
    static UpdateInfo? Read(JsonElement root, Func<string, bool> isInstaller, UpdateAccess? access = null)
    {
        if (root.ValueKind != JsonValueKind.Object) return null;
        if (root.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.True) return null;
        bool pre = root.TryGetProperty("prerelease", out var p) && p.ValueKind == JsonValueKind.True;

        var tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
        if (!TryParseRelease(tag, out var version, out var experimental)) return null;
        // Wydanie testowe na GitHubie bez dopisku w tagu też jest testowe.
        if (pre && experimental == null) experimental = 0;

        string? url = null, name = null, sha = null;
        long size = 0;
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var a in assets.EnumerateArray())
            {
                var n = a.TryGetProperty("name", out var an) ? an.GetString() ?? "" : "";
                if (!isInstaller(n)) continue;
                name = n;
                // Prywatne: adres w API. Zwykły adres pobierania działa tylko w przeglądarce z zalogowanym użytkownikiem.
                url = a.TryGetProperty(access == null ? "browser_download_url" : "url", out var bu) ? bu.GetString() : null;
                size = a.TryGetProperty("size", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetInt64() : 0;
                if (a.TryGetProperty("digest", out var dg) && dg.ValueKind == JsonValueKind.String && dg.GetString() is string digest &&
                    digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                    sha = digest[7..].ToLowerInvariant();
                break;
            }
        }

        return new UpdateInfo(
            version,
            tag,
            root.TryGetProperty("html_url", out var h) ? h.GetString() ?? ReleasesUrl : ReleasesUrl,
            root.TryGetProperty("body", out var b) ? b.GetString() : null,
            url, name, size, sha) { Experimental = experimental, Access = access };
    }

    /// <summary>
    /// Kopia folderu konfiguracji przed powrotem na starszą wersję (starsza pomija nieznane pola przy zapisie).
    /// Obok folderu: „Explorer3000-kopia-przed-1.1.0-20261212-1530”. Folder Ulubione jest pomijany (kopie plików,
    /// których starsza wersja nie rusza). Zwraca ścieżkę kopii.
    /// </summary>
    public static string BackupConfigBeforeDowngrade(string configDir, string targetLabel, DateTime now)
    {
        var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(configDir)) ?? throw new InvalidOperationException(L.T("Brak folderu nadrzędnego konfiguracji."));
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(configDir));
        var target = Path.Combine(parent, $"{name}-kopia-przed-{targetLabel}-{now:yyyyMMdd-HHmmss}");
        CopyDir(configDir, target, top: true);
        return target;

        static void CopyDir(string from, string to, bool top)
        {
            SafeFile.CreateDirectory(to); // w kopii są hosty i klucze - tylko dla właściciela
            foreach (var f in Directory.EnumerateFiles(from))
                File.Copy(f, Path.Combine(to, Path.GetFileName(f)), overwrite: false);
            foreach (var d in Directory.EnumerateDirectories(from))
            {
                var n = Path.GetFileName(d);
                if (top && string.Equals(n, "Ulubione", StringComparison.OrdinalIgnoreCase)) continue; // i18n: bez tłumaczenia (folder na dysku)
                if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0) continue;
                CopyDir(d, Path.Combine(to, n), top: false);
            }
        }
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

    /// <summary>
    /// Folder na pobrane aktualizacje, dostępny tylko dla użytkownika: na Linuksie w jego cache, bo we wspólnym /tmp
    /// inny użytkownik komputera mógłby założyć folder pierwszy i podmienić pakiet, który potem instaluje root.
    /// Na Windows %TEMP% jest osobny dla każdego.
    /// </summary>
    public static string DownloadDir()
    {
        if (!OperatingSystem.IsLinux()) return Path.Combine(Path.GetTempPath(), "Explorer3000-update");
        var dir = Path.Combine(TempFiles.CacheHome, "Explorer3000", "update");
        Directory.CreateDirectory(dir);
        File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return dir;
    }

    /// <summary>Pobiera plik instalacyjny do <see cref="DownloadDir"/> i sprawdza sumę SHA-256 (bez sumy nie pobiera).</summary>
    public static Task<string> DownloadAsync(UpdateInfo info, IProgress<double>? progress, CancellationToken ct = default) =>
        DownloadAsync(info, progress, DownloadDir(), TimeSpan.FromMinutes(2), ct);

    /// <param name="stall">Tyle bez żadnych danych z serwera = przerwanie (inaczej urwane łącze wisiałoby bez końca).</param>
    internal static async Task<string> DownloadAsync(UpdateInfo info, IProgress<double>? progress, string dir, TimeSpan stall, CancellationToken ct)
    {
        if (info.InstallerUrl == null || info.InstallerName == null)
            throw new InvalidOperationException(L.T("To wydanie nie zawiera pliku instalacyjnego dla tego systemu."));
        // GitHub liczy sumę każdego pliku wydania; bez niej nie wiadomo, co instalujemy (często jako root).
        if (info.InstallerSha256 == null)
            throw new InvalidDataException(L.T("Wydanie nie ma sumy SHA-256 pliku instalacyjnego. Aktualizacja przerwana."));

        Directory.CreateDirectory(dir);
        var target = Path.Combine(dir, Path.GetFileName(info.InstallerName));
        var part = target + ".part";

        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            using (var resp = info.Access is { } access
                ? await access.GetAsync(new Uri(info.InstallerUrl), "application/octet-stream", ct).ConfigureAwait(false)
                : await Http.GetAsync(info.InstallerUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                resp.EnsureSuccessStatusCode();
                long total = resp.Content.Headers.ContentLength ?? info.InstallerSize;
                waiting.CancelAfter(stall);
                await using var src = await resp.Content.ReadAsStreamAsync(waiting.Token).ConfigureAwait(false);
                await using var dst = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                var buffer = new byte[81920];
                long done = 0;
                int read, lastPercent = -1;
                while ((read = await src.ReadAsync(buffer, waiting.Token).ConfigureAwait(false)) > 0)
                {
                    waiting.CancelAfter(stall);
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

            await VerifyAsync(part, info.InstallerSha256, ct).ConfigureAwait(false);
            File.Move(part, target, overwrite: true);
            return target;
        }
        catch (Exception ex)
        {
            try { File.Delete(part); } catch { }
            if (ex is OperationCanceledException && waiting.IsCancellationRequested && !ct.IsCancellationRequested)
                throw new TimeoutException(L.T("Pobieranie stanęło - serwer przestał wysyłać dane."), ex);
            throw;
        }
    }

    /// <summary>Wyjątek, gdy plik ma inną sumę niż opublikowana (także przed instalacją pliku pobranego wcześniej).</summary>
    public static async Task VerifyAsync(string file, string? sha256, CancellationToken ct = default)
    {
        string actual;
        await using (var fs = File.OpenRead(file))
            actual = await Sha256HexAsync(fs, ct).ConfigureAwait(false);
        if (actual != sha256)
            throw new InvalidDataException(L.T("Suma SHA-256 pobranego pliku nie zgadza się z opublikowaną. Aktualizacja przerwana."));
    }

    /// <summary>Czemu nie udało się połączyć z GitHubem albo pobrać pliku i co zrobić. .NET mówi o tym po angielsku.</summary>
    public static string Explain(Exception ex) => ex switch
    {
        HttpRequestException { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests } => L.T("GitHub chwilowo ogranicza liczbę zapytań. Spróbuj ponownie później."),
        HttpRequestException { StatusCode: HttpStatusCode.NotFound } => L.T("Tego pliku nie ma już na GitHubie. Sprawdź aktualizacje jeszcze raz."),
        HttpRequestException { StatusCode: { } code } => L.F("GitHub odpowiedział błędem {0}. Spróbuj ponownie później.", (int)code),
        HttpRequestException { HttpRequestError: not HttpRequestError.Unknown } or HttpIOException => L.T("Nie ma połączenia z GitHubem. Sprawdź internet i spróbuj ponownie."),
        OperationCanceledException => L.T("GitHub nie odpowiada. Spróbuj ponownie później."),
        _ => SystemMessages.Explain(ex.Message),
    };

    /// <summary>Jak <see cref="VerifyAsync"/>, dla wątku okna tuż przed uruchomieniem instalatora.</summary>
    public static void Verify(string file, string? sha256) => VerifyAsync(file, sha256).GetAwaiter().GetResult();

    public static async Task<string> Sha256HexAsync(Stream stream, CancellationToken ct = default) =>
        Convert.ToHexString(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false)).ToLowerInvariant();
}
