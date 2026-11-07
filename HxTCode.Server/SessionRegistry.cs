using HxTCode.Agent;

namespace HxTCode.Server;

// The sessions this server knows, by key: its own, and those a CLI runs and registered. UIs attach
// to each through its relay. A CLI that hands its session over (closing), or stays away longer than
// Grace, leaves it to the server, which resumes it from its saved file. A session of the server's
// nobody has been attached to for IdleTimeout (and that isn't working) is closed.
public sealed class SessionRegistry : IDisposable
{
    // Makes a session working in a folder (and what to dispose with it).
    public delegate (AgentSession Session, IDisposable? Parts) Factory(string folder);

    public const string ServerOwner = "server";

    private readonly Factory make;
    private readonly Func<string, IReadOnlyList<SessionInfo>> saved;
    private readonly TimeProvider time;
    private readonly Dictionary<string, Hosted> sessions = [];
    private readonly ITimer? reaper;
    private bool disposed;

    public TimeSpan IdleTimeout { get; }
    public TimeSpan Grace { get; }

    // `saved` lists a folder's saved conversations (the user's, when null).
    public SessionRegistry(Factory make, TimeSpan idleTimeout, TimeProvider? time = null, TimeSpan? checkEvery = null, TimeSpan? grace = null,
        Func<string, IReadOnlyList<SessionInfo>>? saved = null)
    {
        this.make = make;
        this.saved = saved ?? (folder => new SessionStore(SessionStore.DefaultRoot, folder).List());
        this.time = time ?? TimeProvider.System;
        IdleTimeout = idleTimeout;
        Grace = grace ?? TimeSpan.FromSeconds(30);
        TimeSpan every = checkEvery ?? TimeSpan.FromSeconds(30);
        reaper = this.time.CreateTimer(_ => CloseIdle(), null, every, every);
    }

    private sealed class Hosted(string key, string folder, SessionRelay relay)
    {
        public string Key { get; } = key;
        public string Folder { get; } = folder;
        public SessionRelay Relay { get; } = relay;
        // ServerOwner, or the connection of the CLI running it ("" while that one is away).
        public string Owner { get; set; } = ServerOwner;
        public AgentSession? Local { get; set; }
        public IDisposable? Parts { get; set; }
        public ITimer? Waiting { get; set; }
        // The attachments' ids.
        public HashSet<string> Attached { get; } = [];
        // When the last UI left (or it started).
        public DateTimeOffset Alone { get; set; }

        public HostedSession Info => new(Key, Folder, Relay.SessionId, Owner == ServerOwner ? ServerOwner : "cli", Attached.Count, Relay.Busy, Relay.Title);
    }

    public IReadOnlyList<HostedSession> List()
    {
        lock (sessions)
            return sessions.Values.Select(h => h.Info).ToList();
    }

    // A new session of the server's, working in `folder`; its key.
    public string Start(string folder)
    {
        if (!Directory.Exists(folder))
            throw new DirectoryNotFoundException($"No folder {folder}");
        var (session, parts) = make(folder);
        string key = Guid.NewGuid().ToString("N");
        var hosted = new Hosted(key, Path.GetFullPath(folder), new SessionRelay(session.SessionId)) {
            Local = session, Parts = parts, Alone = time.GetUtcNow(),
        };
        hosted.Relay.RunBy(session);
        lock (sessions)
            sessions[key] = hosted;
        return key;
    }

    public IReadOnlyList<SessionInfo> Saved(string folder) => saved(folder);

    public IAgentSession? Get(string key)
    {
        lock (sessions)
            return sessions.GetValueOrDefault(key)?.Relay;
    }

    // Session `key` itself when the server runs it (null when a CLI does, or there's none).
    public AgentSession? Local(string key)
    {
        lock (sessions)
            return sessions.GetValueOrDefault(key) is { Owner: ServerOwner } hosted ? hosted.Local : null;
    }

    // Closes session `key` when the server runs it; false when it doesn't (a CLI's stays with it).
    public bool Close(string key)
    {
        Hosted? hosted;
        lock (sessions) {
            if (!sessions.TryGetValue(key, out hosted) || hosted.Owner != ServerOwner)
                return false;
            sessions.Remove(key);
        }
        Close(hosted);
        return true;
    }

