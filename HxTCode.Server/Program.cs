using HxTCode;
using HxTCode.Native;
using HxTCode.Server;

Home.BringOld();
string path = Settings.DefaultPath;
// "--headless": no screen, only the log (as a service). Without a terminal it's the same.
if (args.Contains("--headless")) {
    ServerApp.Build(args.Where(a => a != "--headless").ToArray(), settings: Settings.Load(path)).Run();
    return;
}

// One set of settings for the screen and every session: a change in /settings goes to all of them.
Settings settings = Settings.Load(path);
Jobs jobs = ServerApp.ServerJobs();
await using WebApplication web = ServerApp.Build(args, ServerApp.RealSessions(() => settings, jobs), quiet: true, settings: settings);
await web.StartAsync();

using (Tui? tui = Tui.Create()) {
    if (tui == null) {
        await web.WaitForShutdownAsync();
        return;
    }
    using var screen = new ServerScreen(tui, web.Services.GetRequiredService<SessionRegistry>(), settings, path, jobs,
        web.Urls.FirstOrDefault() ?? ServerApp.DefaultUrl);
    tui.Run();
}
await web.StopAsync();
jobs.StopAll(TimeSpan.FromSeconds(3));
