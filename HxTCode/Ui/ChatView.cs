using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using HxTCode.Connections;
using HxTCode.Mcp;
using HxTCode.Native;
using HxTCode.Tools;

namespace HxTCode.Ui;

// The default view: messages on top, a borderless "> " prompt at the bottom.
internal sealed class ChatView
{
    // The colors things are drawn in (see SetStyle).
    private Palette palette = UiStyles.Classic;
    // A style came during an answer: the messages are drawn again in it once the answer is done.
    private IConnection? restyleWith;

    private readonly Tui tui;
    private readonly ToolBox tools;
    // Built again for each new session, so changed instructions and memories count.
    private string systemPrompt = "";
    private readonly SessionStore store;
    private readonly MemoryStore memories;
    private readonly Workspace workspace;
    private readonly McpManager mcp;
    private readonly string userMcpPath;
    // Where the next "!" command runs: a cd sticks while it stays in the project.
    private string shellFolder;
    // The conversation on screen and the file it's saved in.
    private ChatSession session;
    private string sessionId = SessionStore.NewId();
    private readonly List<long> items = [];
    private readonly InputHistory history = new();
    private CancellationTokenSource? streaming;
    // The answer streaming in, for a running command's output.
    private TuiReplyView? live;
    // What a pick in the open picker does.
    private Action<int>? onPick;

    public long Log { get; }
    public long Spinner { get; }
    public long PromptRow { get; }
    public long Prompt { get; }
    // "> " before the prompt, "# " while it holds a shell command (then the text is green too).
    private readonly long mark;
    private readonly long gap;
    private readonly long promptBox;
    private readonly long changeView;
    // The model's todo list, right above the prompt.
    private readonly long todoView;
    private readonly TodoWriteTool todos = new();
    // The model's plan, above the question whether to start it.
    private readonly long planView;
    // The panels that make up the shaded prompt box (the stars go behind all of them).
    private readonly List<long> shaded = [];
    private bool shellMode;
    // A list above the prompt to pick from: the history, the saved sessions.
    // The open picker's list: the one above the prompt, or the one in the job bar's place.
    public long Picker => atBottom ? bottomPicker : topPicker;
    private readonly long topPicker;
    private long bottomPicker;
    // The picker opens in the job bar's place (a list opened from the bar, and what follows from it).
    private bool atBottom;
    public bool PickerOpen => onPick != null;
    // The "/" list: built-in commands and the user's own.
    public long CommandPicker { get; }
    // The "@" file list, and the paths it picks from (listed again with each new "@").
    public long MentionPicker { get; }
    private IReadOnlyList<string> mentionPaths = [];

    public bool Streaming => streaming != null;

    // The mode that lets tools go on without asking (Shift+Tab), and Auto mode's judge.
    public PermissionPolicy Permissions => tools.Policy;

    // The conversation on screen, with the running turn (what the judge reads).
    public IReadOnlyList<ChatMessage> Recent() => session.Recent();

    public string ShellFolder => shellFolder;

    // Tokens of the session on screen, as its requests go.
    public ChatUsage Usage { get; private set; } = ChatUsage.None;
    public event Action? UsageChanged;
    // "[X pp/X tgs]" next to "Processing...".
    public bool ShowSpeed { get; set; } = true;
    // The running answer's last speeds, shown under it once it's done.
    private ChatStats? lastSpeed;
    // What the spinner says the model is doing.
    private string busy = "Processing...";
    // The model's context size once known, and when to compact before a prompt.
    public int? ContextSize { get; set; }
    public CompactOptions AutoCompact { get; set; } = new();
    // The model (or a "!" command) starts working for the user, and stops: done, failed, or with a
    // question for them. A stop with Esc raises no end: the user is right there.
    public event Action? TurnStarted;
    public event Action<TurnEnd>? TurnEnded;

    // Plan mode: the model may only look, and shows a plan to approve before it changes anything.
    // A switch of its own, so a mode cycle can set it too.
    public bool PlanMode {
        get => tools.PlanMode;
        set => tools.PlanMode = value;
    }
    // On the UI thread, also when the model's plan was approved.
    public event Action? PlanModeChanged;

    // Commands running in the background.
    private readonly Jobs jobs;

    public ChatView(Tui tui, long parent, Workspace workspace, SessionStore store, Jobs jobs, McpManager mcp, string userMcpPath,
        Func<ISearchProvider> search)
    {
        this.tui = tui;
        this.store = store;
        this.workspace = workspace;
        this.jobs = jobs;
        this.mcp = mcp;
        this.userMcpPath = userMcpPath;
        shellFolder = workspace.Root;
        monitors = new Monitors(OnMonitorEvent);
        jobs.Ended += OnJobEnded;
        memories = MemoryStore.For(store);
        tools = ToolBox.Coding(workspace, () => shellFolder, jobs, monitors, search, memories);
        agents = new AgentTool(tools, workspace.Root);
        tools.Add([agents]);
        agents.Runs.Changed += () => tui.Post(ShowAgentList);
        // A subagent's answer comes like a background command's news (never dropped); its chat is
        // kept for the row that shows it.
        agents.Ended += (run, news) => {
            tui.Post(() => finished[run.Id] = run);
            Tell(news, keep: true);
        };
        tools.Ask = AskOutside;
        tools.Confirm = ConfirmChange;
        tools.ConfirmCommand = ConfirmCommand;
        tools.Output = (id, piece) => tui.Post(() => {
            live?.ToolOutput(id, piece);
            agentChat?.View.ToolOutput(id, piece);
        });
        tools.ConfirmMcp = ConfirmMcp;
        tools.AskWeb = AskWeb;
        tools.Add([todos]);
        todos.Changed += list => tui.Post(() => ShowTodos(list, turnOver: false));
        tools.ApprovePlan = ApprovePlan;
        tools.PlanModeChanged += () => tui.Post(() => PlanModeChanged?.Invoke());
        mcp.Changed += McpChanged;
        foreach (McpServer server in mcp.Servers)
            if (server.Status == McpStatus.Connected)
                tools.Add(server.Tools);
        session = NewSession(sessionId);
        foreach (string input in store.Inputs())
            history.Add(input);

        // As tall as the messages, so the prompt sits right under the last one; once they fill the
        // screen it scrolls and the prompt stays at the bottom.
        Log = tui.ScrollView(parent);
        tui.SetSize(Log, NativeMethods.SizeFit);
        tui.SetShrink(Log, true);
        tui.SetGap(Log, 1);
        tui.SetFocusable(Log, false);

        // A subagent's chat, in the messages' place while it's shown.
        agentLog = tui.ScrollView(parent);
        tui.SetSize(agentLog, NativeMethods.SizeFit);
        tui.SetShrink(agentLog, true);
        tui.SetGap(agentLog, 1);
        tui.SetFocusable(agentLog, false);
        tui.SetVisible(agentLog, false);

        // An empty row between the messages and the prompt.
        gap = tui.Panel(parent);
        tui.SetSize(gap, 1);
        tui.SetFocusable(gap, false);

        Spinner = tui.Spinner(parent);
        tui.SetSize(Spinner, 1);
        tui.SetText(Spinner, "Processing... (Esc to stop)");
        tui.SetVisible(Spinner, false);

        todoView = tui.TextView(parent);
        tui.SetFocusable(todoView, false);
        tui.SetVisible(todoView, false);

        // "@" in any word: the project's files and folders, refilled as the word changes.
        MentionPicker = tui.Completer(parent, '@', atStart: false);

        // A change the model wants to make, shown above the question about it.
        changeView = tui.TextView(parent);
        tui.SetBorder(changeView, true);
        tui.SetFocusable(changeView, false);
        tui.SetVisible(changeView, false);

        planView = tui.TextView(parent);
        tui.SetBorder(planView, true);
        tui.SetTitle(planView, "Plan");
        tui.SetMarkdown(planView, true);
        tui.SetFocusable(planView, false);
        tui.SetVisible(planView, false);

        topPicker = NewPicker(parent);

        // The prompt on a shaded box, with an empty shaded row above and below it.
        promptBox = tui.Panel(parent);
        tui.SetSize(promptBox, NativeMethods.SizeFit);
        long Shade(long panel)
        {
            tui.SetColors(panel, Colors.Default, palette.PromptBox);
            shaded.Add(panel);
            return panel;
        }
        void Pad()
        {
            long pad = Shade(tui.Panel(promptBox));
            tui.SetSize(pad, 1);
            tui.SetFocusable(pad, false);
        }
        Shade(promptBox);
        Pad();
        PromptRow = Shade(tui.Panel(promptBox, row: true));
        tui.SetSize(PromptRow, NativeMethods.SizeFit);
        Pad();
        mark = Shade(tui.TextView(PromptRow));
        tui.SetSize(mark, 3);
        tui.SetFocusable(mark, false);
        tui.AppendStyled(mark, " >", palette.Agent, attrs: 1);
        Prompt = Shade(tui.TextArea(PromptRow));
        tui.SetSize(Prompt, 0, 1);
        // Shift+Tab changes the permission mode.
        tui.SetShiftTabToApp(Prompt, true);
        // "/" commands: pops up right under the prompt.
        CommandPicker = tui.Completer(parent, '/', atStart: true);
        tui.CompleterSubmits(CommandPicker, true);
        FillCommands([]);
        tui.CompleterAttach(CommandPicker, Prompt);
        tui.CompleterAttach(MentionPicker, Prompt);

        Welcome();
    }

    // The subagents: "main" first, then one row each. Down from the prompt gets there; Enter shows
    // that chat in the messages' place, x twice stops the one picked, Esc goes back to the prompt.
    public long AgentList { get; private set; }

    // The subagents' list, on `parent` (the app puts it at the very bottom).
    public void AddAgentList(long parent)
    {
        AgentList = tui.List(parent);
        tui.SetVisible(AgentList, false);
    }
    private readonly AgentTool agents;
    private IReadOnlyList<AgentRun> listed = [];
    private int agentPicked;
    private bool onAgentList;
    private const int AgentRows = 4;
    // The first x was for this one.
    private int stopFor;
    private readonly DoubleTap stopAgent = new(TimeSpan.FromSeconds(2));

