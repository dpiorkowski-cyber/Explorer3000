using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>Brak dostępu do repozytorium wersji testowych (token, uprawnienia, adres) - komunikat dla użytkownika, do poprawienia w oknie dostępu.</summary>
public sealed class UpdateAccessException(string message) : Exception(message);

/// <summary>
/// Dostęp do wersji testowych, które leżą w prywatnym repozytorium GitHuba: adres podany przez użytkownika
/// (<see cref="AppConfig.ExperimentalRepo"/>) i token tylko do odczytu z magazynu haseł systemu. Wydania pełne
/// są publiczne i tego nie używają.
///
/// Token jest wysyłany wyłącznie do API GitHuba. Pobranie pliku API przekierowuje na inny serwer z podpisanym adresem
/// i tam token nie idzie (<see cref="GetAsync"/> obsługuje przekierowania samo). To zwykła klasa, nie rekord:
/// ToString rekordu wypisałby token do dziennika.
/// </summary>
public sealed class UpdateAccess
{
    /// <summary>Cel w magazynie haseł. Inny niż „explorer3000/…”, bo to nie hasło hosta i nie ma go na liście „Zapisane hasła”.</summary>
    public const string SecretPrefix = "explorer3000-updates/";

    const int MaxRedirects = 5;

    static readonly HttpClient Http = CreateClient();

