using System.Net;
using System.Text.Json.Nodes;
using HxTCode.Connections;

namespace HxTCode.Tests;

// /thinking: how hard the model thinks, told to the server the way it understands.
public class ThinkingTests
{
    private static readonly ChatMessage[] Hi = [new(ChatRole.User, "hi")];

    private static FakeHandler Answers() => new((_, _) => FakeHandler.Text("data: [DONE]\n\n", type: "text/event-stream"));

    private static async Task<JsonNode> Sent(LocalOpenAiConnection connection, FakeHandler handler)
    {
        await Streams.Collect(connection.ChatAsync(Hi));
        return JsonNode.Parse(handler.Requests[^1].Body!)!;
    }

    private static LocalOpenAiConnection Local(FakeHandler handler, ThinkingFormat format, ThinkingLevel level) =>
        new(new HttpClient(handler)) { Model = "m", ThinkingFormat = format, Thinking = level };

    [Theory]
    [InlineData(ThinkingLevel.Off, "none")]
    [InlineData(ThinkingLevel.Low, "low")]
    [InlineData(ThinkingLevel.High, "high")]
    public async Task TheEffortFormatSendsReasoningEffort(ThinkingLevel level, string effort)
    {
        var handler = Answers();

        JsonNode body = await Sent(Local(handler, ThinkingFormat.Effort, level), handler);

        Assert.Equal(effort, body["reasoning_effort"]?.ToString());
        Assert.Null(body["thinking_budget_tokens"]);
    }

    [Theory]
    [InlineData(ThinkingLevel.Off, 0)]
    [InlineData(ThinkingLevel.Medium, 4096)]
    public async Task TheBudgetFormatSendsATokenBudget(ThinkingLevel level, int budget)
    {
        var handler = Answers();

        JsonNode body = await Sent(Local(handler, ThinkingFormat.Budget, level), handler);

        Assert.Equal(budget, body["thinking_budget_tokens"]?.GetValue<int>());
        Assert.Null(body["reasoning_effort"]);
    }

    [Theory]
    [InlineData(ThinkingFormat.Effort, ThinkingLevel.Default)]
    [InlineData(ThinkingFormat.None, ThinkingLevel.High)]
    public async Task DefaultOrNoFormatSendsNothing(ThinkingFormat format, ThinkingLevel level)
    {
        var handler = Answers();

        JsonNode body = await Sent(Local(handler, format, level), handler);

        Assert.Null(body["reasoning_effort"]);
        Assert.Null(body["thinking_budget_tokens"]);
        Assert.Null(body["reasoning"]);
    }

    [Fact]
    public async Task AServerThatRefusesTheFieldIsAskedAgainWithout()
    {
        var handler = new FakeHandler((_, body) => body!.Contains("reasoning_effort")
            ? FakeHandler.Text("{\"error\":{\"message\":\"unknown field\"}}", HttpStatusCode.BadRequest)
            : FakeHandler.Text("data: {\"choices\":[{\"delta\":{\"content\":\"ok\"}}]}\n\ndata: [DONE]\n\n", type: "text/event-stream"));
        var connection = Local(handler, ThinkingFormat.Effort, ThinkingLevel.High);

        Assert.Equal("ok", await Streams.Collect(connection.ChatAsync(Hi)));

        Assert.Equal(2, handler.Requests.Count);
        Assert.True(connection.ThinkingRefused);
        // Left out from then on, until the level changes.
        await Streams.Collect(connection.ChatAsync(Hi));
        Assert.Equal(3, handler.Requests.Count);
        connection.Thinking = ThinkingLevel.Low;
        Assert.False(connection.ThinkingRefused);
    }

