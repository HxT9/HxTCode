using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace HxTCode.Connections;

public sealed class ConnectionException(string message, Exception? inner = null) : Exception(message, inner);

// An OpenAI-compatible server on this machine or the LAN (Ollama, LM Studio, llama.cpp...). No API key.
public sealed class LocalOpenAiConnection : IOpenAiConnection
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

    [JsonIgnore]
    public string DisplayType => "OpenAI-compatible";

    // "http://host:port/", "http://host:port/v1" and "http://host:port/v1/" all mean the same API root.
    public static string ApiRoot(string url)
    {
        string root = url.Trim().TrimEnd('/');
        return root.EndsWith("/v1", StringComparison.OrdinalIgnoreCase) ? root : root + "/v1";
    }

    public async Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken cancel = default)
    {
        using HttpResponseMessage response = await Send(HttpMethod.Get, "/models", null, HttpCompletionOption.ResponseContentRead, cancel);
        JsonNode? body = await ReadJson(response, cancel);
        var models = new List<string>();
        if (body?["data"] is JsonArray data)
            foreach (JsonNode? item in data)
                if (item?["id"]?.GetValue<string>() is { Length: > 0 } id)
                    models.Add(id);
        models.Sort(StringComparer.OrdinalIgnoreCase);
        return models;
    }

    public async IAsyncEnumerable<ChatChunk> ChatAsync(IReadOnlyList<ChatMessage> messages, IReadOnlyList<ToolSpec>? tools = null,
        [EnumeratorCancellation] CancellationToken cancel = default)
    {
        if (string.IsNullOrWhiteSpace(Model))
            throw new ConnectionException("No model chosen. Pick one in /settings.");

        var request = new JsonObject {
            ["model"] = Model,
            ["stream"] = true,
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

        using HttpResponseMessage response = await Send(HttpMethod.Post, "/chat/completions", request, HttpCompletionOption.ResponseHeadersRead, cancel);
        using Stream stream = await response.Content.ReadAsStreamAsync(cancel);
        using var reader = new StreamReader(stream);
        var tags = new ThinkTagSplitter();
        var calls = new ToolCallAssembler();
        while (await reader.ReadLineAsync(cancel) is { } line) {
            var delta = ParseStreamLine(line, out bool done);
            if (done)
                break;
            if (!string.IsNullOrEmpty(delta.Reasoning))
                yield return ChatChunk.Thought(delta.Reasoning);
            if (!string.IsNullOrEmpty(delta.Content))
                foreach (ChatChunk chunk in tags.Feed(delta.Content))
                    yield return chunk;
            if (delta.ToolCalls != null)
                calls.Feed(delta.ToolCalls);
        }
        foreach (ChatChunk chunk in tags.Flush())
            yield return chunk;
        foreach (ToolCall call in calls.Build())
            yield return ChatChunk.ToolUse(call);
    }

    internal static JsonNode MessageJson(ChatMessage message)
    {
        var json = new JsonObject { ["role"] = RoleName(message.Role), ["content"] = message.Content };
        if (message.ToolCalls is { Count: > 0 } calls)
            json["tool_calls"] = new JsonArray(calls.Select(c => (JsonNode)new JsonObject {
                ["id"] = c.Id,
                ["type"] = "function",
                ["function"] = new JsonObject { ["name"] = c.Name, ["arguments"] = c.Arguments },
            }).ToArray());
        if (message.ToolCallId != null)
            json["tool_call_id"] = message.ToolCallId;
        return json;
    }

    // One line of the server-sent event stream: "data: {json}" carries a delta, "data: [DONE]" ends it.
    // Anything else (blank lines, comments, other fields) carries nothing. Servers name the thinking
    // "reasoning_content" (llama.cpp, vLLM, LM Studio) or "reasoning" (Ollama, OpenRouter).
    // Tool calls come as pieces, put together by ToolCallAssembler.
    internal static (string? Content, string? Reasoning, JsonArray? ToolCalls) ParseStreamLine(string line, out bool done)
    {
        done = false;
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
        JsonNode? delta = chunk?["choices"]?[0]?["delta"];
        return (Text(delta?["content"]), Text(delta?["reasoning_content"]) ?? Text(delta?["reasoning"]), delta?["tool_calls"] as JsonArray);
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

    private async Task<HttpResponseMessage> Send(HttpMethod method, string path, JsonNode? body,
        HttpCompletionOption completion, CancellationToken cancel)
    {
        string url = ApiRoot(Url) + path;
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || (uri.Scheme != "http" && uri.Scheme != "https"))
            throw new ConnectionException($"Not a valid URL: {Url}");

        using var request = new HttpRequestMessage(method, uri);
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
            throw new ConnectionException($"{(int)response.StatusCode} {response.ReasonPhrase}: {detail}".TrimEnd(' ', ':'));
        }
    }

    private static async Task<JsonNode?> ReadJson(HttpResponseMessage response, CancellationToken cancel)
    {
        try {
            return JsonNode.Parse(await response.Content.ReadAsStringAsync(cancel));
        }
        catch (JsonException e) {
            throw new ConnectionException("The server didn't answer with JSON.", e);
        }
    }
}
