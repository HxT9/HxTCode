using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace HxTCode.Connections;

public sealed class ConnectionException(string message, Exception? inner = null) : Exception(message, inner)
{
    // The HTTP status the server answered with; 0 when it didn't answer.
    public int Status { get; init; }
}

// An OpenAI-compatible server: on this machine or the LAN (Ollama, LM Studio, llama.cpp...), or a
// hosted one with an API key.
public class LocalOpenAiConnection : IOpenAiConnection
{
    public const string TypeName = "local-openai";
    public const string DefaultUrl = "http://localhost:11434";

    // Shared: one socket pool for the whole app. Tests hand in their own.
    private static readonly HttpClient SharedClient = new() { Timeout = Timeout.InfiniteTimeSpan };

    private readonly HttpClient client;

    public LocalOpenAiConnection() : this(SharedClient) { }

    public LocalOpenAiConnection(HttpClient client) => this.client = client;

    public string Url { get; set; } = DefaultUrl;
    public string Model { get; set; } = "";
    public string ApiKey { get; set; } = "";

    // How hard the model thinks, and how this server is told (OpenRouter has its own way).
    public ThinkingLevel Thinking {
        get;
        set {
            field = value;
            ThinkingRefused = false;
        }
    }

    public ThinkingFormat ThinkingFormat { get; set; }

    // The server said no (400) to the thinking fields: they're left out until the level changes.
    [JsonIgnore]
    public bool ThinkingRefused { get; private set; }

    [JsonIgnore]
    public virtual string DisplayType => "OpenAI-compatible";

    // "http://host:port/", "http://host:port/v1" and "http://host:port/v1/" all mean the same API root.
    public static string ApiRoot(string url)
    {
        string root = url.Trim().TrimEnd('/');
        return root.EndsWith("/v1", StringComparison.OrdinalIgnoreCase) ? root : root + "/v1";
    }

