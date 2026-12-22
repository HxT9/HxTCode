using HxTCode.Agent;
using HxTCode.Connections;
using HxTCode.Mcp;
using HxTCode.Server;
using HxTCode.Telegram;
using HxTCode.Tools;

namespace HxTCode.Tests;

// The bot against the server's sessions, with a Telegram that only keeps what it was sent.
public sealed partial class TelegramBotTests : IDisposable
{
    private const long Chat = 7;
    private const long Me = 42;

    private readonly TempWorkspace temp = new();
    private readonly Jobs jobs = new();
    private IConnection model = new FakeConnection("Hi", " there");
    private SessionRegistry registry;
    private readonly FakeTelegram telegram = new();
    private TelegramBot bot;
    private readonly Settings settings = new();

    public TelegramBotTests()
    {
        registry = Registry();
        bot = Bot(TimeSpan.FromHours(1));
    }

    private string Home => Path.Combine(temp.Root, ".home");

    private SessionRegistry Registry() => new(folder => {
        var mcp = new McpManager([]);
        return (new AgentSession(new Workspace(folder), new SessionStore(Home, folder), jobs, mcp, Path.Combine(temp.Root, "mcp.json"),
            () => new DuckDuckGoSearch(), () => model), mcp);
    }, TimeSpan.FromMinutes(5), saved: folder => new SessionStore(Home, folder).List());

    private TelegramBot Bot(TimeSpan longTurn) =>
        new(telegram, new RegistryHost(registry, "telegram"), [Me], () => temp.Root, editEvery: TimeSpan.FromMilliseconds(20), longTurn: longTurn,
            memory: new ChatMemory(Path.Combine(temp.Root, "chats.json")), settings: settings, settingsPath: SettingsPath,
            commandsFolder: Path.Combine(temp.Root, ".commands"), cliReturn: TimeSpan.Zero);

    private string SettingsPath => Path.Combine(temp.Root, "settings.json");

    public void Dispose()
    {
        bot.Dispose();
        registry.Dispose();
        jobs.StopAll(TimeSpan.FromSeconds(5));
        temp.Dispose();
    }

    private Task Type(string text) => bot.HandleAsync(new Incoming(Chat, Me, text));

    private Task Press(string data, int? message = null) => bot.HandleAsync(new Incoming(Chat, Me, null, "press" + data, data, message));

    // The session the chat is attached to, as the server runs it.
    private async Task<AgentSession> Local()
    {
        await Shown(t => t.StartsWith("📎"));
        return registry.Local(Assert.Single(registry.List()).Key)!;
    }

    private async Task<FakeTelegram.Sent> Shown(Func<string, bool> fits)
    {
        FakeTelegram.Sent? found = null;
        await TestCommands.Until(() => (found = telegram.All().FirstOrDefault(m => fits(m.Text))) != null);
        return found!;
    }

    private Task Idle(string key) => TestCommands.Until(() => registry.List().Single(s => s.Key == key) is { Busy: false, Title.Length: > 0 });

    [Fact]
    public async Task SomeoneNotInTheListIsToldTheirIdAndNothingElse()
    {
        await bot.HandleAsync(new Incoming(Chat, 99, "/new"));

        Assert.Contains("Your Telegram id is 99", Assert.Single(telegram.All()).Text);
        Assert.Empty(registry.List());
    }

    [Fact]
    public async Task NewStartsASessionAndItsAnswerComesBack()
    {
        await Type("/new");
        await Shown(t => t.StartsWith("📎 (no message yet)") && t.Contains(temp.Root));
        Assert.Equal(1, Assert.Single(registry.List()).Attached);

        await Type("hello");

        await Shown(t => t == "Hi there");
        // What the chat sent doesn't come back to it.
        Assert.DoesNotContain(telegram.All(), m => m.Text.Contains("hello"));
    }

