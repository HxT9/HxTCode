using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Channels;
using HxTCode.Connections;
using HxTCode.Tools;

namespace HxTCode;

// The conversation so far, sent whole with every new prompt. With a toolbox, the model may use
// tools: each answer that asks for some gets them run, and the results go back for another answer,
// until one answer asks for none. With checkpoints, each file the model changes is saved first,
// with the index of the user's message that started the turn.
public sealed class ChatSession(ToolBox? tools = null, string? systemPrompt = null, Checkpoints? checkpoints = null)
{
    // One prompt can't keep the model busy forever: at most this many tool steps (0: no limit).
    public const int DefaultMaxSteps = 100;
    public int MaxSteps { get; set; } = DefaultMaxSteps;

    // What the model said when the user stopped it before it said anything.
    public const string StoppedBeforeAnswering = "(stopped by the user before answering)";

    private readonly List<ChatMessage> messages = [];

    public IReadOnlyList<ChatMessage> Messages => messages;

    // The turn running now, not in Messages until it ends.
    private List<ChatMessage>? running;

    // The conversation so far with the running turn (for Auto mode's judge, while a tool waits).
    public IReadOnlyList<ChatMessage> Recent() => [.. messages, .. running ?? []];

    public Checkpoints? Checkpoints => checkpoints;

    // The name its chat requests go by (the session's id), for a server that keeps each chat's cache.
    public string? Conversation { get; init; }

    // Where a turn's first message lands in the saved history (the screen's entries, which a
    // compaction doesn't shorten): checkpoints are kept by it. Without it, its index in Messages.
    public Func<int>? HistoryIndex { get; set; }

    // A file was changed but its checkpoint couldn't be saved (the error).
    public event Action<string>? CheckpointFailed;

    // Each message as it joins the history, with what only the screen shows (for saving the session).
    // Called on the thread that runs SendAsync.
    public event Action<SessionEntry>? Added;

    // While a turn runs, so a crash loses little: each of its messages once it's done (the prompt
    // first), and the answer's text as it comes. Then the turn either joins the history (Added) or
    // is Dropped (the request failed).
    public event Action<SessionEntry>? Draft;
    public event Action<string>? DraftText;
    public event Action? Dropped;

    // Tokens so far; reported as each request goes (on the thread that runs SendAsync).
    public ChatUsage Usage { get; private set; } = ChatUsage.None;
    // Asked between two tool steps of a turn, with the context use then: true compacts it there, and
    // the turn goes on from the summary (Summary pieces, then Compacted with it; CompactFailed and
    // it goes on as it was).
    public Func<ChatUsage, bool>? CompactDue { get; set; }
    public event Action<ChatUsage>? UsageChanged;

    // Messages typed while a turn runs (steering), oldest first. Before each request of the turn they
    // join it as user messages, so the model sees them next; when the model is done, it goes on with them.
    private readonly List<string> queued = [];

    public IReadOnlyList<string> Queued
    {
        get {
            lock (queued)
                return queued.ToList();
        }
    }

    public void Queue(string text)
    {
        lock (queued)
            queued.Add(text);
    }

    // The newest queued message, out of the queue; null when there's none (or it went in already).
    public string? TakeBack()
    {
        lock (queued) {
            if (queued.Count == 0)
                return null;
            string last = queued[^1];
            queued.RemoveAt(queued.Count - 1);
            return last;
        }
    }

    // Every queued message, out of the queue.
    public IReadOnlyList<string> TakeQueued()
    {
        lock (queued) {
            var all = queued.ToList();
            queued.Clear();
            return all;
        }
    }

    public void Clear() => messages.Clear();

    // Keeps the first `count` messages: back to before one of the user's.
    public void Rewind(int count)
    {
        if (count >= 0 && count < messages.Count)
            messages.RemoveRange(count, messages.Count - count);
    }

    // Starts over from a saved conversation.
    public void Load(IEnumerable<ChatMessage> saved)
    {
        messages.Clear();
        messages.AddRange(saved);
    }

    // Events (a monitor saw output, a subagent ended) waiting to join the conversation: at the next
    // step of a running turn, or as a turn of their own (SendEventsAsync).
    private readonly List<(string Text, bool Keep)> inbox = [];

    public bool HasEvents
    {
        get {
            lock (inbox)
                return inbox.Count > 0;
        }
    }

    // Events kept waiting at most; older ones go, but not those to `keep` (a subagent's answer).
    public const int MaxWaitingEvents = 20;

