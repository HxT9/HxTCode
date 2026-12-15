using HxTCode.Connections;

namespace HxTCode.Ui;

// What a reply looks like on screen: thinking boxes and answer text, one piece after another.
internal interface IReplyView
{
    void BeginThought();
    void AppendThought(string text);
    void EndThought(TimeSpan took);
    void BeginText();
    void AppendText(string text);
    // A styled line in the answer text (stopped, an error).
    void AppendNote(string text, int color, int attrs);
    // A card for a tool the model asked for, then filled in once the tool has run.
    void BeginTool(ToolCall call, string title);
    void EndTool(ToolCall call, ToolResult result);
    // How a long tool (a subagent) is getting on, while it runs.
    void ToolStatus(ToolCall call, string status);
    // A piece of a tool call the model is writing (`call` has its name); BeginTool follows with the whole call.
    void ToolWriting(ToolCall call, string piece);
}

// Turns a streamed reply into pieces in the order they came: every thinking phase gets its own box,
// every stretch of answer its own text, every tool call its own card. Blank lines at a piece's edges are dropped, so the pieces
// sit tight; a phase that is only blank lines shows nothing.
internal sealed class ReplyStream(IReplyView view, TimeProvider? time = null)
{
    private readonly TimeProvider time = time ?? TimeProvider.System;
    // The piece being filled, null between pieces.
    private ChunkKind? current;
    // False until the piece has shown something.
    private bool begun;
    // Trailing line breaks, kept back until more text shows they're not the piece's end.
    private string held = "";
    private long thinkingSince;

    public void Add(ChatChunk chunk)
    {
        if (chunk is { Kind: ChunkKind.ToolStatus, Call: { } running }) {
            // Subagents report while other things show: it doesn't end the piece being filled.
            view.ToolStatus(running, chunk.Text);
            return;
        }
        if (chunk is { Kind: ChunkKind.ToolWriting, Call: { } writing }) {
            Close();
            view.ToolWriting(writing, chunk.Text);
            return;
        }
        if (chunk.Call is { } call && chunk.Kind is ChunkKind.ToolCall or ChunkKind.ToolResult) {
            Close();
            if (chunk.Kind == ChunkKind.ToolCall)
                view.BeginTool(call, chunk.Text.Length > 0 ? chunk.Text : call.Name);
            else if (chunk.Result is { } result)
                view.EndTool(call, result);
            return;
        }
        if (current != chunk.Kind) {
            Close();
            current = chunk.Kind;
            if (chunk.Kind == ChunkKind.Reasoning)
                thinkingSince = time.GetTimestamp();
        }

        string text = held + chunk.Text;
        if (!begun)
            text = text.TrimStart('\r', '\n');
        int end = text.Length;
        while (end > 0 && (text[end - 1] == '\n' || text[end - 1] == '\r'))
            --end;
        held = text[end..];
        text = text[..end];
        if (text.Length == 0)
            return;

        if (!begun) {
            begun = true;
            if (chunk.Kind == ChunkKind.Reasoning)
                view.BeginThought();
            else
                view.BeginText();
        }
        if (chunk.Kind == ChunkKind.Reasoning)
            view.AppendThought(text);
        else
            view.AppendText(text);
    }

    public void Note(string text, int color, int attrs)
    {
        if (current != ChunkKind.Text)
            Close();
        current = ChunkKind.Text;
        held = "";
        if (!begun) {
            begun = true;
            view.BeginText();
            text = text.TrimStart('\r', '\n');
        }
        view.AppendNote(text, color, attrs);
    }

    // The stream ended: an open thinking box gets its time.
    public void Finish() => Close();

    private void Close()
    {
        if (current == ChunkKind.Reasoning && begun)
            view.EndThought(time.GetElapsedTime(thinkingSince));
        current = null;
        begun = false;
        held = "";
    }
}
