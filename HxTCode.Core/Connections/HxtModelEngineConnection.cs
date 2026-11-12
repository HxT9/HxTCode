using System.Globalization;
using System.Text.Json.Nodes;

namespace HxTCode.Connections;

// HxT Model Engine: speaks the OpenAI API like any local server, but has its own type in /settings,
// so its URL, model and key stay apart from the usual llama.cpp one. It can also unload models and
// change a loaded model's options live.
public sealed class HxtModelEngineConnection : LocalOpenAiConnection
{
    public new const string TypeName = "hxt-model-engine";
    public new const string DefaultUrl = "http://localhost:8080";

    // The options /settings has a box for.
    public static readonly string[] OptionNames = ["skip_miss_percent", "max_draft", "kv_type"];

    public HxtModelEngineConnection() => Url = DefaultUrl;

    public HxtModelEngineConnection(HttpClient client) : base(client) => Url = DefaultUrl;

    [System.Text.Json.Serialization.JsonIgnore]
    public override string DisplayType => "HxT Model Engine";

    public async Task UnloadAllAsync(CancellationToken cancel = default) =>
        (await Send(HttpMethod.Post, "/models/unload", null, HttpCompletionOption.ResponseContentRead, cancel)).Dispose();

    public async Task UnloadAsync(string model, CancellationToken cancel = default) =>
        (await Send(HttpMethod.Post, ModelPath(model, "unload"), null, HttpCompletionOption.ResponseContentRead, cancel)).Dispose();

    // The model's live options; some answers wrap them in "options".
    public async Task<JsonObject> OptionsAsync(string model, CancellationToken cancel = default)
    {
        using HttpResponseMessage response = await Send(HttpMethod.Get, ModelPath(model, "options"), null,
            HttpCompletionOption.ResponseContentRead, cancel);
        JsonNode? body = await ReadJson(response, cancel);
        return (body?["options"] as JsonObject ?? body as JsonObject)?.DeepClone().AsObject() ?? [];
    }

    // Only the options in `changes` are touched.
    public async Task SetOptionsAsync(string model, JsonObject changes, CancellationToken cancel = default) =>
        (await Send(HttpMethod.Post, ModelPath(model, "options"), changes, HttpCompletionOption.ResponseContentRead, cancel)).Dispose();

    private static string ModelPath(string model, string what) => $"/models/{Uri.EscapeDataString(model)}/{what}";

    // What was typed that differs from `live`: numbers as numbers, empty boxes left out.
    public static JsonObject Changes(JsonObject live, IReadOnlyDictionary<string, string> typed)
    {
        var changes = new JsonObject();
        foreach (var (name, text) in typed) {
            string value = text.Trim();
            if (value.Length == 0)
                continue;
            JsonNode node = long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long whole) ? JsonValue.Create(whole)
                : double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ? JsonValue.Create(number)
                : bool.TryParse(value, out bool flag) ? JsonValue.Create(flag)
                : JsonValue.Create(value);
            if (live[name]?.ToJsonString() != node.ToJsonString())
                changes[name] = node;
        }
        return changes;
    }

    // One "name: value" line per option.
    public static string Describe(JsonObject options) =>
        string.Join("\n", options.Select(o => $"{o.Key}: {Text(o.Value)}"));

    // An option's value as a box shows it; empty when the model doesn't say.
    public static string Value(JsonObject options, string name) => Text(options[name]);

    private static string Text(JsonNode? node) => node switch {
        null => "",
        JsonValue value when value.TryGetValue(out string? text) => text,
        _ => node.ToJsonString(),
    };
}
