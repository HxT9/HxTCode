using System.Text.Json.Nodes;
using HxTCode.Connections;
using HxTCode.Tools;

namespace HxTCode.Mcp;

public enum McpStatus { Connecting, Connected, Failed, Disabled }

// One configured server and how it's doing. Error says why it failed.
public sealed class McpServer(McpServerConfig config)
{
    public McpServerConfig Config { get; } = config;
    public string Name => Config.Name;
    public McpStatus Status { get; internal set; } = McpStatus.Connecting;
    public string? Error { get; internal set; }
    public IReadOnlyList<McpTool> Tools { get; internal set; } = [];
    // The user asked for this connection (/mcp's Reconnect or Enable), so its outcome is told.
    internal bool Asked { get; set; }
    internal McpClient? Client { get; set; }
    // Counts the connections tried: what an older one does (closing, failing) no longer counts.
    internal int Attempt { get; set; }
}

// A server's tool, for the model as "mcp__server__tool". The toolbox asks the user before each call.
public sealed class McpTool(McpServer server, McpToolInfo info) : ITool
{
    public McpServer Server { get; } = server;
    public McpToolInfo Info { get; } = info;

    public ToolSpec Spec { get; } = new(McpProtocol.ToolName(server.Name, info.Name),
        info.Description.Length > 0 ? info.Description : $"{info.Name}, from the MCP server {server.Name}.", info.InputSchema);

    public string Title(JsonObject arguments) => $"{Server.Name} · {Info.Name}";

    public ToolResult Run(JsonObject arguments, CancellationToken cancel) =>
        throw new ToolException($"{Spec.Name} needs the user's OK.");

    public async Task<ToolResult> CallAsync(JsonObject arguments, CancellationToken cancel)
    {
        if (Server.Client is not { } client || Server.Status != McpStatus.Connected)
            throw new ToolException($"The MCP server {Server.Name} is not connected" + (Server.Error is { } e ? ": " + e : "."));
        return await client.CallToolAsync(Info.Name, arguments, cancel);
    }
}

// Every configured server: each connects in the background, and one that fails only shows as failed.
// A server can be disabled ("disabled": true in its file, so it stays off), reconnected, and the config
// reloaded. They all stop with Dispose.
public sealed class McpManager : IDisposable
{
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(30);

    private readonly Func<McpServerConfig, IMcpTransport> connect;
    private readonly CancellationTokenSource stopping = new();
    private readonly List<Task> starting = [];
    // By name. The file says for a server that has one; the others stay off until HxTCode closes.
    private readonly HashSet<string> disabled = [];

    private volatile IReadOnlyList<McpServer> servers;
    public IReadOnlyList<McpServer> Servers => servers;

    // A server's status or tools changed (on a background thread).
    public event Action<McpServer>? Changed;

    public McpManager(IReadOnlyList<McpServerConfig> configs, Func<McpServerConfig, IMcpTransport>? connect = null)
    {
        this.connect = connect ?? Connect;
        servers = configs.Select(c => new McpServer(c)).ToList();
        TakeDisabled(configs);
    }

    // What the files say is off (or on again).
    private void TakeDisabled(IReadOnlyList<McpServerConfig> configs)
    {
        lock (disabled)
            foreach (McpServerConfig config in configs.Where(c => c.Source != null || c.Disabled))
                if (config.Disabled)
                    disabled.Add(config.Name);
                else
                    disabled.Remove(config.Name);
    }

    public static IMcpTransport Connect(McpServerConfig config) => config.Kind == McpKind.Http
        ? new HttpTransport(config.Url, config.Headers)
        : StdioTransport.Start(config);

    public void Start()
    {
        foreach (McpServer server in Servers)
            Connect(server);
    }

    // Done when every server is connected or has failed (for tests).
    public Task Started
    {
        get {
            lock (starting)
                return Task.WhenAll(starting.ToArray());
        }
    }

    // Stops it and drops its tools, until it's enabled again; its file says so. Null, or why the file
    // couldn't say so (then it's off until HxTCode closes).
    public string? Disable(McpServer server)
    {
        lock (disabled)
            disabled.Add(server.Name);
        Stop(server, McpStatus.Disabled);
        Changed?.Invoke(server);
        return Remember(server, true);
    }

