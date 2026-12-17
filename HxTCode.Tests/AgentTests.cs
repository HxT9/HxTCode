using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using HxTCode.Connections;
using HxTCode.Tools;

namespace HxTCode.Tests;

// A model for several conversations at once: each one is told apart by its first user message (the
// main prompt, or a subagent's task), and its n-th request streams Scripts[that][n] (the last one once
// they run out). `Hang` conversations wait after their script until stopped; `Before` runs first.
internal sealed class RoutedConnection(Dictionary<string, ChatChunk[][]> scripts) : IConnection
{
    public ConcurrentQueue<(string Conversation, IReadOnlyList<ChatMessage> Messages, IReadOnlyList<ToolSpec>? Tools)> Calls { get; } = [];
    public HashSet<string> Hang { get; init; } = [];
    public Func<string, CancellationToken, Task>? Before { get; init; }
    // Conversations whose request was stopped.
    public ConcurrentQueue<string> Stopped { get; } = [];

    public string DisplayType => "routed";

    public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken cancel = default) =>
        Task.FromResult<IReadOnlyList<string>>(["fake"]);

    public IEnumerable<IReadOnlyList<ChatMessage>> Of(string conversation) =>
        Calls.Where(c => c.Conversation == conversation).Select(c => c.Messages);

    public async IAsyncEnumerable<ChatChunk> ChatAsync(IReadOnlyList<ChatMessage> messages, IReadOnlyList<ToolSpec>? tools = null,
        [EnumeratorCancellation] CancellationToken cancel = default)
    {
        string conversation = messages.First(m => m.Role == ChatRole.User).Content;
        int step = messages.Count(m => m.Role == ChatRole.Assistant);
        Calls.Enqueue((conversation, messages.ToList(), tools));
        if (Before != null)
            await Before(conversation, cancel);
        ChatChunk[][] script = scripts[conversation];
        foreach (ChatChunk chunk in script[Math.Min(step, script.Length - 1)]) {
            await Task.Yield();
            yield return chunk;
        }
        if (Hang.Contains(conversation)) {
            try {
                await Task.Delay(Timeout.Infinite, cancel);
            }
            finally {
                Stopped.Enqueue(conversation);
            }
        }
    }
}

public sealed class AgentToolTests : IDisposable
{
    private readonly TempWorkspace temp = new TempWorkspace().With("a.txt", "hello\n");
    private readonly ToolBox tools;
    private readonly ChatSession session;
    // The subagents' news, as the screen would get it.
    private readonly ConcurrentQueue<string> news = [];

    public AgentToolTests()
    {
        tools = ToolBox.WithAgents(temp.Workspace);
        session = new ChatSession(tools, "main");
        tools.Agents!.Ended += (_, text) => {
            news.Enqueue(text);
            session.Notify(text, keep: true);
        };
    }

    public void Dispose()
    {
        tools.Agents!.Runs.DropAll();
        temp.Dispose();
    }

    private static ToolCall Agent(string id, string task, string? type = null, string description = "look around")
    {
        var arguments = new JsonObject { ["description"] = description, ["prompt"] = task };
        if (type != null)
            arguments["type"] = type;
        return new ToolCall(id, "agent", arguments.ToJsonString());
    }

    private static readonly ToolCall ReadA = new("r1", "read_file", "{\"path\":\"a.txt\"}");

    private static async Task<List<ChatChunk>> All(IAsyncEnumerable<ChatChunk> chunks)
    {
        var all = new List<ChatChunk>();
        await foreach (ChatChunk chunk in chunks)
            all.Add(chunk);
        return all;
    }

    private Task AgentsEnded() => tools.Agents!.Runs.AllEnded().WaitAsync(TimeSpan.FromSeconds(10));

