using System.Collections.Concurrent;
using System.Threading.Channels;
using HxTCode.Agent;
using Microsoft.AspNetCore.SignalR;

namespace HxTCode.Server;

// What a UI calls on the server. Attach starts "Event"(attachment, json) messages to the caller:
// the session's kept events after `after`, then the new ones, in order. The rest are the session's
// commands, by its key. A CLI also registers the session it runs, publishes its events, gets the
// commands for it as "Command"(key, name, arguments), and hands it over when it closes.
public sealed class AgentHub(SessionRegistry sessions, Attachments attachments, IHubContext<AgentHub> hub) : Hub
{
    public IReadOnlyList<HostedSession> List() => sessions.List();

    public string Start(string folder) => sessions.Start(folder);

    public IReadOnlyList<SessionInfo> Saved(string folder) => sessions.Saved(folder);

    // `attachment` is the caller's name for this stream (so events that come before this returns
    // already have a home). False when there's no such session.
    public bool Attach(string attachment, string key, long after) =>
        attachments.Attach(Context.ConnectionId, attachment, key, after);

    public void Detach(string attachment) => attachments.Detach(attachment);

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        attachments.DetachAll(Context.ConnectionId);
        sessions.OwnerLeft(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }

    // The number of the CLI's last event the server has (it publishes from there on), or -1 when
    // the server took the session over meanwhile.
    public long Register(string key, string folder, string sessionId) =>
        sessions.Register(key, folder, sessionId, Context.ConnectionId, new OwnerProxy(hub, Context.ConnectionId, key));

    public void Publish(string key, string json) => sessions.Publish(key, Context.ConnectionId, SessionJson.Read(json));

    public void HandOver(string key) => sessions.HandOver(key, Context.ConnectionId);

    private IAgentSession Session(string key) => sessions.Get(key) ?? throw new HubException($"No session {key}");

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

// A CLI's session, as the server sends it the commands from other UIs.
internal sealed class OwnerProxy(IHubContext<AgentHub> hub, string connection, string key) : IAgentSession
{
    public string SessionId => "";

    public IDisposable Listen(Action<SessionEvent> listener, long after = 0) => throw new NotSupportedException();

    private void Command(string name, params string[] arguments) =>
        _ = hub.Clients.Client(connection).SendAsync("Command", key, name, arguments);

    public void Send(string prompt) => Command("Send", prompt);
    public void Stop() => Command("Stop");
    public void Answer(int id, int row) => Command("Answer", id.ToString(), row.ToString());
    public void RunShell(string command) => Command("RunShell", command);
    public void MoveToBackground() => Command("MoveToBackground");
    public void Compact(string focus) => Command("Compact", focus);
    public void TakeBack() => Command("TakeBack");
    public void Clear() => Command("Clear");
    public void Resume(string id) => Command("Resume", id);
    public void Rewind(RewindPoint point, RewindMode mode) => Command("Rewind", point.Index.ToString(), point.Text, mode.ToString());
    public void Init() => Command("Init");
}
