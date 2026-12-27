using System.Net;
using System.Text;
using System.Text.Json;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>Serwer modeli udawany w tym samym procesie: lista jak z Lemonade, odpowiedzi podane przez test.</summary>
sealed class FakeModelServer : IDisposable
{
    readonly HttpListener _http = new();
    public int Port { get; }
    public string Address => $"http://localhost:{Port}/v1";
    public Dictionary<string, string> Replies { get; } = new();
    public Func<JsonElement, string>? Chat { get; set; }
    /// <summary>Filtr przed serwerem: te adresy odpowiadają samym 403.</summary>
    public Func<string, bool>? Blocks { get; set; }
    public bool AskedWithLength { get; private set; }

    public FakeModelServer()
    {
        LocalModelServer.ListLimit = Timeout.InfiniteTimeSpan; // wynik testu nie zależy od zajętej puli wątków
        for (Port = 43100 + Environment.ProcessId % 500; ; Port++)
        {
            try
            {
                _http.Prefixes.Clear();
                _http.Prefixes.Add($"http://localhost:{Port}/");
                _http.Start();
                break;
            }
            catch (HttpListenerException) when (Port < 45000) { _http = new HttpListener(); }
        }
        _ = Task.Run(ServeAsync);
    }

    async Task ServeAsync()
    {
        while (_http.IsListening)
        {
            HttpListenerContext c;
            try { c = await _http.GetContextAsync(); }
            catch (Exception) { return; }
            string? reply;
            if (Blocks?.Invoke(c.Request.Url!.AbsolutePath) == true)
            {
                c.Response.StatusCode = 403;
                c.Response.Close();
                continue;
            }
            if (c.Request.HttpMethod == "POST")
            {
                AskedWithLength = c.Request.ContentLength64 > 0;
                using var doc = await JsonDocument.ParseAsync(c.Request.InputStream);
                reply = Chat?.Invoke(doc.RootElement) is { } text ? JsonSerializer.Serialize(new { choices = new[] { new { message = new { content = text } } } }) : null;
            }
            else reply = Replies.GetValueOrDefault(c.Request.Url!.AbsolutePath);
            c.Response.StatusCode = reply == null ? 404 : 200;
            c.Response.ContentType = "application/json";
            c.Response.Close(Encoding.UTF8.GetBytes(reply ?? """{"error":{"message":"nie ma"}}"""), false);
        }
    }

    public void Dispose() => _http.Close();
}

public class LocalModelTests
{
    const string Lemonade = """
        {"object":"list","data":[
          {"id":"Qwen-B","labels":["chat"],"recipe":"llamacpp"},
          {"id":"Embed","labels":["embeddings"],"recipe":"llamacpp"},
          {"id":"Whisper","labels":["transcription"],"recipe":"whispercpp"},
          {"id":"Qwen-A","labels":["chat","vision"],"recipe":"llamacpp"},
          {"id":"dostawca.model","labels":["chat"],"recipe":"cloud"},
          {"id":"nomic-embed-text"},
          {"id":"Llama"}]}
        """;

    [Fact]
    public async Task Lists_only_models_that_talk_and_run_on_the_server()
    {
        using var fake = new FakeModelServer { Replies = { ["/v1/models"] = Lemonade, ["/v1/health"] = """{"model_loaded":"Qwen-B","all_models_loaded":[{"model_name":"Qwen-B"},{"model_name":"Embed"}]}""" } };
        var models = await LocalModelServer.At($"localhost:{fake.Port}")!.ListAsync(default);
        Assert.Equal([new("Qwen-B", true), new("Qwen-A", false), new("Llama", false)], models);
        Assert.Equal(fake.Address, (await LocalModelServer.FindAsync(default, [1, fake.Port]))!.Address);

        // Serwer bez /health (np. Ollama): nie wiadomo, co jest wczytane, więc bez ostrzeżenia.
        fake.Replies.Remove("/v1/health");
        models = await LocalModelServer.At(fake.Address)!.ListAsync(default);
        Assert.All(models, m => Assert.Null(m.Loaded));
        Assert.Null(LocalModelChoice.Warning("Llama", models));
    }

