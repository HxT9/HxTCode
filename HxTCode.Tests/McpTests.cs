using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using HxTCode.Connections;
using HxTCode.Mcp;
using HxTCode.Tools;

namespace HxTCode.Tests;

// An MCP server in the test process, talking JSON lines over pipes like a stdio server does.
// Tools: add (sums a and b), fail (isError), picture (an image), slow (never answers), and
// "page two" on a second tools/list page. It pings the client once, during initialize.
internal sealed class FakeMcpServer : IAsyncDisposable
{
    private readonly AnonymousPipeServerStream toClient = new(PipeDirection.Out);
    private readonly AnonymousPipeServerStream fromClient = new(PipeDirection.In);
    private readonly StreamWriter writer;
    private readonly Task loop;

    public List<JsonObject> Received { get; } = [];
    public IMcpTransport Transport { get; }

    public FakeMcpServer()
    {
        Transport = new StreamTransport(new AnonymousPipeClientStream(PipeDirection.In, toClient.ClientSafePipeHandle),
            new AnonymousPipeClientStream(PipeDirection.Out, fromClient.ClientSafePipeHandle));
        writer = new StreamWriter(toClient, new UTF8Encoding(false)) { NewLine = "\n", AutoFlush = true };
        loop = Task.Run(Serve);
    }

    // The server goes away: the client's reading ends.
    public void Crash() => toClient.Dispose();

    private async Task Serve()
    {
        using var reader = new StreamReader(fromClient);
        try {
            while (await reader.ReadLineAsync() is { } line) {
                var message = (JsonObject)JsonNode.Parse(line)!;
                lock (Received)
                    Received.Add(message);
                if (message["method"]?.GetValue<string>() is { } method && message["id"] is { } id)
                    await Answer(method, id, message["params"] as JsonObject);
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { }
        // Its input closed: it stops, like a stdio server does.
        toClient.Dispose();
    }

    private async Task Answer(string method, JsonNode id, JsonObject? parameters)
    {
        JsonObject? result = null;
        switch (method) {
        case "initialize":
            await Send(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = "ping-1", ["method"] = "ping" });
            result = new JsonObject { ["protocolVersion"] = McpProtocol.Version, ["capabilities"] = new JsonObject(),
                ["serverInfo"] = new JsonObject { ["name"] = "fake", ["version"] = "1" } };
            break;
        case "tools/list" when parameters == null || parameters["cursor"] == null:
            result = new JsonObject {
                ["tools"] = new JsonArray(
                    Tool("add", "Adds two numbers."), Tool("fail", "Always fails."), Tool("picture", "Draws."), Tool("slow", "Never ends.")),
                ["nextCursor"] = "2",
            };
            break;
        case "tools/list":
            result = new JsonObject { ["tools"] = new JsonArray(Tool("page two", "")) };
            break;
        case "tools/call":
            JsonObject args = parameters?["arguments"] as JsonObject ?? [];
            switch (parameters?["name"]?.GetValue<string>()) {
            case "add":
                result = Content(new JsonObject { ["type"] = "text", ["text"] = $"{(int)args["a"]! + (int)args["b"]!}" });
                break;
            case "fail":
                result = Content(new JsonObject { ["type"] = "text", ["text"] = "It broke." });
                result["isError"] = true;
                break;
            case "picture":
                result = Content(new JsonObject { ["type"] = "text", ["text"] = "Here:" },
                    new JsonObject { ["type"] = "image", ["mimeType"] = "image/png", ["data"] = new string('A', 4096) });
                break;
            case "slow":
                return;
            }
            break;
        }
        await Send(result != null ? new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(), ["result"] = result }
            : new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(),
                ["error"] = new JsonObject { ["code"] = -32601, ["message"] = "No such method" } });
    }

    private static JsonObject Tool(string name, string description) => new() {
        ["name"] = name, ["description"] = description,
        ["inputSchema"] = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject { ["a"] = new JsonObject { ["type"] = "number" } } },
    };

    private static JsonObject Content(params JsonObject[] pieces) => new() { ["content"] = new JsonArray(pieces) };

    private async Task Send(JsonObject message)
    {
        try {
            await writer.WriteLineAsync(message.ToJsonString());
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { }
    }

    public List<JsonObject> Messages(string method)
    {
        lock (Received)
            return Received.Where(m => m["method"]?.GetValue<string>() == method).ToList();
    }

    public async ValueTask DisposeAsync()
    {
        await Transport.DisposeAsync();
        toClient.Dispose();
        await Task.WhenAny(loop, Task.Delay(2000));
        fromClient.Dispose();
    }
}

public class McpConfigTests
{
    private static string? NoVariables(string name) => null;