    // The subagent whose chat is shown (null: the main one's), and that chat, straight in its scroll
    // view like the main messages (a panel around them got cut).
    private readonly long agentLog;
    private AgentRun? viewing;
    private AgentChat? agentChat;
    // Subagents that ended, by id, for their row in the main chat.
    private readonly Dictionary<int, AgentRun> finished = [];

    private void ShowAgentList()
    {
        // Those that ended leave, but for the one shown: it leaves once another chat is.
        agents.Runs.RemoveEnded(viewing);
        listed = agents.Runs.All;
        if (viewing != null && !listed.Contains(viewing))
            ShowMainChat();
        tui.ListClear(AgentList);
        if (listed.Count == 0) {
            tui.SetVisible(AgentList, false);
            if (onAgentList)
                LeaveAgentList();
            return;
        }
        tui.ListAdd(AgentList, (viewing == null ? "» " : "  ") + "main");
        foreach (AgentRun run in listed)
            tui.ListAdd(AgentList, $"{(run == viewing ? "» " : "  ")}{AgentMark(run.State)} {run.Title} · " +
                (run.Running ? run.Status : $"{run.State.ToString().ToLowerInvariant()} · {run.Status}"));
        agentPicked = Math.Clamp(agentPicked, 0, listed.Count);
        tui.ListSelect(AgentList, agentPicked);
        tui.SetSize(AgentList, Math.Min(listed.Count + 1, AgentRows));
        tui.SetVisible(AgentList, shown);
        if (viewing is { Running: false })
            agentChat?.Finish();
    }

    private static string AgentMark(AgentState state) => state switch {
        AgentState.Running => "◐",
        AgentState.Done => "✓",
        AgentState.Stopped => "■",
        _ => "✗",
    };

    // Down from the prompt: false when there are no subagents.
    public bool EnterAgentList()
    {
        if (listed.Count == 0)
            return false;
        onAgentList = true;
        tui.Focus(AgentList);
        tui.Toast("↑/↓: pick its chat (then type to write to it) · x twice: stop it · Esc: back to the prompt", 3000);
        return true;
    }

    public void LeaveAgentList()
    {
        onAgentList = false;
        tui.Focus(Prompt);
    }

    public void AgentListMoved(int index) => agentPicked = index;

    // A key typed on the list goes to the prompt (only x is the list's own).
    public void TypeFromAgentList(int key)
    {
        LeaveAgentList();
        SetPrompt(PromptText + char.ConvertFromUtf32(key));
    }

    public bool ShowingAgent => viewing != null;

    // Enter on a row: that chat takes the messages' place (the focus stays on the list).
    public void OpenAgent(int index)
    {
        agentPicked = index;
        if (index <= 0 || index > listed.Count)
            ShowMainChat();
        else
            ShowAgentChat(listed[index - 1]);
        ShowAgentList();
    }

    // x on a row; the second x in a row stops it.
    public void StopPickedAgent()
    {
        if (agentPicked <= 0 || agentPicked > listed.Count) {
            tui.Toast("Pick a subagent to stop", 2000);
            return;
        }
        AgentRun run = listed[agentPicked - 1];
        if (!run.Running) {
            tui.Toast($"{run.Title} already ended", 2000);
            return;
        }
        if (stopFor != run.Id) {
            stopFor = run.Id;
            stopAgent.Press();
            tui.Toast($"Press x again to stop {run.Title}", 2000);
            return;
        }
        if (!stopAgent.Press()) {
            tui.Toast($"Press x again to stop {run.Title}", 2000);
            return;
        }
        stopFor = 0;
        run.Stop();
        tui.Toast($"Stopped {run.Title}", 1500);
    }

    private void ShowAgentChat(AgentRun run)
    {
        if (viewing == run)
            return;
        StopWatching();
        viewing = run;
        AgentChat chat = agentChat = new AgentChat(tui, palette, agentLog, run);
        foreach (ChatChunk chunk in run.Watch(chunk => tui.Post(() => {
                     if (agentChat == chat)
                         chat.Add(chunk);
                 })))
            chat.Add(chunk);
        tui.SetVisible(Log, false);
        tui.SetVisible(agentLog, shown);
    }

    // A subagent's chat on `parent`: its task, then its answers, with what the user wrote to it between.
    private sealed class AgentChat
    {
        private readonly Tui tui;
        private readonly Palette palette;
        private readonly long parent;
        private readonly string title;
        private ReplyStream reply;
        private bool finished;

        public List<long> Items { get; } = [];
        public TuiReplyView View { get; private set; }

        public AgentChat(Tui tui, Palette palette, long parent, AgentRun run)
        {
            this.tui = tui;
            this.palette = palette;
            this.parent = parent;
            title = run.Title;
            Items.Add(Message("task", palette.User, run.Task));
            (View, reply) = Answer();
        }

        private long Message(string label, int color, string text)
        {
            long message = tui.Message(parent, label, color);
            tui.SetText(message, text);
            return message;
        }

        private (TuiReplyView, ReplyStream) Answer()
        {
            long answer = tui.Message(parent, title, palette.Agent);
            Items.Add(answer);
            var view = new TuiReplyView(tui, answer, palette);
            return (view, new ReplyStream(view));
        }

        public void Add(ChatChunk chunk)
        {
            if (chunk.Kind != ChunkKind.Steer) {
                reply.Add(chunk);
                return;
            }
            reply.Finish();
            Items.Add(Message("you", palette.User, chunk.Text));
            (View, reply) = Answer();
            finished = false;
        }

        public void Finish()
        {
            if (finished)
                return;
            finished = true;
            reply.Finish();
        }
    }

    // The user's message to the subagent whose chat is shown: false when none is.
    public bool SendToAgent(string text)
    {
        if (viewing is not { } run)
            return false;
        bool working = run.Running;
        if (!run.Send(text))
            tui.Toast($"{run.Title} can't hear any more", 2500, palette.Error);
        else if (working)
            tui.Toast($"Sent to {run.Title}: it gets it at its next step", 2500);
        return true;
    }

    // Back to the main conversation's messages.
    public void ShowMainChat()
    {
        if (viewing == null)
            return;
        StopWatching();
        tui.SetVisible(agentLog, false);
        tui.SetVisible(Log, shown);
        ShowAgentList();
    }

    private void StopWatching()
    {
        viewing?.Unwatch();
        viewing = null;
        foreach (long item in agentChat?.Items ?? [])
            tui.Destroy(item);
        agentChat = null;
    }

    public void FillCommands(IReadOnlyList<CustomCommand> custom)
    {
        tui.CompleterClear(CommandPicker);
        foreach (var (name, arguments, description) in CustomCommands.Suggestions(custom))
            tui.CompleterAdd(CommandPicker, name, arguments, description);
    }

    // A new style: the prompt box takes its colors and effect, and the messages are drawn again in
    // its colors (once the running answer is done, if there's one).
    public void SetStyle(Palette style, IConnection connection)
    {
        foreach (long panel in shaded)
            tui.SetEffect(panel, style.Effect);
        if (style == palette)
            return;
        palette = style;
        foreach (long panel in shaded)
            tui.SetColors(panel, Colors.Default, palette.PromptBox);
        ShowMark();
        if (Streaming)
            restyleWith = connection;
        else
            Redraw(connection);
    }

    private void Redraw(IConnection connection)
    {
        ClearScreen();
        Replay(connection, entries);
    }

    private void RedrawIfRestyled()
    {
        if (restyleWith is not { } connection)
            return;
        restyleWith = null;
        Redraw(connection);
    }

    public void Show(bool visible)
    {
        ClosePicker();
        tui.SetVisible(Log, visible && viewing == null);
        tui.SetVisible(agentLog, visible && viewing != null);
        tui.SetVisible(AgentList, visible && listed.Count > 0);
        tui.SetVisible(gap, visible);
        tui.SetVisible(promptBox, visible);
        shown = visible;
        tui.SetVisible(JobBar, visible && background.Count > 0);
        tui.SetVisible(Spinner, visible && Streaming);
        ShowTodos(todos.Items, turnOver: !Streaming);
        if (visible)
            tui.Focus(Prompt);
    }

    // While something runs, the message waits in the queue (shown dimmed under the chat) and goes in
    // at the next step; else it starts a new answer.
    public void Send(IConnection connection, string prompt)
    {
        if (Streaming) {
            session.Queue(prompt);
            queuedWith = connection;
            ShowQueued(prompt);
            return;
        }
        // The context is nearly full: compact first. Stopped, the prompt goes back to be sent again.
        if (session.CanCompact && Compaction.Due(Usage, ContextSize, AutoCompact)) {
            Compact(connection, "", stopped => {
                if (stopped)
                    SetPrompt(prompt);
                else
                    SendNow(connection, prompt);
            });
            return;
        }
        SendNow(connection, prompt);
    }

    private void SendNow(IConnection connection, string prompt)
    {
        paused = false;
        long you = Add(tui.Message(Log, "you", palette.User), prompt);
        Turn(connection, prompt, you);
    }

