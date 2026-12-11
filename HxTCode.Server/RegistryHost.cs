using HxTCode.Agent;

namespace HxTCode.Server;

// The server's sessions for a UI inside the server (the Telegram bot): while it listens to one, it
// counts as attached to it (so it isn't closed as idle).
public sealed class RegistryHost(SessionRegistry registry, string name) : IAgentHost, ILocalSessions
{
    public AgentSession? Local(IAgentSession attached) => attached is Attached session ? registry.Local(session.Key) : null;

    public Task<IReadOnlyList<HostedSession>> ListAsync(CancellationToken cancel = default) => Task.FromResult(registry.List());

    public Task<IReadOnlyList<SessionInfo>> SavedAsync(string folder, CancellationToken cancel = default) =>
        Task.FromResult(registry.Saved(folder));

    public Task<IAgentSession> StartAsync(string folder, CancellationToken cancel = default) =>
        AttachAsync(registry.Start(folder), cancel);

    public Task<IAgentSession> AttachAsync(string key, CancellationToken cancel = default) =>
        registry.Get(key) is { } session
            ? Task.FromResult<IAgentSession>(new Attached(registry, key, $"{name}:{Guid.NewGuid():N}", session))
            : throw new KeyNotFoundException($"No session {key}");

    private sealed class Attached(SessionRegistry registry, string key, string attachment, IAgentSession session) : IAgentSession
    {
        public string Key => key;
        public string SessionId => session.SessionId;

        public IDisposable Listen(Action<SessionEvent> listener, long after = 0)
        {
            registry.Attach(key, attachment);
            IDisposable listening = session.Listen(listener, after);
            return new Leave(() => {
                listening.Dispose();
                registry.Detach(key, attachment);
            });
        }

        public void Send(string prompt) => session.Send(prompt);
        public void Stop() => session.Stop();
        public void Answer(int id, int row) => session.Answer(id, row);
        public void RunShell(string command) => session.RunShell(command);
        public void MoveToBackground() => session.MoveToBackground();
        public void Compact(string focus) => session.Compact(focus);
        public void TakeBack() => session.TakeBack();
        public void Clear() => session.Clear();
        public void Resume(string id) => session.Resume(id);
        public void Rewind(RewindPoint point, RewindMode mode) => session.Rewind(point, mode);
        public void Init() => session.Init();
    }

    private sealed class Leave(Action leave) : IDisposable
    {
        private int done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref done, 1) == 0)
                leave();
        }
    }
}