    [Fact]
    public void StdioAndHttpServersAreRead()
    {
        var servers = McpConfig.Parse("""
            {"mcpServers": {
              "files": {"command": "npx", "args": ["-y", "server"], "env": {"KEY": "1"}},
              "web": {"type": "http", "url": "http://localhost:9/mcp", "headers": {"Authorization": "Bearer x"}},
              "implied": {"url": "http://localhost:9/other"}
            }}
            """, "mcp.json", NoVariables);

        Assert.Equal(["files", "web", "implied"], servers.Select(s => s.Name));
        Assert.Equal(McpKind.Stdio, servers[0].Kind);
        Assert.Equal("npx", servers[0].Command);
        Assert.Equal(["-y", "server"], servers[0].Args);
        Assert.Equal("1", servers[0].Env["KEY"]);
        Assert.Equal(McpKind.Http, servers[1].Kind);
        Assert.Equal("Bearer x", servers[1].Headers["Authorization"]);
        Assert.Equal(McpKind.Http, servers[2].Kind);
        Assert.All(servers, s => Assert.Null(s.Problem));
    }

    [Fact]
    public void BadEntriesBecomeFailedServers()
    {
        var servers = McpConfig.Parse("""
            {"mcpServers": {"old": {"type": "sse", "url": "http://x"}, "empty": {}, "odd": 3, "nourl": {"type": "http"}}}
            """, "mcp.json", NoVariables);

        Assert.All(servers, s => Assert.NotNull(s.Problem));
        Assert.Contains("SSE", servers[0].Problem);
    }

    [Fact]
    public void BrokenJsonIsOneFailedServerNamedAfterTheFile()
    {
        var servers = McpConfig.Parse("{ not json", ".mcp.json", NoVariables);

        Assert.Equal(".mcp.json", Assert.Single(servers).Name);
        Assert.Contains("not valid JSON", servers[0].Problem);
    }

    [Fact]
    public void NoServersInAFileWithoutTheKey() =>
        Assert.Empty(McpConfig.Parse("{\"other\": 1}", "mcp.json", NoVariables));

    [Fact]
    public void VariablesAreFilledIn()
    {
        Func<string, string?> variables = name => name == "TOKEN" ? "abc" : null;

        Assert.Equal("Bearer abc", McpConfig.Expand("Bearer ${TOKEN}", variables));
        Assert.Equal("x-def", McpConfig.Expand("x-${MISSING:-def}", variables));
        Assert.Equal("x-", McpConfig.Expand("x-${MISSING}", variables));
        Assert.Equal("abc", McpConfig.Expand("${TOKEN:-def}", variables));
    }

    [Fact]
    public void TheProjectWinsOnTheSameName()
    {
        McpServerConfig[] user = [new("shared", McpKind.Stdio, "user-cmd"), new("mine", McpKind.Stdio, "a")];
        McpServerConfig[] project = [new("shared", McpKind.Stdio, "project-cmd"), new("theirs", McpKind.Stdio, "b")];

        var merged = McpConfig.Merge(user, project);

        Assert.Equal(["mine", "shared", "theirs"], merged.Select(s => s.Name));
        Assert.Equal("project-cmd", merged.Single(s => s.Name == "shared").Command);
    }