    // The agent tool only starts it: the main answer goes on at once, and the subagent's answer comes
    // later as news, which starts a turn of its own.
    [Fact]
    public async Task TheSubagentRunsInTheBackgroundAndItsAnswerComesAsNews()
    {
        var childGoes = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var connection = new RoutedConnection(new() {
            ["go"] = [[ChatChunk.ToolUse(Agent("c1", "find hello", "explore"))], [ChatChunk.Answer("waiting for it")],
                [ChatChunk.Answer("it says hello")]],
            ["find hello"] = [[ChatChunk.ToolUse(ReadA)], [ChatChunk.Answer("a.txt line 1 says hello")]],
        }) {
            // The subagent waits until the main answer is over.
            Before = (conversation, cancel) => conversation == "find hello" ? childGoes.Task.WaitAsync(cancel) : Task.CompletedTask,
        };

        List<ChatChunk> chunks = await All(session.SendAsync(connection, "go"));
        Assert.Equal("Explore agent: look around", chunks.First(c => c.Kind == ChunkKind.ToolCall).Text);
        ToolResult started = chunks.Single(c => c.Kind == ChunkKind.ToolResult).Result!;
        Assert.True(started.Ok);
        Assert.Equal("started in the background", started.Summary);
        Assert.StartsWith("Started agent 1 (Explore agent: look around) in the background.", started.Text);
        Assert.Equal("waiting for it", session.Messages[^1].Content);
        Assert.True(tools.Agents!.Runs.All.Single().Running);

        childGoes.SetResult();
        await AgentsEnded();
        List<ChatChunk> later = await All(session.SendEventsAsync(connection));

        string done = later.Single(c => c.Kind == ChunkKind.Event).Text;
        Assert.StartsWith("[agent 1 done] Explore agent: look around\na.txt line 1 says hello\n\n(1 tool use · ", done);
        Assert.Equal("it says hello", session.Messages[^1].Content);
        // The subagent's own steps never reach the main conversation.
        Assert.DoesNotContain(connection.Of("go").Last(), m => m.Content.Contains("1  hello"));
        // The subagent got its own system prompt and saw the file.
        IReadOnlyList<ChatMessage> child = connection.Of("find hello").Last();
        Assert.Equal(ChatRole.System, child[0].Role);
        Assert.Contains("subagent", child[0].Content);
        Assert.Contains("1  hello", child[^1].Content);
    }

    [Fact]
    public async Task SubagentsCannotStartSubagents()
    {
        var connection = new RoutedConnection(new() {
            ["go"] = [[ChatChunk.ToolUse(Agent("c1", "explore it", "explore")), ChatChunk.ToolUse(Agent("c2", "change it"))],
                [ChatChunk.Answer("ok")]],
            ["explore it"] = [[ChatChunk.ToolUse(Agent("x1", "deeper"))], [ChatChunk.Answer("no agents here")]],
            ["change it"] = [[ChatChunk.Answer("fine")]],
        });

        await All(session.SendAsync(connection, "go"));
        await AgentsEnded();

        var specs = connection.Calls.GroupBy(c => c.Conversation).ToDictionary(g => g.Key, g => g.First().Tools!.Select(t => t.Name).ToList());
        Assert.Contains("agent", specs["go"]);
        // Those of their kind that the main conversation has (no web tools here).
        Assert.Equal(AgentTool.LookingTools.Intersect(specs["go"]).Order(), specs["explore it"].Order());
        Assert.Equal(AgentTool.CodingTools.Intersect(specs["go"]).Order(), specs["change it"].Order());
        Assert.Contains("run_command", specs["change it"]);
        Assert.DoesNotContain("run_command", specs["explore it"]);
        Assert.Contains(connection.Of("explore it").Last(), m => m.Content.StartsWith("Error: There is no tool named agent"));
        Assert.DoesNotContain(connection.Calls, c => c.Conversation == "deeper");
    }

    [Fact]
    public async Task SeveralAgentsRunAtTheSameTime()
    {
        // Each subagent waits for the other to have started: one after the other would never end.
        var started = new ConcurrentDictionary<string, TaskCompletionSource>();
        TaskCompletionSource Started(string name) => started.GetOrAdd(name, _ => new(TaskCreationOptions.RunContinuationsAsynchronously));
        var connection = new RoutedConnection(new() {
            ["go"] = [[ChatChunk.ToolUse(Agent("c1", "one")), ChatChunk.ToolUse(ReadA), ChatChunk.ToolUse(Agent("c2", "two"))],
                [ChatChunk.Answer("both started")]],
            ["one"] = [[ChatChunk.Answer("first")]],
            ["two"] = [[ChatChunk.Answer("second")]],
        }) {
            Before = async (conversation, cancel) => {
                if (conversation is "one" or "two") {
                    Started(conversation).TrySetResult();
                    await Started(conversation == "one" ? "two" : "one").Task.WaitAsync(TimeSpan.FromSeconds(10), cancel);
                }
            },
        };

        await All(session.SendAsync(connection, "go"));
        await AgentsEnded();

        Assert.Equal("1  hello\n", session.Messages.Single(m => m.ToolCallId == "r1").Content);
        Assert.Equal(["[agent 1 done] General agent: look around\nfirst", "[agent 2 done] General agent: look around\nsecond"],
            news.Select(n => n[..n.IndexOf("\n\n(")]).Order());
    }

