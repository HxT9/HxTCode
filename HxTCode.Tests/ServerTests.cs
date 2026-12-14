using HxTCode.Agent;
using HxTCode.Client;
using HxTCode.Connections;
using HxTCode.Mcp;
using HxTCode.Server;
using HxTCode.Tools;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

namespace HxTCode.Tests;

// A real server on a free port, its sessions on a fake model, and UIs attached through SignalR.
public sealed class ServerTests : IAsyncLifetime
{
    private readonly TempWorkspace temp = new();
    private readonly Jobs jobs = new();
    private IConnection model = new FakeConnection("Hi", " there");
    private WebApplication app = null!;
    private string url = "";
    private readonly List<RemoteHost> hosts = [];

    public async Task InitializeAsync()
    {
        app = ServerApp.Build(["--urls", "http://127.0.0.1:0"], folder => {
            var mcp = new McpManager([]);
            var store = new SessionStore(Path.Combine(temp.Root, ".home"), folder);
            return (new AgentSession(new Workspace(folder), store, jobs, mcp, Path.Combine(temp.Root, "mcp.json"),
                () => new DuckDuckGoSearch(), () => model), mcp);
        }, idleTimeout: TimeSpan.FromMinutes(5), grace: TimeSpan.FromMilliseconds(300));
        await app.StartAsync();
        url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
    }

    public async Task DisposeAsync()
    {
        foreach (RemoteHost host in hosts)
            await host.DisposeAsync();
        await app.StopAsync();
        await app.DisposeAsync();
        jobs.StopAll(TimeSpan.FromSeconds(5));
        temp.Dispose();
    }

    private async Task<RemoteHost> Ui()
    {
        RemoteHost host = await RemoteHost.ConnectAsync(url);
        hosts.Add(host);
        return host;
    }

    // What a UI heard.
    private sealed class Heard
    {
        private readonly List<SessionEvent> events = [];

        public void Add(SessionEvent e)
        {
            lock (events)
                events.Add(e);
        }

        public List<SessionEvent> All()
        {
            lock (events)
                return events.ToList();
        }

        public async Task<T> Next<T>(Func<T, bool>? fits = null) where T : SessionEvent
        {
            T? found = null;
            await TestCommands.Until(() => (found = All().OfType<T>().FirstOrDefault(e => fits?.Invoke(e) ?? true)) != null);
            return found!;
        }
    }

    [Fact]
    public async Task AUiStartsASessionAndHearsTheAnswer()
    {
        RemoteHost ui = await Ui();
        IAgentSession session = await ui.StartAsync(temp.Root);
        var heard = new Heard();
        using IDisposable listening = session.Listen(heard.Add);

        session.Send("hello");
        await heard.Next<Working>(w => w.Label == null);

        List<SessionEvent> all = heard.All();
        Assert.Equal(Enumerable.Range(1, all.Count).Select(i => (long)i), all.Select(e => e.Seq));
        Assert.Equal("hello", Assert.Single(all.OfType<PromptSent>()).Text);
        Assert.Equal("Hi there", string.Concat(all.OfType<AnswerChunk>().Where(c => c.Chunk.Kind == ChunkKind.Text).Select(c => c.Chunk.Text)));
        HostedSession hosted = Assert.Single(await ui.ListAsync());
        Assert.Equal(1, hosted.Attached);
        Assert.Equal(Path.GetFullPath(temp.Root), hosted.Folder);
    }

    [Fact]
    public async Task ASecondUiCatchesUpAndBothSeeTheSame()
    {
        RemoteHost first = await Ui();
        IAgentSession one = await first.StartAsync(temp.Root);
        var heardOne = new Heard();
        using IDisposable a = one.Listen(heardOne.Add);
        one.Send("first");
        await heardOne.Next<Working>(w => w.Label == null);

        RemoteHost second = await Ui();
        IAgentSession two = await second.AttachAsync((await second.ListAsync())[0].Key);
        var heardTwo = new Heard();
        using IDisposable b = two.Listen(heardTwo.Add);
        await heardTwo.Next<PromptSent>(p => p.Text == "first");
        two.Send("second");
        await heardOne.Next<PromptSent>(p => p.Text == "second");
        await TestCommands.Until(() => heardOne.All().Count(e => e is Working { Label: null }) == 2
            && heardTwo.All().Count == heardOne.All().Count);

        Assert.Equal(heardOne.All().Select(e => e.Seq), heardTwo.All().Select(e => e.Seq));
        Assert.Equal(2, (await first.ListAsync())[0].Attached);
    }

