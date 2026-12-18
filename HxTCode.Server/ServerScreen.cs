using HxTCode.Agent;
using HxTTui;
using HxTCode.Ui;

namespace HxTCode.Server;

// The server's own screen. Home: what runs, and a list of the sessions; Enter opens one in the
// same chat as the CLI's, /quit (or Ctrl+C twice) comes back here. n starts a session, x closes one.
internal sealed class ServerScreen : IDisposable
{
    // How the screen counts among the UIs attached to the session it shows.
    private const string Attachment = "screen";

    private readonly Tui tui;
    private readonly SessionRegistry registry;
    private readonly Settings settings;
    private readonly string settingsPath;
    private readonly Jobs jobs;
    private readonly string url;
    private readonly DateTimeOffset started = DateTimeOffset.Now;
    private readonly string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    private readonly long homeView;
    private readonly long header;
    private readonly long list;
    private readonly long folderBox;
    private readonly long help;
    private readonly ITimer ticking;
    private IReadOnlyList<HostedSession> shown = [];
    private string shownText = "";
    private int selected;

    // The session on screen: its key, its panel and its chat.
    private string? openKey;
    private long openView;
    private App? open;

    private readonly DoubleTap quit = new(TimeSpan.FromSeconds(2));
    private readonly DoubleTap closing = new(TimeSpan.FromSeconds(2));

