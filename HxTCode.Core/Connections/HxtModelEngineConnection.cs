namespace HxTCode.Connections;

// HxT Model Engine: speaks the OpenAI API like any local server, but has its own type in /settings,
// so its URL, model and key stay apart from the usual llama.cpp one.
public sealed class HxtModelEngineConnection : LocalOpenAiConnection
{
    public new const string TypeName = "hxt-model-engine";
    public new const string DefaultUrl = "http://localhost:8080";

    public HxtModelEngineConnection() => Url = DefaultUrl;

    public HxtModelEngineConnection(HttpClient client) : base(client) => Url = DefaultUrl;

    [System.Text.Json.Serialization.JsonIgnore]
    public override string DisplayType => "HxT Model Engine";
}
