using System.Text.Json.Nodes;
using HxTCode.Connections;
using HxTCode.Tools;

namespace HxTCode.Mcp;

public enum McpStatus { Connecting, Connected, Failed }

// One configured server and how it's doing. Error says why it failed.
public sealed class McpServer(McpServerConfig config)
{
    public McpServerConfig Config { get; } = config;
    public string Name => Config.Name;
    public McpStatus Status { get; internal set; } = McpStatus.Connecting;
    public string? Error { get; internal set; }
    public IReadOnlyList<McpTool> Tools { get; internal set; } = [];
    internal McpClient? Client { get; set; }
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
// They all stop with Dispose.
public sealed class McpManager : IDisposable
{
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(30);

    private readonly Func<McpServerConfig, IMcpTransport> connect;
    private readonly CancellationTokenSource stopping = new();
    private readonly List<Task> starting = [];

    public IReadOnlyList<McpServer> Servers { get; }

    // A server's status or tools changed (on a background thread).
    public event Action<McpServer>? Changed;

    public McpManager(IReadOnlyList<McpServerConfig> configs, Func<McpServerConfig, IMcpTransport>? connect = null)
    {
        this.connect = connect ?? Connect;
        Servers = configs.Select(c => new McpServer(c)).ToList();
    }

    public static IMcpTransport Connect(McpServerConfig config) => config.Kind == McpKind.Http
        ? new HttpTransport(config.Url, config.Headers)
        : StdioTransport.Start(config);

    public void Start()
    {
        foreach (McpServer server in Servers)
            starting.Add(Task.Run(() => StartAsync(server)));
    }

    // Done when every server is connected or has failed (for tests).
    public Task Started => Task.WhenAll(starting);

    private async Task StartAsync(McpServer server)
    {
        if (server.Config.Problem is { } problem) {
            Fail(server, problem);
            return;
        }
        McpClient? client = null;
        try {
            client = new McpClient(connect(server.Config));
            client.Closed += why => Fail(server, why);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
            timeout.CancelAfter(ConnectTimeout);
            try {
                await client.InitializeAsync(timeout.Token);
                IReadOnlyList<McpToolInfo> tools = await client.ListToolsAsync(timeout.Token);
                server.Tools = tools.Select(t => new McpTool(server, t)).ToList();
            }
            catch (OperationCanceledException) when (!stopping.IsCancellationRequested) {
                throw new McpException($"No answer in {ConnectTimeout.TotalSeconds:0} seconds.");
            }
            lock (server) {
                if (server.Status == McpStatus.Failed || stopping.IsCancellationRequested)
                    throw new McpException(server.Error ?? "Stopped.");
                server.Client = client;
                server.Status = McpStatus.Connected;
            }
            Changed?.Invoke(server);
        }
        catch (Exception e) when (e is McpException or ToolException or IOException or InvalidOperationException
            or HttpRequestException or OperationCanceledException or ObjectDisposedException) {
            Fail(server, e.Message);
            if (client != null)
                await client.DisposeAsync();
        }
    }

    private void Fail(McpServer server, string why)
    {
        lock (server) {
            if (server.Status == McpStatus.Failed)
                return;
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
