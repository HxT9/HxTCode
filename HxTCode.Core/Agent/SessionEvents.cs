using System.Text.Json;
using System.Text.Json.Serialization;
using HxTCode.Connections;
using HxTCode.Tools;

namespace HxTCode.Agent;

// Everything that happens in an AgentSession, in order: a UI draws these (and a late one catches up
// on them). Seq counts them, from 1. As JSON (SessionJson), "type" says which one it is.
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(SessionReset), "sessionReset")]
[JsonDerivedType(typeof(EntryAdded), "entryAdded")]
[JsonDerivedType(typeof(PromptSent), "promptSent")]
[JsonDerivedType(typeof(PathsAttached), "pathsAttached")]
[JsonDerivedType(typeof(AnswerStarted), "answerStarted")]
[JsonDerivedType(typeof(AnswerChunk), "answerChunk")]
[JsonDerivedType(typeof(AnswerEnded), "answerEnded")]
[JsonDerivedType(typeof(ToolPrinted), "toolPrinted")]
[JsonDerivedType(typeof(ToolRunning), "toolRunning")]
[JsonDerivedType(typeof(Working), "working")]
[JsonDerivedType(typeof(WorkStarted), "workStarted")]
[JsonDerivedType(typeof(WorkEnded), "workEnded")]
[JsonDerivedType(typeof(UsageChanged), "usageChanged")]
[JsonDerivedType(typeof(MessageQueued), "messageQueued")]
[JsonDerivedType(typeof(QueuedTakenBack), "queuedTakenBack")]
[JsonDerivedType(typeof(QueueCleared), "queueCleared")]
[JsonDerivedType(typeof(PromptReturned), "promptReturned")]
[JsonDerivedType(typeof(ShellStarted), "shellStarted")]
[JsonDerivedType(typeof(ShellPrinted), "shellPrinted")]
[JsonDerivedType(typeof(ShellNote), "shellNote")]
[JsonDerivedType(typeof(ShellEnded), "shellEnded")]
[JsonDerivedType(typeof(FolderChanged), "folderChanged")]
[JsonDerivedType(typeof(Compacted), "compacted")]
[JsonDerivedType(typeof(SummaryWriting), "summary-writing")]
[JsonDerivedType(typeof(TodosChanged), "todosChanged")]
[JsonDerivedType(typeof(PlanModeChanged), "planModeChanged")]
[JsonDerivedType(typeof(QuestionAsked), "questionAsked")]
[JsonDerivedType(typeof(QuestionClosed), "questionClosed")]
[JsonDerivedType(typeof(Notice), "notice")]
public abstract record SessionEvent
{
    [JsonInclude]
    public long Seq { get; internal set; }
}

// A new conversation on screen: after /clear (empty), a resume, a rewind. Entries are drawn as saved.
public sealed record SessionReset(string SessionId, IReadOnlyList<SessionEntry> Entries) : SessionEvent;

// A message for the conversation, as saved (for going back to it, or drawing it again).
public sealed record EntryAdded(SessionEntry Entry) : SessionEvent;

// The user's prompt, before the answer to it; then the files and folders its @mentions attached.
public sealed record PromptSent(string Text) : SessionEvent;

public sealed record PathsAttached(IReadOnlyList<AttachedPath> Paths) : SessionEvent;

public sealed record AttachedPath(string Path, string Summary);

// The model's answer starts (Prompt: to a prompt; else to the events waiting); its pieces as they
// come; and how it ended.
public sealed record AnswerStarted(string Model, bool Prompt) : SessionEvent;

public sealed record AnswerChunk(ChatChunk Chunk) : SessionEvent;

public sealed record AnswerEnded(bool Stopped, string? Error) : SessionEvent;

// What a running tool printed, by its call's id (a subagent's tools too).
public sealed record ToolPrinted(string CallId, string Piece) : SessionEvent;

// A command the model waits for began to run (asked and allowed by now), by its call's id.
public sealed record ToolRunning(string CallId) : SessionEvent;

// Something runs for the user (Label: "Processing...", "Compacting...", "Running..."), or nothing (null).
public sealed record Working(string? Label) : SessionEvent;

