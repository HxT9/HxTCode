using System.Net;
using System.Text.Json.Nodes;
using HxTCode.Connections;

namespace HxTCode.Tests;

public class LocalOpenAiConnectionTests
{
    private static LocalOpenAiConnection Connect(FakeHandler handler, string model = "llama3") =>
        new(new HttpClient(handler)) { Url = "http://localhost:11434", Model = model };

    [Theory]
    [InlineData("http://localhost:11434", "http://localhost:11434/v1")]
    [InlineData("http://localhost:11434/", "http://localhost:11434/v1")]
    [InlineData("http://localhost:11434/v1", "http://localhost:11434/v1")]
    [InlineData(" http://localhost:1234/V1/ ", "http://localhost:1234/V1")]
    public void ApiRootAddsV1OnlyWhenMissing(string url, string expected) =>
        Assert.Equal(expected, LocalOpenAiConnection.ApiRoot(url));

    [Fact]
    public void StreamLineCarriesTheDeltaContent()
    {
        var delta = LocalOpenAiConnection.ParseStreamLine("data: {\"choices\":[{\"delta\":{\"content\":\"Hi\"}}]}", out bool done);
        Assert.Equal(("Hi", null, null), delta);
        Assert.False(done);
    }

    [Theory]
    [InlineData("reasoning_content")]
    [InlineData("reasoning")]
    public void StreamLineCarriesTheThinking(string field)
    {
        var delta = LocalOpenAiConnection.ParseStreamLine($"data: {{\"choices\":[{{\"delta\":{{\"{field}\":\"hmm\"}}}}]}}", out _);
        Assert.Equal((null, "hmm", null), delta);
    }

    [Fact]
    public void NullFieldsCarryNothing()
    {
        var delta = LocalOpenAiConnection.ParseStreamLine("data: {\"choices\":[{\"delta\":{\"content\":null,\"reasoning_content\":null}}]}", out _);
        Assert.Equal((null, null, null), delta);
    }

    [Theory]
    [InlineData("")]
    [InlineData(": keep-alive")]
    [InlineData("event: message")]
    [InlineData("data: {\"choices\":[{\"delta\":{\"role\":\"assistant\"}}]}")]
    [InlineData("data: not json")]
    public void OtherStreamLinesCarryNothing(string line)
    {
        Assert.Equal((null, null, null), LocalOpenAiConnection.ParseStreamLine(line, out bool done));
        Assert.False(done);
    }

    [Fact]
    public void DoneEndsTheStream()
    {
        Assert.Equal((null, null, null), LocalOpenAiConnection.ParseStreamLine("data: [DONE]", out bool done));
        Assert.True(done);
    }

    [Fact]
    public void ErrorInTheStreamThrows()
    {
        var e = Assert.Throws<ConnectionException>(() =>
            LocalOpenAiConnection.ParseStreamLine("data: {\"error\":{\"message\":\"model crashed\"}}", out _));
        Assert.Equal("model crashed", e.Message);
    }

    [Fact]
    public async Task ModelsAreReadFromDataIdsAndSorted()
    {
        var handler = new FakeHandler((_, _) =>
            FakeHandler.Text("{\"object\":\"list\",\"data\":[{\"id\":\"qwen3\"},{\"id\":\"Gemma\"},{\"id\":\"\"},{\"id\":\"llama3\"}]}"));

        IReadOnlyList<string> models = await Connect(handler).ListModelsAsync();

        Assert.Equal(["Gemma", "llama3", "qwen3"], models);
        Assert.Equal(HttpMethod.Get, handler.Requests[0].Request.Method);
        Assert.Equal("http://localhost:11434/v1/models", handler.Requests[0].Request.RequestUri!.ToString());
    }

