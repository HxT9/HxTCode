using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using HxTCode.Connections;

namespace HxTCode.Mcp;

// Talks MCP to one server: requests wait for the answer with their id; the server's own requests
// get answered (ping) or refused; its notifications are ignored.
public sealed class McpClient : IAsyncDisposable
{
    private readonly IMcpTransport transport;
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonNode?>> waiting = new();
    private long lastId;
    private volatile string? closedWhy;

    // Once, with the reason, when the server goes away.
    public event Action<string>? Closed;

    public McpClient(IMcpTransport transport)
    {
        this.transport = transport;
        transport.Start(Received, why => {
            closedWhy = why;
            foreach (long id in waiting.Keys)
                if (waiting.TryRemove(id, out var answer))
                    answer.TrySetException(new McpException(why));
            Closed?.Invoke(why);
        });
    }

    // initialize, then notifications/initialized.
    public async Task InitializeAsync(CancellationToken cancel)
    {
        await RequestAsync("initialize", McpProtocol.Initialize(), cancel);
        await transport.SendAsync(McpProtocol.Notification("notifications/initialized"), cancel);
    }

    // Every page of tools/list.
    public async Task<IReadOnlyList<McpToolInfo>> ListToolsAsync(CancellationToken cancel)
    {
        var tools = new List<McpToolInfo>();
        string? cursor = null;
        do {
            JsonObject? parameters = cursor == null ? null : new JsonObject { ["cursor"] = cursor };
            var (page, next) = McpProtocol.Tools(await RequestAsync("tools/list", parameters, cancel));
            tools.AddRange(page);
            cursor = next;
        } while (cursor != null);
        return tools;
    }

    public async Task<ToolResult> CallToolAsync(string name, JsonObject arguments, CancellationToken cancel) =>
        McpProtocol.Result(await RequestAsync("tools/call",
            new JsonObject { ["name"] = name, ["arguments"] = arguments.DeepClone() }, cancel));

    // The answer's result; an error answer throws. Stopping it tells the server.
    public async Task<JsonNode?> RequestAsync(string method, JsonObject? parameters, CancellationToken cancel)
    {
        if (closedWhy is { } why)
            throw new McpException(why);
        long id = Interlocked.Increment(ref lastId);
        var answer = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        waiting[id] = answer;
        // It may have closed just now.
        if (closedWhy is { } closed)
            answer.TrySetException(new McpException(closed));
        try {
            await transport.SendAsync(McpProtocol.Request(id, method, parameters), cancel);
            using (cancel.Register(() => answer.TrySetCanceled(cancel)))
                return await answer.Task;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) {
            _ = Cancelled(id);
            throw;
        }
        finally {
            waiting.TryRemove(id, out _);
        }
    }

    private async Task Cancelled(long id)
    {
        try {
            await transport.SendAsync(McpProtocol.Notification("notifications/cancelled",
                new JsonObject { ["requestId"] = id, ["reason"] = "Stopped by the user." }), CancellationToken.None);
        }
        catch (Exception e) when (e is McpException or IOException or ObjectDisposedException or HttpRequestException) { }
    }

    private void Received(JsonObject message)
    {
        if (McpProtocol.ResponseId(message) is { } id) {
            if (waiting.TryRemove(id, out var answer)) {
                if (message["error"] is { } error)
                    answer.TrySetException(new McpException(McpProtocol.ErrorText(error)));
                else
                    answer.TrySetResult(message["result"]?.DeepClone());
            }
            return;
        }
        // A request from the server: ping is answered, the rest (sampling, roots...) we don't do.
        if (message["method"] is JsonValue m && m.TryGetValue(out string? method) && message["id"] is { } requestId) {
            var reply = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = requestId.DeepClone() };
            if (method == "ping")
                reply["result"] = new JsonObject();
            else
                reply["error"] = new JsonObject { ["code"] = -32601, ["message"] = $"HxTCode does not support {method}." };
            _ = Reply(reply);
        }
    }

    private async Task Reply(JsonObject reply)
    {
        try {
            await transport.SendAsync(reply, CancellationToken.None);
        }
        catch (Exception e) when (e is McpException or IOException or ObjectDisposedException or HttpRequestException) { }
    }

    public ValueTask DisposeAsync() => transport.DisposeAsync();
}
