using HxTCode.Connections;
using HxTCode.Native;
using HxTCode.Tools;

namespace HxTCode.Ui;

internal sealed class App
{
    private readonly Tui tui;
    private readonly Settings settings;
    private readonly ChatView chat;
    private readonly SettingsView settingsView;
    private readonly long status;
    private readonly long folder;
    // The model's context size, once the server said (asked after the first answer, when it's loaded).
    private int? contextSize;
    private bool askedContext;
    // The empty rows under the chat while its messages don't fill the screen.
    private readonly long filler;
    private bool inSettings;
    private readonly DoubleTap quit = new(TimeSpan.FromSeconds(2));
    private readonly DoubleTap clearPrompt = new(TimeSpan.FromSeconds(2));
    private readonly LongTurns turns = new();

    private readonly Jobs jobs;

    public App(Tui tui, Settings settings, string settingsPath, Workspace workspace, SessionStore sessions, Jobs jobs, bool continueLast)
    {
        this.tui = tui;
        this.settings = settings;
        this.jobs = jobs;

        long root = tui.Root;
        chat = new ChatView(tui, root, workspace, sessions, jobs);
        jobs.Changed += () => tui.Post(ShowStatus);
        chat.Monitors.Changed += () => tui.Post(ShowStatus);
        // Monitor events start turns on their own, with the connection of the moment.
        chat.Connection = () => settings.Connection;
        settingsView = new SettingsView(tui, root, settings, settingsPath);
        settingsView.Saved += () => {
            contextSize = null;
            chat.ContextSize = null;
            askedContext = false;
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

        // The model in blue on the left, the context on the right; under it the folder and the tokens.
        status = tui.Status(root);
        tui.SetSize(status, 1);

        folder = tui.Status(root);
        tui.SetSize(folder, 1);
        ShowFolder();
        chat.ShellFolderChanged += ShowFolder;
        ApplySettings();

        tui.Event += OnEvent;
        ShowChat();
        if (continueLast && !chat.ContinueLast(settings.Connection))
            tui.Toast("No saved session in this folder yet");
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

    // Where "!" commands run.
    private void ShowFolder() =>
        tui.SetText(folder, settings.Ui.ShowFolder
            ? " " + FolderLabel.For(chat.ShellFolder, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))
            : "");

    private void ApplySettings()
    {
        ApplyStyle(settings.Style);
        chat.ShowSpeed = settings.Ui.ShowSpeed;
        chat.AutoCompact = settings.Compact;
        tui.SetVisible(folder, settings.Ui.ShowFolder || settings.Ui.ShowTokens);
        ShowFolder();
        ShowStatus();
    }

    // Every color on screen, and what moves behind the prompt. Picking a row in /settings > Style
    // shows it right away; leaving without saving comes back to the saved one.
    private void ApplyStyle(UiStyle style)
    {
        Palette palette = UiStyles.PaletteOf(style);
        tui.SetTheme(palette);
        tui.SetColors(status, palette.Dim, Colors.Default);
        tui.StatusLeftColor(status, palette.Agent);
        tui.SetColors(folder, palette.Dim, Colors.Default);
        settingsView.SetStyle(palette);
        chat.SetStyle(palette, settings.Connection);
    }

    private void ShowStatus()
    {
        string model = settings.Connection is IOpenAiConnection c
            ? $" {(c.Model.Length > 0 ? c.Model : "no model")} @ {c.Url}"
            : $" {settings.Connection.DisplayType}";
        tui.SetText(status, model);
        // What runs in the background shows in the bar above the model.
        tui.StatusRight(status, settings.Ui.ShowContext ? "ctx " + UsageText.Context(chat.Usage.Context, contextSize) : "");
        tui.StatusRight(folder, settings.Ui.ShowTokens ? UsageText.Tokens(chat.Usage) : "");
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
                if (asked != settings.Connection)
                    return;
                contextSize = size;
                chat.ContextSize = size;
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
            chat.PromptChanged(e.Text ?? "");
            return;
        }
        if (e.Type == EventType.Query && e.Handle == chat.MentionPicker) {
            chat.FillMentions(e.Text ?? "");
            return;
        }
        if (e.Type == EventType.Copy) {
            tui.Toast("Copied", 1500);
            return;
        }
        if (e.Type == EventType.Key && e.Key == Keys.CtrlC) {
            if (chat.Streaming)
                chat.Stop();
            else if (quit.Press())
                tui.Stop();
            else
                tui.Toast("Press Ctrl+C again to quit", 2000);
            return;
        }

        if (inSettings) {
            if (settingsView.Handle(e))
                return;
            if (e.Type == EventType.Key && e.Key == Keys.Esc) {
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

        if (e.Type == EventType.Submit && e.Handle == chat.Prompt)
            Submit(e.Text ?? "");
        else if (e.Type == EventType.Key && e.Handle == chat.Prompt && e.Key == Keys.Up && (e.Modifiers & Keys.Shift) != 0)
            chat.OpenHistory();
        else if (e.Type == EventType.Key && e.Handle == chat.Prompt && e.Key == Keys.Up)
            chat.HistoryOlder();
        else if (e.Type == EventType.Key && e.Handle == chat.Prompt && e.Key == Keys.Down) {
            if (!chat.HistoryNewer())
                chat.EnterJobBar();
        }
        else if (e.Type == EventType.Activate && e.Handle == chat.JobBar)
            chat.OpenBackground(e.Index);
        else if (e.Type == EventType.Key && e.Handle == chat.JobBar && (e.Key == Keys.Up || e.Key == Keys.Esc))
            chat.LeaveJobBar();
        else if (e.Type == EventType.Key && e.Key == Keys.Esc)
            Escape();
    }

    // Esc stops an answer; else twice clears the prompt; on an empty prompt it opens the list to go
    // back to before one of the user's messages.
    private void Escape()
    {
        if (chat.Streaming)
            chat.Stop();
        else if (chat.PromptText.Length == 0)
            chat.OpenRewind(settings.Connection);
        else if (clearPrompt.Press())
            chat.SetPrompt("");
        else
            tui.Toast("Press Esc again to clear", 2000);
    }

    private void Submit(string text)
    {
        chat.Remember(text);
        if (Shell.Command(text) is { } command) {
            chat.RunShell(command);
            return;
        }
        switch (Commands.Parse(text)) {
        case Command.Settings:
            ShowSettings();
            break;
        case Command.Clear:
            chat.Clear();
            break;
        case Command.Resume:
            chat.OpenSessions(settings.Connection);
            break;
        case Command.Jobs:
            chat.OpenJobs();
            break;
        case Command.Compact:
            chat.Compact(settings.Connection, Commands.Argument(text));
            break;
        case Command.Quit:
            tui.Stop();
            break;
        case Command.Unknown:
            tui.Toast($"Unknown command {text.Trim()}");
            break;
        default:
            if (text.Trim().Length > 0)
                chat.Send(settings.Connection, text.Trim());
            break;
        }
    }
}
