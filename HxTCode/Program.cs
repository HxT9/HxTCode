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
_ = new App(tui, settings, path, new Workspace(folder), new SessionStore(SessionStore.DefaultRoot, folder), continueLast);
tui.Run();
return 0;
