using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace HxTCode.Connections;

// OpenRouter: many providers' models behind one key (from "Log in" in /settings, or pasted).
// It speaks the OpenAI API; only the context size is found another way.
public sealed class OpenRouterConnection : LocalOpenAiConnection
{
    public new const string TypeName = "openrouter";
    public const string ApiUrl = "https://openrouter.ai/api/v1";

    public OpenRouterConnection() => Url = ApiUrl;

    public OpenRouterConnection(HttpClient client) : base(client) => Url = ApiUrl;

    [JsonIgnore]
    public override string DisplayType => "OpenRouter";

    // /models gives each model's context_length (there's no /props).
    public override async Task<int?> ContextSizeAsync(CancellationToken cancel = default)
    {
        try {
            if (await ModelListAsync(cancel) is { } body && body["data"] is JsonArray data)
                foreach (JsonNode? item in data)
                    if (item?["id"]?.GetValue<string>() == Model) {
                        int size = Count(item["context_length"]);
                        return size > 0 ? size : null;
                    }
        }
        catch (Exception e) when (e is ConnectionException or InvalidOperationException) { }
        return null;
    }
}