    [Fact]
    public async Task AnAnswersMarkdownShowsAsStylesAndAToolsNameAsItIs()
    {
        var call = new ToolCall("c1", "run_command", "{\"command\":\"echo **x**\"}");
        model = new FakeConnection { Script = [[ChatChunk.Answer("**Look**"), ChatChunk.ToolUse(call, "Run echo **x**")],
            [ChatChunk.Answer("[the "), ChatChunk.Answer("docs](https://x.io/a)")]] };
        await Type("/new");
        await Type("run it");
        FakeTelegram.Sent question = await Shown(t => t.StartsWith("❓ Run this command?"));
        await Press(question.Buttons![0].Data);

        FakeTelegram.Sent answer = await Shown(t => t == "the docs");
        Assert.Equal("https://x.io/a", Assert.Single(answer.Rich.Styles).Url);
        FakeTelegram.Sent tool = await Shown(t => t.StartsWith("Look") && t.Contains("🔧 Run echo **x**"));
        Assert.Equal((0, 4), (tool.Rich.Styles[0].Offset, tool.Rich.Styles[0].Length));
        Assert.Single(tool.Rich.Styles);
    }

    [Fact]
    public async Task AQuestionHasAButtonPerChoiceAndAPressAnswersIt()
    {
        var call = new ToolCall("c1", "run_command", "{\"command\":\"echo asked\"}");
        model = new FakeConnection { Script = [[ChatChunk.ToolUse(call, "Run echo asked")], [ChatChunk.Answer("done")]] };
        await Type("/new");
        await Type("run it");

        FakeTelegram.Sent question = await Shown(t => t.StartsWith("❓ Run this command?"));
        Assert.Contains("$ echo asked", question.Text);
        Assert.Contains(question.Buttons!, b => b.Text == "✖ No");
        await Press(question.Buttons![0].Data);

        await Shown(t => t.EndsWith("✔ Answered"));
        await Shown(t => t == "done");
        Assert.Contains("press" + question.Buttons[0].Data, telegram.Presses());
        Assert.Contains(telegram.All(), m => m.Text.Contains("🔧 Run echo asked"));
    }

    [Fact]
    public async Task OpeningASessionTellsWhereItIsAtThenShowsWhatOthersDo()
    {
        string key = registry.Start(temp.Root);
        IAgentSession other = registry.Get(key)!;
        other.Send("from the cli");
        await Idle(key);

        await Type("/sessions");
        FakeTelegram.Sent list = await Shown(t => t.StartsWith("Sessions on the server"));
        Button open = Assert.Single(list.Buttons!, b => b.Data == "open:" + key);
        Assert.Contains("from the cli", open.Text);
        await Press(open.Data);

        FakeTelegram.Sent note = await Shown(t => t.StartsWith("📎 from the cli"));
        Assert.Contains("Last answer:\nHi there", note.Text);

        other.Send("and more");
        await Shown(t => t == "💬 and more");
    }

    [Fact]
    public async Task AfterARestartTheChatGoesOnWithItsConversation()
    {
        await Type("/new");
        await Type("hello");
        await Shown(t => t == "Hi there");
        string key = Assert.Single(registry.List()).Key;
        await Idle(key);
        string id = registry.List()[0].SessionId;

        // The server (and the bot) start again: nothing runs, the chat just writes.
        bot.Dispose();
        registry.Dispose();
        registry = Registry();
        bot = Bot(TimeSpan.FromHours(1));
        await Type("again");

        HostedSession back = Assert.Single(registry.List());
        await Idle(back.Key);
        Assert.Equal(id, registry.List()[0].SessionId);
        Assert.Equal("hello", registry.List()[0].Title);
        Assert.Equal(2, telegram.All().Count(m => m.Text == "Hi there"));
    }