    // Any thread.
    public void Notify(string text, bool keep = false)
    {
        lock (inbox) {
            inbox.Add((text, keep));
            while (inbox.Count(e => !e.Keep) > MaxWaitingEvents)
                inbox.RemoveAt(inbox.FindIndex(e => !e.Keep));
        }
    }

    private bool NextEvent(out string text)
    {
        lock (inbox) {
            text = inbox.Count > 0 ? inbox[0].Text : "";
            if (inbox.Count == 0)
                return false;
            inbox.RemoveAt(0);
            return true;
        }
    }

    // A note for the model (the user started a job) that waits for the next prompt, starting nothing.
    public void AddNote(string text)
    {
        var message = new ChatMessage(ChatRole.User, text);
        messages.Add(message);
        Added?.Invoke(new SessionEntry(message, Event: true));
    }

    // A command the user ran with "!": the model sees it with the next prompt.
    public void AddShell(ShellRun run)
    {
        var message = new ChatMessage(ChatRole.User, Shell.ForModel(run));
        messages.Add(message);
        Added?.Invoke(new SessionEntry(message, Shell: run));
    }

    // Streams the answer to `prompt`, tool calls and their results included. The prompt and whatever
    // came of it (even a partial answer, when stopped) join the history; a failed request leaves the
    // history as it was. The model's thinking is shown, never sent back. `typed` is what the user typed
    // when the prompt holds more (the files their @mentions attached); the screen shows that.
    // Events waiting come in at the start of each step (each shown as an Event chunk), then queued
    // messages (a Steer chunk each); those the model never got stay queued.
    // `images` go with the prompt as pictures.
    public IAsyncEnumerable<ChatChunk> SendAsync(IConnection connection, string prompt, CancellationToken cancel = default,
        string? typed = null, IReadOnlyList<ChatImage>? images = null) =>
        TurnAsync(connection, prompt, cancel, typed, images);

    // A turn that starts from the events waiting (nothing happens when there are none).
    public IAsyncEnumerable<ChatChunk> SendEventsAsync(IConnection connection, CancellationToken cancel = default) =>
        TurnAsync(connection, null, cancel);

