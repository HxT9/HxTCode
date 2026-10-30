using HxTCode;
using HxTCode.Native;
using HxTCode.Tools;
using HxTCode.Ui;

string path = Settings.DefaultPath;
Settings settings = Settings.Load(path);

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
_ = new App(tui, settings, path, new Workspace(folder), sessions, jobs, continueLast);
tui.Run();
jobs.StopAll(TimeSpan.FromSeconds(3));
return 0;