    // The model's turn: for the prompt (the user's message `you`), or (null) for the events waiting.
    // Events that come in during it show as their own messages, and the answer goes on below them.
    private void Turn(IConnection connection, string? prompt, long you = 0)
    {
        // Made when the answer's first piece comes (at once for a prompt).
        TuiReplyView? view = null;
        ReplyStream? reply = null;
        ReplyStream Reply()
        {
            if (reply == null) {
                view = new TuiReplyView(tui, Add(tui.Message(Log, ModelName(connection), palette.Agent), ""), palette);
                live = view;
                reply = new ReplyStream(view);
            }
            return reply;
        }
        void Show(ChatChunk chunk)
        {
            if (chunk.Kind is not (ChunkKind.Event or ChunkKind.Steer)) {
                Reply().Add(chunk);
                return;
            }
            reply?.Finish();
            reply = null;
            if (chunk.Kind == ChunkKind.Event) {
                ShowEvent(chunk.Text);
                return;
            }
            // A queued message went in: it shows as the user's, and the answer goes on below it.
            DropQueuedView(0);
            Add(tui.Message(Log, "you", palette.User), chunk.Text);
        }
        if (prompt != null)
            Reply();
        tui.SetText(Spinner, Processing(null));
        lastSpeed = null;
        tui.SetVisible(Spinner, true);

        var cancel = new CancellationTokenSource();
        streaming = cancel;
        TurnStarted?.Invoke();
        ChatSession talking = session;
        _ = Task.Run(async () => {
            string? error = null;
            bool stopped = false;
            try {
                IAsyncEnumerable<ChatChunk> chunks;
                if (prompt != null) {
                    Attached attached = await Mentions.AttachAsync(prompt, tools, workspace, cancel.Token);
                    tui.Post(() => ShowAttached(you, attached.Paths));
                    chunks = talking.SendAsync(connection, attached.ForModel, cancel.Token, prompt);
                }
                else
                    chunks = talking.SendEventsAsync(connection, cancel.Token);
                await foreach (ChatChunk chunk in chunks)
                    tui.Post(() => Show(chunk));
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) {
                stopped = true;
                tui.Post(() => {
                    view?.StopTools();
                    Reply().Note("\n(stopped)", palette.Error, Dim);
                });
            }
            catch (Exception e) {
                error = e is ConnectionException ? e.Message : $"{e.GetType().Name}: {e.Message}";
            }
            tui.Post(() => {
                if (!stopped)
                    TurnEnded?.Invoke(error != null ? TurnEnd.Failed : TurnEnd.Answered);
                if (error != null)
                    Reply().Note("\n" + error, palette.Error, 0);
                if (ShowSpeed && lastSpeed != null && reply != null)
                    reply.Note("\n" + UsageText.Speed(lastSpeed), palette.Dim, Dim);
                reply?.Finish();
                tui.SetVisible(Spinner, false);
                streaming = null;
                live = null;
                cancel.Dispose();
                if (talking == session)
                    ShowTodos(todos.Items, turnOver: true);
                if (talking == session)
                    AfterRun(stopped || error != null);
                RedrawIfRestyled();
                EventsWaiting();
            });
        });
    }

    // Monitors: their events join the conversation. With the model idle, they start a turn; while it
    // works, they join at its next step. After the user stopped an answer, they wait for the next prompt.
    private readonly Monitors monitors;
    private bool paused;
    public Monitors Monitors => monitors;
    // Where turns started by events go.
    public Func<IConnection>? Connection { get; set; }

    private void OnMonitorEvent(OutputMonitor monitor, string text) => Tell(text);

    // A background command (the model's, or the user's) ended: the model hears how, like a monitor's event.
    private void OnJobEnded(Job job)
    {
        if (JobNews.For(job, monitors.Watching(job)) is { } text)
            Tell(text);
    }

    // Any thread: an event for the model.
    private void Tell(string text, bool keep = false) => tui.Post(() => {
        session.Notify(text, keep);
        EventsWaiting();
    });

    private void EventsWaiting()
    {
        if (Streaming || !session.HasEvents || Connection == null)
            return;
        if (paused) {
            tui.Toast("News from the background (a command or a subagent): it goes with your next message", 3000);
            return;
        }
        Turn(Connection(), null);
    }

    // A subagent ended: one row, "Agent find it #2 completed", that opens on its whole chat (only its
    // news, when the session was loaded), in a box of its own that scrolls.
    private void ShowAgentNews(AgentNews news)
    {
        const int MostRows = 15;
        long card = Add(tui.Expander(Log, $"{AgentMark(news.State)} {news.Row}"), "");
        tui.ExpanderMarkColor(card, news.State == AgentState.Done ? palette.Shell : palette.Error);
        tui.SetFocusable(card, false);
        long box = tui.ScrollView(card);
        tui.SetGap(box, 1);
        tui.SetFocusable(box, false);
        int rows;
        if (finished.TryGetValue(news.Id, out AgentRun? run)) {
            var chat = new AgentChat(tui, palette, box, run);
            IReadOnlyList<ChatChunk> said = run.Said;
            foreach (ChatChunk chunk in said)
                chat.Add(chunk);
            chat.Finish();
            // About its height: the lines, a row per tool, two per message.
            rows = Lines(run.Task) + said.Sum(c => c.Kind switch {
                ChunkKind.Text => c.Text.Count(ch => ch == '\n'),
                ChunkKind.ToolCall => 1,
                ChunkKind.Steer => Lines(c.Text) + 3,
                _ => 0,
            }) + 5;
        }
        else {
            long body = tui.TextView(box);
            tui.SetFocusable(body, false);
            tui.SetText(body, news.Body);
            rows = Lines(news.Body);
        }
        tui.SetSize(box, Math.Clamp(rows, 2, MostRows));
    }

    private static int Lines(string text) => text.Count(c => c == '\n') + 1;

    // An event as its own message, from "monitor", "job" or "agent" (its first word): the first line in
    // bold, then the lines that came with it.
    private void ShowEvent(string text)
    {
        if (AgentNews.Of(text) is { } news) {
            ShowAgentNews(news);
            return;
        }
        string from = text.StartsWith("[job ") ? "job" : text.StartsWith("[agent ") ? "agent" : "monitor";
        long message = Add(tui.Message(Log, from, palette.Shell), "");
        long body = tui.TextView(message);
        tui.SetFocusable(body, false);
        string[] lines = text.Split('\n');
        tui.AppendStyled(body, lines[0], palette.Shell, attrs: 1);
        foreach (string line in lines.Skip(1).Take(PreviewLines))
            tui.AppendStyled(body, "\n" + line, palette.Dim);
        if (lines.Length - 1 > PreviewLines)
            tui.AppendStyled(body, $"\n… {lines.Length - 1 - PreviewLines} more lines", palette.Dim, Dim);
    }

