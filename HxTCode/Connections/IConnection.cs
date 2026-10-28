using System.Text.Json.Serialization;

namespace HxTCode.Connections;

public enum ChatRole { System, User, Assistant }

public sealed record ChatMessage(ChatRole Role, string Content);

// Answer text, or the model thinking out loud before it answers.
public enum ChunkKind { Text, Reasoning }

public readonly record struct ChatChunk(ChunkKind Kind, string Text)
{
    public static ChatChunk Answer(string text) => new(ChunkKind.Text, text);
    public static ChatChunk Thought(string text) => new(ChunkKind.Reasoning, text);
}

// Where the model lives. Settings keep one; the chat talks to it.
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(LocalOpenAiConnection), LocalOpenAiConnection.TypeName)]
public interface IConnection
{
    // Shown in the settings ("OpenAI-compatible").
    [JsonIgnore]
    string DisplayType { get; }

    // Model names the server offers.
    Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken cancel = default);

    // The answer to the conversation so far, piece by piece as it streams in.
    IAsyncEnumerable<ChatChunk> ChatAsync(IReadOnlyList<ChatMessage> messages, CancellationToken cancel = default);
}
