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

// Streams `pieces`, then optionally fails; or waits forever after them so a test can cancel.
internal sealed class FakeConnection(params string[] pieces) : IConnection
{
    public Exception? FailWith { get; init; }
    public bool HangAfter { get; init; }
    public List<IReadOnlyList<ChatMessage>> Calls { get; } = [];

    public string DisplayType => "fake";

    public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken cancel = default) =>
        Task.FromResult<IReadOnlyList<string>>(["fake"]);

    public async IAsyncEnumerable<string> ChatAsync(IReadOnlyList<ChatMessage> messages,
        [EnumeratorCancellation] CancellationToken cancel = default)
    {
        Calls.Add(messages.ToList());
        foreach (string piece in pieces) {
            await Task.Yield();
            yield return piece;
        }
        if (FailWith != null)
            throw FailWith;
        if (HangAfter)
            await Task.Delay(Timeout.Infinite, cancel);
    }
}
