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
        tui.StatusRight(status, "Ctrl+C: quit");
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
        if (e.Type == EventType.Key && e.Key == Keys.CtrlC) {
            tui.Stop();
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
