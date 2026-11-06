using HxTCode.Agent;
using HxTCode.Mcp;
using HxTCode.Tools;

namespace HxTCode.Server;

public static class ServerApp
{
    // Where UIs find it when nothing else is said (--urls changes it).
    public const string DefaultUrl = ServerOptions.DefaultUrl;

    // The server: the hub at /hub. `make` builds its sessions (the real thing when null); `grace` is
    // how long a CLI that dropped has to come back before its sessions are taken over.
    public static WebApplication Build(string[] args, SessionRegistry.Factory? make = null, TimeSpan? idleTimeout = null, TimeSpan? grace = null)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
        if (builder.Configuration["urls"] == null)
            builder.WebHost.UseUrls(DefaultUrl);
        builder.Services.AddSingleton(_ => new SessionRegistry(make ?? RealSessions(), idleTimeout ?? TimeSpan.FromMinutes(30), grace: grace));
        builder.Services.AddSingleton<Attachments>();
        builder.Services.AddSignalR(hub => hub.MaximumReceiveMessageSize = 4 * 1024 * 1024);
        WebApplication app = builder.Build();
        app.MapHub<AgentHub>("/hub");
        app.MapGet("/", () => "HxTCode server");
        app.MapGet("/sessions", (SessionRegistry sessions) => sessions.List());
        return app;
    }

    // Sessions like the CLI's: the user's settings, sessions, MCP servers; one set of background
    // jobs for the whole server.
    private static SessionRegistry.Factory RealSessions()
    {
        string logs = Path.Combine(SessionStore.DefaultRoot, "server-jobs");
        Jobs.CleanLogs(logs, DateTime.Now);
        var jobs = new Jobs(logs);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => jobs.StopAll(TimeSpan.FromSeconds(3));
        string userMcp = Home.McpPath(Home.Variable, Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
        return folder => {
            Settings settings = Settings.Load(Settings.DefaultPath);
            var mcp = new McpManager(McpConfig.Load(userMcp, Path.Combine(folder, ".mcp.json")));
            var session = new AgentSession(new Workspace(folder), new SessionStore(SessionStore.DefaultRoot, folder), jobs, mcp, userMcp,
                () => SearchProviders.From(settings.Web), () => settings.Connection);
            session.Permissions.Mode = settings.Permissions.Mode;
            session.Permissions.Judge = new ModelJudge(() => settings.Permissions.JudgeConnection(settings.Connection), session.Recent);
            session.AutoCompact = settings.Compact;
            mcp.Start();
            return (session, mcp);
        };
    }
}
