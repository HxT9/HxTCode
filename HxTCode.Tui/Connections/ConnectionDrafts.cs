namespace HxTCode.Connections;

// /settings' endpoint types, each with its own URL, key, model and thinking: switching the type there brings
// back what that type had. Copies, so nothing changes until Keep.
public sealed class ConnectionDrafts
{
    // In this order in the Type choice.
    public static readonly string[] Names = ["OpenAI-compatible", "OpenRouter", "HxT Model Engine"];
    public const int OpenRouter = 1;
    public const int ModelEngine = 2;

    private readonly LocalOpenAiConnection[] drafts = [new(), new OpenRouterConnection(), new HxtModelEngineConnection()];

    public ConnectionDrafts(Settings settings)
    {
        foreach (IConnection connection in settings.OtherConnections.Append(settings.Connection))
            if (connection is LocalOpenAiConnection known)
                Copy(known, drafts[TypeOf(known)]);
    }

    public static int TypeOf(IConnection connection) => connection switch {
        OpenRouterConnection => OpenRouter,
        HxtModelEngineConnection => ModelEngine,
        _ => 0,
    };

    public LocalOpenAiConnection this[int type] => drafts[type];

    // `type` becomes the connection in use; the others are kept for next time.
    public void Keep(Settings settings, int type)
    {
        settings.Connection = Copy(drafts[type], Fresh(type));
        settings.OtherConnections = drafts.Where((_, i) => i != type).Select(d => (IConnection)Copy(d, Fresh(TypeOf(d)))).ToList();
    }

    // True when keeping `type` would change the settings: another type, or any type's URL, key, model or format.
    public bool Differ(Settings settings, int type)
    {
        if (type != TypeOf(settings.Connection))
            return true;
        var saved = new ConnectionDrafts(settings);
        return drafts.Zip(saved.drafts).Any(p => p.First.Url != p.Second.Url || p.First.ApiKey != p.Second.ApiKey ||
            p.First.Model != p.Second.Model || p.First.ThinkingFormat != p.Second.ThinkingFormat);
    }

    // A new connection of `type`, with its defaults.
    public static LocalOpenAiConnection Fresh(int type) => type switch {
        OpenRouter => new OpenRouterConnection(),
        ModelEngine => new HxtModelEngineConnection(),
        _ => new LocalOpenAiConnection(),
    };

    private static LocalOpenAiConnection Copy(LocalOpenAiConnection from, LocalOpenAiConnection to)
    {
        to.Url = from.Url;
        to.Model = from.Model;
        to.ApiKey = from.ApiKey;
        to.Thinking = from.Thinking;
        to.ThinkingFormat = from.ThinkingFormat;
        if (from is HxtModelEngineConnection engine && to is HxtModelEngineConnection copy) {
            foreach (string model in engine.ModelOptions.Keys.ToList())
                copy.Remember(model, engine.Remembered(model));
            foreach (string model in engine.ModelSampling.Keys.ToList())
                copy.KeepSampling(model, engine.Sampling(model), []);
            copy.ModelEffort = new(engine.ModelEffort);
        }
        return to;
    }
}
