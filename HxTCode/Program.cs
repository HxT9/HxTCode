using HxTCode;
using HxTCode.Native;
using HxTCode.Ui;

string path = Settings.DefaultPath;
Settings settings = Settings.Load(path);

using Tui? tui = Tui.Create();
if (tui == null) {
    Console.Error.WriteLine("HxTCode needs an interactive terminal.");
    return 1;
}

_ = new App(tui, settings, path);
tui.Run();
return 0;
