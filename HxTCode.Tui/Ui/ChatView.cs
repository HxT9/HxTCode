using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using HxTCode.Agent;
using HxTCode.Connections;
using HxTCode.Mcp;
using HxTCode.Native;
using HxTCode.Tools;

namespace HxTCode.Ui;

// The default view: messages on top, a borderless "> " prompt at the bottom. It draws what its
// AgentSession says happens, and hands it what the user does.
internal sealed class ChatView : IDisposable
{
    // The colors things are drawn in (see SetStyle).
    private Palette palette = UiStyles.Dark;
    // A style came during an answer: the messages are drawn again in it once the answer is done.
    private bool restyle;

    private readonly Tui tui;
    private readonly IAgentSession agent;
    // The session itself when it runs in this process; null when it runs elsewhere (joined on the
    // server): then what needs it here (jobs, MCP, memory, subagents, the modes) says to use it there.
    private readonly AgentSession? local;
    // The conversations saved for its folder, for /resume.
    private readonly Func<IReadOnlyList<SessionInfo>> saved;
    // The model in use, for its name over saved answers.
    private readonly Func<IConnection> connection;
    private readonly Workspace workspace;
    // Plan mode as the session said last (a session elsewhere can't be asked).
    private bool planShown;
    // The mode of a session elsewhere: not the session's, only so the screen has one.
    private readonly PermissionPolicy detached = new();

    public bool Remote => local == null;
    private readonly List<long> items = [];
    private readonly InputHistory history = new();
    // What runs now ("Processing...", "Running..."), null when nothing does.
    private string? working;
    // The answer streaming in (between AnswerStarted and AnswerEnded): its view, for a running
    // command's output, and its stream.
    private bool answering;
    private string answerModel = "model";
    // When the answer began: its "Worked for ..." line says how long it took.
    private DateTime answerStarted;
    private TuiReplyView? live;
    private ReplyStream? reply;
    // The user's message the answer is to, for the paths it attached.
    private long you;
    // The "!command" on screen, and its hint while it runs.
    private ShellBox? shellBox;
    private long shellHint;
    // The session's questions: the one in the picker, and those that wait (one is open, or the chat is hidden).
    private readonly QuestionQueue questions = new();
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
    private IReadOnlyList<TodoItem> todoItems = [];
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

    public bool Streaming => working != null;

    // The mode that lets tools go on without asking (Shift+Tab), and Auto mode's judge.
    public PermissionPolicy Permissions => local?.Permissions ?? detached;

    public string ShellFolder => local?.ShellFolder ?? workspace.Root;

    // Tokens of the session on screen, as its requests go.
    public ChatUsage Usage { get; private set; } = ChatUsage.None;
    public event Action? UsageChanged;
    // "[X pp/X tgs]" next to "Processing...".
    public bool ShowSpeed { get; set; } = true;
    // The running answer's last speeds, shown under it once it's done.
    private ChatStats? lastSpeed;
    // The model (or a "!" command) starts working for the user, and stops: done, failed, or with a
    // question for them. A stop with Esc raises no end: the user is right there.
    public event Action? TurnStarted;
    public event Action<TurnEnd>? TurnEnded;

    // Plan mode: the model may only look, and shows a plan to approve before it changes anything.
    // A switch of its own, so a mode cycle can set it too.
    public bool PlanMode {
        get => local?.PlanMode ?? planShown;
        set {
            if (local != null)
                local.PlanMode = value;
        }
    }

    // True (and a toast) when the session runs elsewhere, so `command` can't be done from here.
    public bool Elsewhere(string command)
    {
        if (local != null)
            return false;
        tui.Toast($"This session runs elsewhere: use {command} where it runs", 4000);
        return true;
    }
    // On the UI thread, also when the model's plan was approved.
    public event Action? PlanModeChanged;

    // Its session's events; gone with Dispose (the session goes on).
    private IDisposable? listening;
    private bool closed;

    // `local` is `agent` itself when it runs in this process (null when it runs elsewhere).
    public ChatView(Tui tui, long parent, IAgentSession agent, AgentSession? local, string folder, Func<IConnection> connection,
        Func<IReadOnlyList<SessionInfo>> saved)
    {
        this.tui = tui;
        this.agent = agent;
        this.local = local;
        this.saved = saved;
        this.connection = connection;
        workspace = local?.Workspace ?? new Workspace(folder);
        if (local != null) {
            local.Agents.Changed += AgentsChanged;
            foreach (string input in local.Inputs())
                history.Add(input);
        }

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
        tui.SetBorder(todoView, true);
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
        tui.FoldPastes(Prompt, PastedTexts.FoldOver);
        // Shift+Tab changes the permission mode.
        tui.SetShiftTabToApp(Prompt, true);
        // "/" commands: pops up right under the prompt.
        CommandPicker = tui.Completer(parent, '/', atStart: true);
        tui.CompleterSubmits(CommandPicker, true);
        FillCommands([]);
        tui.CompleterAttach(CommandPicker, Prompt);
        tui.CompleterAttach(MentionPicker, Prompt);

        Welcome();
        listening = agent.Listen(e => Later(() => On(e)));
    }

    // On the UI thread, unless the view is gone by then.
    private void Later(Action action) => tui.Post(() => {
        if (!closed)
            action();
    });

    private void AgentsChanged() => Later(ShowAgentList);
    private void JobsChanged() => Later(ShowJobBar);

    public void Dispose()
    {
        if (closed)
            return;
        closed = true;
        listening?.Dispose();
        live?.Close();
        if (local != null) {
            local.Agents.Changed -= AgentsChanged;
            local.Jobs.Changed -= JobsChanged;
            local.Monitors.Changed -= JobsChanged;
        }
        viewing?.Unwatch();
    }

