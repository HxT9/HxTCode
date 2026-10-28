using System.Text.Json.Serialization;

namespace HxTCode.Connections;

public enum ChatRole { System, User, Assistant }

public sealed record ChatMessage(ChatRole Role, string Content);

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
    IAsyncEnumerable<string> ChatAsync(IReadOnlyList<ChatMessage> messages, CancellationToken cancel = default);
}
