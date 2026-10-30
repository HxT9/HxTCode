using HxTCode.Connections;
using HxTCode.Tools;

namespace HxTCode.Tests;

public sealed class SessionStoreTests : IDisposable
{
    private readonly TempWorkspace temp = new();
    private readonly SessionStore store;

    public SessionStoreTests() => store = new SessionStore(temp.Root, Path.Combine(temp.Root, "my project"));

    public void Dispose() => temp.Dispose();

    private static SessionEntry User(string text) => new(new ChatMessage(ChatRole.User, text));

    [Fact]
    public void KeyKeepsOnlyLettersAndDigits()
    {
        string key = SessionStore.Key(Path.Combine(temp.Root, "my project"));

        Assert.EndsWith("-my-project", key);
        Assert.All(key, c => Assert.True(char.IsAsciiLetterOrDigit(c) || c == '-'));
        Assert.Equal(key, SessionStore.Key(Path.Combine(temp.Root, "my project") + Path.DirectorySeparatorChar));
    }

    [Fact]
    public void EveryFolderHasItsOwnSessions()
    {
        store.Append("s1", User("hi"));
        var other = new SessionStore(temp.Root, Path.Combine(temp.Root, "other"));

        Assert.Single(store.List());
        Assert.Empty(other.List());
    }

    [Fact]
    public void MessagesComeBackWithWhatTheScreenShowed()
    {
        var call = new ToolCall("c1", "read_file", "{\"path\":\"a.txt\"}");
        SessionEntry[] saved = [
            User("what is in a.txt?\nsecond line"),
            new(new ChatMessage(ChatRole.Assistant, "Let me look.", [call]), "hmm", 3),
            new(new ChatMessage(ChatRole.Tool, "1  hello", ToolCallId: "c1"), Result: new ToolResult("1  hello", "1 line", true)),
            new(new ChatMessage(ChatRole.Assistant, "It says hello.")),
        ];
        foreach (SessionEntry entry in saved)
            store.Append("s1", entry);

        IReadOnlyList<SessionEntry> loaded = store.Load("s1");

        Assert.Equal(4, loaded.Count);
        Assert.Equal(saved[0], loaded[0]);
        Assert.Equal("hmm", loaded[1].Thinking);
        Assert.Equal(3, loaded[1].ThoughtSeconds);
        Assert.Equal([call], loaded[1].Message.ToolCalls!);
        Assert.Equal("c1", loaded[2].Message.ToolCallId);
        Assert.Equal(new ToolResult("1  hello", "1 line", true), loaded[2].Result);
        Assert.Equal(saved[3], loaded[3]);
    }

    [Fact]
    public void ABrokenLineIsSkipped()
    {
        store.Append("s1", User("one"));
        File.AppendAllText(Path.Combine(store.Folder, "s1.jsonl"), "{\"role\":\"user\",\"cont");
        File.AppendAllText(Path.Combine(store.Folder, "s1.jsonl"), "\n{\"role\":\"nobody\"}\n");
        store.Append("s1", User("two"));

        Assert.Equal(["one", "two"], store.Load("s1").Select(e => e.Message.Content));
    }

    [Fact]
    public void ListShowsNewestFirstWithTheFirstPromptAsTitle()
    {
        store.Append("20260101-000000-aaaaaa", User("old\none"));
        store.Append("20260102-000000-bbbbbb", User("new"));
        store.Append("20260102-000000-bbbbbb", new SessionEntry(new ChatMessage(ChatRole.Assistant, "ok")));
        File.SetLastWriteTime(Path.Combine(store.Folder, "20260101-000000-aaaaaa.jsonl"), new DateTime(2026, 1, 1));
        File.SetLastWriteTime(Path.Combine(store.Folder, "20260102-000000-bbbbbb.jsonl"), new DateTime(2026, 1, 2));

        IReadOnlyList<SessionInfo> sessions = store.List();

        Assert.Equal(["new", "old one"], sessions.Select(s => s.Title));
        Assert.Equal([2, 1], sessions.Select(s => s.Messages));
    }