    [Fact]
    public void LoadReadsBothFilesAndSkipsMissingOnes()
    {
        string folder = Directory.CreateTempSubdirectory().FullName;
        try {
            string user = Path.Combine(folder, "mcp.json");
            File.WriteAllText(user, """{"mcpServers": {"a": {"command": "x"}}}""");

            var servers = McpConfig.Load(user, Path.Combine(folder, "missing", ".mcp.json"));

            Assert.Equal("a", Assert.Single(servers).Name);
        }
        finally {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void TheUserFileIsNextToTheSettings()
    {
        Assert.Equal(Path.Combine("user", ".HxTCode", "mcp.json"), Home.McpPath(null, "user"));
        Assert.Equal(Path.Combine("t", "mcp.json"), Home.McpPath("t", "user"));
    }
}

public class McpProtocolTests
{
    [Fact]
    public void ToolNamesAreSafeForTheModel()
    {
        Assert.Equal("mcp__files__read_file", McpProtocol.ToolName("files", "read_file"));
        Assert.Equal("mcp__my_server__get_page-2", McpProtocol.ToolName("my server", "get.page-2"));
    }

    [Fact]
    public void ToolsAndTheNextPageAreRead()
    {
        var (tools, next) = McpProtocol.Tools(JsonNode.Parse("""
            {"tools": [{"name": "a", "description": "A.", "inputSchema": {"type": "object", "required": ["x"]}},
                       {"name": "b"}, {"description": "no name"}], "nextCursor": "p2"}
            """));

        Assert.Equal(["a", "b"], tools.Select(t => t.Name));
        Assert.Equal("A.", tools[0].Description);
        Assert.Equal("x", tools[0].InputSchema["required"]![0]!.GetValue<string>());
        // A tool without a schema takes an empty object.
        Assert.Equal("object", tools[1].InputSchema["type"]!.GetValue<string>());
        Assert.Equal("p2", next);
        Assert.Null(McpProtocol.Tools(JsonNode.Parse("""{"tools": []}""")).Next);
    }

    [Fact]
    public void TextContentIsJoined()
    {
        ToolResult result = McpProtocol.Result(JsonNode.Parse("""
            {"content": [{"type": "text", "text": "one"}, {"type": "text", "text": "two"}]}
            """));

        Assert.True(result.Ok);
        Assert.Equal("one\ntwo", result.Text);
        Assert.Equal("2 lines", result.Summary);
    }

    [Fact]
    public void OtherContentIsSummarized()
    {
        ToolResult result = McpProtocol.Result(JsonNode.Parse("""
            {"content": [{"type": "image", "mimeType": "image/png", "data": "AAAA"},
                         {"type": "resource", "resource": {"uri": "file:///a.txt", "text": "inside"}},
                         {"type": "resource", "resource": {"uri": "file:///b.bin", "blob": "AA"}},
                         {"type": "resource_link", "name": "c", "uri": "file:///c"},
                         {"type": "video"}]}
            """));

        string[] lines = result.Text.Split('\n');
        Assert.Equal("[image image/png, 3 bytes: not shown]", lines[0]);
        Assert.Equal("inside", lines[1]);
        Assert.Equal("[resource file:///b.bin: not shown]", lines[2]);
        Assert.Equal("[link c file:///c]", lines[3]);
        Assert.Equal("[video content: not shown]", lines[4]);
    }

    [Fact]
    public void IsErrorMakesAFailedTool()
    {
        ToolResult result = McpProtocol.Result(JsonNode.Parse("""
            {"content": [{"type": "text", "text": "No such file\nmore"}], "isError": true}
            """));

        Assert.False(result.Ok);
        Assert.Equal("Error: No such file\nmore", result.Text);
        Assert.Equal("No such file", result.Summary);
    }

    [Fact]
    public void StructuredContentOrNothing()
    {
        Assert.Equal("{\"n\":1}", McpProtocol.Result(JsonNode.Parse("""{"content": [], "structuredContent": {"n": 1}}""")).Text);
        Assert.Equal("(no output)", McpProtocol.Result(JsonNode.Parse("{}")).Text);
    }

    [Fact]
    public void ResponseIdsAreNumbersOrNumbersInText()
    {
        Assert.Equal(3, McpProtocol.ResponseId((JsonObject)JsonNode.Parse("""{"id": 3, "result": {}}""")!));
        Assert.Equal(4, McpProtocol.ResponseId((JsonObject)JsonNode.Parse("""{"id": "4", "error": {}}""")!));
        // A request from the server is not a response.
        Assert.Null(McpProtocol.ResponseId((JsonObject)JsonNode.Parse("""{"id": 5, "method": "ping"}""")!));
    }

    [Fact]
    public void ErrorsSayTheirMessageAndCode() =>
        Assert.Equal("Bad params (-32602)", McpProtocol.ErrorText(JsonNode.Parse("""{"code": -32602, "message": "Bad params"}""")));

    [Fact]
    public async Task SseEventsJoinTheirDataLines()
    {
        var reader = new StringReader("event: message\ndata: {\"a\":\ndata: 1}\n\n: comment\n\ndata:{\"b\":2}\n\ndata: last");
        var events = new List<string>();
        await foreach (string data in Sse.Events(reader))
            events.Add(data);

        Assert.Equal(["{\"a\":\n1}", "{\"b\":2}", "last"], events);
    }

    [Fact]
    public void LinesThatAreNotJsonAreSkipped()
    {
        Assert.Null(StreamTransport.Parse("Server starting..."));
        Assert.Null(StreamTransport.Parse("{broken"));
        Assert.NotNull(StreamTransport.Parse("""{"jsonrpc": "2.0", "id": 1, "result": {}}"""));
    }

    [Fact]
    public void CommandsAreFoundOnThePathWithTheirEnding()
    {
        string folder = Directory.CreateTempSubdirectory().FullName;
        try {
            File.WriteAllText(Path.Combine(folder, "tool.cmd"), "");

            Assert.Equal(Path.Combine(folder, "tool.cmd"), CommandLine.Find("tool", "nowhere" + Path.PathSeparator + folder, ".EXE;.CMD"),
                ignoreCase: true);
            Assert.Null(CommandLine.Find("missing", folder, ".EXE;.CMD"));
        }
        finally {
            Directory.Delete(folder, true);
        }
    }
}

public class McpClientTests
{
    private static McpServerConfig Config(string name = "fake") => new(name, McpKind.Stdio, "fake");

    // A manager with the fake server connected (or failed).
    private static async Task<McpManager> Started(FakeMcpServer server)
    {
        var manager = new McpManager([Config()], _ => server.Transport);
        manager.Start();
        await manager.Started.WaitAsync(TimeSpan.FromSeconds(10));
        return manager;
    }

    private static ToolCall Call(string tool, string arguments = "{}") => new("c1", McpProtocol.ToolName("fake", tool), arguments);

    [Fact]
    public async Task ConnectingInitializesAndListsEveryPage()
    {
        await using var server = new FakeMcpServer();
        using McpManager manager = await Started(server);

        McpServer connected = Assert.Single(manager.Servers);
        Assert.Equal(McpStatus.Connected, connected.Status);
        Assert.Equal(["add", "fail", "picture", "slow", "page two"], connected.Tools.Select(t => t.Info.Name));
        Assert.Equal("mcp__fake__page_two", connected.Tools[4].Spec.Name);
        Assert.Single(server.Messages("notifications/initialized"));
        Assert.Equal(McpProtocol.Version, server.Messages("initialize")[0]["params"]!["protocolVersion"]!.GetValue<string>());
        // The server's ping got its answer.
        Assert.Contains(server.Received, m => m["id"]?.ToString() == "ping-1" && m["result"] != null);
    }

    [Fact]
    public async Task AToolRunsThroughTheToolBoxOnceTheUserSaysYes()
    {
        await using var server = new FakeMcpServer();
        using McpManager manager = await Started(server);
        var tools = new ToolBox([]);
        tools.Add(manager.Servers[0].Tools);
        var asked = new List<(string Tool, string Arguments)>();
        tools.ConfirmMcp = (tool, arguments, _) => {
            asked.Add((tool.Info.Name, arguments.ToJsonString()));
            return Task.FromResult(Approval.Once);
        };

        ToolResult result = await tools.RunAsync(Call("add", """{"a": 2, "b": 3}"""));

        Assert.True(result.Ok);
        Assert.Equal("5", result.Text);
        Assert.Equal(("add", """{"a":2,"b":3}"""), Assert.Single(asked));
        Assert.Equal("fake · add", tools.Title(Call("add")));
        Assert.Contains(tools.Specs, s => s.Name == "mcp__fake__add" && s.Description == "Adds two numbers.");
    }

    [Fact]
    public async Task AlwaysStopsTheAskingForThatToolOnly()
    {
        await using var server = new FakeMcpServer();
        using McpManager manager = await Started(server);
        var tools = new ToolBox([]);
        tools.Add(manager.Servers[0].Tools);
        int asks = 0;
        tools.ConfirmMcp = (_, _, _) => {
            ++asks;
            return Task.FromResult(Approval.Always);
        };

        await tools.RunAsync(Call("add", """{"a": 1, "b": 1}"""));
        await tools.RunAsync(Call("add", """{"a": 1, "b": 2}"""));
        Assert.Equal(1, asks);
        await tools.RunAsync(Call("picture"));
        Assert.Equal(2, asks);
    }

    // The permission modes: only Allow all lets an MCP tool run without asking; Auto asks the judge.
    [Fact]
    public async Task AllowAllRunsItWithoutAsking()
    {
        await using var server = new FakeMcpServer();
        using McpManager manager = await Started(server);
        var tools = new ToolBox([]);
        tools.Add(manager.Servers[0].Tools);
        int asks = 0;
        tools.ConfirmMcp = (_, _, _) => {
            ++asks;
            return Task.FromResult(Approval.Once);
        };
        tools.Policy.Mode = PermissionMode.AllowReadWrite;
        await tools.RunAsync(Call("add", """{"a": 1, "b": 1}"""));
        Assert.Equal(1, asks);

        tools.Policy.Mode = PermissionMode.AllowAll;
        ToolResult result = await tools.RunAsync(Call("add", """{"a": 2, "b": 3}"""));

        Assert.Equal(1, asks);
        Assert.Equal("5", result.Text);
        Assert.StartsWith("auto-allowed · ", result.Summary);
    }

    [Fact]
    public async Task AutoAsksTheJudgeAboutTheCall()
    {
        await using var server = new FakeMcpServer();
        using McpManager manager = await Started(server);
        var tools = new ToolBox([]);
        tools.Add(manager.Servers[0].Tools);
        tools.ConfirmMcp = (_, _, _) => throw new InvalidOperationException("asked");
        var judge = new FakeJudge(new JudgeVerdict(true, "adding is harmless"));
        tools.Policy.Mode = PermissionMode.Auto;
        tools.Policy.Judge = judge;

        ToolResult result = await tools.RunAsync(Call("add", """{"a": 2, "b": 3}"""));

        Assert.Equal("5", result.Text);
        PermissionRequest request = Assert.Single(judge.Asked);
        Assert.Equal(PermissionKind.Mcp, request.Kind);
        Assert.Equal("mcp__fake__add", request.Tool);
        Assert.Contains("""{"a":2,"b":3}""", request.Details);
    }

    [Fact]
    public async Task NoMeansTheToolDoesNotRun()
    {
        await using var server = new FakeMcpServer();
        using McpManager manager = await Started(server);
        var tools = new ToolBox([]);
        tools.Add(manager.Servers[0].Tools);
        tools.ConfirmMcp = (_, _, _) => Task.FromResult(Approval.Deny);

        ToolResult result = await tools.RunAsync(Call("add", """{"a": 1, "b": 1}"""));

        Assert.False(result.Ok);
        Assert.Contains("did not allow", result.Text);
        Assert.Empty(server.Messages("tools/call"));
    }

    [Fact]
    public async Task WithNobodyToAskNothingRuns()
    {
        await using var server = new FakeMcpServer();
        using McpManager manager = await Started(server);
        var tools = new ToolBox([]);
        tools.Add(manager.Servers[0].Tools);

        Assert.False((await tools.RunAsync(Call("add"))).Ok);
        Assert.Empty(server.Messages("tools/call"));
    }

    [Fact]
    public async Task ErrorsAndImagesComeBackForTheModel()
    {
        await using var server = new FakeMcpServer();
        using McpManager manager = await Started(server);
        var tools = new ToolBox([]) { ConfirmMcp = (_, _, _) => Task.FromResult(Approval.Once) };
        tools.Add(manager.Servers[0].Tools);

        ToolResult failed = await tools.RunAsync(Call("fail"));
        ToolResult picture = await tools.RunAsync(Call("picture"));

        Assert.False(failed.Ok);
        Assert.Equal("Error: It broke.", failed.Text);
        Assert.True(picture.Ok);
        Assert.Equal("Here:\n[image image/png, 3 KB: not shown]", picture.Text);
    }

    [Fact]
    public async Task StoppingACallTellsTheServer()
    {
        await using var server = new FakeMcpServer();
        using McpManager manager = await Started(server);
        var tools = new ToolBox([]) { ConfirmMcp = (_, _, _) => Task.FromResult(Approval.Once) };
        tools.Add(manager.Servers[0].Tools);
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tools.RunAsync(Call("slow"), cancel.Token));

        for (int i = 0; i < 50 && server.Messages("notifications/cancelled").Count == 0; ++i)
            await Task.Delay(50);
        Assert.Single(server.Messages("notifications/cancelled"));
    }

    [Fact]
    public async Task AServerThatDiesFailsAndItsToolsSaySo()
    {
        await using var server = new FakeMcpServer();
        using McpManager manager = await Started(server);
        var changed = new TaskCompletionSource();
        manager.Changed += s => {
            if (s.Status == McpStatus.Failed)
                changed.TrySetResult();
        };
        var tools = new ToolBox([]) { ConfirmMcp = (_, _, _) => Task.FromResult(Approval.Once) };
        tools.Add(manager.Servers[0].Tools);

        server.Crash();
        await changed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        ToolResult result = await tools.RunAsync(Call("add", """{"a": 1, "b": 1}"""));

        Assert.Equal(McpStatus.Failed, manager.Servers[0].Status);
        Assert.False(result.Ok);
        Assert.Contains("not connected", result.Text);
    }

    [Fact]
    public async Task AServerThatCantStartOrAnswerOnlyFails()
    {
        await using var silent = new SilentTransport();
        var manager = new McpManager([Config("broken"), Config("silent"), new("bad", McpKind.Stdio, Problem: "No command.")],
            c => c.Name == "broken" ? throw new McpException("Couldn't start fake.") : silent) { ConnectTimeout = TimeSpan.FromMilliseconds(300) };
        manager.Start();
        await manager.Started.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.All(manager.Servers, s => Assert.Equal(McpStatus.Failed, s.Status));
        Assert.Equal("Couldn't start fake.", manager.Servers[0].Error);
        Assert.StartsWith("No answer in", manager.Servers[1].Error);
        Assert.Equal("No command.", manager.Servers[2].Error);
        manager.Dispose();
    }

    [Fact]
    public async Task AStdioServerThatExitsSaysItsCodeAndWhatItPrinted()
    {
        if (!OperatingSystem.IsWindows())
            return;
        var manager = new McpManager([new("quits", McpKind.Stdio, "cmd.exe", ["/c", "echo oops 1>&2 & exit 3"])]);
        manager.Start();
        await manager.Started.WaitAsync(TimeSpan.FromSeconds(10));

        McpServer server = manager.Servers[0];
        Assert.Equal(McpStatus.Failed, server.Status);
        Assert.Contains("code 3", server.Error);
        Assert.Contains("oops", server.Error);
        manager.Dispose();
    }

    [Fact]
    public async Task AMissingCommandFails()
    {
        var manager = new McpManager([new("nothing", McpKind.Stdio, "hxtcode-no-such-command-xyz")]);
        manager.Start();
        await manager.Started.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(McpStatus.Failed, manager.Servers[0].Status);
        Assert.Contains("Couldn't start", manager.Servers[0].Error);
        manager.Dispose();
    }

    [Fact]
    public async Task AChatUsesAnMcpToolAndGetsItsResult()
    {
        await using var server = new FakeMcpServer();
        using McpManager manager = await Started(server);
        var tools = new ToolBox([]) { ConfirmMcp = (_, _, _) => Task.FromResult(Approval.Once) };
        tools.Add(manager.Servers[0].Tools);
        var connection = new FakeConnection {
            Script = [
                [ChatChunk.ToolUse(new ToolCall("t1", "mcp__fake__add", """{"a": 20, "b": 22}"""))],
                [ChatChunk.Answer("It is 42.")],
            ],
        };
        var session = new ChatSession(tools);

        string answer = await Streams.Collect(session.SendAsync(connection, "add 20 and 22"));

        Assert.Equal("It is 42.", answer);
        Assert.Contains(connection.Tools[0]!, s => s.Name == "mcp__fake__add");
        Assert.Contains(session.Messages, m => m.Role == ChatRole.Tool && m.Content == "42");
    }

    // Takes everything, never answers.
    private sealed class SilentTransport : IMcpTransport
    {
        public void Start(Action<JsonObject> received, Action<string> closed) { }
        public Task SendAsync(JsonObject message, CancellationToken cancel) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

// A streamable HTTP MCP server on loopback: JSON answers for initialize and tools/list, an SSE
// stream for tools/call, and a session id that must come back.
public sealed class McpHttpTests : IDisposable
{
    private readonly HttpListener listener = new();
    private readonly string url;
    private readonly List<(string Method, string? Session, string? Version, string Body)> requests = [];

    public McpHttpTests()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        url = $"http://127.0.0.1:{port}/mcp/";
        listener.Prefixes.Add(url);
        listener.Start();
        _ = Task.Run(Serve);
    }

    private async Task Serve()
    {
        while (listener.IsListening) {
            HttpListenerContext context;
            try {
                context = await listener.GetContextAsync();
            }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException) {
                return;
            }
            string body = await new StreamReader(context.Request.InputStream).ReadToEndAsync();
            lock (requests)
                requests.Add((context.Request.HttpMethod, context.Request.Headers["Mcp-Session-Id"],
                    context.Request.Headers["MCP-Protocol-Version"], body));
            await Answer(context, body);
        }
    }

    private static async Task Answer(HttpListenerContext context, string body)
    {
        HttpListenerResponse response = context.Response;
        var message = body.Length > 0 ? JsonNode.Parse(body) as JsonObject : null;
        string? method = message?["method"]?.GetValue<string>();
        JsonNode? id = message?["id"];
        if (context.Request.HttpMethod == "DELETE" || id == null) {
            response.StatusCode = 202;
            response.Close();
            return;
        }
        if (method == "initialize")
            response.Headers["Mcp-Session-Id"] = "session-7";
        else if (context.Request.Headers["Mcp-Session-Id"] != "session-7") {
            response.StatusCode = 400;
            response.Close();
            return;
        }
        JsonObject result = method switch {
            "initialize" => new JsonObject { ["protocolVersion"] = "2025-03-26", ["capabilities"] = new JsonObject() },
            "tools/list" => new JsonObject { ["tools"] = new JsonArray(new JsonObject { ["name"] = "echo", ["description"] = "Echoes." }) },
            _ => new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "echo: " + message!["params"]!["arguments"]!["text"] }) },
        };
        string answer = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(), ["result"] = result }.ToJsonString();
        byte[] bytes;
        if (method == "tools/call") {
            // A log notification first, then the answer, as one SSE stream.
            response.ContentType = "text/event-stream";
            bytes = Encoding.UTF8.GetBytes("event: message\ndata: {\"jsonrpc\":\"2.0\",\"method\":\"notifications/message\",\"params\":{}}\n\n" +
                $"event: message\ndata: {answer}\n\n");
        }
        else {
            response.ContentType = "application/json";
            bytes = Encoding.UTF8.GetBytes(answer);
        }
        await response.OutputStream.WriteAsync(bytes);
        response.Close();
    }

    public void Dispose() => listener.Close();

    [Fact]
    public async Task JsonAndSseAnswersWorkAndTheSessionGoesAlong()
    {
        var manager = new McpManager([new("web", McpKind.Http, Url: url, Headers: new Dictionary<string, string> { ["X-Key"] = "k" })]);
        manager.Start();
        await manager.Started.WaitAsync(TimeSpan.FromSeconds(10));
        McpServer server = manager.Servers[0];
        Assert.Equal(McpStatus.Connected, server.Status);
        var tools = new ToolBox([]) { ConfirmMcp = (_, _, _) => Task.FromResult(Approval.Once) };
        tools.Add(server.Tools);

        ToolResult result = await tools.RunAsync(new ToolCall("1", "mcp__web__echo", """{"text": "hi"}"""));
        manager.Dispose();

        Assert.True(result.Ok);
        Assert.Equal("echo: hi", result.Text);
        lock (requests) {
            Assert.Null(requests[0].Session);
            Assert.All(requests.Skip(1), r => Assert.Equal("session-7", r.Session));
            // The version the server picked goes with the requests after initialize's answer.
            Assert.Equal("2025-03-26", requests.Last(r => r.Method == "POST").Version);
            Assert.Equal("DELETE", requests[^1].Method);
        }
    }

    [Fact]
    public async Task AnHttpErrorFailsTheServer()
    {
        var manager = new McpManager([new("web", McpKind.Http, Url: url.Replace("/mcp/", "/nothing/"))]);
        manager.Start();
        await manager.Started.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(McpStatus.Failed, manager.Servers[0].Status);
        manager.Dispose();
    }
}