    // What the session says happened, drawn (on the UI thread, in order).
    private void On(SessionEvent e)
    {
        switch (e) {
        case SessionReset reset:
            ShowReset(reset.Entries);
            break;
        case EntryAdded added:
            entries.Add(added.Entry);
            break;
        case PromptSent sent:
            you = Add(UserMessage(tui, Log, palette), sent.Text);
            break;
        case PathsAttached attached:
            ShowAttached(you, attached.Paths);
            break;
        case AnswerStarted started:
            answering = true;
            answerStarted = DateTime.Now;
            answerModel = started.Model;
            reply = null;
            live = null;
            lastSpeed = null;
            if (started.Prompt)
                Reply();
            break;
        case AnswerChunk chunk when answering:
            ShowChunk(chunk.Chunk);
            break;
        case AnswerEnded ended when answering:
            EndAnswer(ended);
            break;
        case ToolRunning running:
            live?.CommandStarted(running.CallId);
            agentChat?.View.CommandStarted(running.CallId);
            break;
        case ToolPrinted printed:
            live?.ToolOutput(printed.CallId, printed.Piece);
            agentChat?.View.ToolOutput(printed.CallId, printed.Piece);
            break;
        case Working work:
            if (work.Label == null)
                DropSummaryWriting();
            ShowWorking(work.Label);
            break;
        case SummaryWriting piece:
            ShowSummaryWriting(piece.Piece);
            break;
        case WorkStarted:
            TurnStarted?.Invoke();
            break;
        case WorkEnded ended:
            TurnEnded?.Invoke(ended.End);
            break;
        case Agent.UsageChanged usage:
            ShowUsage(usage.Usage);
            break;
        case MessageQueued queued:
            ShowQueued(queued.Text);
            break;
        case QueuedTakenBack back:
            DropQueuedView(queuedViews.Count - 1);
            SetPrompt(back.Text);
            break;
        case QueueCleared cleared:
            while (queuedViews.Count > 0)
                DropQueuedView(0);
            if (cleared.Returned != null)
                SetPrompt(string.Join("\n\n", new[] { cleared.Returned, PromptText }.Where(t => t.Length > 0)));
            break;
        case PromptReturned returned:
            SetPrompt(returned.Text);
            break;
        case ShellStarted shell:
            shellBox = ShellMessage(shell.Command);
            if (!shell.Background)
                shellHint = BackgroundHint(tui, shellBox.Message, palette);
            break;
        case ShellPrinted printed when shellBox != null:
            AppendOutput(shellBox, printed.Piece);
            break;
        case ShellNote note when shellBox != null:
            AppendLines(shellBox, note.Text, ToneColor(note.Tone), note.Tone == Tone.Dim ? Dim : 0);
            break;
        case ShellEnded:
            if (shellHint != 0)
                tui.Destroy(shellHint);
            shellHint = 0;
            break;
        case FolderChanged:
            ShowWelcomeInfo();
            break;
        case Compacted compacted:
            DropSummaryWriting();
            ShowCompacted(compacted.Summary);
            break;
        case TodosChanged todos:
            todoItems = todos.Items;
            ShowTodos(todos.Items, todos.TurnOver);
            break;
        case Agent.PlanModeChanged plan:
            planShown = plan.On;
            PlanModeChanged?.Invoke();
            break;
        case QuestionAsked question:
            if (questions.Came(question, shown))
                Ask(question);
            else if (!shown)
                tui.Toast("A question waits in the chat", 3000);
            break;
        case QuestionClosed closed:
            if (questions.Open?.Id == closed.Id && PickerAsks)
                ClosePicker();
            else
                questions.Closed(closed.Id);
            break;
        case Notice notice:
            tui.Toast(notice.Text, notice.Millis, notice.Tone == Tone.Plain ? Colors.Default : ToneColor(notice.Tone));
            break;
        }
    }

    private int ToneColor(Tone tone) => tone switch {
        Tone.Dim => palette.Dim,
        Tone.Added => palette.User,
        Tone.Removed or Tone.Error => palette.Error,
        Tone.Command => palette.Shell,
        _ => Colors.Default,
    };

    // The subagents: "main" first, then one row each. Down from the prompt gets there; Enter shows
    // that chat in the messages' place, x twice stops the one picked, Esc goes back to the prompt.
    public long AgentList { get; private set; }

    // The subagents' list, on `parent` (the app puts it at the very bottom).
    public void AddAgentList(long parent)
    {
        AgentList = tui.List(parent);
        tui.SetVisible(AgentList, false);
    }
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

    // The subagents running now (the status bar counts them).
    public int RunningAgents => listed.Count(r => r.Running);

    // The list was drawn again: a subagent started, ended or moved on.
    public event Action? AgentsListed;

    private void ShowAgentList()
    {
        if (local == null)
            return;
        try {
            FillAgentList();
        }
        finally {
            AgentsListed?.Invoke();
        }
    }

    private void FillAgentList()
    {
        // Those that ended leave, but for the one shown: it leaves once another chat is.
        local.Agents.RemoveEnded(viewing);
        listed = local.Agents.All;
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
                (run.Blocked ? "Blocked, waiting for your OK · " : "") +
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
            long task = UserMessage(tui, parent, palette);
            tui.SetText(task, run.Task);
            Items.Add(task);
            (View, reply) = Answer();
        }

        private (TuiReplyView, ReplyStream) Answer()
        {
            long answer = ModelMessage(tui, parent);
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
            long steer = UserMessage(tui, parent, palette);
            tui.SetText(steer, chunk.Text);
            Items.Add(steer);
            (View, reply) = Answer();
            finished = false;
        }

        public void Finish()
        {
            if (finished)
                return;
            finished = true;
            reply.Finish();
            View.Close();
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
        agentChat?.View.Close();
        foreach (long item in agentChat?.Items ?? [])
            tui.Destroy(item);
        agentChat = null;
    }

    public void FillCommands(IReadOnlyList<CustomCommand> custom)
    {
        tui.CompleterClear(CommandPicker);
        foreach (var (name, arguments, description) in CustomCommands.Suggestions(custom).Where(c => Commands.Offered(c.Name, connection())))
            tui.CompleterAdd(CommandPicker, name, arguments, description);
        foreach (var (name, choices) in Commands.Choices)
            tui.CompleterChoices(CommandPicker, name, choices);
    }

