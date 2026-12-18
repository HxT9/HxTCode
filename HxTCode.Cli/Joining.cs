using HxTCode;
using HxTCode.Agent;
using HxTCode.Client;
using HxTTui;
using HxTCode.Ui;

// /sessions: the sessions on the HxTCode server, and one joined over this CLI's own screen (`home`)
// until it's left (/quit, Ctrl+C twice). A session joined shows like this CLI's own; what needs it
// in this process (jobs, MCP, memory, the modes) says to use it where it runs.
internal sealed class Joining(Tui tui, Settings settings, string settingsPath, long home) : IAsyncDisposable
{
    private RemoteHost? host;
    private App? joined;
    private long joinedView;

    // This CLI's own session's key on the server (it isn't joined: it's right here).
    public string? Own { get; set; }
    // This CLI's own screen, to give the focus back to.
    public App? Home { get; set; }

    // From `from` (the screen on now): asks the server for its sessions, then lists them there.
    public void Open(App from)
    {
        from.Toast($"Asking {settings.Server.Url} for its sessions…", 1500);
        _ = Task.Run(async () => {
            IReadOnlyList<HostedSession> list;
            try {
                host ??= await RemoteHost.ConnectAsync(settings.Server.Url);
                list = await host.ListAsync();
            }
            catch (Exception e) {
                host = null;
                tui.Post(() => from.Toast($"No HxTCode server at {settings.Server.Url}: {e.Message}", 5000));
                return;
            }
            tui.Post(() => Show(from, list));
        });
    }

    private void Show(App from, IReadOnlyList<HostedSession> all)
    {
        List<HostedSession> others = [.. all.Where(s => s.Key != Own)];
        List<string> rows = [.. others.Select(s => $"{(s.Busy ? "●" : "○")} {Row(s)}")];
        if (joined != null)
            rows.Add("« Back to this CLI's own session");
        if (rows.Count == 0) {
            from.Toast("No other sessions on the server", 3000);
            return;
        }
        from.Choose("Sessions on the server (● working)", rows, index => {
            if (index < others.Count)
                Join(others[index]);
            else
                Leave();
        });
    }

    private static string Row(HostedSession s) =>
        $"{(s.Title.Length > 0 ? Shorten(s.Title.ReplaceLineEndings(" "), 50) : "(no message yet)")} · {Path.GetFileName(s.Folder)}" +
        $" · {(s.Owner == "server" ? "the server's" : "a CLI's")}";

    private static string Shorten(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";

    private void Join(HostedSession session)
    {
        RemoteHost server = host!;
        _ = Task.Run(async () => {
            IAgentSession attached;
            try {
                attached = await server.AttachAsync(session.Key);
            }
            catch (Exception e) {
                tui.Post(() => tui.Toast($"Couldn't join it: {e.Message}", 5000));
                return;
            }
            tui.Post(() => {
                Close();
                tui.SetVisible(home, false);
                joinedView = tui.Panel(tui.Root);
                tui.SetSize(joinedView, 0, 1);
                joined = new App(tui, joinedView, settings, settingsPath, attached, session.Folder,
                    () => server.SavedAsync(session.Folder).GetAwaiter().GetResult(), () => tui.Post(Leave),
                    "go back to this CLI's own session", Open);
                joined.ShowJoined(session.Owner == "server" ? "it runs on the server" : "a CLI runs it");
                joined.Focus();
                tui.Toast("Joined. /quit or Ctrl+C twice: back to this CLI's own session (it goes on)", 4000);
            });
        });
    }

    private void Leave()
    {
        if (joined == null)
            return;
        Close();
        tui.SetVisible(home, true);
        tui.SetTheme(UiStyles.PaletteOf(settings.Style).ThemeColors());
        Home?.Focus();
    }

    private void Close()
    {
        if (joined == null)
            return;
        joined.Dispose();
        joined = null;
        tui.Destroy(joinedView);
    }

    public async ValueTask DisposeAsync()
    {
        Close();
        if (host != null)
            await host.DisposeAsync();
    }
}