    [Fact]
    public async Task ChatSendsModelStreamAndMessages()
    {
        var handler = new FakeHandler((_, _) => FakeHandler.Text("data: [DONE]\n\n", type: "text/event-stream"));
        ChatMessage[] messages = [new(ChatRole.System, "be brief"), new(ChatRole.User, "hi"), new(ChatRole.Assistant, "hello")];

        await Streams.Collect(Connect(handler).ChatAsync(messages));

        var (request, body) = handler.Requests.Single();
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("http://localhost:11434/v1/chat/completions", request.RequestUri!.ToString());
        JsonNode json = JsonNode.Parse(body!)!;
        Assert.Equal("llama3", json["model"]!.GetValue<string>());
        Assert.True(json["stream"]!.GetValue<bool>());
        Assert.Equal(["system", "user", "assistant"], json["messages"]!.AsArray().Select(m => m!["role"]!.GetValue<string>()));
        Assert.Equal("hi", json["messages"]![1]!["content"]!.GetValue<string>());
    }

    [Fact]
    public async Task ChatAsksForUsageAndTimings()
    {
        var handler = new FakeHandler((_, _) => FakeHandler.Text("data: [DONE]\n\n", type: "text/event-stream"));

        await Streams.Collect(Connect(handler).ChatAsync([new(ChatRole.User, "hi")]));

        JsonNode json = JsonNode.Parse(handler.Requests.Single().Body!)!;
        Assert.True(json["stream_options"]!["include_usage"]!.GetValue<bool>());
        Assert.True(json["timings_per_token"]!.GetValue<bool>());
    }

    [Fact]
    public void StreamLineCarriesLlamaCppTimings()
    {
        const string line = "data: {\"choices\":[{\"delta\":{\"content\":\"x\"}}],\"timings\":{\"cache_n\":7,\"prompt_n\":13," +
            "\"prompt_per_second\":52.5,\"predicted_n\":5,\"predicted_per_second\":269.75}}";

        LocalOpenAiConnection.ParseStreamLine(line, out _, out ChatStats? stats);

        Assert.Equal(new ChatStats(20, 7, 5, 52.5, 269.75), stats);
    }

    // HxT Model Engine also says the speed over the last moments.
    [Fact]
    public void StreamLineCarriesTheSpeedNow()
    {
        const string line = "data: {\"choices\":[{\"delta\":{\"content\":\"x\"}}],\"timings\":{\"cache_n\":0,\"prompt_n\":10," +
            "\"prompt_per_second\":500,\"predicted_n\":40,\"predicted_per_second\":20.5,\"predicted_per_second_now\":27.25}}";

        LocalOpenAiConnection.ParseStreamLine(line, out _, out ChatStats? stats);

        Assert.Equal(new ChatStats(10, 0, 40, 500, 20.5, OutputPerSecondNow: 27.25), stats);
    }

    // A chunk with no choices (the prompt's progress) carries no text, and doesn't break.
    [Fact]
    public void AChunkWithEmptyChoicesHasNoText() =>
        Assert.Equal((null, null, null), LocalOpenAiConnection.ParseStreamLine(
            "data: {\"choices\":[],\"prompt_progress\":{\"total\":10,\"cache\":0,\"processed\":5,\"time_ms\":1}}", out _));

    // While the prompt is read (HxT Model Engine, llama.cpp): how far it is, cached tokens counted in.
    [Fact]
    public void StreamLineCarriesPromptProgress()
    {
        const string line = "data: {\"choices\":[],\"prompt_progress\":{\"total\":2600,\"cache\":800,\"processed\":1200," +
            "\"time_ms\":500,\"tokens_per_second\":800}}";

        LocalOpenAiConnection.ParseStreamLine(line, out _, out ChatStats? stats);

        Assert.Equal(new ChatStats(2600, 800, 0, 800, 0, new PromptRead(1200, 2600)), stats);
    }

    // llama.cpp says no speed: it comes from the time and the tokens read (not the cached ones).
    [Fact]
    public void PromptProgressWithoutASpeedGetsOneFromItsTime()
    {
        const string line = "data: {\"choices\":[],\"prompt_progress\":{\"total\":1000,\"cache\":200,\"processed\":600,\"time_ms\":200}}";

        LocalOpenAiConnection.ParseStreamLine(line, out _, out ChatStats? stats);

        Assert.Equal(2000, stats!.PromptPerSecond);
        Assert.Equal(new PromptRead(600, 1000), stats.Reading);
    }

