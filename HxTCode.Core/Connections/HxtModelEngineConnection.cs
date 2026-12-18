using System.Globalization;
using System.Text.Json.Nodes;

namespace HxTCode.Connections;

// One setting of a model that can change while it runs, as the engine lists it. Type is "integer",
// "number", "boolean" or "string"; Values, when set, are all it takes. The engine lists only the ones
// the model has. Default: what the configuration gives (null: it gives none, the engine picks).
// RestartRequired: a loaded model takes a new value only when it loads again. Value is what is set
// (what the next load takes); Running, when known, what the loaded model runs with now.
public sealed record EngineOption(string Name, JsonNode? Value, string Type, double? Min, double? Max,
    IReadOnlyList<string>? Values, string Description, JsonNode? Default = null, bool RestartRequired = false,
    JsonNode? Running = null, double? RestartAbove = null)
{
    // Some values wait for the model to load again: all of them, or (RestartAbove) those above it.
    public bool NeedsRestart => RestartRequired || RestartAbove is not null;

    // The value as a box shows it.
    public string Text => Shown(Value);

    // The default as shown; null when there is none.
    public string? DefaultText => Default is null ? null : Shown(Default);

    // What the loaded model runs with, when that isn't the value set (it waits for a restart); else null.
    public string? RunningText => Running is not null && Running.ToJsonString() != Value?.ToJsonString() ? Shown(Running) : null;

    // The value is not the default.
    public bool Changed => Default is not null && Value?.ToJsonString() != Default.ToJsonString();

    private static string Shown(JsonNode? node) => node switch {
        null => "",
        JsonValue value when value.TryGetValue(out string? text) => text,
        _ => node.ToJsonString(),
    };

    // What a dropdown offers: the listed values, or yes and no; null for a box to type in.
    public IReadOnlyList<string>? Picks => Values ?? (Type == "boolean" ? ["true", "false"] : null);
}

// A model's settings. Loaded: whether it is loaded now (null when the engine doesn't say).
// RestartPending: a value was set that the loaded model takes only when it loads again.
public sealed record EngineOptions(bool? Loaded, IReadOnlyList<EngineOption> All, bool RestartPending = false);

// HxT Model Engine: speaks the OpenAI API like any local server, but has its own type in /settings,
// so its URL, model and key stay apart from the usual llama.cpp one. It can also unload models and
// change a loaded model's options live.
public sealed class HxtModelEngineConnection : LocalOpenAiConnection
{
    public new const string TypeName = "hxt-model-engine";
    public new const string DefaultUrl = "http://localhost:8080";

    public HxtModelEngineConnection() => Url = DefaultUrl;

    public HxtModelEngineConnection(HttpClient client) : base(client) => Url = DefaultUrl;

    [System.Text.Json.Serialization.JsonIgnore]
    public override string DisplayType => "HxT Model Engine";

    public async Task UnloadAllAsync(CancellationToken cancel = default) =>
        (await Send(HttpMethod.Post, "/models/unload", null, HttpCompletionOption.ResponseContentRead, cancel)).Dispose();

    public async Task UnloadAsync(string model, CancellationToken cancel = default) =>
        (await Send(HttpMethod.Post, ModelPath(model, "unload"), null, HttpCompletionOption.ResponseContentRead, cancel)).Dispose();

    // Unloads the model and loads it again, so it takes the settings that wait for a load; `changes`
    // (when there are any) are set first, so the new load has them too.
    public async Task RestartAsync(string model, JsonObject? changes = null, CancellationToken cancel = default)
    {
        if (changes is { Count: > 0 })
            await SetOptionsAsync(model, changes, cancel);
        (await Send(HttpMethod.Post, ModelPath(model, "restart"), null, HttpCompletionOption.ResponseContentRead, cancel)).Dispose();
    }

    // The model's settings, with their values now and what each takes.
    public async Task<EngineOptions> OptionsAsync(string model, CancellationToken cancel = default)
    {
        using HttpResponseMessage response = await Send(HttpMethod.Get, ModelPath(model, "options"), null,
            HttpCompletionOption.ResponseContentRead, cancel);
        return ParseOptions(await ReadJson(response, cancel));
    }

    // The engine has no llama.cpp /props: its context is the model's "context_length" option, the one
    // the loaded model has, else the one it's set to (0 is the model's trained one, not said there).
    public override async Task<int?> ContextSizeAsync(CancellationToken cancel = default)
    {
        if (Model.Length > 0)
            try {
                using HttpResponseMessage response = await Send(HttpMethod.Get, ModelPath(Model, "options"), null,
                    HttpCompletionOption.ResponseContentRead, cancel);
                if (ContextTokens(await ReadJson(response, cancel)) is int size)
                    return size;
            }
            catch (Exception e) when (e is not OperationCanceledException) {
                // An older engine: try as llama.cpp.
            }
        return await base.ContextSizeAsync(cancel);
    }

