using System.Text.Json.Nodes;
using HxTCode.Connections;
using HxTCode.Tools;

namespace HxTCode.Tests;

// Monitors: matching output lines of a job become events, gathered and spaced out.
public sealed class MonitorsTests : IDisposable
{
    private static readonly bool Windows = OperatingSystem.IsWindows();
    private readonly TempWorkspace temp = new();
    private readonly Jobs jobs = new();
    private readonly List<string> events = [];

    public void Dispose()
    {
        jobs.StopAll(TimeSpan.FromSeconds(5));
        temp.Dispose();
    }

    private Monitors Make(int windowMs = 50, int gapMs = 0) =>
        new((_, text) => {
            lock (events)
                events.Add(text);
        }, TimeSpan.FromMilliseconds(windowMs), TimeSpan.FromMilliseconds(gapMs));

    private List<string> Events
    {
        get {
            lock (events)
                return events.ToList();
        }
    }

    private static string Lines(params string[] lines) => Windows
        ? string.Join(" & ", lines.Select(l => "echo " + l))
        : string.Join("; ", lines.Select(l => "echo " + l));

    // Starts the job with the monitor already listening, as the monitor tool does.
    private (Job, OutputMonitor) Watch(Monitors monitors, string command, string? filter)
    {
        OutputMonitor? monitor = null;
        Job job = jobs.Start(command, temp.Root, j => monitor = monitors.Watch(j, filter));
        return (job, monitor!);
    }

    [Fact]
    public async Task MatchingLinesComeAsEventsThenTheEnd()
    {
        var (job, monitor) = Watch(Make(), Lines("starting", "error one", "fine", "error two"), "error");
        await job.Done;
        await TestCommands.Until(() => !monitor.Active && Events.Count > 0);

        // Under each event's first line (which monitor, which command).
        string all = string.Join("\n", Events.Select(e => string.Join("\n", e.Split('\n').Skip(1))));
        Assert.Contains("error one", all);
        Assert.Contains("error two", all);
        Assert.DoesNotContain("starting", all);
        Assert.DoesNotContain("fine", all);
        Assert.StartsWith($"[monitor {monitor.Id} on job {job.Id}, lines matching /error/", Events[0]);
        Assert.EndsWith($"Job {job.Id} ended with exit code 0; the monitor ended.", Events[^1]);
    }

    [Fact]
    public async Task LinesThatComeTogetherAreOneEvent()
    {
        var monitors = Make(windowMs: 300);
        var (job, monitor) = Watch(monitors, Lines("a", "b", "c") + (Windows ? " & ping -n 3 127.0.0.1 >nul" : "; sleep 2"), null);
        await TestCommands.Until(() => Events.Count > 0);

        string first = Events[0];
        Assert.Contains("\na", first);
        Assert.Contains("\nb", first);
        Assert.Contains("\nc", first);
        Assert.True(monitor.Active);
        Assert.Equal(1, monitors.Active);
    }

    [Fact]
    public async Task EventsAreSpacedOut()
    {
        var (job, monitor) = Watch(Make(windowMs: 50, gapMs: 30_000), TestCommands.Ticks(3), null);
        await job.Done;
        await TestCommands.Until(() => !monitor.Active);

        // The first tick at once; the others only with the end, long before the gap is over.
        Assert.Equal(2, Events.Count);
        Assert.Contains("tick 1", Events[0]);
        Assert.Contains("tick 3", Events[1]);
        Assert.Equal(2, monitor.Events);
    }

    [Fact]
    public async Task AnEventHasAtMostSoManyLines()
    {
        string many = Windows ? "for /l %i in (1,1,100) do @echo line %i" : "seq 1 100 | sed 's/^/line /'";
        var (job, monitor) = Watch(Make(windowMs: 2000), many, null);
        await job.Done;
        await TestCommands.Until(() => !monitor.Active);

        string all = Events[0];
        Assert.Contains("line 40", all);
        Assert.DoesNotContain("line 41", all);
        Assert.Contains("(60 more lines; command_output", all);
    }

