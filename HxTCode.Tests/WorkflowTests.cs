using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using HxTCode.Connections;
using HxTCode.Tools;

namespace HxTCode.Tests;

// The script alone, with agents that answer at once (or when told).
public sealed class WorkflowScriptTests
{
    private readonly ConcurrentQueue<WorkflowScript.Ask> asked = [];
    private readonly ConcurrentQueue<string> phases = [];
    private readonly ConcurrentQueue<string> logs = [];

    private Task<string> Run(string source, string? args = null, Func<WorkflowScript.Ask, Task<string>>? answer = null,
        CancellationToken cancel = default) =>
        WorkflowScript.RunAsync(source, args, (ask, _) => {
            asked.Enqueue(ask);
            return answer?.Invoke(ask) ?? Task.FromResult($"<{ask.Prompt}>");
        }, phases.Enqueue, logs.Enqueue, cancel).WaitAsync(TimeSpan.FromSeconds(10));

    [Fact]
    public async Task ParallelAgentsAllStartBeforeAnyAnswers()
    {
        var go = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<string> running = Run("""
            export const meta = { name: 'two', description: 'both' }
            const [a, b] = await parallel([
              () => agent('find a', { label: 'a', type: 'explore', phase: 'Look' }),
              () => agent('find b'),
            ])
            return { a, b, name: meta.name }
            """, answer: ask => ask.Prompt == "find a" ? go.Task : Task.FromResult("B"));

        await TestCommands.Until(() => asked.Count == 2);
        go.SetResult("A");

        Assert.Equal("{\n  \"a\": \"A\",\n  \"b\": \"B\",\n  \"name\": \"two\"\n}", await running);
        Assert.Contains(asked, a => a is { Label: "a", Kind: "explore" });
        // No label: the prompt's start; no type: general.
        Assert.Contains(asked, a => a is { Label: "find b", Kind: "general" });
        Assert.Equal(["Look"], phases);
    }

    [Fact]
    public async Task APipelinePassesEachAnswerOn()
    {
        string result = await Run("""
            const out = await pipeline(args.files, f => agent('review ' + f), r => agent('fix ' + r))
            log('reviewed ' + out.length)
            return out.join(' | ')
            """, args: "{\"files\":[\"x.cs\",\"y.cs\"]}");

        Assert.Equal("<fix <review x.cs>> | <fix <review y.cs>>", result);
        Assert.Equal(["reviewed 2"], logs);
    }

    [Fact]
    public async Task AFailedAgentRejectsAndTheScriptCanGoOn()
    {
        string result = await Run("""
            try { await agent('break') } catch (e) { return 'caught: ' + e }
            """, answer: _ => Task.FromException<string>(new InvalidOperationException("no model")));

        Assert.Equal("caught: no model", result);
    }

    [Theory]
    [InlineData("throw new Error('bad input')", "bad input")]
    [InlineData("\nconst x = ;", "line 2")]
    [InlineData("await new Promise(() => {})", "never comes")]
    [InlineData("return nothing.here", "nothing is not defined")]
    public async Task AScriptThatFailsSaysWhy(string source, string why)
    {
        var e = await Assert.ThrowsAsync<WorkflowScript.ScriptException>(() => Run(source));
        Assert.Contains(why, e.Message);
    }

    [Fact]
    public async Task ArgsThatArentJsonStayText()
    {
        Assert.Equal("hello world", await Run("return args", args: "hello world"));
        Assert.Equal("(the script returned nothing)", await Run("agent('x')"));
    }

    [Fact]
    public async Task StoppingItStopsTheScript()
    {
        using var stop = new CancellationTokenSource();
        Task<string> running = Run("await agent('forever')", answer: _ => new TaskCompletionSource<string>().Task, cancel: stop.Token);
        await TestCommands.Until(() => asked.Count == 1);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
    }

