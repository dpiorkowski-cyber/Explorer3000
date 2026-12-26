using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>
/// „Co nowego” po pierwszym uruchomieniu nowszej wersji (Windows i Linux): notatki tego wydania z GitHub Releases
/// w języku programu. Opis wydania ma część polską, linię „---” i część angielską.
/// </summary>
public static class WhatsNew
{
    static readonly HttpClient Http = CreateClient();

    static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Explorer3000-Updater", Updates.CurrentVersion.ToString(3)));
        return c;
    }

    /// <summary>
    /// Czy pokazać notatki: program jest nowszy niż przy poprzednim uruchomieniu. Nowa instalacja (bez konfiguracji)
    /// - nie. Konfiguracja sprzed tego pola (brak <see cref="AppConfig.LastRunVersion"/>) - tak: to aktualizacja.
    /// </summary>
    public static bool ShouldShow(AppConfig cfg, Version current, int? currentExperimental)
    {
        if (!cfg.FirstRunDone) return false;
        if (string.IsNullOrEmpty(cfg.LastRunVersion)) return true;
        return Updates.TryParseRelease(cfg.LastRunVersion, out var last, out var lastExp) &&
               Updates.Compare(current, currentExperimental, last, lastExp) > 0;
    }

    /// <summary>
    /// Część opisu w języku programu: przed pierwszą linią „---” polska, po niej angielska - do następnej „---”, za którą
    /// GitHub dopisuje automatyczną listę zmian (PR-y, „What's Changed”), niepotrzebną użytkownikowi. Bez „---” - całość.
    /// </summary>
    public static string PickLanguage(string body, bool english)
    {
        var lines = body.Replace("\r\n", "\n").Split('\n');
        var rules = Enumerable.Range(0, lines.Length).Where(i => lines[i].Trim() == "---").ToArray();
        if (rules.Length == 0) return body.Trim();
        var part = english
            ? lines[(rules[0] + 1)..(rules.Length > 1 ? rules[1] : lines.Length)]
            : lines[..rules[0]];
        var text = string.Join('\n', part).Trim();
        return text.Length > 0 ? text : body.Trim();
    }

    /// <summary>
    /// Notatki wydania z GitHub Releases (tag v1.2.3 / v1.2.3-experimental.4) albo null (brak sieci, brak opisu).
    /// Null po aktualizacji: okno „Co nowego” spróbuje przy następnym uruchomieniu.
    /// Wersja testowa: najpierw z prywatnego repozytorium, jeśli użytkownik podał do niego dostęp.
    /// </summary>
    public static async Task<string?> FetchAsync(string label, bool english, AppConfig? cfg = null, CancellationToken ct = default) =>
        (cfg != null && Updates.TryParseRelease(label, out _, out var experimental) && experimental != null
            ? await FetchPrivateAsync(() => UpdateAccess.Load(cfg), label, english, ct).ConfigureAwait(false) : null)
        ?? await FetchFromAsync($"https://api.github.com/repos/{Updates.Repo}/releases/tags/v{label}", english, ct).ConfigureAwait(false);

    /// <param name="load">Odczyt dostępu (magazyn haseł), wołany poza wątkiem okna.</param>
    internal static Task<string?> FetchPrivateAsync(Func<UpdateAccess?> load, string label, bool english, CancellationToken ct = default) =>
        QuietAsync(() => Task.Run(async () =>
        {
            if (load() is not { } access) return null;
            using var doc = await access.ReleaseAsync("v" + label, ct).ConfigureAwait(false);
            return Notes(doc, english);
        }, ct));

    internal static string? Notes(JsonDocument release, bool english)
    {
        var body = release.RootElement.TryGetProperty("body", out var b) ? b.GetString() : null;
        return string.IsNullOrWhiteSpace(body) || IsOnlyGenerated(body) ? null : PickLanguage(body, english);
    }

    /// <summary>Sama automatyczna lista GitHuba („What's Changed”, „Full Changelog”): opisu wydania jeszcze nie ma.</summary>
    static bool IsOnlyGenerated(string body)
    {
        var first = body.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !l.StartsWith("<!--", StringComparison.Ordinal));
        return first == null || first.StartsWith("## What's Changed", StringComparison.Ordinal) || first.StartsWith("**Full Changelog**", StringComparison.Ordinal);
    }

    internal static Task<string?> FetchFromAsync(string url, bool english, CancellationToken ct) => QuietAsync(async () =>
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return null;
        await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
        return Notes(doc, english);
    });

    static async Task<string?> QuietAsync(Func<Task<string?>> fetch)
    {
        try { return await fetch().ConfigureAwait(false); }
        // IOException: łącze urwane w trakcie odpowiedzi; InvalidOperationException: JSON innego kształtu (np. strona
        // logowania sieci hotelowej). Wywołanie jest z „async void” - nic nie może stąd uciec.
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or IOException or InvalidOperationException or TimeoutException or UpdateAccessException)
        {
            return null;
        }
    }
}
