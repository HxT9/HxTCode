using HxTCode.Agent;
using HxTCode.Connections;
using HxTCode.Mcp;
using HxTCode.Tools;

namespace HxTCode.Tests;

// The conversation without a screen: what it does comes out as events, in order.
public sealed class AgentSessionTests : IDisposable
{
    private readonly TempWorkspace temp = new();
    private readonly Jobs jobs = new();
    private readonly McpManager mcp = new([]);
    private readonly List<SessionEvent> events = [];
    private IConnection model = new FakeConnection("Hi", " there");
    private readonly AgentSession agent;

    public AgentSessionTests()
    {
        var store = new SessionStore(Path.Combine(temp.Root, ".home"), temp.Root);
        agent = new AgentSession(temp.Workspace, store, jobs, mcp, Path.Combine(temp.Root, "mcp.json"),
            () => new DuckDuckGoSearch(), () => model);
        agent.Listen(e => {
            lock (events)
                events.Add(e);
        });
    }

    public void Dispose()
    {
        agent.Dispose();
        jobs.StopAll(TimeSpan.FromSeconds(5));
        mcp.Dispose();
        temp.Dispose();
    }

    private List<SessionEvent> Events()
    {
        lock (events)
            return events.ToList();
    }

    private async Task<T> Next<T>(Func<T, bool>? fits = null) where T : SessionEvent
    {
        T? found = null;
        await TestCommands.Until(() => (found = Events().OfType<T>().FirstOrDefault(e => fits?.Invoke(e) ?? true)) != null);
        return found!;
    }

    private Task Idle() => Next<Working>(w => w.Label == null);

    // No UI tells it the context size (a server's session): it asks the endpoint itself, so a full
    // context is compacted before the next prompt.
    [Fact]
    public async Task AutoCompactWorksWithoutAUiThatKnowsTheContextSize()
    {
        var fake = new FakeConnection {
            Size = 1000,
            Script = [
                [ChatChunk.Answer("a long answer"), ChatChunk.Usage(new ChatStats(900, 0, 100))],
                [ChatChunk.Answer("the summary")],
                [ChatChunk.Answer("next answer")],
            ],
        };
        model = fake;
        agent.Send("first");
        await Idle();
        await TestCommands.Until(() => agent.ContextSize == 1000);

        agent.Send("second");

        await Next<Compacted>();
        // The summary showed while it was written.
        Assert.Contains(Events().OfType<SummaryWriting>(), w => w.Piece == "the summary");
        await TestCommands.Until(() => fake.Calls.Count == 3);
        Assert.StartsWith(Compaction.Header, fake.Calls[2][^1].Content);
    }

    // A long run of tool steps fills the context in the middle of one answer: it's compacted between
    // two steps (the last request with the ask after it, so the cache is used), and the answer goes on
    // from the summary.
    [Fact]
    public async Task AFullContextIsCompactedBetweenToolSteps()
    {
        File.WriteAllText(Path.Combine(temp.Root, "a.txt"), "hello");
        var read = new ToolCall("r1", "read_file", "{\"path\":\"a.txt\"}");
        var fake = new FakeConnection {
            Script = [
                [ChatChunk.ToolUse(read), ChatChunk.Usage(new ChatStats(900, 0, 100))],
                [ChatChunk.Answer("the summary")],
                [ChatChunk.Answer("done")],
            ],
        };
        model = fake;
        agent.ContextSize = 1000;

        agent.Send("read it");
        await Next<AnswerEnded>(e => Events().OfType<AnswerEnded>().Count() == 2);
        await Idle();

        Assert.Equal(3, fake.Calls.Count);
        // The summary's request: the first one, the tool's result, then the ask.
        Assert.Equal(fake.Calls[0].Select(m => m.Content), fake.Calls[1].Take(fake.Calls[0].Count).Select(m => m.Content));
        Assert.Contains(fake.Calls[1], m => m.Role == ChatRole.Tool && m.Content.Contains("hello"));
        Assert.Contains("Do not call any tools", fake.Calls[1][^1].Content);
        // It goes on from the summary alone.
        Assert.StartsWith(Compaction.Header, fake.Calls[2][^1].Content);
        Assert.DoesNotContain(fake.Calls[2], m => m.Role == ChatRole.Tool);

        List<SessionEvent> all = Events();
        Assert.Contains(all.OfType<SummaryWriting>(), w => w.Piece == "the summary");
        int compacted = all.IndexOf(Assert.Single(all.OfType<Compacted>()));
        Assert.True(compacted < all.FindIndex(e => e is AnswerChunk { Chunk.Text: "done" }));
        Assert.All(all.OfType<AnswerEnded>(), e => Assert.False(e.Stopped));
        Assert.Single(all.OfType<WorkEnded>());
    }