    [Fact]
    public void ASessionWithOnlyCommandsIsNotListed()
    {
        store.AppendInput("s1", "/settings");

        Assert.Empty(store.List());
    }

    [Fact]
    public void InputsOfAllSessionsComeOldestFirst()
    {
        store.AppendInput("20260102-000000-bbbbbb", "third");
        store.AppendInput("20260101-000000-aaaaaa", "first");
        store.Append("20260101-000000-aaaaaa", User("first"));
        store.AppendInput("20260101-000000-aaaaaa", "/clear");

        Assert.Equal(["first", "/clear", "third"], store.Inputs());
    }

    [Fact]
    public void NothingSavedYetMeansNothing()
    {
        Assert.Empty(store.List());
        Assert.Empty(store.Inputs());
        Assert.Empty(store.Load("missing"));
    }

    [Fact]
    public void NewIdsSortByTime()
    {
        string id = SessionStore.NewId();

        Assert.Matches(@"^\d{8}-\d{6}-[0-9a-f]{6}$", id);
    }
}

public sealed class ChatSessionSavingTests : IDisposable
{
    private readonly TempWorkspace temp = new TempWorkspace().With("a.txt", "hello\n");

    public void Dispose() => temp.Dispose();

    [Fact]
    public async Task EveryKeptMessageIsReportedWithItsThinkingAndResults()
    {
        var session = new ChatSession(ToolBox.ReadOnly(temp.Workspace));
        var added = new List<SessionEntry>();
        session.Added += added.Add;
        var call = new ToolCall("c1", "read_file", "{\"path\":\"a.txt\"}");
        var connection = new FakeConnection {
            Script = [
                [ChatChunk.Thought("look "), ChatChunk.Thought("first"), ChatChunk.ToolUse(call)],
                [ChatChunk.Answer("It says hello.")],
            ],
        };

        await foreach (ChatChunk _ in session.SendAsync(connection, "what?")) { }

        Assert.Equal(session.Messages, added.Select(e => e.Message));
        Assert.Equal("look first", added[1].Thinking);
        Assert.True(added[1].ThoughtSeconds >= 1);
        Assert.True(added[2].Result!.Ok);
        Assert.Null(added[3].Thinking);
        Assert.Equal(0, added[3].ThoughtSeconds);
    }

    [Fact]
    public async Task ALoadedConversationGoesOnFromWhereItWas()
    {
        var session = new ChatSession();
        session.Load([new(ChatRole.User, "hi"), new(ChatRole.Assistant, "Hello!")]);
        var connection = new FakeConnection("Fine.");

        await foreach (ChatChunk _ in session.SendAsync(connection, "how are you?")) { }

        Assert.Equal(["hi", "Hello!", "how are you?"], connection.Calls[0].Select(m => m.Content));
        Assert.Equal(4, session.Messages.Count);
    }

    [Fact]
    public async Task AFailedRequestReportsNothing()
    {
        var session = new ChatSession();
        var added = new List<SessionEntry>();
        session.Added += added.Add;

        await Assert.ThrowsAnyAsync<Exception>(async () => {
            await foreach (ChatChunk _ in session.SendAsync(new FakeConnection { FailWith = new ConnectionException("down") }, "hi")) { }
        });

        Assert.Empty(added);
    }
}

public sealed class SessionFileTests : IDisposable
{
    private readonly TempWorkspace temp = new();

    public void Dispose() => temp.Dispose();

    [Fact]
    public void LinesReadLikeText()
    {
        var store = new SessionStore(temp.Root, temp.Root);
        store.AppendInput("s1", "say \"perché\" <b>");

        string line = File.ReadAllText(Path.Combine(store.Folder, "s1.jsonl"));

        Assert.Equal("{\"input\":\"say \\\"perché\\\" <b>\"}\n", line);
        Assert.Equal(["say \"perché\" <b>"], store.Inputs());
    }
}

