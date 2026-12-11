namespace HxTCode.Agent;

// One conversation, wherever it runs: in this process (AgentSession), or on the other side of a
// connection. A UI listens to what happens and says what the user does; every UI attached to it
// sees the same.
public interface IAgentSession
{
    // The conversation's saved id (it changes with Clear and Resume).
    string SessionId { get; }

    // The events after `after` that are still kept, then the new ones; disposing it stops them.
    IDisposable Listen(Action<SessionEvent> listener, long after = 0);

    void Send(string prompt);
    void Stop();
    // Question `id`'s answer: the row picked, or -1 for none.
    void Answer(int id, int row);
    void RunShell(string command);
    void MoveToBackground();
    void Compact(string focus);
    void TakeBack();
    void Clear();
    void Resume(string id);
    void Rewind(RewindPoint point, RewindMode mode);
    void Init();
}

// Where sessions run: a list of them, a new one in a folder, or one to attach to by its key; and
// the conversations saved for a folder (newest first), to resume one.
public interface IAgentHost
{
    Task<IReadOnlyList<HostedSession>> ListAsync(CancellationToken cancel = default);
    Task<IReadOnlyList<SessionInfo>> SavedAsync(string folder, CancellationToken cancel = default);
    Task<IAgentSession> StartAsync(string folder, CancellationToken cancel = default);
    Task<IAgentSession> AttachAsync(string key, CancellationToken cancel = default);
}

// A host that runs some sessions itself: the session behind one attached there, to reach all of it
// (plan mode, jobs, MCP...); null when it runs elsewhere (a CLI's).
public interface ILocalSessions
{
    AgentSession? Local(IAgentSession attached);
}

// A running session: its key (the same for as long as it runs), the folder it works in, its
// conversation's id, who runs it, how many UIs are attached, and its first message ("" before one).
public sealed record HostedSession(string Key, string Folder, string SessionId, string Owner, int Attached, bool Busy, string Title = "");
