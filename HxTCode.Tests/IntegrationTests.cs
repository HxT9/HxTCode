using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using HxTCode.Connections;
using HxTCode.Native;

namespace HxTCode.Tests;

// A tiny OpenAI-compatible server on loopback: real sockets, chunked SSE, like Ollama.
internal sealed class FakeOpenAiServer : IDisposable
{
    private readonly HttpListener listener = new();
    private readonly Task loop;

    public string Url { get; }
    public List<JsonNode> ChatRequests { get; } = [];
    public string[] Pieces { get; set; } = ["Hello", " from", " the", " server"];
    public string[] Thoughts { get; set; } = [];

    public FakeOpenAiServer()
    {
        int port = FreePort();
        Url = $"http://127.0.0.1:{port}";
        listener.Prefixes.Add(Url + "/");
        listener.Start();
        loop = Task.Run(Serve);
    }

    private static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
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
            await Answer(context);
        }
    }

    private async Task Answer(HttpListenerContext context)
    {
        HttpListenerResponse response = context.Response;
        string path = context.Request.Url!.AbsolutePath;
        if (path == "/v1/models") {
            await Write(response, "application/json", "{\"object\":\"list\",\"data\":[{\"id\":\"qwen3:8b\"},{\"id\":\"llama3.2\"}]}");
        }
        else if (path == "/v1/chat/completions") {
            using var reader = new StreamReader(context.Request.InputStream);
            JsonNode request = JsonNode.Parse(await reader.ReadToEndAsync())!;
            lock (ChatRequests)
                ChatRequests.Add(request);
            response.ContentType = "text/event-stream";
            response.SendChunked = true;
            // Thinking first, the way llama.cpp sends it.
            var deltas = Thoughts.Select(t => ("reasoning_content", t)).Concat(Pieces.Select(p => ("content", p)));
            foreach (var (field, piece) in deltas) {
                var chunk = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = new JsonObject { [field] = piece } }) };
                byte[] bytes = Encoding.UTF8.GetBytes($"data: {chunk.ToJsonString()}\n\n");
                await response.OutputStream.WriteAsync(bytes);
                await response.OutputStream.FlushAsync();
            }
            byte[] done = Encoding.UTF8.GetBytes("data: [DONE]\n\n");
            await response.OutputStream.WriteAsync(done);
            response.Close();
        }
        else {
            response.StatusCode = 404;
            await Write(response, "application/json", "{\"error\":{\"message\":\"no such route\"}}");
        }
    }

    private static async Task Write(HttpListenerResponse response, string type, string body)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(body);
        response.ContentType = type;
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes);
        response.Close();
    }

    public void Dispose()
    {
        if (!listener.IsListening)
            return;
        listener.Stop();
        listener.Close();
        loop.Wait(TimeSpan.FromSeconds(5));
    }
}

public sealed class IntegrationTests : IDisposable
{
    private readonly FakeOpenAiServer server = new();

    public void Dispose() => server.Dispose();

    [Fact]
    public async Task ListsTheServersModels()
    {
        var connection = new LocalOpenAiConnection { Url = server.Url };

        Assert.Equal(["llama3.2", "qwen3:8b"], await connection.ListModelsAsync());
    }

    [Fact]
    public async Task UrlWithV1WorksToo()
    {
        var connection = new LocalOpenAiConnection { Url = server.Url + "/v1/" };

        Assert.Equal(2, (await connection.ListModelsAsync()).Count);
    }

    [Fact]
    public async Task ChatStreamsOverRealSocketsAndKeepsHistory()
    {
        var connection = new LocalOpenAiConnection { Url = server.Url, Model = "qwen3:8b" };
        var session = new ChatSession();

        var pieces = new List<string>();
        await foreach (ChatChunk chunk in session.SendAsync(connection, "hi"))
            pieces.Add(chunk.Text);
        server.Pieces = ["again"];
        await foreach (ChatChunk _ in session.SendAsync(connection, "more")) { }

        Assert.Equal(["Hello", " from", " the", " server"], pieces);
        Assert.Equal("qwen3:8b", server.ChatRequests[0]["model"]!.GetValue<string>());
        Assert.Equal(["hi", "Hello from the server", "more"],
            server.ChatRequests[1]["messages"]!.AsArray().Select(m => m!["content"]!.GetValue<string>()));
        Assert.Equal(4, session.Messages.Count);
    }