    [Fact]
    public async Task AQuestionAnsweredInOneUiClosesInTheOther()
    {
        var call = new ToolCall("c1", "run_command", "{\"command\":\"echo asked\"}");
        model = new FakeConnection { Script = [[ChatChunk.ToolUse(call)], [ChatChunk.Answer("done")]] };
        RemoteHost first = await Ui(), second = await Ui();
        IAgentSession one = await first.StartAsync(temp.Root);
        IAgentSession two = await second.AttachAsync((await second.ListAsync())[0].Key);
        var heardOne = new Heard();
        var heardTwo = new Heard();
        using IDisposable a = one.Listen(heardOne.Add);
        using IDisposable b = two.Listen(heardTwo.Add);

        one.Send("run it");
        QuestionAsked question = await heardTwo.Next<QuestionAsked>();
        two.Answer(question.Id, 0);

        await heardOne.Next<QuestionClosed>(c => c.Id == question.Id);
        AnswerChunk result = await heardOne.Next<AnswerChunk>(c => c.Chunk.Kind == ChunkKind.ToolResult);
        Assert.Contains("asked", result.Chunk.Text);
    }

    [Fact]
    public void ASessionNobodyWatchesClosesAfterTheIdleTime()
    {
        var time = new FakeTime();
        using var registry = new SessionRegistry(folder => {
            var mcp = new McpManager([]);
            return (new AgentSession(new Workspace(folder), new SessionStore(Path.Combine(temp.Root, ".home"), folder), jobs, mcp,
                Path.Combine(temp.Root, "mcp.json"), () => new DuckDuckGoSearch(), () => model), mcp);
        }, TimeSpan.FromMinutes(10), time, checkEvery: TimeSpan.FromDays(1));
        string key = registry.Start(temp.Root);
        registry.Attach(key, "ui1");

        time.Now += TimeSpan.FromHours(1);
        registry.CloseIdle();
        Assert.Single(registry.List());

        registry.Detach(key, "ui1");
        time.Now += TimeSpan.FromMinutes(9);
        registry.CloseIdle();
        Assert.Single(registry.List());

        time.Now += TimeSpan.FromMinutes(1);
        registry.CloseIdle();
        Assert.Empty(registry.List());
    }

    [Fact]
    public async Task AttachingToNothingFails()
    {
        RemoteHost ui = await Ui();

        await Assert.ThrowsAsync<InvalidOperationException>(() => ui.AttachAsync("nope"));
    }

    // A session run here (like the CLI's), linked to the server.
    private (AgentSession Session, HubLink Link) Cli(string? at = null)
    {
        var session = new AgentSession(temp.Workspace, new SessionStore(Path.Combine(temp.Root, ".home"), temp.Root), jobs, new McpManager([]),
            Path.Combine(temp.Root, "mcp.json"), () => new DuckDuckGoSearch(), () => model);
        return (session, new HubLink(at ?? url, session, temp.Root, TimeSpan.FromMilliseconds(100)));
    }

    [Fact]
    public async Task ACliSessionShowsOnTheServerAndOtherUisDriveIt()
    {
        var (session, link) = Cli();
        await using HubLink _ = link;
        await TestCommands.Until(() => link.Linked);
        RemoteHost ui = await Ui();
        HostedSession hosted = Assert.Single(await ui.ListAsync());
        Assert.Equal("cli", hosted.Owner);
        IAgentSession remote = await ui.AttachAsync(hosted.Key);
        var heard = new Heard();
        using IDisposable listening = remote.Listen(heard.Add);
        var here = new Heard();
        using IDisposable local = session.Listen(here.Add);

        session.Send("typed in the cli");
        await heard.Next<PromptSent>(p => p.Text == "typed in the cli");
        remote.Send("typed in another ui");

        await here.Next<PromptSent>(p => p.Text == "typed in another ui");
        await heard.Next<PromptSent>(p => p.Text == "typed in another ui");
        await TestCommands.Until(() => heard.All().Count(e => e is Working { Label: null }) == 2);
        Assert.Equal(here.All().Select(e => e.GetType()), heard.All().Select(e => e.GetType()));
    }

