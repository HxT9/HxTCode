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

    public async IAsyncEnumerable<string> ChatAsync(IReadOnlyList<ChatMessage> messages,
        [EnumeratorCancellation] CancellationToken cancel = default)
    {
        if (string.IsNullOrWhiteSpace(Model))
            throw new ConnectionException("No model chosen. Pick one in /settings.");

        var request = new JsonObject {
            ["model"] = Model,
            ["stream"] = true,
            ["messages"] = new JsonArray(messages.Select(m => (JsonNode)new JsonObject {
                ["role"] = RoleName(m.Role),
                ["content"] = m.Content,
            }).ToArray()),
        };

        using HttpResponseMessage response = await Send(HttpMethod.Post, "/chat/completions", request, HttpCompletionOption.ResponseHeadersRead, cancel);
        using Stream stream = await response.Content.ReadAsStreamAsync(cancel);
        using var reader = new StreamReader(stream);
        while (await reader.ReadLineAsync(cancel) is { } line) {
            string? piece = ParseStreamLine(line, out bool done);
            if (done)
                yield break;
            if (!string.IsNullOrEmpty(piece))
                yield return piece;
        }
    }

    // One line of the server-sent event stream: "data: {json}" carries a piece, "data: [DONE]" ends it.
    // Anything else (blank lines, comments, other fields) carries nothing.
    internal static string? ParseStreamLine(string line, out bool done)
    {
        done = false;
        if (!line.StartsWith("data:", StringComparison.Ordinal))
            return null;
        string data = line[5..].Trim();
        if (data == "[DONE]") {
            done = true;
            return null;
        }
        JsonNode? chunk;
        try {
            chunk = JsonNode.Parse(data);
        }
        catch (JsonException) {
            return null;
        }
        if (chunk?["error"] is JsonNode error)
            throw new ConnectionException(ErrorText(error));
        return chunk?["choices"]?[0]?["delta"]?["content"]?.GetValue<string>();
    }

    private static string RoleName(ChatRole role) => role switch {
        ChatRole.System => "system",
        ChatRole.Assistant => "assistant",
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
