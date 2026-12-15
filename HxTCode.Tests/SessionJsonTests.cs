using HxTCode.Agent;
using HxTCode.Connections;
using HxTCode.Tools;

namespace HxTCode.Tests;

// Events go to other UIs as JSON: each kind comes back the same.
public class SessionJsonTests
{
    private static readonly ToolCall Call = new("c1", "run_command", "{\"command\":\"ls\"}");

    private static readonly SessionEntry Entry = new(new ChatMessage(ChatRole.Assistant, "ok", [Call]), Thinking: "hmm", ThoughtSeconds: 2,
        Result: new ToolResult("out", "1 line", true), Shell: new ShellRun("ls", "a\nb", 1, "C:\\p", "C:\\p\\sub"), Typed: "typed");

    public static TheoryData<SessionEvent> All() => [
        new SessionReset("s1", [Entry]),
        new EntryAdded(Entry),
        new PromptSent("hi"),
        new PathsAttached([new AttachedPath("a.cs", "10 lines")]),
        new AnswerStarted("model", true),
        new AnswerChunk(ChatChunk.Answer("text")),
        new AnswerChunk(ChatChunk.ToolUse(Call, "Run ls")),
        new AnswerChunk(ChatChunk.ToolDone(Call, new ToolResult("out", "done", false))),
        new AnswerChunk(ChatChunk.Usage(new ChatStats(10, 2, 5, 100.5, 20))),
        new AnswerEnded(true, "broke"),
        new ToolPrinted("c1", "line\n"),
        new ToolRunning("c1"),
        new Working("Processing..."),
        new Working(null),
        new WorkStarted(),
        new WorkEnded(TurnEnd.Asking),
        new UsageChanged(new ChatUsage(1, 2, 3, 4, new ChatStats(1, 0, 1))),
        new MessageQueued("later"),
        new QueuedTakenBack("later"),
        new QueueCleared(null),
        new PromptReturned("again"),
        new ShellStarted("ls", false),
        new ShellPrinted("a\n"),
        new ShellNote("exit code 1", Tone.Error),
        new ShellEnded(),
        new FolderChanged("C:\\p"),
        new Compacted("summary"),
        new SummaryWriting("## Goals"),
        new TodosChanged([new TodoItem("do it", TodoStatus.InProgress)], true),
        new PlanModeChanged(true),
        new QuestionAsked(3, "Run this command?", ["Yes", "No"], new QuestionDetails("Run", "C:\\p", [new DetailLine("$ ls", Tone.Command)]), "plan"),
        new QuestionClosed(3),
        new Notice("hello", Tone.Dim, 1500),
    ];

    [Theory]
    [MemberData(nameof(All))]
    public void EachEventComesBackTheSame(SessionEvent e)
    {
        e.Seq = 42;
        string json = SessionJson.Write(e);

        SessionEvent back = SessionJson.Read(json);

        Assert.IsType(e.GetType(), back);
        Assert.Equal(42, back.Seq);
        Assert.Equal(json, SessionJson.Write(back));
    }

    [Fact]
    public void EveryKindIsCovered()
    {
        var kinds = typeof(SessionEvent).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(SessionEvent))).ToHashSet();

        Assert.Equal(kinds, All().Cast<object[]>().Select(row => row[0].GetType()).ToHashSet());
    }

    [Fact]
    public void TheKindIsNamed() =>
        Assert.Contains("\"type\":\"promptSent\"", SessionJson.Write(new PromptSent("hi")));
}