    // A CLI runs session `key` and says so (again, after a break): `owner` takes its commands. The
    // number of its last event the server has (it goes on after it), or -1 when the server has
    // taken the session over meanwhile.
    public long Register(string key, string folder, string sessionId, string connection, IAgentSession owner)
    {
        lock (sessions) {
            if (sessions.TryGetValue(key, out Hosted? hosted)) {
                if (hosted.Owner == ServerOwner)
                    return -1;
                hosted.Waiting?.Dispose();
                hosted.Waiting = null;
                hosted.Owner = connection;
                long fed = hosted.Relay.Fed;
                hosted.Relay.RunBy(owner, fed);
                return fed;
            }
            var added = new Hosted(key, Path.GetFullPath(folder), new SessionRelay(sessionId)) { Owner = connection, Alone = time.GetUtcNow() };
            added.Relay.RunBy(owner);
            sessions[key] = added;
            return 0;
        }
    }

    // An event of a CLI's session, from the CLI running it.
    public void Publish(string key, string connection, SessionEvent e)
    {
        SessionRelay? relay;
        lock (sessions)
            relay = sessions.TryGetValue(key, out Hosted? hosted) && hosted.Owner == connection ? hosted.Relay : null;
        relay?.Feed(e);
    }

    // The CLI is closing: the server goes on with its session now.
    public void HandOver(string key, string connection)
    {
        Hosted? hosted;
        lock (sessions)
            if (!sessions.TryGetValue(key, out hosted) || hosted.Owner != connection)
                return;
        TakeOver(hosted);
    }

    // A connection dropped: the sessions its CLI ran wait Grace for it to come back, then the server
    // takes them over.
    public void OwnerLeft(string connection)
    {
        lock (sessions)
            foreach (Hosted hosted in sessions.Values.Where(h => h.Owner == connection)) {
                hosted.Owner = "";
                hosted.Relay.RunBy(null, hosted.Relay.Fed);
                hosted.Waiting = time.CreateTimer(_ => {
                    lock (sessions)
                        if (hosted.Owner != "")
                            return;
                    TakeOver(hosted);
                }, null, Grace, Timeout.InfiniteTimeSpan);
            }
    }

    // The server runs it from here: from its saved file, so the UIs attached see it all again. When
    // that can't be done, they hear why and the session is gone.
    private void TakeOver(Hosted hosted)
    {
        lock (sessions) {
            if (disposed || hosted.Owner == ServerOwner)
                return;
            hosted.Owner = ServerOwner;
            hosted.Waiting?.Dispose();
            hosted.Waiting = null;
        }
        string id = hosted.Relay.SessionId;
        AgentSession session;
        IDisposable? parts;
        try {
            (session, parts) = make(hosted.Folder);
        }
        catch (Exception e) {
            hosted.Relay.Tell($"The server couldn't go on with this session: {e.Message}", Tone.Error, 6000);
            lock (sessions)
                sessions.Remove(hosted.Key);
            Close(hosted);
            return;
        }
        hosted.Local = session;
        hosted.Parts = parts;
        hosted.Relay.RunBy(session);
        if (session.Saved().Any(s => s.Id == id))
            session.Resume(id);
        lock (sessions)
            if (hosted.Attached.Count == 0)
                hosted.Alone = time.GetUtcNow();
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

    // The server's sessions alone for IdleTimeout, and not working, close (a CLI's stay while it runs them).
    public void CloseIdle()
    {
        List<Hosted> closing;
        lock (sessions) {
            DateTimeOffset now = time.GetUtcNow();
            closing = sessions.Values.Where(h => h.Owner == ServerOwner && h.Attached.Count == 0 && !h.Relay.Busy && now - h.Alone >= IdleTimeout)
                .ToList();
            foreach (Hosted hosted in closing)
                sessions.Remove(hosted.Key);
        }
        foreach (Hosted hosted in closing)
            Close(hosted);
    }

    private static void Close(Hosted hosted)
    {
        hosted.Waiting?.Dispose();
        hosted.Relay.Detach();
        hosted.Local?.Dispose();
        hosted.Parts?.Dispose();
    }

    public void Dispose()
    {
        reaper?.Dispose();
        List<Hosted> all;
        lock (sessions) {
            disposed = true;
            all = sessions.Values.ToList();
            sessions.Clear();
        }
        foreach (Hosted hosted in all)
            Close(hosted);
    }
}