// /mcp's controls: a server can be disabled, enabled, reconnected, and the config reloaded.
public sealed class McpControlTests : IAsyncDisposable
{
    // Each connection gets its own fake server.
    private readonly List<FakeMcpServer> fakes = [];
    private readonly McpManager manager;

    public McpControlTests() => manager = Manager([Config("fake")]);

    private McpManager Manager(IReadOnlyList<McpServerConfig> configs) => new(configs, _ => {
        var fake = new FakeMcpServer();
        lock (fakes)
            fakes.Add(fake);
        return fake.Transport;
    });

    private static McpServerConfig Config(string name) => new(name, McpKind.Stdio, "fake");

    private int Connections
    {
        get {
            lock (fakes)
                return fakes.Count;
        }
    }

    private async Task Settled() => await manager.Started.WaitAsync(TimeSpan.FromSeconds(10));

    public async ValueTask DisposeAsync()
    {
        manager.Dispose();
        foreach (FakeMcpServer fake in fakes)
            await fake.DisposeAsync();
    }

    [Fact]
    public async Task DisablingStopsItAndDropsItsTools()
    {
        manager.Start();
        await Settled();
        McpServer server = manager.Servers[0];

        manager.Disable(server);

        Assert.Equal(McpStatus.Disabled, server.Status);
        Assert.Empty(server.Tools);
        await Assert.ThrowsAsync<ToolException>(() => new McpTool(server, new McpToolInfo("add", "", new JsonObject())).CallAsync([], default));
    }