    // Telegram joins a CLI's session: what's typed in the CLI later, and the answers, show in the chat.
    [Fact]
    public async Task TelegramJoinedToACliSessionSeesWhatComesLater()
    {
        var (session, link) = Cli();
        await using HubLink _ = link;
        await TestCommands.Until(() => link.Linked);
        var telegram = new FakeTelegram();
        using var bot = new HxTCode.Telegram.TelegramBot(telegram, new RegistryHost(app.Services.GetRequiredService<SessionRegistry>(), "telegram"),
            [42], () => temp.Root, editEvery: TimeSpan.FromMilliseconds(20), memory: new HxTCode.Telegram.ChatMemory(Path.Combine(temp.Root, "chats.json")));
        await bot.HandleAsync(new HxTCode.Telegram.Incoming(7, 42, "/sessions"));
        await TestCommands.Until(() => telegram.All().Any(m => m.Buttons is { Count: > 0 }));
        HxTCode.Telegram.Button pick = telegram.All().Last(m => m.Buttons is { Count: > 0 }).Buttons![0];
        await bot.HandleAsync(new HxTCode.Telegram.Incoming(7, 42, null, "p", pick.Data, telegram.All().Count));
        await TestCommands.Until(() => telegram.All().Any(m => m.Text.StartsWith("📎")));

        session.Send("typed in the cli");

        await TestCommands.Until(() => telegram.All().Any(m => m.Text == "💬 typed in the cli"));
        await TestCommands.Until(() => telegram.All().Any(m => m.Text.Contains("Hi there")));
    }

    [Fact]
    public async Task AClosingCliHandsItsSessionToTheServer()
    {
        var (session, link) = Cli();
        await TestCommands.Until(() => link.Linked);
        session.Send("before");
        var here = new Heard();
        using (session.Listen(here.Add))
            await here.Next<EntryAdded>(e => e.Entry.Message.Role == ChatRole.Assistant);
        RemoteHost ui = await Ui();
        IAgentSession remote = await ui.AttachAsync((await ui.ListAsync())[0].Key);
        var heard = new Heard();
        using IDisposable listening = remote.Listen(heard.Add);
        await heard.Next<PromptSent>(p => p.Text == "before");

        await link.DisposeAsync();
        session.Dispose();

        // At once, not after the grace a dropped CLI gets.
        Assert.Equal(SessionRegistry.ServerOwner, (await ui.ListAsync())[0].Owner);
        SessionReset reset = await heard.Next<SessionReset>();
        Assert.Contains(reset.Entries, e => e.Shown == "before");
        Assert.Equal(SessionRegistry.ServerOwner, (await ui.ListAsync())[0].Owner);
        remote.Send("after");
        await heard.Next<AnswerChunk>(c => heard.All().IndexOf(c) > heard.All().FindIndex(e => e is PromptSent { Text: "after" })
            && heard.All().Any(e => e is PromptSent { Text: "after" }));
    }

    [Fact]
    public async Task ACliThatVanishesIsTakenOverAfterTheGrace()
    {
        var (session, link) = Cli();
        await TestCommands.Until(() => link.Linked);
        session.Send("before");
        RemoteHost ui = await Ui();
        IAgentSession remote = await ui.AttachAsync((await ui.ListAsync())[0].Key);
        var heard = new Heard();
        using IDisposable listening = remote.Listen(heard.Add);
        await heard.Next<Working>(w => w.Label == null);

        await link.VanishAsync();
        session.Dispose();

        await heard.Next<SessionReset>();
        Assert.Equal(SessionRegistry.ServerOwner, (await ui.ListAsync())[0].Owner);
    }

    [Fact]
    public async Task ACliStartedBeforeTheServerLinksOnceItIsUp()
    {
        int port;
        using (var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0)) {
            probe.Start();
            port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
        }
        string later = $"http://127.0.0.1:{port}";
        var (session, link) = Cli(later);
        await Task.Delay(300);
        Assert.False(link.Linked);

