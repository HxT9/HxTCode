using System.Runtime.CompilerServices;
using HxTCode.Connections;
using HxTCode.Tools;

namespace HxTCode.Tests;

// Typing while the model works: the message waits in the queue and goes in before the next request.
public sealed class SteeringTests : IDisposable
{
    private readonly TempWorkspace temp = new TempWorkspace().With("a.txt", "hello\n");
    private readonly ChatSession session;

    public SteeringTests() => session = new ChatSession(ToolBox.ReadOnly(temp.Workspace), "be useful");

    public void Dispose() => temp.Dispose();

    private static readonly ToolCall ReadA = new("c1", "read_file", "{\"path\":\"a.txt\"}");

    // Runs the turn, calling `during` on each chunk as it comes.
    private static async Task<List<ChatChunk>> Run(IAsyncEnumerable<ChatChunk> chunks, Action<ChatChunk> during)
    {
        var all = new List<ChatChunk>();
        await foreach (ChatChunk chunk in chunks) {
            all.Add(chunk);
            during(chunk);
        }
        return all;
    }

    // A background job's news and a message typed meanwhile both join the next step: the news first,
    // then what the user wrote (so the model reads the user last).
    [Fact]
    public async Task NewsAndAQueuedMessageGoInTogetherNewsFirst()
    {
        var connection = new FakeConnection { Script = [[ChatChunk.ToolUse(ReadA)], [ChatChunk.Answer("ok")]] };

        List<ChatChunk> chunks = await Run(session.SendAsync(connection, "read it"), chunk => {
            if (chunk.Kind == ChunkKind.ToolCall) {
                session.Notify("[job 1 ended] done");
                session.Queue("now fix it");
            }
        });

        Assert.Equal([ChunkKind.Event, ChunkKind.Steer], chunks.Where(c => c.Kind is ChunkKind.Event or ChunkKind.Steer).Select(c => c.Kind));
        IReadOnlyList<ChatMessage> second = connection.Calls[1];
        // Back-to-back user messages go as one (chat templates want turns to alternate).
        string last = second[^1].Content;
        Assert.True(last.IndexOf("[job 1 ended] done") < last.IndexOf("now fix it"), last);
        Assert.StartsWith("[job 1 ended]", last);
        Assert.Empty(session.Queued);
    }

    [Fact]
    public async Task AMessageQueuedDuringToolsGoesInWithTheResults()
    {
        var connection = new FakeConnection { Script = [[ChatChunk.ToolUse(ReadA)], [ChatChunk.Answer("ok, stopping")]] };

        List<ChatChunk> chunks = await Run(session.SendAsync(connection, "read it"), chunk => {
            if (chunk.Kind == ChunkKind.ToolCall)
                session.Queue("stop after this one");
        });

        Assert.Equal(2, connection.Calls.Count);
        Assert.Equal([ChatRole.System, ChatRole.User, ChatRole.Assistant, ChatRole.Tool, ChatRole.User], connection.Calls[1].Select(m => m.Role));
        Assert.Equal("stop after this one", connection.Calls[1][^1].Content);
        Assert.Equal([ChunkKind.ToolCall, ChunkKind.ToolResult, ChunkKind.Steer, ChunkKind.Text], chunks.Select(c => c.Kind));
        Assert.Empty(session.Queued);
    }

    [Fact]
    public async Task AMessageQueuedAfterTheResultsStillGoesInBeforeTheNextRequest()
    {
        var connection = new FakeConnection { Script = [[ChatChunk.ToolUse(ReadA)], [ChatChunk.Answer("ok")]] };

        await Run(session.SendAsync(connection, "read it"), chunk => {
            if (chunk.Kind == ChunkKind.ToolResult)
                session.Queue("and be short");
        });

        Assert.Equal("and be short", connection.Calls[1][^1].Content);
    }

    [Fact]
    public async Task WhenTheModelIsDoneItGoesOnWithTheQueue()
    {
        var connection = new FakeConnection { Script = [[ChatChunk.Answer("first")], [ChatChunk.Answer("second")]] };

        await Run(session.SendAsync(connection, "hi"), chunk => {
            if (chunk.Text == "first")
                session.Queue("one more thing");
        });

        Assert.Equal(2, connection.Calls.Count);
        Assert.Equal(["hi", "first", "one more thing", "second"], session.Messages.Select(m => m.Content));
    }

    [Fact]
    public async Task SeveralQueuedMessagesGoInTogetherInOrder()
    {
        var connection = new FakeConnection { Script = [[ChatChunk.ToolUse(ReadA)], [ChatChunk.Answer("ok")]] };

        await Run(session.SendAsync(connection, "read it"), chunk => {
            if (chunk.Kind == ChunkKind.ToolCall) {
                session.Queue("one");
                session.Queue("two");
            }
        });

        // Two user messages in the history, sent as one (chat templates want turns to alternate).
        Assert.Equal([ChatRole.User, ChatRole.Assistant, ChatRole.Tool, ChatRole.User, ChatRole.User, ChatRole.Assistant], session.Messages.Select(m => m.Role));
        Assert.Equal(["one", "two"], session.Messages.Skip(3).Take(2).Select(m => m.Content));
        Assert.Equal("one\n\ntwo", connection.Calls[1][^1].Content);
    }