    [Fact]
    public async Task ThinkingStreamsAheadOfTheAnswerAndStaysOutOfHistory()
    {
        server.Thoughts = ["The user ", "says hi."];
        server.Pieces = ["Hi!"];
        var connection = new LocalOpenAiConnection { Url = server.Url, Model = "m" };
        var session = new ChatSession();

        var kinds = new List<ChunkKind>();
        await foreach (ChatChunk chunk in session.SendAsync(connection, "hi"))
            kinds.Add(chunk.Kind);

        Assert.Equal([ChunkKind.Reasoning, ChunkKind.Reasoning, ChunkKind.Text], kinds);
        Assert.Equal("Hi!", session.Messages[^1].Content);
    }

    [Fact]
    public async Task UnicodeSurvivesTheStream()
    {
        server.Pieces = ["café ", "你好 ", "\U0001F600"];
        var connection = new LocalOpenAiConnection { Url = server.Url, Model = "m" };

        var all = new StringBuilder();
        await foreach (ChatChunk piece in connection.ChatAsync([new(ChatRole.User, "è")]))
            all.Append(piece.Text);

        Assert.Equal("café 你好 \U0001F600", all.ToString());
        Assert.Equal("è", server.ChatRequests[0]["messages"]![0]!["content"]!.GetValue<string>());
    }

    [Fact]
    public async Task WrongPathGivesTheServersError()
    {
        var connection = new LocalOpenAiConnection { Url = server.Url + "/nothing-here/v1" };

        var e = await Assert.ThrowsAsync<ConnectionException>(() => connection.ListModelsAsync());

        Assert.Contains("no such route", e.Message);
    }

    [Fact]
    public async Task ClosedPortIsReportedAsUnreachable()
    {
        string url = server.Url;
        server.Dispose();
        var connection = new LocalOpenAiConnection { Url = url };

        var e = await Assert.ThrowsAsync<ConnectionException>(() => connection.ListModelsAsync());

        Assert.StartsWith("Can't reach", e.Message);
    }

    [Fact]
    public async Task SettingsFileDrivesARealConnection()
    {
        string path = Path.Combine(Path.GetTempPath(), "HxTCodeTests", Guid.NewGuid().ToString("N") + ".json");
        try {
            new Settings { Connection = new LocalOpenAiConnection { Url = server.Url, Model = "qwen3:8b" } }.Save(path);

            IConnection connection = Settings.Load(path).Connection;

            Assert.Equal(2, (await connection.ListModelsAsync()).Count);
        }
        finally {
            File.Delete(path);
        }
    }
}

// The C struct HxTTuiEvent, laid out by the C rules for this platform.
public class NativeLayoutTests
{
    [Fact]
    public void EventStructMatchesTheCLayout()
    {
        int longSize = OperatingSystem.IsWindows() ? 4 : IntPtr.Size;
        int ptr = IntPtr.Size;
        static int Align(int offset, int to) => (offset + to - 1) / to * to;

        int handle = Align(4, longSize);
        int key = handle + longSize;
        int text = Align(key + 6 * 4, ptr);
        int mouse = text + ptr;
        int index = mouse + 4;
        int size = Align(index + 4, Math.Max(ptr, longSize));

        Assert.Equal(handle, (int)Marshal.OffsetOf<NativeEvent>(nameof(NativeEvent.Handle)));
        Assert.Equal(key, (int)Marshal.OffsetOf<NativeEvent>(nameof(NativeEvent.Key)));
        Assert.Equal(text, (int)Marshal.OffsetOf<NativeEvent>(nameof(NativeEvent.Text)));
        Assert.Equal(index, (int)Marshal.OffsetOf<NativeEvent>(nameof(NativeEvent.Index)));
        Assert.Equal(size, Marshal.SizeOf<NativeEvent>());
    }

    [Fact]
    public void NativeLibraryShipsWithTheApp()
    {
        Assert.True(NativeLibrary.TryLoad("HxTTui", typeof(Tui).Assembly, null, out nint library), "HxTTui native library not found");
        try {
            foreach (string name in new[] { "HxTTui_create", "HxTTui_post", "HxTTui_choice_set_custom", "HxTTui_completer_create" })
                Assert.True(NativeLibrary.TryGetExport(library, name, out _), name);
        }
        finally {
            NativeLibrary.Free(library);
        }
    }
}
