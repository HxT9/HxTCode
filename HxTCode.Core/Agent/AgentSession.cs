using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using HxTCode.Connections;
using HxTCode.Mcp;
using HxTCode.Tools;

namespace HxTCode.Agent;

// One conversation with the model and all that goes with it: its tools, the turns, the messages
// queued meanwhile, "!commands", the background's news, questions for the user, compaction,
// going back, resuming. No screen: whatever happens comes out as a SessionEvent, and a UI calls
// the methods. Its state changes one thing at a time, in its mailbox.
public sealed class AgentSession : IAgentSession, IDisposable
{
    private readonly Mailbox mailbox = new();
    private readonly Lock emitting = new();
    private long seq;
    // The events since the screen last started over (a SessionReset, which is then the first), for
    // a UI that comes late; and who listens.
    private readonly EventLog log = new();
    private readonly List<Action<SessionEvent>> listeners = [];

    private readonly Workspace workspace;
    private readonly SessionStore store;
    private readonly MemoryStore memories;
    private readonly McpManager mcp;
    private readonly string userMcpPath;
    private readonly Jobs jobs;
    // The model to talk to, as it is when a turn starts.
    private readonly Func<IConnection> connection;
    private readonly ToolBox tools;
    private readonly TodoWriteTool todos = new();
    private readonly AgentTool agents;
    private readonly Monitors monitors;

    private ChatSession session;
    private string sessionId = SessionStore.NewId();
    // The conversation entry by entry, for going back (and drawing it again).
    private readonly List<SessionEntry> entries = [];
    private CancellationTokenSource? streaming;
    // After the user stopped an answer, the background's news waits for their next message.
    private bool paused;
    // Where the next "!" command runs: a cd sticks while it stays in the project.
    private string shellFolder;
    // Subagents that ended, by id, for their row in the chat.
    private readonly Dictionary<int, AgentRun> finished = [];
    private readonly Dictionary<int, TaskCompletionSource<int>> questions = [];
    private int questionIds;

    public AgentSession(Workspace workspace, SessionStore store, Jobs jobs, McpManager mcp, string userMcpPath,
        Func<ISearchProvider> search, Func<IConnection> connection)
    {
        this.workspace = workspace;
        this.store = store;
        this.jobs = jobs;
        this.mcp = mcp;
        this.userMcpPath = userMcpPath;
        this.connection = connection;
        shellFolder = workspace.Root;
        mailbox.Failed += e => Emit(new Notice($"{e.GetType().Name}: {e.Message}", Tone.Error, 5000));
        monitors = new Monitors((_, text) => Tell(text));
        jobs.Ended += OnJobEnded;
        memories = MemoryStore.For(store);
        tools = ToolBox.Coding(workspace, () => shellFolder, jobs, monitors, search, memories);
        agents = new AgentTool(tools, workspace.Root);
        tools.Add([agents, new WorkflowTool(agents, workspace.Root)]);
        // A subagent's answer comes like a background command's news (never dropped); its chat is
        // kept for the row that shows it.
        agents.Ended += (run, news) => {
            lock (finished)
                finished[run.Id] = run;
            Tell(news, keep: true);
        };
        tools.Ask = AskOutside;
        tools.Confirm = ConfirmChange;
        tools.ConfirmCommand = ConfirmCommand;
        tools.Output = (id, piece) => Emit(new ToolPrinted(id, piece));
        tools.CommandStarted = id => Emit(new ToolRunning(id));
        tools.ConfirmMcp = ConfirmMcp;
        tools.AskWeb = AskWeb;
        tools.Add([todos]);
        todos.Changed += list => Emit(new TodosChanged(list, TurnOver: false));
        tools.ApprovePlan = ApprovePlan;
        tools.PlanModeChanged += () => Emit(new PlanModeChanged(tools.PlanMode));
        mcp.Changed += McpChanged;
        foreach (McpServer server in mcp.Servers)
            if (server.Status == McpStatus.Connected)
                tools.Add(server.Tools);
        session = NewSession(sessionId);
    }