    // /compact: the model sums up the conversation and goes on from the summary; the old messages
    // stay on screen above it. Esc stops it and leaves everything as it was. `then` gets whether it
    // was stopped.
    public void Compact(IConnection connection, string focus, Action<bool>? then = null)
    {
        if (Streaming) {
            tui.Toast("Still busy. Esc stops it.");
            return;
        }
        if (!session.CanCompact) {
            tui.Toast("Nothing to compact yet");
            return;
        }

        busy = "Compacting...";
        tui.SetText(Spinner, Processing(null));
        tui.SetVisible(Spinner, true);

        var cancel = new CancellationTokenSource();
        streaming = cancel;
        ChatSession compacting = session;
        _ = Task.Run(async () => {
            string? summary = null;
            string? error = null;
            try {
                summary = await compacting.CompactAsync(connection, focus, cancel.Token);
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
            catch (Exception e) {
                error = e is ConnectionException ? e.Message : $"{e.GetType().Name}: {e.Message}";
            }
            tui.Post(() => {
                busy = "Processing...";
                tui.SetVisible(Spinner, false);
                tui.SetText(Spinner, Processing(null));
                streaming = null;
                cancel.Dispose();
                if (compacting != session)
                    return;
                if (summary != null)
                    ShowCompacted(summary);
                else if (error != null)
                    tui.Toast("Couldn't compact: " + error, 5000, palette.Error);
                else
                    tui.Toast("Compacting stopped, nothing changed", 2000);
                then?.Invoke(summary == null && error == null);
                // Messages typed meanwhile: sent now, or back in the prompt when it didn't work out.
                if (!Streaming)
                    AfterRun(summary == null);
                EventsWaiting();
            });
        });
    }

    // A line across the chat where the model's memory starts over; the summary folds out of it.
    private void ShowCompacted(string summary)
    {
        long divider = Add(tui.Expander(Log, "── Conversation compacted · summary ──"), "");
        tui.SetColors(divider, palette.Dim, Colors.Default);
        tui.ExpanderMarkColor(divider, palette.Dim);
        tui.SetFocusable(divider, false);
        long text = tui.TextView(divider);
        tui.SetMarkdown(text, true);
        tui.SetFocusable(text, false);
        tui.AppendText(text, summary);
    }

    private const int TodoRows = 8;
    private const int Strike = 1 << 5;

    // The list while there is one; once the turn is over, a list with everything done goes away.
    private void ShowTodos(IReadOnlyList<TodoItem> list, bool turnOver)
    {
        bool show = this.shown && list.Count > 0 && !(turnOver && TodoList.AllDone(list));
        tui.SetVisible(todoView, show);
        if (!show)
            return;
        var (shown, more) = TodoList.Window(list, TodoRows);
        int width = Math.Max(10, ScreenWidth() - 1);
        tui.SetText(todoView, "");
        for (int i = 0; i < shown.Count; ++i) {
            TodoItem item = shown[i];
            string line = Shorten($" {TodoList.Mark(item.Status)} {item.Content}", width);
            var (color, attrs) = item.Status switch {
                TodoStatus.InProgress => (palette.Agent, 1),
                TodoStatus.Completed => (palette.Dim, Dim | Strike),
                _ => (Colors.Default, 0),
            };
            tui.AppendStyled(todoView, (i > 0 ? "\n" : "") + line, color, attrs);
        }
        if (more > 0)
            tui.AppendStyled(todoView, $"\n   … {more} more", palette.Dim, Dim);
        tui.SetSize(todoView, shown.Count + (more > 0 ? 1 : 0));
    }

    // A list from a saved session (or none), shown as it was when the turn ended.
    private void RestoreTodos(IReadOnlyList<SessionEntry> saved)
    {
        todos.Items = TodoList.Last(saved);
        ShowTodos(todos.Items, turnOver: true);
    }

    // The connection of the last queued message, for sending the queue once a "!" run ends.
    private IConnection? queuedWith;
    // The queued messages on screen, oldest first, like the session's queue.
    private readonly List<long> queuedViews = [];

    private void ShowQueued(string text)
    {
        long message = Add(tui.Message(Log, "you · queued (Up: take back)", palette.Dim), "");
        long view = tui.TextView(message);
        tui.SetFocusable(view, false);
        tui.AppendStyled(view, text, palette.Dim, Dim);
        queuedViews.Add(message);
    }

    private void DropQueuedView(int index)
    {
        if (index < 0 || index >= queuedViews.Count)
            return;
        long message = queuedViews[index];
        queuedViews.RemoveAt(index);
        items.Remove(message);
        tui.Destroy(message);
    }

    // Once nothing runs: after a stop or an error, the queued messages go back in the prompt (to send
    // again or change); else they're sent together, as one message.
    private void AfterRun(bool broken)
    {
        IReadOnlyList<string> queued = session.TakeQueued();
        while (queuedViews.Count > 0)
            DropQueuedView(0);
        if (queued.Count == 0)
            return;
        if (broken)
            SetPrompt(string.Join("\n\n", queued.Append(PromptText).Where(t => t.Length > 0)));
        else if (queuedWith != null)
            Send(queuedWith, string.Join("\n\n", queued));
    }

    // Up on an empty prompt: the newest queued message back in the prompt, out of the queue.
    public bool TakeBackQueued()
    {
        if (session.TakeBack() is not { } text)
            return false;
        DropQueuedView(queuedViews.Count - 1);
        SetPrompt(text);
        return true;
    }

    // "!command": runs in the project folder, the output streams in, and the model sees it with the next prompt.
    public void RunShell(string command)
    {
        if (Shell.Background(command) is { } background) {
            StartJob(background);
            return;
        }
        if (Streaming) {
            tui.Toast("Still busy. Esc stops it.");
            return;
        }
        if (command.Length == 0) {
            tui.Toast("Type a command after the !");
            return;
        }

        MoveShell(Shell.NextFolder(shellFolder, null, workspace), null);
        ShellBox output = ShellMessage(command);
        long hint = BackgroundHint(tui, output.Message, palette);
        string folder = shellFolder;
        tui.SetText(Spinner, "Running... (Esc to stop)");
        tui.SetVisible(Spinner, true);

        var cancel = new CancellationTokenSource();
        streaming = cancel;
        TurnStarted?.Invoke();
        ChatSession running = session;
        _ = Task.Run(async () => {
            ShellRun? run = null;
            Job? moved = null;
            string? error = null;
            try {
                // Moved, it's the user's job: the model hears when it ends.
                ForegroundRun here = jobs.RunHere(command, folder,
                    Shell.Limited(Shell.MaxOutput, piece => tui.Post(() => AppendOutput(output, piece))), job => job.ByUser = true);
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
            tui.Post(() => {
                tui.Destroy(hint);
                if (run != null) {
                    TurnEnded?.Invoke(TurnEnd.CommandDone);
                    running.AddShell(run);
                    ShowExitCode(output, run.ExitCode);
                    MoveShell(Shell.NextFolder(folder, run.EndedIn, workspace), output);
                }
                else if (moved != null) {
                    TurnEnded?.Invoke(TurnEnd.CommandDone);
                    running.AddNote(JobNews.Started(moved, moved: true));
                    AppendLines(output, $"Moved to the background as job {moved.Id} · /jobs shows its output", palette.Dim, Dim);
                }
                else
                    AppendLines(output, error ?? "", palette.Error);
                tui.SetVisible(Spinner, false);
                tui.SetText(Spinner, Processing(null));
                streaming = null;
                cancel.Dispose();
                if (running == session)
                    AfterRun(run == null);
                RedrawIfRestyled();
                EventsWaiting();
            });
        });
    }

    // Ctrl+B: the commands running now (a "!command", the model's run_command) go on as jobs.
    public void MoveToBackground()
    {
        IReadOnlyList<Job> moved = jobs.MoveToBackground();
        tui.Toast(moved.Count == 0 ? "No command running to move to the background"
            : $"Moved to the background: {string.Join(", ", moved.Select(j => $"job {j.Id}"))} · /jobs shows them", 3000);
    }

    // "!command &": runs in the background, as a job (/jobs shows it). The model hears when it ends.
    private void StartJob(string command)
    {
        MoveShell(Shell.NextFolder(shellFolder, null, workspace), null);
        ShellBox output = ShellMessage(command + " &");
        Job job = jobs.Start(command, shellFolder, started => started.ByUser = true);
        session.AddNote(JobNews.Started(job, moved: false));
        AppendLines(output, $"Started in the background as job {job.Id} · /jobs shows its output", palette.Dim, Dim);
    }

    // The background commands and the monitors watching them, newest first (active monitors on top);
    // picking one shows it and can stop it.
    public void OpenJobs()
    {
        var watching = monitors.All.Reverse().OrderByDescending(m => m.Active).ToList();
        var all = jobs.All.Reverse().ToList();
        if (all.Count == 0) {
            tui.Toast("No commands in the background");
            return;
        }
        var rows = watching.Select(MonitorRow).Concat(all.Select(JobRow));
        backToList = OpenJobs;
        OpenPicker("Monitors and jobs", rows, 0, index => {
            if (index < watching.Count)
                ShowMonitor(watching[index]);
            else
                ShowJob(all[index - watching.Count]);
        });
    }

    // From the bar: only the jobs, newest first.
    public void OpenJobList()
    {
        var all = jobs.All.Reverse().ToList();
        if (all.Count == 0) {
            tui.Toast("No commands in the background");
            return;
        }
        backToList = OpenJobList;
        OpenPicker("Jobs", all.Select(JobRow), 0, index => ShowJob(all[index]));
    }

    // From the bar: only the monitors, active ones on top.
    public void OpenMonitorList()
    {
        var watching = monitors.All.Reverse().OrderByDescending(m => m.Active).ToList();
        if (watching.Count == 0) {
            tui.Toast("No monitors");
            return;
        }
        backToList = OpenMonitorList;
        OpenPicker("Monitors", watching.Select(MonitorRow), 0, index => ShowMonitor(watching[index]));
    }

    private static string MonitorRow(OutputMonitor m) =>
        $"m{m.Id} {(m.Active ? "●" : "○")} {(m.Active ? "watching" : "ended"),-24}  " +
        $"job {m.Job.Id}{(m.Filter != null ? $" /{m.Filter}/" : ", every line")} · {ReadFileTool.Plural(m.Events, "event")}";

    private static string JobRow(Job j) =>
        $"{j.Id,-3}{(j.Running ? "●" : "○")} {j.State,-24}  {Shorten(j.Command.ReplaceLineEndings(" "), 60)}";

    // The list "Back to the list" goes to: the one the details were opened from.
    private Action backToList = () => { };

    private void ShowJob(Job job)
    {
        (string, int)[] lines = [("$ " + job.Command.ReplaceLineEndings(" "), palette.Shell),
            .. job.Tail(JobLines).Select(line => (line, palette.Dim)),
            .. job.LogPath != null ? new[] { ("All of it: " + Path.GetFullPath(job.LogPath), palette.Shell) } : []];
        ShowDetails($"Job {job.Id} · {job.State}", job.Folder, lines);
        ShowStoppable($"Job {job.Id}", job.Running, () => {
            job.Stop();
            tui.Toast($"Stopped job {job.Id}", 1500);
        });
    }

    private void ShowMonitor(OutputMonitor monitor)
    {
        ShowDetails($"Monitor {monitor.Id} · {(monitor.Active ? "watching" : "ended")} · {ReadFileTool.Plural(monitor.Events, "event")}",
            monitor.Job.Folder, [
                ($"Job {monitor.Job.Id} ({monitor.Job.State}): $ {monitor.Job.Command.ReplaceLineEndings(" ")}", palette.Shell),
                (monitor.Filter != null ? $"Lines matching /{monitor.Filter}/ go to the model." : "Every line goes to the model.", palette.Dim),
                ("Stopping it leaves the job running.", palette.Dim),
            ]);
        ShowStoppable($"Monitor {monitor.Id}", monitor.Active, () => {
            monitor.Stop();
            tui.Toast($"Stopped monitor {monitor.Id}", 1500);
        });
    }

    // Under the details: back to the list, stop it (while it runs), close.
    private void ShowStoppable(string what, bool running, Action stop)
    {
        string[] rows = running ? ["Back to the list", "Stop it", "Close"] : ["Back to the list", "Close"];
        OpenPicker($"{what}", rows, 0, index => {
            HideDetails();
            if (index == 0)
                backToList();
            else if (running && index == 1)
                stop();
        }, HideDetails);
    }

    private const int JobLines = 12;

    // `note` (the command's output) says so when the folder had to go back to the project's.
    private void MoveShell((string Folder, bool Reset) next, ShellBox? note)
    {
        if (next.Reset && note != null)
            AppendLines(note, $"Back in the project folder: {workspace.Root}", palette.Dim, Dim);
        if (next.Folder == shellFolder)
            return;
        shellFolder = next.Folder;
        ShowWelcomeInfo();
    }

    // A gray line per path an @mention attached, under the user's message.
    private void ShowAttached(long message, IReadOnlyList<(string Path, string Summary)> paths)
    {
        foreach (var (path, summary) in paths)
            tui.AppendStyled(message, $"\n@{path} · {summary}", palette.Dim, Dim);
    }

    // The word after "@" changed: the paths that fit it. A fresh "@" lists the project again.
    public void FillMentions(string query)
    {
        if (query.Length == 0 || mentionPaths.Count == 0)
            mentionPaths = Mentions.Listing(workspace);
        tui.CompleterClear(MentionPicker);
        foreach (string path in Mentions.Candidates(mentionPaths, query))
            tui.CompleterAdd(MentionPicker, path);
    }

    // A "!command" on screen: "$ command" on top, the output under it in a box of up to OutputRows
    // that scrolls (the command stays put).
    private sealed class ShellBox(long message, long output)
    {
        public long Message { get; } = message;
        public long Output { get; } = output;
        public int Lines { get; set; }
    }

    private ShellBox ShellMessage(string command)
    {
        long message = Add(tui.Message(Log, "shell", palette.Shell), "");
        long line = tui.TextView(message);
        tui.SetFocusable(line, false);
        tui.AppendStyled(line, "$ " + command, palette.Shell, attrs: 1);
        long output = tui.TextView(message);
        tui.SetFocusable(output, false);
        tui.SetSize(output, 0);
        return new ShellBox(message, output);
    }

    // Lines into the box, which grows up to OutputRows.
    private void AppendLines(ShellBox box, string lines, int color, int attrs = 0)
    {
        tui.AppendStyled(box.Output, (box.Lines > 0 ? "\n" : "") + lines, color, attrs);
        box.Lines += lines.Split('\n').Length;
        tui.SetSize(box.Output, Math.Min(box.Lines, OutputRows));
    }

    // Rows a command's output box takes at most; past that it scrolls.
    private const int OutputRows = 9;

    // Under a command while it runs.
    private static long BackgroundHint(Tui tui, long parent, Palette palette)
    {
        long hint = tui.TextView(parent);
        tui.SetFocusable(hint, false);
        tui.AppendStyled(hint, "(Ctrl+B to run in background)", palette.Dim, Dim);
        return hint;
    }

    private void AppendOutput(ShellBox box, string piece)
    {
        if (piece.TrimEnd('\n') is { Length: > 0 } lines)
            AppendLines(box, lines, palette.Dim);
    }

    private void ShowExitCode(ShellBox box, int exitCode)
    {
        if (exitCode != 0)
            AppendLines(box, $"exit code {exitCode}", palette.Error);
    }

    private const int Italic = 1 << 3;
    private const int Dim = 1 << 4;

    // The pieces of one answer, inside its message: folded thinking boxes and markdown text.
    // Lives on the UI thread: every call comes through a post.
    private sealed class TuiReplyView(Tui tui, long message, Palette palette) : IReplyView
    {
        private long thinking;
        private long thoughts;
        private long text;

        public void BeginThought()
        {
            // All gray: thinking is background, the answer stands out.
            thinking = tui.Expander(message, "Thinking...");
            tui.SetColors(thinking, palette.Dim, Colors.Default);
            tui.ExpanderMarkColor(thinking, palette.Dim);
            // Blocks open with a click on the arrow; the focus stays in the prompt.
            tui.SetFocusable(thinking, false);
            thoughts = tui.TextView(thinking);
            tui.SetFocusable(thoughts, false);
        }

        public void AppendThought(string piece) => tui.AppendStyled(thoughts, piece, palette.Dim, Italic);

        public void EndThought(TimeSpan took) =>
            tui.SetTitle(thinking, $"Thought for {Math.Max(1, (int)Math.Round(took.TotalSeconds))}s");

        public void BeginText()
        {
            text = tui.TextView(message);
            tui.SetMarkdown(text, true);
            tui.SetFocusable(text, false);
        }

        public void AppendText(string piece) => tui.AppendText(text, piece);

        public void AppendNote(string note, int color, int attrs) => tui.AppendStyled(text, note, color, attrs);

        // Folded cards: the title says what ran and how it went, the inside shows the start of the output.
        // A command's output shows inside while it runs (its line count in the title).
        private sealed class Card(long view, string title)
        {
            public long View { get; } = view;
            public string Title { get; } = title;
            public long Output { get; set; }
            // "(Ctrl+B to run in background)", under the output while it runs.
            public long Hint { get; set; }
            public int Lines { get; set; }
            // A command the model waits for: open from the start, the output in a box of up to OutputRows.
            public bool Command { get; init; }
            public int Shown { get; set; }
        }

        private readonly Dictionary<string, Card> tools = [];

        public void BeginTool(ToolCall call, string title)
        {
            long card = tui.Expander(message, "… " + title);
            tui.ExpanderMarkColor(card, palette.User);
            tui.SetFocusable(card, false);
            string? command = ForegroundCommand(call);
            tools[call.Id] = new Card(card, title) { Command = command != null };
            if (command == null)
                return;
            tui.Expand(card, true);
            long line = tui.TextView(card);
            tui.SetFocusable(line, false);
            tui.AppendStyled(line, "$ " + command.ReplaceLineEndings(" ⏎ "), palette.Shell);
            tools[call.Id].Output = tui.TextView(card);
            tui.SetFocusable(tools[call.Id].Output, false);
            tui.SetSize(tools[call.Id].Output, 0);
            tools[call.Id].Hint = BackgroundHint(tui, card, palette);
        }

        // The command line of a run_command the model waits for; null for anything else.
        private static string? ForegroundCommand(ToolCall call)
        {
            if (call.Name != "run_command")
                return null;
            try {
                var arguments = System.Text.Json.Nodes.JsonNode.Parse(call.Arguments) as System.Text.Json.Nodes.JsonObject;
                if (arguments == null || ToolBox.Flag(arguments, "background"))
                    return null;
                return ToolBox.Text(arguments, "command")?.Trim();
            }
            catch (System.Text.Json.JsonException) {
                return null;
            }
        }

        private void FitOutput(Card card, int lines) => tui.SetSize(card.Output, Math.Clamp(lines, 1, OutputRows));

        public void ToolOutput(string id, string piece)
        {
            if (!tools.TryGetValue(id, out Card? card))
                return;
            card.Lines += piece.Count(c => c == '\n');
            tui.SetTitle(card.View, $"… {card.Title} · {ReadFileTool.Plural(card.Lines, "line")}");
            if (card.Shown > LiveChars)
                return;
            if (card.Output == 0) {
                card.Output = tui.TextView(card.View);
                tui.SetFocusable(card.Output, false);
            }
            // The newline goes before the next line, not after this one: no empty row at the end.
            string text = card.Shown + piece.Length > LiveChars ? "… (more output)" : piece.EndsWith('\n') ? piece[..^1] : piece;
            tui.AppendStyled(card.Output, (card.Shown > 0 ? "\n" : "") + text, palette.Dim);
            card.Shown += piece.Length;
            if (card.Command)
                FitOutput(card, card.Lines);
        }

        public void EndTool(ToolCall call, ToolResult result)
        {
            if (!tools.Remove(call.Id, out Card? card))
                return;
            if (card.Hint != 0)
                tui.Destroy(card.Hint);
            tui.SetTitle(card.View, $"{(result.Ok ? "✓" : "✗")} {card.Title} · {result.Summary}");
            // A command's card folds once it's done (or moved): its output stays inside, a click away.
            // Only a command that said nothing (or never ran) gets the result put in.
            if (card.Command)
                tui.Expand(card.View, false);
            if (card.Command && card.Shown > 0)
                return;
            if (card.Command) {
                string text = result.Ok ? "(no output)" : result.Text.TrimEnd('\n');
                tui.AppendStyled(card.Output, text, result.Ok ? palette.Dim : palette.Error);
                FitOutput(card, text.Split('\n').Length);
                return;
            }
            long output = card.Output;
            if (output == 0) {
                output = tui.TextView(card.View);
                tui.SetFocusable(output, false);
            }
            else
                tui.SetText(output, "");
            tui.AppendStyled(output, Preview(result.Text), result.Ok ? palette.Dim : palette.Error);
        }

        // The answer was stopped: tools still running (or waiting for an OK) say so.
        public void StopTools()
        {
            foreach (Card card in tools.Values) {
                if (card.Hint != 0)
                    tui.Destroy(card.Hint);
                if (card.Command)
                    tui.Expand(card.View, false);
                tui.SetTitle(card.View, $"✗ {card.Title} · stopped");
            }
            tools.Clear();
        }

        private const int LiveChars = 20_000;

        // A subagent's card says what it's doing in its title; it stays folded.
        public void ToolStatus(ToolCall call, string status)
        {
            if (tools.TryGetValue(call.Id, out Card? card))
                tui.SetTitle(card.View, $"… {card.Title} · {status}");
        }

        private static string Preview(string text)
        {
            string[] lines = text.TrimEnd('\n').Split('\n');
            if (lines.Length <= PreviewLines)
                return string.Join('\n', lines);
            return string.Join('\n', lines.Take(PreviewLines)) + $"\n… {lines.Length - PreviewLines} more lines";
        }
    }

    private const int PreviewLines = 20;

    // Monitor events then wait for the user's next message, so they don't start the model again at once.
    public void Stop()
    {
        if (streaming == null)
            return;
        paused = true;
        streaming.Cancel();
    }

    // Each session saves into its own file, even when a stopped answer lands after a switch.
    // The session on screen, entry by entry, for going back (Esc).
    private readonly List<SessionEntry> entries = [];

    private ChatSession NewSession(string id)
    {
        // Built again for each session, so changed instructions, memories and MCP servers count.
        systemPrompt = SystemPrompt.Build(workspace.Root, Instructions.Find(workspace.Root, Instructions.UserFolder), memories,
            mcp.Servers.Count > 0);
        var created = new ChatSession(tools, systemPrompt, new Checkpoints(store.CheckpointsFolder(id)));
        created.HistoryIndex = () => entries.Count;
        created.CheckpointFailed += error => tui.Post(() => tui.Toast($"Couldn't save a checkpoint: {error}", 4000, palette.Error));
        created.Added += entry => {
            Save(() => store.Append(id, entry));
            tui.Post(() => {
                if (created == session)
                    entries.Add(entry);
            });
        };
        created.Draft += entry => Save(() => store.AppendDraft(id, entry));
        created.DraftText += text => Save(() => store.AppendDraftText(id, text));
        created.Dropped += () => Save(() => store.AppendDropped(id));
        created.UsageChanged += usage => tui.Post(() => {
            if (created == session)
                ShowUsage(usage);
        });
        return created;
    }

    private void ShowUsage(ChatUsage usage)
    {
        Usage = usage;
        if (usage.Live != null)
            lastSpeed = usage.Live;
        if (streaming != null)
            tui.SetText(Spinner, Processing(usage.Live));
        UsageChanged?.Invoke();
    }

    private string Processing(ChatStats? live) =>
        busy + (ShowSpeed && live != null ? " " + UsageText.Speed(live) : "") + " (Esc to stop)";

    private void Save(Action write)
    {
        try {
            write();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            tui.Post(() => tui.Toast($"Couldn't save the session: {e.Message}", 4000, palette.Error));
        }
    }

    // A saved session, newest first, back on screen and in the model's context.
    public void Resume(IConnection connection, string id)
    {
        Stop();
        agents.Runs.DropAll();
        finished.Clear();
        IReadOnlyList<SessionEntry> entries = store.Load(id);
        ClearScreen();
        sessionId = id;
        session = NewSession(id);
        ShowUsage(ChatUsage.None);
        session.Load(Compaction.ForModel(entries));
        this.entries.Clear();
        this.entries.AddRange(entries);
        Replay(connection, entries);
        RestoreTodos(entries);
        tui.Toast("Resumed", 1500);
    }

    // The newest saved session of this folder; false when there's none.
    public bool ContinueLast(IConnection connection)
    {
        if (store.List() is not [var last, ..])
            return false;
        Resume(connection, last.Id);
        return true;
    }

    public void OpenSessions(IConnection connection)
    {
        var sessions = store.List().Where(s => s.Id != sessionId).ToList();
        if (sessions.Count == 0) {
            tui.Toast("No other saved sessions in this folder");
            return;
        }
        OpenPicker("Sessions",
            sessions.Select(s => $"{s.Updated:dd MMM HH:mm}  {Shorten(s.Title, 50)}  · {s.Messages} messages"),
            0, index => Resume(connection, sessions[index].Id));
    }

    private static string Shorten(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";

    // Draws saved messages the way they looked when they streamed.
    private void Replay(IConnection connection, IReadOnlyList<SessionEntry> entries)
    {
        TuiReplyView? reply = null;
        foreach (SessionEntry entry in entries) {
            ChatMessage m = entry.Message;
            switch (m.Role) {
            case ChatRole.User when entry.Event:
                ShowEvent(m.Content);
                reply = null;
                break;
            case ChatRole.User when entry.Summary is { } summary:
                ShowCompacted(summary);
                reply = null;
                break;
            case ChatRole.User when entry.Shell is { } run:
                ShellBox output = ShellMessage(run.Command);
                AppendOutput(output, run.Output);
                ShowExitCode(output, run.ExitCode);
                reply = null;
                break;
            case ChatRole.User:
                long you = Add(tui.Message(Log, "you", palette.User), entry.Shown);
                if (entry.Typed != null)
                    ShowAttached(you, Mentions.Summaries(m.Content));
                reply = null;
                break;
            case ChatRole.Assistant:
                reply ??= new TuiReplyView(tui, Add(tui.Message(Log, ModelName(connection), palette.Agent), ""), palette);
                if (entry.Thinking?.Trim('\r', '\n') is { Length: > 0 } thinking) {
                    reply.BeginThought();
                    reply.AppendThought(thinking);
                    reply.EndThought(TimeSpan.FromSeconds(entry.ThoughtSeconds));
                }
                if (m.Content.Trim('\r', '\n') is { Length: > 0 } text) {
                    reply.BeginText();
                    reply.AppendText(text);
                }
                foreach (ToolCall call in m.ToolCalls ?? [])
                    reply.BeginTool(call, tools.Title(call));
                break;
            case ChatRole.Tool when m.ToolCallId != null:
                reply?.EndTool(new ToolCall(m.ToolCallId, "", ""), entry.Result ?? new ToolResult(m.Content, "", true));
                break;
            }
        }
    }

    public string PromptText => tui.GetText(Prompt);

    public void SetPrompt(string text)
    {
        tui.SetText(Prompt, text);
        PromptChanged(text);
    }

    public void PromptChanged(string text)
    {
        bool shell = Shell.Command(text) != null;
        if (shell == shellMode)
            return;
        shellMode = shell;
        ShowMark();
    }

    private void ShowMark()
    {
        tui.SetText(mark, "");
        tui.AppendStyled(mark, shellMode ? " #" : " >", shellMode ? palette.User : palette.Agent, attrs: 1);
        tui.SetColors(Prompt, shellMode ? palette.User : Colors.Default, palette.PromptBox);
    }

    // Everything sent from the prompt, commands too. Saved with the session, so it's there next time.
    public void Remember(string text)
    {
        if (text.Trim().Length == 0)
            return;
        history.Add(text);
        string id = sessionId;
        Save(() => store.AppendInput(id, text));
    }

    // Up/Down at the prompt's first/last line.
    public void HistoryOlder()
    {
        if (history.Older(PromptText) is { } text)
            SetPrompt(text);
    }

    // False when there's nothing newer (not walking the history).
    public bool HistoryNewer()
    {
        if (history.Newer() is not { } text)
            return false;
        SetPrompt(text);
        return true;
    }

    // What runs in the background, on `parent` (the app puts it right above the model's line). Down
    // from the prompt gets there, Left/Right pick, Enter shows one, Up goes back.
    public void AddJobBar(long parent)
    {
        JobBar = tui.Buttons(parent);
        tui.SetSize(JobBar, 1);
        tui.SetVisible(JobBar, false);
        bottomPicker = NewPicker(parent);
        jobs.Changed += () => tui.Post(ShowJobBar);
        monitors.Changed += () => tui.Post(ShowJobBar);
    }

    public long JobBar { get; private set; }
    private IReadOnlyList<BackgroundItem> background = [];
    private bool onJobBar;
    // The chat is on screen (not the settings).
    private bool shown = true;

    private void ShowJobBar()
    {
        background = BackgroundItems.Of(jobs, monitors);
        tui.ListClear(JobBar);
        foreach (BackgroundItem item in background)
            tui.ListAdd(JobBar, item.Label);
        tui.SetVisible(JobBar, background.Count > 0 && shown && !(atBottom && PickerOpen));
        if (background.Count == 0 && onJobBar)
            LeaveJobBar();
    }

    // Down from the prompt: false when there's nothing in the background.
    public bool EnterJobBar()
    {
        if (background.Count == 0)
            return false;
        onJobBar = true;
        tui.Focus(JobBar);
        tui.Toast("←/→: jobs or monitors the list · ↑: back to the prompt", 2500);
        return true;
    }

    public void LeaveJobBar()
    {
        onJobBar = false;
        tui.Focus(Prompt);
    }

    // Enter on the bar: the list of jobs, or of monitors, where the bar is.
    public void OpenBackground(int index)
    {
        onJobBar = false;
        if (index < 0 || index >= background.Count)
            return;
        atBottom = true;
        if (background[index].Kind == BackgroundKind.Monitors)
            OpenMonitorList();
        else
            OpenJobList();
    }

    private const int HistoryRows = 10;

    // Esc: the user's messages, to go back to before one of them.
    public void OpenRewind(IConnection connection)
    {
        IReadOnlyList<RewindPoint> points = RewindPoint.From(entries);
        if (points.Count == 0) {
            tui.Toast("Nothing to go back to yet");
            return;
        }
        OpenPicker("Go back to · code: only the model's changes, not !commands",
            points.Select(p => p.Text.ReplaceLineEndings(" ⏎ ")), points.Count - 1, index => AskRewind(connection, points[index]));
    }

    // How far back: the files the model changed since the message show above the question.
    private void AskRewind(IConnection connection, RewindPoint point)
    {
        IReadOnlyList<FileRestore> files = Checked(() => session.Checkpoints?.Plan(point.Index)) ?? [];
        var choices = RewindChoices.For(files.Count);
        if (files.Count > 0) {
            (string, int)[] lines = files.Select(f => (RewindChoices.Describe(f, workspace.Relative(f.Full)), f.ChangedSince ? palette.Shell : Colors.Default))
                .ToArray();
            ShowDetails($"Files · {files.Count}", "The model changed these since (its changes only, not !commands); going back with the code puts them back:", lines);
        }
        OpenPicker(files.Count > 0 ? "Go back to before this message?" : "Go back to before this message? What came after it is dropped.",
            choices.Select(c => c.Row), 0, answer => {
                HideDetails();
                if (choices[answer].Mode is { } mode)
                    Rewind(connection, point, mode);
            }, HideDetails);
    }

    // The conversation as it was before the message (which goes back in the prompt to be sent again),
    // the files as they were, or both. Before a compaction, that's the conversation as it was then, not the summary.
    private void Rewind(IConnection connection, RewindPoint point, RewindMode mode)
    {
        if (Streaming)
            return;
        if (mode != RewindMode.Conversation && Checked(() => session.Checkpoints?.Restore(point.Index)) is { Count: > 0 } done)
            tui.Toast(RewindChoices.Summary(done), 4000, done.Any(d => d.Error != null || d.File.ChangedSince) ? palette.Shell : Colors.Default);
        if (mode == RewindMode.Code)
            return;
        // Files changed since stay as they are, before the message sent next.
        Checked(() => session.Checkpoints?.Detach(point.Index));
        entries.RemoveRange(point.Index, entries.Count - point.Index);
        session.Load(Compaction.ForModel(entries));
        string id = sessionId;
        Save(() => store.AppendRewind(id, point.Index));
        ClearScreen();
        Replay(connection, entries);
        RestoreTodos(entries);
        SetPrompt(point.Text);
    }

    // Reading or writing checkpoints; an error is shown and gives null.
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
            tui.Toast($"Checkpoints: {e.Message}", 4000, palette.Error);
        }
    }

    public void OpenHistory()
    {
        if (history.Entries.Count == 0) {
            tui.Toast("No history yet");
            return;
        }
        var entries = history.Entries.ToList();
        OpenPicker("History", entries.Select(e => e.ReplaceLineEndings(" ⏎ ")),
            entries.Count - 1, index => {
                SetPrompt(entries[index]);
                history.Reset();
            });
    }

    // /thinking's levels, the one in use picked.
    public void OpenThinking(ThinkingLevel current, Action<ThinkingLevel> picked) =>
        OpenPicker("Thinking", Thinking.Names, (int)current, index => {
            if (index >= 0)
                picked((ThinkingLevel)index);
        });

    // /init: the model looks at the project and writes HXTCODE.md (the user approves it like any change).
    public void Init(IConnection connection) => Send(connection, SystemPrompt.Init);

    // /memory: the instructions files first, then the memories; a pick shows one.
    public void OpenMemory()
    {
        IReadOnlyList<Memory> saved = memories.List();
        string project = Path.Combine(workspace.Root, Instructions.FileName);
        int loaded = Instructions.Find(workspace.Root, Instructions.UserFolder).Count;
        var rows = new List<string> { $"{Instructions.FileName} · {(File.Exists(project) ? "this project's" : "none yet: /init writes one")}" +
            $" · {ReadFileTool.Plural(loaded, "instructions file")} loaded" };
        rows.AddRange(saved.Select(m => $"[{m.Type}] {m.Name}: {Shorten(m.Description, 60)}"));
        OpenPicker($"Memory · {ReadFileTool.Plural(saved.Count, "memory", "memories")}", rows, 0, index => {
            if (index == 0)
                ShowInstructions(project);
            else
                ShowMemory(saved[index - 1]);
        });
    }

    // The instructions the model gets (the project's HXTCODE.md path, even when there's none yet).
    private void ShowInstructions(string project)
    {
        IReadOnlyList<InstructionFile> files = Instructions.Find(workspace.Root, Instructions.UserFolder);
        var lines = new List<(string, int)>();
        if (!File.Exists(project))
            lines.Add(("Not there yet: /init writes one, or make it yourself.", palette.Dim));
        lines.Add((files.Count == 0 ? "No instructions files are loaded." : "Loaded, in this order:", palette.Dim));
        lines.AddRange(files.Select(f => (f.Path, Colors.Default)));
        ShowDetails(Instructions.FileName, project, lines.ToArray());
        OpenPicker("Instructions", ["Close"], 0, _ => HideDetails(), HideDetails);
    }

    private void ShowMemory(Memory memory)
    {
        (string, int)[] lines = memory.Content.Split('\n').Select(line => (line, Colors.Default)).ToArray();
        ShowDetails($"{memory.Type} · {memory.Description}", memory.Path, lines);
        OpenPicker($"Memory \"{memory.Name}\"", ["Keep", "Delete"], 0, answer => {
            HideDetails();
            if (answer == 1)
                Forget(memory);
        }, HideDetails);
    }

    private void Forget(Memory memory)
    {
        try {
            memories.Forget(memory.Name);
            tui.Toast($"Forgot \"{memory.Name}\"", 2000);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ToolException) {
            tui.Toast($"Couldn't delete it: {e.Message}", 4000, palette.Error);
        }
    }

    // A tool wants to look outside the project: the folder shows above the question.
    // Closing it (Esc, a click elsewhere) says no; stopping the answer takes the question away.
    private Task<Approval> AskOutside(string folder, CancellationToken cancel) =>
        AskUser("Read outside the project?", ["Allow once", "Allow this folder until HxTCode closes", "Deny"], cancel,
            () => ShowDetails("Folder", folder, []), HideDetails);

    // A web tool wants a new domain (the URL shows above the question), or to search (the query shows).
    private Task<Approval> AskWeb(WebAsk ask, CancellationToken cancel) => ask.Search
        ? AskUser("Search the web?", ["Yes", "Yes, allow searches until HxTCode closes", "No"], cancel,
            () => ShowDetails("Search · " + ask.Target, ask.Detail, []), HideDetails)
        : AskUser($"Fetch from {ask.Target}?", ["Yes", $"Yes, allow {ask.Target} until HxTCode closes", "No"], cancel,
            () => ShowDetails("Web", ask.Detail, []), HideDetails);

    // The model wants to change a file: its full path and the diff show above the question.
    private Task<Approval> ConfirmChange(Change change, CancellationToken cancel)
    {
        string full = Path.GetFullPath(Path.Combine(workspace.Root, change.Path));
        (string Line, int Color)[] diff = change.Diff.TrimEnd('\n').Split('\n')
            .Select(line => (line, line.StartsWith('+') ? palette.User : line.StartsWith('-') ? palette.Error : palette.Dim))
            .ToArray();
        string title = change.Deletes ? "Delete · " + change.Summary : change.Summary;
        string question = (change.Deletes, change.Outside != null) switch {
            (true, true) => "Delete a file outside the project?",
            (true, false) => "Delete this file?",
            (false, true) => "Change a file outside the project?",
            _ => "Make this change?",
        };
        return change.Outside != null
            ? AskUser(question, ["Yes", "Yes, and allow changes in this folder until HxTCode closes", "No"],
                cancel, () => ShowDetails(title, full, diff), HideDetails)
            : AskUser(question, ["Yes", "Yes, and allow all changes until HxTCode closes", "No"],
                cancel, () => ShowDetails(title, full, diff), HideDetails);
    }

    // The model wants to run a command: it shows with the folder it runs in. "Don't ask again" is
    // offered when every part of it has a prefix to allow.
    private Task<Approval> ConfirmCommand(CommandAsk ask, CancellationToken cancel)
    {
        (string, int)[] lines = ask.Command.Split('\n').Select((line, i) => ((i == 0 ? "$ " : "  ") + line.TrimEnd('\r'), palette.Shell)).ToArray();
        void Shown() => ShowDetails(ask.Background ? "Run a command in the background" : "Run a command", ask.Folder, lines);
        string question = ask.Background ? "Run this command in the background?" : "Run this command?";
        if (ask.Prefixes.Count == 0)
            return AskUser(question, ["Yes", "No"], cancel, Shown, HideDetails, [Approval.Once, Approval.Deny]);
        string prefixes = string.Join(", ", ask.Prefixes.Select(p => $"`{p}`"));
        return AskUser(question, ["Yes", $"Yes, and don't ask again for {prefixes} commands until HxTCode closes", "No"],
            cancel, Shown, HideDetails);
    }

    // The model wants an MCP tool: the server, the tool and the arguments show above the question.
    private Task<Approval> ConfirmMcp(McpTool tool, JsonObject arguments, CancellationToken cancel)
    {
        var pretty = new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        (string, int)[] lines = arguments.ToJsonString(pretty)
            .Split('\n').Select(line => (line.TrimEnd('\r'), palette.Dim)).ToArray();
        return AskUser("Run this MCP tool?", ["Yes", "Yes, and don't ask again for this tool until HxTCode closes", "No"],
            cancel, () => ShowDetails("MCP · " + tool.Spec.Name, $"server {tool.Server.Name} · tool {tool.Info.Name}", lines), HideDetails);
    }

    // A server connected (its tools join the model's), failed (a toast says so), or stopped (its tools leave).
    private void McpChanged(McpServer server)
    {
        tools.Remove(t => t is McpTool tool && tool.Server.Name == server.Name);
        if (server.Status == McpStatus.Connected)
            tools.Add(server.Tools);
        else if (server.Status == McpStatus.Failed)
            tui.Post(() => tui.Toast($"MCP server {server.Name} failed · /mcp for details", 4000, palette.Error));
    }

    // /mcp: the servers and how they are; picking one shows it and what can be done with it.
    // "/mcp reload" reads the config files again.
    public void OpenMcp(string argument = "")
    {
        if (argument.Equals("reload", StringComparison.OrdinalIgnoreCase)) {
            ReloadMcp();
            return;
        }
        if (argument.Length > 0) {
            tui.Toast("/mcp shows the servers, /mcp reload reads the config again");
            return;
        }
        IReadOnlyList<McpServer> servers = mcp.Servers;
        if (servers.Count == 0) {
            tui.Toast($"No MCP servers. Add them to {userMcpPath} or .mcp.json in the project, then /mcp reload.", 6000);
            return;
        }
        int width = servers.Max(s => s.Name.Length);
        OpenPicker("MCP servers", servers.Select(s => s.Name.PadRight(width) + "  " + McpState(s)), 0,
            index => OpenMcpServer(servers[index]));
    }

    private void ReloadMcp()
    {
        IReadOnlyList<McpServerConfig> configs = McpConfig.Load(userMcpPath, Path.Combine(workspace.Root, ".mcp.json"));
        tools.Remove(t => t is McpTool);
        mcp.Reload(configs);
        tui.Toast(configs.Count == 0 ? "MCP config read again: no servers"
            : $"MCP config read again: {ReadFileTool.Plural(configs.Count, "server")} · /mcp shows them", 3000);
    }

    private static string McpState(McpServer server) => server.Status switch {
        McpStatus.Connected => "connected · " + ReadFileTool.Plural(server.Tools.Count, "tool"),
        McpStatus.Failed => "failed: " + Shorten((server.Error ?? "").Split('\n')[0], 60),
        McpStatus.Disabled => "disabled",
        _ => "connecting…",
    };

    // A server: where it is and how it is, then what can be done with it.
    private void OpenMcpServer(McpServer server)
    {
        McpServerConfig config = server.Config;
        string where = config.Kind == McpKind.Http ? config.Url : string.Join(" ", [config.Command, .. config.Args]);
        (string, int)[] lines = [(McpState(server).Split(':')[0], server.Status == McpStatus.Failed ? palette.Error : palette.Dim),
            .. server.Status == McpStatus.Failed ? (server.Error ?? "").Split('\n').Select(line => (line, palette.Dim)) : []];
        ShowDetails($"MCP · {server.Name}", where, lines);
        var actions = new List<(string Label, Action Run)>();
        if (server.Status == McpStatus.Connected)
            actions.Add(("View tools", () => OpenMcpTools(server)));
        if (server.Status == McpStatus.Disabled)
            actions.Add(("Enable", () => {
                string? problem = mcp.Enable(server);
                tui.Toast(problem == null ? $"Connecting to {server.Name}…" : $"Connecting, but couldn't save it: {problem}",
                    problem == null ? 1500 : 5000, problem == null ? Colors.Default : palette.Error);
            }));
        else {
            actions.Add(("Reconnect", () => {
                mcp.Reconnect(server);
                tui.Toast($"Connecting to {server.Name} again…", 1500);
            }));
            actions.Add(("Disable", () => {
                string? problem = mcp.Disable(server);
                tui.Toast(problem == null ? $"Disabled {server.Name}: its tools are gone until you enable it"
                    : $"Disabled until HxTCode closes, couldn't save it: {problem}", problem == null ? 2500 : 5000,
                    problem == null ? Colors.Default : palette.Error);
            }));
        }
        actions.Add(("Back to the list", () => OpenMcp()));
        OpenPicker($"{server.Name}", actions.Select(a => a.Label), 0, index => {
            HideDetails();
            actions[index].Run();
        }, HideDetails);
    }

    private void OpenMcpTools(McpServer server)
    {
        var list = server.Tools;
        int width = list.Count == 0 ? 0 : list.Max(t => t.Info.Name.Length);
        OpenPicker($"{server.Name} · {ReadFileTool.Plural(list.Count, "tool")}",
            list.Count == 0 ? ["(no tools)"]
                : list.Select(t => t.Info.Name.PadRight(width) + "  " + Shorten(t.Info.Description.Split('\n')[0].Trim(), 70)),
            0, _ => OpenMcpServer(server));
    }

    private const int DetailRows = 15;
    // Rows the plan may take: the screen but for the question under it and the prompt.
    private static int PlanRows => Math.Max(8, ScreenHeight() - 14);

    // The model's plan in plan mode: start it (Once), start it and allow every change (Always),
    // or keep planning (Deny, also Esc): then the prompt is free to say what to change.
    private Task<Approval> ApprovePlan(string plan, CancellationToken cancel) =>
        AskUser("Start with this plan?", ["Yes, start", "Yes, and allow all changes until HxTCode closes", "No, keep planning"],
            cancel, () => ShowPlan(plan), () => tui.SetVisible(planView, false));

    private void ShowPlan(string plan)
    {
        tui.SetText(planView, plan.Trim());
        int width = Math.Max(10, ScreenWidth() - 2);
        int rows = plan.Trim().Split('\n').Sum(line => Math.Max(1, (line.Length + width - 1) / width));
        tui.SetSize(planView, Math.Min(rows, PlanRows) + 2);
        tui.SetVisible(planView, true);
    }

    // The box above a question: the full path in bold (wrapped when long), then `lines`.
    private void ShowDetails(string title, string path, (string Line, int Color)[] lines)
    {
        tui.SetText(changeView, "");
        tui.SetTitle(changeView, title);
        tui.AppendStyled(changeView, path, Colors.Default, attrs: 1);
        foreach (var (line, color) in lines)
            tui.AppendStyled(changeView, "\n" + line, color);
        // Rows the text takes at the screen's width, the path's wrapped lines included.
        int width = Math.Max(10, ScreenWidth() - 2);
        int rows = new[] { path }.Concat(lines.Select(l => l.Line)).Sum(line => Math.Max(1, (line.Length + width - 1) / width));
        tui.SetSize(changeView, Math.Min(rows, DetailRows) + 2);
        tui.SetVisible(changeView, true);
    }

    private void HideDetails() => tui.SetVisible(changeView, false);

    private static int ScreenHeight()
    {
        try {
            return Console.WindowHeight;
        }
        catch (IOException) {
            return 24;
        }
    }

    private static int ScreenWidth()
    {
        try {
            return Console.WindowWidth;
        }
        catch (IOException) {
            return 80;
        }
    }

    // Once, Always or Deny, as the three rows say (or as `answers` says, row by row). `shown` and
    // `closed` go with the question.
    private async Task<Approval> AskUser(string title, string[] rows, CancellationToken cancel, Action? shown = null, Action? closed = null,
        Approval[]? answers = null)
    {
        answers ??= [Approval.Once, Approval.Always, Approval.Deny];
        var answer = new TaskCompletionSource<Approval>(TaskCreationOptions.RunContinuationsAsynchronously);
        // A subagent asking says so.
        if (ToolBox.Asking is { } agent)
            title = $"Agent \"{agent}\" asks: {title}";
        int asked = 0;
        tui.Post(() => {
            shown?.Invoke();
            // The model waits on the user now; once they answer, it works again.
            TurnEnded?.Invoke(TurnEnd.Asking);
            // Questions go above the prompt: a list open in the job bar's place closes.
            if (atBottom)
                ClosePicker();
            asked = OpenPicker(title, rows, 0,
                index => {
                    closed?.Invoke();
                    TurnStarted?.Invoke();
                    answer.TrySetResult(index < answers.Length ? answers[index] : Approval.Deny);
                },
                () => {
                    closed?.Invoke();
                    TurnStarted?.Invoke();
                    answer.TrySetResult(Approval.Deny);
                });
            PickerAsks = true;
            // The focus stays in it, whatever is clicked.
            tui.SetModal(Picker);
        });
        await using CancellationTokenRegistration stop = cancel.Register(() => {
            answer.TrySetCanceled(cancel);
            tui.Post(() => {
                if (asked == pickerId)
                    ClosePicker();
            });
        });
        return await answer.Task;
    }

    // Counts the pickers opened, so a late close only closes its own.
    private int pickerId;

    private long NewPicker(long parent)
    {
        long list = tui.List(parent);
        tui.SetBorder(list, true);
        tui.ListFilterable(list, true);
        tui.SetVisible(list, false);
        return list;
    }

    // `dismissed` runs when it closes without a pick.
    private int OpenPicker(string title, IEnumerable<string> rows, int selected, Action<int> pick, Action? dismissed = null)
    {
        if (atBottom)
            tui.SetVisible(JobBar, false);
        tui.ListClear(Picker);
        int count = 0;
        foreach (string row in rows) {
            tui.ListAdd(Picker, row);
            ++count;
        }
        tui.SetTitle(Picker, title);
        tui.ListSelect(Picker, selected);
        tui.SetSize(Picker, Math.Min(count, HistoryRows) + 2);
        tui.SetVisible(Picker, true);
        tui.Focus(Picker);
        PickerAsks = false;
        onPick = index => {
            if (index >= 0 && index < count)
                pick(index);
            else
                dismissed?.Invoke();
        };
        return ++pickerId;
    }

    // Does what the picker is for with the row; -1 just closes.
    public void Pick(int index)
    {
        Action<int>? pick = onPick;
        if (!PickerOpen)
            return;
        onPick = null;
        PickerAsks = false;
        tui.SetModal(0);
        tui.SetVisible(Picker, false);
        tui.Focus(Prompt);
        pick?.Invoke(index);
        // Nothing followed (another list, details): the bar comes back.
        if (atBottom && !PickerOpen) {
            atBottom = false;
            ShowJobBar();
        }
    }

    private void ClosePicker() => Pick(-1);

    // The picker holds a question that waits for its answer: a click elsewhere doesn't close it.
    public bool PickerAsks { get; private set; }

    public void FocusPicker() => tui.Focus(Picker);

    // A new session; the old one stays saved.
    public void Clear()
    {
        Stop();
        agents.Runs.DropAll();
        finished.Clear();
        ClearScreen();
        sessionId = SessionStore.NewId();
        session = NewSession(sessionId);
        entries.Clear();
        RestoreTodos(entries);
        ShowUsage(ChatUsage.None);
    }

    private void ClearScreen()
    {
        foreach (long item in items)
            tui.Destroy(item);
        items.Clear();
        queuedViews.Clear();
        Welcome();
    }

    // "HxT" in block letters (a lowercase x), in the logo's color. One row per line, split by letter.
    private static readonly string[][] Logo = [
        // The T's bar reaches over the x a little, so its stem sits close to it.
        ["██╗  ██╗", "        ", "████████╗"],
        ["██║  ██║", "        ", "╚══██╔══╝"],
        ["███████║", " ██╗  ██╗", "  ██║"],
        ["██╔══██║", "  ╚███╔╝ ", "  ██║"],
        ["██║  ██║", " ██╔╝ ██╗", "  ██║"],
        ["╚═╝  ╚═╝", " ╚═╝  ╚═╝", "  ╚═╝"],
    ];

    // The logo, and beside it a box: version, folder, saved conversations.
    private void Welcome()
    {
        long header = tui.Panel(Log, row: true);
        tui.SetSize(header, Logo.Length);
        tui.SetFocusable(header, false);
        items.Add(header);

        long logo = tui.TextView(header);
        tui.SetFocusable(logo, false);
        tui.SetSize(logo, LogoWidth);
        for (int i = 0; i < Logo.Length; ++i) {
            string[] row = Logo[i];
            tui.AppendStyled(logo, " " + string.Concat(row), palette.Logo);
            if (i < Logo.Length - 1)
                tui.AppendText(logo, "\n");
        }

        long box = tui.Panel(header);
        tui.SetSize(box, 0, 1);
        tui.SetBorder(box, true);
        tui.SetTitle(box, "HxTCode");
        tui.SetFocusable(box, false);
        welcomeInfo = tui.TextView(box);
        tui.SetFocusable(welcomeInfo, false);
        tui.SetSize(welcomeInfo, 0, 1);
        ShowWelcomeInfo();
    }

    // 1 space, "HxT", 2 spaces before the box.
    private static readonly int LogoWidth = 1 + Logo.Max(row => string.Concat(row).Length) + 2;

    private long welcomeInfo;

    private void ShowWelcomeInfo()
    {
        tui.SetText(welcomeInfo, "");
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        IReadOnlyList<SessionInfo> saved;
        try {
            saved = store.List();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            saved = [];
        }
        var rows = WelcomeInfo.Rows(WelcomeInfo.Version(), FolderLabel.For(shellFolder, home), saved);
        for (int i = 0; i < rows.Count; ++i) {
            tui.AppendStyled(welcomeInfo, $" {rows[i].Label,-8}", palette.Dim);
            tui.AppendStyled(welcomeInfo, rows[i].Text + (i < rows.Count - 1 ? "\n" : ""), palette.Text);
        }
    }

    public void ShowHelp() => Add(tui.Message(Log, "Help", palette.Agent), Help.Text());

    private long Add(long message, string text)
    {
        items.Add(message);
        if (text.Length > 0)
            tui.SetText(message, text);
        return message;
    }

    private static string ModelName(IConnection connection) =>
        connection is IOpenAiConnection { Model.Length: > 0 } openAi ? openAi.Model : "model";
}
