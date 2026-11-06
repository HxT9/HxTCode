using HxTCode.Agent;

namespace HxTCode.Server;

// The sessions this server runs, by key, with the UIs attached to each. A session nobody has been
// attached to for IdleTimeout (and that isn't working) is closed.
public sealed class SessionRegistry : IDisposable
{
    // Makes a session working in a folder (and what to dispose with it).
    public delegate (AgentSession Session, IDisposable? Parts) Factory(string folder);

    private readonly Factory make;
    private readonly TimeProvider time;
    private readonly Dictionary<string, Hosted> sessions = [];
    private readonly ITimer? reaper;

    public TimeSpan IdleTimeout { get; }

    public SessionRegistry(Factory make, TimeSpan idleTimeout, TimeProvider? time = null, TimeSpan? checkEvery = null)
    {
        this.make = make;
        this.time = time ?? TimeProvider.System;
        IdleTimeout = idleTimeout;
        TimeSpan every = checkEvery ?? TimeSpan.FromSeconds(30);
        reaper = this.time.CreateTimer(_ => CloseIdle(), null, every, every);
    }

    private sealed class Hosted(string key, string folder, AgentSession session, IDisposable? parts)
    {
        public string Key { get; } = key;
        public string Folder { get; } = folder;
        public AgentSession Session { get; } = session;
        public IDisposable? Parts { get; } = parts;
        // The attachments' ids.
        public HashSet<string> Attached { get; } = [];
        // When the last UI left (or it started).
        public DateTimeOffset Alone { get; set; }

        public HostedSession Info => new(Key, Folder, Session.SessionId, "server", Attached.Count, Session.Busy);
    }

    public IReadOnlyList<HostedSession> List()
    {
        lock (sessions)
            return sessions.Values.Select(h => h.Info).ToList();
    }

    // A new session working in `folder`; its key.
    public string Start(string folder)
    {
        if (!Directory.Exists(folder))
            throw new DirectoryNotFoundException($"No folder {folder}");
        var (session, parts) = make(folder);
        string key = Guid.NewGuid().ToString("N");
        lock (sessions)
            sessions[key] = new Hosted(key, Path.GetFullPath(folder), session, parts) { Alone = time.GetUtcNow() };
        return key;
    }

    public AgentSession? Get(string key)
    {
        lock (sessions)
            return sessions.GetValueOrDefault(key)?.Session;
    }

    // `attachment` listens to session `key` from now on; false when there's no such session.
    public bool Attach(string key, string attachment)
    {
        lock (sessions) {
            if (!sessions.TryGetValue(key, out Hosted? hosted))
                return false;
            hosted.Attached.Add(attachment);
            return true;
        }
    }

    public void Detach(string key, string attachment)
    {
        lock (sessions)
            if (sessions.TryGetValue(key, out Hosted? hosted) && hosted.Attached.Remove(attachment) && hosted.Attached.Count == 0)
                hosted.Alone = time.GetUtcNow();
    }

    // Sessions alone for IdleTimeout, and not working, close.
    public void CloseIdle()
    {
        List<Hosted> closing;
        lock (sessions) {
            DateTimeOffset now = time.GetUtcNow();
            closing = sessions.Values.Where(h => h.Attached.Count == 0 && !h.Session.Busy && now - h.Alone >= IdleTimeout).ToList();
            foreach (Hosted hosted in closing)
                sessions.Remove(hosted.Key);
        }
        foreach (Hosted hosted in closing)
            Close(hosted);
    }

    private static void Close(Hosted hosted)
    {
        hosted.Session.Dispose();
        hosted.Parts?.Dispose();
    }

    public void Dispose()
    {
        reaper?.Dispose();
        List<Hosted> all;
        lock (sessions) {
            all = sessions.Values.ToList();
            sessions.Clear();
        }
        foreach (Hosted hosted in all)
            Close(hosted);
    }
}