    public void Dispose()
    {
        mcp.Changed -= McpChanged;
        jobs.Ended -= OnJobEnded;
        streaming?.Cancel();
    }

    public string SessionId => sessionId;
    public bool Busy => streaming != null;
    public string ShellFolder => shellFolder;
    public Workspace Workspace => workspace;
    public Jobs Jobs => jobs;
    public Monitors Monitors => monitors;
    public MemoryStore Memories => memories;
    public McpManager Mcp => mcp;
    public string UserMcpPath => userMcpPath;
    public AgentRuns Agents => agents.Runs;
    public IReadOnlyList<TodoItem> Todos => todos.Items;
    public IReadOnlyList<SessionInfo> Saved() => store.List();
    // Typed at the prompt, saved with the session.
    public IReadOnlyList<string> Inputs() => store.Inputs();

    // Tokens of the conversation, as its requests go.
    public ChatUsage Usage { get; private set; } = ChatUsage.None;
    // The model's context size once known, and when to compact before a prompt.
    public int? ContextSize { get; set; }
    public CompactOptions AutoCompact { get; set; } = new();
    // Tool steps one prompt may take (0: no limit).
    public int ToolSteps { get; set; } = ChatSession.DefaultMaxSteps;

    // The mode that lets tools go on without asking (Shift+Tab), and Auto mode's judge.
    public PermissionPolicy Permissions => tools.Policy;

    // Plan mode: the model may only look, and shows a plan to approve before it changes anything.
    public bool PlanMode {
        get => tools.PlanMode;
        set => tools.PlanMode = value;
    }

    // The conversation with the running turn (what the judge reads).
    public IReadOnlyList<ChatMessage> Recent() => session.Recent();

    // A tool call's title ("Read App.cs"), for drawing saved messages.
    public string ToolTitle(ToolCall call) => tools.Title(call);

    public AgentRun? FinishedAgent(int id)
    {
        lock (finished)
            return finished.GetValueOrDefault(id);
    }

    // Done once everything posted before it is.
    public Task Settled() => mailbox.Run(() => { });

    // Every event after `after` that's still kept, then every new one as it comes, in order, none
    // missed or twice: on the thread that made it, so `listener` only hands it on (no waiting).
    // Disposing it stops them.
    public IDisposable Listen(Action<SessionEvent> listener, long after = 0)
    {
        lock (emitting) {
            foreach (SessionEvent e in log.All)
                if (e.Seq > after)
                    listener(e);
            listeners.Add(listener);
        }
        return new Unlisten(this, listener);
    }

    private sealed class Unlisten(AgentSession session, Action<SessionEvent> listener) : IDisposable
    {
        public void Dispose()
        {
            lock (session.emitting)
                session.listeners.Remove(listener);
        }
    }

    private void Emit(SessionEvent e)
    {
        lock (emitting) {
            e.Seq = ++seq;
            if (e is SessionReset)
                log.Clear();
            log.Add(e);
            foreach (Action<SessionEvent> listener in listeners)
                listener(e);
        }
    }

    private void Notice(string text, Tone tone = Tone.Plain, int millis = 2000) => Emit(new Notice(text, tone, millis));

    public static string ModelName(IConnection connection) =>
        connection is IOpenAiConnection { Model.Length: > 0 } openAi ? openAi.Model : "model";

    // While something runs, the message waits in the queue and goes in at the next step; else it
    // starts a new answer.
    public void Send(string prompt) => mailbox.Post(() => SendHere(prompt));

    private void SendHere(string prompt)
    {
        if (streaming != null) {
            session.Queue(prompt);
            Emit(new MessageQueued(prompt));
            return;
        }
        // The context is nearly full: compact first. Stopped, the prompt goes back to be sent again.
        if (session.CanCompact && Compaction.Due(Usage, ContextSize, AutoCompact)) {
            CompactHere("", stopped => {
                if (stopped)
                    Emit(new PromptReturned(prompt));
                else
                    SendNow(prompt);
            });
            return;
        }
        SendNow(prompt);
    }