    [Fact]
    public async Task AStoppedMonitorSaysNothingMoreAndTheJobGoesOn()
    {
        var monitors = Make();
        var (job, monitor) = Watch(monitors, TestCommands.Ticks(5), null);
        await TestCommands.Until(() => Events.Count > 0);

        monitor.Stop();
        int count = Events.Count;
        await Task.Delay(1500);

        Assert.False(monitor.Active);
        Assert.Equal(0, monitors.Active);
        Assert.True(job.Running);
        Assert.Equal(count, Events.Count);
    }

    [Fact]
    public async Task WatchingAJobThatEndedEndsAtOnce()
    {
        Job job = jobs.Start("echo hi", temp.Root);
        await job.Done;

        OutputMonitor monitor = Make().Watch(job, null);

        Assert.False(monitor.Active);
        Assert.Contains("ended with exit code 0", Assert.Single(Events));
    }

    [Fact]
    public void ABadFilterIsRefused() =>
        Assert.ThrowsAny<ArgumentException>(() => Make().Watch(jobs.Start("echo hi", temp.Root), "("));
}

// The monitor tools through the toolbox.
public sealed class MonitorToolsTests : IDisposable
{
    private static readonly bool Windows = OperatingSystem.IsWindows();
    private readonly TempWorkspace temp = new();
    private readonly Jobs jobs = new();
    private readonly Monitors monitors;
    private readonly ToolBox tools;
    private readonly List<string> events = [];
    private int asked;

    public MonitorToolsTests()
    {
        monitors = new Monitors((_, text) => {
            lock (events)
                events.Add(text);
        }, TimeSpan.FromMilliseconds(50), TimeSpan.Zero);
        tools = ToolBox.Coding(temp.Workspace, jobs: jobs, monitors: monitors);
        tools.ConfirmCommand = (_, _) => {
            ++asked;
            return Task.FromResult(Approval.Once);
        };
    }

    public void Dispose()
    {
        jobs.StopAll(TimeSpan.FromSeconds(5));
        temp.Dispose();
    }

    private Task<ToolResult> Run(string name, JsonObject arguments) =>
        tools.RunAsync(new ToolCall("c1", name, arguments.ToJsonString()));

    private string All
    {
        get {
            lock (events)
                return string.Join("\n", events);
        }
    }

    [Fact]
    public void TheyComeWithMonitors()
    {
        Assert.Contains("monitor", tools.Specs.Select(s => s.Name));
        Assert.Contains("stop_monitor", tools.Specs.Select(s => s.Name));
        Assert.DoesNotContain("monitor", ToolBox.Coding(temp.Workspace, jobs: jobs).Specs.Select(s => s.Name));
    }

    [Fact]
    public async Task AllowAllStartsTheCommandWithoutAsking()
    {
        tools.Policy.Mode = PermissionMode.AllowAll;

        ToolResult result = await Run("monitor", new() { ["command"] = "echo first" });

        Assert.True(result.Ok, result.Text);
        Assert.Equal(0, asked);
    }

    [Fact]
    public async Task ACommandIsAskedAboutStartedAndWatchedFromItsFirstLine()
    {
        ToolResult result = await Run("monitor", new() { ["command"] = "echo first", ["filter"] = "first" });

        Assert.True(result.Ok, result.Text);
        Assert.Equal(1, asked);
        Assert.Contains("Started job 1", result.Text);
        Assert.Contains("Monitor 1 watches job 1 for lines matching /first/", result.Text);
        await TestCommands.Until(() => All.Contains("monitor ended"));
        Assert.Contains("\nfirst", All);
    }

