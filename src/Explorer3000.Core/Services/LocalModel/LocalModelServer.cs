using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Explorer3000.Services;

/// <param name="Loaded">Null: serwer tego nie mówi.</param>
public sealed record LocalModel(string Id, bool? Loaded);

/// <summary>
/// Serwer modeli zgodny z API OpenAI. Program tylko czyta listę modeli i zadaje pytania: niczego sam nie wczytuje,
/// nie pobiera ani nie zmienia.
/// </summary>
public sealed partial class LocalModelServer
{
    /// <summary>Zwykłe adresy na tym komputerze: Lemonade (nowy i dawny port), Ollama, LM Studio, llama.cpp.</summary>
    static readonly int[] UsualPorts = [13305, 8000, 11434, 1234, 8080];

    /// <summary>Modele do czego innego niż rozmowa (etykiety Lemonade).</summary>
    static readonly HashSet<string> OtherWork = new(StringComparer.OrdinalIgnoreCase)
        { "transcription", "embeddings", "embedding", "reranking", "image", "tts", "audio-generation", "classification", "classifier", "3d", "video", "upscaling" };

    // Bez systemowego proxy: adres jest lokalny, a nazwy plików nie mają wychodzić na zewnątrz.
    static readonly HttpClient Http = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>Lista ma przyjść od razu. Testy go zdejmują: przy setkach testów naraz także miejscowa odpowiedź bywa późna.</summary>
    internal static TimeSpan ListLimit { get; set; } = TimeSpan.FromSeconds(5);
    /// <summary>Pierwsze pytanie wczytuje model z dysku, a to trwa.</summary>
    static readonly TimeSpan AnswerLimit = TimeSpan.FromMinutes(5);

    readonly Uri _base;

    LocalModelServer(Uri address) => _base = address;

    public string Address => _base.AbsoluteUri.TrimEnd('/');

    /// <summary>Czy to ten komputer: inaczej nazwy plików wychodzą poza niego.</summary>
    public bool IsThisComputer => _base.IsLoopback;

