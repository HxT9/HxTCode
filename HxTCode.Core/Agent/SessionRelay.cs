using HxTCode.Connections;

namespace HxTCode.Agent;

// A session as a server shows it: its own numbering and kept events, fed by whoever runs it now
// (a session in the server, or a CLI that registered its own), so UIs stay attached when that
// changes hands. Commands go to the one running it.
public sealed class SessionRelay(string sessionId) : IAgentSession
{
    private readonly Lock gate = new();
    private long seq;
    private readonly List<SessionEvent> log = [];
    private readonly List<Action<SessionEvent>> listeners = [];
    private IAgentSession? runner;
    private IDisposable? feeding;

    public string SessionId { get; private set; } = sessionId;
    // Something runs (by the last Working event).
    public bool Busy { get; private set; }
    // The conversation's first message of the user's ("" before one).
    public string Title { get; private set; } = "";
    // The runner's number of the last event fed in: where it goes on from after a break.
    public long Fed { get; private set; }

    // A session here runs it from now on: its events come in (those it still keeps first).
    public void RunBy(AgentSession session)
    {
        IDisposable? old;
        lock (gate) {
            old = feeding;
            runner = session;
            Fed = 0;
        }
        old?.Dispose();
        IDisposable listening = session.Listen(Feed);
        lock (gate)
            feeding = listening;
    }

    // Someone elsewhere runs it (`runner` takes the commands, Feed gets the events); null while
    // nobody does.
    public void RunBy(IAgentSession? remote, long fed = 0)
    {
        IDisposable? old;
        lock (gate) {
            old = feeding;
            feeding = null;
            runner = remote;
            Fed = fed;
        }
        old?.Dispose();
    }

    // An event from the one running it, numbered again as this one's next.
    public void Feed(SessionEvent e)
    {
        lock (gate) {
            Fed = e.Seq;
            SessionEvent copy = e with { };
            copy.Seq = ++seq;
            switch (copy) {
            case SessionReset reset:
                log.Clear();
                SessionId = reset.SessionId;
                Title = reset.Entries.FirstOrDefault(entry => entry.Message.Role == ChatRole.User && !entry.Event)?.Shown ?? "";
                break;
            case PromptSent sent when Title.Length == 0:
                Title = sent.Text;
                break;
            case Working working:
                Busy = working.Label != null;
                break;
            }
            log.Add(copy);
            foreach (Action<SessionEvent> listener in listeners)
                listener(copy);
        }
    }

    public IDisposable Listen(Action<SessionEvent> listener, long after = 0)
    {
        lock (gate) {
            foreach (SessionEvent e in log)
                if (e.Seq > after)
                    listener(e);
            listeners.Add(listener);
        }
        return new Unlisten(this, listener);
    }

    private sealed class Unlisten(SessionRelay relay, Action<SessionEvent> listener) : IDisposable
    {
        public void Dispose()
        {
            lock (relay.gate)
                relay.listeners.Remove(listener);
        }
    }

    // Nobody runs it for a moment (its CLI dropped): the user hears so.
    private void Run(Action<IAgentSession> command)
    {
        IAgentSession? now;
        lock (gate)
            now = runner;
        if (now != null)
            command(now);
        else
            Tell("The session's owner is away for a moment: try again soon", Tone.Error, 4000);
    }

    // A note from the relay itself, for the UIs attached.
    public void Tell(string text, Tone tone = Tone.Plain, int millis = 2000) => Feed(new Notice(text, tone, millis) { Seq = Fed });

    public void Send(string prompt) => Run(s => s.Send(prompt));
    public void Stop() => Run(s => s.Stop());
    public void Answer(int id, int row) => Run(s => s.Answer(id, row));
    public void RunShell(string command) => Run(s => s.RunShell(command));
    public void MoveToBackground() => Run(s => s.MoveToBackground());
    public void Compact(string focus) => Run(s => s.Compact(focus));
    public void TakeBack() => Run(s => s.TakeBack());
    public void Clear() => Run(s => s.Clear());
    public void Resume(string id) => Run(s => s.Resume(id));
    public void Rewind(RewindPoint point, RewindMode mode) => Run(s => s.Rewind(point, mode));
    public void Init() => Run(s => s.Init());

    // Stops listening to a session here.
    public void Detach()
    {
        IDisposable? old;
        lock (gate) {
            old = feeding;
            feeding = null;
            runner = null;
        }
        old?.Dispose();
    }
}
