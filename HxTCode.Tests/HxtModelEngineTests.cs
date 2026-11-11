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
}
