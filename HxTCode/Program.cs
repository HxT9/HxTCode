using HxTCode;
using HxTCode.Client;
using HxTCode.Mcp;
using HxTCode.Native;
using HxTCode.Tools;
using HxTCode.Ui;

string path = Settings.DefaultPath;
Settings settings = Settings.Load(path);

// "--mode readwrite": start in that permission mode instead of the one in the settings.
PermissionMode? mode = null;
int modeAt = Array.IndexOf(args, "--mode");
if (modeAt >= 0) {
    mode = modeAt + 1 < args.Length ? PermissionModes.Parse(args[modeAt + 1]) : null;
    if (mode == null) {
        Console.Error.WriteLine($"--mode needs one of: {PermissionModes.Help}.");
        return 1;
    }
}

using Tui? tui = Tui.Create();
if (tui == null) {
    Console.Error.WriteLine("HxTCode needs an interactive terminal.");
    return 1;
}

// The tools look into the folder HxTCode was started in, and its sessions are kept per folder.
string folder = Environment.CurrentDirectory;
bool continueLast = args.Any(a => a is "--continue" or "-c");
var sessions = new SessionStore(SessionStore.DefaultRoot, folder);
// Background commands log next to the sessions, and all stop when HxTCode closes.
string logs = Path.Combine(sessions.Folder, "jobs");
Jobs.CleanLogs(logs, DateTime.Now);
var jobs = new Jobs(logs);
AppDomain.CurrentDomain.ProcessExit += (_, _) => jobs.StopAll(TimeSpan.FromSeconds(3));
// MCP servers: the user's (next to settings.json) and the project's (.mcp.json). They stop when the app does.
string userMcp = Home.McpPath(Home.Variable, Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
using var mcp = new McpManager(McpConfig.Load(userMcp, Path.Combine(folder, ".mcp.json")));
var app = new App(tui, settings, path, new Workspace(folder), sessions, jobs, continueLast, mcp, userMcp, mode);
mcp.Start();
// Shown on the HxTCode server once it's there (other UIs can attach); closing hands it over.
HubLink? link = settings.Server.Link ? new HubLink(settings.Server.Url, app.Agent, folder) : null;
if (link != null)
    link.Changed += () => tui.Post(() => app.ShowLink(link.Linked, link.TakenOver));
tui.Run();
if (link != null)
    await link.DisposeAsync();
jobs.StopAll(TimeSpan.FromSeconds(3));
return 0;