    [Fact]
    public async Task ARunningJobIsWatchedFromNowOn()
    {
        Job job = jobs.Start(TestCommands.Ticks(30), temp.Root);
        await TestCommands.Until(() => job.Read().Text.Contains("tick 1"));

        ToolResult result = await Run("monitor", new() { ["job_id"] = job.Id });
        await TestCommands.Until(() => All.Contains("tick"));

        Assert.True(result.Ok);
        Assert.Equal(0, asked);
        Assert.DoesNotContain(All.Split('\n'), line => line.Trim() == "tick 1");
        Assert.Equal("Monitor job 1", tools.Title(new ToolCall("c1", "monitor", "{\"job_id\":1}")));
    }

    [Fact]
    public async Task StopMonitorStopsIt()
    {
        Job job = jobs.Start(TestCommands.Slow, temp.Root);
        await Run("monitor", new() { ["job_id"] = job.Id });

        ToolResult result = await Run("stop_monitor", new() { ["id"] = 1 });
        ToolResult again = await Run("stop_monitor", new() { ["id"] = 1 });

        Assert.Equal("Stopped monitor 1.", result.Text);
        Assert.Equal("Monitor 1 already ended.", again.Text);
        Assert.True(job.Running);
    }

    [Theory]
    [InlineData("{\"job_id\":9}", "There is no job 9")]
    [InlineData("{}", "Give job_id")]
    [InlineData("{\"job_id\":1,\"command\":\"x\"}", "not both")]
    [InlineData("{\"command\":\"x\",\"filter\":\"(\"}", "not a valid regex")]
    public async Task MistakesAreExplained(string arguments, string message)
    {
        ToolResult result = await tools.RunAsync(new ToolCall("c1", "monitor", arguments));

        Assert.False(result.Ok);
        Assert.Contains(message, result.Text);
        Assert.Equal(0, asked);
    }

    [Fact]
    public async Task AJobThatEndedCantBeWatched()
    {
        Job job = jobs.Start("echo hi", temp.Root);
        await job.Done;

        ToolResult result = await Run("monitor", new() { ["job_id"] = job.Id });

        Assert.False(result.Ok);
        Assert.Contains("already ended", result.Text);
    }
}

// Events in a conversation: they join a running turn at its next step, or make a turn of their own.
public sealed class ChatSessionEventTests
{
    // A tool that, when run, has an event come in (as a monitor would while the model works).
    private sealed class NotifyingTool(Func<ChatSession> session) : ITool
    {
        public ToolSpec Spec { get; } = new("wait", "Waits.", ToolBox.Schema([]));
        public string Title(JsonObject arguments) => "Wait";

        public ToolResult Run(JsonObject arguments, CancellationToken cancel)
        {
            session().Notify("[monitor 1 on job 1] error here");
            return new ToolResult("waited", "waited", true);
        }
    }

    [Fact]
    public async Task AnEventJoinsTheTurnAtItsNextStep()
    {
        ChatSession? session = null;
        session = new ChatSession(new ToolBox([new NotifyingTool(() => session!)]));
        var added = new List<SessionEntry>();
        session.Added += added.Add;
        var connection = new FakeConnection {
            Script = [[ChatChunk.ToolUse(new ToolCall("c1", "wait", "{}"))], [ChatChunk.Answer("I see the error.")]],
        };
        var shown = new List<ChatChunk>();

        await foreach (ChatChunk chunk in session.SendAsync(connection, "wait for it"))
            shown.Add(chunk);

        Assert.Equal([ChatRole.User, ChatRole.Assistant, ChatRole.Tool, ChatRole.User], connection.Calls[1].Select(m => m.Role));
        Assert.Equal("[monitor 1 on job 1] error here", connection.Calls[1][^1].Content);
        Assert.Contains(shown, c => c.Kind == ChunkKind.Event && c.Text.Contains("error here"));
        Assert.Equal([false, false, false, true, false], added.Select(e => e.Event));
        Assert.False(session.HasEvents);
    }