    // The server restarted while a CLI ran the chat's session: the chat waits for the CLI to come back
    // (it does within seconds) and goes on in its session, not in a copy resumed from the file.
    [Fact]
    public async Task AfterARestartTheChatWaitsForTheCliRunningItsSession()
    {
        new ChatMemory(Path.Combine(temp.Root, "chats.json")).Set(Chat, new ChatMemory.Place(temp.Root, "cli-session"));
        bot.Dispose();
        bot = new(telegram, new RegistryHost(registry, "telegram"), [Me], () => temp.Root, editEvery: TimeSpan.FromMilliseconds(20),
            memory: new ChatMemory(Path.Combine(temp.Root, "chats.json")), cliReturn: TimeSpan.FromSeconds(10));
        var cli = new CliSession();
        _ = Task.Delay(500).ContinueWith(_ => registry.Register("k", temp.Root, "cli-session", "conn", cli));

        await Type("from the chat");

        Assert.Equal(["from the chat"], cli.Sent);
        HostedSession only = Assert.Single(registry.List());
        Assert.Equal("cli", only.Owner);
    }

    // A CLI's session, as the server sees it: what's sent to it.
    private sealed class CliSession : IAgentSession
    {
        public List<string> Sent { get; } = [];
        public string SessionId => "cli-session";
        public IDisposable Listen(Action<SessionEvent> listener, long after = 0) => throw new NotSupportedException();
        public void Send(string prompt) => Sent.Add(prompt);
        public void Stop() { }
        public void Answer(int id, int row) { }
        public void RunShell(string command) { }
        public void MoveToBackground() { }
        public void Compact(string focus) { }
        public void TakeBack() { }
        public void Clear() { }
        public void Resume(string id) { }
        public void Rewind(RewindPoint point, RewindMode mode) { }
        public void Init() { }
    }

    [Fact]
    public async Task ResumeListsTheSavedConversationsAndGoesBackToOne()
    {
        await Type("/new");
        await Type("first");
        string key = Assert.Single(registry.List()).Key;
        await Idle(key);
        string first = registry.List()[0].SessionId;
        await Type("/clear");
        await Shown(t => t.StartsWith("🆕"));
        await Type("second");
        await TestCommands.Until(() => registry.List()[0] is { Busy: false, Title: "second" });

        await Type("/resume");
        FakeTelegram.Sent list = await Shown(t => t.StartsWith("Saved conversations in"));
        Button pick = Assert.Single(list.Buttons!, b => b.Text.Contains("first"));
        Assert.Contains(list.Buttons!, b => b.Text.Contains("second"));
        await Press(pick.Data);

        await Shown(t => t.StartsWith("↩ Back to a conversation"));
        Assert.Equal(first, Assert.Single(registry.List()).SessionId);
    }

    [Fact]
    public async Task DetachingLeavesTheSessionGoingOn()
    {
        await Type("/new");
        await Shown(t => t.StartsWith("📎"));

        await Type("/detach");
        await Shown(t => t.StartsWith("Detached"));

        HostedSession left = Assert.Single(registry.List());
        Assert.Equal(0, left.Attached);
        // It's forgotten too: nothing comes back on its own.
        await Type("hello");
        await Shown(t => t.StartsWith("No session yet"));
    }

    [Fact]
    public async Task ALongAnswerGoesOnInMoreMessages()
    {
        string[] pieces = [.. Enumerable.Range(0, 900).Select(i => $"line {i:000}\n")];
        model = new FakeConnection(pieces);
        await Type("/new");
        await Type("talk");

        await Shown(t => t.EndsWith("line 899"));
        List<FakeTelegram.Sent> parts = [.. telegram.All().Where(m => m.Text.StartsWith("line "))];
        Assert.True(parts.Count >= 2);
        Assert.All(parts, p => Assert.True(p.Text.Length <= TelegramBot.MaxText));
        Assert.Equal(string.Concat(pieces).TrimEnd('\n'), string.Join('\n', parts.Select(p => p.Text)));
    }

    [Fact]
    public async Task ALongTurnEndsWithAMessageOfItsOwn()
    {
        bot.Dispose();
        bot = Bot(TimeSpan.Zero);
        await Type("/new");
        await Type("hello");

        await Shown(t => t.StartsWith("✅ Done in"));
    }

