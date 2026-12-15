using HxTCode.Connections;
using HxTCode.Native;
using HxTCode.Tools;

namespace HxTCode.Tests;

public class CommandTests
{
    [Theory]
    [InlineData("/settings", Command.Settings)]
    [InlineData("  /Settings  ", Command.Settings)]
    [InlineData("/clear", Command.Clear)]
    [InlineData("/resume", Command.Resume)]
    [InlineData("/quit", Command.Quit)]
    [InlineData("/init", Command.Init)]
    [InlineData("/memory", Command.Memory)]
    [InlineData("/hxt_cache_context", Command.HxtCacheContext)]
    [InlineData("/config", Command.Settings)]
    [InlineData("/CONFIG", Command.Settings)]
    [InlineData("/config x", Command.Unknown)]
    [InlineData("/nope", Command.Unknown)]
    [InlineData("/", Command.Unknown)]
    [InlineData("hello /settings", Command.None)]
    [InlineData("", Command.None)]
    public void Parse(string text, Command expected) => Assert.Equal(expected, Commands.Parse(text));

    // An alias isn't in the list, but the command it stands for says it (so typing it finds that one).
    [Fact]
    public void EachAliasIsNamedByItsCommand()
    {
        foreach (var (alias, command) in Commands.Aliases) {
            Assert.DoesNotContain(Commands.All, c => c.Name == alias);
            Assert.Contains($"/{alias}", Commands.All.Single(c => c.Command == command).Description);
        }
    }

    [Fact]
    public void OnlyCommandsThatTakeTextShowArguments() =>
        Assert.Equal(["compact [focus]", "mcp [reload]"],
            Commands.All.Where(c => c.Arguments.Length > 0).Select(c => $"{c.Name} {c.Arguments}"));

    // The values the "/" list offers after a command are ones it takes.
    [Fact]
    public void ArgumentChoicesAreOnesTheCommandTakes()
    {
        Assert.Equal(["reload"], Commands.Choices["mcp"]);
        foreach (var (name, choices) in Commands.Choices)
            foreach (string choice in choices)
                Assert.NotEqual(Command.Unknown, Commands.Parse($"/{name} {choice}"));
    }

    // /hxt_cache_context is offered only with the HxT Model Engine; the rest always.
    [Fact]
    public void EngineCommandsAreOfferedOnlyWithTheEngine()
    {
        Assert.True(Commands.Offered("hxt_cache_context", new HxtModelEngineConnection()));
        Assert.False(Commands.Offered("hxt_cache_context", new LocalOpenAiConnection()));
        Assert.True(Commands.Offered("help", new LocalOpenAiConnection()));
    }

    [Fact]
    public void EveryCommandParsesFromItsName()
    {
        foreach (var entry in Commands.All)
            Assert.Equal(entry.Command, Commands.Parse("/" + entry.Name));
    }
}

public class ModelPickerTests
{
    private static readonly string[] Models = ["gemma3", "llama3", "qwen3"];

    [Fact]
    public void KnownModelChecksItsRow() => Assert.Equal((1, ""), ModelPicker.Place(Models, "llama3"));

    [Fact]
    public void UnknownModelGoesInTheFreeRow() => Assert.Equal((3, "my-model"), ModelPicker.Place(Models, "my-model"));

    [Fact]
    public void NoModelYetPicksTheFirst() => Assert.Equal((0, ""), ModelPicker.Place(Models, ""));

    [Fact]
    public void NoModelsAndNoneChosenChecksTheFreeRow() => Assert.Equal((0, ""), ModelPicker.Place([], ""));

    [Fact]
    public void PickReadsTheCheckedRow() => Assert.Equal("qwen3", ModelPicker.Pick(Models, 2, "ignored", "old"));

    [Fact]
    public void PickReadsTheFreeRowTrimmed() => Assert.Equal("mine", ModelPicker.Pick(Models, 3, "  mine ", "old"));

    [Theory]
    [InlineData(-1, "x")]
    [InlineData(3, "  ")]
    [InlineData(7, "x")]
    public void PickFallsBackWhenNothingUsable(int index, string custom) =>
        Assert.Equal("old", ModelPicker.Pick(Models, index, custom, "old"));