    public ServerScreen(Tui tui, SessionRegistry registry, Settings settings, string settingsPath, Jobs jobs, string url)
    {
        this.tui = tui;
        this.registry = registry;
        this.settings = settings;
        this.settingsPath = settingsPath;
        this.jobs = jobs;
        this.url = url;

        Palette palette = UiStyles.PaletteOf(settings.Style);
        tui.SetTheme(palette.ThemeColors());
        long root = tui.Root;
        homeView = tui.Panel(root);
        tui.SetSize(homeView, 0, 1);

        header = tui.TextView(homeView);
        tui.SetSize(header, 2);
        tui.SetFocusable(header, false);

        list = tui.List(homeView);
        tui.SetSize(list, 0, 1);
        tui.SetBorder(list, true);
        tui.SetTitle(list, "Sessions");

        // The folder for a new session (n), in the help line's place while it's asked.
        folderBox = tui.TextBox(homeView);
        tui.SetSize(folderBox, 1);
        tui.SetVisible(folderBox, false);

        help = tui.Status(homeView);
        tui.SetSize(help, 1);
        tui.SetColors(help, palette.Dim, Colors.Default);
        tui.SetText(help, " Enter open · n new · x close · Ctrl+C twice to stop the server");

        tui.Event += OnEvent;
        Refresh();
        tui.Focus(list);
        ticking = TimeProvider.System.CreateTimer(_ => tui.Post(Refresh), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
    }

    public void Dispose()
    {
        ticking.Dispose();
        tui.Event -= OnEvent;
        CloseOpen();
    }

    private void Refresh()
    {
        if (open != null)
            return;
        IReadOnlyList<HostedSession> sessions = registry.List();
        tui.SetText(header, ServerRows.Header(url, DateTimeOffset.Now - started, sessions));
        string text = string.Join('\n', sessions.Select(s => ServerRows.Row(s, home)));
        if (text == shownText)
            return;
        // The same session stays picked when the list changes around it.
        string? key = selected < shown.Count ? shown[selected].Key : null;
        shown = sessions;
        shownText = text;
        tui.ListClear(list);
        if (sessions.Count == 0)
            tui.ListAdd(list, "No sessions yet: n starts one, and every HxTCode CLI shows its own here");
        foreach (HostedSession session in sessions)
            tui.ListAdd(list, ServerRows.Row(session, home));
        int at = sessions.ToList().FindIndex(s => s.Key == key);
        selected = Math.Max(0, at >= 0 ? at : Math.Min(selected, sessions.Count - 1));
        tui.ListSelect(list, selected);
    }

    private void OnEvent(UiEvent e)
    {
        if (open != null)
            return;
        if (e.Type == EventType.Key && e.Key == Keys.CtrlC) {
            if (quit.Press())
                tui.Stop();
            else
                tui.Toast(shown.Count > 0 ? $"Press Ctrl+C again to stop the server ({ServerRows.Count(shown.Count, "session")} close)"
                    : "Press Ctrl+C again to stop the server", 2500);
            return;
        }
        if (e.Handle == folderBox) {
            if (e.Type == EventType.Submit)
                StartIn((e.Text ?? "").Trim());
            else if (e.Type == EventType.Key && e.Key == Keys.Esc)
                AskFolder(false);
            return;
        }
        if (e.Handle != list)
            return;
        if (e.Type == EventType.Select)
            selected = e.Index;
        else if (e.Type == EventType.Activate && e.Index >= 0 && e.Index < shown.Count)
            Open(shown[e.Index]);
        else if (e.Type == EventType.Key && e.Key is 'n' or 'N')
            AskFolder(true);
        else if (e.Type == EventType.Key && e.Key is 'x' or 'X' && selected < shown.Count)
            Close(shown[selected]);
    }

    private void AskFolder(bool asking)
    {
        tui.SetVisible(help, !asking);
        tui.SetVisible(folderBox, asking);
        if (asking) {
            tui.SetText(folderBox, ServerRows.StartFolder(settings.Server, Environment.CurrentDirectory));
            tui.Focus(folderBox);
            tui.Toast("The folder it works in (Enter starts it, Esc goes back)", 3000);
        }
        else
            tui.Focus(list);
    }

    private void StartIn(string folder)
    {
        string key;
        try {
            key = registry.Start(folder);
        }
        catch (Exception e) {
            tui.Toast(e.Message, 4000, UiStyles.PaletteOf(settings.Style).Error);
            return;
        }
        AskFolder(false);
        Refresh();
        if (registry.List().FirstOrDefault(s => s.Key == key) is { } started)
            Open(started);
    }

    private void Open(HostedSession session)
    {
        AgentSession? agent = registry.Local(session.Key);
        // A CLI's: joined through the server, like from another CLI.
        IAgentSession? joined = agent == null && session.Owner != SessionRegistry.ServerOwner ? registry.Get(session.Key) : null;
        if (agent == null && joined == null) {
            tui.Toast("It's still starting, try again in a moment", 5000);
            return;
        }
        registry.Attach(session.Key, Attachment);
        openKey = session.Key;
        tui.SetVisible(homeView, false);
        openView = tui.Panel(tui.Root);
        tui.SetSize(openView, 0, 1);
        // Leaving comes after the key that asked for it is handled.
        open = agent != null
            ? new App(tui, openView, settings, settingsPath, agent, jobs, false, null, () => tui.Post(GoHome), "go back to the list",
                _ => tui.Post(GoHome))
            : new App(tui, openView, settings, settingsPath, joined!, session.Folder, () => registry.Saved(session.Folder),
                () => tui.Post(GoHome), "go back to the list", _ => tui.Post(GoHome));
        if (agent == null)
            open.ShowJoined("a CLI runs it");
        tui.Toast("/quit or Ctrl+C twice: back to the list (the session goes on)", 3000);
    }

    private void GoHome()
    {
        if (open == null)
            return;
        CloseOpen();
        // The chat's style may have changed in /settings.
        tui.SetTheme(UiStyles.PaletteOf(settings.Style).ThemeColors());
        tui.SetVisible(homeView, true);
        shownText = "";
        Refresh();
        tui.Focus(list);
    }

    private void CloseOpen()
    {
        if (open == null)
            return;
        open.Dispose();
        open = null;
        tui.Destroy(openView);
        registry.Detach(openKey!, Attachment);
        openKey = null;
    }

    // x twice closes a session of the server's; a CLI's is the CLI's to close.
    private void Close(HostedSession session)
    {
        if (session.Owner != SessionRegistry.ServerOwner) {
            tui.Toast("A CLI runs this one: close it there", 3000);
            return;
        }
        if (!closing.Press()) {
            tui.Toast(session.Busy ? "It's working: press x again to stop and close it" : "Press x again to close it", 2500);
            return;
        }
        registry.Close(session.Key);
        Refresh();
    }
}

// The home screen's text.
internal static class ServerRows
{
    // "HxTCode server at http://... · up 1h 05m", then how many sessions there are and do what.
    public static string Header(string url, TimeSpan up, IReadOnlyList<HostedSession> sessions)
    {
        int working = sessions.Count(s => s.Busy);
        int clis = sessions.Count(s => s.Owner != SessionRegistry.ServerOwner);
        int uis = sessions.Sum(s => s.Attached);
        return $" HxTCode server at {url} · up {Uptime(up)}\n"
            + $" {Count(sessions.Count, "session")} ({working} working, {clis} run by a CLI) · {Count(uis, "UI")} attached";
    }

    // "● fix the build · server · 2 UIs · ~\Projects\app" (● while it works); the folder last, as
    // it's the one that may not fit.
    public static string Row(HostedSession session, string home)
    {
        string title = session.Title.Length > 0 ? Shorten(session.Title.ReplaceLineEndings(" "), 50) : "(no message yet)";
        string owner = session.Owner == SessionRegistry.ServerOwner ? "server" : "CLI";
        return $"{(session.Busy ? "●" : "○")} {title} · {owner} · {Count(session.Attached, "UI")} · {FolderLabel.For(session.Folder, home)}";
    }

    public static string Uptime(TimeSpan up) =>
        up.TotalDays >= 1 ? $"{(int)up.TotalDays}d {up.Hours}h" : up.TotalHours >= 1 ? $"{(int)up.TotalHours}h {up.Minutes:00}m" : $"{up.Minutes}m {up.Seconds:00}s";

    // The folder a new session is offered: the one in the settings, else `current`.
    public static string StartFolder(ServerOptions options, string current) => options.Folder.Trim() is { Length: > 0 } folder ? folder : current;

    public static string Count(int n, string thing) => $"{n} {thing}{(n == 1 ? "" : "s")}";

    private static string Shorten(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";
}