    private void SendNow(string prompt)
    {
        paused = false;
        Emit(new PromptSent(prompt));
        Turn(prompt);
    }

    // /init: the model looks at the project and writes HXTCODE.md (the user approves it like any change).
    public void Init() => Send(SystemPrompt.Init);

    // The model's turn: for the prompt, or (null) for the events waiting. Events that come in during
    // it join as chunks of their own.
    private void Turn(string? prompt)
    {
        IConnection talkTo = connection();
        var cancel = new CancellationTokenSource();
        streaming = cancel;
        Emit(new AnswerStarted(ModelName(talkTo), prompt != null));
        Emit(new Working("Processing..."));
        Emit(new WorkStarted());
        ChatSession talking = session;
        talking.MaxSteps = ToolSteps;
        _ = Task.Run(async () => {
            string? error = null;
            bool stopped = false;
            bool compacting = false;
            try {
                IAsyncEnumerable<ChatChunk> chunks;
                if (prompt != null) {
                    Attached attached = await Mentions.AttachAsync(prompt, tools, workspace, cancel.Token);
                    if (attached.Paths.Count > 0)
                        Emit(new PathsAttached(attached.Paths.Select(p => new AttachedPath(p.Path, p.Summary)).ToList()));
                    chunks = talking.SendAsync(talkTo, attached.ForModel, cancel.Token, prompt, attached.Images);
                }
                else
                    chunks = talking.SendEventsAsync(talkTo, cancel.Token);
                await foreach (ChatChunk chunk in chunks) {
                    switch (chunk.Kind) {
                    // Compacted between two tool steps: the answer so far ends, the summary shows as it
                    // does for /compact, and the answer goes on in a new one.
                    case ChunkKind.Summary:
                        if (!compacting)
                            Emit(new Working("Compacting..."));
                        compacting = true;
                        Emit(new SummaryWriting(chunk.Text));
                        break;
                    case ChunkKind.Compacted:
                        compacting = false;
                        Emit(new AnswerEnded(false, null));
                        Emit(new Compacted(chunk.Text));
                        Emit(new AnswerStarted(ModelName(talkTo), false));
                        Emit(new Working("Processing..."));
                        break;
                    case ChunkKind.CompactFailed:
                        compacting = false;
                        Notice("Couldn't compact: " + chunk.Text, Tone.Error, 5000);
                        Emit(new Working("Processing..."));
                        break;
                    default:
                        Emit(new AnswerChunk(chunk));
                        break;
                    }
                }
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) {
                stopped = true;
            }
            catch (Exception e) {
                error = e is ConnectionException ? e.Message : $"{e.GetType().Name}: {e.Message}";
            }
            mailbox.Post(() => {
                if (!stopped)
                    Emit(new WorkEnded(error != null ? TurnEnd.Failed : TurnEnd.Answered));
                Emit(new AnswerEnded(stopped, error));
                Emit(new Working(null));
                streaming = null;
                cancel.Dispose();
                if (talking == session) {
                    Emit(new TodosChanged(todos.Items, TurnOver: true));
                    AfterRun(stopped || error != null);
                }
                EventsWaiting();
            });
        });
    }

    // Monitor events then wait for the user's next message, so they don't start the model again at once.
    public void Stop() => mailbox.Post(StopHere);

    private void StopHere()
    {
        if (streaming == null)
            return;
        paused = true;
        streaming.Cancel();
    }

    // A background command (the model's, or the user's) ended: the model hears how, like a monitor's event.
    private void OnJobEnded(Job job)
    {
        if (JobNews.For(job, monitors.Watching(job)) is { } text)
            Tell(text);
    }