    [Fact]
    public void PlaceThenPickGivesTheModelBack()
    {
        foreach (string model in new[] { "gemma3", "qwen3", "custom:7b" }) {
            var (index, custom) = ModelPicker.Place(Models, model);
            Assert.Equal(model, ModelPicker.Pick(Models, index, custom, "old"));
        }
    }
}

public class ChatSessionTests
{
    [Fact]
    public async Task AnswerJoinsTheHistory()
    {
        var session = new ChatSession();

        Assert.Equal("Hello!", await Streams.Collect(session.SendAsync(new FakeConnection("Hel", "lo!"), "hi")));

        Assert.Equal([new(ChatRole.User, "hi"), new(ChatRole.Assistant, "Hello!")], session.Messages);
    }

    [Fact]
    public async Task ThinkingIsStreamedAndGoesWithItsMessage()
    {
        var session = new ChatSession();
        var thoughts = new System.Text.StringBuilder();
        var connection = new FakeConnection("Hi") { Thoughts = ["let me ", "think"] };

        Assert.Equal("Hi", await Streams.Collect(session.SendAsync(connection, "hello"), thoughts));

        Assert.Equal("let me think", thoughts.ToString());
        Assert.Equal([new(ChatRole.User, "hello"), new(ChatRole.Assistant, "Hi", Reasoning: "let me think")], session.Messages);
    }

    // Regression: stopped while it only thought, the prompt was dropped (the model never saw it, and
    // Esc couldn't go back to it). It stays, with a note that the answer was stopped.
    [Fact]
    public async Task StoppingWhileOnlyThinkingKeepsThePrompt()
    {
        var session = new ChatSession();
        using var cancel = new CancellationTokenSource();
        var connection = new FakeConnection { Thoughts = ["hmm"], HangAfter = true };
        var added = new List<SessionEntry>();
        session.Added += added.Add;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => {
            await foreach (ChatChunk _ in session.SendAsync(connection, "hi", cancel.Token))
                cancel.Cancel();
        });

        Assert.Equal([new(ChatRole.User, "hi"), new(ChatRole.Assistant, ChatSession.StoppedBeforeAnswering, Reasoning: "hmm")], session.Messages);
        Assert.Equal(2, added.Count);
        // What it thought stays on screen (and in the saved session).
        Assert.Equal("hmm", added[1].Thinking);

        await Streams.Collect(session.SendAsync(new FakeConnection("ok"), "again"));
        Assert.Equal(["hi", ChatSession.StoppedBeforeAnswering, "again", "ok"], session.Messages.Select(m => m.Content));
    }

    [Fact]
    public async Task EachPromptSendsTheWholeConversation()
    {
        var session = new ChatSession();
        var connection = new FakeConnection("ok");

        await Streams.Collect(session.SendAsync(connection, "one"));
        await Streams.Collect(session.SendAsync(connection, "two"));

        Assert.Equal(["one", "ok", "two"], connection.Calls[1].Select(m => m.Content));
        Assert.Equal(4, session.Messages.Count);
    }

    [Fact]
    public async Task FailureLeavesTheHistoryAlone()
    {
        var session = new ChatSession();
        var connection = new FakeConnection("par") { FailWith = new ConnectionException("boom") };

        await Assert.ThrowsAsync<ConnectionException>(() => Streams.Collect(session.SendAsync(connection, "hi")));

        Assert.Empty(session.Messages);
    }

    [Fact]
    public async Task StoppingKeepsThePartialAnswer()
    {
        var session = new ChatSession();
        using var cancel = new CancellationTokenSource();
        var connection = new FakeConnection("half") { HangAfter = true };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => {
            await foreach (ChatChunk _ in session.SendAsync(connection, "hi", cancel.Token))
                cancel.Cancel();
        });

        Assert.Equal([new(ChatRole.User, "hi"), new(ChatRole.Assistant, "half")], session.Messages);
    }

    [Fact]
    public async Task StoppingBeforeAnyTextKeepsThePrompt()
    {
        var session = new ChatSession();
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Streams.Collect(session.SendAsync(new FakeConnection { HangAfter = true }, "hi", cancel.Token)));

        Assert.Equal([new(ChatRole.User, "hi"), new(ChatRole.Assistant, ChatSession.StoppedBeforeAnswering)], session.Messages);
    }

    [Fact]
    public async Task ClearForgetsEverything()
    {
        var session = new ChatSession();
        await Streams.Collect(session.SendAsync(new FakeConnection("x"), "hi"));

        session.Clear();

        Assert.Empty(session.Messages);
    }
}

