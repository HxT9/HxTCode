using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using HxTCode.Connections;

namespace HxTCode.Tests;

// Answers every request with `respond`, remembering what was asked.
internal sealed class FakeHandler(Func<HttpRequestMessage, string?, HttpResponseMessage> respond) : HttpMessageHandler
{
    public List<(HttpRequestMessage Request, string? Body)> Requests { get; } = [];

    public static HttpResponseMessage Text(string body, HttpStatusCode status = HttpStatusCode.OK, string type = "application/json") =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, type) };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
    {
        string? body = request.Content == null ? null : await request.Content.ReadAsStringAsync(cancel);
        Requests.Add((request, body));
        return respond(request, body);
    }
}

// A clock a test moves by hand.
internal sealed class FakeTime : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => Now;
}

internal static class Streams
{
    // The answer text of a stream, joined; `thoughts` gets the reasoning.
    public static async Task<string> Collect(IAsyncEnumerable<ChatChunk> chunks, StringBuilder? thoughts = null)
    {
        var answer = new StringBuilder();
        await foreach (ChatChunk chunk in chunks)
            (chunk.Kind == ChunkKind.Text ? answer : thoughts ?? new StringBuilder()).Append(chunk.Text);
        return answer.ToString();
    }
}

// Streams `Thoughts` as reasoning, then `pieces` as answer, then optionally fails; or waits forever
// after them so a test can cancel. With `Script`, request n streams Script[n] instead (the last one
// once they run out), so a test can have the model ask for tools first.
internal sealed class FakeConnection(params string[] pieces) : IConnection
{
    public string[] Thoughts { get; init; } = [];
    public Exception? FailWith { get; init; }
    public bool HangAfter { get; init; }
    public ChatChunk[][]? Script { get; init; }
    public List<IReadOnlyList<ChatMessage>> Calls { get; } = [];
    public List<IReadOnlyList<ToolSpec>?> Tools { get; } = [];
    // The conversation id each request named.
    public List<string?> Conversations { get; } = [];

    public IAsyncEnumerable<ChatChunk> ChatAsync(IReadOnlyList<ChatMessage> messages, IReadOnlyList<ToolSpec>? tools, string? conversation,
        CancellationToken cancel = default)
    {
        Conversations.Add(conversation);
        return ChatAsync(messages, tools, cancel);
    }

    public string DisplayType => "fake";

    // What ContextSizeAsync says.
    public int? Size { get; init; }

    public Task<int?> ContextSizeAsync(CancellationToken cancel = default) => Task.FromResult(Size);

    public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken cancel = default) =>
        Task.FromResult<IReadOnlyList<string>>(["fake"]);

    public async IAsyncEnumerable<ChatChunk> ChatAsync(IReadOnlyList<ChatMessage> messages, IReadOnlyList<ToolSpec>? tools = null,
        [EnumeratorCancellation] CancellationToken cancel = default)
    {
        Calls.Add(messages.ToList());
        Tools.Add(tools);
        if (Script != null) {
            foreach (ChatChunk chunk in Script[Math.Min(Calls.Count - 1, Script.Length - 1)]) {
                await Task.Yield();
                yield return chunk;
            }
            if (HangAfter)
                await Task.Delay(Timeout.Infinite, cancel);
            yield break;
        }
        foreach (string thought in Thoughts) {
            await Task.Yield();
            yield return ChatChunk.Thought(thought);
        }
        foreach (string piece in pieces) {
            await Task.Yield();
            yield return ChatChunk.Answer(piece);
        }
        if (FailWith != null)
            throw FailWith;
        if (HangAfter)
            await Task.Delay(Timeout.Infinite, cancel);
    }
}