    [Fact]
    public async Task ACommandUnknownToTheBotSaysSo()
    {
        await Type("/nope@HxTCodeBot");
        await Shown(t => t.StartsWith("No command /nope:"));

        Assert.Contains("/sessions", TelegramBot.Help("x"));
        Assert.Equal("1m 05s", TelegramBot.Took(TimeSpan.FromSeconds(65)));
        Assert.Equal("2h 00m", TelegramBot.Took(TimeSpan.FromHours(2)));
    }
}

// The CLI's commands, from a chat.
public sealed partial class TelegramBotTests
{
    [Fact]
    public async Task PlanTurnsPlanModeOnAndOff()
    {
        await Type("/new");
        AgentSession local = await Local();

        await Type("/plan");
        await Shown(t => t.StartsWith("📝 Plan mode: "));
        Assert.True(local.PlanMode);

        await Type("/plan");
        await Shown(t => t == "📝 Plan mode off.");
        Assert.False(local.PlanMode);
    }

    [Fact]
    public async Task ModeSetsTheSessionsPermissionMode()
    {
        await Type("/new");
        AgentSession local = await Local();

        await Type("/mode");
        FakeTelegram.Sent modes = await Shown(t => t == "Permission mode: Normal");
        Assert.StartsWith("✓ Normal", modes.Buttons![0].Text);
        await Press(modes.Buttons[(int)PermissionMode.AllowAll].Data, modes.Id);

        await Shown(t => t == "Permission mode: Allow all");
        Assert.Equal(PermissionMode.AllowAll, local.Permissions.Mode);
    }

    // The menu's message becomes the choices, then the menu again with the change; it's saved.
    [Fact]
    public async Task SettingsChangeInPlaceAndAreSaved()
    {
        await Type("/settings");
        FakeTelegram.Sent menu = await Shown(t => t.StartsWith("⚙️ Settings"));
        Button sandbox = Assert.Single(menu.Buttons!, b => b.Text.StartsWith("Sandbox: "));
        await Press(sandbox.Data, menu.Id);
        await TestCommands.Until(() => telegram.All()[menu.Id - 1].Text == "Sandbox");

        Button always = Assert.Single(telegram.All()[menu.Id - 1].Buttons!, b => b.Text == "Always");
        await Press(always.Data, menu.Id);

        await TestCommands.Until(() => telegram.All()[menu.Id - 1].Text.Contains("✔ Sandbox: Always"));
        Assert.Equal(SandboxMode.Always, settings.Permissions.Sandbox);
        Assert.Equal(SandboxMode.Always, Settings.Load(SettingsPath).Permissions.Sandbox);
    }

    [Fact]
    public async Task StepsGoToTheAttachedSessionToo()
    {
        await Type("/new");
        AgentSession local = await Local();
        await Type("/settings");
        FakeTelegram.Sent menu = await Shown(t => t.StartsWith("⚙️ Settings"));

        await Press("sv:steps:" + Array.IndexOf(StepLimits.Choices, 200), menu.Id);

        await TestCommands.Until(() => local.ToolSteps == 200);
        Assert.Equal(200, settings.ToolSteps);
    }

    [Fact]
    public async Task JobsListsThemAndOneCanBeStopped()
    {
        await Type("/new");
        await Local();
        Job job = jobs.Start(OperatingSystem.IsWindows() ? "echo started& ping -n 30 127.0.0.1 >nul" : "echo started; sleep 30", temp.Root);

        await Type("/jobs");
        FakeTelegram.Sent list = await Shown(t => t.StartsWith("Commands in the background"));
        Button row = Assert.Single(list.Buttons!, b => b.Text.StartsWith($"● {job.Id} "));
        await TestCommands.Until(() => job.Tail(5).Any(l => l.Contains("started")));
        await Press(row.Data);

        FakeTelegram.Sent shown = await Shown(t => t.StartsWith($"Job {job.Id} ·") && t.Contains("started"));
        await Press(Assert.Single(shown.Buttons!, b => b.Text == "⏹ Stop it").Data);

        await TestCommands.Until(() => !job.Running);
    }

