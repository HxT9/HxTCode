using System.Collections.Concurrent;
using HxTCode.Agent;
using Microsoft.AspNetCore.SignalR.Client;

namespace HxTCode.Client;

// The sessions on an HxTCode server. Its events come in order; after the connection drops and
// comes back, each listener gets what it missed (and nothing twice).
public sealed class RemoteHost : IAgentHost, IAsyncDisposable
{
    private readonly HubConnection hub;
    private readonly ConcurrentDictionary<string, Watch> watches = new();

    private RemoteHost(HubConnection hub)
    {
        this.hub = hub;
        hub.On<string, string>("Event", (id, json) => {
            if (watches.TryGetValue(id, out Watch? watch))
                watch.Deliver(SessionJson.Read(json));
        });
        hub.Reconnected += async _ => {
            foreach (var (id, watch) in watches)
                await hub.InvokeAsync<bool>("Attach", id, watch.Key, watch.Seen);
        };
    }

    // `url` is the server's address (e.g. http://127.0.0.1:9440).
    public static async Task<RemoteHost> ConnectAsync(string url, CancellationToken cancel = default)
    {
        HubConnection hub = new HubConnectionBuilder()
            .WithUrl(url.TrimEnd('/') + "/hub")
            .WithAutomaticReconnect()
            .Build();
        var host = new RemoteHost(hub);
        await hub.StartAsync(cancel);
        return host;
    }

    public Task<IReadOnlyList<HostedSession>> ListAsync(CancellationToken cancel = default) =>
        hub.InvokeAsync<IReadOnlyList<HostedSession>>("List", cancel);

    public Task<IReadOnlyList<SessionInfo>> SavedAsync(string folder, CancellationToken cancel = default) =>
        hub.InvokeAsync<IReadOnlyList<SessionInfo>>("Saved", folder, cancel);

    public async Task<IAgentSession> StartAsync(string folder, CancellationToken cancel = default) =>
        await AttachAsync(await hub.InvokeAsync<string>("Start", folder, cancel), cancel);

    public async Task<IAgentSession> AttachAsync(string key, CancellationToken cancel = default)
    {
        HostedSession hosted = (await ListAsync(cancel)).FirstOrDefault(s => s.Key == key)
            ?? throw new InvalidOperationException($"No session {key} on the server");
        return new RemoteSession(this, key, hosted.SessionId);
    }

    public ValueTask DisposeAsync() => hub.DisposeAsync();

    // A command for the server; it doesn't wait for the answer.
    internal void Call(string method, params object?[] arguments) =>
        _ = hub.SendCoreAsync(method, arguments);

    internal IDisposable Listen(string key, Action<SessionEvent> listener, long after)
    {
        string id = Guid.NewGuid().ToString("N");
        var watch = new Watch(key, listener, after);
        watches[id] = watch;
        _ = hub.InvokeAsync<bool>("Attach", id, key, after);
        return new Unlisten(() => {
            if (watches.TryRemove(id, out _))
                Call("Detach", id);
        });
    }

    private sealed class Watch(string key, Action<SessionEvent> listener, long after)
    {
        public string Key { get; } = key;
        // The last event handed on: one that comes again (after a reconnect) is skipped.
        public long Seen { get; private set; } = after;

        public void Deliver(SessionEvent e)
        {
            if (e.Seq <= Seen)
                return;
            Seen = e.Seq;
            listener(e);
        }
    }

    private sealed class Unlisten(Action stop) : IDisposable
    {
        public void Dispose() => stop();
    }
}

// A session on the server, by its key.
internal sealed class RemoteSession(RemoteHost host, string key, string sessionId) : IAgentSession
{
    public string Key => key;
    public string SessionId { get; private set; } = sessionId;

    public IDisposable Listen(Action<SessionEvent> listener, long after = 0) =>
        host.Listen(key, e => {
            if (e is SessionReset reset)
                SessionId = reset.SessionId;
            listener(e);
        }, after);

    public void Send(string prompt) => host.Call("Send", key, prompt);
    public void Stop() => host.Call("Stop", key);
    public void Answer(int id, int row) => host.Call("Answer", key, id, row);
    public void RunShell(string command) => host.Call("RunShell", key, command);
    public void MoveToBackground() => host.Call("MoveToBackground", key);
    public void Compact(string focus) => host.Call("Compact", key, focus);
    public void TakeBack() => host.Call("TakeBack", key);
    public void Clear() => host.Call("Clear", key);
    public void Resume(string id) => host.Call("Resume", key, id);
    public void Rewind(RewindPoint point, RewindMode mode) => host.Call("Rewind", key, point.Index, point.Text, mode);
    public void Init() => host.Call("Init", key);
}