    private async IAsyncEnumerable<ChatChunk> TurnAsync(IConnection connection, string? prompt,
        [EnumeratorCancellation] CancellationToken cancel = default, string? typed = null, IReadOnlyList<ChatImage>? images = null)
    {
        var turn = new List<ChatMessage>();
        // The turn's messages that are events.
        var events = new HashSet<int>();
        if (prompt != null)
            turn.Add(new ChatMessage(ChatRole.User, prompt, Images: images is { Count: > 0 } ? images : null));
        else if (!HasEvents)
            yield break;
        running = turn;
        // The first message's index in the saved history, once it joins it.
        int start = HistoryIndex?.Invoke() ?? messages.Count;
        // turn[0] is the prompt (until a compaction between steps starts the turn over).
        bool promptFirst = prompt != null;
        bool compactFailed = false;
        void Changed(string full, byte[]? before) => Checkpoint(() => checkpoints?.Record(start, full, before));
        var answer = new StringBuilder();
        var calls = new List<ToolCall>();
        // What the screen showed with each message of the turn, by its index in it.
        var shown = new Dictionary<int, (string? Thinking, int Seconds, ToolResult? Result)>();
        var thinking = new StringBuilder();
        long thinkingSince = 0;
        TimeSpan thought = TimeSpan.Zero;
        void Answered() => shown[turn.Count - 1] = (thinking.ToString(), (int)Math.Max(1, Math.Round(thought.TotalSeconds)), null);
        SessionEntry Entry(int i)
        {
            var extra = shown.GetValueOrDefault(i);
            return new SessionEntry(turn[i], string.IsNullOrEmpty(extra.Thinking) ? null : extra.Thinking,
                string.IsNullOrEmpty(extra.Thinking) ? 0 : extra.Seconds, extra.Result,
                Typed: i == 0 && promptFirst && typed != prompt ? typed : null, Event: events.Contains(i));
        }
        // The request running's stats, counted in Usage once it ends.
        ChatStats? live = null;
        void Count()
        {
            if (live == null)
                return;
            Usage = Usage.Plus(live, live: false);
            live = null;
            UsageChanged?.Invoke(Usage);
        }
        // Queued messages taken for the next request, and those already in the turn.
        var steers = new List<string>();
        var delivered = new List<string>();
        bool keep = false;
        if (prompt != null)
            Draft?.Invoke(Entry(0));
        try {
            for (int step = 0; ; ++step) {
                // Events that came meanwhile join the turn before the model goes on.
                while (NextEvent(out string happened)) {
                    turn.Add(new ChatMessage(ChatRole.User, happened));
                    events.Add(turn.Count - 1);
                    Draft?.Invoke(Entry(turn.Count - 1));
                    yield return ChatChunk.Happened(happened);
                }
                if (!cancel.IsCancellationRequested)
                    steers.AddRange(TakeQueued());
                while (steers.Count > 0 && !cancel.IsCancellationRequested) {
                    string steer = steers[0];
                    steers.RemoveAt(0);
                    delivered.Add(steer);
                    turn.Add(new ChatMessage(ChatRole.User, steer));
                    Draft?.Invoke(Entry(turn.Count - 1));
                    yield return ChatChunk.Steered(steer);
                }
                answer.Clear();
                calls.Clear();
                thinking.Clear();
                thought = TimeSpan.Zero;
                await foreach (ChatChunk chunk in connection.ChatAsync(Request(turn), tools?.Specs, Conversation, cancel)) {
                    if (chunk.Kind == ChunkKind.Stats) {
                        if (chunk.Stats is { } stats) {
                            live = stats;
                            UsageChanged?.Invoke(Usage.Plus(stats, live: true));
                        }
                        continue;
                    }
                    if (chunk.Kind == ChunkKind.Reasoning) {
                        if (thinkingSince == 0)
                            thinkingSince = Stopwatch.GetTimestamp();
                        thinking.Append(chunk.Text);
                    }
                    else if (thinkingSince != 0) {
                        thought += Stopwatch.GetElapsedTime(thinkingSince);
                        thinkingSince = 0;
                    }
                    if (chunk.Kind == ChunkKind.Text) {
                        answer.Append(chunk.Text);
                        DraftText?.Invoke(chunk.Text);
                    }
                    if (chunk.Kind == ChunkKind.ToolCall && tools != null && chunk.Call is { } call) {
                        calls.Add(call);
                        yield return ChatChunk.ToolUse(call, tools.Title(call));
                    }
                    else if (chunk.Kind != ChunkKind.ToolCall)
                        yield return chunk;
                }
                Count();
                if (thinkingSince != 0) {
                    thought += Stopwatch.GetElapsedTime(thinkingSince);
                    thinkingSince = 0;
                }
                turn.Add(new ChatMessage(ChatRole.Assistant, answer.ToString(), calls.Count > 0 ? calls.ToList() : null,
                    Reasoning: thinking.Length > 0 ? thinking.ToString() : null));
                Answered();
                Draft?.Invoke(Entry(turn.Count - 1));
                answer.Clear();
                // Done, unless the user wrote something meanwhile: then it goes on with that.
                if (calls.Count == 0 || tools == null) {
                    if (!cancel.IsCancellationRequested)
                        steers.AddRange(TakeQueued());
                    if (steers.Count == 0)
                        break;
                    continue;
                }
                if (MaxSteps > 0 && step + 1 >= MaxSteps) {
                    AnswerUnrun(turn, $"Not run: the {MaxSteps} tool step limit for one prompt was reached.");
                    const string limit = "\n\n(stopped: too many tool steps for one prompt)";
                    turn.Add(new ChatMessage(ChatRole.Assistant, limit.Trim()));
                    yield return ChatChunk.Answer(limit);
                    break;
                }
                await foreach (ChatChunk done in RunTools(connection, calls, checkpoints != null ? Changed : null, cancel)) {
                    if (done is { Kind: ChunkKind.ToolResult, Call: { } call, Result: { } result }) {
                        turn.Add(new ChatMessage(ChatRole.Tool, result.Text, ToolCallId: call.Id));
                        shown[turn.Count - 1] = (null, 0, result);
                        Draft?.Invoke(Entry(turn.Count - 1));
                    }
                    yield return done;
                }
                if (cancel.IsCancellationRequested || compactFailed || CompactDue == null)
                    continue;
                // The results just added count too: rough, until the next request counts them.
                int results = turn.Skip(turn.Count - calls.Count).Sum(m => Compaction.Tokens(m.Content));
                if (!CompactDue(Usage with { Context = Usage.Context + results }))
                    continue;

                // Compacted here: the request so far with the ask after it, so the engine's cache is used.
                var summary = new StringBuilder();
                string? failed = null;
                await using (var pieces = Summarize(connection, Request([.. turn, new ChatMessage(ChatRole.User, Compaction.Ask(MidTurnFocus))]), cancel)
                    .GetAsyncEnumerator(cancel)) {
                    while (true) {
                        try {
                            if (!await pieces.MoveNextAsync())
                                break;
                        }
                        catch (Exception e) when (e is not OperationCanceledException) {
                            failed = e.Message;
                            break;
                        }
                        summary.Append(pieces.Current);
                        yield return new ChatChunk(ChunkKind.Summary, pieces.Current);
                    }
                }
                cancel.ThrowIfCancellationRequested();
                string text = summary.ToString().Trim();
                if (failed != null || text.Length == 0) {
                    compactFailed = true;
                    yield return new ChatChunk(ChunkKind.CompactFailed, failed ?? "The model gave no summary.");
                    continue;
                }
                // The turn so far joins the history; then the summary takes the history's place, and
                // the turn starts over from it.
                messages.AddRange(turn);
                for (int i = 0; i < turn.Count; ++i)
                    Added?.Invoke(Entry(i));
                SessionEntry entry = SessionEntry.Compact(text, Compaction.Recent(messages));
                messages.Clear();
                messages.Add(entry.Message);
                Usage = Usage with { Context = Compaction.Tokens((systemPrompt ?? "") + entry.Message.Content), Live = null };
                UsageChanged?.Invoke(Usage);
                Added?.Invoke(entry);
                start += turn.Count + 1;
                turn.Clear();
                events.Clear();
                shown.Clear();
                delivered.Clear();
                promptFirst = false;
                yield return new ChatChunk(ChunkKind.Compacted, text);
            }
            keep = true;
        }
        finally {
            running = null;
            Count();
            if (!keep && cancel.IsCancellationRequested) {
                // Keep what was said before the stop, so the next prompt can go on from there (and Esc
                // can go back to it). Stopped before it said anything, a note says so.
                if (thinkingSince != 0)
                    thought += Stopwatch.GetElapsedTime(thinkingSince);
                if (answer.Length > 0 || turn.Count == 0 || turn[^1].Role == ChatRole.User) {
                    turn.Add(new ChatMessage(ChatRole.Assistant, answer.Length > 0 ? answer.ToString() : StoppedBeforeAnswering,
                        Reasoning: thinking.Length > 0 ? thinking.ToString() : null));
                    Answered();
                }
                AnswerUnrun(turn, "Not run: stopped by the user.");
                keep = true;
            }
            if (keep) {
                messages.AddRange(turn);
                for (int i = 0; i < turn.Count; ++i)
                    Added?.Invoke(Entry(i));
            }
            else {
                // Its changes stay, before whatever is sent next.
                Checkpoint(() => checkpoints?.Detach(start));
                Dropped?.Invoke();
            }
            // What the model never got goes back to the front of the queue.
            lock (queued)
                queued.InsertRange(0, keep ? steers : delivered.Concat(steers));
        }
    }