    [Fact]
    public async Task MemoryShowsOneAndCanForgetIt()
    {
        await Type("/new");
        AgentSession local = await Local();
        local.Memories.Save("tabs", "Indent with tabs", "feedback", "Always tabs.");

        await Type("/memory");
        FakeTelegram.Sent list = await Shown(t => t.StartsWith("Memory · 1 memory"));
        Assert.StartsWith("📄 HXTCODE.md · none yet", list.Buttons![0].Text);
        await Press(Assert.Single(list.Buttons, b => b.Text.StartsWith("[feedback] tabs")).Data);
        FakeTelegram.Sent memory = await Shown(t => t.StartsWith("🧠 [feedback] tabs") && t.Contains("Always tabs."));

        await Press(Assert.Single(memory.Buttons!).Data);

        await Shown(t => t == "🗑 Forgot \"tabs\".");
        Assert.Empty(local.Memories.List());
    }

    [Fact]
    public async Task McpWithNoServersSaysWhereToAddThem()
    {
        await Type("/new");
        await Local();

        await Type("/mcp");

        await Shown(t => t.StartsWith("No MCP servers."));
    }

    [Fact]
    public async Task TheUsersOwnCommandsGoToTheSession()
    {
        Directory.CreateDirectory(Path.Combine(temp.Root, ".commands"));
        File.WriteAllText(Path.Combine(temp.Root, ".commands", "greet.md"), "Say hello to $ARGUMENTS");
        await Type("/help");
        await Shown(t => t.Contains("Your commands:\n/greet"));
        await Type("/new");
        await Local();

        await Type("/greet Bob");

        await Shown(t => t == "Hi there");
        Assert.Equal("Say hello to Bob", Assert.Single(registry.List()).Title);
    }

    // Every interface has every feature: each of the CLI's commands works from a chat too. /quit
    // leaves the CLI; a chat has /detach for that.
    [Fact]
    public async Task EveryCliCommandWorksFromAChat()
    {
        await Type("/new");
        await Local();

        foreach (string name in Commands.All.Select(c => c.Name).Where(n => n != "quit")) {
            await Type("/" + name);
            Assert.Contains("/" + name, TelegramBot.Help("x"));
        }

        Assert.DoesNotContain(telegram.All(), m => m.Text.StartsWith("No command /"));
    }

    // Telegram's "/" menu has the bot's commands and the user's own ones, as Telegram takes them.
    [Fact]
    public async Task TheMenuHasEveryCommand()
    {
        settings.Connection = new HxtModelEngineConnection();
        Directory.CreateDirectory(Path.Combine(temp.Root, ".commands"));
        File.WriteAllText(Path.Combine(temp.Root, ".commands", "greet.md"), "---\ndescription: Says hi\n---\nSay hello");
        File.WriteAllText(Path.Combine(temp.Root, ".commands", "Bad-Name.md"), "Nope");

        await bot.ShowCommandsAsync();

        foreach (var (name, _, _) in TelegramBot.Menu)
            Assert.Contains(telegram.Menu, c => c.Name == name);
        Assert.Contains(telegram.Menu, c => c.Name == "greet" && c.Does == "Says hi");
        Assert.DoesNotContain(telegram.Menu, c => c.Name == "Bad-Name");
        Assert.All(telegram.Menu, c => Assert.Matches("^[a-z0-9_]{1,32}$", c.Name));
        Assert.All(telegram.Menu, c => Assert.InRange(c.Does.Length, 1, 256));
    }

