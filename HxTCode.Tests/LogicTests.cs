using HxTCode.Connections;

namespace HxTCode.Tests;

public class CommandTests
{
    [Theory]
    [InlineData("/settings", Command.Settings)]
    [InlineData("  /Settings  ", Command.Settings)]
    [InlineData("/clear", Command.Clear)]
    [InlineData("/quit", Command.Quit)]
    [InlineData("/nope", Command.Unknown)]
    [InlineData("/", Command.Unknown)]
    [InlineData("hello /settings", Command.None)]
    [InlineData("", Command.None)]
    public void Parse(string text, Command expected) => Assert.Equal(expected, Commands.Parse(text));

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
    public async Task ThinkingIsStreamedButNotKept()
    {
        var session = new ChatSession();
        var thoughts = new System.Text.StringBuilder();
        var connection = new FakeConnection("Hi") { Thoughts = ["let me ", "think"] };

        Assert.Equal("Hi", await Streams.Collect(session.SendAsync(connection, "hello"), thoughts));

        Assert.Equal("let me think", thoughts.ToString());
        Assert.Equal([new(ChatRole.User, "hello"), new(ChatRole.Assistant, "Hi")], session.Messages);
    }

    [Fact]
    public async Task StoppingWhileOnlyThinkingKeepsNothing()
    {
        var session = new ChatSession();
        using var cancel = new CancellationTokenSource();
        var connection = new FakeConnection { Thoughts = ["hmm"], HangAfter = true };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => {
            await foreach (ChatChunk _ in session.SendAsync(connection, "hi", cancel.Token))
                cancel.Cancel();
        });

        Assert.Empty(session.Messages);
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
    public async Task StoppingBeforeAnyTextKeepsNothing()
    {
        var session = new ChatSession();
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Streams.Collect(session.SendAsync(new FakeConnection { HangAfter = true }, "hi", cancel.Token)));

        Assert.Empty(session.Messages);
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