    private void Checkpoint(Action write)
    {
        try {
            write();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            CheckpointFailed?.Invoke(e.Message);
        }
    }

    // There is more than a summary to compact.
    public bool CanCompact => messages.Any(m => !Compaction.IsSummary(m));

    // Asks the model for a summary of the conversation, then keeps only that, as one message (it joins
    // the history through Added). The request is the last one with the ask after it, so the engine's
    // cache is used; tool calls in the answer are ignored. `focus` says what to keep most. Stopped or
    // failed, the history stays as it was. Returns the summary.
    // `writing` gets the summary's pieces as they come.
    public async Task<string> CompactAsync(IConnection connection, string? focus = null, CancellationToken cancel = default,
        Action<string>? writing = null)
    {
        var summary = new StringBuilder();
        await foreach (string piece in Summarize(connection, Request([new ChatMessage(ChatRole.User, Compaction.Ask(focus))]), cancel)) {
            summary.Append(piece);
            writing?.Invoke(piece);
        }
        cancel.ThrowIfCancellationRequested();
        string text = summary.ToString().Trim();
        if (text.Length == 0)
            throw new ConnectionException("The model gave no summary; nothing was compacted.");

        SessionEntry entry = SessionEntry.Compact(text, Compaction.Recent(messages));
        messages.Clear();
        messages.Add(entry.Message);
        // A guess until the next request counts it: the system prompt and the summary.
        Usage = Usage with { Context = Compaction.Tokens((systemPrompt ?? "") + entry.Message.Content), Live = null };
        UsageChanged?.Invoke(Usage);
        Added?.Invoke(entry);
        return text;
    }