    [Fact]
    public async Task ABadRequestWithoutThinkingStillFails()
    {
        var handler = new FakeHandler((_, _) => FakeHandler.Text("{\"error\":{\"message\":\"bad\"}}", HttpStatusCode.BadRequest));
        var connection = Local(handler, ThinkingFormat.None, ThinkingLevel.High);

        var error = await Assert.ThrowsAsync<ConnectionException>(() => Streams.Collect(connection.ChatAsync(Hi)));

        Assert.Equal(400, error.Status);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task OnlyAFormatLetsAnOpenAiServerThink()
    {
        Assert.False(await new LocalOpenAiConnection().CanThinkAsync());
        Assert.True(await new LocalOpenAiConnection { ThinkingFormat = ThinkingFormat.Budget }.CanThinkAsync());
    }

    [Theory]
    [InlineData(ThinkingLevel.Medium, "{\"effort\":\"medium\"}")]
    [InlineData(ThinkingLevel.Off, "{\"enabled\":false}")]
    public async Task OpenRouterGetsReasoning(ThinkingLevel level, string reasoning)
    {
        var handler = Answers();
        var connection = new OpenRouterConnection(new HttpClient(handler)) { Model = "a/x", Thinking = level };

        JsonNode body = await Sent(connection, handler);

        Assert.Equal(reasoning, body["reasoning"]?.ToJsonString());
        Assert.Null(body["reasoning_effort"]);
    }

    [Theory]
    [InlineData("a/thinks", true)]
    [InlineData("b/plain", false)]
    [InlineData("c/unknown", true)]
    public async Task OpenRouterSaysWhichModelsThink(string model, bool thinks)
    {
        var handler = new FakeHandler((_, _) => FakeHandler.Text("{\"data\":[" +
            "{\"id\":\"a/thinks\",\"supported_parameters\":[\"tools\",\"reasoning\"]}," +
            "{\"id\":\"b/plain\",\"supported_parameters\":[\"tools\"]}]}"));

        Assert.Equal(thinks, await new OpenRouterConnection(new HttpClient(handler)) { Model = model }.CanThinkAsync());
    }

    [Fact]
    public void TheLevelAndFormatAreSavedWithEachType()
    {
        string path = Path.Combine(Path.GetTempPath(), "hxtcode-settings-" + Guid.NewGuid().ToString("N") + ".json");
        try {
            var settings = new Settings {
                Connection = new LocalOpenAiConnection { ThinkingFormat = ThinkingFormat.Budget, Thinking = ThinkingLevel.Low },
            };
            var drafts = new ConnectionDrafts(settings);
            drafts[1].Thinking = ThinkingLevel.High;
            drafts.Keep(settings, 1);
            settings.Save(path);

            var loaded = new ConnectionDrafts(Settings.Load(path));
            Assert.Equal((ThinkingFormat.Budget, ThinkingLevel.Low), (loaded[0].ThinkingFormat, loaded[0].Thinking));
            Assert.Equal(ThinkingLevel.High, loaded[1].Thinking);
            Assert.Contains("\"High\"", File.ReadAllText(path));
        }
        finally {
            File.Delete(path);
        }
    }

    [Fact]
    public void ThinkingIsACommand() => Assert.Equal(Command.Thinking, Commands.Parse("/thinking"));

    [Fact]
    public void TheBarShowsOnlyAChosenLevel()
    {
        Assert.Equal("", Thinking.Label(ThinkingLevel.Default));
        Assert.Equal("think high", Thinking.Label(ThinkingLevel.High));
    }

    // The engine's /models: each model's levels and its default; "old" is an engine that doesn't say.
    private const string EngineModels = "{\"data\":[" +
        "{\"id\":\"q\",\"reasoning_efforts\":[\"off\",\"low\",\"high\",\"xhigh\"],\"default_reasoning_effort\":\"high\"}," +
        "{\"id\":\"plain\",\"reasoning_efforts\":[],\"default_reasoning_effort\":null}," +
        "{\"id\":\"old\"}]}";

    private static FakeHandler Engine() => new((request, _) => request.RequestUri!.AbsolutePath.EndsWith("/models")
        ? FakeHandler.Text(EngineModels)
        : FakeHandler.Text("data: [DONE]\n\n", type: "text/event-stream"));

    [Fact]
    public async Task TheEngineOffersTheModelsOwnLevels()
    {
        var engine = new HxtModelEngineConnection(new HttpClient(Engine())) { Model = "q" };

        ThinkingMenu menu = await engine.ThinkingMenuAsync();

        Assert.Equal(["Default (the model's: high)", "off", "low", "high", "xhigh"], menu.Names);
        Assert.Equal(0, menu.Current);
    }

    [Fact]
    public async Task APickedEngineLevelIsSentForThatModelOnly()
    {
        var handler = Engine();
        var engine = new HxtModelEngineConnection(new HttpClient(handler)) { Model = "q" };

        engine.PickThinking(await engine.ThinkingMenuAsync(), 4);

        Assert.Equal("xhigh", (await Sent(engine, handler))["reasoning_effort"]?.ToString());
        Assert.Equal("xhigh", engine.ThinkingPicked);
        Assert.Equal(4, (await engine.ThinkingMenuAsync()).Current);
        engine.Model = "old";
        Assert.Null((await Sent(engine, handler))["reasoning_effort"]);
        Assert.Equal("", engine.ThinkingPicked);
    }

    [Fact]
    public async Task TheEngineDefaultSendsNothing()
    {
        var handler = Engine();
        var engine = new HxtModelEngineConnection(new HttpClient(handler)) { Model = "q", ThinkingFormat = ThinkingFormat.Effort,
            Thinking = ThinkingLevel.Medium };

        engine.PickThinking(await engine.ThinkingMenuAsync(), 0);

        Assert.Null((await Sent(engine, handler))["reasoning_effort"]);
    }

    [Fact]
    public async Task AnEngineModelWithNoLevelsSaysSo()
    {
        var engine = new HxtModelEngineConnection(new HttpClient(Engine())) { Model = "plain" };

        ThinkingMenu menu = await engine.ThinkingMenuAsync();

        Assert.Empty(menu.Names);
        Assert.Contains("plain", menu.Why);
    }

    [Fact]
    public async Task AnEngineThatListsNoLevelsHasNoneWhateverTheFormat()
    {
        var engine = new HxtModelEngineConnection(new HttpClient(Engine())) { Model = "old", ThinkingFormat = ThinkingFormat.Effort };

        ThinkingMenu menu = await engine.ThinkingMenuAsync();

        Assert.Empty(menu.Names);
        Assert.DoesNotContain("format", menu.Why);
    }

    [Theory]
    [InlineData(ThinkingFormat.Effort)]
    [InlineData(ThinkingFormat.Budget)]
    public async Task AnOldSavedFormatAndLevelAreNotSentToTheEngine(ThinkingFormat format)
    {
        var handler = Engine();
        var engine = new HxtModelEngineConnection(new HttpClient(handler)) { Model = "q", ThinkingFormat = format,
            Thinking = ThinkingLevel.Medium };

        JsonNode body = await Sent(engine, handler);

        Assert.Null(body["reasoning_effort"]);
        Assert.Null(body["thinking_budget_tokens"]);
        Assert.Equal("", engine.ThinkingPicked);
    }

    [Fact]
    public void TheEngineLevelsAreSaved()
    {
        string path = Path.Combine(Path.GetTempPath(), "hxtcode-settings-" + Guid.NewGuid().ToString("N") + ".json");
        try {
            var engine = new HxtModelEngineConnection { Model = "q" };
            engine.ModelEffort["q"] = "xhigh";
            var settings = new Settings { Connection = engine };
            new ConnectionDrafts(settings).Keep(settings, ConnectionDrafts.ModelEngine);
            settings.Save(path);

            var loaded = (HxtModelEngineConnection)Settings.Load(path).Connection;
            Assert.Equal("xhigh", loaded.ThinkingPicked);
        }
        finally {
            File.Delete(path);
        }
    }
}
