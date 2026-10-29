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
    private bool inSettings;
    private readonly DoubleTap quit = new(TimeSpan.FromSeconds(2));

    public App(Tui tui, Settings settings, string settingsPath, Workspace workspace)
    {
        this.tui = tui;
        this.settings = settings;

        long root = tui.Root;
        chat = new ChatView(tui, root, workspace);
        settingsView = new SettingsView(tui, root, settings, settingsPath);
        settingsView.Saved += ShowStatus;

        status = tui.Status(root);
        tui.SetSize(status, 1);
        tui.SetColors(status, 0x808080, Colors.Default);
        tui.StatusRight(status, "Ctrl+C twice: quit");
        ShowStatus();

        tui.Event += OnEvent;
        ShowChat();
    }

    private void ShowChat()
    {
        inSettings = false;
        settingsView.Show(false);
        chat.Show(true);
    }

    private void ShowSettings()
    {
        inSettings = true;
        chat.Show(false);
        settingsView.Show(true);
    }

    private void ShowStatus()
    {
        string text = settings.Connection is IOpenAiConnection c
            ? $" {(c.Model.Length > 0 ? c.Model : "no model")} @ {c.Url}"
            : $" {settings.Connection.DisplayType}";
        tui.SetText(status, text);
    }

    private void OnEvent(UiEvent e)
    {
        // Ctrl+C with something selected copies it (the library does that); without, it stops
        // an answer, or quits when pressed twice.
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
                if (settingsView.EndpointOpen)
                    settingsView.Show(true);
                else
                    ShowChat();
            }
            return;
        }

        if (e.Type == EventType.Submit && e.Handle == chat.Prompt)
            Submit(e.Text ?? "");
        else if (e.Type == EventType.Key && e.Key == Keys.Esc)
            chat.Stop();
    }

    private void Submit(string text)
    {
        switch (Commands.Parse(text)) {
        case Command.Settings:
            ShowSettings();
            break;
        case Command.Clear:
            chat.Clear();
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