    // Esc stops the main answer only: the subagents go on.
    [Fact]
    public async Task StoppingTheMainAnswerLeavesTheSubagentsRunning()
    {
        using var cancel = new CancellationTokenSource();
        RoutedConnection? connection = null;
        connection = new RoutedConnection(new() {
            ["go"] = [[ChatChunk.ToolUse(Agent("c1", "one")), ChatChunk.ToolUse(Agent("c2", "two"))], [ChatChunk.Answer("waiting")]],
            ["one"] = [[ChatChunk.Answer("thinking...")]],
            ["two"] = [[ChatChunk.Answer("thinking...")]],
        }) {
            Hang = ["one", "two"],
            // Esc while the main answer goes on, once both subagents are waiting for the model.
            Before = async (conversation, token) => {
                if (conversation != "go" || connection!.Of("go").Count() < 2)
                    return;
                while (connection.Calls.Count(c => c.Conversation is "one" or "two") < 2)
                    await Task.Delay(10, token);
                cancel.Cancel();
                await Task.Delay(Timeout.Infinite, token);
            },
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => All(session.SendAsync(connection, "go", cancel.Token)));

        Assert.Empty(connection.Stopped);
        Assert.All(tools.Agents!.Runs.All, r => Assert.True(r.Running));
        foreach (AgentRun run in tools.Agents.Runs.All)
            run.Stop();
        await AgentsEnded();
        Assert.Equal(["one", "two"], connection.Stopped.Order());
    }

    // The user stops one subagent (x x on its row): it ends and says so; the other goes on.
    [Fact]
    public async Task StoppingOneSubagentLeavesTheOthers()
    {
        AgentTool agents = tools.Agents!;
        var connection = new RoutedConnection(new() {
            ["go"] = [[ChatChunk.ToolUse(Agent("c1", "one", description: "One")), ChatChunk.ToolUse(Agent("c2", "two"))],
                [ChatChunk.Answer("waiting")]],
            ["one"] = [[ChatChunk.Answer("thinking...")]],
            ["two"] = [[ChatChunk.Answer("2")]],
        }) {
            Hang = ["one"],
            Before = (conversation, cancel) => {
                if (conversation == "one")
                    _ = Task.Run(async () => {
                        await Task.Delay(50);
                        agents.Runs.All.Single(r => r.Task == "one").Stop();
                    });
                return Task.CompletedTask;
            },
        };

        await All(session.SendAsync(connection, "go"));
        await AgentsEnded();

        Assert.Equal([AgentState.Stopped, AgentState.Done], agents.Runs.All.Select(r => r.State));
        Assert.Equal("General agent: One", agents.Runs.All[0].Title);
        Assert.Contains(news, n => n.StartsWith("[agent 1 stopped] General agent: One\nThe user stopped it"));
        Assert.Contains(news, n => n.StartsWith("[agent 2 done]"));
    }

    // A new conversation (/clear) stops them without news: there's nobody to tell any more.
    [Fact]
    public async Task DroppedSubagentsStopWithoutNews()
    {
        var connection = new RoutedConnection(new() {
            ["go"] = [[ChatChunk.ToolUse(Agent("c1", "one"))], [ChatChunk.Answer("waiting")]],
            ["one"] = [[ChatChunk.Answer("thinking...")]],
        }) { Hang = ["one"] };

        await All(session.SendAsync(connection, "go"));
        AgentRun run = tools.Agents!.Runs.All.Single();
        while (!connection.Calls.Any(c => c.Conversation == "one"))
            await Task.Delay(10);
        tools.Agents.Runs.DropAll();
        await run.Ended.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(AgentState.Stopped, run.State);
        Assert.Empty(tools.Agents.Runs.All);
        Assert.Empty(news);
    }