    public async Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken cancel = default)
    {
        JsonNode? body = await ModelListAsync(cancel);
        var models = new List<string>();
        if (body?["data"] is JsonArray data)
            foreach (JsonNode? item in data)
                if (item?["id"]?.GetValue<string>() is { Length: > 0 } id)
                    models.Add(id);
        models.Sort(StringComparer.OrdinalIgnoreCase);
        return models;
    }

    public IAsyncEnumerable<ChatChunk> ChatAsync(IReadOnlyList<ChatMessage> messages, IReadOnlyList<ToolSpec>? tools = null,
        CancellationToken cancel = default) => ChatAsync(messages, tools, null, cancel);

    public async IAsyncEnumerable<ChatChunk> ChatAsync(IReadOnlyList<ChatMessage> messages, IReadOnlyList<ToolSpec>? tools,
        string? conversation, [EnumeratorCancellation] CancellationToken cancel = default)
    {
        if (string.IsNullOrWhiteSpace(Model))
            throw new ConnectionException("No model chosen. Pick one in /settings.");
        await BeforeChatAsync(cancel);

        var request = new JsonObject {
            ["model"] = Model,
            ["stream"] = true,
            // Token counts at the end (OpenAI), and counts and speeds with every piece (llama.cpp).
            ["stream_options"] = new JsonObject { ["include_usage"] = true },
            ["timings_per_token"] = true,
            ["messages"] = new JsonArray(messages.Select(MessageJson).ToArray()),
        };
        if (tools is { Count: > 0 })
            request["tools"] = new JsonArray(tools.Select(t => (JsonNode)new JsonObject {
                ["type"] = "function",
                ["function"] = new JsonObject {
                    ["name"] = t.Name,
                    ["description"] = t.Description,
                    ["parameters"] = t.Parameters.DeepClone(),
                },
            }).ToArray());

        foreach (var (name, value) in RequestFields() ?? [])
            request[name] = value?.DeepClone();
        JsonObject? thinking = ThinkingRefused ? null : ThinkingFields();
        foreach (var (name, value) in thinking ?? [])
            request[name] = value!.DeepClone();
        IReadOnlyDictionary<string, string>? headers = conversation is { Length: > 0 } ? ConversationHeaders(conversation) : null;
        HttpResponseMessage sent;
        try {
            sent = await Send(HttpMethod.Post, "/chat/completions", request, HttpCompletionOption.ResponseHeadersRead, cancel, headers);
        }
        catch (ConnectionException e) when (e.Status == 400 && thinking != null) {
            // Not every server knows them: ask again without.
            foreach (var (name, _) in thinking)
                request.Remove(name);
            ThinkingRefused = true;
            sent = await Send(HttpMethod.Post, "/chat/completions", request, HttpCompletionOption.ResponseHeadersRead, cancel, headers);
        }
        using HttpResponseMessage response = sent;
        using Stream stream = await response.Content.ReadAsStreamAsync(cancel);
        using var reader = new StreamReader(stream);
        var tags = new ThinkTagSplitter();
        var calls = new ToolCallAssembler();
        while (await reader.ReadLineAsync(cancel) is { } line) {
            var delta = ParseStreamLine(line, out bool done, out ChatStats? stats);
            if (done)
                break;
            if (!string.IsNullOrEmpty(delta.Reasoning))
                yield return ChatChunk.Thought(delta.Reasoning);
            if (!string.IsNullOrEmpty(delta.Content))
                foreach (ChatChunk chunk in tags.Feed(delta.Content))
                    yield return chunk;
            if (delta.ToolCalls != null)
                foreach (ChatChunk writing in calls.Feed(delta.ToolCalls))
                    yield return writing;
            if (stats != null)
                yield return ChatChunk.Usage(stats);
        }
        foreach (ChatChunk chunk in tags.Flush())
            yield return chunk;
        foreach (ToolCall call in calls.Build())
            yield return ChatChunk.ToolUse(call);
    }

    // The headers that tell a chat request which conversation it is part of; null: the server doesn't care.
    protected virtual IReadOnlyDictionary<string, string>? ConversationHeaders(string conversation) => null;

    // Runs before each chat request.
    protected virtual Task BeforeChatAsync(CancellationToken cancel) => Task.CompletedTask;

    // More fields for every chat request (sampling, say); null for none.
    protected virtual JsonObject? RequestFields() => null;

    // What goes in the request for the thinking level; null for nothing.
    protected virtual JsonObject? ThinkingFields() => (Thinking, ThinkingFormat) switch {
        (ThinkingLevel.Default, _) or (_, ThinkingFormat.None) => null,
        (_, ThinkingFormat.Effort) => new JsonObject { ["reasoning_effort"] = Connections.Thinking.Effort(Thinking) },
        _ => new JsonObject { ["thinking_budget_tokens"] = Connections.Thinking.Budget(Thinking) },
    };

    // Whether /thinking can do anything for this model.
    public virtual Task<bool> CanThinkAsync(CancellationToken cancel = default) => Task.FromResult(ThinkingFormat != ThinkingFormat.None);

    // /thinking's choices for the chosen model.
    public virtual async Task<ThinkingMenu> ThinkingMenuAsync(CancellationToken cancel = default) =>
        await CanThinkAsync(cancel) ? new ThinkingMenu(Connections.Thinking.Names, (int)Thinking)
        : new ThinkingMenu([], 0, "Pick a thinking format first: /settings, Endpoint and Model");

    // Picks choice `index` of `menu`.
    public virtual void PickThinking(ThinkingMenu menu, int index) => Thinking = (ThinkingLevel)index;

    // The level picked, as a word ("high"); "" when the server decides.
    [JsonIgnore]
    public virtual string ThinkingPicked => Thinking == ThinkingLevel.Default ? "" : Thinking.ToString().ToLowerInvariant();

    internal static JsonNode MessageJson(ChatMessage message)
    {
        var json = new JsonObject { ["role"] = RoleName(message.Role), ["content"] = message.Images is { Count: > 0 } images
            ? ContentParts(message.Content, images) : message.Content };
        if (message.ToolCalls is { Count: > 0 } calls)
            json["tool_calls"] = new JsonArray(calls.Select(c => (JsonNode)new JsonObject {
                ["id"] = c.Id,
                ["type"] = "function",
                ["function"] = new JsonObject { ["name"] = c.Name, ["arguments"] = c.Arguments },
            }).ToArray());
        if (message.ToolCallId != null)
            json["tool_call_id"] = message.ToolCallId;
        if (message.Role == ChatRole.Assistant && !string.IsNullOrEmpty(message.Reasoning))
            json["reasoning_content"] = message.Reasoning;
        return json;
    }

    // The text, then each picture as a data URL; one that can't be read any more becomes a note.
    private static JsonArray ContentParts(string text, IReadOnlyList<ChatImage> images)
    {
        var parts = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text });
        foreach (ChatImage image in images) {
            byte[]? bytes = null;
            try {
                if (new FileInfo(image.Path) is { Exists: true, Length: <= Images.MaxBytes })
                    bytes = File.ReadAllBytes(image.Path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            parts.Add(bytes == null
                ? new JsonObject { ["type"] = "text", ["text"] = $"(The image {image.Path} can't be read any more.)" }
                : new JsonObject {
                    ["type"] = "image_url",
                    ["image_url"] = new JsonObject { ["url"] = $"data:{image.MediaType};base64,{Convert.ToBase64String(bytes)}" },
                });
        }
        return parts;
    }

    // One line of the server-sent event stream: "data: {json}" carries a delta, "data: [DONE]" ends it.
    // Anything else (blank lines, comments, other fields) carries nothing. Servers name the thinking
    // "reasoning_content" (llama.cpp, vLLM, LM Studio) or "reasoning" (Ollama, OpenRouter).
    // Tool calls come as pieces, put together by ToolCallAssembler.
    internal static (string? Content, string? Reasoning, JsonArray? ToolCalls) ParseStreamLine(string line, out bool done) =>
        ParseStreamLine(line, out done, out _);

    // `stats` from llama.cpp's "timings" or else OpenAI's "usage"; null when the line has neither.
    internal static (string? Content, string? Reasoning, JsonArray? ToolCalls) ParseStreamLine(string line, out bool done, out ChatStats? stats)
    {
        done = false;
        stats = null;
        if (!line.StartsWith("data:", StringComparison.Ordinal))
            return default;
        string data = line[5..].Trim();
        if (data == "[DONE]") {
            done = true;
            return default;
        }
        JsonNode? chunk;
        try {
            chunk = JsonNode.Parse(data);
        }
        catch (JsonException) {
            return default;
        }
        if (chunk?["error"] is JsonNode error)
            throw new ConnectionException(ErrorText(error));
        if (chunk?["timings"] is JsonObject t) {
            int cached = Count(t["cache_n"]);
            stats = new ChatStats(Count(t["prompt_n"]) + cached, cached, Count(t["predicted_n"]),
                Number(t["prompt_per_second"]), Number(t["predicted_per_second"]), OutputPerSecondNow: Number(t["predicted_per_second_now"]));
        }
        else if (chunk?["prompt_progress"] is JsonObject p) {
            int total = Count(p["total"]), cached = Count(p["cache"]), processed = Count(p["processed"]);
            // llama.cpp says no speed: the tokens read (not taken from the cache) over the time.
            double speed = Number(p["tokens_per_second"]) is > 0 and var said ? said
                : Number(p["time_ms"]) is > 0 and var ms ? Math.Max(0, processed - cached) * 1000 / ms : 0;
            stats = new ChatStats(total, cached, 0, speed, 0, new PromptRead(processed, total));
        }
        else if (chunk?["usage"] is JsonObject u)
            stats = new ChatStats(Count(u["prompt_tokens"]), Count(u["prompt_tokens_details"]?["cached_tokens"]), Count(u["completion_tokens"]));
        // The last piece, with the usage, may have no choices at all.
        JsonNode? delta = chunk?["choices"] is JsonArray { Count: > 0 } choices ? choices[0]?["delta"] : null;
        return (Text(delta?["content"]), Text(delta?["reasoning_content"]) ?? Text(delta?["reasoning"]), delta?["tool_calls"] as JsonArray);
    }

    private static double Number(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue(out double number) ? number : 0;

    protected static int Count(JsonNode? node) => (int)Number(node);

    // What /models says, all of it.
    protected async Task<JsonNode?> ModelListAsync(CancellationToken cancel)
    {
        using HttpResponseMessage response = await Send(HttpMethod.Get, "/models", null, HttpCompletionOption.ResponseContentRead, cancel);
        return await ReadJson(response, cancel);
    }

    public virtual async Task<int?> ContextSizeAsync(CancellationToken cancel = default)
    {
        // llama.cpp's /props, next to /v1; with several models it wants the one asked about.
        string url = ApiRoot(Url)[..^3] + "/props" + (Model.Length > 0 ? "?model=" + Uri.EscapeDataString(Model) : "");
        try {
            using var request = Request(HttpMethod.Get, new Uri(url));
            using HttpResponseMessage response = await client.SendAsync(request, cancel);
            if (!response.IsSuccessStatusCode)
                return null;
            JsonNode? props = JsonNode.Parse(await response.Content.ReadAsStringAsync(cancel));
            int size = Count(props?["default_generation_settings"]?["n_ctx"]);
            return size > 0 ? size : null;
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or InvalidOperationException or UriFormatException) {
            return null;
        }
    }

    private static string? Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    private static string RoleName(ChatRole role) => role switch {
        ChatRole.System => "system",
        ChatRole.Assistant => "assistant",
        ChatRole.Tool => "tool",
        _ => "user",
    };

    private static string ErrorText(JsonNode error) =>
        error is JsonValue ? error.ToString() : error["message"]?.ToString() ?? error.ToJsonString();

    protected async Task<HttpResponseMessage> Send(HttpMethod method, string path, JsonNode? body,
        HttpCompletionOption completion, CancellationToken cancel, IReadOnlyDictionary<string, string>? headers = null)
    {
        string url = ApiRoot(Url) + path;
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || (uri.Scheme != "http" && uri.Scheme != "https"))
            throw new ConnectionException($"Not a valid URL: {Url}");

        using var request = Request(method, uri);
        foreach (var (name, value) in headers ?? new Dictionary<string, string>())
            request.Headers.TryAddWithoutValidation(name, value);
        if (body != null)
            request.Content = new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json");

        HttpResponseMessage response;
        try {
            response = await client.SendAsync(request, completion, cancel);
        }
        catch (HttpRequestException e) {
            throw new ConnectionException($"Can't reach {Url}: {e.Message}", e);
        }
        if (response.IsSuccessStatusCode)
            return response;

        using (response) {
            string text = await response.Content.ReadAsStringAsync(cancel);
            string detail = text;
            try {
                if (JsonNode.Parse(text)?["error"] is JsonNode error)
                    detail = ErrorText(error);
            }
            catch (JsonException) { }
            throw new ConnectionException($"{(int)response.StatusCode} {response.ReasonPhrase}: {detail}".TrimEnd(' ', ':')) {
                Status = (int)response.StatusCode,
            };
        }
    }

    private HttpRequestMessage Request(HttpMethod method, Uri uri)
    {
        var request = new HttpRequestMessage(method, uri);
        if (ApiKey.Trim() is { Length: > 0 } key)
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key);
        return request;
    }

    protected static async Task<JsonNode?> ReadJson(HttpResponseMessage response, CancellationToken cancel)
    {
        try {
            return JsonNode.Parse(await response.Content.ReadAsStringAsync(cancel));
        }
        catch (JsonException e) {
            throw new ConnectionException("The server didn't answer with JSON.", e);
        }
    }
}
