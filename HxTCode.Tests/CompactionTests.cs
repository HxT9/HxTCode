using HxTCode.Connections;
using HxTCode.Tools;

namespace HxTCode.Tests;

public class CompactCommandTests
{
    [Theory]
    [InlineData("/compact", Command.Compact, "")]
    [InlineData("  /Compact  ", Command.Compact, "")]
    [InlineData("/compact keep the API notes", Command.Compact, "keep the API notes")]
    [InlineData("/compact\nmulti\nline", Command.Compact, "multi\nline")]
    [InlineData("/clear now", Command.Unknown, "now")]
    [InlineData("/compactly", Command.Unknown, "")]
    public void ParseAndArgument(string text, Command command, string argument)
    {
        Assert.Equal(command, Commands.Parse(text));
        Assert.Equal(argument, Commands.Argument(text));
    }
}

public class CompactionRequestTests
{
    [Fact]
    public void TheAskSaysWhatToWriteAndTheFocus()
    {
        Assert.Contains("Next step", Compaction.Ask(null));
        Assert.Contains("Do not call any tools", Compaction.Ask(null));
        Assert.DoesNotContain("Focus", Compaction.Ask(null));
        Assert.EndsWith("Focus most on: the parser", Compaction.Ask("  the parser "));
    }

    // It says plainly that this is a context compaction, and asks for what a summary tends to lose:
    // the user's own words, what failed, the exact spot, the next step asked for, what still runs.
    [Fact]
    public void TheAskKeepsWhatSummariesLose()
    {
        string ask = Compaction.Ask(null);
        Assert.StartsWith("[Context compaction]", ask);
        foreach (string section in new[] { "User messages", "Errors and fixes", "Current work", "Still running", "Next step" })
            Assert.Contains(section, ask);
        Assert.Contains("quote", ask);
    }

    [Theory]
    [InlineData(850, 1000, true)]
    [InlineData(900, 1000, true)]
    [InlineData(849, 1000, false)]
    [InlineData(0, 1000, false)]
    public void DueAtThePercent(int used, int size, bool due) =>
        Assert.Equal(due, Compaction.Due(new ChatUsage(0, 0, 0, used), size, new CompactOptions()));

    [Fact]
    public void NotDueWhenOffOrTheSizeIsUnknown()
    {
        var full = new ChatUsage(0, 0, 0, 990);
        Assert.False(Compaction.Due(full, 1000, new CompactOptions { Auto = false }));
        Assert.False(Compaction.Due(full, null, new CompactOptions()));
        Assert.True(Compaction.Due(new ChatUsage(0, 0, 0, 700), 1000, new CompactOptions { Percent = 70 }));
    }

    [Fact]
    public void SettingsChoiceGoesBothWays()
    {
        var options = new CompactOptions();
        Assert.Equal(Array.IndexOf(Compaction.Percents, 85) + 1, Compaction.Choice(options));

        Compaction.Choose(options, 0);
        Assert.False(options.Auto);
        Assert.Equal(0, Compaction.Choice(options));

        Compaction.Choose(options, 1);
        Assert.True(options.Auto);
        Assert.Equal(Compaction.Percents[0], options.Percent);
        Assert.Equal(Compaction.Percents.Length + 1, Compaction.ChoiceNames().Length);
    }

    [Fact]
    public void APercentNotInTheListPicksTheClosest() =>
        Assert.Equal(Array.IndexOf(Compaction.Percents, 90) + 1, Compaction.Choice(new CompactOptions { Percent = 91 }));
}

public class ChatSessionCompactTests
{
    private static ChatSession Talked(params string[] lines)
    {
        var session = new ChatSession(systemPrompt: "be nice");
        session.Load(lines.Select((line, i) => new ChatMessage(i % 2 == 0 ? ChatRole.User : ChatRole.Assistant, line)));
        return session;
    }

    [Fact]
    public async Task TheMessagesBecomeTheSummary()
    {
        var session = Talked("one", "1", "two", "2");
        var added = new List<SessionEntry>();
        session.Added += added.Add;
        var connection = new FakeConnection("## Goals\n", "count to two");

        string summary = await session.CompactAsync(connection, "numbers");

        Assert.Equal("## Goals\ncount to two", summary);
        Assert.EndsWith("Focus most on: numbers", connection.Calls[0][^1].Content);
        var only = Assert.Single(session.Messages);
        Assert.Equal(ChatRole.User, only.Role);
        Assert.Equal(Compaction.Message(summary, Compaction.Recent(Talked("one", "1", "two", "2").Messages)), only.Content);
        Assert.True(Compaction.IsSummary(only));
        Assert.Equal(summary, Assert.Single(added).Summary);
    }