    // The user writes to a subagent that ended: it goes on with its own conversation, and its new
    // answer comes as news again, saying the user wrote to it.
    [Fact]
    public async Task AMessageToAnEndedSubagentStartsItAgain()
    {
        var connection = new RoutedConnection(new() {
            ["go"] = [[ChatChunk.ToolUse(Agent("c1", "find hello", "explore"))], [ChatChunk.Answer("waiting")]],
            ["find hello"] = [[ChatChunk.Answer("found hello")], [ChatChunk.Answer("no goodbye")]],
        });
        await All(session.SendAsync(connection, "go"));
        await AgentsEnded();
        AgentRun run = tools.Agents!.Runs.All.Single();

        Assert.True(run.Send("and goodbye?"));
        Assert.True(run.Running);
        await AgentsEnded();

        Assert.Equal(AgentState.Done, run.State);
        Assert.Equal(2, news.Count);
        Assert.StartsWith("[agent 1 done] Explore agent: look around (after the user wrote to it)\nno goodbye", news.Last());
        IReadOnlyList<ChatMessage> child = connection.Of("find hello").Last();
        Assert.Equal(["find hello", "found hello", "and goodbye?"], child.Skip(1).Select(m => m.Content));
        // Its chat shows the message as the user's.
        Assert.Contains(run.Watch(_ => { }), c => c.Kind == ChunkKind.Steer && c.Text == "and goodbye?");
    }

    // While it works, the message joins its next step; there's one answer, for both.
    [Fact]
    public async Task AMessageWhileItWorksJoinsItsNextStep()
    {
        AgentRun? run = null;
        var connection = new RoutedConnection(new() {
            ["go"] = [[ChatChunk.ToolUse(Agent("c1", "read a"))], [ChatChunk.Answer("waiting")]],
            ["read a"] = [[ChatChunk.ToolUse(ReadA)], [ChatChunk.Answer("read it, and b too")]],
        }) {
            Before = (conversation, cancel) => {
                if (conversation == "read a" && run == null) {
                    run = tools.Agents!.Runs.All.Single();
                    Assert.True(run.Send("read b too"));
                }
                return Task.CompletedTask;
            },
        };

        await All(session.SendAsync(connection, "go"));
        await AgentsEnded();

        IReadOnlyList<ChatMessage> second = connection.Of("read a").Last();
        Assert.Equal(ChatRole.User, second[^1].Role);
        Assert.Equal("read b too", second[^1].Content);
        Assert.StartsWith("[agent 1 done] General agent: look around (after the user wrote to it)\nread it, and b too", Assert.Single(news));
    }

    [Fact]
    public async Task ADroppedSubagentCantBeWrittenTo()
    {
        var connection = new RoutedConnection(new() {
            ["go"] = [[ChatChunk.ToolUse(Agent("c1", "one"))], [ChatChunk.Answer("waiting")]],
            ["one"] = [[ChatChunk.Answer("done")]],
        });
        await All(session.SendAsync(connection, "go"));
        await AgentsEnded();
        AgentRun run = tools.Agents!.Runs.All.Single();

        tools.Agents.Runs.DropAll();

        Assert.False(run.Send("more"));
        Assert.False(run.Running);
    }

    // Its chat is kept for the screen: what it said so far, then each new piece as it comes.
    [Fact]
    public async Task ASubagentsChatIsKeptAndCanBeWatched()
    {
        AgentTool agents = tools.Agents!;
        var watched = new ConcurrentQueue<ChatChunk>();
        IReadOnlyList<ChatChunk>? before = null;
        var connection = new RoutedConnection(new() {
            ["go"] = [[ChatChunk.ToolUse(Agent("c1", "find hello", "explore"))], [ChatChunk.Answer("ok")]],
            ["find hello"] = [[ChatChunk.Answer("looking"), ChatChunk.ToolUse(ReadA)], [ChatChunk.Answer("found it")]],
        }) {
            // Starts watching once the subagent has read the file.
            Before = (conversation, cancel) => {
                if (conversation == "find hello" && before == null && agents.Runs.All.Count == 1 && agents.Runs.All[0].Watch(_ => { }).Count > 0)
                    before = agents.Runs.All[0].Watch(watched.Enqueue);
                return Task.CompletedTask;
            },
        };

        await All(session.SendAsync(connection, "go"));
        await AgentsEnded();

        AgentRun run = agents.Runs.All.Single();
        Assert.Equal("find hello", run.Task);
        Assert.Equal(AgentState.Done, run.State);
        Assert.Contains("1 tool use", run.Status);
        Assert.NotNull(before);
        Assert.Contains(before, c => c.Kind == ChunkKind.ToolResult);
        Assert.Contains(watched, c => c.Kind == ChunkKind.Text && c.Text == "found it");
        Assert.Equal(run.Watch(_ => { }).Count, before.Count + watched.Count);
        agents.Runs.ClearEnded();
        Assert.Empty(agents.Runs.All);
    }

