namespace HxTCode.Connections;

// /settings' endpoint types, each with its own URL, key, model and thinking: switching the type there brings
// back what that type had. Copies, so nothing changes until Keep.
public sealed class ConnectionDrafts
{
    // In this order in the Type choice.
    public static readonly string[] Names = ["OpenAI-compatible", "OpenRouter"];
    public const int OpenRouter = 1;

    private readonly LocalOpenAiConnection[] drafts = [new(), new OpenRouterConnection()];

    public ConnectionDrafts(Settings settings)
    {
        foreach (IConnection connection in settings.OtherConnections.Append(settings.Connection))
            if (connection is LocalOpenAiConnection known)
                Copy(known, drafts[TypeOf(known)]);
    }

    public static int TypeOf(IConnection connection) => connection is OpenRouterConnection ? OpenRouter : 0;

    public LocalOpenAiConnection this[int type] => drafts[type];

    // `type` becomes the connection in use; the others are kept for next time.
    public void Keep(Settings settings, int type)
    {
        settings.Connection = Copy(drafts[type], Fresh(type));
        settings.OtherConnections = drafts.Where((_, i) => i != type).Select(d => (IConnection)Copy(d, Fresh(TypeOf(d)))).ToList();
    }

    private static LocalOpenAiConnection Fresh(int type) => type == OpenRouter ? new OpenRouterConnection() : new LocalOpenAiConnection();

    private static LocalOpenAiConnection Copy(LocalOpenAiConnection from, LocalOpenAiConnection to)
    {
        to.Url = from.Url;
        to.Model = from.Model;
        to.ApiKey = from.ApiKey;
        to.Thinking = from.Thinking;
        to.ThinkingFormat = from.ThinkingFormat;
        return to;
    }
}