    // The last messages go after the summary as they were: the model's summary of them may miss a word
    // that matters, the latest request most of all.
    [Fact]
    public async Task TheLastMessagesStayWordForWord()
    {
        var session = Talked("one", "1", "two", "2");
        var connection = new FakeConnection("count to two");

        await session.CompactAsync(connection);

        string content = Assert.Single(session.Messages).Content;
        Assert.Contains("count to two", content);
        Assert.Contains("**User:**\ntwo", content);
        Assert.Contains("**Assistant:**\n2", content);
        Assert.True(content.IndexOf("count to two") < content.IndexOf("**User:**\ntwo"));
    }

    [Fact]
    public void RecentKeepsTheLastTalkOnlyAndCutsLongOnes()
    {
        var call = new ToolCall("c1", "read_file", "{}");
        ChatMessage[] messages = [
            new(ChatRole.User, Compaction.Message("old summary")),
            .. Enumerable.Range(1, 8).Select(i => new ChatMessage(i % 2 == 1 ? ChatRole.User : ChatRole.Assistant, $"m{i}")),
            new(ChatRole.Assistant, "", [call]),
            new(ChatRole.Tool, "file text", ToolCallId: "c1"),
            new(ChatRole.User, new string('x', 5000)),
        ];

        string recent = Compaction.Recent(messages)!;

        Assert.DoesNotContain("m4", recent);
        Assert.Contains("m5", recent);
        Assert.DoesNotContain("file text", recent);
        Assert.DoesNotContain("old summary", recent);
        Assert.Contains(new string('x', Compaction.RecentChars) + "… (cut)", recent);
        Assert.DoesNotContain(new string('x', Compaction.RecentChars + 1), recent);
        Assert.Null(Compaction.Recent([new(ChatRole.Tool, "t", ToolCallId: "c1")]));
    }


    // The engine's cache: the request is the last one (system prompt, tools, conversation id, messages)
    // with the ask after it, not a new prompt the cache has nothing of.
    [Fact]
    public async Task TheRequestIsTheLastOneWithTheAskAfterIt()
    {
        var session = new ChatSession(ToolBox.ReadOnly(new Workspace(Path.GetTempPath())), "be nice") { Conversation = "c1" };
        var connection = new FakeConnection { Script = [[ChatChunk.Answer("1")], [ChatChunk.Answer("sum")]] };
        await foreach (ChatChunk _ in session.SendAsync(connection, "one")) { }

        await session.CompactAsync(connection);

        var (last, compact) = (connection.Calls[0], connection.Calls[1]);
        Assert.Equal([.. last.Select(m => m.Content), "1"], compact.SkipLast(1).Select(m => m.Content));
        Assert.Equal(Compaction.Ask(null), compact[^1].Content);
        Assert.NotEmpty(connection.Tools[1]!);
        Assert.Equal(connection.Tools[0]!.Select(t => t.Name), connection.Tools[1]!.Select(t => t.Name));
        Assert.Equal(["c1", "c1"], connection.Conversations);
    }

    [Fact]
    public async Task TheNextPromptGoesWithTheSummary()
    {
        var session = Talked("one", "1");
        await session.CompactAsync(new FakeConnection("they counted"));
        var connection = new FakeConnection("3");

        await foreach (ChatChunk _ in session.SendAsync(connection, "three?")) { }

        // The summary and the prompt are both user messages: they go as one.
        var request = connection.Calls[0];
        Assert.Equal([ChatRole.System, ChatRole.User], request.Select(m => m.Role));
        Assert.StartsWith(Compaction.Header, request[1].Content);
        Assert.Contains("they counted", request[1].Content);
        Assert.EndsWith("without a recap.]\n\nthree?", request[1].Content);
    }