    [Fact]
    public async Task ASubagentsQuestionSaysWhoAsksAndGoesThroughTheSameApproval()
    {
        var askers = new ConcurrentQueue<string?>();
        tools.Confirm = (change, _) => {
            askers.Enqueue(ToolBox.Asking);
            return Task.FromResult(Approval.Once);
        };
        var writeB = new ToolCall("w1", "write_file", "{\"path\":\"b.txt\",\"content\":\"b\"}");
        var writeC = new ToolCall("w2", "write_file", "{\"path\":\"c.txt\",\"content\":\"c\"}");
        var connection = new RoutedConnection(new() {
            ["go"] = [[ChatChunk.ToolUse(writeC), ChatChunk.ToolUse(Agent("c1", "make b", description: "Make b"))], [ChatChunk.Answer("ok")]],
            ["make b"] = [[ChatChunk.ToolUse(writeB)], [ChatChunk.Answer("made b")]],
        });

        await All(session.SendAsync(connection, "go"));
        await AgentsEnded();

        Assert.Equal([null, "Make b"], askers.OrderBy(a => a ?? ""));
        Assert.Equal("b", File.ReadAllText(Path.Combine(temp.Root, "b.txt")));
        Assert.Equal("c", File.ReadAllText(Path.Combine(temp.Root, "c.txt")));
    }

    // While its question waits for the user, the subagent's row says it's blocked; after, it works again.
    [Fact]
    public async Task ASubagentWaitingForAnOkIsBlocked()
    {
        var seen = new ConcurrentQueue<bool>();
        tools.Confirm = (change, _) => {
            if (ToolBox.Asking != null)
                seen.Enqueue(tools.Agents!.Runs.All.Single().Blocked);
            return Task.FromResult(Approval.Once);
        };
        var writeB = new ToolCall("w1", "write_file", "{\"path\":\"b.txt\",\"content\":\"b\"}");
        var connection = new RoutedConnection(new() {
            ["go"] = [[ChatChunk.ToolUse(Agent("c1", "make b", description: "Make b"))], [ChatChunk.Answer("ok")]],
            ["make b"] = [[ChatChunk.ToolUse(writeB)], [ChatChunk.Answer("made b")]],
        });

        await All(session.SendAsync(connection, "go"));
        await AgentsEnded();

        Assert.Equal([true], seen);
        Assert.False(tools.Agents!.Runs.All.Single().Blocked);
    }

    // A subagent's changes are saved in the checkpoints of the message that started it, so Esc can
    // take them back, even when they come after the main answer ended.
    [Fact]
    public async Task ASubagentsChangesGetCheckpoints()
    {
        var checkpoints = new Checkpoints(Path.Combine(temp.Root, ".checkpoints"));
        var withCheckpoints = new ChatSession(tools, "main", checkpoints);
        tools.Confirm = (_, _) => Task.FromResult(Approval.Once);
        var connection = new RoutedConnection(new() {
            ["go"] = [[ChatChunk.ToolUse(Agent("c1", "change a"))], [ChatChunk.Answer("ok")]],
            ["change a"] = [[ChatChunk.ToolUse(new ToolCall("w", "write_file", "{\"path\":\"a.txt\",\"content\":\"changed\"}"))],
                [ChatChunk.Answer("changed a")]],
        });

        await All(withCheckpoints.SendAsync(connection, "go"));
        await AgentsEnded();
        Assert.Equal("changed", File.ReadAllText(Path.Combine(temp.Root, "a.txt")));
        checkpoints.Restore(0);

        Assert.Equal("hello\n", File.ReadAllText(Path.Combine(temp.Root, "a.txt")));
    }

