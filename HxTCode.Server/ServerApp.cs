using HxTCode.Agent;
using HxTCode.Mcp;
using HxTCode.Tools;

namespace HxTCode.Server;

public static class ServerApp
{
    // Where UIs find it when nothing else is said (--urls changes it).
    public const string DefaultUrl = ServerOptions.DefaultUrl;

    // The server: the hub at /hub. `make` builds its sessions (the real thing when null); `grace` is
    // how long a CLI that dropped has to come back before its sessions are taken over. `quiet` writes
    // no log to the console (the server's own screen is there). With `settings` that have a Telegram
    // token, the Telegram bot runs too.
    public static WebApplication Build(string[] args, SessionRegistry.Factory? make = null, TimeSpan? idleTimeout = null, TimeSpan? grace = null,
        bool quiet = false, Settings? settings = null)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
        if (builder.Configuration["urls"] == null)
            builder.WebHost.UseUrls(DefaultUrl);
        if (quiet)
            builder.Logging.ClearProviders();
        builder.Services.AddSingleton(_ => new SessionRegistry(make ?? RealSessions(settings is { } shared ? () => shared : () => Settings.Load(Settings.DefaultPath), ServerJobs()),
            idleTimeout ?? TimeSpan.FromMinutes(30), grace: grace));
        builder.Services.AddSingleton<Attachments>();
        if (settings is { Telegram.Token.Length: > 0 }) {
            builder.Services.AddSingleton(settings);
            builder.Services.AddHostedService<TelegramService>();
        }
        builder.Services.AddSignalR(hub => hub.MaximumReceiveMessageSize = 4 * 1024 * 1024);
        WebApplication app = builder.Build();
        app.MapHub<AgentHub>("/hub");
        app.MapGet("/", () => "HxTCode server");
        app.MapGet("/sessions", (SessionRegistry sessions) => sessions.List());
        return app;
    }

    // One set of background jobs for the whole server.
    public static Jobs ServerJobs()
    {
        string logs = Path.Combine(SessionStore.DefaultRoot, "server-jobs");
        Jobs.CleanLogs(logs, DateTime.Now);
        var jobs = new Jobs(logs);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => jobs.StopAll(TimeSpan.FromSeconds(3));
        return jobs;
    }

    // Sessions like the CLI's: the user's settings (`settingsFor` gives them to each new session),
    // sessions, MCP servers, and the server's `jobs`.
    public static SessionRegistry.Factory RealSessions(Func<Settings> settingsFor, Jobs jobs)
    {
        string userMcp = Home.McpPath(Home.Variable, Home.UserProfile);
        return folder => {
            Settings settings = settingsFor();
            var mcp = new McpManager(McpConfig.Load(userMcp, Path.Combine(folder, ".mcp.json")));
            var session = new AgentSession(new Workspace(folder), new SessionStore(SessionStore.DefaultRoot, folder), jobs, mcp, userMcp,
                () => SearchProviders.From(settings.Web), () => settings.Connection);
            session.Permissions.Mode = settings.Permissions.Mode;
            session.Permissions.Judge = new ModelJudge(() => settings.Permissions.JudgeConnection(settings.Connection), session.Recent);
            session.Permissions.Settings = () => settings.Permissions;
            session.AutoCompact = settings.Compact;
            session.ToolSteps = settings.ToolSteps;
            mcp.Start();
            return (session, mcp);
        };
    }
}