    // /hxt_cache_context is only for the HxT Model Engine: the menu and /help have it only then.
    [Fact]
    public async Task TheEnginesCommandComesAndGoesWithTheEndpoint()
    {
        settings.OtherConnections = [new HxtModelEngineConnection()];
        await bot.ShowCommandsAsync();
        Assert.DoesNotContain(telegram.Menu, c => c.Name == "hxt_cache_context");
        await Type("/help");
        await Shown(t => t.StartsWith("HxTCode\n") && !t.Contains("/hxt_cache_context"));

        await Type("/settings");
        FakeTelegram.Sent menu = await Shown(t => t.StartsWith("⚙️ Settings"));
        await Press("sv:endpoint:1", menu.Id);

        await TestCommands.Until(() => telegram.Menu.Any(c => c.Name == "hxt_cache_context"));
        await Type("/help");
        await Shown(t => t.StartsWith("HxTCode\n") && t.Contains("/hxt_cache_context"));
    }

    // A session a CLI runs: the bot can't reach its insides.
    [Fact]
    public async Task ASessionRunElsewhereSaysToUseItsCli()
    {
        bot.Dispose();
        bot = new TelegramBot(telegram, new Elsewhere(new RegistryHost(registry, "telegram")), [Me], () => temp.Root,
            editEvery: TimeSpan.FromMilliseconds(20), memory: new ChatMemory(Path.Combine(temp.Root, "chats.json")));
        await Type("/new");
        await Shown(t => t.StartsWith("📎"));

        await Type("/plan");

        await Shown(t => t == "This session runs in a CLI: use /plan there.");
    }

    private sealed class Elsewhere(IAgentHost host) : IAgentHost
    {
        public Task<IReadOnlyList<HostedSession>> ListAsync(CancellationToken cancel = default) => host.ListAsync(cancel);
        public Task<IReadOnlyList<SessionInfo>> SavedAsync(string folder, CancellationToken cancel = default) => host.SavedAsync(folder, cancel);
        public Task<IAgentSession> StartAsync(string folder, CancellationToken cancel = default) => host.StartAsync(folder, cancel);
        public Task<IAgentSession> AttachAsync(string key, CancellationToken cancel = default) => host.AttachAsync(key, cancel);
    }
}

// Keeps what the bot sent, and changes it as the bot edits it.
internal sealed class FakeTelegram : ITelegram
{
    public sealed record Sent(int Id, long Chat, string Text, IReadOnlyList<Button>? Buttons)
    {
        public Rich Rich { get; init; } = Text;
    }

    private readonly List<Sent> sent = [];
    private readonly List<string> presses = [];

    public List<Sent> All()
    {
        lock (sent)
            return [.. sent];
    }

    public List<string> Presses()
    {
        lock (presses)
            return [.. presses];
    }

    public Task<int> SendAsync(long chat, Rich text, IReadOnlyList<Button>? buttons = null, CancellationToken cancel = default)
    {
        Assert.InRange(text.Text.Length, 1, 4096);
        lock (sent) {
            sent.Add(new Sent(sent.Count + 1, chat, text.Text, buttons) { Rich = text });
            return Task.FromResult(sent.Count);
        }
    }

    public Task EditAsync(long chat, int message, Rich text, IReadOnlyList<Button>? buttons = null, CancellationToken cancel = default)
    {
        Assert.InRange(text.Text.Length, 1, 4096);
        lock (sent) {
            // Telegram refuses an edit that changes nothing.
            Assert.False(text.Same(sent[message - 1].Rich));
            sent[message - 1] = sent[message - 1] with { Text = text.Text, Buttons = buttons, Rich = text };
        }
        return Task.CompletedTask;
    }

    public IReadOnlyList<(string Name, string Does)> Menu { get; private set; } = [];

    public Task SetCommandsAsync(IReadOnlyList<(string Name, string Does)> commands, CancellationToken cancel = default)
    {
        Menu = commands;
        return Task.CompletedTask;
    }

    public Task PressedAsync(string pressId, string? text = null, CancellationToken cancel = default)
    {
        lock (presses)
            presses.Add(pressId);
        return Task.CompletedTask;
    }
}
