using HxTCode.Connections;

namespace HxTCode.Tools;

public enum AgentState { Running, Done, Failed, Stopped }

// One subagent's run, for the screen: what it was asked, how it's getting on, and all it said (to show
// its chat), with a way to stop just it and to write to it. Its chunks come from the subagent's thread.
public sealed class AgentRun(int id, string title, string task, CancellationTokenSource stop)
{
    private CancellationTokenSource stop = stop;
    public int Id { get; } = id;
    // "Explore agent: find the settings".
    public string Title { get; } = title;
    public string Task { get; } = task;

    private readonly Lock gate = new();
    private readonly List<ChatChunk> chunks = [];
    private Action<ChatChunk>? watcher;
    private TaskCompletionSource ended = new(TaskCreationOptions.RunContinuationsAsynchronously);

    // Once it ended, however (this time: a message can start it again).
    public Task Ended => ended.Task;

    // Takes the user's messages (set by the agent tool).
    internal Action<string>? Talk { get; set; }

    // The user writes to it: while it works, the message joins its next step; once it ended, it
    // starts again with it. False when it can't hear any more (its conversation is gone).
    public bool Send(string text)
    {
        if (Quiet || Talk is not { } talk)
            return false;
        talk(text);
        return true;
    }

    // Stopped with its conversation (/clear): its news goes nowhere.
    public bool Quiet { get; private set; }

    // The last progress line: "Read App.cs · 3 tool uses · 1.2k tokens · 12s".
    public string Status { get; private set; } = "Starting";
    public AgentState State { get; private set; } = AgentState.Running;
    public bool Running => State == AgentState.Running;

    // Fires when the status or the state changes (any thread).
    public event Action? Changed;

    // What it said so far; then `watch` hears each new chunk (any thread) until Unwatch.
    public IReadOnlyList<ChatChunk> Watch(Action<ChatChunk> watch)
    {
        lock (gate) {
            watcher = watch;
            return chunks.ToList();
        }
    }

    // What it said so far (without watching).
    public IReadOnlyList<ChatChunk> Said
    {
        get {
            lock (gate)
                return chunks.ToList();
        }
    }

    public void Unwatch()
    {
        lock (gate)
            watcher = null;
    }

    // Asks it to stop; the main conversation goes on.
    public void Stop()
    {
        if (Running)
            stop.Cancel();
    }

    internal void Add(ChatChunk chunk)
    {
        Action<ChatChunk>? watch;
        lock (gate) {
            // What it's writing shows while it's watched; the call comes whole after.
            if (chunk.Kind != ChunkKind.ToolWriting)
                chunks.Add(chunk);
            watch = watcher;
        }
        watch?.Invoke(chunk);
    }

    internal void Report(string status)
    {
        Status = status;
        Changed?.Invoke();
    }

    // The run whose work this is (set where it works): its questions mark it blocked.
    internal static readonly AsyncLocal<AgentRun?> Current = new();

    // A question of its waits for the user (or for its turn to be asked).
    public bool Blocked { get; private set; }

    internal void Block(bool blocked)
    {
        Blocked = blocked;
        Changed?.Invoke();
    }

    // Stops it without news (its conversation is gone).
    public void Drop()
    {
        Quiet = true;
        Stop();
    }

    // It works again, with a new stop.
    internal void Resume(CancellationTokenSource again)
    {
        stop = again;
        ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        State = AgentState.Running;
        Changed?.Invoke();
    }

    internal void End(AgentState state)
    {
        State = state;
        Changed?.Invoke();
        ended.TrySetResult();
    }
}

// The subagents, oldest first: those running, and those that ended until the screen clears them.
public sealed class AgentRuns
{
    private readonly List<AgentRun> runs = [];
    private int next;

    // Fires when one starts, changes or ends, or some are cleared (any thread).
    public event Action? Changed;

    public IReadOnlyList<AgentRun> All
    {
        get {
            lock (runs)
                return runs.ToList();
        }
    }

    public int Running
    {
        get {
            lock (runs)
                return runs.Count(r => r.Running);
        }
    }

    public AgentRun Start(string title, string task, CancellationTokenSource stop)
    {
        AgentRun run;
        lock (runs) {
            run = new AgentRun(++next, title, task, stop);
            runs.Add(run);
        }
        run.Changed += () => Changed?.Invoke();
        Changed?.Invoke();
        return run;
    }

    // Stops them all without news, and they leave (a new conversation).
    public void DropAll()
    {
        foreach (AgentRun run in All)
            run.Drop();
        lock (runs)
            runs.Clear();
        Changed?.Invoke();
    }

    // Once those started so far ended.
    public Task AllEnded() => Task.WhenAll(All.Select(r => r.Ended));

    // Those that ended leave, but for `keep` (the one on screen). Says nothing: the screen asks.
    public void RemoveEnded(AgentRun? keep)
    {
        lock (runs)
            runs.RemoveAll(r => !r.Running && r != keep);
    }

    // Those that ended leave.
    public void ClearEnded()
    {
        lock (runs)
            if (runs.RemoveAll(r => !r.Running) == 0)
                return;
        Changed?.Invoke();
    }
}

// A subagent's news, "[agent 2 done] Explore agent: find it\n...", as the main chat's one row:
// "Agent find it #2 completed".
public sealed record AgentNews(int Id, AgentState State, string Row, string Body)
{
    private static readonly System.Text.RegularExpressions.Regex Head =
        new(@"^\[agent (\d+) (done|stopped|failed)\] (?:\w+ agent: )?(.*?)(?: \(after the user wrote to it\))?$");

    public static AgentNews? Of(string text)
    {
        int end = text.IndexOf('\n');
        var m = Head.Match(end < 0 ? text : text[..end]);
        if (!m.Success)
            return null;
        AgentState state = m.Groups[2].Value switch { "done" => AgentState.Done, "stopped" => AgentState.Stopped, _ => AgentState.Failed };
        string how = state == AgentState.Done ? "completed" : m.Groups[2].Value;
        return new AgentNews(int.Parse(m.Groups[1].Value), state, $"Agent {m.Groups[3].Value} #{m.Groups[1].Value} {how}",
            end < 0 ? "" : text[(end + 1)..]);
    }
}