    [Fact]
    public async Task StoppedItLeavesEverythingAsItWas()
    {
        var session = Talked("one", "1");
        var added = new List<SessionEntry>();
        session.Added += added.Add;
        using var cancel = new CancellationTokenSource();
        var connection = new FakeConnection("half a sum") { HangAfter = true };

        Task compacting = session.CompactAsync(connection, cancel: cancel.Token);
        while (connection.Calls.Count == 0)
            await Task.Delay(5);
        cancel.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => compacting);
        Assert.Equal(["one", "1"], session.Messages.Select(m => m.Content));
        Assert.Empty(added);
    }

    [Fact]
    public async Task NoSummaryKeepsTheConversation()
    {
        var session = Talked("one", "1");

        await Assert.ThrowsAsync<ConnectionException>(() => session.CompactAsync(new FakeConnection("  ")));
        Assert.Equal(2, session.Messages.Count);
    }

    [Fact]
    public async Task OnlyASummaryIsNothingToCompact()
    {
        var session = Talked("one", "1");
        Assert.True(session.CanCompact);

        await session.CompactAsync(new FakeConnection("sum"));

        Assert.False(session.CanCompact);
        Assert.False(new ChatSession().CanCompact);
    }

    [Fact]
    public async Task TheTokensCountItAndTheContextShrinks()
    {
        var session = Talked("one", "1");
        var connection = new FakeConnection { Script = [[ChatChunk.Answer("sum"), ChatChunk.Usage(new ChatStats(900, 0, 50))]] };
        var reported = new List<ChatUsage>();
        session.UsageChanged += reported.Add;

        await session.CompactAsync(connection);

        Assert.Equal(900, session.Usage.In);
        Assert.Equal(50, session.Usage.Out);
        string recent = Compaction.Recent([new(ChatRole.User, "one"), new(ChatRole.Assistant, "1")])!;
        Assert.Equal(Compaction.Tokens("be nice" + Compaction.Message("sum", recent)), session.Usage.Context);
        Assert.True(session.Usage.Context < 100);
        Assert.Equal(session.Usage, reported[^1]);
    }

    // What the chat does before a prompt: the last request filled the context, so it compacts and
    // the prompt goes on from the summary.
    [Fact]
    public async Task AFullContextIsCompactedBeforeTheNextPrompt()
    {
        var session = new ChatSession();
        var connection = new FakeConnection {
            Script = [
                [ChatChunk.Answer("a long answer"), ChatChunk.Usage(new ChatStats(800, 0, 100))],
                [ChatChunk.Answer("the summary")],
                [ChatChunk.Answer("next answer")],
            ],
        };
        await foreach (ChatChunk _ in session.SendAsync(connection, "first")) { }
        var options = new CompactOptions { Percent = 85 };

        Assert.True(Compaction.Due(session.Usage, 1000, options));
        await session.CompactAsync(connection);
        Assert.False(Compaction.Due(session.Usage, 1000, options));
        await foreach (ChatChunk _ in session.SendAsync(connection, "second")) { }

        Assert.Contains("a long answer", connection.Calls[1][1].Content);
        string sent = Assert.Single(connection.Calls[2]).Content;
        Assert.StartsWith(Compaction.Header + "\n\nthe summary", sent);
        Assert.EndsWith("\n\nsecond", sent);
        Assert.Equal(3, session.Messages.Count);
    }

    [Fact]
    public void ABelowThresholdContextIsNotCompacted() =>
        Assert.False(Compaction.Due(new ChatUsage(0, 0, 0, 500), 1000, new CompactOptions()));
}

// {"compact": summary} lines: replayed in full on screen, the model starts from the summary.
public sealed class CompactSavingTests : IDisposable
{
    private readonly TempWorkspace temp = new();

    public void Dispose() => temp.Dispose();

    private static SessionEntry Say(ChatRole role, string text) => new(new ChatMessage(role, text));

    private SessionStore Saved()
    {
        var store = new SessionStore(temp.Root, temp.Root);
        foreach (var entry in new[] {
            Say(ChatRole.User, "one"), Say(ChatRole.Assistant, "1"), SessionEntry.Compact("counted to one"),
            Say(ChatRole.User, "two"), Say(ChatRole.Assistant, "2"),
        })
            store.Append("s1", entry);
        return store;
    }

    [Fact]
    public void TheFileHasACompactLine()
    {
        Saved();

        string file = File.ReadAllText(Path.Combine(new SessionStore(temp.Root, temp.Root).Folder, "s1.jsonl"));
        Assert.Contains("{\"compact\":\"counted to one\"}", file);
    }