    // The mode (Shift+Tab) lets a subagent's changes go without asking, like the main conversation's.
    [Fact]
    public async Task TheModeCountsForSubagents()
    {
        tools.Policy.Mode = PermissionMode.AllowReadWrite;
        tools.Confirm = (_, _) => throw new InvalidOperationException("asked");
        var connection = new RoutedConnection(new() {
            ["go"] = [[ChatChunk.ToolUse(Agent("c1", "make b"))], [ChatChunk.Answer("ok")]],
            ["make b"] = [[ChatChunk.ToolUse(new ToolCall("w", "write_file", "{\"path\":\"b.txt\",\"content\":\"b\"}"))],
                [ChatChunk.Answer("made b")]],
        });

        await All(session.SendAsync(connection, "go"));
        await AgentsEnded();

        Assert.Equal("b", File.ReadAllText(Path.Combine(temp.Root, "b.txt")));
    }

    [Fact]
    public async Task QuestionsComeOneAtATimeAndAYesForAllCountsForEveryone()
    {
        int open = 0, most = 0, asked = 0;
        tools.Confirm = async (change, _) => {
            ++asked;
            most = Math.Max(most, Interlocked.Increment(ref open));
            await Task.Delay(50);
            Interlocked.Decrement(ref open);
            return Approval.Always;
        };
        var connection = new RoutedConnection(new() {
            ["go"] = [[ChatChunk.ToolUse(Agent("c1", "one")), ChatChunk.ToolUse(Agent("c2", "two")), ChatChunk.ToolUse(Agent("c3", "three"))],
                [ChatChunk.Answer("ok")]],
            ["one"] = [[ChatChunk.ToolUse(new ToolCall("w", "write_file", "{\"path\":\"1.txt\",\"content\":\"1\"}"))], [ChatChunk.Answer("1")]],
            ["two"] = [[ChatChunk.ToolUse(new ToolCall("w", "write_file", "{\"path\":\"2.txt\",\"content\":\"2\"}"))], [ChatChunk.Answer("2")]],
            ["three"] = [[ChatChunk.ToolUse(new ToolCall("w", "write_file", "{\"path\":\"3.txt\",\"content\":\"3\"}"))], [ChatChunk.Answer("3")]],
        });

        await All(session.SendAsync(connection, "go"));
        await AgentsEnded();

        Assert.Equal(1, most);
        Assert.Equal(1, asked);
        Assert.All(["1.txt", "2.txt", "3.txt"], name => Assert.True(File.Exists(Path.Combine(temp.Root, name))));
    }

    [Fact]
    public async Task AnUnknownTypeIsAnError()
    {
        var connection = new RoutedConnection(new() { ["go"] = [[ChatChunk.ToolUse(Agent("c1", "x", "wizard"))], [ChatChunk.Answer("ok")]] });

        List<ChatChunk> chunks = await All(session.SendAsync(connection, "go"));

        ToolResult result = chunks.Single(c => c.Kind == ChunkKind.ToolResult).Result!;
        Assert.False(result.Ok);
        Assert.Contains("\"explore\" or \"general\"", result.Text);
        Assert.Empty(tools.Agents!.Runs.All);
    }

    [Fact]
    public async Task AFailingRequestIsTheAgentsNewsNotTheMainAnswers()
    {
        var connection = new FailingChild();
        await All(session.SendAsync(connection, "go"));
        await AgentsEnded();

        Assert.Equal("ok", session.Messages[^1].Content);
        Assert.Equal(AgentState.Failed, tools.Agents!.Runs.All.Single().State);
        Assert.Equal("[agent 1 failed] General agent: look around\nserver down", Assert.Single(news));
    }

    // The main conversation asks for an agent; the agent's request fails.
    private sealed class FailingChild : IConnection
    {
        public string DisplayType => "failing";

        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken cancel = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);