    public static int? ContextTokens(JsonNode? options)
    {
        JsonObject? option = (options?["options"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(o => Str(o["name"]) == "context_length");
        foreach (JsonNode? tokens in new[] { option?["loaded_with"], option?["value"], options?["context_length"] })
            if (Num(tokens) is > 0 and var size)
                return (int)size;
        return null;
    }

    // Only the options in `changes` are touched.
    public async Task SetOptionsAsync(string model, JsonObject changes, CancellationToken cancel = default) =>
        (await Send(HttpMethod.Post, ModelPath(model, "options"), changes, HttpCompletionOption.ResponseContentRead, cancel)).Dispose();

    // Each chat request names its conversation, so its cache can be saved by that name.
    public const string ConversationHeader = "X-Conversation-Id";

    protected override IReadOnlyDictionary<string, string>? ConversationHeaders(string conversation) =>
        new Dictionary<string, string> { [ConversationHeader] = conversation };

    // Writes the newest cache snapshot of `conversation` (the chat whose requests named it; null: the model's
    // last prompt) to the engine's disk, so it loads fast later, after a restart too. How many files it wrote.
    public async Task<int> SaveCacheAsync(string model, string? conversation, CancellationToken cancel = default)
    {
        JsonObject? body = conversation is { Length: > 0 } ? new JsonObject { ["conversation"] = conversation } : null;
        using HttpResponseMessage response = await Send(HttpMethod.Post, ModelPath(model, "cache/save"), body,
            HttpCompletionOption.ResponseContentRead, cancel);
        return (await ReadJson(response, cancel))?["saved"] is JsonValue saved && saved.TryGetValue(out int files) ? files : 0;
    }

    private static string ModelPath(string model, string what) => $"/models/{Uri.EscapeDataString(model)}/{what}";

    // The settings set in /settings, per model. The engine forgets them when a model unloads, so they are
    // sent again, all at once, before each chat that would load it.
    public Dictionary<string, JsonObject> ModelOptions { get; set; } = [];

    private readonly Lock optionsLock = new();

    // Adds `changes` to what is kept for `model`.
    public void Remember(string model, JsonObject changes)
    {
        lock (optionsLock) {
            if (!ModelOptions.TryGetValue(model, out JsonObject? kept))
                ModelOptions[model] = kept = [];
            foreach (var (name, value) in changes)
                kept[name] = value?.DeepClone();
        }
    }

    // What is kept for `model`, as a copy; empty for none.
    public JsonObject Remembered(string model)
    {
        lock (optionsLock)
            return ModelOptions.TryGetValue(model, out JsonObject? kept) ? kept.DeepClone().AsObject() : [];
    }

    // Our sampling (temperature, top_k, ...) per model: only the values that aren't the engine's
    // default, sent with every chat.
    public Dictionary<string, JsonObject> ModelSampling { get; set; } = [];

    // Adds `changes` to the sampling kept for `model`; a value that is the default (`defaults`) is dropped.
    public void KeepSampling(string model, JsonObject changes, JsonObject defaults)
    {
        lock (optionsLock) {
            if (!ModelSampling.TryGetValue(model, out JsonObject? kept))
                ModelSampling[model] = kept = [];
            foreach (var (name, value) in changes)
                if (value is null || SameValue(value, defaults[name]))
                    kept.Remove(name);
                else
                    kept[name] = value.DeepClone();
            if (kept.Count == 0)
                ModelSampling.Remove(model);
        }
    }

    // The sampling kept for `model`, as a copy; empty for none.
    public JsonObject Sampling(string model)
    {
        lock (optionsLock)
            return ModelSampling.TryGetValue(model, out JsonObject? kept) ? kept.DeepClone().AsObject() : [];
    }

    protected override JsonObject? RequestFields() => Sampling(Model);

    // The thinking level picked per model, one the engine lists for it ("off", "low", "xhigh"...), sent as
    // "reasoning_effort". A model not here gets its default.
    public Dictionary<string, string> ModelEffort { get; set; } = [];

    private string? Effort(string model)
    {
        lock (optionsLock)
            return ModelEffort.TryGetValue(model, out string? effort) ? effort : null;
    }

    // The levels /models lists for `model` and its default; null when the engine doesn't say (an older one).
    public static (IReadOnlyList<string> Efforts, string? Default)? Efforts(JsonNode? models, string model)
    {
        JsonNode? item = (models?["data"] as JsonArray)?.FirstOrDefault(m => Str(m?["id"]) == model);
        if (item?["reasoning_efforts"] is not JsonArray list)
            return null;
        return ([.. list.Select(Str).OfType<string>()], Str(item["default_reasoning_effort"]));
    }

    public override async Task<ThinkingMenu> ThinkingMenuAsync(CancellationToken cancel = default)
    {
        (IReadOnlyList<string> Efforts, string? Default)? listed = null;
        try {
            listed = Efforts(await ModelListAsync(cancel), Model);
        }
        catch (ConnectionException) { }
        if (listed is not var (efforts, fallback))
            return await base.ThinkingMenuAsync(cancel);
        if (efforts.Count == 0)
            return new ThinkingMenu([], 0, $"{Model} has no thinking levels on the engine");
        int current = Effort(Model) is { } picked ? efforts.ToList().FindIndex(e => e.Equals(picked, StringComparison.OrdinalIgnoreCase)) + 1 : 0;
        string first = fallback is { Length: > 0 } ? $"Default (the model's: {fallback})" : "Default (the model decides)";
        return new ThinkingMenu([first, .. efforts], current, Efforts: efforts);
    }

    public override void PickThinking(ThinkingMenu menu, int index)
    {
        if (menu.Efforts is not { } efforts) {
            base.PickThinking(menu, index);
            return;
        }
        // The usual level is for an engine that lists none: off, so it can't send a level this model refuses.
        Thinking = ThinkingLevel.Default;
        lock (optionsLock)
            if (index > 0 && index <= efforts.Count)
                ModelEffort[Model] = efforts[index - 1];
            else
                ModelEffort.Remove(Model);
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public override string ThinkingPicked => Effort(Model) ?? base.ThinkingPicked;

    protected override JsonObject? ThinkingFields() =>
        Effort(Model) is { } effort ? new JsonObject { ["reasoning_effort"] = effort } : base.ThinkingFields();

    // The model's sampling defaults, by name.
    public async Task<JsonObject> SamplingAsync(string model, CancellationToken cancel = default)
    {
        using HttpResponseMessage response = await Send(HttpMethod.Get, ModelPath(model, "sampling"), null,
            HttpCompletionOption.ResponseContentRead, cancel);
        return ParseSampling(await ReadJson(response, cancel));
    }

    // {"id": ..., "temperature": 0.6, ...}: every plain value but the id.
    public static JsonObject ParseSampling(JsonNode? body)
    {
        var defaults = new JsonObject();
        if (body is JsonObject all)
            foreach (var (name, value) in all)
                if (name != "id" && value is JsonValue)
                    defaults[name] = value.DeepClone();
        return defaults;
    }

    // Counts, not amounts: a default of 1 doesn't make top_p one.
    private static readonly HashSet<string> WholeSampling = ["top_k", "repeat_last_n", "seed", "n_probs", "min_keep", "mirostat"];

    // A row per sampling setting: ours when kept, else the default.
    public static IReadOnlyList<EngineOption> SamplingOptions(JsonObject defaults, JsonObject kept) =>
        [.. defaults.Select(d => {
            bool flag = d.Value is JsonValue v && v.GetValueKind() is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False;
            string type = flag ? "boolean" : WholeSampling.Contains(d.Key) ? "integer" : "number";
            return new EngineOption(d.Key, (kept[d.Key] ?? d.Value)?.DeepClone(), type, null, null, null, "", d.Value?.DeepClone());
        })];

    // Numbers by value (1 is 1.0), the rest by their JSON.
    private static bool SameValue(JsonNode a, JsonNode? b) =>
        b is not null && (Num(a) is { } x && Num(b) is { } y ? x == y : a.ToJsonString() == b.ToJsonString());

    // Whether the engine has the model loaded now: "true" / "false", or {"loaded": ...}.
    public async Task<bool> IsLoadedAsync(string model, CancellationToken cancel = default)
    {
        using HttpResponseMessage response = await Send(HttpMethod.Get, ModelPath(model, "loaded"), null,
            HttpCompletionOption.ResponseContentRead, cancel);
        JsonNode? body = await ReadJson(response, cancel);
        JsonNode? flag = body is JsonObject ? body["loaded"] : body;
        return flag is JsonValue v && v.TryGetValue(out bool loaded) ? loaded
            : throw new ConnectionException("The engine didn't say whether the model is loaded.");
    }

    // A model that isn't loaded gets our settings first, so it loads with them.
    protected override async Task BeforeChatAsync(CancellationToken cancel)
    {
        JsonObject kept = Remembered(Model);
        if (kept.Count == 0)
            return;
        bool loaded;
        try {
            loaded = await IsLoadedAsync(Model, cancel);
        }
        catch (ConnectionException) {
            // An engine that can't say: chat on with what it has.
            return;
        }
        if (loaded)
            return;
        try {
            await SetOptionsAsync(Model, kept, cancel);
        }
        catch (ConnectionException e) {
            throw new ConnectionException($"The engine refused {Model}'s settings before loading it: {e.Message}. " +
                "Change them in /settings.", e) { Status = e.Status };
        }
    }

    // The "options" list; an engine without one has its values at the top, each a box to type in.
    public static EngineOptions ParseOptions(JsonNode? body)
    {
        bool? loaded = body?["loaded"] is JsonValue l && l.TryGetValue(out bool b) ? b : null;
        bool pending = body?["restart_pending"] is JsonValue rp && rp.TryGetValue(out bool waits) && waits;
        if (body?["options"] is JsonArray list)
            return new EngineOptions(loaded, [.. list.OfType<JsonObject>().Where(o => Str(o["name"]) is not null).Select(o =>
                // Two ways to say "set to one thing, running with another": value + next_load (value is the
                // running one), or value + loaded_with (value is the set one).
                new EngineOption(Str(o["name"])!, (o["next_load"] ?? o["value"])?.DeepClone(), Str(o["type"]) ?? "", Num(o["min"]), Num(o["max"]),
                    o["values"] is JsonArray values ? [.. values.Select(v => v is null ? "" : Str(v) ?? v.ToJsonString())] : null,
                    Str(o["description"]) ?? "", o["default"]?.DeepClone(),
                    o["restart_required"] is JsonValue r && r.TryGetValue(out bool restart) && restart,
                    (o["next_load"] is not null ? o["value"] : o["loaded_with"])?.DeepClone(),
                    Num(o["restart_required_above"])))], pending);
        return new EngineOptions(loaded, body is JsonObject top
            ? [.. top.Where(p => p.Key is not ("id" or "loaded") && p.Value is not (JsonObject or JsonArray))
                .Select(p => new EngineOption(p.Key, p.Value?.DeepClone(), "", null, null, null, ""))]
            : []);
    }

    private static string? Str(JsonNode? node) => node is JsonValue v && v.TryGetValue(out string? s) ? s : null;

    private static double? Num(JsonNode? node) => node is JsonValue v && v.TryGetValue(out double d) ? d : null;

    // What was typed that differs from the value now, as the setting's type. Empty boxes are left out;
    // a value the setting doesn't take goes in `problems` ("name: what it takes") instead.
    public static JsonObject Changes(IReadOnlyList<EngineOption> options, IReadOnlyDictionary<string, string> typed, List<string> problems)
    {
        var changes = new JsonObject();
        foreach (var (name, text) in typed) {
            string value = text.Trim();
            EngineOption? option = options.FirstOrDefault(o => o.Name == name);
            if (value.Length == 0 || option is null)
                continue;
            JsonNode? node = Parse(option, value);
            if (node is null) {
                problems.Add($"{name}: {Takes(option)}");
                continue;
            }
            if (option.Value?.ToJsonString() != node.ToJsonString())
                changes[name] = node;
        }
        return changes;
    }

    // `value` as the setting takes it; null when it doesn't.
    private static JsonNode? Parse(EngineOption option, string value)
    {
        if (option.Values is { } values)
            return values.Contains(value) ? JsonValue.Create(value) : null;
        bool inRange(double n) => (option.Min is not { } min || n >= min) && (option.Max is not { } max || n <= max);
        switch (option.Type) {
            case "integer":
                return long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long whole) && inRange(whole)
                    ? JsonValue.Create(whole) : null;
            case "number":
                return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) && inRange(number)
                    ? JsonValue.Create(number) : null;
            case "boolean":
                return value is "true" or "false" ? JsonValue.Create(value == "true") : null;
            case "string":
                return JsonValue.Create(value);
        }
        // Not listed: a number if it reads as one.
        return long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long n) ? JsonValue.Create(n)
            : double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? JsonValue.Create(d)
            : bool.TryParse(value, out bool flag) ? JsonValue.Create(flag)
            : JsonValue.Create(value);
    }

    // What a setting takes, in words.
    private static string Takes(EngineOption option)
    {
        if (option.Picks is { } picks)
            return "one of " + string.Join(", ", picks);
        string kind = option.Type == "integer" ? "a whole number" : "a number";
        return (option.Min, option.Max) switch {
            ({ } min, { } max) => $"{kind} from {min.ToString(CultureInfo.InvariantCulture)} to {max.ToString(CultureInfo.InvariantCulture)}",
            ({ } min, null) => $"{kind} from {min.ToString(CultureInfo.InvariantCulture)}",
            (null, { } max) => $"{kind} up to {max.ToString(CultureInfo.InvariantCulture)}",
            _ => kind,
        };
    }
}