    [Fact]
    public async Task APromptIsAnsweredInEvents()
    {
        agent.Send("hello");
        await Idle();

        List<SessionEvent> all = Events();
        Assert.Equal(Enumerable.Range(1, all.Count).Select(i => (long)i), all.Select(e => e.Seq));
        Assert.Equal("hello", Assert.Single(all.OfType<PromptSent>()).Text);
        Assert.True(Assert.Single(all.OfType<AnswerStarted>()).Prompt);
        Assert.Equal("Hi there", string.Concat(all.OfType<AnswerChunk>().Where(c => c.Chunk.Kind == ChunkKind.Text).Select(c => c.Chunk.Text)));
        Assert.Equal(TurnEnd.Answered, Assert.Single(all.OfType<WorkEnded>()).End);
        AnswerEnded ended = Assert.Single(all.OfType<AnswerEnded>());
        Assert.False(ended.Stopped);
        Assert.Null(ended.Error);
        Assert.True(all.IndexOf(all.OfType<AnswerChunk>().Last()) < all.IndexOf(ended));
        Assert.False(agent.Busy);
    }

    [Fact]
    public async Task EveryListenerHearsTheSame()
    {
        var other = new List<long>();
        agent.Listen(e => {
            lock (other)
                other.Add(e.Seq);
        });

        agent.Send("hello");
        await Idle();

        lock (other)
            Assert.Equal(Events().Select(e => e.Seq), other);
    }

    [Fact]
    public async Task AMessageWhileBusyIsQueuedAndGoesBackWhenStopped()
    {
        model = new FakeConnection("thinking hard") { HangAfter = true };
        agent.Send("first");
        await Next<AnswerChunk>();

        agent.Send("second");
        await Next<MessageQueued>(q => q.Text == "second");
        agent.Stop();

        QueueCleared cleared = await Next<QueueCleared>();
        Assert.Equal("second", cleared.Returned);
        Assert.True((await Next<AnswerEnded>()).Stopped);
    }

    [Fact]
    public async Task AQuestionWaitsForTheFirstAnswer()
    {
        var call = new ToolCall("c1", "run_command", "{\"command\":\"echo asked\"}");
        model = new FakeConnection { Script = [[ChatChunk.ToolUse(call)], [ChatChunk.Answer("done")]] };

        agent.Send("run it");
        QuestionAsked question = await Next<QuestionAsked>();
        Assert.Equal("Run this command?", question.Title);
        Assert.Contains(question.Details!.Lines, l => l.Text == "$ echo asked" && l.Tone == Tone.Command);
        agent.Answer(question.Id, 0);
        // Another UI's late answer counts for nothing.
        agent.Answer(question.Id, 2);
        await Idle();

        Assert.Single(Events().OfType<QuestionClosed>(), c => c.Id == question.Id);
        AnswerChunk result = Assert.Single(Events().OfType<AnswerChunk>(), c => c.Chunk.Kind == ChunkKind.ToolResult);
        Assert.True(result.Chunk.Result!.Ok);
        Assert.Contains("asked", result.Chunk.Text);
    }

