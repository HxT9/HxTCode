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
        public void BeginTool(ToolCall call, string title) => Calls.Add($"tool{{{call.Id}:{title}");
        public void EndTool(ToolCall call, ToolResult result) => Calls.Add($"}}{call.Id}:{result.Summary}");
        public void ToolStatus(ToolCall call, string status) => Calls.Add($"~{call.Id}:{status}");
        public void ToolWriting(ToolCall call, string piece) => Calls.Add($"w:{call.Name}:{piece}");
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

    [Fact]
    public void ToolCardsSitBetweenThePiecesAndCloseTheThinkingBox()
    {
        var stream = Stream();
        var call = new ToolCall("c1", "read_file", "{}");

        stream.Add(ChatChunk.Thought("look at it"));
        time.Now = 2;
        stream.Add(ChatChunk.ToolUse(call, "Read a.cs"));
        stream.Add(ChatChunk.ToolDone(call, new ToolResult("1  x", "1 line", true)));
        stream.Add(ChatChunk.Answer("It has one line."));

        Assert.Equal(["think{", "t:look at it", "}2s", "tool{c1:Read a.cs", "}c1:1 line", "text{", "a:It has one line."], view.Calls);
    }

    [Fact]
    public void TextBeforeAndAfterAToolAreTwoPieces()
    {
        var stream = Stream();
        var call = new ToolCall("c1", "glob", "{}");

        stream.Add(ChatChunk.Answer("Let me look."));
        stream.Add(ChatChunk.ToolUse(call));
        stream.Add(ChatChunk.Answer("Found it."));

        Assert.Equal(["text{", "a:Let me look.", "tool{c1:glob", "text{", "a:Found it."], view.Calls);
    }

    [Fact]
    public void ASubagentsStatusGoesToItsCardAndEndsNoPiece()
    {
        var stream = Stream();
        var call = new ToolCall("c1", "agent", "{}");

        stream.Add(ChatChunk.Answer("Sending a helper."));
        stream.Add(ChatChunk.ToolUse(call, "Explore agent: find X"));
        stream.Add(ChatChunk.Status(call, "Read a.cs · 1 tool use · 0 tokens · 1s"));
        stream.Add(ChatChunk.ToolDone(call, new ToolResult("found", "1 tool use", true)));

        Assert.Equal(["text{", "a:Sending a helper.", "tool{c1:Explore agent: find X", "~c1:Read a.cs · 1 tool use · 0 tokens · 1s",
            "}c1:1 tool use"], view.Calls);
    }
}