    // Any thread: an event for the model. With the model idle, it starts a turn; while it works, it
    // joins at its next step.
    private void Tell(string text, bool keep = false) => mailbox.Post(() => {
        session.Notify(text, keep);
        EventsWaiting();
    });

    private void EventsWaiting()
    {
        if (streaming != null || !session.HasEvents)
            return;
        if (paused) {
            Notice("News from the background (a command or a subagent): it goes with your next message", millis: 3000);
            return;
        }
        Turn(null);
    }

    // /compact: the model sums up the conversation and goes on from the summary. Stop() stops it and
    // leaves everything as it was.
    public void Compact(string focus) => mailbox.Post(() => CompactHere(focus, null));

    // `then` gets whether it was stopped.
    private void CompactHere(string focus, Action<bool>? then)
    {
        if (streaming != null) {
            Notice("Still busy. Esc stops it.");
            return;
        }
        if (!session.CanCompact) {
            Notice("Nothing to compact yet");
            return;
        }
        Emit(new Working("Compacting..."));
        var cancel = new CancellationTokenSource();
        streaming = cancel;
        ChatSession compacting = session;
        IConnection talkTo = connection();
        _ = Task.Run(async () => {
            string? summary = null;
            string? error = null;
            try {
                summary = await compacting.CompactAsync(talkTo, focus, cancel.Token, piece => Emit(new SummaryWriting(piece)));
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
            catch (Exception e) {
                error = e is ConnectionException ? e.Message : $"{e.GetType().Name}: {e.Message}";
            }
            mailbox.Post(() => {
                Emit(new Working(null));
                streaming = null;
                cancel.Dispose();
                if (compacting != session)
                    return;
                if (summary != null)
                    Emit(new Compacted(summary));
                else if (error != null)
                    Notice("Couldn't compact: " + error, Tone.Error, 5000);
                else
                    Notice("Compacting stopped, nothing changed");
                then?.Invoke(summary == null && error == null);
                // Messages typed meanwhile: sent now, or back in the prompt when it didn't work out.
                if (streaming == null)
                    AfterRun(summary == null);
                EventsWaiting();
            });
        });
    }

    // Once nothing runs: after a stop or an error, the queued messages go back in the prompt (to send
    // again or change); else they're sent together, as one message.
    private void AfterRun(bool broken)
    {
        IReadOnlyList<string> queued = session.TakeQueued();
        if (queued.Count == 0)
            return;
        string text = string.Join("\n\n", queued);
        Emit(new QueueCleared(broken ? text : null));
        if (!broken)
            SendHere(text);
    }

    // The newest queued message, out of the queue and back in the prompt.
    public void TakeBack() => mailbox.Post(() => {
        if (session.TakeBack() is { } text)
            Emit(new QueuedTakenBack(text));
    });

    // "!command": runs in the shell folder, the output streams in, and the model sees it with the next
    // prompt. "!command &" runs in the background.
    public void RunShell(string command) => mailbox.Post(() => RunShellHere(command));

    private void RunShellHere(string command)
    {
        if (Shell.Background(command) is { } background) {
            StartJob(background);
            return;
        }
        if (streaming != null) {
            Notice("Still busy. Esc stops it.");
            return;
        }
        if (command.Length == 0) {
            Notice("Type a command after the !");
            return;
        }

        MoveShell(Shell.NextFolder(shellFolder, null, workspace), note: false);
        Emit(new ShellStarted(command, Background: false));
        string folder = shellFolder;
        Emit(new Working("Running..."));
        var cancel = new CancellationTokenSource();
        streaming = cancel;
        Emit(new WorkStarted());
        ChatSession running = session;
        _ = Task.Run(async () => {
            ShellRun? run = null;
            Job? moved = null;
            string? error = null;
            try {
                // Moved, it's the user's job: the model hears when it ends.
                ForegroundRun here = jobs.RunHere(command, folder,
                    Shell.Limited(Shell.MaxOutput, piece => Emit(new ShellPrinted(piece))), job => job.ByUser = true);
                using (cancel.Token.Register(here.Stop))
                    await Task.WhenAny(here.Done, here.Moved);
                if (here.Moved.IsCompleted)
                    moved = here.Moved.Result;
                else
                    run = await here.Done;
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) {
                error = "(stopped)";
            }
            catch (Exception e) {
                error = e.Message;
            }
            mailbox.Post(() => {
                if (run != null) {
                    Emit(new WorkEnded(TurnEnd.CommandDone));
                    running.AddShell(run);
                    if (run.ExitCode != 0)
                        Emit(new ShellNote($"exit code {run.ExitCode}", Tone.Error));
                    MoveShell(Shell.NextFolder(folder, run.EndedIn, workspace), note: true);
                }
                else if (moved != null) {
                    Emit(new WorkEnded(TurnEnd.CommandDone));
                    running.AddNote(JobNews.Started(moved, moved: true));
                    Emit(new ShellNote($"Moved to the background as job {moved.Id} · /jobs shows its output", Tone.Dim));
                }
                else
                    Emit(new ShellNote(error ?? "", Tone.Error));
                Emit(new ShellEnded());
                Emit(new Working(null));
                streaming = null;
                cancel.Dispose();
                if (running == session)
                    AfterRun(run == null);
                EventsWaiting();
            });
        });
    }

    // "!command &": runs in the background, as a job (/jobs shows it). The model hears when it ends.
    private void StartJob(string command)
    {
        MoveShell(Shell.NextFolder(shellFolder, null, workspace), note: false);
        Emit(new ShellStarted(command + " &", Background: true));
        Job job = jobs.Start(command, shellFolder, started => started.ByUser = true);
        session.AddNote(JobNews.Started(job, moved: false));
        Emit(new ShellNote($"Started in the background as job {job.Id} · /jobs shows its output", Tone.Dim));
        Emit(new ShellEnded());
    }

    // Ctrl+B: the commands running now (a "!command", the model's run_command) go on as jobs.
    public void MoveToBackground() => mailbox.Post(() => {
        IReadOnlyList<Job> moved = jobs.MoveToBackground();
        Notice(moved.Count == 0 ? "No command running to move to the background"
            : $"Moved to the background: {string.Join(", ", moved.Select(j => $"job {j.Id}"))} · /jobs shows them", millis: 3000);
    });

    // `note`: the running "!command" says so when the folder had to go back to the project's.
    private void MoveShell((string Folder, bool Reset) next, bool note)
    {
        if (next.Reset && note)
            Emit(new ShellNote($"Back in the project folder: {workspace.Root}", Tone.Dim));
        if (next.Folder == shellFolder)
            return;
        shellFolder = next.Folder;
        Emit(new FolderChanged(shellFolder));
    }

    private ChatSession NewSession(string id)
    {
        // Built again for each session, so changed instructions, memories and MCP servers count.
        string systemPrompt = SystemPrompt.Build(workspace.Root, Instructions.Find(workspace.Root, Instructions.UserFolder), memories,
            mcp.Servers.Count > 0);
        var created = new ChatSession(tools, systemPrompt, new Checkpoints(store.CheckpointsFolder(id))) { Conversation = id };
        created.HistoryIndex = () => entries.Count;
        created.CompactDue = usage => Compaction.Due(usage, ContextSize, AutoCompact);
        created.CheckpointFailed += error => Notice($"Couldn't save a checkpoint: {error}", Tone.Error, 4000);
        created.Added += entry => {
            Save(() => store.Append(id, entry));
            mailbox.Post(() => {
                if (created != session)
                    return;
                entries.Add(entry);
                Emit(new EntryAdded(entry));
            });
        };
        created.Draft += entry => Save(() => store.AppendDraft(id, entry));
        created.DraftText += text => Save(() => store.AppendDraftText(id, text));
        created.Dropped += () => Save(() => store.AppendDropped(id));
        created.UsageChanged += usage => mailbox.Post(() => {
            if (created == session)
                SetUsage(usage);
        });
        return created;
    }

    private void SetUsage(ChatUsage usage)
    {
        Usage = usage;
        Emit(new UsageChanged(usage));
        LearnContextSize();
    }

    // The endpoint and model ContextSize was asked for: auto compact needs it, in every UI (the
    // server's sessions have no screen to ask for them).
    private (IConnection Connection, string Model)? sizedFor;

    // Asks the endpoint for its context size once, and again when the endpoint or model changes.
    private void LearnContextSize()
    {
        IConnection now = connection();
        (IConnection, string) asking = (now, ModelName(now));
        if (sizedFor == asking)
            return;
        sizedFor = asking;
        _ = Task.Run(async () => {
            int? size = null;
            try {
                size = await now.ContextSizeAsync();
            }
            catch (Exception) {
                // Not known: no auto compact until it is.
            }
            mailbox.Post(() => {
                if (sizedFor == asking && size != null)
                    ContextSize = size;
            });
        });
    }

    private void Save(Action write)
    {
        try {
            write();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            Notice($"Couldn't save the session: {e.Message}", Tone.Error, 4000);
        }
    }

    // Everything sent from the prompt, commands too, so it's there next time.
    public void Remember(string text)
    {
        if (text.Trim().Length == 0)
            return;
        string id = sessionId;
        Save(() => store.AppendInput(id, text));
    }

    // A new conversation; the old one stays saved.
    public void Clear() => mailbox.Post(() => {
        StopHere();
        agents.Runs.DropAll();
        lock (finished)
            finished.Clear();
        sessionId = SessionStore.NewId();
        session = NewSession(sessionId);
        entries.Clear();
        Reset();
        SetUsage(ChatUsage.None);
    });

    // A saved conversation, back on screen and in the model's context.
    public void Resume(string id) => mailbox.Post(() => {
        StopHere();
        agents.Runs.DropAll();
        lock (finished)
            finished.Clear();
        IReadOnlyList<SessionEntry> saved = store.Load(id);
        sessionId = id;
        session = NewSession(id);
        SetUsage(ChatUsage.None);
        session.Load(Compaction.ForModel(saved));
        entries.Clear();
        entries.AddRange(saved);
        Reset();
        Notice("Resumed", millis: 1500);
    });

    // The newest saved conversation of this folder; false when there's none.
    public bool ContinueLast()
    {
        if (store.List() is not [var last, ..])
            return false;
        Resume(last.Id);
        return true;
    }

    // The conversation as it is now, to draw again; the todo list as it was when its turn ended.
    private void Reset()
    {
        Emit(new SessionReset(sessionId, entries.ToList()));
        todos.Items = TodoList.Last(entries);
        Emit(new TodosChanged(todos.Items, TurnOver: true));
    }

    // The files going back to before the message at `index` would put back.
    public IReadOnlyList<FileRestore> RewindPlan(int index) => Checked(() => session.Checkpoints?.Plan(index)) ?? [];

    // The conversation as it was before the message (which goes back in the prompt to be sent again),
    // the files as they were, or both. Before a compaction, that's the conversation as it was then, not the summary.
    public void Rewind(RewindPoint point, RewindMode mode) => mailbox.Post(() => {
        if (streaming != null)
            return;
        if (mode != RewindMode.Conversation && Checked(() => session.Checkpoints?.Restore(point.Index)) is { Count: > 0 } done)
            Notice(RewindChoices.Summary(done), done.Any(d => d.Error != null || d.File.ChangedSince) ? Tone.Command : Tone.Plain, 4000);
        if (mode == RewindMode.Code)
            return;
        // Files changed since stay as they are, before the message sent next.
        Checked(() => session.Checkpoints?.Detach(point.Index));
        entries.RemoveRange(point.Index, entries.Count - point.Index);
        session.Load(Compaction.ForModel(entries));
        string id = sessionId;
        Save(() => store.AppendRewind(id, point.Index));
        Reset();
        Emit(new PromptReturned(point.Text));
    });

    // Reading or writing checkpoints; an error is told and gives null.
    private T? Checked<T>(Func<T?> run) where T : class
    {
        T? result = null;
        Checked(() => { result = run(); });
        return result;
    }

    private void Checked(Action run)
    {
        try {
            run();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            Notice($"Checkpoints: {e.Message}", Tone.Error, 4000);
        }
    }

    // A server connected (its tools join the model's; a notice says so when the user asked for it), failed
    // (a notice says so), or stopped (its tools leave).
    private void McpChanged(McpServer server)
    {
        tools.Remove(t => t is McpTool tool && tool.Server.Name == server.Name);
        if (server.Status == McpStatus.Connected) {
            tools.Add(server.Tools);
            if (server.Asked)
                Notice($"MCP server {server.Name} connected · {ReadFileTool.Plural(server.Tools.Count, "tool")}", millis: 3000);
        }
        else if (server.Status == McpStatus.Failed)
            Notice($"MCP server {server.Name} failed · /mcp for details", Tone.Error, 4000);
    }

    // "/mcp reload": the config files read again.
    public void ReloadMcp() => mailbox.Post(() => {
        IReadOnlyList<McpServerConfig> configs = McpConfig.Load(userMcpPath, Path.Combine(workspace.Root, ".mcp.json"));
        tools.Remove(t => t is McpTool);
        mcp.Reload(configs);
        Notice(configs.Count == 0 ? "MCP config read again: no servers"
            : $"MCP config read again: {ReadFileTool.Plural(configs.Count, "server")} · /mcp shows them", millis: 3000);
    });

    // The answer to question `id`: the row picked, or -1 for none (it says no). The first answer counts.
    public void Answer(int id, int row)
    {
        TaskCompletionSource<int>? answer;
        lock (questions)
            questions.Remove(id, out answer);
        if (answer == null)
            return;
        Emit(new QuestionClosed(id));
        Emit(new WorkStarted());
        answer.TrySetResult(row);
    }

    // Once, Always or Deny, as the three rows say (or as `answers` says, row by row).
    private async Task<Approval> AskUser(string title, string[] rows, CancellationToken cancel, QuestionDetails? details = null,
        string? plan = null, Approval[]? answers = null)
    {
        answers ??= [Approval.Once, Approval.Always, Approval.Deny];
        // A subagent asking says so.
        if (ToolBox.Asking is { } agent)
            title = $"Agent \"{agent}\" asks: {title}";
        var answer = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        int id = Interlocked.Increment(ref questionIds);
        lock (questions)
            questions[id] = answer;
        // The model waits on the user now; once they answer, it works again.
        Emit(new WorkEnded(TurnEnd.Asking));
        Emit(new QuestionAsked(id, title, rows, details, plan));
        await using CancellationTokenRegistration stop = cancel.Register(() => {
            bool open;
            lock (questions)
                open = questions.Remove(id);
            if (open)
                Emit(new QuestionClosed(id));
            answer.TrySetCanceled(cancel);
        });
        int row = await answer.Task;
        return row >= 0 && row < answers.Length ? answers[row] : Approval.Deny;
    }

    // A tool wants to look outside the project: what wants it (the tool's title or the command) and the
    // folder show above the question.
    private Task<Approval> AskOutside(string folder, string what, CancellationToken cancel) =>
        AskUser("Read outside the project?", ["Allow once", "Allow this folder until HxTCode closes", "Deny"], cancel,
            new QuestionDetails("Read · " + what, folder, []));

    // A web tool wants a new domain (the URL shows above the question), or to search (the query shows).
    private Task<Approval> AskWeb(WebAsk ask, CancellationToken cancel) => ask.Search
        ? AskUser("Search the web?", ["Yes", "Yes, allow searches until HxTCode closes", "No"], cancel,
            new QuestionDetails("Search · " + ask.Target, ask.Detail, []))
        : AskUser($"Fetch from {ask.Target}?", ["Yes", $"Yes, allow {ask.Target} until HxTCode closes", "No"], cancel,
            new QuestionDetails("Web", ask.Detail, []));

    // The model wants to change a file: its full path and the diff show above the question.
    private Task<Approval> ConfirmChange(Change change, CancellationToken cancel)
    {
        string full = Path.GetFullPath(Path.Combine(workspace.Root, change.Path));
        DetailLine[] diff = change.Diff.TrimEnd('\n').Split('\n')
            .Select(line => new DetailLine(line, line.StartsWith('+') ? Tone.Added : line.StartsWith('-') ? Tone.Removed : Tone.Dim))
            .ToArray();
        var details = new QuestionDetails(change.Deletes ? "Delete · " + change.Summary : change.Summary, full, diff);
        string question = (change.Deletes, change.Outside != null) switch {
            (true, true) => "Delete a file outside the project?",
            (true, false) => "Delete this file?",
            (false, true) => "Change a file outside the project?",
            _ => "Make this change?",
        };
        return change.Outside != null
            ? AskUser(question, ["Yes", "Yes, and allow changes in this folder until HxTCode closes", "No"], cancel, details)
            : AskUser(question, ["Yes", "Yes, and allow all changes until HxTCode closes", "No"], cancel, details);
    }

    // The model wants to run a command: it shows with the folder it runs in. "Don't ask again" is
    // offered when every part of it has a prefix to allow.
    private Task<Approval> ConfirmCommand(CommandAsk ask, CancellationToken cancel)
    {
        DetailLine[] lines = ask.Command.Split('\n').Select((line, i) => new DetailLine((i == 0 ? "$ " : "  ") + line.TrimEnd('\r'), Tone.Command)).ToArray();
        string outside = ask.Unboxed ? " outside the sandbox" : "";
        var details = new QuestionDetails((ask.Background ? "Run a command in the background" : "Run a command") + outside, ask.Folder, lines);
        string question = (ask.Background ? "Run this command in the background" : "Run this command") + outside + "?";
        if (ask.Unboxed)
            return AskUser(question + " It can change anything you can.", ["Yes", "No"], cancel, details, answers: [Approval.Once, Approval.Deny]);
        if (ask.Prefixes.Count == 0)
            return AskUser(question, ["Yes", "No"], cancel, details, answers: [Approval.Once, Approval.Deny]);
        string prefixes = string.Join(", ", ask.Prefixes.Select(p => $"`{p}`"));
        return AskUser(question, ["Yes", $"Yes, and don't ask again for {prefixes} commands until HxTCode closes", "No"], cancel, details);
    }

    // The model wants an MCP tool: the server, the tool and the arguments show above the question.
    private Task<Approval> ConfirmMcp(McpTool tool, JsonObject arguments, CancellationToken cancel)
    {
        var pretty = new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        DetailLine[] lines = arguments.ToJsonString(pretty).Split('\n').Select(line => new DetailLine(line.TrimEnd('\r'), Tone.Dim)).ToArray();
        return AskUser("Run this MCP tool?", ["Yes", "Yes, and don't ask again for this tool until HxTCode closes", "No"], cancel,
            new QuestionDetails("MCP · " + tool.Spec.Name, $"server {tool.Server.Name} · tool {tool.Info.Name}", lines));
    }

    // The model's plan in plan mode: start it (Once), start it and allow every change (Always),
    // or keep planning (Deny): then the prompt is free to say what to change.
    private Task<Approval> ApprovePlan(string plan, CancellationToken cancel) =>
        AskUser("Start with this plan?", ["Yes, start", "Yes, and allow all changes until HxTCode closes", "No, keep planning"], cancel,
            plan: plan);
}