    // A new style: the prompt box takes its colors and effect, and the messages are drawn again in
    // its colors (once the running answer is done, if there's one).
    public void SetStyle(Palette style)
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
            restyle = true;
        else
            Redraw();
    }

    private void Redraw()
    {
        ClearScreen();
        Replay(entries, shownFrom);
    }

    private void RedrawIfRestyled()
    {
        if (!restyle)
            return;
        restyle = false;
        Redraw();
    }

    public void Show(bool visible)
    {
        // A question on screen isn't answered by this: it waits, and shows again once the chat does.
        questions.Hide();
        ClosePicker();
        tui.SetVisible(Log, visible && viewing == null);
        tui.SetVisible(agentLog, visible && viewing != null);
        tui.SetVisible(AgentList, visible && listed.Count > 0);
        tui.SetVisible(gap, visible);
        tui.SetVisible(promptBox, visible);
        shown = visible;
        SetJobBarVisible(visible && background.Count > 0);
        tui.SetVisible(Spinner, visible && Streaming);
        ShowTodos(todoItems, turnOver: !Streaming);
        if (visible) {
            tui.Focus(Prompt);
            AskNext();
        }
    }

    private void AskNext()
    {
        if (shown && !PickerAsks && questions.Next() is { } next)
            Ask(next);
    }

    // While something runs, the message waits in the queue (shown dimmed under the chat) and goes in
    // at the next step; else it starts a new answer.
    public void Send(string prompt) => agent.Send(prompt);

    // The answer's message, made when its first piece comes (at once for a prompt).
    private ReplyStream Reply()
    {
        if (reply == null) {
            live = new TuiReplyView(tui, Add(ModelMessage(tui, Log), ""), palette);
            reply = new ReplyStream(live);
        }
        return reply;
    }

    // Events that come in during an answer show as their own messages, and the answer goes on below them.
    private void ShowChunk(ChatChunk chunk)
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
        Add(UserMessage(tui, Log, palette), chunk.Text);
    }

    private void EndAnswer(AnswerEnded ended)
    {
        if (ended.Stopped) {
            live?.StopTools();
            Reply().Note("\n(stopped)", palette.Error, Dim);
        }
        if (ended.Error != null)
            Reply().Note("\n" + ended.Error, palette.Error, 0);
        if (ShowSpeed && lastSpeed != null && reply != null)
            reply.Note("\n" + UsageText.Speed(lastSpeed), palette.Dim, Dim);
        DateTime done = DateTime.Now;
        reply?.Note("\n" + LongTurns.Worked(done - answerStarted, done), palette.Dim, Dim);
        reply?.Finish();
        live?.Close();
        answering = false;
        reply = null;
        live = null;
    }

    private void ShowWorking(string? label)
    {
        working = label;
        tui.SetText(Spinner, Processing(null));
        tui.SetVisible(Spinner, label != null && shown);
        if (label == null)
            RedrawIfRestyled();
    }

    public Monitors? Monitors => local?.Monitors;

    // A subagent ended: one row, "Agent find it #2 completed", that opens on its whole chat (only its
    // news, when the session was loaded), in a box of its own that scrolls.
    private void ShowAgentNews(AgentNews news)
    {
        const int MostRows = 15;
        long card = Add(tui.Expander(Log, $"{AgentMark(news.State)} {news.Row}"), "");
        tui.ExpanderBoxed(card);
        tui.ExpanderMarkColor(card, news.State == AgentState.Done ? palette.Shell : palette.Error);
        tui.SetFocusable(card, false);
        long box = tui.ScrollView(card);
        tui.SetGap(box, 1);
        tui.SetFocusable(box, false);
        int rows;
        if (local?.FinishedAgent(news.Id) is { } run) {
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
        // One line, like a tool card: the first line of the notice; its output folds under it.
        string[] lines = text.Split('\n');
        long card = Add(tui.Expander(Log, lines[0]), "");
        // "[job 1 ended]" in yellow, the rest plain.
        tui.ExpanderTitleAccent(card, lines[0].IndexOf(']') + 1, palette.Shell);
        tui.ExpanderMarkColor(card, palette.Shell);
        if (lines.Length == 1)
            return;
        long body = tui.TextView(card);
        tui.SetFocusable(body, false);
        Inner(tui, body, BoxRows);
        tui.AppendStyled(body, string.Join("\n", lines.Skip(1).Take(PreviewLines)), palette.Dim);
        if (lines.Length - 1 > PreviewLines)
            tui.AppendStyled(body, $"\n… {lines.Length - 1 - PreviewLines} more lines", palette.Dim, Dim);
    }

    // /compact: the model sums up the conversation and goes on from the summary; the old messages
    // stay on screen above it. Esc stops it and leaves everything as it was. `then` gets whether it
    // was stopped.
    public void Compact(string focus) => agent.Compact(focus);

    // The summary while the model writes it: a folded box that fills as it comes, gone once it's done
    // (the line where the memory starts over has it), stopped or failed.
    private long summaryCard;
    private long summaryText;
    private int summaryLines;

    private void ShowSummaryWriting(string piece)
    {
        if (summaryCard == 0) {
            summaryCard = Add(tui.Expander(Log, ""), "");
            tui.SetColors(summaryCard, palette.Dim, Colors.Default);
            tui.ExpanderMarkColor(summaryCard, palette.Dim);
            tui.SetFocusable(summaryCard, false);
            summaryText = tui.TextView(summaryCard);
            tui.SetFocusable(summaryText, false);
            Inner(tui, summaryText, BoxRows);
            summaryLines = 1;
        }
        summaryLines += piece.Count(c => c == '\n');
        tui.AppendStyled(summaryText, piece, palette.Dim);
        tui.SetTitle(summaryCard, $"✎ Writing the summary · {ReadFileTool.Plural(summaryLines, "line")}");
    }

    private void DropSummaryWriting()
    {
        if (summaryCard == 0)
            return;
        tui.Destroy(summaryCard);
        items.Remove(summaryCard);
        summaryCard = summaryText = 0;
    }

    // A line across the chat where the model's memory starts over; the summary folds out of it.
    private void ShowCompacted(string summary)
    {
        long divider = Add(tui.Expander(Log, "── Conversation compacted · summary ──"), "");
        tui.ExpanderBoxed(divider);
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
        int width = Math.Max(10, ScreenWidth() - 3);
        tui.SetText(todoView, "");
        tui.SetTitle(todoView, $" Tasks · {list.Count(t => t.Status == TodoStatus.Completed)}/{list.Count} done ");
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
        // In a box of its own, with its frame.
        tui.SetSize(todoView, shown.Count + (more > 0 ? 1 : 0) + 2);
    }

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

    // Up on an empty prompt: the newest queued message back in the prompt, out of the queue.
    public bool TakeBackQueued()
    {
        if (queuedViews.Count == 0)
            return false;
        agent.TakeBack();
        return true;
    }

    // "!command": runs in the project folder, the output streams in, and the model sees it with the next prompt.
    public void RunShell(string command) => agent.RunShell(command);

    // Ctrl+B: the commands running now (a "!command", the model's run_command) go on as jobs.
    public void MoveToBackground() => agent.MoveToBackground();

    // The background commands and the monitors watching them, newest first (active monitors on top);
    // picking one shows it and can stop it.
    public void OpenJobs()
    {
        if (Elsewhere("/jobs") || local == null)
            return;
        var watching = local.Monitors.All.Reverse().OrderByDescending(m => m.Active).ToList();
        var all = local.Jobs.All.Reverse().ToList();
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
        if (local == null)
            return;
        var all = local.Jobs.All.Reverse().ToList();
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
        if (local == null)
            return;
        var watching = local.Monitors.All.Reverse().OrderByDescending(m => m.Active).ToList();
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

    // A gray line per path an @mention attached, under the user's message.
    private void ShowAttached(long message, IReadOnlyList<AttachedPath> paths)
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
        // No rows until there's output; then as many as it has (wrapped at the width now), up to OutputRows.
        tui.SetSize(output, 0);
        Inner(tui, output, OutputRows);
        return new ShellBox(message, output);
    }

    // Lines into the box, which grows up to OutputRows.
    private void AppendLines(ShellBox box, string lines, int color, int attrs = 0)
    {
        if (box.Lines == 0)
            tui.SetSize(box.Output, 0, 1);
        tui.AppendStyled(box.Output, (box.Lines > 0 ? "\n" : "") + lines, color, attrs);
        box.Lines += lines.Split('\n').Length;
    }

    // Rows a command's output box takes at most; past that it scrolls.
    private const int OutputRows = 9;

    // Who speaks shows by a mark on the first row, not by a name: a blue ">" for the user (the
    // style's accent), a dot for the model (the status bar names it).
    private static long UserMessage(Tui tui, long parent, Palette palette)
    {
        long message = tui.Message(parent, "", palette.Agent);
        tui.MessageMark(message, ">");
        return message;
    }

    private static long ModelMessage(Tui tui, long parent)
    {
        // No dot yet: it comes with the first thing the model says (see TuiReplyView.Next).
        return tui.Message(parent, "", Colors.Default);
    }

    // A text inside a box: its own frame, up to `rows` rows of text (more scroll, with a bar).
    private static void Inner(Tui tui, long view, int rows)
    {
        tui.SetBorder(view, true);
        tui.TextScrollbar(view);
        tui.SetMaxSize(view, rows + 2);
    }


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

    private const int Italic = 1 << 3;
    private const int Dim = 1 << 4;

    // The pieces of one answer, inside its message: folded thinking boxes and markdown text.
    // Lives on the UI thread: every call comes through a post.
    // `live`: it streams in now (a saved one's commands don't tick).
    private sealed class TuiReplyView(Tui tui, long message, Palette palette, bool live = true) : IReplyView
    {
        private long thinking;
        private long thoughts;
        private long text;

        // The kind of the last piece: an empty row goes between text and the blocks (cards, thinking), so
        // they stand apart; blocks in a row stay together.
        private enum Piece { None, Text, Block }
        private Piece last;

        private void Next(Piece piece)
        {
            if (last == Piece.None)
                tui.MessageMark(message, "●");
            if (last != Piece.None && last != piece) {
                long gap = tui.Panel(message);
                tui.SetSize(gap, 1);
                tui.SetFocusable(gap, false);
            }
            last = piece;
        }

        public void BeginThought()
        {
            group = null;
            Next(Piece.Block);
            // All gray: thinking is background, the answer stands out.
            thinking = tui.Expander(message, "Thinking...");
            thought.Clear();
            tui.SetColors(thinking, palette.Dim, Colors.Default);
            tui.ExpanderMarkColor(thinking, palette.Dim);
            // Blocks open with a click on the arrow; the focus stays in the prompt.
            tui.SetFocusable(thinking, false);
            thoughts = tui.TextView(thinking);
            tui.SetFocusable(thoughts, false);
            Inner(tui, thoughts, BoxRows);
        }

        // Its start, for the folded line: "Thought for 5s · But first, the tests…".
        private readonly System.Text.StringBuilder thought = new();
        private const int ThoughtStart = 300;

        public void AppendThought(string piece)
        {
            if (thought.Length < ThoughtStart)
                thought.Append(piece, 0, Math.Min(piece.Length, ThoughtStart - thought.Length));
            tui.AppendStyled(thoughts, piece, palette.Dim, Italic);
        }

        public void EndThought(TimeSpan took)
        {
            string start = string.Join(" ", thought.ToString().Split((char[])['\n', '\r', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries));
            tui.SetTitle(thinking, $"Thought for {Math.Max(1, (int)Math.Round(took.TotalSeconds))}s" + (start.Length > 0 ? " · " + start : ""));
        }

        public void BeginText()
        {
            group = null;
            Next(Piece.Text);
            text = tui.TextView(message);
            tui.SetMarkdown(text, true);
            tui.SetFocusable(text, false);
        }

        public void AppendText(string piece) => tui.AppendText(text, piece);

        public void AppendNote(string note, int color, int attrs) => tui.AppendStyled(text, note, color, attrs);

        // Folded cards: the title says what ran and how it went, the inside shows the start of the output.
        // A command's output shows inside while it runs (its time and line count in the title).
        private sealed class Card(long view, string title, string tool)
        {
            public long View { get; } = view;
            public string Title { get; } = title;
            public string Tool { get; } = tool;
            public long Output { get; set; }
            // "(Ctrl+B to run in background)", under the output while it runs.
            public long Hint { get; set; }
            public int Lines { get; set; }
            // A command the model waits for: open from the start, the output in a box of up to OutputRows.
            public bool Command { get; init; }
            public TimeSpan Timeout { get; init; }
            // When the command began to run (after the user's or the judge's yes); null before.
            public long? Started { get; set; }
            public int Shown { get; set; }
        }

        private readonly Dictionary<string, Card> tools = [];

        // Reads and searches in a row: one card, a line inside for each.
        private sealed class Group(long view, long lines)
        {
            public long View { get; } = view;
            public long Lines { get; } = lines;
            public List<Looked> Calls { get; } = [];
        }

        private sealed class Looked(string id, string tool, string title)
        {
            public string Id { get; } = id;
            public string Tool { get; } = tool;
            public string Title { get; } = title;
            // Null while it runs.
            public string? Summary { get; set; }
            public bool Ok { get; set; } = true;
            public string? Error { get; set; }
        }

        // The group a read or search joins: until something else shows in the answer.
        private Group? group;
        private readonly Dictionary<string, Group> grouped = [];

        // Ticks the running commands' time in their titles.
        private Timer? ticker;

        public void BeginTool(ToolCall call, string title)
        {
            if (ToolCards.Groups(call.Name)) {
                Join(call, title);
                return;
            }
            group = null;
            DropWriting();
            Next(Piece.Block);
            long card = tui.Expander(message, "");
            Title(card, title, State.Running);
            tui.SetFocusable(card, false);
            string? command = ForegroundCommand(call);
            tools[call.Id] = new Card(card, title, call.Name) { Command = command != null, Timeout = command != null ? ToolCards.Timeout(call) : default };
            if (command == null) {
                // It opens at once: what was asked (a change's diff says it), and a line until the result comes.
                if (!ToolCards.ShowsDiff(call.Name) && ToolCards.Request(call.Arguments) is { Count: > 0 } request) {
                    long asked = tui.TextView(card);
                    tui.SetFocusable(asked, false);
                    tui.AppendStyled(asked, string.Join("\n", request), palette.Dim);
                }
                tools[call.Id].Output = tui.TextView(card);
                tui.SetFocusable(tools[call.Id].Output, false);
                Inner(tui, tools[call.Id].Output, PreviewLines);
                tui.AppendStyled(tools[call.Id].Output, "… waiting for the result", palette.Dim, Dim);
                return;
            }
            Title(card, Running(tools[call.Id]), State.Running);
            if (live)
                ticker ??= new Timer(_ => tui.Post(Tick), null, 1000, 1000);
            tui.Expand(card, true);
            long line = tui.TextView(card);
            tui.SetFocusable(line, false);
            tui.AppendStyled(line, "$ " + command.ReplaceLineEndings(" ⏎ "), palette.Shell);
            tools[call.Id].Output = tui.TextView(card);
            tui.SetFocusable(tools[call.Id].Output, false);
            // No rows until there's output (FitOutput).
            tui.SetSize(tools[call.Id].Output, 0);
            Inner(tui, tools[call.Id].Output, OutputRows);
            tools[call.Id].Hint = BackgroundHint(tui, card, palette);
        }

        private void Join(ToolCall call, string title)
        {
            if (group == null) {
                DropWriting();
                Next(Piece.Block);
                long card = tui.Expander(message, "");
                tui.SetFocusable(card, false);
                long lines = tui.TextView(card);
                tui.SetFocusable(lines, false);
                // Many calls: a box that scrolls, the newest at the bottom.
                Inner(tui, lines, BoxRows);
                group = new Group(card, lines);
            }
            group.Calls.Add(new Looked(call.Id, call.Name, title));
            grouped[call.Id] = group;
            Draw(group);
        }

        // One call: its own title. More: what they did, counted; each one's line inside.
        private void Draw(Group group)
        {
            List<Looked> calls = group.Calls;
            State state = calls.Any(c => c.Summary == null) ? State.Running : calls.Any(c => !c.Ok) ? State.Failed : State.Ok;
            string title = calls.Count == 1 ? Line(calls[0])
                : ToolCards.GroupTitle(calls.Select(c => c.Tool).ToList()) + ToolCards.Targets(calls.Select(c => c.Title));
            Title(group.View, title, state);
            tui.SetText(group.Lines, "");
            for (int i = 0; i < calls.Count; ++i) {
                Looked call = calls[i];
                string done = call.Summary == null ? "…" : call.Ok ? "✓" : "✗";
                tui.AppendStyled(group.Lines, (i > 0 ? "\n" : "") + $"{done} {Line(call)}", call.Ok ? palette.Dim : palette.Error);
                if (call.Error != null)
                    tui.AppendStyled(group.Lines, "\n  " + call.Error, palette.Error);
            }
        }

        private static string Line(Looked call) => call.Title + (call.Summary is { Length: > 0 } summary ? " · " + summary : "");

        // A card's one line: its verb (the first word) in yellow, red when it failed, the rest plain;
        // the arrow says how it's going: gray while it runs, green when done, red when it failed.
        private enum State { Running, Ok, Failed }

        private void Title(long card, string text, State state)
        {
            tui.SetTitle(card, text);
            int verb = text.IndexOf(' ') is var space and >= 0 ? space : text.Length;
            tui.ExpanderTitleAccent(card, verb, state == State.Failed ? palette.Error : palette.Warning);
            tui.ExpanderMarkColor(card, state switch { State.Running => palette.Dim, State.Ok => palette.Done, _ => palette.Error });
        }

        private static string Running(Card card) =>
            ToolCards.Running(card.Title, card.Started is { } started ? TimeSpan.FromMilliseconds(Environment.TickCount64 - started) : null,
                card.Timeout, card.Lines);

        // The command began to run: its clock starts.
        public void CommandStarted(string id)
        {
            if (!tools.TryGetValue(id, out Card? card) || !card.Command)
                return;
            card.Started ??= Environment.TickCount64;
            Title(card.View, Running(card), State.Running);
        }

        private void Tick()
        {
            foreach (Card card in tools.Values.Where(c => c.Command))
                Title(card.View, Running(card), State.Running);
        }

        // No command runs any more: the clock stops.
        private void StopTicker()
        {
            if (!tools.Values.Any(c => c.Command))
                Close();
        }

        // The answer is over (or gone from the screen): nothing ticks any more.
        public void Close()
        {
            ticker?.Dispose();
            ticker = null;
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

        // The output's rows: as many as it has at the width now (it follows a resize), up to OutputRows.
        private void FitOutput(Card card) => tui.SetSize(card.Output, 0, 1);

        public void ToolOutput(string id, string piece)
        {
            if (!tools.TryGetValue(id, out Card? card))
                return;
            card.Lines += piece.Count(c => c == '\n');
            Title(card.View, card.Command ? Running(card) : $"{card.Title} · {ReadFileTool.Plural(card.Lines, "line")}", State.Running);
            if (card.Shown > LiveChars)
                return;
            if (card.Output == 0) {
                card.Output = tui.TextView(card.View);
                tui.SetFocusable(card.Output, false);
            }
            // The first piece takes the waiting line's place.
            else if (card.Shown == 0 && !card.Command)
                tui.SetText(card.Output, "");
            // The newline goes before the next line, not after this one: no empty row at the end.
            string text = card.Shown + piece.Length > LiveChars ? "… (more output)" : piece.EndsWith('\n') ? piece[..^1] : piece;
            tui.AppendStyled(card.Output, (card.Shown > 0 ? "\n" : "") + text, palette.Dim);
            card.Shown += piece.Length;
            if (card.Command)
                FitOutput(card);
        }

        public void EndTool(ToolCall call, ToolResult result)
        {
            if (grouped.Remove(call.Id, out Group? looked)) {
                Looked done = looked.Calls.First(c => c.Id == call.Id);
                done.Summary = result.Summary;
                done.Ok = result.Ok;
                done.Error = result.Ok ? null : result.Text.Trim().Split('\n')[0].TrimEnd('\r');
                Draw(looked);
                return;
            }
            if (!tools.Remove(call.Id, out Card? card))
                return;
            StopTicker();
            if (card.Hint != 0)
                tui.Destroy(card.Hint);
            Title(card.View, $"{card.Title} · {result.Summary}", result.Ok ? State.Ok : State.Failed);
            // A command's card folds once it's done (or moved): its output stays inside, a click away.
            // Only a command that said nothing (or never ran) gets the result put in.
            if (card.Command)
                tui.Expand(card.View, false);
            if (card.Command && card.Shown > 0)
                return;
            if (card.Command) {
                string text = result.Ok ? "(no output)" : result.Text.TrimEnd('\n');
                tui.AppendStyled(card.Output, text, result.Ok ? palette.Dim : palette.Error);
                FitOutput(card);
                return;
            }
            long output = card.Output;
            if (output == 0) {
                output = tui.TextView(card.View);
                tui.SetFocusable(output, false);
            }
            else
                tui.SetText(output, "");
            // A change made: open on its diff, in color.
            // Its start shows first; more scroll.
            tui.FollowTail(output, false);
            if (result.Ok && ToolCards.ShowsDiff(card.Tool)) {
                Inner(tui, output, ToolCards.DiffRows(card.Tool));
                var lines = ToolCards.Diff(result.Text, LineDiff.MaxLines);
                for (int i = 0; i < lines.Count; ++i) {
                    var (line, kind) = lines[i];
                    tui.AppendStyled(output, (i > 0 ? "\n" : "") + line, kind switch {
                        '+' => palette.DiffAdded,
                        '-' => palette.DiffRemoved,
                        '@' => palette.DiffHunk,
                        _ => palette.Dim,
                    }, kind == '…' ? Dim : 0);
                }
                return;
            }
            tui.AppendStyled(output, Preview(result.Text), result.Ok ? palette.Dim : palette.Error);
        }

        // What the model is writing for a tool call, by the id it has while it's written: a folded box
        // that fills as it comes, gone once the call is whole (its own card takes over).
        private sealed class Written(long view, long text)
        {
            public long View { get; } = view;
            public long Text { get; } = text;
            public string Name { get; set; } = "";
            public int Chars { get; set; }
            public ToolCards.Unescaper Unescaper { get; } = new();
        }

        private readonly Dictionary<string, Written> writing = [];

        public void ToolWriting(ToolCall call, string piece)
        {
            if (!writing.TryGetValue(call.Id, out Written? written)) {
                group = null;
                Next(Piece.Block);
                long card = tui.Expander(message, "");
                tui.SetColors(card, palette.Dim, Colors.Default);
                tui.ExpanderMarkColor(card, palette.Dim);
                tui.SetFocusable(card, false);
                long text = tui.TextView(card);
                tui.SetFocusable(text, false);
                Inner(tui, text, BoxRows);
                writing[call.Id] = written = new Written(card, text);
            }
            if (call.Name.Length > 0)
                written.Name = call.Name;
            written.Chars += piece.Length;
            tui.AppendStyled(written.Text, written.Unescaper.Feed(piece), palette.Dim);
            tui.SetTitle(written.View, $"✎ Writing {(written.Name.Length > 0 ? written.Name : "a tool call")} · {written.Chars} characters");
        }

        private void DropWriting()
        {
            foreach (Written written in writing.Values)
                tui.Destroy(written.View);
            writing.Clear();
        }

        // The answer was stopped: tools still running (or waiting for an OK) say so.
        public void StopTools()
        {
            DropWriting();
            foreach (Card card in tools.Values) {
                if (card.Hint != 0)
                    tui.Destroy(card.Hint);
                if (card.Command)
                    tui.Expand(card.View, false);
                else if (card.Shown == 0 && card.Output != 0)
                    tui.SetText(card.Output, "");
                Title(card.View, $"{card.Title} · stopped", State.Failed);
            }
            tools.Clear();
            Close();
            foreach (Group stopped in grouped.Values.Distinct().ToList()) {
                foreach (Looked call in stopped.Calls.Where(c => c.Summary == null)) {
                    call.Summary = "stopped";
                    call.Ok = false;
                }
                Draw(stopped);
            }
            grouped.Clear();
        }

        private const int LiveChars = 20_000;

        // A subagent's card says what it's doing in its title; it stays folded.
        public void ToolStatus(ToolCall call, string status)
        {
            if (tools.TryGetValue(call.Id, out Card? card))
                Title(card.View, $"{card.Title} · {status}", State.Running);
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
    // Rows a box of lines (thinking, reads in a row, what the model writes) takes before it scrolls.
    private const int BoxRows = 12;

    // Monitor events then wait for the user's next message, so they don't start the model again at once.
    public void Stop() => agent.Stop();

    // The session on screen, entry by entry, for going back (Esc) and drawing it again.
    private readonly List<SessionEntry> entries = [];

    private void ShowUsage(ChatUsage usage)
    {
        Usage = usage;
        // The prompt's progress isn't a speed for the note under the answer.
        if (usage.Live is { Reading: null })
            lastSpeed = usage.Live;
        if (working != null)
            tui.SetText(Spinner, Processing(usage.Live));
        UsageChanged?.Invoke();
    }

    // While the prompt is read (when the server says how far): that; then the speeds as it writes.
    private string Processing(ChatStats? live) =>
        (live?.Reading != null ? UsageText.Reading(live, ShowSpeed)
            : (working ?? "Processing...") + (ShowSpeed && live != null ? " " + UsageText.Speed(live, live: true) : "")) + " (Esc to stop)";

    // A new conversation on screen (cleared, resumed, gone back): drawn the way it looked when it streamed.
    private void ShowReset(IReadOnlyList<SessionEntry> saved)
    {
        ClearScreen();
        live?.Close();
        answering = false;
        reply = null;
        live = null;
        shellBox = null;
        entries.Clear();
        entries.AddRange(saved);
        shownFrom = RecentHistory.Start(entries, RecentHistory.Shown);
        Replay(entries, shownFrom);
    }

    // A saved session, newest first, back on screen and in the model's context.
    public void Resume(string id) => agent.Resume(id);

    // The newest saved session of this folder; false when there's none.
    public bool ContinueLast() => local?.ContinueLast() ?? false;

    public void OpenSessions()
    {
        IReadOnlyList<SessionInfo> all;
        try {
            all = saved();
        }
        catch (Exception e) {
            tui.Toast($"Couldn't list the saved sessions: {e.Message}", 4000, palette.Error);
            return;
        }
        var sessions = all.Where(s => s.Id != agent.SessionId).ToList();
        if (sessions.Count == 0) {
            tui.Toast("No other saved sessions in this folder");
            return;
        }
        OpenPicker("Sessions",
            sessions.Select(s => $"{s.Updated:dd MMM HH:mm}  {Shorten(s.Title, 50)}  · {s.Messages} messages"),
            0, index => Resume(sessions[index].Id));
    }

    private static string Shorten(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";

    // The first message drawn: the ones before it wait behind the "earlier messages" row.
    private int shownFrom;

    // "▲ N earlier messages · Load [50] [100] [All]", on top while some aren't drawn.
    public long Earlier { get; private set; }

    private static readonly int[] EarlierCounts = [50, 100, int.MaxValue];

    private void ShowEarlier(int hidden)
    {
        long row = Add(tui.Panel(Log, row: true), "");
        tui.SetSize(row, 1);
        tui.SetFocusable(row, false);
        string text = $"▲ {hidden} earlier {(hidden == 1 ? "message" : "messages")} · Load ";
        long label = tui.TextView(row);
        tui.SetFocusable(label, false);
        tui.SetSize(label, text.Length);
        tui.AppendStyled(label, text, palette.Dim);
        Earlier = tui.Buttons(row);
        foreach (int count in EarlierCounts)
            tui.ListAdd(Earlier, count == int.MaxValue ? "All" : count.ToString());
    }

    // A button of the row: that many more earlier messages drawn (all of them for the last).
    public void LoadEarlier(int index)
    {
        if (index < 0 || index >= EarlierCounts.Length || shownFrom == 0)
            return;
        shownFrom = RecentHistory.More(entries, shownFrom, EarlierCounts[index]);
        Redraw();
    }

    // Draws saved messages the way they looked when they streamed, from `from` on.
    private void Replay(IReadOnlyList<SessionEntry> entries, int from = 0)
    {
        string model = AgentSession.ModelName(connection());
        TuiReplyView? reply = null;
        Earlier = 0;
        if (from > 0)
            ShowEarlier(from);
        foreach (SessionEntry entry in entries.Skip(from)) {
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
                if (run.ExitCode != 0)
                    AppendLines(output, $"exit code {run.ExitCode}", palette.Error);
                reply = null;
                break;
            case ChatRole.User:
                long you = Add(UserMessage(tui, Log, palette), entry.Shown);
                if (entry.Typed != null)
                    ShowAttached(you, Mentions.Summaries(m.Content).Select(p => new AttachedPath(p.Path, p.Summary)).ToList());
                reply = null;
                break;
            case ChatRole.Assistant:
                reply ??= new TuiReplyView(tui, Add(ModelMessage(tui, Log), ""), palette, live: false);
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
                    reply.BeginTool(call, local?.ToolTitle(call) ?? call.Name);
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

    private readonly PastedTexts pastes = new();

    // A long paste: its marker goes in at the caret.
    public void FoldPaste(string text)
    {
        tui.Insert(Prompt, pastes.Add(text));
        PromptChanged(PromptText);
    }

    // Alt+V (or Ctrl+V, when the terminal lets it through): copied files go in as @mentions, a
    // picture is saved and goes in as "[Image #N]", text as a paste.
    public void PasteClipboard()
    {
        ClipboardReader.Content content = ClipboardReader.Read();
        string? insert = null;
        if (content.Files.Count > 0)
            insert = string.Join(" ", content.Files.Select(f => Mentions.Quote(workspace.Relative(f)))) + " ";
        else if (content.Png is { } png) {
            try {
                string folder = Mentions.PastedFolder;
                Directory.CreateDirectory(folder);
                string file = Path.Combine(folder, $"paste-{DateTime.Now:yyyyMMdd-HHmmss-fff}.png");
                File.WriteAllBytes(file, png);
                insert = pastes.AddImage(file) + " ";
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                tui.Toast($"Couldn't save the picture: {e.Message}", 5000, palette.Error);
                return;
            }
        }
        else if (content.Text is { Length: > 0 } text)
            insert = PastedTexts.Folds(text) ? pastes.Add(text) : text;
        if (insert == null) {
            tui.Toast("Nothing to paste: copy a picture or a file first", 3000);
            return;
        }
        tui.Insert(Prompt, insert);
        PromptChanged(PromptText);
    }

    // What was sent, with each "[Pasted Text #N]" back to its text.
    public string ExpandPastes(string text) => pastes.Expand(text);

    // Everything sent from the prompt, commands too. Saved with the session, so it's there next time.
    public void Remember(string text)
    {
        if (text.Trim().Length == 0)
            return;
        history.Add(text);
        local?.Remember(text);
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
        // An empty row between the prompt and the bar.
        jobGap = tui.Panel(parent);
        tui.SetSize(jobGap, 1);
        JobBar = tui.Buttons(parent);
        tui.SetSize(JobBar, 1);
        SetJobBarVisible(false);
        bottomPicker = NewPicker(parent);
        if (local != null) {
            local.Jobs.Changed += JobsChanged;
            local.Monitors.Changed += JobsChanged;
        }
    }

    public long JobBar { get; private set; }
    private long jobGap;

    private void SetJobBarVisible(bool visible)
    {
        tui.SetVisible(jobGap, visible);
        tui.SetVisible(JobBar, visible);
    }
    private IReadOnlyList<BackgroundItem> background = [];
    private bool onJobBar;
    // The chat is on screen (not the settings).
    private bool shown = true;

    private void ShowJobBar()
    {
        background = local != null ? BackgroundItems.Of(local.Jobs, local.Monitors) : [];
        tui.ListClear(JobBar);
        foreach (BackgroundItem item in background)
            tui.ListAdd(JobBar, item.Label);
        SetJobBarVisible(background.Count > 0 && shown && !(atBottom && PickerOpen));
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
    public void OpenRewind()
    {
        IReadOnlyList<RewindPoint> points = RewindPoint.From(entries);
        if (points.Count == 0) {
            tui.Toast("Nothing to go back to yet");
            return;
        }
        OpenPicker("Go back to · code: only the model's changes, not !commands",
            points.Select(p => p.Text.ReplaceLineEndings(" ⏎ ")), points.Count - 1, index => AskRewind(points[index]));
    }

    // How far back: the files the model changed since the message show above the question.
    private void AskRewind(RewindPoint point)
    {
        IReadOnlyList<FileRestore> files = local?.RewindPlan(point.Index) ?? [];
        var choices = RewindChoices.For(files.Count);
        if (files.Count > 0) {
            (string, int)[] lines = files.Select(f => (RewindChoices.Describe(f, workspace.Relative(f.Full)), f.ChangedSince ? palette.Shell : Colors.Default))
                .ToArray();
            ShowDetails($"Files · {files.Count}", "The model changed these since (its changes only, not !commands); going back with the code puts them back:", lines);
        }
        OpenPicker(files.Count > 0 ? "Go back to before this message?" : "Go back to before this message? What came after it is dropped.",
            choices.Select(c => c.Row), 0, answer => {
                HideDetails();
                if (choices[answer].Mode is { } mode && !Streaming)
                    agent.Rewind(point, mode);
            }, HideDetails);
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
    public void Init() => agent.Init();

    // /memory: the instructions files first, then the memories; a pick shows one.
    public void OpenMemory()
    {
        if (Elsewhere("/memory") || local == null)
            return;
        IReadOnlyList<Memory> saved = local.Memories.List();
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
            local!.Memories.Forget(memory.Name);
            tui.Toast($"Forgot \"{memory.Name}\"", 2000);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ToolException) {
            tui.Toast($"Couldn't delete it: {e.Message}", 4000, palette.Error);
        }
    }

    // A question from the session: what it's about shows above it; the first answer (here or in
    // another UI) counts. Closing it (Esc) says no.
    private void Ask(QuestionAsked question)
    {
        void Closed()
        {
            HideDetails();
            tui.SetVisible(planView, false);
        }
        if (question.Details is { } details)
            ShowDetails(details.Title, details.Path, details.Lines.Select(l => (l.Text, ToneColor(l.Tone))).ToArray());
        if (question.Plan != null)
            ShowPlan(question.Plan);
        // Questions go above the prompt: a list open in the job bar's place closes.
        if (atBottom)
            ClosePicker();
        void Answer(int row)
        {
            Closed();
            // Put back to wait (the chat hid): no answer yet.
            if (questions.IsWaiting(question.Id))
                return;
            questions.Closed(question.Id);
            agent.Answer(question.Id, row);
            AskNext();
        }
        OpenPicker(question.Title, question.Rows, 0, Answer, () => Answer(-1));
        PickerAsks = true;
        // The focus stays in it, whatever is clicked.
        tui.SetModal(Picker);
    }

    // /mcp: the servers and how they are; picking one shows it and what can be done with it.
    // "/mcp reload" reads the config files again.
    public void OpenMcp(string argument = "")
    {
        if (Elsewhere("/mcp") || local == null)
            return;
        if (argument.Equals("reload", StringComparison.OrdinalIgnoreCase)) {
            local.ReloadMcp();
            return;
        }
        if (argument.Length > 0) {
            tui.Toast("/mcp shows the servers, /mcp reload reads the config again");
            return;
        }
        IReadOnlyList<McpServer> servers = local.Mcp.Servers;
        if (servers.Count == 0) {
            tui.Toast($"No MCP servers. Add them to {local.UserMcpPath} or .mcp.json in the project, then /mcp reload.", 6000);
            return;
        }
        int width = servers.Max(s => s.Name.Length);
        OpenPicker("MCP servers", servers.Select(s => s.Name.PadRight(width) + "  " + McpState(s)), 0,
            index => OpenMcpServer(servers[index]));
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
                string? problem = local!.Mcp.Enable(server);
                tui.Toast(problem == null ? $"Connecting to {server.Name}…" : $"Connecting, but couldn't save it: {problem}",
                    problem == null ? 1500 : 5000, problem == null ? Colors.Default : palette.Error);
            }));
        else {
            actions.Add(("Reconnect", () => {
                local!.Mcp.Reconnect(server);
                tui.Toast($"Connecting to {server.Name} again…", 1500);
            }));
            actions.Add(("Disable", () => {
                string? problem = local!.Mcp.Disable(server);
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

    private long NewPicker(long parent)
    {
        long list = tui.List(parent);
        tui.SetBorder(list, true);
        tui.ListFilterable(list, true);
        tui.SetVisible(list, false);
        return list;
    }

    // `dismissed` runs when it closes without a pick.
    // A list over the prompt; `pick` gets the row picked.
    public void Choose(string title, IEnumerable<string> rows, Action<int> pick) => OpenPicker(title, rows, 0, pick);

    private void OpenPicker(string title, IEnumerable<string> rows, int selected, Action<int> pick, Action? dismissed = null)
    {
        if (atBottom)
            SetJobBarVisible(false);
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
    public void Clear() => agent.Clear();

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
        IReadOnlyList<SessionInfo> before;
        try {
            before = local?.Saved() ?? [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            before = [];
        }
        var rows = WelcomeInfo.Rows(WelcomeInfo.Version(), FolderLabel.For(ShellFolder, home), before);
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