    [Fact]
    public void StreamLineCarriesOpenAiUsage()
    {
        const string line = "data: {\"choices\":[],\"usage\":{\"completion_tokens\":4,\"prompt_tokens\":18,\"prompt_tokens_details\":{\"cached_tokens\":6}}}";

        LocalOpenAiConnection.ParseStreamLine(line, out _, out ChatStats? stats);

        Assert.Equal(new ChatStats(18, 6, 4), stats);
    }

    [Fact]
    public void AStreamLineWithoutNumbersHasNoStats()
    {
        LocalOpenAiConnection.ParseStreamLine("data: {\"choices\":[{\"delta\":{\"content\":\"Hi\"}}]}", out _, out ChatStats? stats);

        Assert.Null(stats);
    }

    [Fact]
    public async Task StatsComeAsChunks()
    {
        const string body = "data: {\"choices\":[{\"delta\":{\"content\":\"Hi\"}}],\"timings\":{\"prompt_n\":3,\"predicted_n\":1}}\n\ndata: [DONE]\n\n";
        var handler = new FakeHandler((_, _) => FakeHandler.Text(body, type: "text/event-stream"));

        var chunks = new List<ChatChunk>();
        await foreach (ChatChunk chunk in Connect(handler).ChatAsync([new(ChatRole.User, "hi")]))
            chunks.Add(chunk);

        Assert.Equal(new ChatStats(3, 0, 1), Assert.Single(chunks, c => c.Kind == ChunkKind.Stats).Stats);
    }

    [Theory]
    [InlineData("http://localhost:11434")]
    [InlineData("http://localhost:11434/v1/")]
    public async Task ContextSizeComesFromProps(string url)
    {
        var handler = new FakeHandler((_, _) => FakeHandler.Text("{\"default_generation_settings\":{\"n_ctx\":131072}}"));
        var connection = new LocalOpenAiConnection(new HttpClient(handler)) { Url = url, Model = "my model" };

        Assert.Equal(131072, await connection.ContextSizeAsync());
        Assert.Equal("http://localhost:11434/props?model=my%20model", handler.Requests[0].Request.RequestUri!.AbsoluteUri);
    }

    [Fact]
    public async Task AnApiKeyGoesWithEveryRequest()
    {
        var handler = new FakeHandler((request, _) => request.RequestUri!.AbsolutePath switch {
            "/v1/models" => FakeHandler.Text("{\"data\":[]}"),
            "/v1/chat/completions" => FakeHandler.Text("data: [DONE]\n", type: "text/event-stream"),
            _ => FakeHandler.Text("{}"),
        });
        LocalOpenAiConnection connection = Connect(handler);
        connection.ApiKey = " sk-123 ";

        await connection.ListModelsAsync();
        await foreach (ChatChunk _ in connection.ChatAsync([new(ChatRole.User, "hi")])) { }
        await connection.ContextSizeAsync();

        Assert.Equal(3, handler.Requests.Count);
        Assert.All(handler.Requests, r => Assert.Equal("Bearer sk-123", r.Request.Headers.Authorization?.ToString()));
    }

    [Fact]
    public async Task NoApiKeyMeansNoAuthorization()
    {
        var handler = new FakeHandler((_, _) => FakeHandler.Text("{\"data\":[]}"));

        await Connect(handler).ListModelsAsync();

        Assert.Null(handler.Requests[0].Request.Headers.Authorization);
    }

    [Fact]
    public async Task NoPropsMeansNoContextSize()
    {
        var handler = new FakeHandler((_, _) => FakeHandler.Text("not found", System.Net.HttpStatusCode.NotFound, "text/plain"));

        Assert.Null(await Connect(handler).ContextSizeAsync());
    }