    public string? Enable(McpServer server)
    {
        lock (disabled)
            disabled.Remove(server.Name);
        Reconnect(server);
        return Remember(server, false);
    }

    private static string? Remember(McpServer server, bool off)
    {
        if (server.Config.Source is not { } path)
            return null;
        try {
            McpConfig.SetDisabled(path, server.Name, off);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) {
            return e.Message;
        }
    }

    // Drops the connection and makes a new one.
    public void Reconnect(McpServer server)
    {
        server.Asked = true;
        Stop(server, McpStatus.Connecting);
        Connect(server);
    }

    // The servers of `configs` instead: every one stops, the new ones start (the disabled stay off).
    public void Reload(IReadOnlyList<McpServerConfig> configs)
    {
        foreach (McpServer old in Servers)
            Stop(old, McpStatus.Disabled);
        servers = configs.Select(c => new McpServer(c)).ToList();
        TakeDisabled(configs);
        Start();
    }

    private void Connect(McpServer server)
    {
        bool off;
        lock (disabled)
            off = disabled.Contains(server.Name);
        if (off) {
            lock (server)
                server.Status = McpStatus.Disabled;
            return;
        }
        int attempt;
        lock (server) {
            attempt = ++server.Attempt;
            server.Status = McpStatus.Connecting;
            server.Error = null;
        }
        Changed?.Invoke(server);
        lock (starting)
            starting.Add(Task.Run(() => StartAsync(server, attempt)));
    }

    // Ends its connection (or the one being made) and leaves it `status`.
    private static void Stop(McpServer server, McpStatus status)
    {
        McpClient? client;
        lock (server) {
            ++server.Attempt;
            client = server.Client;
            server.Client = null;
            server.Tools = [];
            server.Status = status;
            server.Error = null;
        }
        if (client != null)
            _ = client.DisposeAsync().AsTask();
    }

    private async Task StartAsync(McpServer server, int attempt)
    {
        if (server.Config.Problem is { } problem) {
            Fail(server, problem, attempt);
            return;
        }
        McpClient? client = null;
        try {
            client = new McpClient(connect(server.Config));
            client.Closed += why => Fail(server, why, attempt);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
            timeout.CancelAfter(ConnectTimeout);
            try {
                await client.InitializeAsync(timeout.Token);
                IReadOnlyList<McpToolInfo> tools = await client.ListToolsAsync(timeout.Token);
                lock (server)
                    if (server.Attempt == attempt)
                        server.Tools = tools.Select(t => new McpTool(server, t)).ToList();
            }
            catch (OperationCanceledException) when (!stopping.IsCancellationRequested) {
                throw new McpException($"No answer in {ConnectTimeout.TotalSeconds:0} seconds.");
            }
            lock (server) {
                if (server.Attempt != attempt || server.Status == McpStatus.Failed || stopping.IsCancellationRequested)
                    throw new McpException(server.Error ?? "Stopped.");
                server.Client = client;
                server.Status = McpStatus.Connected;
            }
            Changed?.Invoke(server);
        }
        catch (Exception e) when (e is McpException or ToolException or IOException or InvalidOperationException
            or HttpRequestException or OperationCanceledException or ObjectDisposedException) {
            Fail(server, e.Message, attempt);
            if (client != null)
                await client.DisposeAsync();
        }
    }

    // Only for the connection still in use (attempt): an older one closing changes nothing.
    private void Fail(McpServer server, string why, int attempt)
    {
        lock (server) {
            if (server.Attempt != attempt || server.Status is McpStatus.Failed or McpStatus.Disabled)
                return;
            server.Client = null;
            server.Tools = [];
            server.Status = McpStatus.Failed;
            server.Error = why.Trim();
        }
        Changed?.Invoke(server);
    }

    // Stops every server, a few seconds at most.
    public void Dispose()
    {
        stopping.Cancel();
        var stops = Servers.Select(s => s.Client).OfType<McpClient>().Select(c => c.DisposeAsync().AsTask());
        try {
            Task.WaitAll(stops.Append(Task.WhenAny(Started, Task.Delay(1000))).ToArray(), TimeSpan.FromSeconds(5));
        }
        catch (AggregateException) { }
    }
}