    [Fact]
    public async Task StoppingTakesTheQuestionAway()
    {
        var call = new ToolCall("c1", "run_command", "{\"command\":\"echo asked\"}");
        model = new FakeConnection { Script = [[ChatChunk.ToolUse(call)]] };

        agent.Send("run it");
        QuestionAsked question = await Next<QuestionAsked>();
        agent.Stop();

        await Next<QuestionClosed>(c => c.Id == question.Id);
        Assert.True((await Next<AnswerEnded>()).Stopped);
    }

    [Fact]
    public async Task AShellCommandShowsItsOutputAndIsSaved()
    {
        agent.RunShell("echo from-shell");
        await Next<ShellEnded>();
        await Idle();

        Assert.False(Assert.Single(Events().OfType<ShellStarted>()).Background);
        Assert.Contains("from-shell", string.Concat(Events().OfType<ShellPrinted>().Select(p => p.Piece)));
        Assert.Equal(TurnEnd.CommandDone, Assert.Single(Events().OfType<WorkEnded>()).End);
        await Next<EntryAdded>(e => e.Entry.Shell?.Command == "echo from-shell");
    }

    [Fact]
    public async Task ClearAndResumeStartTheScreenOver()
    {
        agent.Send("hello");
        await Idle();
        await Next<EntryAdded>(e => e.Entry.Message.Role == ChatRole.Assistant);
        string first = agent.SessionId;

        agent.Clear();
        SessionReset cleared = await Next<SessionReset>();
        Assert.Empty(cleared.Entries);
        Assert.NotEqual(first, cleared.SessionId);

        agent.Resume(first);
        SessionReset resumed = await Next<SessionReset>(r => r.SessionId == first);
        Assert.Contains(resumed.Entries, e => e.Message.Role == ChatRole.User && e.Shown == "hello");
        Assert.Contains(resumed.Entries, e => e.Message.Role == ChatRole.Assistant);
    }

    [Fact]
    public async Task ALateListenerCatchesUpOnEverything()
    {
        agent.Send("hello");
        await Idle();

        var late = new List<SessionEvent>();
        using (agent.Listen(late.Add)) { }

        Assert.Equal(Events().Select(e => e.Seq), late.Select(e => e.Seq));
    }

    [Fact]
    public async Task AListenerBackAfterABreakGetsOnlyWhatItMissed()
    {
        agent.Send("one");
        await Idle();
        long seen = Events().Last().Seq;
        agent.Send("two");
        await TestCommands.Until(() => Events().Count(e => e is Working { Label: null }) == 2);

        var missed = new List<SessionEvent>();
        using (agent.Listen(missed.Add, after: seen)) { }

        Assert.Equal(Events().Where(e => e.Seq > seen).Select(e => e.Seq), missed.Select(e => e.Seq));
        Assert.Equal("two", Assert.Single(missed.OfType<PromptSent>()).Text);
    }

    [Fact]
    public async Task ACatchUpStartsAtTheLastReset()
    {
        agent.Send("old");
        await Idle();
        agent.Clear();
        await Next<SessionReset>();

        var late = new List<SessionEvent>();
        using (agent.Listen(late.Add)) { }

        Assert.IsType<SessionReset>(late[0]);
        Assert.DoesNotContain(late, e => e is PromptSent);
    }

    // Listening while the answer streams: every piece once, in order, with no gap.
    [Fact]
    public async Task ListeningMidwayMissesNothing()
    {
        model = new FakeConnection(Enumerable.Range(0, 300).Select(i => $"{i} ").ToArray());
        agent.Send("count");
        await Next<AnswerChunk>();

        var late = new List<long>();
        IDisposable listening = agent.Listen(e => {
            lock (late)
                late.Add(e.Seq);
        });
        await Idle();
        listening.Dispose();

        lock (late) {
            Assert.Equal(Enumerable.Range(1, late.Count).Select(i => (long)i), late);
            Assert.Equal(Events().Select(e => e.Seq), late);
        }
    }
}