    [Fact]
    public async Task ToolsAndToolMessagesGoInTheRequest()
    {
        var handler = new FakeHandler((_, _) => FakeHandler.Text("data: [DONE]\n\n", type: "text/event-stream"));
        var call = new ToolCall("call_1", "read_file", "{\"path\":\"a.cs\"}");
        ChatMessage[] messages = [
            new(ChatRole.User, "read a.cs"),
            new(ChatRole.Assistant, "", [call]),
            new(ChatRole.Tool, "1  x", ToolCallId: "call_1"),
        ];
        var spec = new ToolSpec("read_file", "Read a file", new JsonObject { ["type"] = "object" });

        await Streams.Collect(Connect(handler).ChatAsync(messages, [spec]));

        JsonNode json = JsonNode.Parse(handler.Requests.Single().Body!)!;
        JsonNode tool = json["tools"]![0]!;
        Assert.Equal("function", tool["type"]!.GetValue<string>());
        Assert.Equal("read_file", tool["function"]!["name"]!.GetValue<string>());
        Assert.Equal("object", tool["function"]!["parameters"]!["type"]!.GetValue<string>());
        JsonNode asked = json["messages"]![1]!["tool_calls"]![0]!;
        Assert.Equal("call_1", asked["id"]!.GetValue<string>());
        Assert.Equal("{\"path\":\"a.cs\"}", asked["function"]!["arguments"]!.GetValue<string>());
        Assert.Equal("tool", json["messages"]![2]!["role"]!.GetValue<string>());
        Assert.Equal("call_1", json["messages"]![2]!["tool_call_id"]!.GetValue<string>());
    }

    [Fact]
    public async Task NoToolsMeansNoToolsField()
    {
        var handler = new FakeHandler((_, _) => FakeHandler.Text("data: [DONE]\n\n", type: "text/event-stream"));

        await Streams.Collect(Connect(handler).ChatAsync([new(ChatRole.User, "hi")], []));

        Assert.Null(JsonNode.Parse(handler.Requests.Single().Body!)!["tools"]);
    }

    [Fact]
    public async Task StreamedToolCallsComeOutWholeAtTheEnd()
    {
        string stream =
            "data: {\"choices\":[{\"delta\":{\"content\":\"Let me look.\"}}]}\n\n" +
            "data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"id\":\"c9\",\"type\":\"function\",\"function\":{\"name\":\"glob\",\"arguments\":\"\"}}]}}]}\n\n" +
            "data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"function\":{\"arguments\":\"{\\\"pattern\\\":\"}}]}}]}\n\n" +
            "data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"function\":{\"arguments\":\"\\\"*.cs\\\"}\"}}]}}]}\n\n" +
            "data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"tool_calls\"}]}\n\n" +
            "data: [DONE]\n\n";
        var handler = new FakeHandler((_, _) => FakeHandler.Text(stream, type: "text/event-stream"));

        var chunks = new List<ChatChunk>();
        await foreach (ChatChunk chunk in Connect(handler).ChatAsync([new(ChatRole.User, "hi")]))
            chunks.Add(chunk);

        // What the model writes shows as it comes, then the whole call.
        Assert.Equal([ChunkKind.Text, ChunkKind.ToolWriting, ChunkKind.ToolWriting, ChunkKind.ToolCall], chunks.Select(c => c.Kind));
        Assert.Equal(["{\"pattern\":", "\"*.cs\"}"], chunks.Where(c => c.Kind == ChunkKind.ToolWriting).Select(c => c.Text));
        Assert.All(chunks.Where(c => c.Kind == ChunkKind.ToolWriting), c => Assert.Equal("glob", c.Call!.Name));
        Assert.Equal(new ToolCall("c9", "glob", "{\"pattern\":\"*.cs\"}"), chunks[3].Call);
    }