// A turn is saved as it goes ("draft" lines), so a crash mid-answer loses little: a later load
// gets it back, cut off. A turn that ends replaces its drafts.
public sealed class SessionDraftTests : IDisposable
{
    private readonly TempWorkspace temp = new();
    private readonly FakeTime time = new();

    public void Dispose() => temp.Dispose();

    private SessionStore Store() => new(temp.Root, temp.Root, time);

    private static SessionEntry User(string text) => new(new ChatMessage(ChatRole.User, text));

    [Fact]
    public void ACrashMidAnswerKeepsWhatWasSaved()
    {
        SessionStore store = Store();
        store.AppendDraft("s1", User("hi"));
        store.AppendDraftText("s1", "Hel");
        time.Now += TimeSpan.FromMilliseconds(500);
        store.AppendDraftText("s1", "lo");
        time.Now += TimeSpan.FromMilliseconds(700);
        store.AppendDraftText("s1", " there");
        time.Now += TimeSpan.FromMilliseconds(100);
        store.AppendDraftText("s1", " (never written)");

        // A new store: the app started again after the crash.
        IReadOnlyList<SessionEntry> loaded = Store().Load("s1");

        Assert.Equal(2, loaded.Count);
        Assert.Equal(User("hi"), loaded[0]);
        Assert.Equal(ChatRole.Assistant, loaded[1].Message.Role);
        Assert.StartsWith("Hello there", loaded[1].Message.Content);
        Assert.Contains(SessionStore.CutOff, loaded[1].Message.Content);
    }

    [Fact]
    public void AFinishedTurnReplacesItsDrafts()
    {
        SessionStore store = Store();
        store.AppendDraft("s1", User("hi"));
        store.AppendDraftText("s1", "Hel");
        store.Append("s1", User("hi"));
        store.Append("s1", new SessionEntry(new ChatMessage(ChatRole.Assistant, "Hello")));

        Assert.Equal(["hi", "Hello"], Store().Load("s1").Select(e => e.Message.Content));
    }

    [Fact]
    public void AFailedTurnLeavesNothing()
    {
        SessionStore store = Store();
        store.Append("s1", User("before"));
        store.AppendDraft("s1", User("hi"));
        store.AppendDraftText("s1", "Hel");
        store.AppendDropped("s1");

        Assert.Equal(["before"], Store().Load("s1").Select(e => e.Message.Content));
    }

    [Fact]
    public void ToolCallsCutOffAreAnswered()
    {
        // Or the server refuses the next request.
        var call = new ToolCall("c1", "read_file", "{}");
        SessionStore store = Store();
        store.AppendDraft("s1", User("hi"));
        store.AppendDraft("s1", new SessionEntry(new ChatMessage(ChatRole.Assistant, "Looking.", [call])));

        IReadOnlyList<SessionEntry> loaded = Store().Load("s1");

        SessionEntry answer = Assert.Single(loaded, e => e.Message.Role == ChatRole.Tool);
        Assert.Equal("c1", answer.Message.ToolCallId);
        Assert.False(answer.Result!.Ok);
        Assert.Contains(SessionStore.CutOff, loaded[^1].Message.Content);
    }

    [Fact]
    public void ATurnCutBeforeAnyAnswerKeepsThePrompt()
    {
        SessionStore store = Store();
        store.AppendDraft("s1", User("hi"));

        IReadOnlyList<SessionEntry> loaded = Store().Load("s1");

        Assert.Equal("hi", loaded[0].Message.Content);
        Assert.Contains(SessionStore.CutOff, loaded[^1].Message.Content);
    }

