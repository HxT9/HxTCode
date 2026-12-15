using HxTCode.Agent;
using HxTCode.Connections;
using HxTCode.Ui;

namespace HxTCode.Tests;

// What the model writes (a tool call, a summary) shows while it's written.
public class WritingTests
{
    [Fact]
    public void EscapesAreUndoneAlsoWhenSplitBetweenPieces()
    {
        var unescaper = new ToolCards.Unescaper();

        string text = unescaper.Feed("{\"content\":\"a\\") + unescaper.Feed("nb \\\"q\\\" c:\\\\d\\u00e9\"}");

        Assert.Equal("{\"content\":\"a\nb \"q\" c:\\d\\u00e9\"}", text);
    }

    // A screen that attaches later gets the call or the summary, not every piece again.
    [Fact]
    public void TheLogDropsThePiecesOnceTheWholeComes()
    {
        var log = new EventLog();
        var call = new ToolCall("c1", "write_file", "{}");
        log.Add(new PromptSent("hi"));
        log.Add(new AnswerChunk(ChatChunk.Writing(new ToolCall("writing_0", "write_file", ""), "{\"pa")));
        log.Add(new AnswerChunk(ChatChunk.Answer("text meanwhile")));
        log.Add(new AnswerChunk(ChatChunk.Writing(new ToolCall("writing_0", "write_file", ""), "th\"}")));
        Assert.Equal(4, log.All.Count);

        log.Add(new AnswerChunk(ChatChunk.ToolUse(call)));

        Assert.Equal(3, log.All.Count);
        Assert.DoesNotContain(log.All, EventLog.Writing);

        log.Add(new SummaryWriting("## Goals"));
        log.Add(new Compacted("## Goals"));
        Assert.DoesNotContain(log.All, EventLog.Writing);
        Assert.Equal(4, log.All.Count);
    }

    [Fact]
    public void AToolCallBeingWrittenGoesToTheViewAndEndsTheTextBefore()
    {
        var calls = new List<string>();
        var view = new Recording(calls);
        var stream = new ReplyStream(view);

        stream.Add(ChatChunk.Answer("Writing it."));
        stream.Add(ChatChunk.Writing(new ToolCall("writing_0", "write_file", ""), "{\"path\""));
        stream.Add(ChatChunk.ToolUse(new ToolCall("c1", "write_file", "{}"), "Write a.cs"));

        Assert.Equal(["text", "a:Writing it.", "w:write_file:{\"path\"", "tool:Write a.cs"], calls);
    }

    private sealed class Recording(List<string> calls) : IReplyView
    {
        public void BeginThought() => calls.Add("think");
        public void AppendThought(string text) => calls.Add("t:" + text);
        public void EndThought(TimeSpan took) => calls.Add("thought");
        public void BeginText() => calls.Add("text");
        public void AppendText(string text) => calls.Add("a:" + text);
        public void AppendNote(string text, int color, int attrs) => calls.Add("note:" + text);
        public void BeginTool(ToolCall call, string title) => calls.Add("tool:" + title);
        public void EndTool(ToolCall call, ToolResult result) => calls.Add("done");
        public void ToolStatus(ToolCall call, string status) => calls.Add("~" + status);
        public void ToolWriting(ToolCall call, string piece) => calls.Add($"w:{call.Name}:{piece}");
    }
}
