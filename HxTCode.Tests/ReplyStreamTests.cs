using HxTCode.Connections;
using HxTCode.Ui;

namespace HxTCode.Tests;

public class ReplyStreamTests
{
    // Writes down every call as a short line.
    private sealed class RecordingView : IReplyView
    {
        public List<string> Calls { get; } = [];

        public void BeginThought() => Calls.Add("think{");
        public void AppendThought(string text) => Calls.Add("t:" + text);
        public void EndThought(TimeSpan took) => Calls.Add($"}}{took.TotalSeconds}s");
        public void BeginText() => Calls.Add("text{");
        public void AppendText(string text) => Calls.Add("a:" + text);
        public void AppendNote(string text, int color, int attrs) => Calls.Add("note:" + text);
    }

    private sealed class ManualTime : TimeProvider
    {
        public long Now { get; set; }
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => Now;
    }

    private readonly RecordingView view = new();
    private readonly ManualTime time = new();

    private ReplyStream Stream() => new(view, time);

    [Fact]
    public void EachThinkingPhaseGetsItsOwnBoxInOrder()
    {
        var stream = Stream();

        stream.Add(ChatChunk.Thought("plan"));
        time.Now = 3;
        stream.Add(ChatChunk.Answer("Let me check."));
        stream.Add(ChatChunk.Thought("found"));
        time.Now = 5;
        stream.Add(ChatChunk.Answer("Line 12."));
        stream.Finish();

        Assert.Equal(["think{", "t:plan", "}3s", "text{", "a:Let me check.", "think{", "t:found", "}2s", "text{", "a:Line 12."], view.Calls);
    }

    [Fact]
    public void ThinkingStillOpenAtTheEndGetsItsTime()
    {
        var stream = Stream();
        stream.Add(ChatChunk.Thought("hmm"));
        time.Now = 4;

        stream.Finish();

        Assert.Equal(["think{", "t:hmm", "}4s"], view.Calls);
    }

    [Fact]
    public void PiecesOfOnePhaseShareOneBox()
    {
        var stream = Stream();

        stream.Add(ChatChunk.Thought("a "));
        stream.Add(ChatChunk.Thought("b"));
        stream.Add(ChatChunk.Answer("x"));
        stream.Add(ChatChunk.Answer("y"));

        Assert.Equal(["think{", "t:a ", "t:b", "}0s", "text{", "a:x", "a:y"], view.Calls);
    }

    [Fact]
    public void BlankLinesAtThePiecesEdgesAreDropped()
    {
        var stream = Stream();

        stream.Add(ChatChunk.Thought("\n\nplan\n"));
        stream.Add(ChatChunk.Answer("\n\n"));
        stream.Add(ChatChunk.Answer("Hi\n\n"));
        stream.Add(ChatChunk.Thought("again"));

        Assert.Equal(["think{", "t:plan", "}0s", "text{", "a:Hi", "think{", "t:again"], view.Calls);
    }

    [Fact]
    public void LineBreaksInsideAPieceStay()
    {
        var stream = Stream();

        stream.Add(ChatChunk.Answer("one\n\n"));
        stream.Add(ChatChunk.Answer("two"));

        Assert.Equal(["text{", "a:one", "a:\n\ntwo"], view.Calls);
    }

    [Fact]
    public void BlankOnlyPhaseShowsNothing()
    {
        var stream = Stream();

        stream.Add(ChatChunk.Answer("\n\n"));
        stream.Add(ChatChunk.Thought("plan"));

        Assert.Equal(["think{", "t:plan"], view.Calls);
    }

    [Fact]
    public void NoteGoesAfterTheAnswerText()
    {
        var stream = Stream();
        stream.Add(ChatChunk.Answer("half"));

        stream.Note("\n(stopped)", 0, 0);

        Assert.Equal(["text{", "a:half", "note:\n(stopped)"], view.Calls);
    }

    [Fact]
    public void NoteWhileThinkingClosesTheBoxAndStartsText()
    {
        var stream = Stream();
        stream.Add(ChatChunk.Thought("hmm"));
        time.Now = 2;

        stream.Note("\n(stopped)", 0, 0);

        Assert.Equal(["think{", "t:hmm", "}2s", "text{", "note:(stopped)"], view.Calls);
    }
}