    [Fact]
    public void EverythingComesBackButTheModelStartsFromTheSummary()
    {
        var entries = Saved().Load("s1");

        Assert.Equal(5, entries.Count);
        Assert.Equal("counted to one", entries[2].Summary);
        Assert.Equal([Compaction.Message("counted to one"), "two", "2"], Compaction.ForModel(entries).Select(m => m.Content));
    }

    // Saved and loaded, the last messages stay with the summary.
    [Fact]
    public void TheLastMessagesAreSavedWithTheSummary()
    {
        var store = Saved();
        store.Append("s1", SessionEntry.Compact("counted", "**User:**\ntwo"));

        Assert.Equal([Compaction.Message("counted", "**User:**\ntwo")], Compaction.ForModel(store.Load("s1")).Select(m => m.Content));
    }

    [Fact]
    public void TheLastCompactionCounts()
    {
        var store = Saved();
        store.Append("s1", SessionEntry.Compact("counted to two"));
        store.Append("s1", Say(ChatRole.User, "three"));

        Assert.Equal([Compaction.Message("counted to two"), "three"], Compaction.ForModel(store.Load("s1")).Select(m => m.Content));
    }

    [Fact]
    public void WithoutACompactionTheModelSeesItAll() =>
        Assert.Equal(["a", "b"], Compaction.ForModel([Say(ChatRole.User, "a"), Say(ChatRole.Assistant, "b")]).Select(m => m.Content));

    [Fact]
    public void ASummaryIsNotAPointToGoBackTo()
    {
        var points = RewindPoint.From(Saved().Load("s1"));

        Assert.Equal([new RewindPoint(0, "one"), new RewindPoint(3, "two")], points);
    }

    // Going back to before a message after the compaction keeps the summary; going back to before
    // one from earlier brings the whole conversation of that time back (the compaction is undone).
    [Fact]
    public void RewindAfterTheCompactionKeepsTheSummary()
    {
        var store = Saved();
        store.AppendRewind("s1", 3);

        var entries = store.Load("s1");
        Assert.Equal([Compaction.Message("counted to one")], Compaction.ForModel(entries).Select(m => m.Content));
    }

    [Fact]
    public void RewindBeforeTheCompactionUndoesIt()
    {
        var store = Saved();
        store.AppendRewind("s1", 1);
        store.Append("s1", Say(ChatRole.Assistant, "uno"));

        var entries = store.Load("s1");
        Assert.Equal(["one", "uno"], Compaction.ForModel(entries).Select(m => m.Content));
        Assert.DoesNotContain(entries, e => e.Compacted);
    }

    [Fact]
    public void TheSettingIsSavedAndDefaultsToOnAt85()
    {
        string path = Path.Combine(temp.Root, "settings.json");
        File.WriteAllText(path, "{\"Connection\":{\"type\":\"local-openai\",\"Url\":\"http://box:1\"}}");
        Assert.True(Settings.Load(path).Compact.Auto);
        Assert.Equal(85, Settings.Load(path).Compact.Percent);

        new Settings { Compact = new CompactOptions { Auto = false, Percent = 70 } }.Save(path);

        Assert.False(Settings.Load(path).Compact.Auto);
        Assert.Equal(70, Settings.Load(path).Compact.Percent);
    }

    [Fact]
    public async Task ACompactedSessionSavesAndResumes()
    {
        var store = new SessionStore(temp.Root, temp.Root);
        var session = new ChatSession();
        session.Added += entry => store.Append("s2", entry);
        await foreach (ChatChunk _ in session.SendAsync(new FakeConnection("hello"), "hi")) { }
        await session.CompactAsync(new FakeConnection("they said hi"));
        await foreach (ChatChunk _ in session.SendAsync(new FakeConnection("fine"), "how are you?")) { }

        var entries = store.Load("s2");
        var resumed = new ChatSession();
        resumed.Load(Compaction.ForModel(entries));

        string recent = Compaction.Recent([new(ChatRole.User, "hi"), new(ChatRole.Assistant, "hello")])!;
        Assert.Equal(["hi", "hello", Compaction.Message("they said hi", recent), "how are you?", "fine"], entries.Select(e => e.Message.Content));
        Assert.Equal(session.Messages, resumed.Messages);
        Assert.Equal("hi", Assert.Single(store.List()).Title);
    }
}
