using System.Runtime.CompilerServices;
using System.Text;
using HxTCode.Connections;
using HxTCode.Tools;

namespace HxTCode;

// The conversation so far, sent whole with every new prompt. With a toolbox, the model may use
// tools: each answer that asks for some gets them run, and the results go back for another answer,
// until one answer asks for none.
public sealed class ChatSession(ToolBox? tools = null, string? systemPrompt = null)
{
    // One prompt can't keep the model busy forever.
    public const int MaxSteps = 25;

    private readonly List<ChatMessage> messages = [];

    public IReadOnlyList<ChatMessage> Messages => messages;

    public void Clear() => messages.Clear();

    // Streams the answer to `prompt`, tool calls and their results included. The prompt and whatever
    // came of it (even a partial answer, when stopped) join the history; a failed request leaves the
    // history as it was. The model's thinking is shown, never sent back.
    public async IAsyncEnumerable<ChatChunk> SendAsync(IConnection connection, string prompt,
        [EnumeratorCancellation] CancellationToken cancel = default)
    {
        var turn = new List<ChatMessage> { new(ChatRole.User, prompt) };
        var answer = new StringBuilder();
        var calls = new List<ToolCall>();
        bool keep = false;
        try {
            for (int step = 0; ; ++step) {
                answer.Clear();
                calls.Clear();
                await foreach (ChatChunk chunk in connection.ChatAsync(Request(turn), tools?.Specs, cancel)) {
                    if (chunk.Kind == ChunkKind.Text)
                        answer.Append(chunk.Text);
                    if (chunk.Kind == ChunkKind.ToolCall && tools != null && chunk.Call is { } call) {
                        calls.Add(call);
                        yield return ChatChunk.ToolUse(call, tools.Title(call));
                    }
                    else if (chunk.Kind != ChunkKind.ToolCall)
                        yield return chunk;
                }
                turn.Add(new ChatMessage(ChatRole.Assistant, answer.ToString(), calls.Count > 0 ? calls.ToList() : null));
                answer.Clear();
                if (calls.Count == 0 || tools == null)
                    break;
                if (step + 1 >= MaxSteps) {
                    AnswerUnrun(turn, $"Not run: the {MaxSteps} tool step limit for one prompt was reached.");
                    const string limit = "\n\n(stopped: too many tool steps for one prompt)";
                    turn.Add(new ChatMessage(ChatRole.Assistant, limit.Trim()));
                    yield return ChatChunk.Answer(limit);
                    break;
                }
                foreach (ToolCall call in calls) {
                    ToolResult result = await tools.RunAsync(call, cancel);
                    turn.Add(new ChatMessage(ChatRole.Tool, result.Text, ToolCallId: call.Id));
                    yield return ChatChunk.ToolDone(call, result);
                }
            }
            keep = true;
        }
        finally {
            if (!keep && cancel.IsCancellationRequested) {
                // Keep what was said before the stop, so the next prompt can go on from there.
                if (answer.Length > 0)
                    turn.Add(new ChatMessage(ChatRole.Assistant, answer.ToString()));
                AnswerUnrun(turn, "Not run: stopped by the user.");
                keep = turn.Count > 1;
            }
            if (keep)
                messages.AddRange(turn);
        }
    }

    // Every tool call needs an answer, or the server refuses the next request.
    private static void AnswerUnrun(List<ChatMessage> turn, string why)
    {
        int ask = turn.FindLastIndex(m => m.ToolCalls != null);
        if (ask < 0)
            return;
        var answered = turn.Skip(ask + 1).Select(m => m.ToolCallId).ToHashSet();
        foreach (ToolCall call in turn[ask].ToolCalls!)
            if (!answered.Contains(call.Id))
                turn.Add(new ChatMessage(ChatRole.Tool, why, ToolCallId: call.Id));
    }

    private List<ChatMessage> Request(List<ChatMessage> turn)
    {
        var request = new List<ChatMessage>(messages.Count + turn.Count + 1);
        if (!string.IsNullOrEmpty(systemPrompt))
            request.Add(new ChatMessage(ChatRole.System, systemPrompt));
        request.AddRange(messages);
        request.AddRange(turn);
        return request;
    }
}