    [Fact]
    public async Task Says_plainly_what_is_wrong_with_the_server()
    {
        Assert.Contains("nie odpowiada", (await Assert.ThrowsAsync<IOException>(() => LocalModelServer.At("http://localhost:1/v1")!.ListAsync(default))).Message);
        Assert.Null(await LocalModelServer.FindAsync(default, [1]));
        using var fake = new FakeModelServer { Replies = { ["/v1/models"] = "<html>" } };
        var server = LocalModelServer.At(fake.Address)!;
        Assert.Contains("nie rozumie", (await Assert.ThrowsAsync<IOException>(() => server.ListAsync(default))).Message);
        fake.Replies["/v1/models"] = "{}";
        Assert.Contains("nie jest serwer modeli", (await Assert.ThrowsAsync<IOException>(() => server.ListAsync(default))).Message);
        Assert.Contains("404. nie ma", (await Assert.ThrowsAnyAsync<IOException>(() => server.AskAsync("x", "a", "b", default))).Message);
    }

    [Fact]
    public async Task Question_carries_the_chosen_model_and_its_length()
    {
        using var fake = new FakeModelServer { Chat = q => $"{q.GetProperty("model")}: {q.GetProperty("messages")[1].GetProperty("content")}" };
        Assert.Equal("Qwen-B: ąę?", await LocalModelServer.At(fake.Address)!.AskAsync("Qwen-B", "zasady", "ąę?", default));
        Assert.True(fake.AskedWithLength); // proste serwery nie czytają treści wysłanej w częściach
    }

    /// <summary>Lista szła spod /v1, a pytania filtr przepuszczał tylko pod /api/v1: kończyły się samym „403”.</summary>
    [Fact]
    public async Task Questions_get_through_a_filter_that_passes_only_the_other_address()
    {
        using var fake = new FakeModelServer
        {
            Replies = { ["/v1/models"] = """{"data":[{"id":"Llama"}]}""", ["/api/v1/health"] = """{"all_models_loaded":[{"model_name":"Llama"}]}""" },
            Blocks = path => path.StartsWith("/v1/") && path != "/v1/models",
            Chat = _ => "tak",
        };
        var server = LocalModelServer.At($"localhost:{fake.Port}")!;
        Assert.Equal([new("Llama", true)], await server.ListAsync(default));
        Assert.Equal("tak", await server.AskAsync("Llama", "a", "b", default));

        // Żaden adres nie przepuszcza: powód z pierwszego. Adres podany ze ścieżką zostaje taki, jaki jest.
        fake.Blocks = path => path.StartsWith("/v1/");
        fake.Chat = null;
        Assert.Contains("403", (await Assert.ThrowsAnyAsync<IOException>(() => server.AskAsync("Llama", "a", "b", default))).Message);
        Assert.Contains("404", (await Assert.ThrowsAnyAsync<IOException>(() => LocalModelServer.At($"localhost:{fake.Port}/api/v1")!.AskAsync("Llama", "a", "b", default))).Message);
    }

    [Theory]
    [InlineData("SDXL-Base-1.0", false)]
    [InlineData("SD-1.5", false)]
    [InlineData("Flux-2-Klein-4B", false)]
    [InlineData("flux1-schnell", false)]
    [InlineData("Qwen-Image-Edit", false)]
    [InlineData("autor--stable-diffusion-xl", false)]
    [InlineData("kokoro-v1", false)]
    [InlineData("whisper-large", false)]
    [InlineData("Qwen3-Coder-30B", true)]
    [InlineData("autor--Gemma-4-E4B-Imagine", true)]
    [InlineData("LFM2-Influx-1B", true)]
    [InlineData("GPT-OSS-20b-sdq", true)]
    public async Task Without_labels_the_name_tells_what_the_model_is_for(string id, bool talks)
    {
        using var fake = new FakeModelServer { Replies = { ["/v1/models"] = JsonSerializer.Serialize(new { data = new[] { new { id } } }) } };
        Assert.Equal(talks ? 1 : 0, (await LocalModelServer.At(fake.Address)!.ListAsync(default)).Count);
    }

    [Theory]
    [InlineData("localhost:13305", "http://localhost:13305/v1", true)]
    [InlineData(" http://localhost:13305/api/v1/ ", "http://localhost:13305/api/v1", true)]
    [InlineData("https://nas:8443", "https://nas:8443/v1", false)]
    [InlineData("127.0.0.1:1234/v1", "http://127.0.0.1:1234/v1", true)]
    [InlineData("", null, false)]
    [InlineData("ftp://nas", null, false)]
    [InlineData("http://jan:haslo@nas/v1", null, false)]
    public void Address_may_be_written_loosely(string text, string? address, bool here)
    {
        var server = LocalModelServer.At(text);
        Assert.Equal(address, server?.Address);
        if (server != null) Assert.Equal(here, server.IsThisComputer);
    }