    [Fact]
    public async Task EnablingConnectsAgain()
    {
        manager.Start();
        await Settled();
        manager.Disable(manager.Servers[0]);

        manager.Enable(manager.Servers[0]);
        await Settled();

        Assert.Equal(McpStatus.Connected, manager.Servers[0].Status);
        Assert.Equal(2, Connections);
        Assert.Equal(5, manager.Servers[0].Tools.Count);
    }

    [Fact]
    public async Task ReconnectingMakesANewConnectionThatTheOldOneClosingDoesNotFail()
    {
        manager.Start();
        await Settled();
        var changes = new List<McpStatus>();
        manager.Changed += s => {
            lock (changes)
                changes.Add(s.Status);
        };

        manager.Reconnect(manager.Servers[0]);
        await Settled();
        await Task.Delay(300);

        Assert.Equal(2, Connections);
        Assert.Equal(McpStatus.Connected, manager.Servers[0].Status);
        Assert.Single(fakes[1].Messages("initialize"));
        lock (changes)
            Assert.Equal([McpStatus.Connecting, McpStatus.Connected], changes);
    }

    // At the start it connects quietly; after /mcp's Reconnect or Enable the user waits for the outcome.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConnectingBecauseTheUserAskedIsTold(bool enable)
    {
        using var temp = new TempWorkspace();
        var jobs = new Jobs();
        using var session = new HxTCode.Agent.AgentSession(new Workspace(temp.Root), new SessionStore(Path.Combine(temp.Root, ".home"), temp.Root), jobs,
            manager, Path.Combine(temp.Root, "mcp.json"), () => new DuckDuckGoSearch(), () => new FakeConnection("Hi"));
        var notices = new List<string>();
        using IDisposable listening = session.Listen(e => {
            if (e is HxTCode.Agent.Notice notice)
                lock (notices)
                    notices.Add(notice.Text);
        });
        manager.Start();
        await Settled();
        await Task.Delay(200);
        lock (notices)
            Assert.Empty(notices);

        if (enable) {
            manager.Disable(manager.Servers[0]);
            manager.Enable(manager.Servers[0]);
        }
        else
            manager.Reconnect(manager.Servers[0]);

        await TestCommands.Until(() => {
            lock (notices)
                return notices.Count > 0;
        });
        Assert.Equal("MCP server fake connected · 5 tools", Assert.Single(notices));
    }

