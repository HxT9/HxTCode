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

    public AgentToolTests()
    {
        tools = ToolBox.WithAgents(temp.Workspace);
        session = new ChatSession(tools, "main");
    }

    public void Dispose() => temp.Dispose();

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

    [Fact]
    public async Task TheSubagentLoopsUntilItAnswersAndOnlyTheAnswerComesBack()
    {
        var connection = new RoutedConnection(new() {
            ["go"] = [[ChatChunk.ToolUse(Agent("c1", "find hello", "explore"))], [ChatChunk.Answer("all done")]],
            ["find hello"] = [[ChatChunk.ToolUse(ReadA)], [ChatChunk.Answer("a.txt line 1 says hello")]],
        });

        List<ChatChunk> chunks = await All(session.SendAsync(connection, "go"));

        Assert.Equal("Explore agent: look around", chunks.First(c => c.Kind == ChunkKind.ToolCall).Text);
        ToolResult result = chunks.Single(c => c.Kind == ChunkKind.ToolResult).Result!;
        Assert.True(result.Ok);
        Assert.StartsWith("a.txt line 1 says hello\n\n(1 tool use · ", result.Text);
        // The subagent's own steps never reach the main conversation.
        IReadOnlyList<ChatMessage> second = connection.Of("go").Last();
        Assert.Equal(result.Text, second[^1].Content);
        Assert.DoesNotContain(second, m => m.Content.Contains("1  hello"));
        Assert.Equal([ChatRole.User, ChatRole.Assistant, ChatRole.Tool, ChatRole.Assistant], session.Messages.Select(m => m.Role));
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
    public async Task SeveralAgentsOfOneAnswerRunAtTheSameTime()
    {
        // Each subagent waits for the other to have started: one after the other would never end.
        var started = new ConcurrentDictionary<string, TaskCompletionSource>();
        TaskCompletionSource Started(string name) => started.GetOrAdd(name, _ => new(TaskCreationOptions.RunContinuationsAsynchronously));
        var connection = new RoutedConnection(new() {
            ["go"] = [[ChatChunk.ToolUse(Agent("c1", "one")), ChatChunk.ToolUse(ReadA), ChatChunk.ToolUse(Agent("c2", "two"))],
                [ChatChunk.Answer("both done")]],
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

        List<ChatChunk> chunks = await All(session.SendAsync(connection, "go"));

        Assert.Equal(["c1", "c2", "r1"], chunks.Where(c => c.Kind == ChunkKind.ToolResult).Select(c => c.Call!.Id).Order());
        Assert.Contains(chunks, c => c.Kind == ChunkKind.ToolStatus && c.Call!.Id == "c1");
        var answers = session.Messages.Where(m => m.Role == ChatRole.Tool).ToDictionary(m => m.ToolCallId!, m => m.Content);
        Assert.StartsWith("first", answers["c1"]);
        Assert.StartsWith("second", answers["c2"]);
        Assert.Equal("1  hello\n", answers["r1"]);
        Assert.Equal("both done", session.Messages[^1].Content);
    }

    [Fact]
    public async Task StoppingStopsTheMainAnswerAndEverySubagent()
    {
        using var cancel = new CancellationTokenSource();
        RoutedConnection? connection = null;
        connection = new RoutedConnection(new() {
            ["go"] = [[ChatChunk.ToolUse(Agent("c1", "one")), ChatChunk.ToolUse(Agent("c2", "two"))]],
            ["one"] = [[ChatChunk.Answer("thinking...")]],
            ["two"] = [[ChatChunk.Answer("thinking...")]],
        }) {
            Hang = ["one", "two"],
            // Esc once both subagents are waiting for the model.
            Before = (_, _) => {
                if (connection!.Calls.Count(c => c.Conversation is "one" or "two") == 2)
                    cancel.Cancel();
                return Task.CompletedTask;
            },
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => All(session.SendAsync(connection, "go", cancel.Token)));

        // Both requests end once stopped.
        for (int i = 0; i < 100 && connection.Stopped.Count < 2; ++i)
            await Task.Delay(20);
        Assert.Equal(["one", "two"], connection.Stopped.Order());
        Assert.Equal([ChatRole.User, ChatRole.Assistant, ChatRole.Tool, ChatRole.Tool], session.Messages.Select(m => m.Role));
        Assert.All(session.Messages.Skip(2), m => Assert.Contains("stopped by the user", m.Content));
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

        Assert.Equal([null, "Make b"], askers.OrderBy(a => a ?? ""));
        Assert.Equal("b", File.ReadAllText(Path.Combine(temp.Root, "b.txt")));
        Assert.Equal("c", File.ReadAllText(Path.Combine(temp.Root, "c.txt")));
    }

    // A subagent's changes are saved in the main conversation's checkpoints, so Esc can take them back.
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
    }

    [Fact]
    public async Task AFailingRequestIsTheAgentsErrorNotTheMainAnswers()
    {
        var connection = new FailingChild();
        List<ChatChunk> chunks = await All(session.SendAsync(connection, "go"));

        ToolResult result = chunks.Single(c => c.Kind == ChunkKind.ToolResult).Result!;
        Assert.False(result.Ok);
        Assert.Contains("server down", result.Text);
        Assert.Equal("ok", session.Messages[^1].Content);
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
            yield return messages[^1].Role == ChatRole.Tool ? ChatChunk.Answer("ok") : ChatChunk.ToolUse(Agent("c1", "x"));
        }
    }

    [Fact]
    public async Task WithoutAConnectionTheAgentToolCannotRun()
    {
        ToolResult result = await tools.RunAsync(Agent("c1", "x"));

        Assert.False(result.Ok);
        Assert.Contains("can't run here", result.Text);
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
