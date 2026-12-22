using HxTCode.Agent;
using HxTCode.Connections;
using HxTCode.Mcp;
using HxTTui;
using HxTCode.Tools;

namespace HxTCode.Ui;

internal sealed class App : IDisposable
{
    private readonly Tui tui;
    private readonly Settings settings;
    private readonly string settingsPath;
    private readonly ChatView chat;
    private readonly SettingsView settingsView;
    private readonly long status;
    // The permission mode, left of the model, when it isn't Normal.
    // Bottom right: "allow reads · qwen4 · think high · 2 subagents".
    private readonly long badge;
    // Bottom left: "ctx 12k/128k · 9%", the percent colored by how full it is.
    private readonly long contextView;
    private Palette palette = UiStyles.Dark;
    // The default mode in the settings, to see when a save changed it.
    private PermissionMode savedMode;
    private readonly long tokens;
    // The model's context size, once the server said (asked after the first answer, when it's loaded).
    private int? contextSize;
    private bool askedContext;
    // The empty rows under the chat while its messages don't fill the screen.
    private readonly long filler;
    private bool inSettings;
    // Where the user's own slash commands come from: the project's .hxtcode/commands and this folder.
    private readonly string projectRoot;
    private readonly string userCommands = Home.CommandsFolder(Home.Variable, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
    private readonly DoubleTap quit = new(TimeSpan.FromSeconds(2));
    private readonly DoubleTap clearPrompt = new(TimeSpan.FromSeconds(2));
    private readonly LongTurns turns = new();

    private readonly Jobs? jobs;
    private readonly IAgentSession agent;
    // The session itself when it runs in this process (null: joined, it runs elsewhere).
    private readonly AgentSession? local;
    // /sessions: the sessions on the server, to join one (null where there's no such list).
    private readonly Action<App>? sessions;
    // On the server (other UIs can attach), or taken over by it.
    private string linked = "";
    // /quit and Ctrl+C twice: what they do, and what the toast calls it.
    private readonly Action leave;
    private readonly string leaving;
    private bool closed;

    // The screen of `agent`, inside `root`. The permission mode is the session's unless `mode` says.
    public App(Tui tui, long root, Settings settings, string settingsPath, AgentSession agent, Jobs jobs, bool continueLast,
        PermissionMode? mode, Action leave, string leaving = "quit", Action<App>? sessions = null)
        : this(tui, root, settings, settingsPath, agent, agent, agent.Workspace.Root, () => agent.Saved(), jobs, continueLast, mode,
            leave, leaving, sessions)
    {
    }

    // A session that runs elsewhere (on the server, or a CLI's there), joined: `saved` lists its folder's
    // saved conversations.
    public App(Tui tui, long root, Settings settings, string settingsPath, IAgentSession agent, string folder,
        Func<IReadOnlyList<SessionInfo>> saved, Action leave, string leaving, Action<App>? sessions)
        : this(tui, root, settings, settingsPath, agent, null, folder, saved, null, false, null, leave, leaving, sessions)
    {
    }

    private App(Tui tui, long root, Settings settings, string settingsPath, IAgentSession agent, AgentSession? local, string folder,
        Func<IReadOnlyList<SessionInfo>> saved, Jobs? jobs, bool continueLast, PermissionMode? mode, Action leave, string leaving,
        Action<App>? sessions)
    {
        this.tui = tui;
        this.settings = settings;
        this.settingsPath = settingsPath;
        this.jobs = jobs;
        this.agent = agent;
        this.local = local;
        this.leave = leave;
        this.leaving = leaving;
        this.sessions = sessions;
        projectRoot = folder;

        chat = new ChatView(tui, root, agent, local, folder, () => settings.Connection, saved);
        chat.FillCommands(LoadCommands());
        if (jobs != null)
            jobs.Changed += JobsChanged;
        if (chat.Monitors != null)
            chat.Monitors.Changed += JobsChanged;
        if (mode != null)
            chat.Permissions.Mode = mode.Value;
        savedMode = settings.Permissions.Mode;
        chat.PlanModeChanged += ShowMode;
        if (local != null)
            chat.Permissions.Judge = new ModelJudge(() => settings.Permissions.JudgeConnection(settings.Connection), local.Recent);
        chat.Permissions.Settings = () => settings.Permissions;
        settingsView = new SettingsView(tui, root, settings, settingsPath);
        settingsView.Saved += () => {
            contextSize = null;
            if (local != null)
                local.ContextSize = null;
            askedContext = false;
            if (settings.Permissions.Mode != savedMode) {
                savedMode = settings.Permissions.Mode;
                if (local != null)
                    chat.Permissions.Mode = savedMode;
            }
            ApplySettings();
        };
        settingsView.StyleShown += ApplyStyle;
        chat.UsageChanged += () => {
            AskContext();
            ShowStatus();
        };
        chat.TurnStarted += turns.Start;
        chat.TurnEnded += Notify;

        // Between the chat and the status lines, so those stay at the bottom.
        filler = tui.Panel(root);
        tui.SetSize(filler, 0, 1);
        tui.SetFocusable(filler, false);

        // What runs in the background, right above the model.
        chat.AddJobBar(root);

        // The context and the server on the left, in gray; on the right the mode, the model in
        // blue, its thinking and the subagents. Under it the tokens. (The folder is in the box at the
        // top of the chat.)
        long statusRow = tui.Panel(root, row: true);
        tui.SetSize(statusRow, 1);
        tui.SetFocusable(statusRow, false);
        contextView = tui.TextView(statusRow);
        tui.SetFocusable(contextView, false);
        status = tui.Status(statusRow);
        tui.SetSize(status, 0, 1);
        badge = tui.TextView(statusRow);
        tui.SetFocusable(badge, false);
        chat.AgentsListed += ShowMode;

        tokens = tui.Status(root);
        tui.SetSize(tokens, 1);

        // The subagents, under everything.
        chat.AddAgentList(root);
        ApplySettings();

        tui.Event += OnEvent;
        ShowChat();
        if (continueLast && !chat.ContinueLast())
            tui.Toast("No saved session in this folder yet");
    }

    private void JobsChanged() => tui.Post(() => {
        if (!closed)
            ShowStatus();
    });

    // Stops drawing the session (it goes on); the caller destroys `root`.
    public void Dispose()
    {
        if (closed)
            return;
        closed = true;
        tui.Event -= OnEvent;
        if (jobs != null)
            jobs.Changed -= JobsChanged;
        if (chat.Monitors != null)
            chat.Monitors.Changed -= JobsChanged;
        chat.Dispose();
    }

    private void ShowChat()
    {
        inSettings = false;
        settingsView.Show(false);
        chat.Show(true);
        tui.SetVisible(filler, true);
    }

    private void ShowSettings()
    {
        inSettings = true;
        chat.Show(false);
        tui.SetVisible(filler, false);
        settingsView.Show(true);
    }

    private void ApplySettings()
    {
        ApplyStyle(settings.Style);
        chat.ShowSpeed = settings.Ui.ShowSpeed;
        if (local != null) {
            local.AutoCompact = settings.Compact;
            local.ToolSteps = settings.ToolSteps;
        }
        tui.SetVisible(tokens, settings.Ui.ShowTokens);
        ShowStatus();
    }

    // Every color on screen, and what moves behind the prompt. Picking a row in /settings > Style
    // shows it right away; leaving without saving comes back to the saved one.
    private void ApplyStyle(UiStyle style)
    {
        palette = UiStyles.PaletteOf(style);
        tui.SetTheme(palette.ThemeColors());
        tui.SetColors(status, palette.Dim, Colors.Default);
        tui.StatusLeftColor(status, palette.Dim);
        tui.SetColors(tokens, palette.Dim, Colors.Default);
        settingsView.SetStyle(palette);
        chat.SetStyle(palette);
    }

    // The server link changed: the model's line says so.
    // A list over the prompt (the sessions to join); `pick` gets the row.
    public void Choose(string title, IEnumerable<string> rows, Action<int> pick) => chat.Choose(title, rows, pick);

    public void Toast(string text, int milliseconds = 3000) => tui.Toast(text, milliseconds);

    public void Focus() => tui.Focus(chat.Prompt);

    // Joined: where it runs, in the status line.
    public void ShowJoined(string where)
    {
        linked = " · joined, " + where;
        ShowStatus();
    }

    public void ShowLink(bool linked, bool takenOver)
    {
        this.linked = takenOver ? " · the server took this session over" : linked ? " · on the server" : "";
        ShowStatus();
    }

    private void ShowStatus()
    {
        string server = settings.Connection is IOpenAiConnection c ? c.Url : "";
        ShowContext();
        tui.SetText(status, (server.Length > 0 && settings.Ui.ShowContext ? " · " : " ") + server + linked);
        tui.StatusRight(status, "");
        tui.StatusRight(tokens, settings.Ui.ShowTokens ? UsageText.Tokens(chat.Usage) : "");
        ShowMode();
    }

    private void ShowContext()
    {
        tui.SetText(contextView, "");
        tui.SetVisible(contextView, settings.Ui.ShowContext);
        if (!settings.Ui.ShowContext)
            return;
        string context = " ctx " + UsageText.Context(chat.Usage.Context, contextSize);
        tui.AppendStyled(contextView, context, palette.Dim);
        int width = context.Length;
        if (UsageText.Percent(chat.Usage.Context, contextSize) is { } percent) {
            string shown = $" · {percent}%";
            tui.AppendStyled(contextView, " · ", palette.Dim);
            tui.AppendStyled(contextView, $"{percent}%", UiStyles.ContextColor(percent, palette), attrs: 1);
            width += shown.Length;
        }
        tui.SetSize(contextView, width);
    }

    // Bottom right: plan mode (when on), the permission mode, the model, its thinking, the subagents.
    private void ShowMode()
    {
        PermissionMode mode = chat.Permissions.Mode;
        var parts = new List<(string Text, int Color)>();
        if (chat.PlanMode)
            parts.Add(("⏸ plan mode", PlanColor));
        parts.Add((PermissionModes.Name(mode).ToLowerInvariant(), mode == PermissionMode.Normal ? palette.Dim : ModeColor(mode)));
        parts.Add((settings.Connection is IOpenAiConnection c ? (c.Model.Length > 0 ? c.Model : "no model") : settings.Connection.DisplayType,
            palette.Agent));
        if (settings.Connection is LocalOpenAiConnection { ThinkingPicked.Length: > 0 } thinks)
            parts.Add(("think " + thinks.ThinkingPicked + (thinks.ThinkingRefused ? " (the server said no)" : ""), palette.Dim));
        if (chat.RunningAgents is var agents and > 0)
            parts.Add((ReadFileTool.Plural(agents, "subagent"), palette.Dim));
        tui.SetText(badge, "");
        int width = 0;
        for (int i = 0; i < parts.Count; ++i) {
            string text = (i > 0 ? " · " : "") + parts[i].Text;
            tui.AppendStyled(badge, i > 0 ? " · " : "", palette.Dim);
            tui.AppendStyled(badge, parts[i].Text, parts[i].Color);
            width += text.Length;
        }
        tui.SetSize(badge, width + 1);
    }

    private const int PlanColor = 0x5FD7AF;

    // The more it lets through, the hotter the color.
    private static int ModeColor(PermissionMode mode) => mode switch {
        PermissionMode.AllowReads => 0x5FD7D7,
        PermissionMode.AllowReadWrite => 0xFFD75F,
        PermissionMode.AllowAll => 0xFF5F5F,
        PermissionMode.Auto => 0xD787FF,
        _ => Colors.Default,
    };

    // Shift+Tab in the prompt: the next mode, for this run only (the default is in /settings).
    private void CycleMode()
    {
        if (chat.Elsewhere("Shift+Tab"))
            return;
        PermissionMode next = PermissionModes.Next(chat.Permissions.Mode);
        chat.Permissions.Mode = next;
        ShowMode();
        string more = next == PermissionMode.Auto ? ": a model judges each request, the rest is asked" : "";
        tui.Toast($"Mode: {PermissionModes.Name(next)}{more} (Shift+Tab: next)", 2500, ModeColor(next));
    }

    private void AskContext()
    {
        // Auto-compact needs it too.
        if (askedContext || (!settings.Ui.ShowContext && !settings.Compact.Auto))
            return;
        askedContext = true;
        IConnection asked = settings.Connection;
        _ = Task.Run(async () => {
            int? size = await asked.ContextSizeAsync();
            tui.Post(() => {
                if (closed || asked != settings.Connection)
                    return;
                contextSize = size;
                if (local != null)
                    local.ContextSize = size;
                ShowStatus();
            });
        });
    }

    // A long turn is over: a note on screen, and the bell (and a system notification) when the user
    // looks elsewhere.
    private void Notify(TurnEnd end)
    {
        if (turns.End(settings.Ui.Notify, TimeSpan.FromSeconds(settings.Ui.NotifyAfterSeconds)) is not { } turn)
            return;
        string text = LongTurns.Text(end, turn.Took);
        tui.Toast(text, 5000, end == TurnEnd.Failed ? UiStyles.PaletteOf(settings.Style).Error : Colors.Default);
        if (turn.Alert)
            tui.Notify("HxTCode", text, settings.Ui.Notify == NotifyMode.BellAndSystem
                ? NotifyFlags.Bell | NotifyFlags.System : NotifyFlags.Bell);
    }

    private void OnEvent(UiEvent e)
    {
        if (e.Type == EventType.Focus) {
            turns.Focus(e.Index == 1);
            return;
        }
        // Ctrl+C with something selected copies it (the library does that); without, it stops
        // an answer, or quits when pressed twice.
        if (e.Type == EventType.Change && e.Handle == chat.Prompt) {
            // The text now, not the event's: a submit's "emptied" comes after the prompt may have been
            // filled again (a "!command" that has to wait).
            chat.PromptChanged(chat.PromptText);
            return;
        }
        if (e.Type == EventType.Query && e.Handle == chat.MentionPicker) {
            chat.FillMentions(e.Text ?? "");
            return;
        }
        // A fresh "/": the command files are read again, so new ones show up.
        if (e.Type == EventType.Query && e.Handle == chat.CommandPicker) {
            if (string.IsNullOrEmpty(e.Text))
                chat.FillCommands(LoadCommands());
            return;
        }
        if (e.Type == EventType.Copy) {
            tui.Toast("Copied", 1500);
            return;
        }
        // A click on a link in an answer.
        if (e.Type == EventType.Link) {
            if (Browser.WebPage(e.Text) is not { } page)
                tui.Toast($"Not a web page: {e.Text}", 4000);
            else if (!Browser.Open(page))
                tui.Toast($"Couldn't open a browser: {page}", 8000);
            return;
        }
        if (e.Type == EventType.Key && Keys.IsCtrlB(e.Key, e.Modifiers)) {
            chat.MoveToBackground();
            return;
        }
        if (e.Type == EventType.Key && e.Key == Keys.CtrlC) {
            if (chat.Streaming)
                chat.Stop();
            else if (quit.Press())
                leave();
            else
                tui.Toast($"Press Ctrl+C again to {leaving}", 2000);
            return;
        }

        if (inSettings) {
            if (settingsView.Handle(e))
                return;
            if (e.Type == EventType.Key && Keys.IsCtrlS(e.Key, e.Modifiers))
                settingsView.FocusSave();
            // With changes, the first Esc goes to Save instead.
            else if (e.Type == EventType.Key && e.Key == Keys.Esc && !settingsView.HoldOnEscape()) {
                if (settingsView.SectionOpen)
                    settingsView.Show(true);
                else
                    ShowChat();
            }
            return;
        }

        if (chat.PickerOpen) {
            if (e.Type == EventType.Activate && e.Handle == chat.Picker) {
                chat.Pick(e.Index);
                return;
            }
            if (e.Type == EventType.Key && e.Key == Keys.Esc) {
                chat.Pick(-1);
                return;
            }
            // Anything else (a click on the prompt...) closes it and goes on as usual; a question
            // stays and takes the focus back, until it's answered (Esc says no).
            if (e.Handle == chat.Picker)
                return;
            if (chat.PickerAsks) {
                chat.FocusPicker();
                return;
            }
            chat.Pick(-1);
        }

        if (e.Type == EventType.Paste && e.Handle == chat.Prompt)
            chat.FoldPaste(e.Text ?? "");
        else if (e.Type == EventType.Key && e.Handle == chat.Prompt && Keys.IsPaste(e.Key, e.Modifiers))
            chat.PasteClipboard();
        else if (e.Type == EventType.Submit && e.Handle == chat.Prompt)
            Submit(chat.ExpandPastes(e.Text ?? ""));
        else if (e.Type == EventType.Key && e.Handle == chat.Prompt && e.Key == Keys.Up && (e.Modifiers & Keys.Shift) != 0)
            chat.OpenHistory();
        else if (e.Type == EventType.Key && e.Handle == chat.Prompt && e.Key == Keys.Tab && (e.Modifiers & Keys.Shift) != 0)
            CycleMode();
        else if (e.Type == EventType.Key && e.Handle == chat.Prompt && e.Key == Keys.Up) {
            if (chat.PromptText.Length > 0 || !chat.TakeBackQueued())
                chat.HistoryOlder();
        }
        else if (e.Type == EventType.Key && e.Handle == chat.Prompt && e.Key == Keys.Down) {
            if (!chat.HistoryNewer() && !chat.EnterAgentList())
                chat.EnterJobBar();
        }
        else if (e.Type == EventType.Select && e.Handle == chat.AgentList)
            chat.AgentListMoved(e.Index);
        else if (e.Type == EventType.Activate && e.Handle == chat.AgentList)
            chat.OpenAgent(e.Index);
        else if (e.Type == EventType.Key && e.Handle == chat.AgentList && e.Key is 'x' or 'X')
            chat.StopPickedAgent();
        else if (e.Type == EventType.Key && e.Handle == chat.AgentList && e.Key == Keys.Esc)
            chat.LeaveAgentList();
        else if (e.Type == EventType.Key && e.Handle == chat.AgentList && e.Key >= ' ' && e.Key < Keys.Up && e.Modifiers == 0)
            chat.TypeFromAgentList(e.Key);
        else if (e.Type == EventType.Activate && e.Handle == chat.Earlier && chat.Earlier != 0)
            chat.LoadEarlier(e.Index);
        else if (e.Type == EventType.Activate && e.Handle == chat.JobBar)
            chat.OpenBackground(e.Index);
        else if (e.Type == EventType.Key && e.Handle == chat.JobBar && (e.Key == Keys.Up || e.Key == Keys.Esc))
            chat.LeaveJobBar();
        else if (e.Type == EventType.Key && e.Key == Keys.Esc)
            Escape();
    }

    private IReadOnlyList<CustomCommand> LoadCommands() => CustomCommands.Load(projectRoot, userCommands);

    // The command file's text, arguments put in, goes as the message.
    private void RunOwn(CustomCommand command, string arguments)
    {
        string message = command.Expand(arguments).Trim();
        if (message.Length == 0)
            tui.Toast($"/{command.Name} has no text");
        else
            chat.Send(message);
    }

    // Esc stops an answer (subagents go on: x twice on one in their list stops it); else twice clears
    // the prompt; on an empty prompt it opens the list to go back to before one of the user's messages.
    // A subagent's chat on screen: Esc goes back to the main one first.
    private void Escape()
    {
        if (chat.ShowingAgent)
            chat.ShowMainChat();
        else if (chat.Streaming)
            chat.Stop();
        else if (chat.PromptText.Length == 0)
            chat.OpenRewind();
        else if (clearPrompt.Press())
            chat.SetPrompt("");
        else
            tui.Toast("Press Esc again to clear", 2000);
    }

    // /thinking: when the model can think, a list of levels; the pick is saved with the endpoint.
    private void OpenThinking()
    {
        if (settings.Connection is not LocalOpenAiConnection connection)
            return;
        _ = Task.Run(async () => {
            ThinkingMenu menu = await connection.ThinkingMenuAsync();
            tui.Post(() => {
                if (closed || connection != settings.Connection)
                    return;
                if (menu.Names.Count == 0) {
                    tui.Toast(menu.Why, 4000);
                    return;
                }
                chat.OpenThinking(menu, index => {
                    connection.PickThinking(menu, index);
                    try {
                        settings.Save(settingsPath);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                        tui.Toast($"Couldn't save: {e.Message}", 5000, UiStyles.PaletteOf(settings.Style).Error);
                    }
                    ShowStatus();
                });
            });
        });
    }

    // /hxt_cache_context: the engine writes this chat's newest cache snapshot to its disk.
    private void SaveEngineCache()
    {
        if (settings.Connection is not HxtModelEngineConnection engine) {
            tui.Toast("/hxt_cache_context needs the HxT Model Engine endpoint (/settings)", 4000);
            return;
        }
        string model = engine.Model, conversation = agent.SessionId;
        tui.Toast("Saving the context cache...", 1500);
        _ = Task.Run(async () => {
            string text;
            bool failed = false;
            try {
                int files = await engine.SaveCacheAsync(model, conversation);
                text = files > 0 ? $"Context cache saved ({ReadFileTool.Plural(files, "file")})" : "Context cache: nothing new to save";
            }
            catch (ConnectionException e) {
                failed = true;
                text = $"Couldn't save the context cache: {e.Message}";
            }
            tui.Post(() => {
                if (!closed)
                    tui.Toast(text, 4000, failed ? UiStyles.PaletteOf(settings.Style).Error : Colors.Default);
            });
        });
    }

    private void Submit(string text)
    {
        // While something runs, messages are queued; commands and "!" runs wait (they stay in the prompt).
        if (chat.Streaming && Commands.NeedsIdle(text)) {
            chat.SetPrompt(text);
            tui.Toast("Wait for the answer, or press Esc to stop it");
            return;
        }
        chat.Remember(text);
        // A message (not a command) with a subagent's chat on screen goes to that subagent; anything
        // else goes to the main conversation, so that one shows.
        if (Shell.Command(text) == null && !text.TrimStart().StartsWith('/') && chat.SendToAgent(text))
            return;
        chat.ShowMainChat();
        if (Shell.Command(text) is { } command) {
            chat.RunShell(command);
            return;
        }
        switch (Commands.Parse(text)) {
        case Command.Help:
            chat.ShowHelp();
            break;
        case Command.Settings:
            ShowSettings();
            break;
        case Command.Clear:
            chat.Clear();
            break;
        case Command.Resume:
            chat.OpenSessions();
            break;
        case Command.Jobs:
            chat.OpenJobs();
            break;
        case Command.Compact:
            chat.Compact(Commands.Argument(text));
            break;
        case Command.Mcp:
            chat.OpenMcp(Commands.Argument(text));
            break;
        case Command.Sessions when sessions == null:
            tui.Toast("No list of sessions here");
            break;
        case Command.Sessions:
            sessions!(this);
            break;
        case Command.Plan:
            if (chat.Elsewhere("/plan"))
                break;
            chat.PlanMode = !chat.PlanMode;
            tui.Toast(chat.PlanMode ? "Plan mode: the model looks around and plans, nothing changes (/plan again to leave)" : "Plan mode off", 2000);
            break;
        case Command.Thinking:
            OpenThinking();
            break;
        case Command.Init:
            chat.Init();
            break;
        case Command.Memory:
            chat.OpenMemory();
            break;
        case Command.HxtCacheContext:
            SaveEngineCache();
            break;
        case Command.Quit:
            leave();
            break;
        case Command.Unknown when CustomCommands.Find(LoadCommands(), text) is { } own:
            RunOwn(own, CustomCommands.Parse(text)!.Value.Arguments);
            break;
        case Command.Unknown:
            tui.Toast($"Unknown command {text.Trim()}");
            break;
        default:
            if (text.Trim().Length > 0)
                chat.Send(text.Trim());
            break;
        }
    }
}