public sealed class ChatSessionToolTests : IDisposable
{
    private readonly TempWorkspace temp = new TempWorkspace().With("a.txt", "hello\n");
    private readonly ChatSession session;

    public ChatSessionToolTests() => session = new ChatSession(ToolBox.ReadOnly(temp.Workspace), "be useful");

    public void Dispose() => temp.Dispose();

    private static readonly ToolCall ReadA = new("c1", "read_file", "{\"path\":\"a.txt\"}");

    private static async Task<List<ChatChunk>> All(IAsyncEnumerable<ChatChunk> chunks)
    {
        var all = new List<ChatChunk>();
        await foreach (ChatChunk chunk in chunks)
            all.Add(chunk);
        return all;
    }

    [Fact]
    public async Task ToolResultsGoBackForAnotherAnswer()
    {
        var connection = new FakeConnection {
            Script = [
                [ChatChunk.Answer("Let me look."), ChatChunk.ToolUse(ReadA)],
                [ChatChunk.Answer("It says hello.")],
            ],
        };

        List<ChatChunk> chunks = await All(session.SendAsync(connection, "what is in a.txt?"));

        Assert.Equal([ChunkKind.Text, ChunkKind.ToolCall, ChunkKind.ToolResult, ChunkKind.Text], chunks.Select(c => c.Kind));
        Assert.Equal("Read a.txt", chunks[1].Text);
        Assert.Equal("1  hello\n", chunks[2].Result!.Text);
        IReadOnlyList<ChatMessage> second = connection.Calls[1];
        Assert.Equal([ChatRole.System, ChatRole.User, ChatRole.Assistant, ChatRole.Tool], second.Select(m => m.Role));
        Assert.Equal([ReadA], second[2].ToolCalls!);
        Assert.Equal("c1", second[3].ToolCallId);
        Assert.Equal("1  hello\n", second[3].Content);
        Assert.Equal(["read_file", "glob", "grep"], connection.Tools[0]!.Select(t => t.Name));
    }

    [Fact]
    public async Task HistoryKeepsTheToolStepsButNotTheSystemPrompt()
    {
        var connection = new FakeConnection { Script = [[ChatChunk.ToolUse(ReadA)], [ChatChunk.Answer("done")]] };

        await All(session.SendAsync(connection, "go"));

        Assert.Equal([ChatRole.User, ChatRole.Assistant, ChatRole.Tool, ChatRole.Assistant], session.Messages.Select(m => m.Role));
        Assert.Equal("done", session.Messages[^1].Content);
    }

    [Fact]
    public async Task EveryCallOfOneAnswerRunsInOrder()
    {
        var glob = new ToolCall("c2", "glob", "{\"pattern\":\"*.txt\"}");
        var connection = new FakeConnection { Script = [[ChatChunk.ToolUse(ReadA), ChatChunk.ToolUse(glob)], [ChatChunk.Answer("ok")]] };

        List<ChatChunk> chunks = await All(session.SendAsync(connection, "go"));

        Assert.Equal(["c1", "c2", "c1", "c2"], chunks.Where(c => c.Call != null).Select(c => c.Call!.Id));
        Assert.Equal(["c1", "c2"], connection.Calls[1].Where(m => m.Role == ChatRole.Tool).Select(m => m.ToolCallId));
    }

