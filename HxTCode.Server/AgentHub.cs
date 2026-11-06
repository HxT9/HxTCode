using System.Collections.Concurrent;
using System.Threading.Channels;
using HxTCode.Agent;
using Microsoft.AspNetCore.SignalR;

namespace HxTCode.Server;

// What a UI calls on the server. Attach starts "Event"(attachment, json) messages to the caller:
// the session's kept events after `after`, then the new ones, in order. The rest are the session's
// commands, by its key.
public sealed class AgentHub(SessionRegistry sessions, Attachments attachments) : Hub
{
    public IReadOnlyList<HostedSession> List() => sessions.List();

    public string Start(string folder) => sessions.Start(folder);

    // `attachment` is the caller's name for this stream (so events that come before this returns
    // already have a home). False when there's no such session.
    public bool Attach(string attachment, string key, long after) =>
        attachments.Attach(Context.ConnectionId, attachment, key, after);

    public void Detach(string attachment) => attachments.Detach(attachment);

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        attachments.DetachAll(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }

    private AgentSession Session(string key) => sessions.Get(key) ?? throw new HubException($"No session {key}");

    public void Send(string key, string prompt) => Session(key).Send(prompt);
    public void Stop(string key) => Session(key).Stop();
    public void Answer(string key, int id, int row) => Session(key).Answer(id, row);
    public void RunShell(string key, string command) => Session(key).RunShell(command);
    public void MoveToBackground(string key) => Session(key).MoveToBackground();
    public void Compact(string key, string focus) => Session(key).Compact(focus);
    public void TakeBack(string key) => Session(key).TakeBack();
    public void Clear(string key) => Session(key).Clear();
    public void Resume(string key, string id) => Session(key).Resume(id);
    public void Rewind(string key, int index, string text, RewindMode mode) => Session(key).Rewind(new RewindPoint(index, text), mode);
    public void Init(string key) => Session(key).Init();
}

// The event streams to the UIs: each one listens to its session and sends what it hears, in order,
// to its connection.
public sealed class Attachments(SessionRegistry sessions, IHubContext<AgentHub> hub)
{
    private sealed class Attachment(string connection, string key)
    {
        public string Connection { get; } = connection;
        public string Key { get; } = key;
        public Channel<string> Waiting { get; } = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });
        public IDisposable? Listening { get; set; }
    }

    private readonly ConcurrentDictionary<string, Attachment> all = new();

    public bool Attach(string connection, string id, string key, long after)
    {
        if (sessions.Get(key) is not { } session || !sessions.Attach(key, id))
            return false;
        var attachment = new Attachment(connection, key);
        if (!all.TryAdd(id, attachment)) {
            sessions.Detach(key, id);
            throw new HubException($"Attachment {id} is already there");
        }
        _ = Pump(id, attachment);
        attachment.Listening = session.Listen(e => attachment.Waiting.Writer.TryWrite(SessionJson.Write(e)), after);
        return true;
    }

    // Sent one at a time: each waits for the one before.
    private async Task Pump(string id, Attachment attachment)
    {
        await foreach (string json in attachment.Waiting.Reader.ReadAllAsync())
            try {
                await hub.Clients.Client(attachment.Connection).SendAsync("Event", id, json);
            }
            catch (Exception) {
                // The connection is going; its disconnect detaches it.
            }
    }

    public void Detach(string id)
    {
        if (!all.TryRemove(id, out Attachment? attachment))
            return;
        attachment.Listening?.Dispose();
        attachment.Waiting.Writer.TryComplete();
        sessions.Detach(attachment.Key, id);
    }

    public void DetachAll(string connection)
    {
        foreach (var (id, attachment) in all)
            if (attachment.Connection == connection)
                Detach(id);
    }
}
