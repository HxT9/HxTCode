using HxTCode.Connections;
using HxTCode.Tools;

namespace HxTCode.Agent;

// Everything that happens in an AgentSession, in order: a UI draws these (and a late one catches up
// on them). Seq counts them, from 1.
public abstract record SessionEvent
{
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
