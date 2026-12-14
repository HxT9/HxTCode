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

    // The engine has no /props: the context is its context_length option (the loaded one first).
    [Theory]
    [InlineData("{\"options\":[{\"name\":\"context_length\",\"value\":500000,\"loaded_with\":400000}]}", 400000)]
    [InlineData("{\"options\":[{\"name\":\"context_length\",\"value\":300000}]}", 300000)]
    [InlineData("{\"options\":[{\"name\":\"context_length\",\"value\":0}]}", null)]
    [InlineData("{\"context_length\":200000}", 200000)]
    public void TheContextSizeIsTheContextLengthOption(string options, int? size) =>
        Assert.Equal(size, HxtModelEngineConnection.ContextTokens(System.Text.Json.Nodes.JsonNode.Parse(options)));

    [Fact]
    public async Task TheContextSizeAsksTheModelsOptions()
    {
        var (engine, handler) = Engine("{\"options\":[{\"name\":\"context_length\",\"value\":400000,\"loaded_with\":400000}]}");
        engine.Model = "q";

        Assert.Equal(400000, await engine.ContextSizeAsync());
        Assert.Equal("http://engine:9000/v1/models/q/options", handler.Requests[0].Request.RequestUri!.AbsoluteUri);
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

    // What the engine answers: the values, and every setting with what it takes.
    private const string Listed = """
        {"id":"e","loaded":true,"skip_miss_percent":0,"max_draft":2,"kv_type":"q8_0","options":[
          {"name":"max_draft","value":2,"default":4,"type":"integer","min":-1,"max":2,"values":null,"description":"Guessed tokens. 0 = as loaded, -1 = off."},
          {"name":"kv_type","value":"q8_0","default":"q8_0","type":"string","min":null,"max":null,"values":["q8_0","fp8","f16"],
           "description":"Attention cache format."},
          {"name":"skip_miss_percent","value":0,"type":"integer","min":0,"max":100,"values":null,"description":"MoE only."},
          {"name":"fast","value":true,"default":null,"type":"boolean","restart_required":true,"description":""}]}
        """;

    [Fact]
    public async Task EverySettingComesWithWhatItTakes()
    {
        var (engine, handler) = Engine(Listed);

        var options = await engine.OptionsAsync("e");

        Assert.Equal(HttpMethod.Get, handler.Requests[0].Request.Method);
        Assert.Equal("http://engine:9000/v1/models/e/options", handler.Requests[0].Request.RequestUri!.AbsoluteUri);
        Assert.True(options.Loaded);
        Assert.Equal(["max_draft", "kv_type", "skip_miss_percent", "fast"], options.All.Select(o => o.Name));
        var draft = options.All[0];
        Assert.Equal(("2", "integer", -1.0, 2.0), (draft.Text, draft.Type, draft.Min, draft.Max));
        Assert.Null(draft.Picks);
        Assert.Equal("Guessed tokens. 0 = as loaded, -1 = off.", draft.Description);
        Assert.Equal(["q8_0", "fp8", "f16"], options.All[1].Picks);
        Assert.Equal("q8_0", options.All[1].Text);
        // What the configuration gives, and whether the value is something else.
        Assert.Equal(("4", true), (draft.DefaultText, draft.Changed));
        Assert.Equal(("q8_0", false), (options.All[1].DefaultText, options.All[1].Changed));
        // No default (the engine picks): nothing to differ from.
        Assert.Equal((null, false), (options.All[3].DefaultText, options.All[3].Changed));
        // Only some wait for the model to load again.
        Assert.Equal([false, false, false, true], options.All.Select(o => o.RestartRequired));
        // A yes/no setting is picked too.
        Assert.Equal(["true", "false"], options.All[3].Picks);
    }

    // What the engine said after max_draft 5 was set on a model loaded with 2, and lazy_load changed.
    private const string Capped = """
        {"id":"q","loaded":true,"max_draft":2,"restart_pending":true,"options":[
          {"name":"max_draft","value":2,"default":1,"type":"integer","min":0,"max":7,"restart_required":false,
           "restart_required_above":2,"next_load":5},
          {"name":"lazy_load","value":false,"default":true,"type":"boolean","loaded_with":true,"restart_required":true},
          {"name":"expert_ram_mirror","value":false,"default":false,"type":"boolean","loaded_with":false,"restart_required":true}]}
        """;

    [Fact]
    public void AValueKeptForTheNextLoadIsShownNotTheOneItRunsWith()
    {
        // Was: the box showed 2, as if the 5 had been ignored.
        var options = HxtModelEngineConnection.ParseOptions(System.Text.Json.Nodes.JsonNode.Parse(Capped)).All;

        Assert.Equal(("5", "2"), (options[0].Text, options[0].RunningText));
        Assert.Equal(("false", "true"), (options[1].Text, options[1].RunningText));
        // max_draft needs a restart only to go above what it was loaded with; it is marked too.
        Assert.Equal((false, 2.0, true), (options[0].RestartRequired, options[0].RestartAbove, options[0].NeedsRestart));
        Assert.True(options[1].NeedsRestart);
        // Running with what it's set to: nothing to say.
        Assert.Equal(("false", null), (options[2].Text, options[2].RunningText));
    }

    [Fact]
    public void TheKeptValueIsWhatChangesAreMeasuredFrom()
    {
        var options = HxtModelEngineConnection.ParseOptions(System.Text.Json.Nodes.JsonNode.Parse(Capped)).All;
        var problems = new List<string>();

        Assert.Empty(HxtModelEngineConnection.Changes(options, new Dictionary<string, string> { ["max_draft"] = "5" }, problems));
        Assert.Equal("{\"max_draft\":2}",
            HxtModelEngineConnection.Changes(options, new Dictionary<string, string> { ["max_draft"] = "2" }, problems).ToJsonString());
    }

    [Fact]
    public async Task RestartPostsToThatModel()
    {
        var (engine, handler) = Engine("{\"id\":\"e\",\"loaded\":true,\"restarted\":true}");

        await engine.RestartAsync("qwen 3");

        var (request, _) = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("http://engine:9000/v1/models/qwen%203/restart", request.RequestUri!.AbsoluteUri);
    }

    [Fact]
    public async Task ARestartTakesWhatWasJustChanged()
    {
        // Was: Restart loaded the model with the old settings; the table's changes went only on Save.
        var (engine, handler) = Engine("{}");

        await engine.RestartAsync("e", new System.Text.Json.Nodes.JsonObject { ["max_draft"] = 5 });

        Assert.Equal(["POST /v1/models/e/options", "POST /v1/models/e/restart"], Asked(handler));
        Assert.Equal("{\"max_draft\":5}", handler.Requests[0].Body);
    }

    [Fact]
    public void SettingsWaitingForARestartAreSeen()
    {
        Assert.True(HxtModelEngineConnection.ParseOptions(
            System.Text.Json.Nodes.JsonNode.Parse("{\"loaded\":true,\"restart_pending\":true,\"options\":[]}")).RestartPending);
        Assert.False(HxtModelEngineConnection.ParseOptions(
            System.Text.Json.Nodes.JsonNode.Parse("{\"loaded\":true,\"options\":[]}")).RestartPending);
    }

    [Fact]
    public async Task AModelNotLoadedSaysSo()
    {
        var (engine, _) = Engine("{\"id\":\"e\",\"loaded\":false,\"max_draft\":0,\"options\":[" +
            "{\"name\":\"max_draft\",\"value\":0,\"type\":\"integer\",\"min\":-1,\"max\":7}]}");

        var options = await engine.OptionsAsync("e");

        Assert.False(options.Loaded);
        Assert.Equal("max_draft", Assert.Single(options.All).Name);
    }

    [Fact]
    public async Task AnEngineWithoutTheListShowsItsValuesAsText()
    {
        var (engine, _) = Engine("{\"id\":\"e\",\"max_draft\":4,\"kv_type\":\"f16\"}");

        var options = await engine.OptionsAsync("e");

        Assert.Null(options.Loaded);
        Assert.Equal([("max_draft", "4"), ("kv_type", "f16")], options.All.Select(o => (o.Name, o.Text)));
        Assert.All(options.All, o => Assert.Null(o.Picks));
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

    private static IReadOnlyList<EngineOption> ListedOptions() =>
        HxtModelEngineConnection.ParseOptions(System.Text.Json.Nodes.JsonNode.Parse(Listed)).All;

    [Fact]
    public void OnlyWhatChangedIsSentAsItsType()
    {
        var typed = new Dictionary<string, string> { ["max_draft"] = " -1 ", ["kv_type"] = "fp8", ["fast"] = "true" };
        var problems = new List<string>();

        var changes = HxtModelEngineConnection.Changes(ListedOptions(), typed, problems);

        Assert.Equal("{\"max_draft\":-1,\"kv_type\":\"fp8\"}", changes.ToJsonString());
        Assert.Empty(problems);
    }

    [Fact]
    public void ValuesTheSettingDoesNotTakeAreNotSent()
    {
        var typed = new Dictionary<string, string> { ["max_draft"] = "3", ["kv_type"] = "int8", ["fast"] = "maybe", ["skip_miss_percent"] = "x" };
        var problems = new List<string>();

        var changes = HxtModelEngineConnection.Changes(ListedOptions(), typed, problems);

        Assert.Empty(changes);
        Assert.Equal(["max_draft: a whole number from -1 to 2", "kv_type: one of q8_0, fp8, f16", "fast: one of true, false",
            "skip_miss_percent: a whole number from 0 to 100"], problems);
    }

    // An engine where "e" is loaded or not; chats answer with an empty stream.
    private static (HxtModelEngineConnection Engine, FakeHandler Handler) Chatting(Func<HttpResponseMessage> loaded)
    {
        var handler = new FakeHandler((request, _) => request.RequestUri!.AbsolutePath switch {
            "/v1/models/e/loaded" => loaded(),
            "/v1/chat/completions" => FakeHandler.Text("data: [DONE]\n\n", type: "text/event-stream"),
            _ => FakeHandler.Text("{}"),
        });
        return (new HxtModelEngineConnection(new HttpClient(handler)) { Url = "http://engine:9000", Model = "e" }, handler);
    }

    private static string[] Asked(FakeHandler handler) =>
        [.. handler.Requests.Select(r => $"{r.Request.Method} {r.Request.RequestUri!.AbsolutePath}")];

    private static Task Chat(HxtModelEngineConnection engine) =>
        Streams.Collect(engine.ChatAsync([new ChatMessage(ChatRole.User, "hi")]));

    // Each chat request names its conversation (the session's id), so the engine can save that chat's cache.
    [Fact]
    public async Task ChatRequestsNameTheirConversation()
    {
        var (engine, handler) = Chatting(() => FakeHandler.Text("{\"id\":\"e\",\"loaded\":true}"));
        var session = new ChatSession { Conversation = "abc" };

        await Streams.Collect(session.SendAsync(engine, "hi"));
        await Chat(engine);

        var chats = handler.Requests.Where(r => r.Request.RequestUri!.AbsolutePath == "/v1/chat/completions").ToList();
        Assert.Equal(["abc"], chats[0].Request.Headers.GetValues(HxtModelEngineConnection.ConversationHeader));
        Assert.False(chats[1].Request.Headers.Contains(HxtModelEngineConnection.ConversationHeader));
    }

    // Other servers aren't told.
    [Fact]
    public async Task APlainServerIsNotToldTheConversation()
    {
        var handler = new FakeHandler((_, _) => FakeHandler.Text("data: [DONE]\n\n", type: "text/event-stream"));
        var server = new LocalOpenAiConnection(new HttpClient(handler)) { Url = "http://llama:8080", Model = "m" };

        await Streams.Collect(new ChatSession { Conversation = "abc" }.SendAsync(server, "hi"));

        Assert.False(handler.Requests[0].Request.Headers.Contains(HxtModelEngineConnection.ConversationHeader));
    }

    [Fact]
    public async Task SavingTheCacheNamesTheConversation()
    {
        var (engine, handler) = Engine("{\"id\":\"qwen 3\",\"saved\":2}");

        Assert.Equal(2, await engine.SaveCacheAsync("qwen 3", "abc"));

        var (request, body) = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("http://engine:9000/v1/models/qwen%203/cache/save", request.RequestUri!.AbsoluteUri);
        Assert.Equal("{\"conversation\":\"abc\"}", body);
    }

    // An id the engine never saw: its 400 says why.
    [Fact]
    public async Task AnUnknownConversationFailsWithTheEnginesReason()
    {
        var handler = new FakeHandler((_, _) => FakeHandler.Text("{\"error\":{\"message\":\"no request named the conversation 'abc'\"}}",
            System.Net.HttpStatusCode.BadRequest));
        var engine = new HxtModelEngineConnection(new HttpClient(handler)) { Url = "http://engine:9000" };

        var e = await Assert.ThrowsAsync<ConnectionException>(() => engine.SaveCacheAsync("e", "abc"));
        Assert.Equal(400, e.Status);
        Assert.Contains("no request named the conversation 'abc'", e.Message);
    }

    [Fact]
    public async Task OurSettingsAreSentInOneGoBeforeTheModelLoads()
    {
        var (engine, handler) = Chatting(() => FakeHandler.Text("{\"id\":\"e\",\"loaded\":false}"));
        engine.Remember("e", new System.Text.Json.Nodes.JsonObject { ["max_draft"] = 2 });
        engine.Remember("e", new System.Text.Json.Nodes.JsonObject { ["kv_type"] = "fp8", ["max_draft"] = -1 });

        await Chat(engine);

        Assert.Equal(["GET /v1/models/e/loaded", "POST /v1/models/e/options", "POST /v1/chat/completions"], Asked(handler));
        Assert.Equal("{\"max_draft\":-1,\"kv_type\":\"fp8\"}", handler.Requests[1].Body);
    }

    [Fact]
    public async Task ALoadedModelKeepsWhatItHas()
    {
        var (engine, handler) = Chatting(() => FakeHandler.Text("{\"id\":\"e\",\"loaded\":true}"));
        engine.Remember("e", new System.Text.Json.Nodes.JsonObject { ["max_draft"] = 2 });

        await Chat(engine);

        Assert.Equal(["GET /v1/models/e/loaded", "POST /v1/chat/completions"], Asked(handler));
    }

    [Fact]
    public async Task WithNothingSetNothingIsAsked()
    {
        var (engine, handler) = Chatting(() => FakeHandler.Text("false"));
        engine.Remember("other", new System.Text.Json.Nodes.JsonObject { ["max_draft"] = 2 });

        await Chat(engine);

        Assert.Equal(["POST /v1/chat/completions"], Asked(handler));
    }

    [Fact]
    public async Task AnEngineThatCantSayStillChats()
    {
        var (engine, handler) = Chatting(() => FakeHandler.Text("{}", System.Net.HttpStatusCode.NotFound));
        engine.Remember("e", new System.Text.Json.Nodes.JsonObject { ["max_draft"] = 2 });

        await Chat(engine);

        Assert.Equal(["GET /v1/models/e/loaded", "POST /v1/chat/completions"], Asked(handler));
    }

    [Fact]
    public void OurSettingsAreSavedWithTheConnection()
    {
        string path = Path.Combine(Path.GetTempPath(), "hxtcode-settings-" + Guid.NewGuid().ToString("N") + ".json");
        try {
            var engine = new HxtModelEngineConnection { Model = "e" };
            engine.Remember("e", new System.Text.Json.Nodes.JsonObject { ["kv_type"] = "fp8" });
            var settings = new Settings { Connection = engine };
            // /settings works on copies: they keep them too.
            new ConnectionDrafts(settings).Keep(settings, ConnectionDrafts.ModelEngine);
            settings.Save(path);

            var loaded = Assert.IsType<HxtModelEngineConnection>(Settings.Load(path).Connection);
            Assert.Equal("{\"kv_type\":\"fp8\"}", loaded.ModelOptions["e"].ToJsonString());
        }
        finally {
            File.Delete(path);
        }
    }

    [Fact]
    public void EmptyBoxesAreLeftOutAndUnlistedOnesGuessTheirType()
    {
        var unlisted = HxtModelEngineConnection.ParseOptions(System.Text.Json.Nodes.JsonNode.Parse("{\"a\":1,\"b\":\"x\"}")).All;
        var typed = new Dictionary<string, string> { ["a"] = "  ", ["b"] = "2.5" };
        var problems = new List<string>();

        Assert.Equal("{\"b\":2.5}", HxtModelEngineConnection.Changes(unlisted, typed, problems).ToJsonString());
        Assert.Empty(problems);
    }
}