        WebApplication server = ServerApp.Build(["--urls", later], folder => throw new InvalidOperationException());
        await server.StartAsync();
        try {
            await TestCommands.Until(() => link.Linked);
            await using RemoteHost ui = await RemoteHost.ConnectAsync(later);
            Assert.Equal("cli", Assert.Single(await ui.ListAsync()).Owner);
        }
        finally {
            // Gone before the server stops, which else waits for them.
            await link.VanishAsync();
            session.Dispose();
            await server.StopAsync();
            await server.DisposeAsync();
        }
    }

    // Regression: a take-over that failed threw on a timer and brought the whole server down.
    [Fact]
    public async Task ATakeOverThatFailsTellsTheUisAndTheServerGoesOn()
    {
        using var registry = new SessionRegistry(_ => throw new IOException("disk full"), TimeSpan.FromMinutes(10),
            grace: TimeSpan.FromMilliseconds(50));
        var owner = new SessionRelay("s1");
        registry.Register("k1", temp.Root, "s1", "conn1", owner);
        var heard = new Heard();
        using IDisposable listening = registry.Get("k1")!.Listen(heard.Add);

        registry.OwnerLeft("conn1");

        Notice notice = await heard.Next<Notice>();
        Assert.Contains("disk full", notice.Text);
        await TestCommands.Until(() => registry.List().Count == 0);
    }

    [Fact]
    public void TheServersScreenOpensAndClosesOnlyTheServersOwnSessions()
    {
        var registry = app.Services.GetRequiredService<SessionRegistry>();
        string own = registry.Start(temp.Root);
        registry.Register("cli1", temp.Root, "s1", "conn1", new SessionRelay("s1"));

        Assert.NotNull(registry.Local(own));
        Assert.Null(registry.Local("cli1"));
        Assert.Null(registry.Local("nope"));

        Assert.False(registry.Close("cli1"));
        Assert.True(registry.Close(own));
        Assert.Equal(["cli1"], registry.List().Select(s => s.Key));
    }

    // Regression: Visual Studio's launch profile had the server on its own ports, so no CLI found it.
    [Fact]
    public void StartedFromVisualStudioTheServerIsWhereTheClisLook()
    {
        string profiles = Path.Combine(SourceFolder(), "..", "HxTCode.Server", "Properties", "launchSettings.json");
        Assert.True(File.Exists(profiles));
        using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(profiles));
        foreach (var profile in json.RootElement.GetProperty("profiles").EnumerateObject())
            if (profile.Value.TryGetProperty("applicationUrl", out var urls))
                Assert.Equal(ServerApp.DefaultUrl, urls.GetString());
    }

    // The tests' own source folder (they may run from anywhere).
    private static string SourceFolder([System.Runtime.CompilerServices.CallerFilePath] string file = "") => Path.GetDirectoryName(file)!;

    [Fact]
    public void TheHomeScreenSaysWhatRunsAndWhere()
    {
        HostedSession working = new("k1", @"C:\Users\me\app", "s1", SessionRegistry.ServerOwner, 2, true, "fix\nthe build");
        HostedSession cli = new("k2", @"D:\other", "s2", "cli", 1, false);

        Assert.Equal(@"● fix the build · server · 2 UIs · ~\app", ServerRows.Row(working, @"C:\Users\me"));
        Assert.Equal(@"○ (no message yet) · CLI · 1 UI · D:\other", ServerRows.Row(cli, @"C:\Users\me"));
        Assert.Equal(" HxTCode server at http://x · up 1h 05m\n 2 sessions (1 working, 1 run by a CLI) · 3 UIs attached",
            ServerRows.Header("http://x", TimeSpan.FromMinutes(65), [working, cli]));
        Assert.Equal("2d 3h", ServerRows.Uptime(TimeSpan.FromHours(51)));
        Assert.Equal("0m 09s", ServerRows.Uptime(TimeSpan.FromSeconds(9)));
    }

    [Fact]
    public void ANewSessionIsOfferedTheFolderInTheSettings()
    {
        Assert.Equal(@"C:\started", ServerRows.StartFolder(new ServerOptions(), @"C:\started"));
        Assert.Equal(@"G:\Work", ServerRows.StartFolder(new ServerOptions { Folder = @" G:\Work " }, @"C:\started"));

        string path = Path.Combine(temp.Root, "settings.json");
        new Settings { Server = { Folder = @"G:\Work" } }.Save(path);
        Assert.Equal(@"G:\Work", Settings.Load(path).Server.Folder);
    }

    [Fact]
    public void TheListShowsAConversationByItsFirstMessage()
    {
        var relay = new SessionRelay("s1");
        Assert.Equal("", relay.Title);

        relay.Feed(new PromptSent("fix the build"));
        relay.Feed(new PromptSent("and the tests"));
        Assert.Equal("fix the build", relay.Title);

        relay.Feed(new SessionReset("s2", [
            new SessionEntry(new ChatMessage(ChatRole.User, "remembered"), Event: true),
            new SessionEntry(new ChatMessage(ChatRole.User, "an old one")),
        ]));
        Assert.Equal("an old one", relay.Title);

        relay.Feed(new SessionReset("s3", []));
        Assert.Equal("", relay.Title);
    }
}
