using System.Text.Json.Nodes;
using HxTCode.Connections;

namespace HxTCode.Tests;

// The engine's sampling (temperature, top_k, ...) per model: its defaults from /sampling, ours on top.
public class HxtSamplingTests
{
    private const string Defaults = """
        {"id":"e","temperature":0.6,"top_k":20,"top_p":1,"min_p":0,"repeat_penalty":1,"repeat_last_n":64,
         "presence_penalty":0,"frequency_penalty":0}
        """;

    private static JsonObject Parsed => HxtModelEngineConnection.ParseSampling(JsonNode.Parse(Defaults));

    [Fact]
    public void TheDefaultsAreReadWithoutTheId()
    {
        Assert.Equal(["temperature", "top_k", "top_p", "min_p", "repeat_penalty", "repeat_last_n", "presence_penalty", "frequency_penalty"],
            Parsed.Select(p => p.Key));
    }

    [Fact]
    public void EachSettingShowsOursOrTheDefault()
    {
        var rows = HxtModelEngineConnection.SamplingOptions(Parsed, new JsonObject { ["temperature"] = 0.2 });

        EngineOption temperature = rows.Single(o => o.Name == "temperature");
        Assert.Equal("0.2", temperature.Text);
        Assert.Equal("0.6", temperature.DefaultText);
        Assert.True(temperature.Changed);
        Assert.Equal("number", temperature.Type);
        EngineOption topK = rows.Single(o => o.Name == "top_k");
        Assert.Equal("20", topK.Text);
        Assert.False(topK.Changed);
        Assert.Equal("integer", topK.Type);
        Assert.Equal("integer", rows.Single(o => o.Name == "repeat_last_n").Type);
        // A whole-looking default isn't a whole number.
        Assert.Equal("number", rows.Single(o => o.Name == "top_p").Type);
    }

    [Fact]
    public void OnlyValuesOtherThanTheDefaultAreKept()
    {
        var engine = new HxtModelEngineConnection();
        engine.KeepSampling("e", new JsonObject { ["temperature"] = 0.2, ["top_k"] = 40 }, Parsed);
        // Back to the default: dropped. 1.0 is the default 1.
        engine.KeepSampling("e", new JsonObject { ["top_k"] = 20, ["top_p"] = 1.0, ["min_p"] = 0.05 }, Parsed);

        Assert.Equal("{\"temperature\":0.2,\"min_p\":0.05}", engine.Sampling("e").ToJsonString());
        Assert.Empty(engine.Sampling("other"));
    }

    [Fact]
    public async Task EveryChatSendsTheValuesOtherThanTheDefault()
    {
        var handler = new FakeHandler((request, _) => request.RequestUri!.AbsolutePath == "/v1/chat/completions"
            ? FakeHandler.Text("data: [DONE]\n\n", type: "text/event-stream") : FakeHandler.Text("{}"));
        var engine = new HxtModelEngineConnection(new HttpClient(handler)) { Url = "http://engine:9000", Model = "e" };
        engine.KeepSampling("e", new JsonObject { ["temperature"] = 0.2, ["top_k"] = 40 }, Parsed);
        engine.KeepSampling("other", new JsonObject { ["min_p"] = 0.1 }, Parsed);

        for (int i = 0; i < 2; ++i)
            await Streams.Collect(engine.ChatAsync([new ChatMessage(ChatRole.User, "hi")]));

        var chats = handler.Requests.Where(r => r.Request.RequestUri!.AbsolutePath == "/v1/chat/completions").ToList();
        Assert.Equal(2, chats.Count);
        foreach (var chat in chats) {
            JsonNode body = JsonNode.Parse(chat.Body!)!;
            Assert.Equal(0.2, body["temperature"]!.GetValue<double>());
            Assert.Equal(40, body["top_k"]!.GetValue<int>());
            Assert.Null(body["min_p"]);
            Assert.Null(body["top_p"]);
        }
    }

    [Fact]
    public async Task WithNothingSetNoSamplingIsSent()
    {
        var handler = new FakeHandler((_, _) => FakeHandler.Text("data: [DONE]\n\n", type: "text/event-stream"));
        var engine = new HxtModelEngineConnection(new HttpClient(handler)) { Url = "http://engine:9000", Model = "e" };

        await Streams.Collect(engine.ChatAsync([new ChatMessage(ChatRole.User, "hi")]));

        Assert.Null(JsonNode.Parse(handler.Requests.Single().Body!)!["temperature"]);
    }

    [Fact]
    public async Task TheDefaultsComeFromTheEngine()
    {
        var handler = new FakeHandler((request, _) => request.RequestUri!.AbsolutePath == "/v1/models/e/sampling"
            ? FakeHandler.Text(Defaults) : FakeHandler.Text("{}", System.Net.HttpStatusCode.NotFound));
        var engine = new HxtModelEngineConnection(new HttpClient(handler)) { Url = "http://engine:9000" };

        JsonObject defaults = await engine.SamplingAsync("e");

        Assert.Equal(0.6, defaults["temperature"]!.GetValue<double>());
        Assert.Null(defaults["id"]);
    }

    [Fact]
    public void OurSamplingIsSavedWithTheConnection()
    {
        string path = Path.Combine(Path.GetTempPath(), "hxtcode-settings-" + Guid.NewGuid().ToString("N") + ".json");
        try {
            var engine = new HxtModelEngineConnection { Model = "e" };
            engine.KeepSampling("e", new JsonObject { ["temperature"] = 0.2 }, Parsed);
            var settings = new Settings { Connection = engine };
            // /settings works on copies: they keep it too.
            new ConnectionDrafts(settings).Keep(settings, ConnectionDrafts.ModelEngine);
            settings.Save(path);

            var loaded = Assert.IsType<HxtModelEngineConnection>(Settings.Load(path).Connection);
            Assert.Equal("{\"temperature\":0.2}", loaded.Sampling("e").ToJsonString());
        }
        finally {
            File.Delete(path);
        }
    }
}