    /// <summary>„localhost:13305” to też adres. Null, gdy tekst nim nie jest.</summary>
    public static LocalModelServer? At(string? address)
    {
        address = address?.Trim() ?? "";
        if (address.Length == 0) return null;
        if (!address.Contains("://")) address = "http://" + address;
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || uri.Host.Length == 0 || uri.UserInfo.Length > 0) return null;
        var path = uri.AbsolutePath.TrimEnd('/');
        return new LocalModelServer(new Uri(uri.GetLeftPart(UriPartial.Authority) + (path.Length == 0 ? "/v1" : path) + "/"));
    }

    /// <summary>Pierwszy serwer, który odpowiada na zwykłym porcie tego komputera.</summary>
    public static async Task<LocalModelServer?> FindAsync(CancellationToken ct, IReadOnlyList<int>? ports = null)
    {
        var tries = (ports ?? UsualPorts).Select(async port =>
        {
            var server = At($"http://localhost:{port}/v1")!;
            try { return (await server.ListAsync(ct)).Count >= 0 ? server : null; }
            catch (Exception ex) when (ex is IOException) { return null; }
        });
        return (await Task.WhenAll(tries)).FirstOrDefault(s => s != null);
    }

    /// <summary>Modele do rozmowy, uruchamiane na serwerze. Tych, które serwer tylko pośredniczy do chmury, nie ma na liście.</summary>
    /// <exception cref="IOException">Serwer nie odpowiada albo odpowiada czymś innym.</exception>
    public async Task<IReadOnlyList<LocalModel>> ListAsync(CancellationToken ct)
    {
        var listed = await GetAsync<ModelList>("models", ct) is { Data: { } data } ? data : throw new IOException(L.T("To nie jest serwer modeli: nie podaje ich listy."));
        HashSet<string>? loaded = null;
        try
        {
            var health = await GetAsync<Health>("health", ct);
            if (health?.All != null || health?.Last != null)
                loaded = [.. (health.All ?? []).Select(m => m.Name).Append(health.Last).OfType<string>()];
        }
        catch (IOException) { } // tylko Lemonade ma ten adres
        return listed.Where(m => m is { Id.Length: > 0, Recipe: not "cloud" } && !IsOtherWork(m))
            .Select(m => new LocalModel(m.Id!, loaded?.Contains(m.Id!))).DistinctBy(m => m.Id).ToList();
    }

    static bool IsOtherWork(ListedModel m)
    {
        if (m.Labels is { Count: > 0 } labels) return labels.Any(OtherWork.Contains);
        return OtherName().IsMatch(m.Id!);
    }

    /// <summary>Serwer bez etykiet zostawia samą nazwę. Krótkie skróty tylko jako całe słowo: „sd” jest też w środku zwykłych nazw.</summary>
    [GeneratedRegex(@"embed|rerank|whisper|bge-|stable-diffusion|(?<![a-z0-9])(sdxl|sd\d*|flux\d*|image|kokoro|tts)(?![a-z0-9])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OtherName();

    /// <summary>Jedno pytanie, bez historii i bez „myślenia na głos”, z najbardziej powtarzalną odpowiedzią.</summary>
    public async Task<string> AskAsync(string model, string instructions, string question, CancellationToken ct)
    {
        var body = new Dictionary<string, object>
        {
            ["model"] = model,
            ["messages"] = new[] { new { role = "system", content = instructions }, new { role = "user", content = question } },
            ["temperature"] = 0,
            ["max_tokens"] = 4096,
            ["stream"] = false,
            ["enable_thinking"] = false,
            ["chat_template_kwargs"] = new { enable_thinking = false },
        };
        var answer = await SendAsync<Answer>(HttpMethod.Post, "chat/completions", JsonSerializer.Serialize(body), AnswerLimit, ct);
        return answer?.Choices is [{ Message.Content: { } text }, ..] ? text : throw new IOException(L.T("Model nie dał odpowiedzi."));
    }

    Task<T?> GetAsync<T>(string path, CancellationToken ct) => SendAsync<T>(HttpMethod.Get, path, null, ListLimit, ct);

    /// <summary>
    /// Lemonade ma to samo API pod /v1 i /api/v1, ale starsza wersja albo filtr przed nim może znać tylko drugie. Lista
    /// przychodziła wtedy z /v1, a pytanie kończyło się samym „403”. Pod adresem z /v1 program próbuje więc obu.
    /// </summary>
    async Task<T?> SendAsync<T>(HttpMethod method, string path, string? body, TimeSpan limit, CancellationToken ct)
    {
        try { return await SendAsync<T>(method, new Uri(_base, path), body, limit, ct); }
        catch (RefusedException first) when (first.Code is HttpStatusCode.Forbidden or HttpStatusCode.NotFound && _base.AbsolutePath == "/v1/")
        {
            try { return await SendAsync<T>(method, new Uri(_base, "/api/v1/" + path), body, limit, ct); }
            catch (RefusedException) { throw first; }
        }
    }

    static async Task<T?> SendAsync<T>(HttpMethod method, Uri address, string? body, TimeSpan limit, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, address);
        // Z podaną długością: JsonContent wysyła treść w częściach, a prostsze serwery tego nie czytają.
        if (body != null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        using var timed = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timed.CancelAfter(limit);
        try
        {
            using var response = await Http.SendAsync(request, timed.Token);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                var why = await ErrorOf(response, timed.Token);
                throw new RefusedException(response.StatusCode, L.T($"Serwer modeli odpowiedział: {(int)response.StatusCode}. {why}").TrimEnd());
            }
            return await response.Content.ReadFromJsonAsync<T>(timed.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new IOException(L.T("Serwer modeli nie odpowiedział na czas.")); }
        catch (HttpRequestException ex) { throw new IOException(L.T($"Serwer modeli nie odpowiada: {ex.Message}"), ex); }
        catch (JsonException ex) { throw new IOException(L.T("Serwer odpowiedział czymś, czego program nie rozumie."), ex); }
    }

    static async Task<string> ErrorOf(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var error = doc.RootElement.GetProperty("error");
            var text = error.ValueKind == JsonValueKind.String ? error.GetString() : error.GetProperty("message").GetString();
            return PathUtil.Printable(text is { Length: > 300 } ? text[..300] : text ?? "");
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { return ""; }
    }

    sealed class RefusedException(HttpStatusCode code, string message) : IOException(message)
    {
        public HttpStatusCode Code => code;
    }

    sealed record ModelList([property: JsonPropertyName("data")] List<ListedModel>? Data);
    sealed record ListedModel([property: JsonPropertyName("id")] string? Id, [property: JsonPropertyName("labels")] List<string>? Labels, [property: JsonPropertyName("recipe")] string? Recipe);
    sealed record Health([property: JsonPropertyName("model_loaded")] string? Last, [property: JsonPropertyName("all_models_loaded")] List<LoadedModel>? All);
    sealed record LoadedModel([property: JsonPropertyName("model_name")] string? Name);
    sealed record Answer([property: JsonPropertyName("choices")] List<Choice>? Choices);
    sealed record Choice([property: JsonPropertyName("message")] Message? Message);
    sealed record Message([property: JsonPropertyName("content")] string? Content);
}