        public async IAsyncEnumerable<ChatChunk> ChatAsync(IReadOnlyList<ChatMessage> messages, IReadOnlyList<ToolSpec>? tools = null,
            [EnumeratorCancellation] CancellationToken cancel = default)
        {
            await Task.Yield();
            if (messages[0].Content.Contains("subagent"))
                throw new ConnectionException("server down");
            yield return messages.Any(m => m.Role == ChatRole.Assistant) ? ChatChunk.Answer("ok") : ChatChunk.ToolUse(Agent("c1", "x"));
        }
    }

    [Fact]
    public async Task WithoutAConnectionTheAgentToolCannotRun()
    {
        ToolResult result = await tools.RunAsync(Agent("c1", "x"));

        Assert.False(result.Ok);
        Assert.Contains("can't run here", result.Text);
    }

    [Theory]
    [InlineData("[agent 2 done] Explore agent: find it\nfound\n\n(1 tool use)", 2, AgentState.Done, "Agent find it #2 completed", "found\n\n(1 tool use)")]
    [InlineData("[agent 1 done] General agent: fix it (after the user wrote to it)\nfixed", 1, AgentState.Done, "Agent fix it #1 completed", "fixed")]
    [InlineData("[agent 3 stopped] General agent: x\nThe user stopped it", 3, AgentState.Stopped, "Agent x #3 stopped", "The user stopped it")]
    [InlineData("[agent 4 failed] Explore agent: y\nserver down", 4, AgentState.Failed, "Agent y #4 failed", "server down")]
    public void NewsIsOneRowWithTheRestUnderIt(string text, int id, AgentState state, string row, string body)
    {
        AgentNews news = AgentNews.Of(text)!;

        Assert.Equal(new AgentNews(id, state, row, body), news);
    }

    [Fact]
    public void OtherEventsAreNoAgentNews()
    {
        Assert.Null(AgentNews.Of("[job 1 ended] exit code 0"));
        Assert.Null(AgentNews.Of("[monitor 1] error"));
    }

    // Those that ended leave the list, but for the one on screen.
    [Fact]
    public void EndedRunsLeaveButTheOneShown()
    {
        var runs = new AgentRuns();
        AgentRun shown = runs.Start("A", "a", new CancellationTokenSource());
        AgentRun other = runs.Start("B", "b", new CancellationTokenSource());
        AgentRun working = runs.Start("C", "c", new CancellationTokenSource());
        shown.End(AgentState.Done);
        other.End(AgentState.Done);

        runs.RemoveEnded(shown);
        Assert.Equal([shown, working], runs.All);
        runs.RemoveEnded(null);
        Assert.Equal([working], runs.All);
    }

    [Fact]
    public void ResultIsTheLastAnswerWithTheStatsUnderIt()
    {
        ChatMessage[] messages = [
            new(ChatRole.User, "task"), new(ChatRole.Assistant, "looking", [ReadA]), new(ChatRole.Tool, "1  hello", ToolCallId: "r1"),
            new(ChatRole.Assistant, "  It says hello.\n"),
        ];

        ToolResult result = AgentTool.Result(messages, "1 tool use · 20 tokens · 3s");

        Assert.Equal("It says hello.\n\n(1 tool use · 20 tokens · 3s)", result.Text);
        Assert.Equal("1 tool use · 20 tokens · 3s", result.Summary);
        Assert.True(result.Ok);
    }

    [Fact]
    public void NoAnswerSaysSo() =>
        Assert.StartsWith("(the subagent gave no answer)", AgentTool.Result([new(ChatRole.User, "task")], "s").Text);

    [Fact]
    public void ExploreSubagentsAreToldTheyOnlyLook()
    {
        Assert.Contains("only look", AgentTool.SystemPrompt(AgentTool.Explore, "C:\\p"));
        Assert.Contains("edit_file", AgentTool.SystemPrompt(AgentTool.General, "C:\\p"));
    }

    private sealed class ManualTime : TimeProvider
    {
        public long Now { get; set; }
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => Now;
    }

    [Fact]
    public void ProgressSaysTheToolTheCountTheTokensAndTheTime()
    {
        var time = new ManualTime();
        var lines = new List<string>();
        var progress = new AgentProgress(lines.Add, time);

        progress.Report();
        progress.Tool("Read a.txt");
        time.Now = 12;
        progress.Tokens(1234);
        progress.Tokens(1240);
        progress.Tool("Search \"x\"");

        Assert.Equal([
            "Working · 0 tool uses · 0 tokens · 0s",
            "Read a.txt · 1 tool use · 0 tokens · 0s",
            "Read a.txt · 1 tool use · 1.2k tokens · 12s",
            "Search \"x\" · 2 tool uses · 1.2k tokens · 12s",
        ], lines);
    }
}
