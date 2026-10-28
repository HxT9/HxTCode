using System.Runtime.CompilerServices;
using System.Text;
using HxTCode.Connections;

namespace HxTCode;

// The conversation so far, sent whole with every new prompt.
public sealed class ChatSession
{
    private readonly List<ChatMessage> messages = [];

    public IReadOnlyList<ChatMessage> Messages => messages;

    public void Clear() => messages.Clear();

    // Streams the answer to `prompt`. The prompt and whatever answer arrived (even a partial one,
    // when stopped) join the history; a failed request leaves the history as it was.
    public async IAsyncEnumerable<string> SendAsync(IConnection connection, string prompt,
        [EnumeratorCancellation] CancellationToken cancel = default)
    {
        var request = new List<ChatMessage>(messages) { new(ChatRole.User, prompt) };
        var answer = new StringBuilder();
        bool keep = false;
        try {
            await foreach (string piece in connection.ChatAsync(request, cancel)) {
                answer.Append(piece);
                yield return piece;
            }
            keep = true;
        }
        finally {
            if (keep || (cancel.IsCancellationRequested && answer.Length > 0)) {
                messages.Add(request[^1]);
                messages.Add(new ChatMessage(ChatRole.Assistant, answer.ToString()));
            }
        }
    }
}