    [Fact]
    public async Task AFailingToolAnswersWithTheError()
    {
        var bad = new ToolCall("c1", "read_file", "{\"path\":\"nope.txt\"}");
        var connection = new FakeConnection { Script = [[ChatChunk.ToolUse(bad)], [ChatChunk.Answer("sorry")]] };

        List<ChatChunk> chunks = await All(session.SendAsync(connection, "go"));

        Assert.False(chunks[1].Result!.Ok);
        Assert.StartsWith("Error:", connection.Calls[1][^1].Content);
    }

    [Fact]
    public async Task TheStepLimitIsTheSessions()
    {
        var connection = new FakeConnection { Script = [[ChatChunk.ToolUse(ReadA)]] };
        session.MaxSteps = 3;

        List<ChatChunk> chunks = await All(session.SendAsync(connection, "go"));

        Assert.Equal(3, connection.Calls.Count);
        Assert.Contains("too many tool steps", chunks[^1].Text);
    }

    [Fact]
    public async Task NoStepLimitGoesOnUntilTheModelIsDone()
    {
        int steps = ChatSession.DefaultMaxSteps + 5;
        var connection = new FakeConnection {
            Script = [.. Enumerable.Repeat<ChatChunk[]>([ChatChunk.ToolUse(ReadA)], steps), [ChatChunk.Answer("done")]],
        };
        session.MaxSteps = 0;

        List<ChatChunk> chunks = await All(session.SendAsync(connection, "go"));

        Assert.Equal(steps + 1, connection.Calls.Count);
        Assert.DoesNotContain(chunks, c => c.Text?.Contains("too many tool steps") == true);
    }

    [Fact]
    public void StepLimitChoicesGoBothWays()
    {
        Assert.Equal(StepLimits.Choices.Length, StepLimits.ChoiceNames().Length);
        Assert.Equal(Array.IndexOf(StepLimits.Choices, 100), StepLimits.Choice(new Settings().ToolSteps));
        Assert.Equal(Array.IndexOf(StepLimits.Choices, 0), StepLimits.Choice(0));
        // A number set by hand in settings.json shows as the closest choice.
        Assert.Equal(Array.IndexOf(StepLimits.Choices, 200), StepLimits.Choice(180));
        Assert.Contains("No limit", StepLimits.ChoiceNames()[Array.IndexOf(StepLimits.Choices, 0)]);
    }

    [Fact]
    public async Task AModelThatNeverStopsIsCutOff()
    {
        var connection = new FakeConnection { Script = [[ChatChunk.ToolUse(ReadA)]] };

        List<ChatChunk> chunks = await All(session.SendAsync(connection, "go"));

        Assert.Equal(ChatSession.DefaultMaxSteps, connection.Calls.Count);
        Assert.Contains("too many tool steps", chunks[^1].Text);
        // The last ask still gets an answer, so the next prompt is a valid request.
        Assert.Equal(ChatRole.Tool, session.Messages[^2].Role);
        Assert.Contains("limit", session.Messages[^2].Content);
    }

    [Fact]
    public async Task StoppingDuringToolsAnswersTheUnrunCalls()
    {
        var glob = new ToolCall("c2", "glob", "{\"pattern\":\"*.txt\"}");
        var connection = new FakeConnection { Script = [[ChatChunk.ToolUse(ReadA), ChatChunk.ToolUse(glob)]] };
        using var cancel = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => {
            await foreach (ChatChunk chunk in session.SendAsync(connection, "go", cancel.Token))
                if (chunk.Kind == ChunkKind.ToolResult)
                    cancel.Cancel();
        });

        Assert.Equal([ChatRole.User, ChatRole.Assistant, ChatRole.Tool, ChatRole.Tool], session.Messages.Select(m => m.Role));
        Assert.Equal("1  hello\n", session.Messages[2].Content);
        Assert.Equal("c2", session.Messages[3].ToolCallId);
        Assert.Contains("stopped by the user", session.Messages[3].Content);
    }

    [Fact]
    public async Task WithoutAToolboxNoToolsAreOfferedOrRun()
    {
        var plain = new ChatSession();
        var connection = new FakeConnection { Script = [[ChatChunk.Answer("hi"), ChatChunk.ToolUse(ReadA)]] };

        List<ChatChunk> chunks = await All(plain.SendAsync(connection, "go"));

        Assert.Null(connection.Tools[0]);
        Assert.Single(connection.Calls);
        Assert.Equal([ChunkKind.Text], chunks.Select(c => c.Kind));
    }
}