    [Fact]
    public async Task ReloadingTakesTheNewConfig()
    {
        manager.Start();
        await Settled();

        manager.Reload([Config("a"), Config("b")]);
        await Settled();

        Assert.Equal(["a", "b"], manager.Servers.Select(s => s.Name));
        Assert.All(manager.Servers, s => Assert.Equal(McpStatus.Connected, s.Status));
        Assert.Equal(3, Connections);
    }

    [Fact]
    public async Task ADisabledServerStaysOffAfterAReload()
    {
        manager.Start();
        await Settled();
        manager.Disable(manager.Servers[0]);

        manager.Reload([Config("fake")]);
        await Settled();

        Assert.Equal(McpStatus.Disabled, manager.Servers[0].Status);
        Assert.Equal(1, Connections);
    }

    [Fact]
    public void ADisabledServerIsNotStarted()
    {
        manager.Disable(manager.Servers[0]);

        manager.Start();

        Assert.Equal(0, Connections);
        Assert.Equal(McpStatus.Disabled, manager.Servers[0].Status);
    }

    [Fact]
    public void ToolsCanLeaveTheToolBox()
    {
        var tools = new ToolBox([]);
        var server = new McpServer(Config("fake"));
        tools.Add([new McpTool(server, new McpToolInfo("add", "", new JsonObject()))]);

        tools.Remove(t => t is McpTool m && m.Server.Name == "fake");

        Assert.Empty(tools.Specs);
    }