// The user waits on the model (Started), or the model on the user: done, failed, a question, a
// "!command" done. A stop with Esc ends nothing: the user is right there.
public sealed record WorkStarted : SessionEvent;

public sealed record WorkEnded(TurnEnd End) : SessionEvent;

public sealed record UsageChanged(ChatUsage Usage) : SessionEvent;

// A message that waits for the model's next step; the newest one taken back to the prompt; all of
// them gone (sent, or Returned: back in the prompt to send again).
public sealed record MessageQueued(string Text) : SessionEvent;

public sealed record QueuedTakenBack(string Text) : SessionEvent;

public sealed record QueueCleared(string? Returned) : SessionEvent;

// Back in the prompt (a prompt whose compaction was stopped, the message rewound to).
public sealed record PromptReturned(string Text) : SessionEvent;

// A "!command": its line, its output, notes under it (exit code, moved...), its end.
public sealed record ShellStarted(string Command, bool Background) : SessionEvent;

public sealed record ShellPrinted(string Piece) : SessionEvent;

public sealed record ShellNote(string Text, Tone Tone) : SessionEvent;

public sealed record ShellEnded : SessionEvent;

// Where the next "!command" runs.
public sealed record FolderChanged(string Folder) : SessionEvent;

// /compact (or auto-compact) done: the summary the model goes on from.
public sealed record Compacted(string Summary) : SessionEvent;

// A piece of the summary while the model writes it (before Compacted, or a stop or an error).
public sealed record SummaryWriting(string Piece) : SessionEvent;

// A session's kept events. The pieces of what the model is writing (a tool call, a summary) stay only
// until what they make comes whole: a UI that attaches later gets that, not every piece again.
public sealed class EventLog
{
    private readonly List<SessionEvent> events = [];
    // Where the first piece still kept is (-1: none).
    private int writingFrom = -1;

    public IReadOnlyList<SessionEvent> All => events;

    public static bool Writing(SessionEvent e) => e is SummaryWriting or AnswerChunk { Chunk.Kind: ChunkKind.ToolWriting };

    private static bool EndsWriting(SessionEvent e) =>
        e is Compacted or AnswerEnded or Working { Label: null } or AnswerChunk { Chunk.Kind: ChunkKind.ToolCall };

    public void Add(SessionEvent e)
    {
        if (writingFrom >= 0 && EndsWriting(e)) {
            int kept = writingFrom;
            for (int i = writingFrom; i < events.Count; ++i)
                if (!Writing(events[i]))
                    events[kept++] = events[i];
            events.RemoveRange(kept, events.Count - kept);
            writingFrom = -1;
        }
        if (writingFrom < 0 && Writing(e))
            writingFrom = events.Count;
        events.Add(e);
    }

    public void Clear()
    {
        events.Clear();
        writingFrom = -1;
    }
}

public sealed record TodosChanged(IReadOnlyList<TodoItem> Items, bool TurnOver) : SessionEvent;

public sealed record PlanModeChanged(bool On) : SessionEvent;

// A question for the user (any UI may answer: the first answer counts), and its end (answered,
// or taken away when the answer was stopped).
public sealed record QuestionAsked(int Id, string Title, IReadOnlyList<string> Rows, QuestionDetails? Details, string? Plan) : SessionEvent;

public sealed record QuestionClosed(int Id) : SessionEvent;

// What shows above a question: a title, a path in bold, then lines.
public sealed record QuestionDetails(string Title, string Path, IReadOnlyList<DetailLine> Lines);

public sealed record DetailLine(string Text, Tone Tone);

// How a line looks; each UI has its colors for these.
public enum Tone { Plain, Dim, Added, Removed, Command, Error }

// A short note for the user (a toast in the CLI).
public sealed record Notice(string Text, Tone Tone = Tone.Plain, int Millis = 2000) : SessionEvent;

// Events as JSON, for a UI on the other side of a connection.
public static class SessionJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) {
        Converters = { new JsonStringEnumConverter() },
    };

    public static string Write(SessionEvent e) => JsonSerializer.Serialize(e, Options);

    public static SessionEvent Read(string json) =>
        JsonSerializer.Deserialize<SessionEvent>(json, Options) ?? throw new JsonException("No event.");
}