public class CtrlSTests
{
    [Theory]
    [InlineData(0x13, 0, true)]
    [InlineData('s', Keys.Ctrl, true)]
    [InlineData('S', Keys.Ctrl, true)]
    [InlineData('s', 0, false)]
    [InlineData('s', Keys.Alt, false)]
    public void CtrlSIsTheControlCharOrSWithCtrl(int key, int modifiers, bool expected) =>
        Assert.Equal(expected, Keys.IsCtrlS(key, modifiers));
}

public class DoubleTapTests
{
    private sealed class ManualTime : TimeProvider
    {
        public long Now { get; set; }
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => Now;
    }

    private readonly ManualTime time = new();

    [Fact]
    public void SecondPressInTimeCounts()
    {
        var tap = new DoubleTap(TimeSpan.FromSeconds(2), time);

        Assert.False(tap.Press());
        time.Now = 1;
        Assert.True(tap.Press());
    }

    [Fact]
    public void LatePressStartsOver()
    {
        var tap = new DoubleTap(TimeSpan.FromSeconds(2), time);

        tap.Press();
        time.Now = 3;
        Assert.False(tap.Press());
        time.Now = 4;
        Assert.True(tap.Press());
    }

    [Fact]
    public void ThirdPressNeedsItsOwnPair()
    {
        var tap = new DoubleTap(TimeSpan.FromSeconds(2), time);

        tap.Press();
        Assert.True(tap.Press());
        Assert.False(tap.Press());
    }
}

public class InputHistoryTests
{
    private static InputHistory With(params string[] sent)
    {
        var history = new InputHistory();
        foreach (string text in sent)
            history.Add(text);
        return history;
    }

    [Fact]
    public void UpWalksBackToTheOldest()
    {
        var history = With("one", "/clear", "three");

        Assert.Equal("three", history.Older(""));
        Assert.Equal("/clear", history.Older("three"));
        Assert.Equal("one", history.Older("/clear"));
        Assert.Null(history.Older("one"));
    }

    [Fact]
    public void DownPastTheNewestGivesBackWhatWasTyped()
    {
        var history = With("one", "two");

        history.Older("draft");
        history.Older("two");
        Assert.Equal("two", history.Newer());
        Assert.Equal("draft", history.Newer());
        Assert.Null(history.Newer());
    }

    [Fact]
    public void DownWithoutWalkingDoesNothing()
    {
        Assert.Null(With("one").Newer());
        Assert.Null(new InputHistory().Older("x"));
    }

    [Fact]
    public void RepeatsAndEmptyTextAreNotKept()
    {
        var history = With("one", "one", "", "two");

        Assert.Equal(["one", "two"], history.Entries);
    }

    [Fact]
    public void AddingStartsTheWalkOver()
    {
        var history = With("one", "two");
        history.Older("");
        history.Older("two");

        history.Add("three");

        Assert.Equal("three", history.Older(""));
    }
}

public class FolderLabelTests
{
    private static readonly string Home = Path.Combine(Path.GetTempPath(), "home");

    [Fact]
    public void FolderUnderHomeStartsWithTilde()
    {
        string folder = Path.Combine(Home, "code", "app");

        Assert.Equal(Path.Combine("~", "code", "app"), FolderLabel.For(folder, Home));
    }

    [Fact]
    public void HomeItselfIsTilde()
    {
        Assert.Equal("~", FolderLabel.For(Home, Home));
    }

    [Fact]
    public void FolderElsewhereStaysFull()
    {
        string folder = Path.Combine(Path.GetTempPath(), "homework");

        Assert.Equal(folder, FolderLabel.For(folder, Home));
    }

    [Fact]
    public void NoHomeKeepsThePath()
    {
        string folder = Path.Combine(Home, "code");

        Assert.Equal(folder, FolderLabel.For(folder, ""));
    }
}