    [Fact]
    public void Ignored_models_sink_and_a_missing_one_is_never_replaced()
    {
        LocalModel[] models = [new("b", false), new("a", false), new("c", true), new("d", true)];
        var rows = LocalModelChoice.Rows(models, ["d"]);
        Assert.Equal(["c", "a", "b", "d"], rows.Select(r => r.Id));
        Assert.Equal([true, true, true, false], rows.Select(r => r.CanChoose));
        Assert.Null(LocalModelChoice.Warning("c", models));
        Assert.Contains("nie jest teraz wczytany", LocalModelChoice.Warning("a", models));
        Assert.Contains("„x” nie ma już", LocalModelChoice.Warning("x", models));
        Assert.Contains("zostaje: x", LocalModelChoice.Warning("x", null));
        Assert.Contains("Wybierz", LocalModelChoice.Warning("", models));
    }

    // ------------------------------------------------------------------ odpowiedzi

    static readonly string[] Targets = ["/mnt/dysk/Zdjęcia", "/mnt/dysk/Praca"];

    [Fact]
    public void Reads_answers_wrapped_in_text_thinking_and_code_marks()
    {
        var hints = TidyHints.Read("""
            <think>może [{"n":1,"do":"delete"}]?</think>
            Oto lista:
            ```json
            [{"n":1,"do":"move","to":2,"why":"umowa z pracy"}, {"n":"2","do":"delete","why":"stary instalator"},
             {"n":3,"do":"keep"}]
            ```
            """, 3, Targets, canDelete: true);
        Assert.Equal(new TidyHint(TidyAction.Move, Targets[1], "umowa z pracy"), hints[0]);
        Assert.Equal(new TidyHint(TidyAction.Delete, null, "stary instalator"), hints[1]);
        Assert.Equal(new TidyHint(TidyAction.Keep, null, ""), hints[2]);
        Assert.Single(TidyHints.Read("""{"items":[{"n":2,"do":"keep","why":"ł"}]}""", 3, Targets, true));
    }

    [Fact]
    public void Cut_or_invented_answers_do_no_harm()
    {
        // Urwana odpowiedź oddaje to, co przyszło całe.
        Assert.Equal([0], TidyHints.Read("""[{"n":1,"do":"keep","why":"ą"},{"n":2,"do":"del""", 3, Targets, true).Keys);
        var hints = TidyHints.Read("""
            [{"n":0,"do":"delete"},{"n":9,"do":"delete"},{"n":1,"do":"rm -rf /"},{"n":2,"do":"move","to":"/etc"},{"n":3,"do":"delete","why":"x"},null,5,"a"]
            """, 3, Targets, canDelete: false);
        Assert.Equal(new TidyHint(TidyAction.Move, null, ""), Assert.Single(hints).Value);
        Assert.Empty(TidyHints.Read("Nie wiem.", 3, Targets, true));
        Assert.True(TidyHints.Read($$"""[{"n":1,"do":"keep","why":"{{new string('a', 500)}}\n\u202Ebc"}]""", 1, Targets, true)[0].Reason.Length <= 91);
    }

    /// <summary>Przy 622 GB kopii model radził „zostaw wszystko”: nie wiedział, że to kopie, a usuwać i tak nie mógł.</summary>
    [Fact]
    public void Model_knows_which_files_are_copies()
    {
        Assert.Contains("tylko do odczytu", TidyHints.Needless(TidyGroup.Same, readOnly: true));
        Assert.Null(TidyHints.Needless(TidyGroup.Same, readOnly: false));
        Assert.Null(TidyHints.Needless(TidyGroup.Media, readOnly: true));

        var copies = TidyHints.Instructions(TidyGroup.Same, canDelete: true, "Polish");
        Assert.Contains("identical file", copies);
        Assert.DoesNotContain("Never choose", copies);
        var photos = TidyHints.Instructions(TidyGroup.Media, canDelete: true, "Polish");
        Assert.Contains("Never choose \"delete\" for personal documents, photos", photos);
        Assert.DoesNotContain("spare copy", photos);
        var readOnly = TidyHints.Instructions(TidyGroup.Media, canDelete: false, "Polish");
        Assert.DoesNotContain("\"delete\"", readOnly);
        Assert.Contains("read-only", readOnly);
    }
}