    [Fact]
    public async Task EventsAloneMakeATurn()
    {
        var session = new ChatSession();
        session.Load([new(ChatRole.User, "start the server"), new(ChatRole.Assistant, "Started.")]);
        session.Notify("[monitor 1] one");
        session.Notify("[monitor 1] two");
        var added = new List<SessionEntry>();
        session.Added += added.Add;
        var connection = new FakeConnection("On it.");

        var shown = new List<ChatChunk>();
        await foreach (ChatChunk chunk in session.SendEventsAsync(connection))
            shown.Add(chunk);

        // Two user messages in a row go as one.
        Assert.Equal("[monitor 1] one\n\n[monitor 1] two", connection.Calls[0][^1].Content);
        Assert.Equal(2, shown.Count(c => c.Kind == ChunkKind.Event));
        Assert.Equal([true, true, false], added.Select(e => e.Event));
        Assert.Equal("On it.", session.Messages[^1].Content);
    }

    [Fact]
    public async Task WithNoEventsNothingHappens()
    {
        var session = new ChatSession();
        var connection = new FakeConnection("x");

        await foreach (ChatChunk _ in session.SendEventsAsync(connection)) { }

        Assert.Empty(connection.Calls);
        Assert.Empty(session.Messages);
    }

    [Fact]
    public async Task StoppedBeforeTheAnswerTheEventsStay()
    {
        var session = new ChatSession();
        session.Notify("[monitor 1] boom");
        using var cancel = new CancellationTokenSource();
        var connection = new FakeConnection { HangAfter = true, Script = [[]] };

        var task = Task.Run(async () => {
            await foreach (ChatChunk _ in session.SendEventsAsync(connection, cancel.Token)) { }
        });
        await TestCommands.Until(() => connection.Calls.Count > 0);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);

        // The event stays, and the answer to it says it was stopped.
        Assert.Equal(["[monitor 1] boom", ChatSession.StoppedBeforeAnswering], session.Messages.Select(m => m.Content));
    }

    [Fact]
    public async Task OnlyTheLastEventsWait()
    {
        var session = new ChatSession();
        for (int i = 0; i < ChatSession.MaxWaitingEvents + 5; ++i)
            session.Notify("event " + i);

        var shown = new List<ChatChunk>();
        await foreach (ChatChunk chunk in session.SendEventsAsync(new FakeConnection("ok")))
            shown.Add(chunk);

        var events = shown.Where(c => c.Kind == ChunkKind.Event).Select(c => c.Text).ToList();
        Assert.Equal(ChatSession.MaxWaitingEvents, events.Count);
        Assert.Equal("event 5", events[0]);
    }

    // A subagent's answer is never one of those that go.
    [Fact]
    public async Task KeptEventsNeverGo()
    {
        var session = new ChatSession();
        session.Notify("[agent 1 done] the answer", keep: true);
        for (int i = 0; i < ChatSession.MaxWaitingEvents + 5; ++i)
            session.Notify("event " + i);

        var shown = new List<ChatChunk>();
        await foreach (ChatChunk chunk in session.SendEventsAsync(new FakeConnection("ok")))
            shown.Add(chunk);

        var events = shown.Where(c => c.Kind == ChunkKind.Event).Select(c => c.Text).ToList();
        Assert.Equal(ChatSession.MaxWaitingEvents + 1, events.Count);
        Assert.Equal("[agent 1 done] the answer", events[0]);
        Assert.Equal("event 5", events[1]);
    }
}

public sealed class EventSavingTests : IDisposable
{
    private readonly TempWorkspace temp = new();

    public void Dispose() => temp.Dispose();

    [Fact]
    public void AnEventIsSavedAsOneAndIsNoPlaceToGoBackTo()
    {
        var store = new SessionStore(temp.Root, temp.Root);
        store.Append("s", new SessionEntry(new ChatMessage(ChatRole.User, "hi")));
        store.Append("s", new SessionEntry(new ChatMessage(ChatRole.User, "[monitor 1] x"), Event: true));

        IReadOnlyList<SessionEntry> loaded = store.Load("s");

        Assert.Equal([false, true], loaded.Select(e => e.Event));
        Assert.Equal(["hi"], RewindPoint.From(loaded).Select(p => p.Text));
        Assert.Equal("hi", store.List()[0].Title);
    }
}
