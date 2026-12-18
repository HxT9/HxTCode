using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace HxTCode.Connections;

// OpenRouter: many providers' models behind one key (from "Log in" in /settings, or pasted).
// It speaks the OpenAI API; the context size and whether a model thinks come from its model list,
// and the thinking level goes as "reasoning".
public sealed class OpenRouterConnection : LocalOpenAiConnection
{
    public new const string TypeName = "openrouter";
    public const string ApiUrl = "https://openrouter.ai/api/v1";

    public OpenRouterConnection() => Url = ApiUrl;

    public OpenRouterConnection(HttpClient client) : base(client) => Url = ApiUrl;

    [JsonIgnore]
    public override string DisplayType => "OpenRouter";

    // /models gives each model's context_length (there's no /props).
    public override async Task<int?> ContextSizeAsync(CancellationToken cancel = default) =>
        await ModelInfoAsync(cancel) is { } item && Count(item["context_length"]) is > 0 and var size ? size : null;

    // A model that thinks lists "reasoning" in its supported_parameters. When the list can't be
    // read, it may well think: /thinking lets the user try.
    public override async Task<bool> CanThinkAsync(CancellationToken cancel = default) =>
        await ModelInfoAsync(cancel) is not { } item || item["supported_parameters"] is not JsonArray parameters
        || parameters.Any(p => p?.ToString() == "reasoning");

    public override async Task<ThinkingMenu> ThinkingMenuAsync(CancellationToken cancel = default) =>
        await CanThinkAsync(cancel) ? await base.ThinkingMenuAsync(cancel) : new ThinkingMenu([], 0, $"{Model} doesn't think on OpenRouter");

    protected override JsonObject? ThinkingFields() => Thinking switch {
        ThinkingLevel.Default => null,
        ThinkingLevel.Off => new JsonObject { ["reasoning"] = new JsonObject { ["enabled"] = false } },
        _ => new JsonObject { ["reasoning"] = new JsonObject { ["effort"] = Connections.Thinking.Effort(Thinking) } },
    };

    // The chosen model's entry in /models; null when it isn't there or the list can't be had.
    private async Task<JsonNode?> ModelInfoAsync(CancellationToken cancel)
    {
        try {
            if (await ModelListAsync(cancel) is { } body && body["data"] is JsonArray data)
                return data.FirstOrDefault(item => item?["id"]?.GetValue<string>() == Model);
        }
        catch (Exception e) when (e is ConnectionException or InvalidOperationException) { }
        return null;
    }
}