    // Said with the ask between two tool steps: the work isn't done, and only the summary goes on.
    private const string MidTurnFocus =
        "the work is not finished: it goes on right after this from your summary alone, so Next steps says exactly what to do next.";

    // The summary's text as it comes, for `request` (it ends with the ask). Its tokens count in Usage.
    private async IAsyncEnumerable<string> Summarize(IConnection connection, IReadOnlyList<ChatMessage> request,
        [EnumeratorCancellation] CancellationToken cancel)
    {
        ChatStats? live = null;
        try {
            await foreach (ChatChunk chunk in connection.ChatAsync(request, tools?.Specs, Conversation, cancel)) {
                if (chunk.Kind == ChunkKind.Stats && chunk.Stats is { } stats) {
                    live = stats;
                    UsageChanged?.Invoke(Usage.Plus(stats, live: true));
                }
                else if (chunk.Kind == ChunkKind.Text)
                    yield return chunk.Text;
            }
        }
        finally {
            if (live != null) {
                Usage = Usage.Plus(live, live: false);
                UsageChanged?.Invoke(Usage);
            }
        }
    }

    // Runs one answer's tool calls: subagents all at once from the start, the other tools one by one
    // in order meanwhile. Gives each result as it's done, and how the subagents are getting on.
    // `changed` hears of each file changed, by the subagents too.
    private async IAsyncEnumerable<ChatChunk> RunTools(IConnection connection, List<ToolCall> calls,
        Action<string, byte[]?>? changed, [EnumeratorCancellation] CancellationToken cancel)
    {
        var events = Channel.CreateUnbounded<ChatChunk>();
        ToolRun Run(ToolCall call) => new(connection, text => events.Writer.TryWrite(ChatChunk.Status(call, text)), changed);
        Task alongside = Task.WhenAll(calls.Where(tools!.RunsAlongside).Select(async call => {
            ToolResult result = await tools.RunAsync(call, cancel, changed, Run(call));
            events.Writer.TryWrite(ChatChunk.ToolDone(call, result));
        }).ToList());
        _ = alongside.ContinueWith(done => {
            _ = done.Exception;
            events.Writer.TryComplete();
        }, TaskScheduler.Default);

        foreach (ToolCall call in calls.Where(c => !tools.RunsAlongside(c))) {
            Task<ToolResult> running = tools.RunAsync(call, cancel, changed, Run(call));
            // Passes on what the subagents say while this one runs.
            while (!running.IsCompleted && !alongside.IsCompleted && !cancel.IsCancellationRequested) {
                await Task.WhenAny(running, events.Reader.WaitToReadAsync(cancel).AsTask());
                while (events.Reader.TryRead(out ChatChunk news))
                    yield return news;
            }
            yield return ChatChunk.ToolDone(call, await running);
        }
        await foreach (ChatChunk news in events.Reader.ReadAllAsync(cancel))
            yield return news;
        // A subagent stopped by the user throws here.
        await alongside;
    }

    // Every tool call needs an answer, or the server refuses the next request.
    private static void AnswerUnrun(List<ChatMessage> turn, string why)
    {
        int ask = turn.FindLastIndex(m => m.ToolCalls != null);
        if (ask < 0)
            return;
        var answered = turn.Skip(ask + 1).Select(m => m.ToolCallId).ToHashSet();
        foreach (ToolCall call in turn[ask].ToolCalls!)
            if (!answered.Contains(call.Id))
                turn.Add(new ChatMessage(ChatRole.Tool, why, ToolCallId: call.Id));
    }

    private List<ChatMessage> Request(List<ChatMessage> turn)
    {
        var request = new List<ChatMessage>(messages.Count + turn.Count + 1);
        if (PlanMode.SystemPrompt(systemPrompt, tools?.PlanMode == true) is { Length: > 0 } system)
            request.Add(new ChatMessage(ChatRole.System, system));
        // Shell runs are user messages of their own; chat templates want user and assistant to take turns.
        foreach (ChatMessage m in messages.Concat(turn)) {
            if (m.Role == ChatRole.User && request is [.., { Role: ChatRole.User } last] && last.ToolCalls == null)
                request[^1] = last with {
                    Content = last.Content + "\n\n" + m.Content,
                    Images = last.Images is null ? m.Images : m.Images is null ? last.Images : [.. last.Images, .. m.Images],
                };
            else
                request.Add(m);
        }
        return request;
    }
}
