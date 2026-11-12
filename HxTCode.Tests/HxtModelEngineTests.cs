using HxTCode.Connections;

namespace HxTCode.Tests;

// HxT Model Engine: an OpenAI-compatible server with its own place in /settings.
public class HxtModelEngineTests
{
    [Fact]
    public void ItIsATypeOfItsOwn()
    {
        var engine = new HxtModelEngineConnection();

        Assert.Equal("HxT Model Engine", engine.DisplayType);
        Assert.Equal(HxtModelEngineConnection.DefaultUrl, engine.Url);
        Assert.Equal("HxT Model Engine", ConnectionDrafts.Names[ConnectionDrafts.ModelEngine]);
        Assert.Equal(ConnectionDrafts.ModelEngine, ConnectionDrafts.TypeOf(engine));
        Assert.Equal(0, ConnectionDrafts.TypeOf(new LocalOpenAiConnection()));
    }

    [Fact]
    public void ItKeepsItsOwnUrlAndModelBesideTheOthers()
    {
        var settings = new Settings { Connection = new LocalOpenAiConnection { Url = "http://box:1", Model = "m" } };
        var drafts = new ConnectionDrafts(settings);

        Assert.IsType<HxtModelEngineConnection>(drafts[ConnectionDrafts.ModelEngine]);
        drafts[ConnectionDrafts.ModelEngine].Url = "http://engine:9000";
        drafts[ConnectionDrafts.ModelEngine].Model = "e";
        drafts.Keep(settings, ConnectionDrafts.ModelEngine);

        var engine = Assert.IsType<HxtModelEngineConnection>(settings.Connection);
        Assert.Equal(("http://engine:9000", "e"), (engine.Url, engine.Model));
        Assert.Equal(2, settings.OtherConnections.Count);

        var again = new ConnectionDrafts(settings);
        Assert.Equal("http://box:1", again[0].Url);
        Assert.Equal("http://engine:9000", again[ConnectionDrafts.ModelEngine].Url);
    }

    [Fact]
    public void SettingsKeepTheType()
    {
        string path = Path.Combine(Path.GetTempPath(), "hxtcode-settings-" + Guid.NewGuid().ToString("N") + ".json");
        try {
            new Settings { Connection = new HxtModelEngineConnection { Url = "http://engine:9000", Model = "e" } }.Save(path);

            Assert.Contains("\"hxt-model-engine\"", File.ReadAllText(path));
            var engine = Assert.IsType<HxtModelEngineConnection>(Settings.Load(path).Connection);
            Assert.Equal(("http://engine:9000", "e"), (engine.Url, engine.Model));
        }
        finally {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task ItTalksLikeAnyOpenAiServer()
    {
        var handler = new FakeHandler((_, _) => FakeHandler.Text("{\"data\":[{\"id\":\"e\"}]}"));
        var engine = new HxtModelEngineConnection(new HttpClient(handler)) { Url = "http://engine:9000" };

        Assert.Equal(["e"], await engine.ListModelsAsync());
        Assert.Equal("http://engine:9000/v1/models", handler.Requests[0].Request.RequestUri!.AbsoluteUri);
    }

    private static (HxtModelEngineConnection Engine, FakeHandler Handler) Engine(string answer = "{}")
    {
        var handler = new FakeHandler((_, _) => FakeHandler.Text(answer));
        return (new HxtModelEngineConnection(new HttpClient(handler)) { Url = "http://engine:9000", ApiKey = "k" }, handler);
    }

    [Fact]
    public async Task UnloadAllPostsToTheModelsUnload()
    {
        var (engine, handler) = Engine();

        await engine.UnloadAllAsync();

        var (request, _) = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("http://engine:9000/v1/models/unload", request.RequestUri!.AbsoluteUri);
        Assert.Equal("Bearer k", request.Headers.Authorization?.ToString());
    }

    [Fact]
    public async Task UnloadOnePostsToThatModel()
    {
        var (engine, handler) = Engine();

        await engine.UnloadAsync("qwen 3");

        var (request, _) = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("http://engine:9000/v1/models/qwen%203/unload", request.RequestUri!.AbsoluteUri);
    }

    [Fact]
    public async Task TheLiveOptionsComeFromTheModel()
    {
        var (engine, handler) = Engine("{\"skip_miss_percent\":30,\"max_draft\":4,\"kv_type\":\"f16\"}");

        var options = await engine.OptionsAsync("e");

        Assert.Equal(HttpMethod.Get, handler.Requests[0].Request.Method);
        Assert.Equal("http://engine:9000/v1/models/e/options", handler.Requests[0].Request.RequestUri!.AbsoluteUri);
        Assert.Equal(4, options["max_draft"]!.GetValue<int>());
        Assert.Equal("f16", options["kv_type"]!.GetValue<string>());
    }

    [Fact]
    public async Task OptionsWrappedInAnObjectAreFoundToo()
    {
        var (engine, _) = Engine("{\"id\":\"e\",\"options\":{\"max_draft\":4}}");

        Assert.Equal(4, (await engine.OptionsAsync("e"))["max_draft"]!.GetValue<int>());
    }

    [Fact]
    public async Task ChangedOptionsArePosted()
    {
        var (engine, handler) = Engine();

        await engine.SetOptionsAsync("e", new System.Text.Json.Nodes.JsonObject { ["max_draft"] = 2 });

        var (request, body) = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("http://engine:9000/v1/models/e/options", request.RequestUri!.AbsoluteUri);
        Assert.Equal("{\"max_draft\":2}", body);
    }

    [Fact]
    public void OnlyWhatChangedIsSent()
    {
        var live = System.Text.Json.Nodes.JsonNode.Parse("{\"skip_miss_percent\":30,\"max_draft\":4,\"kv_type\":\"f16\"}")!.AsObject();
        var typed = new Dictionary<string, string> { ["skip_miss_percent"] = "30", ["max_draft"] = " 2 ", ["kv_type"] = "fp8" };

        Assert.Equal("{\"max_draft\":2,\"kv_type\":\"fp8\"}", HxtModelEngineConnection.Changes(live, typed).ToJsonString());
    }

    [Fact]
    public void EmptyBoxesAreLeftOut()
    {
        var typed = new Dictionary<string, string> { ["skip_miss_percent"] = "", ["max_draft"] = "1.5", ["kv_type"] = "  " };

        Assert.Equal("{\"max_draft\":1.5}", HxtModelEngineConnection.Changes([], typed).ToJsonString());
    }

    [Fact]
    public void OptionsShowOnePerLine()
    {
        var live = System.Text.Json.Nodes.JsonNode.Parse("{\"max_draft\":4,\"kv_type\":\"f16\"}")!.AsObject();

        Assert.Equal("max_draft: 4\nkv_type: f16", HxtModelEngineConnection.Describe(live));
        Assert.Equal("f16", HxtModelEngineConnection.Value(live, "kv_type"));
        Assert.Equal("", HxtModelEngineConnection.Value(live, "skip_miss_percent"));
    }
}