    [Fact]
    public void TheNameComesFromTheMeta()
    {
        Assert.Equal("review", WorkflowScript.Name("export const meta = {\n  name: 'review',\n}"));
        Assert.Null(WorkflowScript.Name("return 1"));
    }
}

// The tool in a conversation: its agents are real subagents, its result comes as news.
public sealed class WorkflowToolTests : IDisposable
{
    private readonly TempWorkspace temp = new TempWorkspace().With("a.txt", "hello\n");
    private readonly ToolBox tools;
    private readonly ChatSession session;
    private readonly ConcurrentQueue<string> news = [];

    public WorkflowToolTests()
    {
        tools = ToolBox.WithAgents(temp.Workspace);
        session = new ChatSession(tools, "main");
        tools.Agents!.Ended += (_, text) => news.Enqueue(text);
    }

    public void Dispose()
    {
        tools.Agents!.Runs.DropAll();
        temp.Dispose();
    }

    private static ToolCall Workflow(JsonObject arguments) => new("w1", "workflow", arguments.ToJsonString());

    private static async Task Drain(IAsyncEnumerable<ChatChunk> chunks)
    {
        await foreach (ChatChunk _ in chunks) {
        }
    }

    private Task Ended() => TestCommands.Until(() => !news.IsEmpty);

    [Fact]
    public async Task ItsAgentsAreSubagentsAndItsResultComesAsNews()
    {
        const string script = """
            export const meta = { name: 'look' }
            const found = await parallel([
              () => agent('look at a', { label: 'a', type: 'explore' }),
              () => agent('look at b', { label: 'b' }),
            ])
            return found.join(' + ')
            """;
        var connection = new RoutedConnection(new() {
            ["go"] = [[ChatChunk.ToolUse(Workflow(new() { ["script"] = script }))], [ChatChunk.Answer("waiting")]],
            ["look at a"] = [[ChatChunk.ToolUse(new ToolCall("r1", "read_file", "{\"path\":\"a.txt\"}"))], [ChatChunk.Answer("a says hello")]],
            ["look at b"] = [[ChatChunk.Answer("no b")]],
        });

        await Drain(session.SendAsync(connection, "go"));
        await Ended();

        Assert.StartsWith("[agent 1 done] Workflow: look\na says hello + no b\n\n(2 agents · ", Assert.Single(news));
        IReadOnlyList<AgentRun> runs = tools.Agents!.Runs.All;
        Assert.Equal(["Workflow: look", "Explore agent: a", "General agent: b"], runs.Select(r => r.Title).Order(Comparer<string>.Create((x, y) =>
            x.StartsWith("Workflow") ? -1 : y.StartsWith("Workflow") ? 1 : string.CompareOrdinal(x, y))));
        Assert.All(runs, r => Assert.Equal(AgentState.Done, r.State));
        // The explore agent only looks; the workflow's agents can't start agents or workflows.
        IReadOnlyList<ToolSpec> looked = connection.Calls.First(c => c.Conversation == "look at a").Tools!;
        Assert.DoesNotContain(looked, t => t.Name is "edit_file" or "agent" or "workflow");
        Assert.Contains(connection.Of("look at a").Last(), m => m.Content.Contains("1  hello"));
    }

    [Fact]
    public async Task ASavedWorkflowRunsByNameWithItsArgs()
    {
        Directory.CreateDirectory(WorkflowTool.Folder(temp.Root));
        File.WriteAllText(Path.Combine(WorkflowTool.Folder(temp.Root), "greet.js"), "return await agent('say hi to ' + args)");
        var connection = new RoutedConnection(new() {
            ["go"] = [[ChatChunk.ToolUse(Workflow(new() { ["name"] = "greet", ["args"] = "Bob" }))], [ChatChunk.Answer("ok")]],
            ["say hi to Bob"] = [[ChatChunk.Answer("hi Bob")]],
        });

        await Drain(session.SendAsync(connection, "go"));
        await Ended();

        Assert.StartsWith("[agent 1 done] Workflow: greet\nhi Bob\n", Assert.Single(news));
    }