    [Fact]
    public async Task ChatJoinsThePiecesUntilDone()
    {
        string stream =
            "data: {\"choices\":[{\"delta\":{\"role\":\"assistant\"}}]}\n\n" +
            "data: {\"choices\":[{\"delta\":{\"content\":\"Hel\"}}]}\n\n" +
            "data: {\"choices\":[{\"delta\":{\"content\":\"lo\"}}]}\n\n" +
            "data: [DONE]\n\n" +
            "data: {\"choices\":[{\"delta\":{\"content\":\"ignored\"}}]}\n\n";
        var handler = new FakeHandler((_, _) => FakeHandler.Text(stream, type: "text/event-stream"));

        Assert.Equal("Hello", await Streams.Collect(Connect(handler).ChatAsync([new(ChatRole.User, "hi")])));
    }

    [Fact]
    public async Task ThinkingFieldsAndThinkTagsBothComeOutAsReasoning()
    {
        string stream =
            "data: {\"choices\":[{\"delta\":{\"reasoning_content\":\"plan \"}}]}\n\n" +
            "data: {\"choices\":[{\"delta\":{\"content\":\"<thi\"}}]}\n\n" +
            "data: {\"choices\":[{\"delta\":{\"content\":\"nk>more</think>Hi\"}}]}\n\n" +
            "data: [DONE]\n\n";
        var handler = new FakeHandler((_, _) => FakeHandler.Text(stream, type: "text/event-stream"));
        var thoughts = new System.Text.StringBuilder();

        string answer = await Streams.Collect(Connect(handler).ChatAsync([new(ChatRole.User, "hi")]), thoughts);

        Assert.Equal("Hi", answer);
        Assert.Equal("plan more", thoughts.ToString());
    }

    [Fact]
    public async Task ALoneLessThanAtTheEndIsStillAnswer()
    {
        string stream =
            "data: {\"choices\":[{\"delta\":{\"content\":\"a <\"}}]}\n\n" +
            "data: [DONE]\n\n";
        var handler = new FakeHandler((_, _) => FakeHandler.Text(stream, type: "text/event-stream"));

        Assert.Equal("a <", await Streams.Collect(Connect(handler).ChatAsync([new(ChatRole.User, "hi")])));
    }

    [Fact]
    public async Task ChatWithoutAModelSaysSoBeforeSending()
    {
        var handler = new FakeHandler((_, _) => FakeHandler.Text(""));

        var e = await Assert.ThrowsAsync<ConnectionException>(() => Streams.Collect(Connect(handler, model: "").ChatAsync([new(ChatRole.User, "hi")])));

        Assert.Contains("/settings", e.Message);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task ErrorStatusThrowsWithTheServersMessage()
    {
        var handler = new FakeHandler((_, _) =>
            FakeHandler.Text("{\"error\":{\"message\":\"model \\\"nope\\\" not found\"}}", HttpStatusCode.NotFound));

        var e = await Assert.ThrowsAsync<ConnectionException>(() => Streams.Collect(Connect(handler).ChatAsync([new(ChatRole.User, "hi")])));

        Assert.Equal("404 Not Found: model \"nope\" not found", e.Message);
    }

    [Fact]
    public async Task NonJsonModelListThrows()
    {
        var handler = new FakeHandler((_, _) => FakeHandler.Text("<html>hi</html>", type: "text/html"));

        await Assert.ThrowsAsync<ConnectionException>(() => Connect(handler).ListModelsAsync());
    }

    [Theory]
    [InlineData("")]
    [InlineData("localhost:11434")]
    [InlineData("ftp://localhost")]
    public async Task BadUrlThrowsWithoutSending(string url)
    {
        var handler = new FakeHandler((_, _) => FakeHandler.Text("{}"));
        var connection = Connect(handler);
        connection.Url = url;

        await Assert.ThrowsAsync<ConnectionException>(() => connection.ListModelsAsync());
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task UnreachableServerThrowsConnectionException()
    {
        var handler = new FakeHandler((_, _) => throw new HttpRequestException("connection refused"));

        var e = await Assert.ThrowsAsync<ConnectionException>(() => Connect(handler).ListModelsAsync());

        Assert.Contains("Can't reach http://localhost:11434", e.Message);
    }
}