    [Fact]
    public async Task TheNewestQueuedMessageCanBeTakenBack()
    {
        var connection = new FakeConnection { Script = [[ChatChunk.ToolUse(ReadA)], [ChatChunk.Answer("ok")]] };
        string? taken = null;

        await Run(session.SendAsync(connection, "read it"), chunk => {
            if (chunk.Kind == ChunkKind.ToolCall) {
                session.Queue("keep");
                session.Queue("oops");
                taken = session.TakeBack();
            }
        });

        Assert.Equal("oops", taken);
        Assert.Equal("keep", connection.Calls[1][^1].Content);
        Assert.Null(session.TakeBack());
    }

    [Fact]
    public async Task StoppingLeavesTheQueueAlone()
    {
        using var cancel = new CancellationTokenSource();
        var connection = new FakeConnection("Hel") { HangAfter = true };
        await using var chunks = session.SendAsync(connection, "hi", cancel.Token).GetAsyncEnumerator();

        Assert.True(await chunks.MoveNextAsync());
        session.Queue("later");
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await chunks.MoveNextAsync());

        Assert.Single(connection.Calls);
        Assert.Equal(["later"], session.Queued);
        Assert.DoesNotContain(session.Messages, m => m.Content == "later");
    }

    [Fact]
    public async Task AFailedRequestPutsWhatWentInBackInTheQueue()
    {
        var connection = new ScriptedConnection(n => n == 0 ? [ChatChunk.ToolUse(ReadA)] : throw new ConnectionException("down"));

        await Assert.ThrowsAnyAsync<ConnectionException>(() => Run(session.SendAsync(connection, "read it"), chunk => {
            if (chunk.Kind == ChunkKind.ToolCall)
                session.Queue("steer");
        }));

        Assert.Empty(session.Messages);
        Assert.Equal(["steer"], session.Queued);
    }

    [Fact]
    public async Task TheSteeringMessageIsSavedWhereItWentIn()
    {
        var store = new SessionStore(temp.Root, temp.Root);
        session.Added += entry => store.Append("s1", entry);
        var connection = new FakeConnection { Script = [[ChatChunk.ToolUse(ReadA)], [ChatChunk.Answer("ok")]] };

        await Run(session.SendAsync(connection, "read it"), chunk => {
            if (chunk.Kind == ChunkKind.ToolCall)
                session.Queue("only this file");
        });

        IReadOnlyList<SessionEntry> loaded = store.Load("s1");
        Assert.Equal([ChatRole.User, ChatRole.Assistant, ChatRole.Tool, ChatRole.User, ChatRole.Assistant], loaded.Select(e => e.Message.Role));
        Assert.Equal("only this file", loaded[3].Message.Content);
        Assert.Equal([new RewindPoint(0, "read it"), new RewindPoint(3, "only this file")], RewindPoint.From(loaded));
    }

    [Fact]
    public async Task ACrashAfterASteeringMessageKeepsIt()
    {
        var store = new SessionStore(temp.Root, temp.Root);
        session.Draft += entry => store.AppendDraft("s1", entry);
        using var cancel = new CancellationTokenSource();
        var connection = new ScriptedConnection(n => n == 0 ? [ChatChunk.ToolUse(ReadA)] : [ChatChunk.Answer("o")], hangFrom: 1);
        await using var chunks = session.SendAsync(connection, "read it", cancel.Token).GetAsyncEnumerator();

        while (await chunks.MoveNextAsync() && chunks.Current.Kind != ChunkKind.ToolCall) { }
        session.Queue("steer");
        while (await chunks.MoveNextAsync() && chunks.Current.Kind != ChunkKind.Text) { }

        Assert.Equal(["read it", "", "steer"], store.Load("s1").Where(e => e.Message.Role != ChatRole.Tool).Select(e => e.Message.Content).Take(3));
        cancel.Cancel();
    }

    [Theory]
    [InlineData("!dir", true)]
    [InlineData("/clear", true)]
    [InlineData("/resume", true)]
    [InlineData("/settings", false)]
    [InlineData("/quit", false)]
    [InlineData("stop after two files", false)]
    public void CommandsThatWaitForTheAnswer(string text, bool waits) => Assert.Equal(waits, Commands.NeedsIdle(text));

    // Request n streams what `script(n)` gives (or throws); from request `hangFrom` on, it then waits
    // until cancelled.
    private sealed class ScriptedConnection(Func<int, ChatChunk[]> script, int hangFrom = int.MaxValue) : IConnection
    {
        private int requests;

        public string DisplayType => "scripted";

        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken cancel = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);

        public async IAsyncEnumerable<ChatChunk> ChatAsync(IReadOnlyList<ChatMessage> messages, IReadOnlyList<ToolSpec>? tools = null,
            [EnumeratorCancellation] CancellationToken cancel = default)
        {
            await Task.Yield();
            int n = requests++;
            foreach (ChatChunk chunk in script(n))
                yield return chunk;
            if (n >= hangFrom)
                await Task.Delay(Timeout.Infinite, cancel);
        }
    }
}