    [Fact]
    public async Task AnUnknownNameSaysWhichAreSaved()
    {
        Directory.CreateDirectory(WorkflowTool.Folder(temp.Root));
        File.WriteAllText(Path.Combine(WorkflowTool.Folder(temp.Root), "greet.js"), "return 1");
        var connection = new RoutedConnection(new() {
            ["go"] = [[ChatChunk.ToolUse(Workflow(new() { ["name"] = "nope" }))], [ChatChunk.Answer("ok")]],
        });

        await Drain(session.SendAsync(connection, "go"));

        Assert.Contains(connection.Of("go").Last(), m => m.Content.Contains("No workflow \"nope\". Saved: greet"));
        Assert.Empty(tools.Agents!.Runs.All);
    }

    [Fact]
    public async Task AScriptErrorEndsItAsFailed()
    {
        var connection = new RoutedConnection(new() {
            ["go"] = [[ChatChunk.ToolUse(Workflow(new() { ["script"] = "throw new Error('oops')" }))], [ChatChunk.Answer("ok")]],
        });

        await Drain(session.SendAsync(connection, "go"));
        await Ended();

        Assert.Equal("[agent 1 failed] Workflow: script\noops", Assert.Single(news));
        Assert.Equal(AgentState.Failed, tools.Agents!.Runs.All.Single().State);
    }

    [Fact]
    public async Task StoppingTheWorkflowStopsItsAgents()
    {
        var connection = new RoutedConnection(new() {
            ["go"] = [[ChatChunk.ToolUse(Workflow(new() { ["script"] = "await agent('wait', { label: 'w' })" }))], [ChatChunk.Answer("ok")]],
            ["wait"] = [[]],
        }) { Hang = ["wait"] };

        await Drain(session.SendAsync(connection, "go"));
        await TestCommands.Until(() => tools.Agents!.Runs.All.Count == 2);
        tools.Agents!.Runs.All.Single(r => r.Title.StartsWith("Workflow")).Stop();
        await Ended();

        Assert.StartsWith("[agent 1 stopped] Workflow: script\n", Assert.Single(news));
        Assert.Contains("wait", connection.Stopped);
        Assert.Equal(AgentState.Stopped, tools.Agents.Runs.All.Single(r => r.Title == "General agent: w").State);
    }

    [Fact]
    public async Task NoMoreThanFourAgentsWorkAtOnce()
    {
        int working = 0, most = 0;
        var go = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Dictionary<string, ChatChunk[][]> scripts = new() {
            ["go"] = [[ChatChunk.ToolUse(Workflow(new() { ["script"] = "return (await parallel([1,2,3,4,5,6].map(i => () => agent('n' + i)))).length" }))],
                [ChatChunk.Answer("ok")]],
        };
        for (int i = 1; i <= 6; ++i)
            scripts["n" + i] = [[ChatChunk.Answer("done")]];
        var connection = new RoutedConnection(scripts) {
            Before = async (conversation, cancel) => {
                if (conversation == "go")
                    return;
                int now = Interlocked.Increment(ref working);
                InterlockedMax(ref most, now);
                await go.Task.WaitAsync(cancel);
                Interlocked.Decrement(ref working);
            },
        };

        await Drain(session.SendAsync(connection, "go"));
        await TestCommands.Until(() => Volatile.Read(ref working) == WorkflowTool.MaxAtOnce);
        await Task.Delay(100);
        go.SetResult();
        await Ended();

        Assert.Equal(WorkflowTool.MaxAtOnce, most);
        Assert.StartsWith("[agent 1 done] Workflow: script\n6\n", Assert.Single(news));
    }

    private static void InterlockedMax(ref int target, int value)
    {
        for (int seen = Volatile.Read(ref target); value > seen; seen = Volatile.Read(ref target))
            if (Interlocked.CompareExchange(ref target, value, seen) == seen)
                return;
    }
}