    [Theory]
    [InlineData("/mcp", "")]
    [InlineData("/mcp reload", "reload")]
    public void McpTakesAWordAfterIt(string text, string argument)
    {
        Assert.Equal(Command.Mcp, Commands.Parse(text));
        Assert.Equal(argument, Commands.Argument(text));
    }
}

// Disabling a server sticks: "disabled": true in its entry, in the file it came from.
public sealed class McpDisabledTests : IAsyncDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("hxtcode-mcp-").FullName;
    private readonly List<FakeMcpServer> fakes = [];
    private McpManager? manager;

    private string File(string name, string text)
    {
        string path = Path.Combine(folder, name);
        System.IO.File.WriteAllText(path, text);
        return path;
    }

    private McpManager Manager(IReadOnlyList<McpServerConfig> configs) => manager = new(configs, _ => {
        var fake = new FakeMcpServer();
        lock (fakes)
            fakes.Add(fake);
        return fake.Transport;
    });

    public async ValueTask DisposeAsync()
    {
        manager?.Dispose();
        foreach (FakeMcpServer fake in fakes)
            await fake.DisposeAsync();
        Directory.Delete(folder, true);
    }

    [Fact]
    public void AServerCanBeDisabledInTheFile()
    {
        string path = File("mcp.json", """{"mcpServers": {"a": {"command": "x", "disabled": true}, "b": {"command": "y"}}}""");

        var servers = McpConfig.Read(path);

        Assert.True(servers[0].Disabled);
        Assert.False(servers[1].Disabled);
        Assert.All(servers, s => Assert.Equal(path, s.Source));
    }

    [Fact]
    public void SettingItWritesTheEntryAndKeepsTheRest()
    {
        string path = File("mcp.json", """{"mcpServers": {"a": {"command": "x", "args": ["1"]}, "b": {"url": "http://h/mcp"}}, "other": 1}""");

        McpConfig.SetDisabled(path, "a", true);
        var on = McpConfig.Read(path);
        McpConfig.SetDisabled(path, "a", false);
        var off = McpConfig.Read(path);

        Assert.True(on[0].Disabled);
        Assert.Equal(["1"], on[0].Args);
        Assert.False(on[1].Disabled);
        Assert.False(off[0].Disabled);
        Assert.DoesNotContain("disabled", System.IO.File.ReadAllText(path));
        Assert.Contains("\"other\": 1", System.IO.File.ReadAllText(path));
    }

    [Fact]
    public async Task ADisabledServerFromTheFileIsNotStarted()
    {
        string path = File("mcp.json", """{"mcpServers": {"a": {"command": "x", "disabled": true}}}""");
        McpManager mcp = Manager(McpConfig.Read(path));

        mcp.Start();
        await mcp.Started;

        Assert.Equal(McpStatus.Disabled, mcp.Servers[0].Status);
        Assert.Empty(fakes);
    }

    [Fact]
    public async Task DisablingAndEnablingWriteTheFile()
    {
        string path = File("mcp.json", """{"mcpServers": {"a": {"command": "x"}}}""");
        McpManager mcp = Manager(McpConfig.Read(path));
        mcp.Start();
        await mcp.Started.WaitAsync(TimeSpan.FromSeconds(10));

        mcp.Disable(mcp.Servers[0]);
        Assert.True(McpConfig.Read(path)[0].Disabled);

        mcp.Enable(mcp.Servers[0]);
        await mcp.Started.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(McpConfig.Read(path)[0].Disabled);
        Assert.Equal(McpStatus.Connected, mcp.Servers[0].Status);
    }

    [Fact]
    public async Task EnabledInTheFileThenReloadedItStarts()
    {
        string path = File("mcp.json", """{"mcpServers": {"a": {"command": "x", "disabled": true}}}""");
        McpManager mcp = Manager(McpConfig.Read(path));
        mcp.Start();

        McpConfig.SetDisabled(path, "a", false);
        mcp.Reload(McpConfig.Read(path));
        await mcp.Started.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(McpStatus.Connected, mcp.Servers[0].Status);
    }
}
