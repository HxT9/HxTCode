using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace HxTCode.Connections;

public enum ChatRole { System, User, Assistant, Tool }

// An assistant message may ask for tools; a tool message answers one of those asks by its id.
// A user message may carry pictures, read from disk each time it's sent.
// An assistant message's Reasoning is the thinking it came with, sent back with it (the template keeps or
// drops it). Not serialized: the session keeps it as the entry's Thinking.
public sealed record ChatMessage(ChatRole Role, string Content, IReadOnlyList<ToolCall>? ToolCalls = null, string? ToolCallId = null,
    IReadOnlyList<ChatImage>? Images = null, [property: System.Text.Json.Serialization.JsonIgnore] string? Reasoning = null);

// A picture on disk and its type ("image/png").
public sealed record ChatImage(string Path, string MediaType);

// The model asking to run a tool. Arguments is the raw JSON the model wrote.
public sealed record ToolCall(string Id, string Name, string Arguments);

// What a tool hands back: the text for the model, a few words for the screen.
public sealed record ToolResult(string Text, string Summary, bool Ok);

// A tool the model may call: its name, what it does, and a JSON schema for its arguments.
public sealed record ToolSpec(string Name, string Description, JsonObject Parameters);

// What the server said about a request so far: the prompt's tokens (cached ones included), the
// answer's, and how fast each went (0 when it doesn't say). Reading: while the prompt is still read, how far.
// OutputPerSecondNow: the writing speed over the last moments (HxT Model Engine), OutputPerSecond the average.
public sealed record ChatStats(int PromptTokens, int CachedTokens, int OutputTokens, double PromptPerSecond = 0, double OutputPerSecond = 0,
    PromptRead? Reading = null, double OutputPerSecondNow = 0);

// The prompt's tokens done so far (the cached ones included) of all of them.
public sealed record PromptRead(int Processed, int Total);

// Answer text, the model thinking out loud, a tool call, what a tool answered, the request's stats,
// or an event that joined the turn, or a message the user typed while the answer ran, now joined in (Steer),
// or how a long tool (a subagent) is getting on.
// ToolWriting: a piece of a tool call's arguments while the model writes them (Call has its name);
// the whole call comes after as a ToolCall.
// Summary, Compacted, CompactFailed: a compaction between two tool steps (ChatSession.CompactDue).
public enum ChunkKind { Text, Reasoning, ToolCall, ToolResult, Stats, Event, Steer, ToolStatus, ToolWriting, Summary, Compacted, CompactFailed }

// For a tool call, Text is a short title ("Read App.cs"); for a tool result, it is the tool's text;
// for a tool status, a line about how it's going.
public readonly record struct ChatChunk(ChunkKind Kind, string Text, ToolCall? Call = null, ToolResult? Result = null, ChatStats? Stats = null)
{
    public static ChatChunk Usage(ChatStats stats) => new(ChunkKind.Stats, "", Stats: stats);
    public static ChatChunk Answer(string text) => new(ChunkKind.Text, text);
    public static ChatChunk Thought(string text) => new(ChunkKind.Reasoning, text);
    public static ChatChunk ToolUse(ToolCall call, string title = "") => new(ChunkKind.ToolCall, title, call);
    public static ChatChunk ToolDone(ToolCall call, ToolResult result) => new(ChunkKind.ToolResult, result.Text, call, result);
    // Something that happened (a monitor saw output), joining the conversation as a message.
    public static ChatChunk Happened(string text) => new(ChunkKind.Event, text);

    public static ChatChunk Steered(string text) => new(ChunkKind.Steer, text);

    public static ChatChunk Status(ToolCall call, string text) => new(ChunkKind.ToolStatus, text, call);

    // `call`: its id while it's written, its name, no arguments yet.
    public static ChatChunk Writing(ToolCall call, string piece) => new(ChunkKind.ToolWriting, piece, call);
}

// Where the model lives. Settings keep one; the chat talks to it.
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(LocalOpenAiConnection), LocalOpenAiConnection.TypeName)]
[JsonDerivedType(typeof(OpenRouterConnection), OpenRouterConnection.TypeName)]
[JsonDerivedType(typeof(HxtModelEngineConnection), HxtModelEngineConnection.TypeName)]
public interface IConnection
{
    // Shown in the settings ("OpenAI-compatible").
    [JsonIgnore]
    string DisplayType { get; }

    // Model names the server offers.
    Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken cancel = default);

    // The answer to the conversation so far, piece by piece as it streams in. When `tools` are given
    // the model may ask for them: each ask comes as one ToolCall chunk once it has fully arrived.
    IAsyncEnumerable<ChatChunk> ChatAsync(IReadOnlyList<ChatMessage> messages, IReadOnlyList<ToolSpec>? tools = null,
        CancellationToken cancel = default);

    // The same, as part of `conversation` (the session's id): a server that keeps each chat's cache by its
    // name (HxT Model Engine) is told it; the others don't need it.
    IAsyncEnumerable<ChatChunk> ChatAsync(IReadOnlyList<ChatMessage> messages, IReadOnlyList<ToolSpec>? tools, string? conversation,
        CancellationToken cancel = default) => ChatAsync(messages, tools, cancel);

    // How many tokens the model's context holds, when the server says.
    Task<int?> ContextSizeAsync(CancellationToken cancel = default) => Task.FromResult<int?>(null);
}