    [Fact]
    public async Task TheSessionReportsTheTurnAsItGoes()
    {
        var session = new ChatSession();
        var drafts = new List<SessionEntry>();
        var text = new System.Text.StringBuilder();
        var added = new List<SessionEntry>();
        session.Draft += drafts.Add;
        session.DraftText += piece => text.Append(piece);
        session.Added += added.Add;
        using var cancel = new CancellationTokenSource();
        await using var chunks = session.SendAsync(new FakeConnection("Hel", "lo") { HangAfter = true }, "hi", cancel.Token)
            .GetAsyncEnumerator();

        Assert.True(await chunks.MoveNextAsync());
        Assert.True(await chunks.MoveNextAsync());

        Assert.Equal("hi", Assert.Single(drafts).Message.Content);
        Assert.Equal("Hello", text.ToString());
        Assert.Empty(added);

        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await chunks.MoveNextAsync());
        Assert.Equal(["hi", "Hello"], added.Select(e => e.Message.Content));
    }

    [Fact]
    public async Task ToolStepsAreDraftedWhenDone()
    {
        temp.With("a.txt", "x\n");
        var session = new ChatSession(ToolBox.ReadOnly(temp.Workspace));
        var drafts = new List<SessionEntry>();
        session.Draft += drafts.Add;
        var call = new ToolCall("c1", "read_file", "{\"path\":\"a.txt\"}");
        var connection = new FakeConnection {
            Script = [[ChatChunk.ToolUse(call)], [ChatChunk.Answer("It says x.")]],
        };

        await foreach (ChatChunk _ in session.SendAsync(connection, "what?")) { }

        Assert.Equal([ChatRole.User, ChatRole.Assistant, ChatRole.Tool, ChatRole.Assistant], drafts.Select(d => d.Message.Role));
        Assert.True(drafts[2].Result!.Ok);
    }

    [Fact]
    public async Task AFailedRequestIsDropped()
    {
        var session = new ChatSession();
        int dropped = 0;
        session.Dropped += () => ++dropped;

        await Assert.ThrowsAnyAsync<Exception>(async () => {
            await foreach (ChatChunk _ in session.SendAsync(new FakeConnection("Hel") { FailWith = new ConnectionException("down") }, "hi")) { }
        });

        Assert.Equal(1, dropped);
    }
}

// Esc: back to before one of the user's messages. The file says so, so it sticks.
public sealed class RewindTests : IDisposable
{
    private readonly TempWorkspace temp = new();

    public void Dispose() => temp.Dispose();

    private static SessionEntry Say(ChatRole role, string text) => new(new ChatMessage(role, text));

    [Fact]
    public void ARewoundSessionLoadsWithoutWhatCameAfter()
    {
        var store = new SessionStore(temp.Root, temp.Root);
        foreach (var entry in new[] { Say(ChatRole.User, "one"), Say(ChatRole.Assistant, "1"), Say(ChatRole.User, "two"), Say(ChatRole.Assistant, "2") })
            store.Append("s1", entry);

        store.AppendRewind("s1", 2);
        store.Append("s1", Say(ChatRole.User, "deux"));

        Assert.Equal(["one", "1", "deux"], store.Load("s1").Select(e => e.Message.Content));
    }

    [Fact]
    public void ThePointsAreTheUsersMessagesAndCommands()
    {
        SessionEntry[] entries = [
            Say(ChatRole.User, "hi\nthere"), Say(ChatRole.Assistant, "hello"),
            new(new ChatMessage(ChatRole.User, "I ran..."), Shell: new ShellRun("dir", "", 0)),
            Say(ChatRole.User, "and?"), Say(ChatRole.Assistant, "ok"),
        ];

        Assert.Equal([new RewindPoint(0, "hi\nthere"), new RewindPoint(2, "!dir"), new RewindPoint(3, "and?")], RewindPoint.From(entries));
    }

    [Fact]
    public async Task TheSessionGoesOnFromThere()
    {
        var session = new ChatSession();
        session.Load([new(ChatRole.User, "one"), new(ChatRole.Assistant, "1"), new(ChatRole.User, "two"), new(ChatRole.Assistant, "2")]);
        var connection = new FakeConnection("ok");

        session.Rewind(2);
        await foreach (ChatChunk _ in session.SendAsync(connection, "deux")) { }

        Assert.Equal(["one", "1", "deux"], connection.Calls[0].Select(m => m.Content));
    }
}