    static HttpClient CreateClient()
    {
        var c = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromMinutes(10) };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Explorer3000-Updater", Updates.CurrentVersion.ToString(3)));
        return c;
    }

    /// <summary>
    /// Magazyn systemu (Secret Service, Menedżer poświadczeń), ustawiany przy starcie. Nie baza hostów: przy haśle
    /// głównym sprawdzenie aktualizacji po starcie pytałoby o jej odblokowanie.
    /// </summary>
    public static ISecretStore? Secrets { get; set; }

    readonly string _token;

    /// <summary>„właściciel/repozytorium”.</summary>
    public string Repo { get; }

    /// <summary>Adres API; inny tylko w testach.</summary>
    internal Uri Api { get; init; } = new("https://api.github.com/");

    public UpdateAccess(string repo, string token)
    {
        Repo = ParseRepo(repo) ?? throw new UpdateAccessException(L.T("Podaj repozytorium w postaci właściciel/nazwa albo jego adres na GitHubie."));
        _token = token.Trim();
        if (!IsToken(_token)) throw new UpdateAccessException(L.T("To nie wygląda na token GitHuba. Skopiuj go jeszcze raz w całości."));
    }

    // ---------------------------------------------------------- ustawienia

    static readonly Regex RepoName = new(@"^[A-Za-z0-9](?:[A-Za-z0-9-]{0,38})/[A-Za-z0-9._-]{1,100}$");

    /// <summary>„właściciel/nazwa” z wpisanego tekstu albo z adresu skopiowanego z przeglądarki; null, gdy to nie repozytorium.</summary>
    public static string? ParseRepo(string? text)
    {
        var s = (text ?? "").Trim();
        foreach (var prefix in new[] { "https://", "www.", "github.com/" })
            if (s.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) s = s[prefix.Length..];
        var parts = s.Split('/');
        if (parts.Length < 2) return null;
        var name = parts[1].EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? parts[1][..^4] : parts[1];
        var repo = parts[0] + "/" + name;
        return RepoName.IsMatch(repo) && name is not ("." or "..") ? repo : null;
    }

    static bool IsToken(string token) => token.Length is >= 20 and <= 500 && token.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    /// <summary>Token z dostępem do całego konta (klasyczny albo z programu gh), a nie „fine-grained” do jednego repozytorium.</summary>
    public static bool IsBroadToken(string? token) =>
        (token ?? "").Trim() is var t && (t.StartsWith("ghp_", StringComparison.Ordinal) || t.StartsWith("gho_", StringComparison.Ordinal));

    /// <summary>
    /// Strona GitHuba z wypełnionym formularzem tokenu: tylko odczyt zawartości, ważny rok. Repozytorium
    /// użytkownik wybiera tam sam (adres tej strony nie umie go podać).
    /// </summary>
    public const string NewTokenUrl = "https://github.com/settings/personal-access-tokens/new?name=Explorer3000&contents=read&expires_in=366";

    /// <summary>Repozytorium wersji testowych z ustawień; null = nie ustawione.</summary>
    public static string? ConfiguredRepo(AppConfig cfg) => ParseRepo(cfg.ExperimentalRepo);

    /// <summary>Strona wydań dla użytkownika: przy włączonych wersjach testowych ich repozytorium, inaczej publiczna.</summary>
    public static string ReleasesPage(AppConfig cfg) =>
        Updates.UseExperimental(cfg) && ConfiguredRepo(cfg) is { } repo ? $"https://github.com/{repo}/releases" : Updates.ReleasesUrl;

    /// <summary>
    /// Token należy do repozytorium: po zmianie adresu w ustawieniach (np. konfiguracja z innego komputera) stary token
    /// nie zadziała dla nowego, więc program nie zacznie po cichu instalować wersji z innego miejsca.
    /// </summary>
    internal static string TargetFor(string repo) => SecretPrefix + repo.ToLowerInvariant();

    /// <summary>Dostęp z ustawień i magazynu haseł; null = nie ustawiony, wyjątek = ustawiony, ale bez tokenu. Nie w wątku UI.</summary>
    public static UpdateAccess? Load(AppConfig cfg)
    {
        if (ConfiguredRepo(cfg) is not { } repo) return null;
        var token = Secrets?.Get(TargetFor(repo));
        if (string.IsNullOrWhiteSpace(token))
            throw new UpdateAccessException(L.T($"Nie ma zapisanego tokenu do wersji testowych ({repo}) albo magazyn haseł systemu jest zablokowany."));
        return new UpdateAccess(repo, token);
    }

    /// <summary>Zapisuje token w magazynie systemu, a w ustawieniach samo repozytorium. Nie w wątku UI.</summary>
    public void Save(AppConfig cfg)
    {
        if (Secrets is not { } store) throw new InvalidOperationException(L.T("Magazyn haseł systemu jest niedostępny."));
        store.Set(TargetFor(Repo), Repo, _token);
        if (ConfiguredRepo(cfg) is { } old && TargetFor(old) != TargetFor(Repo)) store.Delete(TargetFor(old));
        cfg.ExperimentalRepo = Repo;
    }

    /// <summary>
    /// Okno dostępu: sprawdza wpisane dane na GitHubie i dopiero wtedy zapisuje. Pusty token = zostaje zapisany wcześniej
    /// dla tego samego repozytorium. Wyjątek z komunikatem = nic się nie zmieniło.
    /// </summary>
    public static Task CheckAndSaveAsync(AppConfig cfg, string repo, string token, CancellationToken ct = default) =>
        CheckAndSaveAsync(cfg, repo, token, (r, t) => new UpdateAccess(r, t), ct);

    internal static async Task CheckAndSaveAsync(AppConfig cfg, string repo, string token, Func<string, string, UpdateAccess> create, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(token) && ParseRepo(repo) is { } same)
        {
            token = await Task.Run(() => Secrets?.Get(TargetFor(same)), ct).ConfigureAwait(false) ?? "";
            if (token.Length == 0) throw new UpdateAccessException(L.T("Wklej token do tego repozytorium."));
        }
        var access = create(repo, token);
        await access.CheckAsync(ct).ConfigureAwait(false);
        await Task.Run(() => access.Save(cfg), ct).ConfigureAwait(false);
    }

    /// <summary>Usuwa token i adres. Nie w wątku UI.</summary>
    public static void Remove(AppConfig cfg)
    {
        if (ConfiguredRepo(cfg) is { } repo && Secrets is { } store)
        {
            store.Delete(TargetFor(repo));
            if (store.Exists(TargetFor(repo))) throw new InvalidOperationException(L.T("Token nadal jest w magazynie haseł systemu. Odblokuj magazyn i spróbuj ponownie."));
        }
        cfg.ExperimentalRepo = null;
    }

    // ---------------------------------------------------------- GitHub

    /// <summary>Lista wydań, także testowych. Zwraca dokument do zwolnienia przez wołającego.</summary>
    internal Task<JsonDocument> ReleasesAsync(CancellationToken ct = default) => JsonAsync("releases?per_page=30", ct);

    /// <summary>Jedno wydanie po tagu.</summary>
    internal Task<JsonDocument> ReleaseAsync(string tag, CancellationToken ct = default) => JsonAsync("releases/tags/" + Uri.EscapeDataString(tag), ct);

    /// <summary>Sprawdza repozytorium i token (okno dostępu, przed zapisem). Wyjątek z komunikatem, gdy nie działa.</summary>
    public async Task CheckAsync(CancellationToken ct = default)
    {
        using var _ = await ReleasesAsync(ct).ConfigureAwait(false);
    }

    async Task<JsonDocument> JsonAsync(string path, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            using var resp = await GetAsync(new Uri(Api, $"repos/{Repo}/{path}"), "application/vnd.github+json", limit.Token).ConfigureAwait(false);
            await using var stream = await resp.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
            return await JsonDocument.ParseAsync(stream, cancellationToken: limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException(L.T("GitHub nie odpowiada. Spróbuj ponownie później."), ex);
        }
    }

    /// <summary>GET z tokenem tylko dla API; udana odpowiedź (same nagłówki) albo wyjątek.</summary>
    internal async Task<HttpResponseMessage> GetAsync(Uri uri, string accept, CancellationToken ct)
    {
        for (int hop = 0; ; hop++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            req.Headers.Accept.ParseAdd(accept);
            bool api = IsApi(uri);
            if (api) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
            var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode) return resp;
            using (resp)
            {
                if ((int)resp.StatusCode is 301 or 302 or 303 or 307 or 308 && resp.Headers.Location is { } location && hop < MaxRedirects)
                {
                    uri = Next(uri, location);
                    continue;
                }
                if (api) ThrowIfDenied(resp);
                resp.EnsureSuccessStatusCode();
                throw new HttpRequestException(L.T("GitHub odpowiedział w nieoczekiwany sposób."), null, resp.StatusCode); // np. 304 albo za dużo przekierowań
            }
        }
    }

    /// <summary>Ten sam protokół, serwer i port co API.</summary>
    bool IsApi(Uri uri) => Uri.Compare(uri, Api, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0;

    /// <summary>Adres przekierowania; z https nigdy na nieszyfrowany.</summary>
    internal static Uri Next(Uri from, Uri location)
    {
        var next = new Uri(from, location);
        if (next.Scheme != Uri.UriSchemeHttps && next.Scheme != from.Scheme)
            throw new HttpRequestException(L.T("GitHub odpowiedział w nieoczekiwany sposób."));
        return next;
    }

    void ThrowIfDenied(HttpResponseMessage resp)
    {
        switch (resp.StatusCode)
        {
            case HttpStatusCode.Unauthorized:
                throw new UpdateAccessException(L.T("GitHub odrzucił token do wersji testowych: wygasł, został cofnięty albo jest niepełny."));
            case HttpStatusCode.TooManyRequests:
            case HttpStatusCode.Forbidden when resp.Headers.TryGetValues("X-RateLimit-Remaining", out var left) && left.FirstOrDefault() == "0":
                throw new HttpRequestException(L.T("GitHub chwilowo ogranicza liczbę zapytań. Spróbuj ponownie później."), null, resp.StatusCode);
            // GitHub nie zdradza, że prywatne repozytorium istnieje: brak uprawnień to też 404.
            case HttpStatusCode.Forbidden or HttpStatusCode.NotFound:
                throw new UpdateAccessException(L.T($"Token nie ma dostępu do {Repo} albo nie ma takiego repozytorium. Token musi obejmować to repozytorium i mieć uprawnienie „Contents: Read-only”."));
        }
    }
}
